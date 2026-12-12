using System.Text.RegularExpressions;
using CampusGuard.Core.Application.Activity;
using CampusGuard.Core.Application.Activity.Queries;
using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Domain.Common;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Web.Components.Pages;
using CampusGuard.Web.Components.UI;
using CampusGuard.Web.Navigation;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CampusGuard.Tests;

/// <summary>
/// UI-2: the All activity page (<c>/activity</c>). Its small rules live in
/// <see cref="ActivityView"/> and are tested directly: colours, links by
/// role, the alert box, chips and texts. The page's own contract (route,
/// permission, no markup of its own for the shared parts, no score on a
/// card) and its menu place are read from the sources and the menu model.
/// </summary>
public class Ui2ActivityPageTests
{
    private static readonly DateTime Now = new(2026, 12, 9, 14, 30, 0, DateTimeKind.Local);

    // ---- colour: one colour, one meaning -------------------------------

    [Theory]
    [InlineData(ActivityOutcome.Recognised, Tone.Success)]       // WATCH-1: green
    [InlineData(ActivityOutcome.UnknownPerson, Tone.Neutral)]    // WATCH-1: neutral grey (normal at a mall)
    [InlineData(ActivityOutcome.NeedsReview, Tone.Warning)]
    [InlineData(ActivityOutcome.IdentityUnverified, Tone.Warning)]
    [InlineData(ActivityOutcome.Watchlist, Tone.Danger)]
    [InlineData(ActivityOutcome.WatchlistPlate, Tone.Danger)]
    [InlineData(ActivityOutcome.Denied, Tone.Danger)]
    [InlineData(ActivityOutcome.PlateRead, Tone.Plate)]
    [InlineData(ActivityOutcome.EntryGranted, Tone.Success)]
    [InlineData(ActivityOutcome.Exit, Tone.Exit)]
    [InlineData(ActivityOutcome.AuthorityRevoked, Tone.Device)]
    public void EveryOutcome_HasItsColour(ActivityOutcome outcome, Tone tone)
    {
        Assert.Equal(tone, ActivityView.ToneOf(outcome));
    }

    [Fact]
    public void TheColourTable_CoversEveryOutcome_AndEveryDeviceHasAnIconAndAWord()
    {
        var covered = typeof(Ui2ActivityPageTests).GetMethod(nameof(EveryOutcome_HasItsColour))!
            .GetCustomAttributesData()
            .Where(attribute => attribute.AttributeType == typeof(InlineDataAttribute))
            .Select(attribute => (ActivityOutcome)(int)((IReadOnlyCollection<System.Reflection.CustomAttributeTypedArgument>)
                attribute.ConstructorArguments[0].Value!).First().Value!)
            .ToHashSet();
        Assert.Equal(Enum.GetValues<ActivityOutcome>().ToHashSet(), covered);

        foreach (var kind in Enum.GetValues<ActivityDeviceKind>())
        {
            Assert.StartsWith("M", ActivityView.DeviceIcon(kind));
            Assert.False(string.IsNullOrWhiteSpace(ActivityView.DeviceKindLabel(kind)));
        }
        Assert.Equal(
            Enum.GetValues<ActivityDeviceKind>().Length,
            Enum.GetValues<ActivityDeviceKind>().Select(ActivityView.DeviceIcon).Distinct().Count());
    }

    // ---- links: only where the role may go -----------------------------

    [Theory]
    [InlineData(AccessControl.Admin, true)]
    [InlineData(AccessControl.Operator, true)]
    [InlineData(AccessControl.Viewer, false)]
    [InlineData("", false)]
    public void CreateIncident_IsForAdminAndOperatorOnly(string role, bool offered)
    {
        var links = ActivityView.Links(Person(), role);

        Assert.Equal(offered, links.Any(link => link.Label == "Create incident"));
        if (offered)
            Assert.Contains(links, link => link.Href == "/incidents?accessLogId=41");
    }

    [Fact]
    public void AKnownPerson_GetsOpenPerson_ByRegistrationNumber()
    {
        var links = ActivityView.Links(Person(), AccessControl.Viewer);

        Assert.Equal(new[] { new ActivityLink("Open person", "/persons?q=REG-0041") }, links);

        // No registration number: the name is the best there is to search by.
        var unnamed = ActivityView.Links(Person() with { RegistrationNo = "" }, AccessControl.Viewer);
        Assert.Equal("/persons?q=Amna%20Riaz", Assert.Single(unnamed).Href);
    }

    [Fact]
    public void AnUnknownFace_GetsReviewUnknownFaces_AndAWatchlistRecordGetsOpenAlerts()
    {
        var unknown = Person() with
        {
            SubjectKind = ActivitySubjectKind.Unknown, DisplayName = ActivityRecordMapper.UnknownPersonName,
            PersonId = null, RegistrationNo = "", PersonType = "", Outcome = ActivityOutcome.UnknownPerson
        };
        Assert.Equal(
            new[] { "Review unknown faces", "Create incident" },
            ActivityView.Links(unknown, AccessControl.Operator).Select(link => link.Label));
        Assert.Contains(ActivityView.Links(unknown, AccessControl.Operator), link => link.Href == "/unknowns");

        var watch = Person() with { IsWatchlist = true, Outcome = ActivityOutcome.Watchlist };
        Assert.Equal(
            new[] { "Open person", "Open alerts", "Create incident" },
            ActivityView.Links(watch, AccessControl.Admin).Select(link => link.Label));

        // Identity unverified: no name was given, so there is no person to open.
        var unverified = unknown with { SubjectKind = ActivitySubjectKind.IdentityUnverified, Outcome = ActivityOutcome.IdentityUnverified };
        Assert.Empty(ActivityView.Links(unverified, AccessControl.Viewer));
    }

    [Fact]
    public void AVehicle_GetsOpenVehicles_AndNeverAnIncidentLink()
    {
        var plate = Plate();
        Assert.Equal(new[] { new ActivityLink("Open vehicles", "/vehicles") }, ActivityView.Links(plate, AccessControl.Admin));

        var watch = plate with { Outcome = ActivityOutcome.WatchlistPlate, IsWatchlist = true };
        Assert.Equal(
            new[] { "Open vehicles", "Open alerts" },
            ActivityView.Links(watch, AccessControl.Admin).Select(link => link.Label));
    }

    [Fact]
    public void EveryLink_GoesToAPageTheRoleMayOpen()
    {
        var records = new[]
        {
            Person(), Plate(),
            Person() with { IsWatchlist = true, Outcome = ActivityOutcome.Watchlist },
            Person() with { SubjectKind = ActivitySubjectKind.Unknown, PersonId = null }
        };

        foreach (string role in new[] { AccessControl.Admin, AccessControl.Operator, AccessControl.Viewer })
        foreach (var record in records)
        foreach (var link in ActivityView.Links(record, role))
            Assert.True(NavigationModel.CanOpen(link.Href, role), $"{role}: {link.Href}");
    }

    // ---- the alert box: only when it matters ---------------------------

    [Fact]
    public void TheAlertBox_IsEmptyForAnOrdinaryRecord()
    {
        Assert.Empty(ActivityView.Notices(Person(), AccessControl.Operator));
        Assert.Empty(ActivityView.Notices(Plate(), AccessControl.Operator));
    }

    [Fact]
    public void TheAlertBox_SpeaksForWatchlist_Unverified_Revoked_AndTest()
    {
        var watch = Assert.Single(ActivityView.Notices(Person() with { IsWatchlist = true, Outcome = ActivityOutcome.Watchlist }, AccessControl.Operator));
        Assert.Equal(Tone.Danger, watch.Tone);
        Assert.Contains("watchlist", watch.Text);

        var plate = Assert.Single(ActivityView.Notices(Plate() with { Outcome = ActivityOutcome.WatchlistPlate }, AccessControl.Operator));
        Assert.Equal(Tone.Danger, plate.Tone);
        Assert.Contains("plate", plate.Text);

        var unverified = Assert.Single(ActivityView.Notices(Person() with { Outcome = ActivityOutcome.IdentityUnverified }, AccessControl.Operator));
        Assert.Equal(Tone.Warning, unverified.Tone);
        Assert.StartsWith(IdentityReview.Label, unverified.Text);

        var revoked = Assert.Single(ActivityView.Notices(Person() with { AuthorityRevoked = true, Outcome = ActivityOutcome.AuthorityRevoked }, AccessControl.Operator));
        Assert.Contains("revoked", revoked.Text);

        // TEST uses the one label every page uses.
        var test = Assert.Single(ActivityView.Notices(Person() with { IsSimulated = true }, AccessControl.Operator));
        Assert.StartsWith(DataIntegrity.TestLabel + ":", test.Text);
    }

    // ---- chips ---------------------------------------------------------

    // P4 (owner's note): a chip only for a kind the site has. Cameras always; the
    // others when one is connected or sent a record today. No "none connected yet".
    [Fact]
    public void Chips_AreOnlyTheKindsTheSiteHas_WithTodaysCounts()
    {
        var feed = Feed(
            new() { [ActivityDeviceKind.Camera] = 40, [ActivityDeviceKind.Anpr] = 2, [ActivityDeviceKind.AccessDevice] = 1 },
            ActivityDeviceKind.Camera, ActivityDeviceKind.Anpr);

        var chips = ActivityView.Chips(feed);

        Assert.Equal(new[] { "All", "Cameras", "Plate cameras" }, chips.Select(chip => chip.Label));
        Assert.Equal(new int?[] { 43, 40, 2 }, chips.Select(chip => chip.Count));
        Assert.All(chips, chip => Assert.False(chip.Disabled));

        // A camera-only site: All and Cameras, nothing else. Cameras even before the first record.
        Assert.Equal(new[] { "All", "Cameras" }, ActivityView.Chips(Feed([])).Select(chip => chip.Label));
        Assert.Equal(new[] { "all", "camera" }, ActivityView.Chips(ActivityFeedDto.Empty).Select(chip => chip.Value));

        // Every kind the site has: every chip, in the old order.
        var everything = ActivityView.Chips(Feed([],
            ActivityDeviceKind.Camera, ActivityDeviceKind.FaceTerminal, ActivityDeviceKind.Anpr, ActivityDeviceKind.CardReader));
        Assert.Equal(new[] { "All", "Cameras", "Face terminals", "Plate cameras", "Card readers" }, everything.Select(chip => chip.Label));
    }

    // UI-3: a scoped account, for a kind that exists but only outside its control room.
    [Fact]
    public void AChipForAKindOutsideTheAccountsScope_SaysNoneInYourArea()
    {
        var feed = Feed(new() { [ActivityDeviceKind.Camera] = 3 }, ActivityDeviceKind.Camera) with
        {
            OutsideScopeDevices = new HashSet<ActivityDeviceKind> { ActivityDeviceKind.Anpr }
        };

        var chips = ActivityView.Chips(feed);

        var anpr = chips.Single(chip => chip.Label == "Plate cameras");
        Assert.True(anpr.Disabled);
        Assert.Equal("none in your area", anpr.DisabledNote);

        // No device of these kinds anywhere: no chip at all (P4).
        Assert.DoesNotContain(chips, chip => chip.Label is "Card readers" or "Face terminals");
        Assert.Equal("all", ActivityView.UsableChip("anpr", feed));
    }

    // UI-3: a Viewer cannot open the Alerts page, so the notice names what a Viewer can do.
    [Theory]
    [InlineData(AccessControl.Admin, "Check the alert now.")]
    [InlineData(AccessControl.Operator, "Check the alert now.")]
    [InlineData(AccessControl.Viewer, "Tell your supervisor now.")]
    [InlineData(null, "Tell your supervisor now.")]
    public void TheWatchlistNotice_NamesWhatThisRoleCanDo(string? role, string ending)
    {
        var person = Assert.Single(ActivityView.Notices(Person() with { IsWatchlist = true, Outcome = ActivityOutcome.Watchlist }, role));
        Assert.Equal("On the watchlist. " + ending, person.Text);

        var plate = Assert.Single(ActivityView.Notices(Plate() with { Outcome = ActivityOutcome.WatchlistPlate }, role));
        Assert.Equal("This plate is on the watchlist. " + ending, plate.Text);
    }

    [Fact]
    public void AChipWithoutDevices_FallsBackToAll_AndEveryChipMapsToItsKind()
    {
        var feed = Feed([], ActivityDeviceKind.Camera);

        Assert.Equal("camera", ActivityView.UsableChip("camera", feed));
        Assert.Equal("camera", ActivityView.UsableChip("camera", Feed([])));       // Cameras is always a chip
        Assert.Equal("all", ActivityView.UsableChip("anpr", feed));         // remembered, but gone
        Assert.Equal("all", ActivityView.UsableChip("no-such-chip", feed));
        Assert.Equal("all", ActivityView.UsableChip(null, feed));

        Assert.Null(ActivityView.DeviceOf("all"));
        Assert.Equal(ActivityDeviceKind.Camera, ActivityView.DeviceOf("camera"));
        Assert.Equal(ActivityDeviceKind.FaceTerminal, ActivityView.DeviceOf("faceterminal"));
        Assert.Equal(ActivityDeviceKind.Anpr, ActivityView.DeviceOf("anpr"));
        Assert.Equal(ActivityDeviceKind.CardReader, ActivityView.DeviceOf("cardreader"));
    }

    // ---- a record's words ----------------------------------------------

    [Fact]
    public void ACardsFields_ArePersonTypeRegistrationDirectionDevice_AndNeverAScore()
    {
        // A gate camera (its role sets a direction): the direction is a fact worth showing.
        var fields = ActivityView.Fields(Person(), [GateCamera()]);
        Assert.Equal(new[] { "Person type", "Registration no", "Direction", "Device" }, fields.Select(field => field.Label));
        Assert.Equal(new[] { "Student", "REG-0041", "Entry", "Main Gate" }, fields.Select(field => field.Value));

        // An unknown person has no type and no number: those fields are left out, not invented.
        var unknown = Person() with { PersonType = "", RegistrationNo = "", Direction = "" };
        Assert.Equal(new[] { "Device" }, ActivityView.Fields(unknown, [GateCamera()]).Select(field => field.Label));

        Assert.Equal(new[] { "Direction", "Device" }, ActivityView.Fields(Plate(), []).Select(field => field.Label));

        // The match score is on the record for the Admin drawer only.
        Assert.DoesNotContain(ActivityView.Fields(Person() with { MatchScore = 0.8123 }, [GateCamera()]), field => field.Value.Contains("0.8"));
    }

    // P4 (owner's note): "Direction: Entry" on every card was the stored default of an
    // ordinary camera. It shows only where it means something.
    [Fact]
    public void TheDirection_ShowsOnlyWhereItMeansSomething()
    {
        var ordinary = new CameraDevice { Name = "Main Gate [Group: Gates]", OperationalPurpose = CameraOperationalPurpose.Observation };
        Assert.False(ActivityView.ShowsDirection(Person(), [ordinary]));
        Assert.False(ActivityView.ShowsDirection(Person(), []));                          // a camera not in the registry
        Assert.DoesNotContain(ActivityView.Fields(Person(), [ordinary]), field => field.Label == "Direction");
        Assert.DoesNotContain(ActivityView.DetailFields(Person(), [ordinary]), field => field.Label == "Direction");

        foreach (string role in new[] { CameraOperationalPurpose.FaceAccess, CameraOperationalPurpose.AiEntryExit })
            Assert.True(ActivityView.ShowsDirection(Person(), [new CameraDevice { Name = "main gate [group: gates]", OperationalPurpose = role }]), role);
        Assert.True(ActivityView.ShowsDirection(Person(), [new CameraDevice { Name = "Main Gate [Group: Gates]", IsEntryExitSource = true }]));

        // An entry or exit record and a plate read always carry their direction; an empty one never shows.
        Assert.True(ActivityView.ShowsDirection(Person() with { Panel = ActivityPanelKind.Access }, []));
        Assert.True(ActivityView.ShowsDirection(Plate(), []));
        Assert.False(ActivityView.ShowsDirection(Plate() with { Direction = " " }, []));
    }

    [Fact]
    public void TimeInitialsEvidenceAndFooter_ReadPlainly()
    {
        Assert.Equal("14:03:09", ActivityView.TimeLabel(Now.Date.AddHours(14).AddMinutes(3).AddSeconds(9), Now));
        Assert.Equal("08 Dec 23:59", ActivityView.TimeLabel(Now.Date.AddMinutes(-1), Now));

        Assert.Equal("AR", ActivityView.Initials(Person()));
        Assert.Equal("M", ActivityView.Initials(Person() with { DisplayName = "Muhammad" }));
        Assert.Equal("?", ActivityView.Initials(Person() with { SubjectKind = ActivitySubjectKind.Unknown }));
        Assert.Equal("?", ActivityView.Initials(Person() with { DisplayName = "#12" }));

        Assert.Equal("/snapshots/match_20261209_140309_001.jpg", ActivityView.EvidenceUrl(Person()));
        Assert.Equal("/plate-snapshots/plate_20261209_140309.jpg", ActivityView.EvidenceUrl(Plate()));
        Assert.Null(ActivityView.EvidenceUrl(Person() with { EvidenceFile = null }));     // none saved, or expired

        Assert.Equal("Showing 10 of 42 today", ActivityView.FooterLine(10, 42));
        Assert.Equal("Showing 3 of 3 today", ActivityView.FooterLine(3, 3));
        Assert.Equal("Showing the newest 10; 3 today", ActivityView.FooterLine(10, 3));
        Assert.Equal("Nothing today", ActivityView.FooterLine(0, 0));

        Assert.Equal("Amna Riaz, Recognised, Main Gate, 14:03:09. Open details.", ActivityView.OpenLabel(Person(), Now));
    }

    // ---- the empty table and the quiet line (P4) ------------------------

    [Fact]
    public async Task TheEmptyTable_ExplainsItself_WordForWord()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());

        string html = await renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<EmptyState>(ParameterView.FromDictionary(new Dictionary<string, object?>
            {
                [nameof(EmptyState.Title)] = ActivityView.EmptyTitle,
                [nameof(EmptyState.Line)] = ActivityView.EmptyLine
            }))).ToHtmlString());

        Assert.Contains("No records yet.", html);
        Assert.Contains("They appear here as soon as a camera sees someone or reads a number plate.", html);
        Assert.DoesNotContain("role=\"alert\"", html);

        string page = PageSource();
        Assert.Matches(
            @"@if \(records\.Count == 0\)\s*\{\s*<div class=""act-pad"">\s*@if \(_device == ActivityView\.AllDevices\)\s*\{\s*<EmptyState Title=""@ActivityView\.EmptyTitle"" Line=""@ActivityView\.EmptyLine""",
            page);
    }

    // P4 (owner's note): no half-page box of entry and exit records at a site that has
    // no door terminal, barrier or card reader; one quiet line instead.
    [Fact]
    public void WithoutADoorTerminalBarrierOrCardReader_ThePageSaysSoInOneQuietLine()
    {
        Assert.Equal(
            "Entry and exit records appear here when a door terminal, barrier or card reader is connected.",
            ActivityView.NoAccessDevicesLine);

        Assert.True(ActivityView.HasNoAccessDevices(Feed([], ActivityDeviceKind.Camera, ActivityDeviceKind.Anpr)));
        Assert.True(ActivityView.HasNoAccessDevices(ActivityFeedDto.Empty));

        foreach (var kind in new[] { ActivityDeviceKind.FaceTerminal, ActivityDeviceKind.CardReader, ActivityDeviceKind.AccessDevice })
        {
            Assert.False(ActivityView.HasNoAccessDevices(Feed([], ActivityDeviceKind.Camera, kind)), kind.ToString());
            Assert.False(ActivityView.HasNoAccessDevices(Feed([]) with
            {
                OutsideScopeDevices = new HashSet<ActivityDeviceKind> { kind }
            }), "outside the area: " + kind);
        }

        // A record of that kind is there: the line goes, the record is a row of the table.
        Assert.False(ActivityView.HasNoAccessDevices(Feed([]) with { AccessToday = 1 }));
        Assert.False(ActivityView.HasNoAccessDevices(Feed([]) with { Access = [Person() with { Panel = ActivityPanelKind.Access }] }));

        string page = PageSource();
        Assert.Matches(
            @"@if \(ActivityView\.HasNoAccessDevices\(_state\.Counts\)\)\s*\{\s*<div class=""act-quiet"">",
            page);
        Assert.DoesNotContain("AccessEmpty", page);
        Assert.DoesNotContain("role=\"alert\">@ActivityView.NoAccessDevicesLine", page);
    }

    // ---- the page's contract -------------------------------------------

    [Fact]
    public void ThePage_IsInteractive_ForEverySignedInRole_AndReadsItsScopeFromTheDatabase()
    {
        string page = PageSource();

        Assert.StartsWith("@page \"/activity\"", page);
        Assert.Contains("@rendermode InteractiveServer", page);
        Assert.Contains("@attribute [Microsoft.AspNetCore.Authorization.Authorize]", page);
        Assert.DoesNotContain("Authorize(Roles", page);

        Assert.Contains("@inject CurrentUserScopeService ScopeService", page);
        Assert.Contains("_ctx = await ScopeService.GetAsync();", page);
        Assert.Contains("_ctx!.Scope", page);
        Assert.Contains("IncludeSimulated: _state.IncludeSimulated && _ctx.IsAdmin", page);

        Assert.Contains("ActivityView.Title", page);
        Assert.Equal("All activity", ActivityView.Title);
        Assert.Equal("Every device on one page. Newest record on top.", ActivityView.Purpose);
        Assert.Equal("Latest records", ActivityView.TableLabel);       // the menu's tab name
    }

    [Fact]
    public void ThePage_IsBuiltFromTheSharedComponents_WithItsOwnGuardedClassNames()
    {
        string page = PageSource();

        foreach (string component in new[] { "PageHeader", "Panel", "FilterChips", "TopNSelect", "EmptyState", "StatusBadge", "DataTable", "MoreMenu", "EvidencePicture" })
            Assert.Contains("<" + component + " ", page);

        // P4: one table of every kind of record, with one Show count; no second panel.
        Assert.Single(Regex.Matches(page, "<Panel "));
        Assert.Single(Regex.Matches(page, "<TopNSelect "));
        Assert.Single(Regex.Matches(page, "<DataTable "));
        Assert.Contains("Columns=\"ActivityView.Columns\"", page);
        Assert.Equal(new[] { "Time", "Name or plate", "Device", "Outcome", "Actions" }, ActivityView.Columns.Select(column => column.Label));
        Assert.True(ActivityView.Columns[^1].Hidden);

        // Class names: "act-" (or a state), plus the shell's screen-reader helper.
        string flat = Regex.Replace(page, @"@\([^()]* \? ""([a-z0-9-]*)"" : """"\)", "$1");
        foreach (Match attribute in Regex.Matches(flat, @"class=""([^""]*)"""))
        foreach (string name in attribute.Groups[1].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            Assert.True(Regex.IsMatch(name, "^((act|is)-[a-z0-9-]+|ui1-sr-only)$"), $"class \"{name}\"");
            foreach (string word in UiClassNameRules.RepaintedWords)
                Assert.False(name.Contains(word, StringComparison.Ordinal) && name != "ui1-sr-only", $"\"{name}\" contains \"{word}\"");
        }

        Assert.DoesNotContain("<style", page);                             // styles live in Activity.razor.css
        Assert.DoesNotContain("style=\"@(", page);
        Assert.Equal(Regex.Matches(page, "<svg ").Count, Regex.Matches(page, @"<svg [^>]*aria-hidden=""true""").Count);
        Assert.DoesNotContain(page, c => c > 0x2000);                       // no emoji
    }

    [Fact]
    public void ThePage_LoadsEvidenceOnlyFromTheExistingRoutes_AndShowsNoScoreOnACard()
    {
        string page = PageSource();

        // P4: every picture is the shared EvidencePicture, from EvidenceUrl: /snapshots or
        // /plate-snapshots, nothing else, no other host. The page writes no <img> of its own.
        Assert.DoesNotContain("<img", page);
        Assert.Equal(2, Regex.Matches(page, @"<EvidencePicture [^>]*Src=""@url""").Count);
        Assert.Contains("string? url = ActivityView.EvidenceUrl(record);", page);
        Assert.DoesNotContain("http://", page);
        Assert.DoesNotContain("https://", page);

        // The row, the card and the picture never read the similarity.
        foreach (string fragment in new[] { "RowCells", "Card", "Picture", "Extras" })
        {
            int start = page.IndexOf($"private RenderFragment {fragment}(", StringComparison.Ordinal);
            Assert.True(start >= 0, fragment);
            int end = page.IndexOf("    };", start, StringComparison.Ordinal);
            Assert.DoesNotContain("MatchScore", page[start..end]);
            Assert.DoesNotContain("Similarity", page[start..end]);
        }

        // No command is sent from this page: actions are links.
        Assert.DoesNotContain("Command(", page);
        Assert.Single(Regex.Matches(page, @"Mediator\.Send\("));
        Assert.Contains("Mediator.Send(new GetActivityFeedQuery(", page);
    }

    // P4 (owner's note): one visible action a row, "Open" (the record's details); the
    // links, "Create incident" among them, are under "...". A link is never a command.
    [Fact]
    public void ARow_HasOneVisibleAction_AndTheLinksAreUnderTheMoreMenu()
    {
        string page = PageSource();
        int start = page.IndexOf("private RenderFragment RowCells(", StringComparison.Ordinal);
        string row = page[start..page.IndexOf("    };", start, StringComparison.Ordinal)];

        Assert.Equal(5, Regex.Matches(row, @"<span role=""cell"">").Count);            // one per column
        Assert.Single(Regex.Matches(row, "<button "));
        Assert.Contains(">@ActivityView.OpenWord</button>", row);
        Assert.Equal("Open", ActivityView.OpenWord);
        Assert.Contains("@onclick=\"() => OpenDetails(record)\" @onclick:stopPropagation=\"true\"", row);
        Assert.Contains("<MoreMenu Label=\"@ActivityView.MoreLabel(record)\" Items=\"MenuFor(record)\" />", row);
        Assert.DoesNotContain("<a ", row);
        Assert.Equal("More actions for Amna Riaz", ActivityView.MoreLabel(Person()));

        // The menu is the links this role may open (Create incident only for Admin and Operator).
        Assert.Contains("ActivityView.Links(record, _ctx?.Role)", page[page.IndexOf("private IReadOnlyList<MenuAction> MenuFor(", StringComparison.Ordinal)..]);
        Assert.Contains("Nav.NavigateTo(link.Href)", page);

        // A card: the card opens the details; its links are under "..." too, never a row of links.
        int card = page.IndexOf("private RenderFragment Extras(", StringComparison.Ordinal);
        string extras = page[card..page.IndexOf("    };", card, StringComparison.Ordinal)];
        Assert.Contains("<MoreMenu ", extras);
        Assert.DoesNotContain("<a ", extras);

        // A watchlist face or plate tints its row (WATCH-1: red, with the bar); the chosen row is the one in the drawer.
        Assert.Contains("RowAlarm=\"ActivityView.IsFlagged\" RowChosen=\"IsChosen\" OnRowClick=\"OpenDetails\"", page);
        Assert.True(ActivityView.IsFlagged(Person() with { IsWatchlist = true }));
        Assert.True(ActivityView.IsFlagged(Plate() with { Outcome = ActivityOutcome.WatchlistPlate }));
        Assert.False(ActivityView.IsFlagged(Person()));
        Assert.Equal("AR", ActivityView.ThumbLetters(Person()));
        Assert.Equal("", ActivityView.ThumbLetters(Plate()));                         // the plate's text is beside it
    }

    // ---- the menu ------------------------------------------------------

    [Theory]
    [InlineData(AccessControl.Admin)]
    [InlineData(AccessControl.Operator)]
    [InlineData(AccessControl.Viewer)]
    public void LatestRecords_IsTheFirstTabOfAllActivity_ForEveryRole(string role)
    {
        var item = NavigationModel.Groups.SelectMany(group => group.Items).Single(i => i.Id == "activity");
        Assert.Equal(
            new[] { ("Latest records", "/activity"), ("Entry and exit", "/entry-exit"), ("Camera sightings", "/camera-matches") },
            item.Tabs.Select(tab => (tab.Label, tab.Route)));

        Assert.True(NavigationModel.CanOpen("/activity", role));

        var menuItem = NavigationModel.Menu(role, supportTools: false).SelectMany(group => group.Items).Single(i => i.Id == "activity");
        Assert.Equal("/activity", menuItem.Href);                          // the menu item opens the new page

        var section = NavigationModel.Section("/activity", role, supportTools: false);
        Assert.NotNull(section);
        Assert.Equal(new[] { "Latest records", "Entry and exit", "Camera sightings" }, section!.Tabs.Select(tab => tab.Label));

        var command = Assert.Single(NavigationModel.Commands(role, supportTools: false), c => c.Href == "/activity");
        Assert.Equal("Go to All activity › Latest records", command.Title);
        Assert.Equal("", command.Shortcut);                                // "g a" stays Attendance
        Assert.Equal("/attendance", NavigationModel.ShortcutTarget("g a", AccessControl.Admin, supportTools: false));
    }

    [Fact]
    public void TheOlderPages_KeepTheirRoutes()
    {
        Assert.True(NavigationModel.CanOpen("/entry-exit", AccessControl.Viewer));
        Assert.True(NavigationModel.CanOpen("/camera-matches", AccessControl.Viewer));
        Assert.Contains("@page \"/entry-exit\"\n", ReadSource("CampusGuard.Web", "Components", "Pages", "EntryExit.razor"));
        Assert.Contains("@page \"/camera-matches\"\n", ReadSource("CampusGuard.Web", "Components", "Pages", "CameraMatches.razor"));
    }

    // ---- helpers -------------------------------------------------------

    private static ActivityRecordDto Person() => new(
        Key: "F41", RowId: 41, TimestampLocal: Now.Date.AddHours(14).AddMinutes(3).AddSeconds(9),
        Panel: ActivityPanelKind.Observations, DeviceKind: ActivityDeviceKind.Camera, DeviceName: "Main Gate",
        SourceDeviceId: "Main Gate [Group: Gates]", SubjectKind: ActivitySubjectKind.Person, DisplayName: "Amna Riaz",
        PersonId: 7, RegistrationNo: "REG-0041", PersonType: "Student", Direction: "Entry", Decision: "Grant",
        Category: "Normal", Outcome: ActivityOutcome.Recognised, EvidenceFile: "match_20261209_140309_001.jpg",
        RelatedEventId: null, IsSimulated: false, AuthorityRevoked: false, IsWatchlist: false, MatchScore: 0.71);

    private static ActivityRecordDto Plate() => new(
        Key: "V9", RowId: 9, TimestampLocal: Now.Date.AddHours(14).AddMinutes(3).AddSeconds(9),
        Panel: ActivityPanelKind.Observations, DeviceKind: ActivityDeviceKind.Anpr, DeviceName: "ANPR",
        SourceDeviceId: "ANPR [Group: Hostels]", SubjectKind: ActivitySubjectKind.Vehicle, DisplayName: "LEB 5700",
        PersonId: null, RegistrationNo: "", PersonType: "", Direction: "Entry", Decision: "Observed",
        Category: "Normal", Outcome: ActivityOutcome.PlateRead, EvidenceFile: "plate_20261209_140309.jpg",
        RelatedEventId: null, IsSimulated: false, AuthorityRevoked: false, IsWatchlist: false, MatchScore: null);

    private static ActivityFeedDto Feed(Dictionary<ActivityDeviceKind, int> today, params ActivityDeviceKind[] connected) =>
        new([], 0, [], 0, today, connected.ToHashSet());

    private static CameraDevice GateCamera() => new()
    {
        Name = "Main Gate [Group: Gates]", OperationalPurpose = CameraOperationalPurpose.FaceAccess, Direction = "Entry"
    };

    private static string PageSource() => ReadSource("CampusGuard.Web", "Components", "Pages", "Activity.razor");

    private static string ReadSource(params string[] parts)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "CampusGuard.slnx")))
            directory = directory.Parent;

        string root = directory?.FullName ?? throw new InvalidOperationException("CampusGuard.slnx was not found above the test folder.");
        return File.ReadAllText(Path.Combine([root, .. parts])).Replace("\r\n", "\n");
    }
}
