using System.Text.RegularExpressions;
using CampusGuard.Core.Application.Cameras;
using CampusGuard.Core.Application.Cameras.Queries;
using CampusGuard.Core.Application.Dashboard;
using CampusGuard.Core.Application.SystemHealth;
using CampusGuard.Core.Domain.Common;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Hardware;
using CampusGuard.Web.Components.Pages;
using CampusGuard.Web.Components.UI;
using Xunit;

namespace CampusGuard.Tests;

/// <summary>
/// UI P1 (UI-PLAN 5.1 and 5.2): Cameras &amp; devices, its panel, the Investigation
/// drawer and the add/edit form. The page is rendered whole with the real query
/// handlers; the form's rules are tested on <see cref="CameraForm"/> itself.
/// </summary>
public sealed class UiP1CamerasPageTests
{
    private const string Address = "http://localhost/cameras";

    /// <summary>The markup without the CSS-isolation attributes and the blanks between tags.</summary>
    private static string Flat(string html) => Regex.Replace(Regex.Replace(html, @" b-[a-z0-9]{10}", ""), @">\s+<", "><");

    // ---- the page's frame -------------------------------------------------------------------

    [Fact]
    public void ThePage_IsAdminOnly_Interactive_AndReadsOnlyThroughTheMediator()
    {
        string page = Ui4PageHost.Source("CampusGuard.Web", "Components", "Pages", "Cameras.razor");

        Assert.Contains("@page \"/cameras\"", page);
        Assert.Contains("@rendermode InteractiveServer", page);
        Assert.Contains("@attribute [Authorize(Roles = \"Admin\")]", page);
        Assert.DoesNotContain("@inject IFaceDatabase", page);
        Assert.DoesNotContain("<style", page);
        Assert.DoesNotContain("<table", page);

        // Every change goes through the audited commands, and only after the role check.
        Assert.Contains("new DeleteCameraCommand(row.Id, PerformedBy: _ctx?.Username)", page);
        Assert.Contains("new SaveCameraCommand(camera with { Enabled = enabled }, PerformedBy: _ctx?.Username)", page);
        Assert.Contains("new TestCameraStreamCommand(row.Id, row.Camera.Source, CameraCredentialChange.Keep)", page);
        Assert.Equal(3, Regex.Matches(page, @"_ctx\?\.CanManage != true").Count);

        // The form saves with the same command and its credential rule.
        string editor = Ui4PageHost.Source("CampusGuard.Web", "Components", "Pages", "CameraEditor.razor");
        Assert.Contains("new SaveCameraCommand(_form.ToDto(), PerformedBy: PerformedBy, Credential: _form.CredentialChange())", editor);
        Assert.Contains("<Dialog ", editor);
        Assert.DoesNotContain("<style", editor);
    }

    [Fact]
    public void OnAPhone_AndBesideThePanel_TheTableLeavesOut_WatchesForAndToday()
    {
        // The camera's name keeps its room: "Watches for" (3) and "Today" (5) are in the panel.
        string sheet = Ui4PageHost.Source("CampusGuard.Web", "Components", "Pages", "Cameras.razor.css").Replace("\r", "");
        string hide = " ::deep .uic-grid-row > :nth-child(3),\n    {0} ::deep .uic-grid-row > :nth-child(5) {{\n        display: none;";

        Assert.Contains("@media (max-width: 640px) {\n    .cam-split" + string.Format(hide, ".cam-split"), sheet);
        Assert.Contains("@media (min-width: 1200px) and (max-width: 1599px) {\n    .cam-split.is-open" + string.Format(hide, ".cam-split.is-open"), sheet);
        Assert.Equal("watches", CamerasView.Columns[2].Key);
        Assert.Equal("today", CamerasView.Columns[4].Key);
    }

    [Fact]
    public async Task EveryState_HasItsWords_TheHeaderCountsThem_AndOfflineComesFirst()
    {
        using var host = new Ui4PageHost("Admin", address: Address);
        host.Camera("Gate A");
        host.CameraHealth("Gate A");
        host.Camera("Gate B");
        host.Camera("Gate C");
        host.Camera("Gate D", enabled: false);
        host.Banner.CameraOffline("Gate B", minutesAgo: 12);
        host.Banner.WorkerReporting();

        string html = Flat(await host.RenderAsync<Cameras>());

        Assert.Contains("<h1", html);
        Assert.Contains("Cameras &amp; devices", html);
        Assert.Contains("<span class=\"uic-tally-num\">4</span> cameras", html);
        Assert.Contains("<span class=\"uic-tally-num\">1</span> online", html);
        Assert.Contains("<span class=\"uic-tally-num\">1</span> offline", html);
        Assert.Contains("<span class=\"uic-tally-num\">1</span> waiting for first picture", html);
        Assert.Contains("<span class=\"uic-tally-num\">1</span> turned off", html);
        Assert.DoesNotContain("not responding", html);

        Assert.Contains(">Online<", html);
        Assert.Matches(@">Offline since \d\d:\d\d<", html);
        Assert.Contains(">Waiting for first picture<", html);
        Assert.Contains(">Turned off<", html);

        // Sorted by status: offline first, then waiting, online, turned off; the offline row is tinted.
        int b = html.IndexOf("title=\"Gate B\"", StringComparison.Ordinal);
        int c = html.IndexOf("title=\"Gate C\"", StringComparison.Ordinal);
        int a = html.IndexOf("title=\"Gate A\"", StringComparison.Ordinal);
        int d = html.IndexOf("title=\"Gate D\"", StringComparison.Ordinal);
        Assert.True(b > 0 && b < c && c < a && a < d, "rows are not in status order");
        Assert.Equal(1, Ui4PageHost.Count(html, "uic-grid-row is-flag"));

        // One chip group; "Turned off" shows because a camera is off, "Not known" does not.
        Assert.Contains(">Turned off</span>", html.Replace("<span class=\"uic-pick-count\">1</span>", ""));
        Assert.DoesNotContain("Not known", html);
        Assert.Contains("Showing 4 of 4 cameras.", html);

        // Nothing is chosen yet: no panel.
        Assert.DoesNotContain("class=\"uic-side\"", html);
    }

    [Fact]
    public async Task WithoutTheWorker_TheStatesAreNotKnown_NotOffline()
    {
        using var host = new Ui4PageHost("Admin", address: Address);
        host.Camera("Gate A");

        string html = Flat(await host.RenderAsync<Cameras>());

        Assert.Contains(">Status not known<", html);
        Assert.Contains("<span class=\"uic-tally-num\">1</span> status not known", html);
        Assert.DoesNotContain(">Offline since", html);
        Assert.DoesNotContain("</span> offline", html);
        Assert.DoesNotContain("Waiting for first picture", html);
    }

    [Fact]
    public async Task NoCameras_IsAnHonestEmptyState_WithTheWayToAddOne()
    {
        using var host = new Ui4PageHost("Admin", address: Address);

        string html = Flat(await host.RenderAsync<Cameras>());

        Assert.Contains(CamerasView.NoCamerasTitle, html);
        Assert.Contains(">" + CamerasView.AddFirstCamera + "</button>", html);
        Assert.DoesNotContain("role=\"table\"", html);
        Assert.DoesNotContain("uic-tally", html);   // no counts of nothing
    }

    // ---- deep links ------------------------------------------------------------------------------

    [Fact]
    public async Task ALink_WithCameraId_OpensThatCamera_AndItsInvestigation_WithAnEmptySearch()
    {
        using var host = new Ui4PageHost("Admin", address: Address);
        int gate = host.Camera("Gate A");
        host.Camera("Gate B");
        host.CameraHealth("Gate A");
        host.Banner.WorkerReporting();
        int amna = host.Person("Amna Riaz");
        host.Sighting("Gate A", amna, minute: 5);
        host.Sighting("Gate B", amna, minute: 6);

        host.Navigate(Address + "?cameraId=" + gate);
        string html = Flat(await host.RenderAsync<Cameras>());

        Assert.Contains("<section class=\"uic-side\" aria-label=\"Gate A\">", html);
        Assert.Contains("Investigation: Gate A", html);
        Assert.Contains("Last sightings", html);
        Assert.Contains("Amna Riaz", html);
        Assert.Matches(@"class=""uic-input cam-find""[^>]*value=""""", html);
        Assert.Contains("Showing 2 of 2 cameras.", html);   // the link chose a camera, it did not filter
        Assert.Contains($"href=\"/camera-matches?cameraId={gate}\"", html);
    }

    [Fact]
    public async Task ALink_ToACameraThatIsGone_SaysSo()
    {
        using var host = new Ui4PageHost("Admin", address: Address);
        host.Camera("Gate A");

        host.Navigate(Address + "?cameraId=999");
        string html = Flat(await host.RenderAsync<Cameras>());

        Assert.Contains(CamerasView.CameraGone, html);
        Assert.DoesNotContain("class=\"uic-side\"", html);
    }

    [Fact]
    public async Task ALink_WithQ_ChoosesTheCameraItNames_OrElseSearches()
    {
        using var host = new Ui4PageHost("Admin", address: Address);
        host.Camera("Main Gate [Group: Main Gates | Bldg: Gate House | Floor: Ground | Dept: Security]");
        host.Camera("Library");

        // The global search links by the shown name; the stored name works too.
        host.Navigate(Address + "?q=Main%20Gate");
        string named = Flat(await host.RenderAsync<Cameras>());
        Assert.Contains("<section class=\"uic-side\" aria-label=\"Main Gate\">", named);
        Assert.Matches(@"class=""uic-input cam-find""[^>]*value=""""", named);

        host.Navigate(Address + "?q=Gate%20House");
        string searched = Flat(await host.RenderAsync<Cameras>());
        Assert.DoesNotContain("class=\"uic-side\"", searched);
        Assert.Matches(@"class=""uic-input cam-find""[^>]*value=""Gate House""", searched);
        Assert.Contains("Showing 1 of 2 cameras.", searched);
        Assert.Contains(">" + CamerasView.ClearFilters + "</button>", searched);
    }

    [Fact]
    public async Task ALink_FromAnIncident_LeadsBack_AndSightingsCarryTheIncident()
    {
        using var host = new Ui4PageHost("Admin", address: Address);
        int gate = host.Camera("Gate A");
        int incident = host.Incident("Fence climbed");

        host.Navigate($"{Address}?q=Gate%20A&incidentId={incident}");
        string html = Flat(await host.RenderAsync<Cameras>());

        Assert.Contains("Opened from incident", html);
        Assert.Contains("Fence climbed", html);
        Assert.Contains($"href=\"/incidents?incidentId={incident}\">Back to incident</a>", html);
        Assert.Contains($"href=\"/camera-matches?cameraId={gate}&amp;incidentId={incident}\"", html);
        Assert.Contains("href=\"/alerts\">Open alerts</a>", html);
        Assert.Contains(">Edit camera</button>", html);

        host.Navigate($"{Address}?q=Gate%20Z&incidentId={incident}");
        Assert.Contains(CamerasView.IncidentCameraGone, await host.RenderAsync<Cameras>());
    }

    // ---- the panel ------------------------------------------------------------------------------

    [Fact]
    public async Task ThePanel_ShowsThePlaceAndTheFacts_ButNeverTheStoredNameOrAPassword()
    {
        using var host = new Ui4PageHost("Admin", address: Address);
        int gate = host.Db.SaveCamera(new CameraDevice
        {
            Name = "Main Gate [Group: Main Gates | Bldg: Gate House | Floor: Ground | Dept: Security]",
            Source = "rtsp://192.0.2.10:554/cam/realmonitor?channel=1&subtype=0",
            Enabled = true, Purpose = "Both", Direction = "Entry",
            OperationalPurpose = CameraOperationalPurpose.AiEntryExit, IsEntryExitSource = true
        });

        host.Navigate(Address + "?cameraId=" + gate);
        string html = Flat(await host.RenderAsync<Cameras>());

        Assert.Contains("<h2 class=\"uic-side-h\">Main Gate</h2><div class=\"uic-side-line\">Gate House &#xB7; Ground &#xB7; Main Gates &#xB7; Security</div>", html);
        Assert.DoesNotContain("[Group:", html);
        Assert.Contains("<dt>Watches for</dt><dd>Faces &#x2B; plates</dd>", html);
        Assert.Contains("<dt>Connection</dt><dd>Network camera</dd>", html);
        Assert.Contains("<dt>Account</dt><dd>None saved</dd>", html);
        // The rarer settings are in a closed part; its note says what they are.
        Assert.Contains("<span class=\"uic-extra-note\">Gate counting (entry and exit) &#xB7; Entry &#xB7; counts as entry and exit</span>", html);
        Assert.DoesNotContain("<dt>Door controller</dt>", html);
        Assert.Contains(CamerasView.NoPictureYet, html);

        // The actions that were on the old page are all here, the rarer ones in the "..." menu.
        Assert.Contains(">Test connection</button>", html);
        Assert.Contains(">Edit</button>", html);
        Assert.Contains($"href=\"/camera-matches?cameraId={gate}\">Sightings</a>", html);
        Assert.Contains("aria-label=\"More actions for Main Gate\"", html);
        Assert.Contains(">Refresh</button>", html);
        Assert.Contains(">&#x2B; Add camera</button>", html);

        string page = Ui4PageHost.Source("CampusGuard.Web", "Components", "Pages", "Cameras.razor");
        foreach (string entry in new[] { "new(\"Investigation\"", "new(\"Turn off\"", "new(\"Turn on\"", "new(\"Remove\"" })
            Assert.Contains(entry, page);
    }

    // ---- words ------------------------------------------------------------------------------------

    [Fact]
    public void EveryState_HasAHelpLine_ThatSaysWhatToDo()
    {
        DateTime now = DateTime.Now;
        CameraRow Row(CameraTileState state, DateTime? lastFrame = null) => new(
            new CameraDto(1, "Gate A", "rtsp://192.0.2.1/live", true, false, "Entry", "Face"),
            CameraPlace.Parse("Gate A"), state, null,
            lastFrame == null ? null : new DeviceHealth { DeviceId = "Gate A", LastFrameUtc = lastFrame }, 0, null);

        Assert.Null(CamerasView.HelpLine(Row(CameraTileState.Online), now));
        Assert.StartsWith("Connecting to this camera.", CamerasView.HelpLine(Row(CameraTileState.Waiting), now));
        Assert.StartsWith("No picture since ", CamerasView.HelpLine(Row(CameraTileState.Offline, DateTime.UtcNow.AddMinutes(-9)), now));
        Assert.StartsWith("This camera has not sent a picture.", CamerasView.HelpLine(Row(CameraTileState.Offline), now));
        Assert.Contains("Test connection", CamerasView.HelpLine(Row(CameraTileState.NotResponding), now));
        Assert.Contains("Vision Worker", CamerasView.HelpLine(Row(CameraTileState.Unknown), now));
        Assert.StartsWith("Turned off.", CamerasView.HelpLine(Row(CameraTileState.TurnedOff), now));
    }

    [Fact]
    public void TheTest_IsReportedInPlainWords_NeverTheValidatorsText()
    {
        static RtspValidationResult Failed(string message) => new(false, message, 0, 0, "");

        Assert.Equal("Connected. Picture 2688 x 1520.",
            CamerasView.TestResult(new RtspValidationResult(true, "Connected", 2688, 1520, "h264"), false, null));
        Assert.Equal("The camera refused the account or password.",
            CamerasView.TestResult(Failed("Authentication failed (invalid credentials)"), false, null));
        Assert.Equal("The address was not found on the camera (404).",
            CamerasView.TestResult(Failed("RTSP path not found (404)"), false, null));
        Assert.Equal("The camera did not answer. Check the address and that the PC can reach it.",
            CamerasView.TestResult(Failed("Connection failed (host unreachable or invalid RTSP port)."), false, null));
        Assert.Equal("The saved password cannot be read. Type the camera's password again.",
            CamerasView.TestResult(Failed("The stored camera credential cannot be read with this key ring. Re-enter the camera password."), false, null));
        Assert.StartsWith("USB camera 1 did not open.", CamerasView.TestResult(Failed("Connection failed"), true, "1"));
    }

    // ---- the form's rules --------------------------------------------------------------------------

    [Fact]
    public void APlace_IsReadFromTheStoredName_AndWrittenBackTheSameWay()
    {
        var place = CameraPlace.Parse("Main Gate [Group: Main Gates | Bldg: Gate House | Floor: Ground | Dept: Security]");
        Assert.Equal(("Main Gate", "Main Gates", "Gate House", "Ground", "Security"),
            (place.DisplayName, place.Group, place.Building, place.Floor, place.Department));
        Assert.Equal("Main Gate [Group: Main Gates | Bldg: Gate House | Floor: Ground | Dept: Security]", place.Compose());

        // No place: nothing is made up.
        var plain = CameraPlace.Parse("Library");
        Assert.True(plain.IsEmpty);
        Assert.Equal("Library", plain.Compose());
        Assert.Equal("", plain.Line);

        // Every key is written once any part is set, so the readers elsewhere still find "[Group:".
        Assert.Equal("Gate [Group:  | Bldg: Block A | Floor:  | Dept: ]", new CameraPlace("Gate", "", "Block A", "", "").Compose());
    }

    [Fact]
    public void ANewCamera_NeedsName_Address_Building_AndFloor_InPlainWords()
    {
        var form = CameraForm.New();
        var errors = form.Errors([]);

        Assert.Equal("Type the camera's name.", errors[CameraForm.FieldName]);
        // UI-PLAN P4b: a new network camera is asked by brand and IP; the full address is one link away
        // and keeps its own rule.
        Assert.Equal(CameraForm.IpMissing, errors[CameraForm.FieldIp]);
        var full = CameraForm.New();
        full.TypeFullAddress();
        Assert.StartsWith("Type the camera's address", full.Errors([])[CameraForm.FieldAddress]);
        Assert.Equal("Type the building.", errors[CameraForm.FieldBuilding]);
        Assert.Equal("Type the floor or zone.", errors[CameraForm.FieldFloor]);
        Assert.False(errors.ContainsKey(CameraForm.FieldGroup));

        form.Name = "Gate | 2";
        form.SetAddress("192.0.2.10");
        form.Building = "Block A";
        form.Floor = "Ground";
        errors = form.Errors([]);
        Assert.Equal("A name cannot contain [ ] | or :.", errors[CameraForm.FieldName]);
        Assert.Contains("Find on network", errors[CameraForm.FieldAddress]);

        form.Name = "Gate 2";
        form.SetAddress("rtsp://192.0.2.10:554/live");
        Assert.Empty(form.Errors([]));
        Assert.Equal("Another camera already has this name and place.",
            form.Errors(["Gate 2 [Group:  | Bldg: Block A | Floor: Ground | Dept: ]"])[CameraForm.FieldName]);
    }

    [Fact]
    public void AnAccountInTheAddress_MovesToItsOwnFields()
    {
        var form = CameraForm.New();
        string typed = "rtsp://" + "viewer" + ":" + "not-a-real-one" + "@192.0.2.10:554/live";

        form.SetAddress(typed);

        Assert.Equal("rtsp://192.0.2.10:554/live", form.Address);
        Assert.Equal("viewer", form.Account);
        Assert.Equal("not-a-real-one", form.Password);
        Assert.DoesNotContain("@", form.Source);
    }

    [Fact]
    public void Saving_TestsTheConnection_OnlyWhenTheConnectionChanged()
    {
        var stored = new CameraDto(7, "Gate A [Group: Main Gates | Bldg: Gate House | Floor: Ground | Dept: Security]",
            "rtsp://192.0.2.10:554/live", true, false, "Entry", "Face", HasCredential: true);

        var form = CameraForm.Edit(stored, savedAccount: "viewer");
        Assert.False(form.SaveNeedsTest);       // a new name or role saves at once

        form.Floor = "First";
        Assert.False(form.SaveNeedsTest);
        Assert.True(form.Renames);
        Assert.Equal("Gate A [Group: Main Gates | Bldg: Gate House | Floor: First | Dept: Security]", form.StoredName());

        form.SetAddress("rtsp://192.0.2.11:554/live");
        Assert.True(form.SaveNeedsTest);        // a new address must pass the test first
        form.MarkTestPassed();
        Assert.False(form.SaveNeedsTest);
        form.Password = "changed";
        Assert.True(form.SaveNeedsTest);        // and so must a new password

        var fresh = CameraForm.New();
        Assert.True(fresh.SaveNeedsTest);       // a new camera always does
    }

    [Fact]
    public void AnEdit_KeepsTheStoredNameVerbatim_AndNeverForcesAPlaceOnACameraWithoutOne()
    {
        // An older stored name with three keys is kept exactly as it is when nothing changed.
        var older = CameraForm.Edit(new CameraDto(3, "Hostel Gate [Group: Hostels | Bldg: H1 | Floor: Ground]",
            "rtsp://192.0.2.12/live", true, false, "Entry", "Face"), "");
        Assert.Equal("Hostel Gate [Group: Hostels | Bldg: H1 | Floor: Ground]", older.StoredName());
        Assert.False(older.Renames);

        // A camera stored without a place can be saved without one.
        var plain = CameraForm.Edit(new CameraDto(4, "Library", "0", true, false, "Entry", "Face"), "");
        Assert.True(plain.IsUsb);
        Assert.Empty(plain.Errors([]));
        Assert.Equal("Library", plain.StoredName());
    }

    [Fact]
    public void ARole_AsksForWhatItNeeds()
    {
        var form = CameraForm.New();
        form.Name = "Gate";
        form.SetAddress("rtsp://192.0.2.10/live");
        form.Building = "Gate House";
        form.Floor = "Ground";

        form.SetRole(CameraOperationalPurpose.RestrictedArea);
        Assert.Equal("Choose the restricted area this camera protects.", form.Errors([])[CameraForm.FieldArea]);

        form.SetRole(CameraOperationalPurpose.AccessVerification);
        Assert.Equal("Type the card reader this camera watches.", form.Errors([])[CameraForm.FieldReader]);
        form.CardReader = "AP-01";
        Assert.Empty(form.Errors([]));
        Assert.Equal("AP-01", form.ToDto().AssociatedAccessPointId);

        form.SetRole(CameraOperationalPurpose.Anpr);
        Assert.True(CamerasView.WatchesPlates(form.WatchesFor));
        Assert.Equal("", form.ToDto().AssociatedAccessPointId);   // a role's extra field goes only with that role
        Assert.True(CameraForm.MoreSettingsFields.Contains(CameraForm.FieldReader));
    }

    // UI-PLAN P4, the owner's note: on a new camera "Type the camera's name." showed in red
    // before anything was typed. An error shows after Save, Test, or leaving a field once the
    // person has changed something in the form.
    [Fact]
    public void ANewForm_ShowsNoErrorUntilThePersonTypesSavesOrTests()
    {
        string editor = File.ReadAllText(Path.Combine(SolutionRoot(), "CampusGuard.Web", "Components", "Pages", "CameraEditor.razor")).Replace("\r\n", "\n");

        Assert.Contains("(_submitted || _touched.Contains(field)) && Errors.TryGetValue(field, out string? words) ? words : null;", editor);
        Assert.Matches(@"private void Touch\(string field\)\s*\{\s*if \(_dirty\)\s*_touched\.Add\(field\);\s*\}", editor);
        Assert.Matches(@"private async Task StartAsync\(\)\s*\{\s*_touched\.Clear\(\);[\s\S]*?_submitted = _dirty = ", editor);

        // The rule itself still finds the empty name: it only waits to say so.
        Assert.Equal("Type the camera's name.", CameraForm.New().Errors([])[CameraForm.FieldName]);
    }

    private static string SolutionRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "CampusGuard.slnx")))
            directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("CampusGuard.slnx was not found above the test folder.");
    }
}
