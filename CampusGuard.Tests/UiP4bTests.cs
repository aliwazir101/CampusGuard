using System.Text.RegularExpressions;
using CampusGuard.Core.Application.Alerts;
using CampusGuard.Core.Application.Cameras;
using CampusGuard.Core.Application.Cameras.Queries;
using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Application.Dashboard;
using CampusGuard.Core.Application.Persons;
using CampusGuard.Core.Application.Persons.Commands;
using CampusGuard.Core.Application.SystemHealth;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Hardware;
using CampusGuard.Web.Components.Common;
using CampusGuard.Web.Components.Pages;
using CampusGuard.Web.Components.UI;
using Xunit;

namespace CampusGuard.Tests;

/// <summary>
/// UI-PLAN P4b, the owner's rehearsal notes (2026-12-12): the camera form by brand and IP,
/// the template dialog's quality rule and look, Live's "Needs attention" from the shared
/// camera state, and enrolment check steps that follow the refusal's reason.
/// Addresses are 192.0.2.x (documentation range) only.
/// </summary>
public sealed class UiP4bTests
{
    private const string DahuaMain = "rtsp://192.0.2.10:554/cam/realmonitor?channel=1&subtype=0";
    private const string HikSub = "rtsp://192.0.2.11:554/Streaming/Channels/102";

    // ---- the address builder and parser --------------------------------------------------

    [Fact]
    public void TheBuilder_WritesTheOwnersPatterns()
    {
        Assert.Equal(DahuaMain, CameraBrandAddress.Build(new(CameraAddressFamily.Dahua, "192.0.2.10", 554, 1, CameraStreamChoice.Main)));
        Assert.Equal("rtsp://192.0.2.10:554/cam/realmonitor?channel=4&subtype=1",
            CameraBrandAddress.Build(new(CameraAddressFamily.Dahua, "192.0.2.10", 554, 4, CameraStreamChoice.Sub)));
        Assert.Equal("rtsp://192.0.2.11:554/Streaming/Channels/101",
            CameraBrandAddress.Build(new(CameraAddressFamily.Hikvision, "192.0.2.11", 554, 1, CameraStreamChoice.Main)));
        Assert.Equal(HikSub, CameraBrandAddress.Build(new(CameraAddressFamily.Hikvision, "192.0.2.11", 554, 1, CameraStreamChoice.Sub)));
        Assert.Equal("rtsp://192.0.2.11:8554/Streaming/Channels/1201",
            CameraBrandAddress.Build(new(CameraAddressFamily.Hikvision, "192.0.2.11", 8554, 12, CameraStreamChoice.Main)));

        Assert.Null(CameraBrandAddress.TryBuild(CameraAddressFamily.Dahua, "192.0.2", "1", CameraStreamChoice.Main, "554"));
        Assert.Null(CameraBrandAddress.TryBuild(CameraAddressFamily.Dahua, "192.0.2.10", "0", CameraStreamChoice.Main, "554"));
        Assert.Null(CameraBrandAddress.TryBuild(CameraAddressFamily.Dahua, "192.0.2.10", "1", CameraStreamChoice.Main, "70000"));
    }

    [Theory]
    [InlineData(DahuaMain, CameraAddressFamily.Dahua, 1, CameraStreamChoice.Main, 554)]
    [InlineData(HikSub, CameraAddressFamily.Hikvision, 1, CameraStreamChoice.Sub, 554)]
    [InlineData("rtsp://192.0.2.12:8554/Streaming/Channels/1001", CameraAddressFamily.Hikvision, 10, CameraStreamChoice.Main, 8554)]
    [InlineData("rtsp://192.0.2.13:554/cam/realmonitor?channel=16&subtype=1", CameraAddressFamily.Dahua, 16, CameraStreamChoice.Sub, 554)]
    public void TheParser_ReadsBackEveryBuiltAddress(string address, CameraAddressFamily family, int channel, CameraStreamChoice stream, int port)
    {
        var parts = CameraBrandAddress.Parse(address);

        Assert.NotNull(parts);
        Assert.Equal((family, channel, stream, port), (parts!.Family, parts.Channel, parts.Stream, parts.Port));
        Assert.Equal(address, CameraBrandAddress.Build(parts));
    }

    [Theory]
    [InlineData("rtsp://192.0.2.10/cam/realmonitor?channel=1&subtype=0")]           // no port
    [InlineData("rtsp://camera.example:554/cam/realmonitor?channel=1&subtype=0")]   // a host name
    [InlineData("RTSP://192.0.2.10:554/cam/realmonitor?channel=1&subtype=0")]       // not as the form writes it
    [InlineData("rtsp://192.0.2.010:554/cam/realmonitor?channel=1&subtype=0")]      // a leading zero
    [InlineData("rtsp://192.0.2.10:554/cam/realmonitor?channel=0&subtype=0")]
    [InlineData("rtsp://192.0.2.10:554/cam/realmonitor?channel=1&subtype=0&unicast=true")]
    [InlineData("rtsp://192.0.2.10:554/Streaming/Channels/103")]
    [InlineData("rtsp://192.0.2.10:554/live")]
    [InlineData("http://192.0.2.10/video.mjpg")]
    [InlineData("0")]
    [InlineData("")]
    public void AnyOtherAddress_StaysTheFullAddress(string address)
    {
        Assert.Null(CameraBrandAddress.Parse(address));
    }

    [Fact]
    public void AnAccountInTheAddress_IsNeverReadAsParts()
    {
        string withAccount = "rtsp://" + "viewer" + ":" + "not-a-real-one" + "@192.0.2.10:554/cam/realmonitor?channel=1&subtype=0";
        Assert.Null(CameraBrandAddress.Parse(withAccount));

        // A found address with an account moves the account out first, then reads the parts.
        var form = CameraForm.New();
        form.UseFoundAddress(withAccount);
        Assert.True(form.UsesBrand);
        Assert.Equal("viewer", form.Account);
        Assert.Equal(DahuaMain, form.Source);
        Assert.DoesNotContain("@", form.Source);
    }

    // ---- the form ----------------------------------------------------------------------

    [Fact]
    public void ANewNetworkCamera_IsAskedByBrandAndIp_AndTheAppBuildsTheAddress()
    {
        var form = CameraForm.New();
        Assert.True(form.UsesBrand);
        Assert.Equal(CameraForm.NotSure, form.Brand);
        Assert.Equal(["Dahua", "CP Plus", "Hikvision", "Not sure"], CameraForm.Brands);
        Assert.Equal(("1", CameraStreamChoice.Main, "554"), (form.Channel, form.Stream, form.Port));

        form.Ip = "192.0.2.10";
        Assert.Equal("", form.Source);                      // "Not sure": the test finds the brand
        Assert.Equal(DahuaMain, form.AddressFor(CameraAddressFamily.Dahua));

        form.SetBrand(CameraForm.Dahua);
        Assert.Equal(DahuaMain, form.Source);
        form.SetBrand(CameraForm.CpPlus);
        Assert.Equal(DahuaMain, form.Source);               // CP Plus uses Dahua's address
        form.SetBrand(CameraForm.Hikvision);
        form.Stream = CameraStreamChoice.Sub;
        Assert.Equal("rtsp://192.0.2.10:554/Streaming/Channels/102", form.Source);

        form.Name = "Gate";
        form.Building = "Gate House";
        form.Floor = "Ground";
        Assert.Empty(form.Errors([]));
        Assert.Equal(form.Source, form.ToDto().Source);
    }

    [Fact]
    public void TheBrandFields_SayWhatIsWrong_AndThePortErrorOpensMoreSettings()
    {
        var form = CameraForm.New();
        form.Ip = "192.0.2";
        form.Channel = "0";
        form.Port = "port";
        var errors = form.Errors([]);

        Assert.StartsWith("Type the IP address as four numbers with dots", errors[CameraForm.FieldIp]);
        Assert.StartsWith("Type the channel: 1", errors[CameraForm.FieldChannel]);
        Assert.StartsWith("Type the RTSP port: 554", errors[CameraForm.FieldPort]);
        Assert.Contains(CameraForm.FieldPort, CameraForm.MoreSettingsFields);
        Assert.False(errors.ContainsKey(CameraForm.FieldAddress));
    }

    [Fact]
    public void Editing_ACameraInABrandPattern_ShowsItsParts_AndChangesNothingUntilTyped()
    {
        var stored = new CameraDto(7, "Gate A", HikSub, true, false, "Entry", "Face", HasCredential: true);
        var form = CameraForm.Edit(stored, savedAccount: "viewer");

        Assert.True(form.UsesBrand);
        Assert.Equal((CameraForm.Hikvision, "192.0.2.11", "1", CameraStreamChoice.Sub, "554"),
            (form.Brand, form.Ip, form.Channel, form.Stream, form.Port));
        Assert.Equal(HikSub, form.Source);
        Assert.False(form.SaveNeedsTest);

        form.Stream = CameraStreamChoice.Main;
        Assert.True(form.SaveNeedsTest);                    // a new address is tested first
        form.Stream = CameraStreamChoice.Sub;
        Assert.False(form.SaveNeedsTest);

        // Any other address keeps the full Address field.
        var other = CameraForm.Edit(new CameraDto(8, "Yard", "rtsp://192.0.2.12:554/live", true, false, "Entry", "Face"), "");
        Assert.False(other.UsesBrand);
        Assert.Equal("rtsp://192.0.2.12:554/live", other.Source);
    }

    [Fact]
    public void TheFullAddress_IsOneLinkAway_AndBackAgain()
    {
        var form = CameraForm.New();
        form.SetBrand(CameraForm.Dahua);
        form.Ip = "192.0.2.10";

        form.TypeFullAddress();
        Assert.False(form.UsesBrand);
        Assert.Equal(DahuaMain, form.Address);
        Assert.Equal(DahuaMain, form.Source);

        form.UseBrandFields();
        Assert.True(form.UsesBrand);
        Assert.Equal(DahuaMain, form.Source);

        // With "Not sure", the typed IP goes along.
        var unsure = CameraForm.New();
        unsure.Ip = "192.0.2.14";
        unsure.TypeFullAddress();
        Assert.Equal("192.0.2.14", unsure.Address);

        unsure.UseBrandFields();
        Assert.Equal("192.0.2.14", unsure.Ip);

        var found = CameraForm.New();
        found.BrandFound(CameraAddressFamily.Hikvision);
        Assert.Equal(CameraForm.Hikvision, found.Brand);
        found.BrandFound(CameraAddressFamily.Dahua);
        Assert.Equal(CameraForm.Dahua, found.Brand);
    }

    [Fact]
    public void FindOnNetwork_OnAnEmptyForm_LeavesNoRedLine()
    {
        string editor = Ui4PageHost.Source("CampusGuard.Web", "Components", "Pages", "CameraEditor.razor").Replace("\r\n", "\n");

        Assert.Matches(@"private async Task FindAsync\(\)\s*\{\s*if \(_form\.IsUsb\) return;[\s\S]*?if \(ip\.Length == 0\) _touched\.Remove\(field\);", editor);
        Assert.Contains("Type the full address instead", editor);
        Assert.Contains("if (_form.UsesBrand)\n                {\n                    await FillByBrandAsync();", editor);
    }

    // ---- "Not sure": Dahua, then Hikvision -------------------------------------------------

    private static RtspValidationResult Ok() => new(true, "Connected", 2688, 1520);

    private static RtspValidationResult Failed(string message) => new(false, message);

    [Fact]
    public async Task NotSure_StopsAtTheFirstAddressThatOpens_AndNamesTheBrand()
    {
        var tried = new List<CameraAddressFamily>();
        var outcome = await CameraBrandProbe.RunAsync(family =>
        {
            tried.Add(family);
            return Task.FromResult(family == CameraAddressFamily.Hikvision ? Ok() : Failed("Connection failed (host unreachable or invalid RTSP port)."));
        });

        Assert.Equal([CameraAddressFamily.Dahua, CameraAddressFamily.Hikvision], tried);
        Assert.Equal(CameraAddressFamily.Hikvision, outcome.Found);
        Assert.Equal("Found: a Hikvision camera. Connected. Picture 2688 x 1520.", CameraBrandProbe.Words(outcome));

        tried.Clear();
        outcome = await CameraBrandProbe.RunAsync(family => { tried.Add(family); return Task.FromResult(Ok()); });
        Assert.Equal([CameraAddressFamily.Dahua], tried);
        Assert.Equal("Found: a Dahua / CP Plus camera. Connected. Picture 2688 x 1520.", CameraBrandProbe.Words(outcome));
    }

    [Fact]
    public async Task NotSure_StopsWhenTheAccountIsRefused_SoTheCameraIsNotHammered()
    {
        int calls = 0;
        var outcome = await CameraBrandProbe.RunAsync(_ =>
        {
            calls++;
            return Task.FromResult(Failed("Authentication failed (invalid credentials)"));
        });

        Assert.Equal(1, calls);
        Assert.Null(outcome.Found);
        Assert.Equal("The camera refused the account or password. " + CameraBrandProbe.LockoutNote, CameraBrandProbe.Words(outcome));

        outcome = await CameraBrandProbe.RunAsync(_ => Task.FromResult(Failed("RTSP path not found (404)")));
        Assert.Equal("The address was not found on the camera (404). " + CameraBrandProbe.NeitherOpened, CameraBrandProbe.Words(outcome));
    }

    // ---- the template dialog ---------------------------------------------------------------

    private static CameraTemplateAssessment Assessment(CameraTemplateOutcome outcome, string code, params TemplateQualityIssue[] issues) =>
        new(outcome, code, "", 1, "", FaceTemplateSourceKinds.AccessLog, 1, "",
            new TemplateQualityResult(40, issues.Length == 0, issues, 90, 0.9, 120, null), 0, null, null, 0.55, 0, 5, null);

    [Fact]
    public void AListedQualityProblem_TurnsAddOff_WithTheOwnersLine()
    {
        var turned = Assessment(CameraTemplateOutcome.Rejected, CameraTemplateCodes.QualityRejected,
            new TemplateQualityIssue("TurnedSideways", "the face is turned too far to the side; a frontal face is needed"));

        Assert.True(CameraTemplateDialog.QualityStopsAdd(turned));
        Assert.False(CameraTemplateDialog.QualityStopsAdd(Assessment(CameraTemplateOutcome.Accepted, CameraTemplateCodes.Ok)));
        Assert.Equal("Choose a picture where the face looks at the camera.", CameraTemplateDialog.QualityAdvice);

        string source = Ui4PageHost.Source("CampusGuard.Web", "Components", "Common", "CameraTemplateDialog.razor");
        Assert.Contains("<div class=\"ctd-advice\">@QualityAdvice</div>", source);
        Assert.Contains("<EvidencePicture Large=\"true\"", source);
        Assert.DoesNotContain("<img", source);
        Assert.DoesNotContain("ctd-backdrop", source);
        Assert.DoesNotMatch(@"<(p|small)\b", source);
    }

    [Fact]
    public void TheTemplateDialogsSheet_IsOnTheTokens_ForLightAndDark()
    {
        string sheet = Regex.Replace(Ui4PageHost.Source("CampusGuard.Web", "Components", "Common", "CameraTemplateDialog.razor.css"), @"/\*.*?\*/", "", RegexOptions.Singleline);
        string shell = Ui4PageHost.Source("CampusGuard.Web", "wwwroot", "css", "campusguard-ui1-shell.css");

        Assert.DoesNotMatch(@"#[0-9a-fA-F]{3,8}\b", sheet);
        Assert.DoesNotMatch(@"\b(rgb|rgba|hsl|hsla)\(", sheet);
        Assert.DoesNotContain("!important", sheet);
        Assert.Contains("outline: 3px solid var(--ui-focus);", sheet);
        foreach (Match size in Regex.Matches(sheet, @"font-size:\s*([^;]+);"))
            Assert.StartsWith("var(--ui-size-", size.Groups[1].Value.Trim());
        foreach (Match corner in Regex.Matches(sheet, @"border-radius:\s*([^;]+);"))
            Assert.True(corner.Groups[1].Value.Trim() is "0" || corner.Groups[1].Value.Trim().StartsWith("var(--ui-radius", StringComparison.Ordinal));
        foreach (Match token in Regex.Matches(sheet, @"var\((--ui-[a-z0-9-]+)"))
            Assert.True(shell.Contains(token.Groups[1].Value + ":", StringComparison.Ordinal), token.Groups[1].Value);

        string markup = Ui4PageHost.Source("CampusGuard.Web", "Components", "Common", "CameraTemplateDialog.razor");
        foreach (Match m in Regex.Matches(markup, @"class=""([^""@]*)"""))
            foreach (string name in m.Groups[1].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                foreach (string word in UiClassNameRules.RepaintedWords)
                    Assert.False(name.Contains(word, StringComparison.Ordinal), $"{name} contains {word}");
    }

    // ---- Live: "Needs attention" -----------------------------------------------------------

    private static readonly DateTime NowUtc = new(2026, 12, 9, 12, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime NowLocal = NowUtc.ToLocalTime();

    private static CameraTile Tile(int id, string name, CameraTileState state, DateTime? lastFrameUtc = null) =>
        new(new CameraFactsDto(id, name, name, "Face",
            new DeviceHealth { DeviceId = name, DeviceType = "Camera", LastFrameUtc = lastFrameUtc }, 0, null), state, null);

    [Fact]
    public void ACameraThatIsNotAnswering_GetsALine_AndAllClearIsOnlyForNothingAtAll()
    {
        var list = NeedsAttention.Build([], [], NowLocal, [Tile(3, "Test Gate", CameraTileState.NotResponding, NowUtc.AddMinutes(-4))]);

        var item = Assert.Single(list.Shown);
        string since = NowUtc.AddMinutes(-4).ToLocalTime().ToString("HH:mm");
        Assert.Equal($"Test Gate is not answering since {since}", item.Title);
        Assert.Equal(NeedsAttention.NotAnsweringLine, item.Line);
        Assert.Equal((3, CameraTileState.NotResponding, AlertSeverity.Medium), (item.CameraId, item.CameraState, item.Severity));
        Assert.Equal(Tone.Warning, LiveView.ToneOf(item));
        Assert.Equal(Tone.Warning, LiveView.CountTone(list));

        var waiting = Assert.Single(NeedsAttention.Build([], [], NowLocal, [Tile(4, "New Gate", CameraTileState.Waiting)]).Shown);
        Assert.Equal("New Gate has not sent a picture yet", waiting.Title);
        Assert.Equal(Tone.Info, LiveView.ToneOf(waiting));

        // Online, turned off and not known add nothing: then it is all clear.
        var calm = NeedsAttention.Build([], [], NowLocal,
            [Tile(5, "Yard", CameraTileState.Online), Tile(6, "Old", CameraTileState.TurnedOff), Tile(7, "Lab", CameraTileState.Unknown)]);
        Assert.Equal(0, calm.Total);
        Assert.Equal(Tone.Neutral, LiveView.CountTone(calm));
    }

    [Fact]
    public void AnOfflineCamera_IsListedOnce_AndOpensThatCamera()
    {
        var banner = new HealthBannerItem(HealthBannerSeverity.Critical, HealthEpisodeKind.CameraOffline, "Gate B",
            "Camera Gate B offline", "", NowUtc.AddMinutes(-12));
        var list = NeedsAttention.Build([], [banner], NowLocal, [Tile(9, "Gate B", CameraTileState.Offline)]);

        var item = Assert.Single(list.Shown);
        Assert.Equal("Gate B is offline", item.Title);
        Assert.Equal(Tone.Danger, LiveView.ToneOf(item));

        var admin = LiveView.ActionOf(item, AccessControl.Admin);
        Assert.Equal(("Open camera", "/cameras?cameraId=9"), (admin.Label, admin.Href));
        Assert.Equal(LiveView.TellSupervisor, LiveView.ActionOf(item, AccessControl.Operator).Label);
        Assert.Null(LiveView.ActionOf(item, AccessControl.Viewer).Href);
    }

    // ---- the enrolment check's steps ---------------------------------------------------------

    [Fact]
    public void AnEnrolmentCheck_HasTheStepsOfItsReason()
    {
        string noFace = "Enrollment for 'Grey Test' (registration TEST-0007) was blocked: photo 'grey.jpg' failed enrollment validation: " +
                        EnrollmentScreeningProblem.NoClearFaceMessage;
        Assert.Equal(EnrolmentCheckReason.PhotoRefused, AlertGuidance.EnrolmentReasonOf(noFace));
        Assert.Equal("The photo was not saved. Take a new photo from 1 to 1.5 m, head and shoulders.",
            AlertGuidance.Steps(AlertKind.EnrolmentScreening, noFace)[0]);

        string duplicate = "Enrollment for 'A' (registration R1) blocked by face screening: photo 'a.jpg' matches 'B'.";
        Assert.Equal(EnrolmentCheckReason.PossibleDuplicate, AlertGuidance.EnrolmentReasonOf(duplicate));
        Assert.Equal(AlertGuidance.Steps(AlertKind.EnrolmentScreening), AlertGuidance.Steps(AlertKind.EnrolmentScreening, duplicate));
        Assert.Equal("Open both people in People and compare their photos.", AlertGuidance.Steps(AlertKind.EnrolmentScreening, duplicate)[0]);

        Assert.Equal(EnrolmentCheckReason.CheckDidNotRun,
            AlertGuidance.EnrolmentReasonOf("Enrollment for 'A' was blocked because face screening could not run: models missing"));

        // Other kinds keep their steps whatever the message says.
        Assert.Equal(AlertGuidance.Steps(AlertKind.CameraOffline), AlertGuidance.Steps(AlertKind.CameraOffline, noFace));
        foreach (var reason in Enum.GetValues<EnrolmentCheckReason>())
            Assert.InRange(AlertGuidance.Steps(reason).Count, 2, 4);

        // The page reads the steps through AlertsView: its markup never reads the stored message.
        string alerts = Ui4PageHost.Source("CampusGuard.Web", "Components", "Pages", "Alerts.razor");
        Assert.Contains("@foreach (string step in AlertsView.StepsOf(item))", alerts);
        string view = Ui4PageHost.Source("CampusGuard.Web", "Components", "Pages", "AlertsView.cs");
        Assert.Contains("AlertGuidance.Steps(item.Reading.Kind, item.Alert.Message)", view);
    }
}
