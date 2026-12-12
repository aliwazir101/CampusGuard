using CampusGuard.Core.Application.Alerts;
using CampusGuard.Core.Application.Audit;
using CampusGuard.Core.Application.Audit.Queries;
using CampusGuard.Core.Application.Dashboard;
using CampusGuard.Core.Application.Incidents;
using CampusGuard.Core.Application.SystemHealth;
using CampusGuard.Core.Application.Users;
using CampusGuard.Core.Domain.AI;
using CampusGuard.Core.Domain.Common;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Infrastructure.Persistence;
using Microsoft.Extensions.Logging.Abstractions;

namespace CampusGuard.Tests;

/// <summary>
/// UI-4 step 1: the pure rules behind the Overview and Live pages (today's
/// numbers, the camera tile state, "Needs attention", "To do", the health
/// cards, the audit reader) and the new Core queries on a throwaway SQLite
/// file. No page is involved here.
/// </summary>
public class Ui4BoardTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    private const string GateA = "Gate A";
    private const string GateB = "Gate B [Group: Hostels | Side: North]";

    private static readonly DateTime NowUtc = new(2026, 12, 9, 12, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime NowLocal = NowUtc.ToLocalTime();

    // ====================================================================
    // Today's numbers
    // ====================================================================

    private static AccessLog Log(
        int? personId, string category = "Normal", string classification = EventClassification.Observation,
        string decision = "Grant", string direction = "Entry", string camera = GateA) => new()
    {
        TimestampUtc = NowUtc, PersonId = personId, IsMatch = personId.HasValue, CameraId = camera,
        Category = personId.HasValue ? category : "Unknown", EventClassification = classification,
        Decision = decision, Direction = direction
    };

    [Fact]
    public void KnownPeople_CountsEachPersonOnce_AndNeverAnUnknownFace()
    {
        var numbers = TodayNumbers.From(
            [Log(7), Log(7), Log(7), Log(9), Log(null), Log(null)], []);

        Assert.Equal(2, numbers.KnownPeople);
    }

    [Fact]
    public void KnownPeople_LeavesOutASightingWhoseIdentityIsNotVerified()
    {
        var unverified = Log(7, category: IdentityReview.CoverageIncomplete);
        var notAMatch = Log(8);
        notAMatch.IsMatch = false;

        var numbers = TodayNumbers.From([unverified, notAMatch, Log(9)], []);

        Assert.Equal(1, numbers.KnownPeople);
    }

    [Fact]
    public void WatchlistMatches_AreFacesAndPlatesTogether()
    {
        var numbers = TodayNumbers.From(
            [Log(7, PersonCategory.Blacklist), Log(7, PersonCategory.Blacklist), Log(9)],
            [new PlateEvent { Category = PersonCategory.Blacklist }, new PlateEvent { Category = "Normal" }]);

        Assert.Equal(3, numbers.WatchlistMatches);
        Assert.Equal(2, numbers.PlateReads);
    }

    [Fact]
    public void EntriesAndExits_ComeOnlyFromGrantedAccessRecords()
    {
        var numbers = TodayNumbers.From(
        [
            Log(7, classification: EventClassification.Access),                       // entry
            Log(8, classification: EventClassification.Access, direction: "Exit"),    // exit
            Log(9, classification: EventClassification.Access, decision: "Reject"),   // denied: neither
            Log(7), Log(8, direction: "Exit")                                         // a camera sighting is not an entry
        ], []);

        Assert.Equal(3, numbers.AccessRecords);
        Assert.Equal(1, numbers.Entries);
        Assert.Equal(1, numbers.Exits);
    }

    [Fact]
    public void WithNothingToday_EveryNumberIsZero()
    {
        Assert.Equal(TodayNumbersDto.Empty, TodayNumbers.From([], []));
    }

    // ====================================================================
    // Camera tiles (owner's answer c: one rule)
    // ====================================================================

    private static DeviceHealth Row(string name, int frameAgeSeconds = 2, bool online = true, int seenAgeSeconds = 2) => new()
    {
        DeviceId = name, DeviceType = "Camera", IsOnline = online,
        LastSeenUtc = NowUtc.AddSeconds(-seenAgeSeconds), LastFrameUtc = NowUtc.AddSeconds(-frameAgeSeconds)
    };

    private static HealthBannerItem OfflineItem(string camera, int minutesAgo = 12) => new(
        HealthBannerSeverity.Critical, HealthEpisodeKind.CameraOffline, camera,
        $"Camera {camera} offline", "", NowUtc.AddMinutes(-minutesAgo));

    private static HealthBannerItem WorkerItem(int minutesAgo = 6) => new(
        HealthBannerSeverity.Critical, HealthEpisodeKind.WorkerStale, HealthWatchPolicy.WorkerSubject,
        "Vision Worker not responding", "", NowUtc.AddMinutes(-minutesAgo));

    private static HealthBannerSnapshot Banner(params HealthBannerItem[] items) =>
        new(NowUtc, WorkerHealthAssessment.NoHeartbeat, items);

    private static HealthBannerSnapshot WorkerDown() => new(
        NowUtc,
        new WorkerHealthAssessment(true, true, false,
            new HealthEpisode(HealthEpisodeKind.WorkerStale, HealthWatchPolicy.WorkerSubject, NowUtc.AddMinutes(-6)), NowUtc.AddMinutes(-6)),
        [WorkerItem()]);

    private static CameraFactsDto Facts(string name, DeviceHealth? row, int id = 1, int sightings = 0) =>
        new(id, name, Core.Application.Activity.ActivityDevices.DisplayName(name), "Face", row, sightings, null);

    [Fact]
    public void ACameraSendingFrames_IsOnline()
    {
        var (state, since) = CameraTiles.StateOf(GateA, Row(GateA), Banner(), NowUtc);

        Assert.Equal(CameraTileState.Online, state);
        Assert.Null(since);
    }

    [Fact]
    public void FramesStopped_ButNotInTheBannerYet_IsNotResponding()
    {
        // Two minutes without a frame: an outage by the banner's own rule, but under its 5 minute threshold.
        var (state, since) = CameraTiles.StateOf(GateA, Row(GateA, frameAgeSeconds: 120), Banner(), NowUtc);

        Assert.Equal(CameraTileState.NotResponding, state);
        Assert.Null(since);

        Assert.Equal(CameraTileState.NotResponding,
            CameraTiles.StateOf(GateA, Row(GateA, online: false), Banner(), NowUtc).State);
    }

    [Fact]
    public void OnceTheBannerListsTheCamera_ItIsOfflineSinceTheBannersTime()
    {
        var banner = Banner(OfflineItem(GateA, minutesAgo: 12));

        var (state, since) = CameraTiles.StateOf(GateA, Row(GateA, frameAgeSeconds: 720), banner, NowUtc);

        Assert.Equal(CameraTileState.Offline, state);
        Assert.Equal(NowUtc.AddMinutes(-12), since);

        // Another camera is not touched by it.
        Assert.Equal(CameraTileState.Online, CameraTiles.StateOf(GateB, Row(GateB), banner, NowUtc).State);
    }

    [Fact]
    public void WithoutAHealthRow_OrWhileTheWorkerIsDown_TheStateIsNotKnown()
    {
        Assert.Equal(CameraTileState.Unknown, CameraTiles.StateOf(GateA, null, Banner(), NowUtc).State);

        // The Worker writes the camera rows: while it is down, a fresh-looking row proves nothing.
        Assert.Equal(CameraTileState.Unknown, CameraTiles.StateOf(GateA, Row(GateA), WorkerDown(), NowUtc).State);
        Assert.Equal(CameraTileState.Unknown, CameraTiles.StateOf(GateA, Row(GateA, frameAgeSeconds: 900), WorkerDown(), NowUtc).State);
    }

    [Fact]
    public void Tiles_PutOfflineFirst_ThenNotResponding_ThenUnknown_ThenOnline()
    {
        var tiles = CameraTiles.Build(
        [
            Facts("Yard", Row("Yard"), id: 1),
            Facts("Annex", Row("Annex"), id: 2),
            Facts("Library", null, id: 3),
            Facts("Car park", Row("Car park", frameAgeSeconds: 120), id: 4),
            Facts(GateB, Row(GateB, frameAgeSeconds: 900), id: 5)
        ], Banner(OfflineItem(GateB)), NowUtc);

        Assert.Equal(["Gate B", "Car park", "Library", "Annex", "Yard"], tiles.Select(tile => tile.Camera.DisplayName));
        Assert.Equal(
            [CameraTileState.Offline, CameraTileState.NotResponding, CameraTileState.Unknown, CameraTileState.Online, CameraTileState.Online],
            tiles.Select(tile => tile.State));
    }

    [Fact]
    public void TheStatusLine_SaysSinceWhen_InPlainWords()
    {
        var tiles = CameraTiles.Build(
            [Facts(GateA, Row(GateA, frameAgeSeconds: 900)), Facts("Yard", Row("Yard"), id: 2), Facts("Library", null, id: 3)],
            Banner(OfflineItem(GateA, minutesAgo: 12)), NowUtc);

        Assert.Equal("Offline since " + NowLocal.AddMinutes(-12).ToString("HH:mm"), CameraTiles.StatusLine(tiles[0], NowLocal));
        Assert.Equal("Status not known", CameraTiles.StatusLine(tiles[1], NowLocal));
        Assert.Equal("Online", CameraTiles.StatusLine(tiles[2], NowLocal));
        Assert.Equal("Not responding",
            CameraTiles.StatusLine(new CameraTile(Facts(GateA, null), CameraTileState.NotResponding, null), NowLocal));

        // Another day shows the date too.
        Assert.Equal(NowLocal.AddDays(-2).ToString("d MMM HH:mm", System.Globalization.CultureInfo.InvariantCulture),
            CameraTiles.SinceText(NowUtc.AddDays(-2), NowLocal));
    }

    [Fact]
    public void TheSightingsLine_ReadsAsWords()
    {
        Assert.Equal("No sightings today", CameraTiles.SightingsLine(0));
        Assert.Equal("1 sighting today", CameraTiles.SightingsLine(1));
        Assert.Equal("1,240 sightings today", CameraTiles.SightingsLine(1240));
        Assert.Equal("No picture yet today", CameraTiles.NoPictureLine);
    }

    // ====================================================================
    // Needs attention
    // ====================================================================

    private static AlertItem Alert(int id, string message, string level = "High", int minutesAgo = 5, bool acknowledged = false, string source = GateA)
    {
        var dto = new AlertDto(id, NowUtc.AddMinutes(-minutesAgo), NowLocal.AddMinutes(-minutesAgo), source, message, level, acknowledged, null);
        return new AlertItem(dto, AlertReader.Read(dto));
    }

    [Fact]
    public void WithNoOpenAlertAndNoDeviceDown_NothingNeedsAttention()
    {
        var list = NeedsAttention.Build([Alert(1, "Blacklist face detected: Rashid Saleem at Gate A.", acknowledged: true)], [], NowLocal);

        Assert.Empty(list.Shown);
        Assert.Equal(0, list.Total);
        Assert.Equal("All clear.", NeedsAttention.AllClearTitle);
        Assert.Equal("Nothing needs attention right now.", NeedsAttention.AllClearLine);
    }

    [Fact]
    public void TheMostSeriousComesFirst_AndOnlyFourAreShown()
    {
        var list = NeedsAttention.Build(
        [
            Alert(1, "Something small happened.", level: "Low", minutesAgo: 50),
            Alert(2, "Something of medium weight happened.", level: "Medium", minutesAgo: 40),
            Alert(3, "Blacklist face detected: Rashid Saleem at Gate A.", level: "Critical", minutesAgo: 3),
            Alert(4, "A newer high alert.", level: "High", minutesAgo: 2),
            Alert(5, "An older high alert.", level: "High", minutesAgo: 30),
            Alert(6, "Acknowledged long ago.", level: "Critical", acknowledged: true)
        ], [OfflineItem(GateB)], NowLocal);

        Assert.Equal(6, list.Total);
        Assert.Equal(4, list.Shown.Count);
        Assert.Equal(NeedsAttention.Cap, list.Shown.Count);
        Assert.Equal(2, list.More);

        // Critical alert, then the offline camera (high, devices first), then the high alerts, oldest first.
        Assert.Equal(3, list.Shown[0].AlertId);
        Assert.Equal(AttentionKind.Camera, list.Shown[1].Kind);
        Assert.Equal("Gate B is offline", list.Shown[1].Title);
        Assert.Null(list.Shown[1].AlertId);
        Assert.Equal(5, list.Shown[2].AlertId);
        Assert.Equal(4, list.Shown[3].AlertId);
        Assert.DoesNotContain(list.Shown, item => item.AlertId == 6);
    }

    [Fact]
    public void AStoppedWorker_IsAboveEverything_ButAnOpenWatchlistAlert()
    {
        var list = NeedsAttention.Build(
            [Alert(3, "Camera 'Gate A' offline: no frame since 12:00 (90 min).", level: "Critical", source: "System Health", minutesAgo: 90)],
            [WorkerItem()], NowLocal);

        Assert.Equal(AttentionKind.Service, list.Shown[0].Kind);
        Assert.Equal(AlertSeverity.Critical, list.Shown[0].Severity);
        Assert.Equal("Vision Worker not responding", list.Shown[0].Title);
        Assert.Equal(3, list.Shown[1].AlertId);
    }

    [Fact]
    public void TheAlertOfADeviceThatIsListedAsDown_IsNotShownASecondTime()
    {
        string since = NowLocal.AddMinutes(-12).ToString("HH:mm");
        var cameraAlert = Alert(8, $"Camera '{GateB}' offline: no frame since {since} (12 min).", source: "System Health");
        var workerAlert = Alert(9, $"Vision Worker not responding: no heartbeat since {since} (6 min).", level: "Critical", source: "System Health");
        Assert.Equal(AlertKind.CameraOffline, cameraAlert.Reading.Kind);
        Assert.Equal(AlertKind.WorkerStopped, workerAlert.Reading.Kind);

        var list = NeedsAttention.Build([cameraAlert, workerAlert], [OfflineItem(GateB), WorkerItem()], NowLocal);

        Assert.Equal(2, list.Total);
        Assert.All(list.Shown, item => Assert.Null(item.AlertId));

        // Without the device line the alert is the only word about it, and it stays.
        var alone = NeedsAttention.Build([cameraAlert], [], NowLocal);
        Assert.Equal(8, Assert.Single(alone.Shown).AlertId);
    }

    [Fact]
    public void ADeviceLine_NamesTheCameraTheWayThePagesDo()
    {
        var item = Assert.Single(NeedsAttention.Build([], [OfflineItem(GateB, minutesAgo: 12)], NowLocal).Shown);

        Assert.Equal("Gate B is offline", item.Title);
        Assert.DoesNotContain("[", item.Title);
        Assert.Equal($"No picture since {NowLocal.AddMinutes(-12):HH:mm}.", item.Line);
        Assert.Equal("Camera", item.Badge);
    }

    // ====================================================================
    // To do
    // ====================================================================

    [Fact]
    public void WithEveryCountAtZero_ThereIsNothingToDo()
    {
        Assert.Empty(OverviewTodo.Build(TodoCounts.None, NowLocal));
        Assert.Empty(OverviewTodo.Build(new TodoCounts([], null, 0, 0, null), NowLocal));
        Assert.Equal("Nothing to fix today.", OverviewTodo.EmptyLine);
    }

    [Fact]
    public void ToDo_IsBuiltFromTheCounts_InOrder_WithThePeopleItemLast()
    {
        var items = OverviewTodo.Build(new TodoCounts([OfflineItem(GateB)], 3, 12, 2, 41), NowLocal);

        Assert.Equal(
            [TodoKind.DeviceDown, TodoKind.OpenAlerts, TodoKind.UnknownFaces, TodoKind.UnownedIncidents, TodoKind.NoCameraPhoto],
            items.Select(item => item.Kind));
        Assert.Equal("Gate B is offline", items[0].Title);
        Assert.Equal("3 open alerts", items[1].Title);
        Assert.Equal("12 unknown faces to review", items[2].Title);
        Assert.Equal("2 open incidents have no owner", items[3].Title);
        Assert.Equal("41 people have no camera photo yet", items[4].Title);
        Assert.Equal("Adding one makes recognition faster.", items[4].Line);
    }

    [Fact]
    public void ToDo_UsesTheSingular_AndGroupsSeveralDevices()
    {
        var one = OverviewTodo.Build(new TodoCounts([], 1, 1, 1, 1), NowLocal);
        Assert.Equal(
            ["1 open alert", "1 unknown face to review", "1 open incident has no owner", "1 person has no camera photo yet"],
            one.Select(item => item.Title));

        var devices = OverviewTodo.Build(new TodoCounts([OfflineItem(GateA), OfflineItem(GateB), WorkerItem()], 0, 0, 0, 0), NowLocal);
        var item = Assert.Single(devices);
        Assert.Equal("3 devices are offline", item.Title);
        Assert.Equal("Gate A, Gate B, Vision Worker", item.Line);
    }

    [Fact]
    public void AnIncidentCountsAsUnowned_OnlyWhileItIsOpenAndAssignedToNobody()
    {
        static IncidentDto Incident(string status, string assignedTo) => new(
            1, "INC-1", "Title", "", "Security", "Medium", status, assignedTo, "admin",
            NowUtc, NowLocal, NowUtc, NowLocal, null, null, "", 0, 0);

        int count = OverviewTodo.UnownedOpen(
        [
            Incident(IncidentWorkflow.New, ""),
            Incident(IncidentWorkflow.Investigating, "  "),
            Incident(IncidentWorkflow.Assigned, "operator1"),
            Incident(IncidentWorkflow.Resolved, ""),
            Incident(IncidentWorkflow.Closed, "")
        ]);

        Assert.Equal(2, count);
    }

    // ====================================================================
    // Health cards
    // ====================================================================

    private static readonly HealthVerdict WorkerFine = new(HealthLevel.Healthy, "Healthy", "");
    private static readonly HealthVerdict GalleryReady = new(HealthLevel.Healthy, "Ready", "");

    [Fact]
    public void FourCards_WhenEverySourceIsThere()
    {
        var tiles = CameraTiles.Build(
            [Facts(GateA, Row(GateA)), Facts(GateB, Row(GateB, frameAgeSeconds: 900), id: 2)],
            Banner(OfflineItem(GateB, minutesAgo: 12)), NowUtc);
        var health = new ServiceHealthDto(true, WorkerFine, GalleryReady, new NotificationHealthSummary(4, 0, 4, 0, 0, 0));

        var cards = HealthCards.Build(health, tiles, turnedOff: 1, NowLocal);

        Assert.Equal(
            [HealthCards.CamerasKey, HealthCards.RecognitionKey, HealthCards.DatabaseKey, HealthCards.DeliveryKey],
            cards.Select(card => card.Key));

        Assert.Equal("1 of 2 online", cards[0].Value);
        Assert.Equal($"Gate B offline since {NowLocal.AddMinutes(-12):HH:mm} · 1 turned off", cards[0].Line);
        Assert.Equal(HealthLevel.Critical, cards[0].Level);

        Assert.Equal("Running", cards[1].Value);
        Assert.Equal(HealthLevel.Healthy, cards[1].Level);
        Assert.Equal("Available", cards[2].Value);
        Assert.Equal("Working", cards[3].Value);
        Assert.Equal("4 messages sent, none failed.", cards[3].Line);
    }

    [Fact]
    public void ACardWithNoSource_IsLeftOut()
    {
        // No cameras registered, the Worker never reported a gallery, nothing was ever sent.
        var cards = HealthCards.Build(new ServiceHealthDto(true, WorkerFine, null, null), [], turnedOff: 0, NowLocal);
        Assert.Equal([HealthCards.RecognitionKey, HealthCards.DatabaseKey], cards.Select(card => card.Key));
        // The Worker reports but recognition has not said it is ready: not "OK" (the top bar's
        // status reads "Recognition unavailable" for the same state).
        Assert.Equal("State not known", cards[0].Value);
        Assert.Equal(HealthLevel.Warning, cards[0].Level);
        Assert.StartsWith("The Vision Worker is reporting, but recognition has not reported its state.", cards[0].Line);

        // The camera list could not be read.
        cards = HealthCards.Build(new ServiceHealthDto(true, WorkerFine, GalleryReady, null), null, turnedOff: 0, NowLocal);
        Assert.DoesNotContain(cards, card => card.Key == HealthCards.CamerasKey);

        // With the database down nothing else is known: one card, and it says so.
        var down = Assert.Single(HealthCards.Build(ServiceHealthDto.DatabaseDown, null, 0, NowLocal));
        Assert.Equal(HealthCards.DatabaseKey, down.Key);
        Assert.Equal("Unavailable", down.Value);
        Assert.Equal(HealthLevel.Critical, down.Level);
    }

    [Fact]
    public void TheCameraCard_CountsOnlyCamerasThatAreTurnedOn()
    {
        var allOn = HealthCards.Build(new ServiceHealthDto(true, null, null, null),
            CameraTiles.Build([Facts(GateA, Row(GateA))], Banner(), NowUtc), 0, NowLocal)[0];
        Assert.Equal("1 of 1 online", allOn.Value);
        Assert.Equal("All cameras are sending pictures", allOn.Line);
        Assert.Equal(HealthLevel.Healthy, allOn.Level);

        var onlyOff = HealthCards.Build(new ServiceHealthDto(true, null, null, null), [], 2, NowLocal)[0];
        Assert.Equal("None turned on", onlyOff.Value);
        Assert.Equal("2 turned off", onlyOff.Line);
        Assert.Equal(HealthLevel.Warning, onlyOff.Level);

        var slow = HealthCards.Build(new ServiceHealthDto(true, null, null, null),
            CameraTiles.Build([Facts(GateA, Row(GateA, frameAgeSeconds: 120)), Facts("Yard", null, id: 2)], Banner(), NowUtc), 0, NowLocal)[0];
        Assert.Equal("0 of 2 online", slow.Value);
        Assert.Equal("Gate A not responding · 1 with no status yet", slow.Line);
        Assert.Equal(HealthLevel.Warning, slow.Level);
    }

    [Theory]
    [InlineData(HealthLevel.Critical, "Not running", HealthLevel.Critical)]
    [InlineData(HealthLevel.Warning, "Slow to report", HealthLevel.Warning)]
    [InlineData(HealthLevel.Unknown, "No report yet", HealthLevel.Unknown)]
    public void TheRecognitionCard_FollowsTheWorkersHeartbeatFirst(HealthLevel worker, string value, HealthLevel level)
    {
        var card = HealthCards.Build(
            new ServiceHealthDto(true, new HealthVerdict(worker, "x", ""), GalleryReady, null), null, 0, NowLocal)[0];

        Assert.Equal(HealthCards.RecognitionKey, card.Key);
        Assert.Equal(value, card.Value);
        Assert.Equal(level, card.Level);
    }

    [Theory]
    [InlineData("Healthy empty", HealthLevel.Healthy, "Nobody is enrolled yet", HealthLevel.Warning)]
    [InlineData("Restart required", HealthLevel.Critical, "restarted", HealthLevel.Critical)]
    [InlineData("Unavailable", HealthLevel.Critical, "not ready", HealthLevel.Critical)]
    public void TheRecognitionCard_SaysWhatTheGalleryReports(string label, HealthLevel galleryLevel, string words, HealthLevel level)
    {
        var card = HealthCards.Build(
            new ServiceHealthDto(true, WorkerFine, new HealthVerdict(galleryLevel, label, ""), null), null, 0, NowLocal)[0];

        Assert.Contains(words, card.Line);
        Assert.Equal(level, card.Level);
    }

    [Fact]
    public void TheDeliveryCard_SaysFailingOrWaiting()
    {
        HealthCard Card(NotificationHealthSummary summary) =>
            HealthCards.Build(new ServiceHealthDto(true, null, null, summary), null, 0, NowLocal).Single(card => card.Key == HealthCards.DeliveryKey);

        var failing = Card(new NotificationHealthSummary(3, 1, 0, 2, 1, 2));
        Assert.Equal(SystemHealthPolicy.EvaluateNotifications(new NotificationHealthSummary(3, 1, 0, 2, 1, 2)).Level, failing.Level);

        var fine = Card(new NotificationHealthSummary(1, 0, 1, 0, 0, 0));
        Assert.Equal("Working", fine.Value);
        Assert.Equal("1 message sent, none failed.", fine.Line);
    }

    // ====================================================================
    // Recent changes by staff
    // ====================================================================

    private static AuditEntryDto Entry(int id, string user, string action, string target = "", int minutesAgo = 0) =>
        new(id, NowLocal.AddMinutes(-minutesAgo), user, action, target, "details stay on the audit page");

    [Theory]
    [InlineData("PersonEnrolled", "PersonId 12: Sana Malik", "admin enrolled Sana Malik")]
    [InlineData("PhotosAdded", "PersonId 12: Sana Malik", "admin added photos to Sana Malik")]
    [InlineData("PersonEnrolled", "PersonId 12", "admin enrolled person no. 12")]
    [InlineData("CameraUpdated", "Gate B [Group: Hostels | Side: North]", "admin changed the camera Gate B")]
    [InlineData("CameraCreated", "Gate A", "admin added the camera Gate A")]
    [InlineData("AlertAcknowledged", "alert #31", "admin acknowledged alert no. 31")]
    [InlineData("UnknownDismissed", "unknown#5", "admin dismissed unknown face no. 5")]
    [InlineData("UserCreated", "operator2", "admin created the account operator2")]
    [InlineData("ScopeChanged", "operator2", "admin changed what operator2 can see")]
    [InlineData("PasswordChanged", "admin", "admin changed their own password")]
    [InlineData("PlateWatchAdded", "plate:LEB1234", "admin added plate LEB1234 to the watchlist")]
    [InlineData("IncidentEvidenceHeld", "INC-2026-0004", "admin put the evidence of incident INC-2026-0004 on hold")]
    [InlineData("VisitorCheckedIn", "VP-0007", "admin checked in visitor pass VP-0007")]
    public void AKnownAction_ReadsAsASentence(string action, string target, string text)
    {
        var change = StaffChanges.Read(Entry(1, "admin", action, target));

        Assert.Equal(text, change.Text);
        Assert.Equal("admin", change.Who);
    }

    [Fact]
    public void AnActionNobodyWroteASentenceFor_KeepsItsOwnWordsAndItsTarget()
    {
        Assert.Equal("admin shift roster changed: Night shift", StaffChanges.Read(Entry(1, "admin", "ShiftRosterChanged", "Night shift")).Text);
        Assert.Equal("admin shift roster changed", StaffChanges.Read(Entry(1, "admin", "ShiftRosterChanged")).Text);
        Assert.Equal("incident note added", StaffChanges.Words("IncidentNoteAdded"));
    }

    [Fact]
    public void EveryAuditActionConstant_ThatIsAStaffChange_HasItsOwnSentence()
    {
        // A new AuditActions constant must either get a sentence or be listed as "not a change".
        var names = typeof(AuditActions)
            .GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .Where(field => field.IsLiteral && field.FieldType == typeof(string))
            .Select(field => (string)field.GetRawConstantValue()!)
            .ToList();
        Assert.NotEmpty(names);

        foreach (string action in names)
        {
            var entry = Entry(1, "admin", action, "target");
            if (!StaffChanges.IsStaffChange(entry))
                continue;
            Assert.False(
                StaffChanges.Read(entry).Before.StartsWith(StaffChanges.Words(action), StringComparison.Ordinal),
                $"AuditActions.{action} has no sentence in StaffChanges and is not on its 'not a change' list.");
        }
    }

    [Theory]
    [InlineData("admin", "LoginSucceeded")]
    [InlineData("admin", "LoginFailed")]
    [InlineData("admin", "LoginBlocked")]
    [InlineData("admin", "Logout")]
    [InlineData("operator1", "AccessDenied")]
    [InlineData("operator1", "SessionRevoked")]
    [InlineData("system", "RetentionSweep")]
    [InlineData("system", "CameraUpdated")]
    [InlineData("", "CameraUpdated")]
    [InlineData("admin", "DoorCommandDuplicateBlocked")]
    [InlineData("admin", "DoorOpened")]
    [InlineData("admin", "VisitorPassScanDenied")]
    public void SignIn_Refusals_AndWhatTheSystemDid_AreNotChangesByStaff(string user, string action)
    {
        Assert.False(StaffChanges.IsStaffChange(Entry(1, user, action, "x")));
    }

    [Fact]
    public void TheNewestFive_AreTaken_AfterTheNoiseIsLeftOut()
    {
        var entries = new List<AuditEntryDto>();
        for (int i = 1; i <= 8; i++)
        {
            entries.Add(Entry(i * 2, "admin", "CameraUpdated", "Camera " + i, minutesAgo: i * 10));
            entries.Add(Entry(i * 2 + 1, "admin", "LoginSucceeded", "", minutesAgo: i * 10 - 1));
        }

        var changes = StaffChanges.Newest(entries, 5);

        Assert.Equal(5, changes.Count);
        Assert.Equal(["Camera 1", "Camera 2", "Camera 3", "Camera 4", "Camera 5"], changes.Select(change => change.Subject));
        Assert.All(changes, change => Assert.DoesNotContain("details", change.Text));
        Assert.Empty(StaffChanges.Newest([], 5));
    }

    // ====================================================================
    // The queries, on a throwaway SQLite file
    // ====================================================================

    private sealed class Scratch : IDisposable
    {
        private readonly string _path = TestTempRoot.NewPath("ui4-board", ".db");

        public SqliteFaceDatabase Db { get; }

        /// <summary>A moment of today, local time, that is never tomorrow.</summary>
        public static DateTime TodayUtc(int minute = 0) =>
            DateTime.SpecifyKind(DateTime.Today, DateTimeKind.Local).AddMinutes(1 + minute).ToUniversalTime();

        public Scratch()
        {
            Db = new SqliteFaceDatabase(NullLogger<SqliteFaceDatabase>.Instance, _path);
        }

        public int Camera(string name, bool enabled = true, string purpose = "Face") =>
            Db.SaveCamera(new CameraDevice { Name = name, Source = "verify-no-camera", Enabled = enabled, Purpose = purpose });

        public int Person(string name, string status = "Active") =>
            Db.SavePerson(new Person { Name = name, RegistrationNo = "REG-" + name.Replace(" ", ""), PersonType = "Student", Status = status });

        public int Sighting(string camera, int? personId, int minute = 0, string? snapshot = null,
            string category = "Normal", bool simulated = false, DateTime? atUtc = null,
            string classification = EventClassification.Observation) =>
            Db.SaveAccessLog(new AccessLog
            {
                TimestampUtc = atUtc ?? TodayUtc(minute), PersonId = personId, CameraId = camera, Similarity = 0.8,
                IsMatch = personId.HasValue, Direction = "Entry", Decision = personId.HasValue ? "Grant" : "Review",
                Category = personId.HasValue ? category : "Unknown", EventClassification = classification,
                VerificationLevel = VerificationLevel.Unverified, SnapshotFile = snapshot, IsSimulated = simulated
            });

        public int Plate(string camera, string text, int minute = 0, string category = "Normal", string? crop = null) =>
            Db.SavePlateEvent(new PlateEvent
            {
                TimestampUtc = TodayUtc(minute), PlateText = text, CameraId = camera, Score = 0.9, Category = category,
                CropFile = crop, CropStatus = crop == null ? "Unrecorded" : "Recorded"
            });

        public Task<LiveBoardDto> Board(UserScope? scope = null) =>
            new GetLiveBoardQueryHandler(Db).Handle(new GetLiveBoardQuery(scope), Ct);

        public void Dispose()
        {
            Db.Dispose();
            TestTempRoot.TryDelete(_path);
        }
    }

    [Fact]
    public async Task AnEmptyDatabase_GivesAnEmptyBoard()
    {
        using var t = new Scratch();

        var board = await t.Board();

        Assert.Equal(TodayNumbersDto.Empty, board.Today);
        Assert.Empty(board.Cameras);
        Assert.Equal(0, board.CamerasTurnedOff);
    }

    [Fact]
    public async Task TheBoard_CountsTodayOnly_AndNeverATestRecord()
    {
        using var t = new Scratch();
        t.Camera(GateA);
        int amna = t.Person("Amna Riaz");
        int bilal = t.Person("Bilal Khan");

        t.Sighting(GateA, amna, minute: 1);
        t.Sighting(GateA, amna, minute: 2);
        t.Sighting(GateA, bilal, minute: 3, category: PersonCategory.Blacklist);
        t.Sighting(GateA, null, minute: 4);
        t.Sighting(GateA, t.Person("Test Person"), minute: 5, simulated: true);                       // a test record
        t.Sighting(GateA, t.Person("Yesterday Person"), atUtc: Scratch.TodayUtc().AddDays(-1));       // not today
        t.Plate(GateA, "LEB 1234", minute: 6);
        t.Plate(GateA, "ABC 777", minute: 7, category: PersonCategory.Blacklist);

        var board = await t.Board();

        Assert.Equal(2, board.Today.KnownPeople);
        Assert.Equal(2, board.Today.WatchlistMatches);
        Assert.Equal(2, board.Today.PlateReads);
        Assert.Equal(0, board.Today.AccessRecords);

        var camera = Assert.Single(board.Cameras);
        Assert.Equal(6, camera.SightingsToday);                // four sightings and two plate reads
        Assert.Null(camera.NewestPicture);                     // none of them kept a picture
        Assert.Null(camera.Health);                            // the Worker never reported this camera
    }

    [Fact]
    public async Task ACamerasFacts_AreItsOwn_WithTheNewestPictureThatCanStillBeShown()
    {
        using var t = new Scratch();
        int gateA = t.Camera(GateA);
        t.Camera(GateB, purpose: "Both");
        t.Camera("Old yard", enabled: false);
        int amna = t.Person("Amna Riaz");

        t.Sighting(GateA, amna, minute: 1, snapshot: "match_first.jpg");
        t.Sighting(GateA, null, minute: 2, snapshot: "unknown_second.jpg");
        t.Sighting(GateA, amna, minute: 3);                                    // newer, but no picture
        t.Plate(GateB, "LEB 1234", minute: 4, crop: "plate_one.jpg");
        t.Db.SaveDeviceHealth(new DeviceHealth { DeviceId = GateA, DeviceType = "Camera", IsOnline = true, LastSeenUtc = DateTime.UtcNow, LastFrameUtc = DateTime.UtcNow });

        var board = await t.Board();

        Assert.Equal(1, board.CamerasTurnedOff);
        Assert.Equal(2, board.Cameras.Count);                                  // a camera that is turned off has no tile
        Assert.DoesNotContain(board.Cameras, camera => camera.Name == "Old yard");

        var a = board.Cameras.Single(camera => camera.Name == GateA);
        Assert.Equal(gateA, a.Id);
        Assert.Equal(3, a.SightingsToday);
        Assert.Equal("unknown_second.jpg", a.NewestPicture?.EvidenceFile);
        Assert.NotNull(a.Health);

        var b = board.Cameras.Single(camera => camera.Name == GateB);
        Assert.Equal("Gate B", b.DisplayName);
        Assert.Equal(1, b.SightingsToday);
        Assert.Equal("plate_one.jpg", b.NewestPicture?.EvidenceFile);
        Assert.Null(b.Health);
    }

    [Fact]
    public async Task AnExpiredPicture_IsNeverACamerasNewestPicture()
    {
        using var t = new Scratch();
        t.Camera(GateA);
        t.Sighting(GateA, null, minute: 1, snapshot: "unknown_kept.jpg");
        t.Sighting(GateA, null, minute: 2, snapshot: "unknown_gone.jpg");
        Assert.Equal(1, t.Db.MarkEvidenceExpired(IncidentEvidenceStorage.Snapshots, new[] { "unknown_gone.jpg" }, DateTime.UtcNow));

        var camera = Assert.Single((await t.Board()).Cameras);

        Assert.Equal("unknown_kept.jpg", camera.NewestPicture?.EvidenceFile);
    }

    [Fact]
    public async Task AScopedOperator_GetsOnlyItsOwnCamerasRecordsAndCounts()
    {
        using var t = new Scratch();
        t.Camera(GateA);
        t.Camera(GateB);
        t.Camera("Old yard", enabled: false);
        int amna = t.Person("Amna Riaz");
        int bilal = t.Person("Bilal Khan");
        int dua = t.Person("Dua Shah");

        t.Sighting(GateA, amna, minute: 1, snapshot: "match_a.jpg");
        t.Sighting(GateB, bilal, minute: 2, snapshot: "match_b.jpg");
        t.Sighting(GateB, dua, minute: 3, category: PersonCategory.Blacklist);
        t.Plate(GateA, "LEB 1234", minute: 4);
        t.Plate(GateB, "ABC 777", minute: 5, category: PersonCategory.Blacklist);
        t.Plate(GateB, "XYZ 999", minute: 6);

        var everything = await t.Board();
        Assert.Equal(3, everything.Today.KnownPeople);
        Assert.Equal(3, everything.Today.PlateReads);
        Assert.Equal(2, everything.Cameras.Count);
        Assert.Equal(1, everything.CamerasTurnedOff);

        // Gate A only: one camera, its person, its plate read; nothing of Gate B, and the
        // turned-off camera outside the scope is not even counted.
        var own = await t.Board(new UserScope(false, [GateA], [], "operator1"));
        Assert.Equal(GateA, Assert.Single(own.Cameras).Name);
        Assert.Equal(2, own.Cameras[0].SightingsToday);
        Assert.Equal(1, own.Today.KnownPeople);
        Assert.Equal(0, own.Today.WatchlistMatches);
        Assert.Equal(1, own.Today.PlateReads);
        Assert.Equal(0, own.CamerasTurnedOff);

        // An assigned person is seen wherever they were; a plate read never follows a person.
        var person = await t.Board(new UserScope(false, [], [dua], "operator2"));
        Assert.Empty(person.Cameras);
        Assert.Equal(1, person.Today.KnownPeople);
        Assert.Equal(1, person.Today.WatchlistMatches);
        Assert.Equal(0, person.Today.PlateReads);

        // An empty scope sees nothing.
        var nothing = await t.Board(UserScope.Empty);
        Assert.Equal(TodayNumbersDto.Empty, nothing.Today);
        Assert.Empty(nothing.Cameras);
    }

    [Fact]
    public async Task ServiceHealth_LeavesOutWhatWasNeverReported()
    {
        using var t = new Scratch();

        var bare = await new GetServiceHealthQueryHandler(t.Db).Handle(new GetServiceHealthQuery(), Ct);
        Assert.True(bare.DatabaseAvailable);
        Assert.Equal(HealthLevel.Unknown, bare.Worker?.Level);        // no heartbeat yet
        Assert.Null(bare.Recognition);
        Assert.Null(bare.Delivery);

        t.Db.SaveDeviceHealth(new DeviceHealth { DeviceId = SystemHealthDeviceIds.VisionWorker, DeviceType = "Service", IsOnline = true, LastSeenUtc = DateTime.UtcNow });
        t.Db.SaveNotification(new NotificationRecord { RuleKey = "BlacklistFace", Subject = "Watchlist match", Channel = "Email", Status = "Sent" });

        var live = await new GetServiceHealthQueryHandler(t.Db).Handle(new GetServiceHealthQuery(), Ct);
        Assert.Equal(HealthLevel.Healthy, live.Worker?.Level);
        Assert.Null(live.Recognition);
        Assert.Equal(1, live.Delivery?.Total);
    }

    [Fact]
    public async Task PeopleWithoutACameraPhoto_AreActivePeopleWithNoCameraTemplate()
    {
        using var t = new Scratch();
        int withCamera = t.Person("Amna Riaz");
        int photoOnly = t.Person("Bilal Khan");
        int removed = t.Person("Dua Shah");
        t.Person("Nobody Yet");
        t.Person("Left Campus", status: "Inactive");

        t.Db.SaveFaceTemplateSource(new FaceTemplateSource { PersonId = withCamera, SourceKey = "cam-1", FileSha256 = "a1", Origin = FaceTemplateOrigins.Camera, CameraName = GateA });
        t.Db.SaveFaceTemplateSource(new FaceTemplateSource { PersonId = photoOnly, SourceKey = "photo-1", FileSha256 = "b2", Origin = FaceTemplateOrigins.Photo });
        int gone = t.Db.SaveFaceTemplateSource(new FaceTemplateSource { PersonId = removed, SourceKey = "cam-2", FileSha256 = "c3", Origin = FaceTemplateOrigins.Camera, CameraName = GateA });
        Assert.True(t.Db.MarkFaceTemplateSourceRemoved(gone, "admin", "blurred", DateTime.UtcNow));

        var handler = new GetPeopleWithoutCameraPhotoQueryHandler(t.Db);

        // Bilal (photo only), Dua (her camera photo was removed) and Nobody Yet.
        Assert.Equal(3, await handler.Handle(new GetPeopleWithoutCameraPhotoQuery(), Ct));
        Assert.Equal(1, await handler.Handle(new GetPeopleWithoutCameraPhotoQuery(new UserScope(false, [], [withCamera, photoOnly], "operator1")), Ct));
        Assert.Equal(0, await handler.Handle(new GetPeopleWithoutCameraPhotoQuery(UserScope.Empty), Ct));
    }
}
