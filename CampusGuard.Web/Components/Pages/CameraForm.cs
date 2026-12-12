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

    // UI-PLAN P4b (owner's rehearsal note): a network camera is asked by brand and IP.
    public const string Dahua = "Dahua";
    public const string CpPlus = "CP Plus";
    public const string Hikvision = "Hikvision";
    public const string NotSure = "Not sure";

    /// <summary>The brands the form offers, in the owner's order. The brand is never stored.</summary>
    public static readonly IReadOnlyList<string> Brands = [Dahua, CpPlus, Hikvision, NotSure];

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

    /// <summary>
    /// P4b: the network address is built from Brand, IP, Channel, Stream and the RTSP
    /// port; false while the person types the full address instead.
    /// </summary>
    public bool UsesBrand { get; private set; } = true;
    public string Brand { get; private set; } = NotSure;
    public string Ip { get; set; } = "";
    public string Channel { get; set; } = "1";
    public CameraStreamChoice Stream { get; set; } = CameraStreamChoice.Main;
    public string Port { get; set; } = "554";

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
        TurnedOn = true,
        UsesBrand = true,
        Brand = NotSure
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

        // P4b: a stored address in one of the brand patterns is shown as its parts (building
        // them gives the same text back); any other address stays the full address.
        form.UsesBrand = false;
        if (!usb && CameraBrandAddress.Parse(form.Address) is { } parts)
        {
            form.UsesBrand = true;
            form.ApplyParts(parts);
        }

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
        UsesBrand = false;
    }

    /// <summary>
    /// An address the camera gave (Find on network): in a brand pattern it is shown as
    /// Brand, IP, Channel and Stream, otherwise as the full address.
    /// </summary>
    public void UseFoundAddress(string? raw)
    {
        SetAddress(raw);
        if (CameraBrandAddress.Parse(Address) is { } parts)
        {
            UsesBrand = true;
            ApplyParts(parts);
        }
    }

    /// <summary>"Type the full address instead": the built address (or the typed IP) moves into the Address field.</summary>
    public void TypeFullAddress()
    {
        if (!UsesBrand) return;

        Address = BuiltAddress ?? Ip.Trim();
        UsesBrand = false;
    }

    /// <summary>Back to Brand and IP: an address in a brand pattern fills the parts; a plain IP fills the IP.</summary>
    public void UseBrandFields()
    {
        if (UsesBrand) return;

        string address = Address.Trim();
        if (CameraBrandAddress.Parse(address) is { } parts)
            ApplyParts(parts);
        else if (CameraBrandAddress.IsIpv4(address))
            Ip = address;

        UsesBrand = true;
    }

    public void SetBrand(string? brand)
    {
        if (brand != null && Brands.Contains(brand)) Brand = brand;
    }

    /// <summary>The address family of the chosen brand; null for "Not sure".</summary>
    public CameraAddressFamily? Family => Brand switch
    {
        Dahua or CpPlus => CameraAddressFamily.Dahua,
        Hikvision => CameraAddressFamily.Hikvision,
        _ => null
    };

    /// <summary>The address Brand, IP, Channel, Stream and port make; null while one is missing or the brand is not known.</summary>
    public string? BuiltAddress => Family is { } family ? AddressFor(family) : null;

    /// <summary>The address these parts make for one brand family; null while a part is missing or wrong.</summary>
    public string? AddressFor(CameraAddressFamily family) =>
        CameraBrandAddress.TryBuild(family, Ip, Channel, Stream, Port);

    /// <summary>"Not sure": the address that opened names the brand (Dahua's family is shown as Dahua).</summary>
    public void BrandFound(CameraAddressFamily family) =>
        Brand = family == CameraAddressFamily.Hikvision ? Hikvision : Dahua;

    private void ApplyParts(CameraBrandParts parts)
    {
        // Dahua and CP Plus share the address: a camera already called CP Plus stays CP Plus.
        Brand = parts.Family == CameraAddressFamily.Hikvision ? Hikvision : Brand == CpPlus ? CpPlus : Dahua;
        Ip = parts.Ip;
        Channel = parts.Channel.ToString(CultureInfo.InvariantCulture);
        Stream = parts.Stream;
        Port = parts.Port.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>The source that is saved and tested: a USB number, or the address without any account.</summary>
    public string Source => IsUsb
        ? UsbNumber.Trim()
        : UsesBrand ? BuiltAddress ?? "" : CameraSourceUrl.Split(Address.Trim()).Clean;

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
    public const string FieldIp = "cam-f-ip";
    public const string FieldChannel = "cam-f-channel";
    public const string FieldPort = "cam-f-port";

    public const string IpMissing = "Type the camera's IP address.";

    /// <summary>The fields under the closed "More settings" part: an error there opens it.</summary>
    public static readonly IReadOnlySet<string> MoreSettingsFields =
        new HashSet<string> { FieldGroup, FieldDepartment, FieldRole, FieldArea, FieldReader, FieldDoor, FieldPort };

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
        else if (UsesBrand)
        {
            string ip = Ip.Trim();
            if (ip.Length == 0) errors[FieldIp] = IpMissing;
            else if (!CameraBrandAddress.IsIpv4(ip)) errors[FieldIp] = "Type the IP address as four numbers with dots, like 192.168.1.64.";
            if (!CameraBrandAddress.TryChannel(Channel, out _)) errors[FieldChannel] = $"Type the channel: 1, or the camera's number on the recorder (up to {CameraBrandAddress.MaxChannel}).";
            if (!CameraBrandAddress.TryPort(Port, out _)) errors[FieldPort] = "Type the RTSP port: 554, unless the camera was set to another one.";

            if (Password.Length > 0 && Account.Trim().Length == 0) errors[FieldAccount] = "Type the account the password belongs to.";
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
