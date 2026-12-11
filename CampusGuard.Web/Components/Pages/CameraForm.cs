using System.Globalization;
using System.Net;
using System.Net.Sockets;
using CampusGuard.Core.Application.Cameras;
using CampusGuard.Core.Application.Cameras.Queries;
using CampusGuard.Core.Domain.Common;

namespace CampusGuard.Web.Components.Pages;

/// <summary>
/// UI P1: the add/edit camera form, without the page around it, so the tests can
/// hold its rules. Every field and rule of the old three-step wizard is here:
/// the connection (USB number, or a network address with its account and
/// password kept apart), the place, what it watches for, the seven roles with
/// their extra fields, turned on, preview window.
/// <para>
/// Two rules are new (UI-PLAN 5.2). Save tests the connection only when the
/// connection fields changed since the form opened, or for a new camera (D6),
/// unless a test already passed for what is typed. And the stored name stays
/// exactly as it was while the name and place fields are unchanged: an edit of
/// the role never renames a camera (records and control-room assignments are
/// keyed by that name).
/// </para>
/// </summary>
public sealed class CameraForm
{
    public const string Network = "Network";
    public const string Usb = "Usb";

    // ---- what the form edits ---------------------------------------------------

    public int Id { get; private set; }
    public bool IsNew => Id == 0;

    public string Name { get; set; } = "";
    public string Group { get; set; } = "";
    public string Building { get; set; } = "";
    public string Floor { get; set; } = "";
    public string Department { get; set; } = "";

    public string Connection { get; private set; } = Network;
    public bool IsUsb => Connection == Usb;
    public string UsbNumber { get; set; } = "0";
    public string Address { get; private set; } = "";
    public string Account { get; set; } = "";
    public string Password { get; set; } = "";

    /// <summary>The camera has a saved account (edit): an empty password keeps the saved one.</summary>
    public bool HasSavedCredential { get; private set; }
    public string SavedAccount { get; private set; } = "";

    public string WatchesFor { get; set; } = "Face";
    public string Direction { get; set; } = "Entry";
    public string Role { get; private set; } = CameraOperationalPurpose.Observation;
    public bool CountsAsEntryExit { get; set; }
    public string CardReader { get; set; } = "";
    public string DoorController { get; set; } = "";
    public int AreaId { get; set; }
    public bool TurnedOn { get; set; } = true;
    public bool Preview { get; set; }

    // ---- what the form was opened with ----------------------------------------

    public string OriginalStoredName { get; private set; } = "";
    private CameraPlace _original = new("", "", "", "", "");
    private string _loadedConnection = "";
    private string? _verifiedConnection;

    /// <summary>The camera was stored with a place: its building and floor stay required.</summary>
    public bool HadPlace => !_original.IsEmpty;

    public static CameraForm New() => new()
    {
        Connection = Network,
        UsbNumber = "0",
        Account = "",
        TurnedOn = true
    };

    public static CameraForm Edit(CameraDto camera, string savedAccount)
    {
        var place = CameraPlace.Parse(camera.Name);
        bool usb = CamerasView.IsUsb(camera.Source);
        var form = new CameraForm
        {
            Id = camera.Id,
            Name = place.DisplayName,
            Group = place.Group,
            Building = place.Building,
            Floor = place.Floor,
            Department = place.Department,
            Connection = usb ? Usb : Network,
            UsbNumber = usb ? camera.Source.Trim() : "0",
            Address = usb ? "" : CameraSourceUrl.Split(camera.Source).Clean,
            HasSavedCredential = !usb && camera.HasCredential,
            SavedAccount = !usb && camera.HasCredential ? savedAccount : "",
            Account = !usb && camera.HasCredential ? savedAccount : "",
            WatchesFor = camera.Purpose,
            Direction = camera.Direction,
            Role = CameraOperationalPurpose.IsValid(camera.OperationalPurpose) ? camera.OperationalPurpose : CameraOperationalPurpose.Observation,
            CountsAsEntryExit = camera.IsEntryExitSource,
            CardReader = camera.AssociatedAccessPointId,
            DoorController = camera.DoorControllerId,
            AreaId = camera.RestrictedAreaId ?? 0,
            TurnedOn = camera.Enabled,
            Preview = camera.ShowPreview,
            OriginalStoredName = camera.Name,
            _original = place
        };
        form._loadedConnection = form.ConnectionKey();
        return form;
    }

    // ---- the connection ---------------------------------------------------------

    public void SetConnection(string connection)
    {
        if (connection != Usb && connection != Network) return;
        if (connection == Connection) return;

        Connection = connection;
        if (connection == Usb)
        {
            if (!IsUsbNumber(UsbNumber)) UsbNumber = "0";
            Password = "";
        }
    }

    /// <summary>
    /// A typed or pasted address. An account written into it (name and password before an "@")
    /// moves into the Account and Password fields: the address never carries it.
    /// </summary>
    public void SetAddress(string? raw)
    {
        string value = raw?.Trim() ?? "";
        var (clean, userInfo) = CameraSourceUrl.Split(value);
        if (userInfo != null)
        {
            string user = CameraSourceUrl.UserName(userInfo);
            string encoded = CameraSourceUrl.EncodedPassword(userInfo);
            string password;
            try { password = Uri.UnescapeDataString(encoded); }
            catch (UriFormatException) { password = encoded; }

            if (user.Length > 0) Account = user;
            if (password.Length > 0) Password = password;
        }

        Address = clean;
    }

    /// <summary>The source that is saved and tested: a USB number, or the address without any account.</summary>
    public string Source => IsUsb ? UsbNumber.Trim() : CameraSourceUrl.Split(Address.Trim()).Clean;

    /// <summary>A plain IPv4 address: Find on network looks for the camera's stream address.</summary>
    public bool AddressIsPlainIp => IsPlainIpv4(Address);

    public static bool IsPlainIpv4(string? value) =>
        IPAddress.TryParse(value?.Trim(), out var address) && address.AddressFamily == AddressFamily.InterNetwork &&
        value!.Trim().Count(c => c == '.') == 3;

    public static bool IsUsbNumber(string? value) =>
        int.TryParse(value?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int index) && index >= 0;

    public static bool IsStreamAddress(string? value) =>
        Uri.TryCreate(value?.Trim(), UriKind.Absolute, out var uri) &&
        (uri.Scheme.Equals("rtsp", StringComparison.OrdinalIgnoreCase) ||
         uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase) ||
         uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// SEC-1, as the wizard decided it: a typed password replaces the saved one; an
    /// empty password keeps it while the account is the same; USB has none.
    /// </summary>
    public CameraCredentialChange CredentialChange()
    {
        if (IsUsb) return CameraCredentialChange.Clear;

        string account = Account.Trim();
        if (!string.IsNullOrEmpty(Password))
            return account.Length == 0 ? CameraCredentialChange.Clear : CameraCredentialChange.Replace(account, Password);

        if (HasSavedCredential)
        {
            if (string.Equals(account, SavedAccount, StringComparison.Ordinal)) return CameraCredentialChange.Keep;
            return account.Length == 0 ? CameraCredentialChange.Clear : CameraCredentialChange.Replace(account, null);
        }

        return account.Length == 0 ? CameraCredentialChange.Clear : CameraCredentialChange.Replace(account, "");
    }

    // The connection as typed: source, account, typed password. Never shown.
    private string ConnectionKey() => IsUsb
        ? "usb\n" + Source
        : string.Join("\n", "net", Source, Account.Trim(), Password, HasSavedCredential ? "saved" : "");

    /// <summary>The connection fields differ from what the form opened with (always for a new camera).</summary>
    public bool ConnectionChanged => IsNew || !string.Equals(ConnectionKey(), _loadedConnection, StringComparison.Ordinal);

    /// <summary>A test passed for exactly what is typed now.</summary>
    public bool TestPassedForCurrent => string.Equals(_verifiedConnection, ConnectionKey(), StringComparison.Ordinal);

    /// <summary>D6: Save tests first only when the connection changed and no test passed for it.</summary>
    public bool SaveNeedsTest => ConnectionChanged && !TestPassedForCurrent;

    public void MarkTestPassed() => _verifiedConnection = ConnectionKey();

    // ---- the role -----------------------------------------------------------------

    /// <summary>
    /// The role switches "watches for" by itself where the role needs it, and clears the
    /// extra fields a role does not use, as the wizard did.
    /// </summary>
    public void SetRole(string? role)
    {
        Role = CameraOperationalPurpose.IsValid(role) ? role! : CameraOperationalPurpose.Observation;

        if (Role == CameraOperationalPurpose.Anpr && string.Equals(WatchesFor, "Face", StringComparison.OrdinalIgnoreCase))
            WatchesFor = "Plate";
        else if (CamerasView.RoleNeedsFaces(Role) && string.Equals(WatchesFor, "Plate", StringComparison.OrdinalIgnoreCase))
            WatchesFor = "Face";

        if (Role != CameraOperationalPurpose.RestrictedArea) AreaId = 0;
        if (Role != CameraOperationalPurpose.AccessVerification) CardReader = "";
        if (!RoleCountsEntryExit) CountsAsEntryExit = false;
    }

    public bool RoleCountsEntryExit =>
        Role is CameraOperationalPurpose.FaceAccess or CameraOperationalPurpose.AiEntryExit;

    public bool RoleUsesDoorController =>
        Role is CameraOperationalPurpose.AccessVerification or CameraOperationalPurpose.FaceAccess or CameraOperationalPurpose.AiEntryExit;

    // ---- the stored name ---------------------------------------------------------

    private CameraPlace TypedPlace() =>
        new(Name.Trim(), Group.Trim(), Building.Trim(), Floor.Trim(), Department.Trim());

    private bool NameOrPlaceChanged =>
        IsNew || TypedPlace() != _original with
        {
            DisplayName = _original.DisplayName.Trim(),
            Group = _original.Group.Trim(),
            Building = _original.Building.Trim(),
            Floor = _original.Floor.Trim(),
            Department = _original.Department.Trim()
        };

    /// <summary>The name that is saved: the stored one while name and place are unchanged.</summary>
    public string StoredName() => NameOrPlaceChanged ? TypedPlace().Compose() : OriginalStoredName;

    /// <summary>An existing camera gets a new stored name: say so before saving.</summary>
    public bool Renames => !IsNew && !string.Equals(StoredName(), OriginalStoredName, StringComparison.Ordinal);

    public const string RenameWarning =
        "New records will carry the new name. Give this camera to its control rooms again on Users & roles.";

    // ---- the errors ----------------------------------------------------------------

    public const string FieldName = "cam-f-name";
    public const string FieldUsb = "cam-f-usb";
    public const string FieldAddress = "cam-f-address";
    public const string FieldAccount = "cam-f-account";
    public const string FieldPassword = "cam-f-password";
    public const string FieldBuilding = "cam-f-building";
    public const string FieldFloor = "cam-f-floor";
    public const string FieldGroup = "cam-f-group";
    public const string FieldDepartment = "cam-f-dept";
    public const string FieldWatches = "cam-f-watches";
    public const string FieldRole = "cam-f-role";
    public const string FieldArea = "cam-f-area";
    public const string FieldReader = "cam-f-reader";
    public const string FieldDoor = "cam-f-door";

    /// <summary>The fields under the closed "More settings" part: an error there opens it.</summary>
    public static readonly IReadOnlySet<string> MoreSettingsFields =
        new HashSet<string> { FieldGroup, FieldDepartment, FieldRole, FieldArea, FieldReader, FieldDoor };

    private const string ReservedWords = "cannot contain [ ] | or :";

    /// <summary>
    /// Every field's problem in plain words (field id, words). <paramref name="otherStoredNames"/>
    /// are the stored names of the other cameras: two cameras cannot share one.
    /// </summary>
    public IReadOnlyDictionary<string, string> Errors(IEnumerable<string> otherStoredNames)
    {
        var errors = new Dictionary<string, string>();

        if (Name.Trim().Length == 0) errors[FieldName] = "Type the camera's name.";
        else if (CameraPlace.HasReserved(Name)) errors[FieldName] = $"A name {ReservedWords}.";
        else if (otherStoredNames.Any(other => string.Equals(other, StoredName(), StringComparison.OrdinalIgnoreCase)))
            errors[FieldName] = "Another camera already has this name and place.";

        if (IsUsb)
        {
            if (!IsUsbNumber(UsbNumber)) errors[FieldUsb] = "Type the USB camera's number: 0 for the first camera.";
        }
        else
        {
            string address = Address.Trim();
            if (address.Length == 0) errors[FieldAddress] = "Type the camera's address, or its IP address and press Find on network.";
            else if (AddressIsPlainIp) errors[FieldAddress] = "Press Find on network to get this camera's stream address, or type the full rtsp:// address.";
            else if (!IsStreamAddress(address)) errors[FieldAddress] = "Use an address that starts with rtsp://, http:// or https://.";
            else if (CameraSourceUrl.HasQueryCredential(address)) errors[FieldAddress] = "Put the account and password in their own fields, not in the address.";

            if (Password.Length > 0 && Account.Trim().Length == 0) errors[FieldAccount] = "Type the account the password belongs to.";
        }

        bool placeRequired = IsNew || HadPlace;
        CheckPlace(FieldBuilding, Building, placeRequired ? "Type the building." : null, "building");
        CheckPlace(FieldFloor, Floor, placeRequired ? "Type the floor or zone." : null, "floor");
        CheckPlace(FieldGroup, Group, null, "group");
        CheckPlace(FieldDepartment, Department, null, "department");

        if (Role == CameraOperationalPurpose.Anpr && !CamerasView.WatchesPlates(WatchesFor))
            errors[FieldWatches] = "A number-plate camera needs Number plates or Both.";
        else if (CamerasView.RoleNeedsFaces(Role) && !CamerasView.WatchesFaces(WatchesFor))
            errors[FieldWatches] = "This role works on faces: choose Faces or Both.";

        if (Role == CameraOperationalPurpose.RestrictedArea && AreaId <= 0)
            errors[FieldArea] = "Choose the restricted area this camera protects.";
        if (Role == CameraOperationalPurpose.AccessVerification && CardReader.Trim().Length == 0)
            errors[FieldReader] = "Type the card reader this camera watches.";

        return errors;

        void CheckPlace(string field, string value, string? requiredWords, string what)
        {
            if (value.Trim().Length == 0)
            {
                if (requiredWords != null) errors[field] = requiredWords;
            }
            else if (CameraPlace.HasReserved(value))
            {
                errors[field] = $"A {what} {ReservedWords}.";
            }
        }
    }

    // ---- what is saved ---------------------------------------------------------------

    /// <summary>The camera as the save command takes it: each role's extra fields only where the role uses them.</summary>
    public CameraDto ToDto() => new(
        Id,
        StoredName(),
        Source,
        TurnedOn,
        Preview,
        Direction,
        WatchesFor,
        Role,
        CountsAsEntryExit && RoleCountsEntryExit,
        Role == CameraOperationalPurpose.AccessVerification ? CardReader.Trim() : "",
        Role == CameraOperationalPurpose.RestrictedArea && AreaId > 0 ? AreaId : null,
        RoleUsesDoorController ? DoorController.Trim() : "");
}
