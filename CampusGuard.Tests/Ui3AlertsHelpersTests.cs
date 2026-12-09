using CampusGuard.Core.Application.AccessLogs.Commands;
using CampusGuard.Core.Application.Activity;
using CampusGuard.Core.Application.Alerts;
using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Application.Incidents;
using CampusGuard.Core.Application.Users;
using CampusGuard.Core.Domain.AI;
using CampusGuard.Core.Domain.Common;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Infrastructure.Hardware;
using CampusGuard.Infrastructure.Persistence;
using CampusGuard.Web.Components.Pages;
using CampusGuard.Web.Components.UI;
using CampusGuard.Web.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace CampusGuard.Tests;

/// <summary>
/// UI-3 step 2: the pure rules behind the Alerts page. A stored message of
/// every kind the writers produce today is read into plain words; levels,
/// order, filters, the summary line, guidance, what a role may do, and the
/// evidence query with its scope rule.
/// </summary>
public class Ui3AlertsHelpersTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;
    private static readonly DateTime Now = new(2026, 12, 9, 18, 33, 0, DateTimeKind.Local);

    private const string GateCamera = "Main Gate [Group: Gates | Bldg: Main Block]";
    private const string AnprCamera = "ANPR [Group: Hostels | Bldg: Gate]";

    // ====================================================================
    // Stored messages, exactly as the writers produce them
    // ====================================================================

    private const string WatchlistFace = $"Blacklist face detected: Rashid Saleem at {GateCamera}.";
    private const string VipFace = $"VIP face detected: Dr Farah Khan at {GateCamera}.";
    private const string RestrictedPerson =
        $"RESTRICTED AREA VIOLATION: Amna Riaz detected in 'Server Room' by {GateCamera}. Not on the authorization list (default-deny).";
    private const string RestrictedUnknown =
        $"RESTRICTED AREA VIOLATION: UNKNOWN person detected in 'Server Room' by {GateCamera}. Not on the authorization list (default-deny).";
    private const string RestrictedReview =
        $"RESTRICTED AREA REVIEW: Identity unverified (gallery coverage incomplete) in 'Server Room' by {GateCamera}. " +
        "Authorization cannot be established; operator review required.";
    private const string RestrictedDegraded =
        $"RESTRICTED AREA ENFORCEMENT DEGRADED at {GateCamera}: policy/database lookup failed. " +
        "Access failed closed and no door was opened.";
    private const string AccessConfiguration =
        "ACCESS CONFIGURATION DEGRADED at Gate 1 Terminal: face-verification mapping could not be evaluated. " +
        "Transaction failed closed and no door command was issued.";
    private const string CardFaceMismatch =
        $"CARD/FACE MISMATCH at rfid-gate-1: credential belongs to Amna Riaz but mapped camera {GateCamera} observed Bilal Khan. Transaction denied.";
    private const string InvalidCredential =
        "INVALID CREDENTIAL USED: 'CARD-0042' (Expired) assigned to Amna Riaz presented at rfid-gate-1 (Entry). Transaction rejected.";
    private const string PlateFuzzy =
        $"Blacklist plate hit at camera '{AnprCamera}': read 'ABA1234' fuzzy-matched to watchlist 'AB1234' (edit distance 1), " +
        "score 0.91, observed at 2026-12-09T13:15:00.0000000Z. Verify evidence before acting.";
    private const string PlateExact =
        $"Blacklist plate hit at camera '{AnprCamera}': read 'LEB5700', score 0.88, observed at 2026-12-09T13:15:00.0000000Z. " +
        "Verify evidence before acting.";
    private const string EnrolmentPhoto =
        "Enrollment photo 'amna_2.jpg' of 'Amna Riaz' (PersonId 7) matches 'Rashid Saleem' (PersonId 3, Blacklist) at 0.83. " +
        "The photo was NOT enrolled.";
    private const string GalleryConflict =
        "Gallery integrity: 2 cross-person face conflict(s). Worst: 'Amna Riaz' (PersonId 7) vs 'Amna R.' (PersonId 12) at 0.91. " +
        "Reconcile the duplicate identities - see the VisionWorker log for the full list.";
    private const string CameraOffline =
        $"Camera '{AnprCamera}' offline: no frame since 2026-12-09 17:52:10 (41 minutes). Check power, network and RTSP credentials. " +
        $"[health:camera-offline:{AnprCamera}:20261209T125210Z]";
    private const string CameraRestored =
        $"Camera '{AnprCamera}' restored: frames again after 44 minutes without a frame. " +
        $"[health:camera-offline:{AnprCamera}:20261209T125210Z:restored]";
    private const string WorkerSilent =
        "Vision Worker not responding: no heartbeat since 2026-12-09 18:01:00 (3 minutes). " +
        "Recognition, plate reading and camera alerts are not running. [health:worker-stale:VisionWorker:20261209T130100Z]";
    private const string WorkerStopped =
        "Vision Worker stopped: it reported a stop at 2026-12-09 18:01:00 and has not come back (3 minutes). " +
        "Recognition, plate reading and camera alerts are not running. [health:worker-stale:VisionWorker:20261209T130100Z]";
    private const string WorkerRestored =
        "Vision Worker running again: heartbeat back after 6 minutes. [health:worker-stale:VisionWorker:20261209T130100Z:restored]";
    private const string DashboardUnreachable =
        "Dashboard unreachable: no live hub connection and no answer from http://127.0.0.1:5193/healthz since " +
        "2026-12-09 18:01:00 (5 minutes). Operators may be looking at a stale page. " +
        "[health:dashboard-unreachable:Dashboard:20261209T130100Z]";
    private const string DashboardRestored =
        "Dashboard reachable again after 7 minutes. [health:dashboard-unreachable:Dashboard:20261209T130100Z:restored]";
    private const string RecognitionUnavailable =
        "Face recognition unavailable; face events suppressed. Reason: gallery load failed (2 of 14 templates unreadable)";
    private const string RecognitionRecovered = "Face recognition recovered; confirmation restarted from fresh evidence.";
    private const string GalleryRecovered = "Recognition gallery recovered; fresh recognition evidence required.";

    public static TheoryData<string, string, string, AlertKind, AlertGroup, string, string> StoredMessages => new()
    {
        { WatchlistFace, GateCamera, "High", AlertKind.WatchlistFace, AlertGroup.Person, "Watchlist match: Rashid Saleem", "Main Gate" },
        { VipFace, GateCamera, "Medium", AlertKind.VipFace, AlertGroup.Person, "VIP seen: Dr Farah Khan", "Main Gate" },
        { RestrictedPerson, GateCamera, "High", AlertKind.RestrictedAreaPerson, AlertGroup.RestrictedArea, "Amna Riaz in a restricted area", "Main Gate" },
        { RestrictedUnknown, GateCamera, "High", AlertKind.RestrictedAreaUnknown, AlertGroup.Unknown, "Unknown person in a restricted area", "Main Gate" },
        { RestrictedReview, GateCamera, "High", AlertKind.RestrictedAreaReview, AlertGroup.Unknown, "Unverified person in a restricted area", "Main Gate" },
        { RestrictedDegraded, GateCamera, "High", AlertKind.RestrictedAreaDegraded, AlertGroup.RestrictedArea, "Restricted area check failed", "Main Gate" },
        { AccessConfiguration, "Gate 1 Terminal", "High", AlertKind.AccessConfigurationDegraded, AlertGroup.Device, "Door set-up problem", "Gate 1 Terminal" },
        { CardFaceMismatch, "rfid-gate-1", "High", AlertKind.CardFaceMismatch, AlertGroup.Person, "Card and face do not match", "rfid-gate-1" },
        { InvalidCredential, "rfid-gate-1", "High", AlertKind.InvalidCredential, AlertGroup.Person, "Invalid card used", "rfid-gate-1" },
        { PlateFuzzy, AnprCamera, "High", AlertKind.WatchlistPlate, AlertGroup.Plate, "Watchlist plate: AB1234", "ANPR" },
        { PlateExact, AnprCamera, "High", AlertKind.WatchlistPlate, AlertGroup.Plate, "Watchlist plate: LEB5700", "ANPR" },
        { EnrolmentPhoto, "EnrollmentScreening", "Critical", AlertKind.EnrolmentScreening, AlertGroup.Person, "Enrolment photo looks like another person", "Enrolment" },
        { GalleryConflict, "EnrollmentScreening", "Warning", AlertKind.GalleryConflict, AlertGroup.Person, "Two people on record look alike", "Enrolment" },
        { CameraOffline, AnprCamera, "High", AlertKind.CameraOffline, AlertGroup.Device, "Camera offline: ANPR", "ANPR" },
        { CameraRestored, AnprCamera, "Low", AlertKind.CameraRestored, AlertGroup.Device, "Camera back online: ANPR", "ANPR" },
        { WorkerSilent, "Vision Worker", "Critical", AlertKind.WorkerStopped, AlertGroup.Device, "Vision Worker not responding", "Vision Worker" },
        { WorkerStopped, "Vision Worker", "Critical", AlertKind.WorkerStopped, AlertGroup.Device, "Vision Worker stopped", "Vision Worker" },
        { WorkerRestored, "Vision Worker", "Low", AlertKind.WorkerRestored, AlertGroup.Device, "Vision Worker running again", "Vision Worker" },
        { DashboardUnreachable, "Dashboard", "High", AlertKind.DashboardUnreachable, AlertGroup.Device, "Dashboard unreachable", "Dashboard" },
        { DashboardRestored, "Dashboard", "Low", AlertKind.DashboardRestored, AlertGroup.Device, "Dashboard reachable again", "Dashboard" },
        { RecognitionUnavailable, "Recognition health", "Warning", AlertKind.RecognitionDegraded, AlertGroup.Device, "Face recognition not working", "Vision Worker" },
        { RecognitionRecovered, "Recognition health", "Info", AlertKind.RecognitionRecovered, AlertGroup.Device, "Face recognition working again", "Vision Worker" },
        { GalleryRecovered, "Recognition health", "Info", AlertKind.RecognitionRecovered, AlertGroup.Device, "Face recognition working again", "Vision Worker" }
    };

    [Theory]
    [MemberData(nameof(StoredMessages))]
    public void EveryStoredMessage_IsReadIntoPlainWords(
        string message, string source, string level, AlertKind kind, AlertGroup group, string title, string where)
    {
        var reading = AlertReader.Read(message, source, level);

        Assert.Equal(kind, reading.Kind);
        Assert.Equal(group, reading.Group);
        Assert.Equal(title, reading.Title);
        Assert.Equal(where, reading.Where);
        Assert.False(reading.IsTest);

        // What an operator reads has no camera metadata, health marker, internal id, raw score or distance.
        var shown = new List<string> { reading.Title, reading.Sentence, reading.Where };
        shown.AddRange(reading.Facts.SelectMany(fact => new[] { fact.Label, fact.Value }));
        Assert.All(shown, text =>
        {
            Assert.DoesNotContain("[Group", text);
            Assert.DoesNotContain("Bldg:", text);
            Assert.DoesNotContain("[health:", text);
            Assert.DoesNotContain("PersonId", text);
            Assert.DoesNotContain("edit distance", text);
            Assert.DoesNotContain("0.8", text);
            Assert.DoesNotContain("0.9", text);
        });
        Assert.EndsWith(".", reading.Sentence);
        Assert.All(reading.Facts, fact => Assert.False(string.IsNullOrWhiteSpace(fact.Value)));

        // The stored message itself is never changed: an Admin still reads all of it.
        Assert.Equal(message, Assert.Single(reading.AdminDetails, fact => fact.Label == AlertReader.StoredMessageLabel).Value);
    }

    [Fact]
    public void TheSentence_KeepsEveryUsefulFactOfTheStoredMessage()
    {
        Assert.Equal("Rashid Saleem is on the watchlist and was seen at Main Gate.", Read(WatchlistFace, GateCamera).Sentence);
        Assert.Equal("Amna Riaz was seen in Server Room by Main Gate and is not on the list for this area.",
            Read(RestrictedPerson, GateCamera).Sentence);
        Assert.Equal("A person the system could not name was seen in Server Room by Main Gate.",
            Read(RestrictedUnknown, GateCamera).Sentence);
        Assert.Equal("At rfid-gate-1 the card belongs to Amna Riaz, but camera Main Gate saw Bilal Khan. Entry was refused.",
            Read(CardFaceMismatch, "rfid-gate-1").Sentence);
        Assert.Equal("Card CARD-0042 (Expired), assigned to Amna Riaz, was used at rfid-gate-1 (Entry). Entry was refused.",
            Read(InvalidCredential, "rfid-gate-1").Sentence);
        Assert.Equal(
            "Plate ABA1234 was read at ANPR. It is close to watchlist plate AB1234. Check the picture before acting.",
            Read(PlateFuzzy, AnprCamera).Sentence);
        Assert.Equal("Plate LEB5700 is on the watchlist and was read at ANPR. Check the picture before acting.",
            Read(PlateExact, AnprCamera).Sentence);
        Assert.Equal("A new photo of Amna Riaz looks like Rashid Saleem, who is on the watchlist. The photo was not enrolled.",
            Read(EnrolmentPhoto, "EnrollmentScreening").Sentence);
        Assert.Equal("ANPR has sent no picture since 2026-12-09 17:52:10 (41 minutes).", Read(CameraOffline, AnprCamera).Sentence);
        Assert.Equal("ANPR is sending pictures again, after 44 minutes without one.", Read(CameraRestored, AnprCamera).Sentence);

        var area = Read(RestrictedUnknown, GateCamera);
        Assert.Contains(new AlertFact("Area", "Server Room"), area.Facts);
        Assert.Contains(new AlertFact("Camera", "Main Gate"), area.Facts);
    }

    [Fact]
    public void RawScores_Distances_AndInternalIds_AreInTheAdminDetailsOnly()
    {
        var plate = Read(PlateFuzzy, AnprCamera);
        Assert.Contains(new AlertFact("Read score", "0.91"), plate.AdminDetails);
        Assert.Contains(new AlertFact("Edit distance", "1"), plate.AdminDetails);
        Assert.Contains(new AlertFact("Observed at", "2026-12-09T13:15:00.0000000Z"), plate.AdminDetails);

        var exact = Read(PlateExact, AnprCamera);
        Assert.DoesNotContain(exact.AdminDetails, fact => fact.Label == "Edit distance");   // an empty value is left out

        var photo = Read(EnrolmentPhoto, "EnrollmentScreening");
        Assert.Contains(new AlertFact("Person ids", "7 and 3"), photo.AdminDetails);
        Assert.Contains(new AlertFact("Match score", "0.83"), photo.AdminDetails);
        Assert.Contains(new AlertFact("Photo file", "amna_2.jpg"), photo.AdminDetails);

        var dashboard = Read(DashboardUnreachable, "Dashboard");
        Assert.Contains(new AlertFact("Address checked", "http://127.0.0.1:5193/healthz"), dashboard.AdminDetails);
        Assert.DoesNotContain("127.0.0.1", dashboard.Sentence);
    }

    [Fact]
    public void TheCameraName_IsNeverCut_InATitle()
    {
        // The old page cut the message at its first ':', which sits inside "[Group: ...]".
        Assert.Equal("Camera offline: ANPR", Read(CameraOffline, AnprCamera).Title);

        // A message no pattern knows: the same cut, after the metadata is taken out.
        var other = AlertReader.Read(
            $"Tailgating suspected at {GateCamera}: two people on one card, score 0.83 (PersonId 9).", GateCamera, "High");
        Assert.Equal(AlertKind.Other, other.Kind);
        Assert.Equal(AlertGroup.Other, other.Group);
        Assert.Equal("Tailgating suspected at Main Gate", other.Title);
        Assert.Equal("Tailgating suspected at Main Gate: two people on one card.", other.Sentence);
        Assert.Equal("Main Gate", other.Where);

        var capitals = AlertReader.Read("DOOR HELD OPEN: LAB 2, 40 SECONDS.", "Lab 2", "Medium");
        Assert.Equal("Door held open", capitals.Title);

        var empty = AlertReader.Read("", "", null);
        Assert.Equal("Security alert", empty.Title);
        Assert.Equal("The alert has no message.", empty.Sentence);
        Assert.Equal("Source not recorded", empty.Where);
        Assert.Equal(AlertSeverity.Medium, empty.Severity);
        Assert.Empty(empty.AdminDetails);
    }

    [Fact]
    public void ATestAlert_IsMarked_AndReadLikeARealOne()
    {
        var test = AlertReader.Read("[TEST] " + InvalidCredential, "rfid-gate-1", "High");
        Assert.True(test.IsTest);
        Assert.Equal(AlertKind.InvalidCredential, test.Kind);
        Assert.Equal("Invalid card used", test.Title);
    }

    [Fact]
    public void AMessageWrittenAfterTheSourceFix_ReadsTheSameAsAStoredOne()
    {
        // New alerts write the display name; stored ones still carry the full camera name.
        foreach (var (stored, source) in new[]
                 {
                     (WatchlistFace, GateCamera), (RestrictedPerson, GateCamera), (RestrictedReview, GateCamera),
                     (RestrictedDegraded, GateCamera), (CardFaceMismatch, "rfid-gate-1"), (PlateFuzzy, AnprCamera)
                 })
        {
            string written = stored
                .Replace(GateCamera, ActivityDevices.DisplayName(GateCamera))
                .Replace(AnprCamera, ActivityDevices.DisplayName(AnprCamera));
            Assert.NotEqual(stored, written);

            var before = AlertReader.Read(stored, source, "High");
            var after = AlertReader.Read(written, source, "High");
            Assert.Equal(before.Kind, after.Kind);
            Assert.Equal(before.Title, after.Title);
            Assert.Equal(before.Sentence, after.Sentence);
            Assert.Equal(before.Where, after.Where);
            Assert.Equal(before.Facts, after.Facts);
        }
    }

    [Fact]
    public void AllClearKinds_AreTheFourRestoredOnes()
    {
        Assert.True(Read(CameraRestored, AnprCamera).IsAllClear);
        Assert.True(Read(WorkerRestored, "Vision Worker").IsAllClear);
        Assert.True(Read(DashboardRestored, "Dashboard").IsAllClear);
        Assert.True(Read(RecognitionRecovered, "Recognition health").IsAllClear);
        Assert.False(Read(CameraOffline, AnprCamera).IsAllClear);
        Assert.False(Read(WatchlistFace, GateCamera).IsAllClear);
    }

    // ====================================================================
    // The source fix: new alerts name the camera by its display name
    // ====================================================================

    [Fact]
    public async Task ANewWatchlistAlert_NamesTheCameraPlainly_AndKeepsTheFullNameAsItsSource()
    {
        var db = new MockFaceDatabase();
        int personId = db.SavePerson(new Person
        {
            Name = "Rashid Saleem", RegistrationNo = Guid.NewGuid().ToString("N"), PersonType = "Visitor", Status = "Active"
        });
        db.SaveCamera(new CameraDevice
        {
            Name = GateCamera, Source = "verify-no-camera", Enabled = true, Direction = "Entry",
            OperationalPurpose = CameraOperationalPurpose.Observation
        });
        var handler = new RecordAccessEventCommandHandler(
            db, new MockHardwareRegistry(), NullLogger<RecordAccessEventCommandHandler>.Instance);

        var log = await handler.Handle(new RecordAccessEventCommand(
            personId, null, GateCamera, 0.81, true, "Entry", false, null, PersonCategory.Blacklist, null), Ct);

        var alert = Assert.Single(db.GetRecentAlerts(500), row => row.AccessLogId == log.Id);
        Assert.Equal("Blacklist face detected: Rashid Saleem at Main Gate.", alert.Message);
        Assert.Equal(GateCamera, alert.AlertSource);   // scope, grouping and filters still see the full name

        var reading = AlertReader.Read(alert.Message, alert.AlertSource, alert.AlertLevel);
        Assert.Equal("Watchlist match: Rashid Saleem", reading.Title);
        Assert.Equal("Main Gate", reading.Where);
    }

    [Fact]
    public void EveryAlertWriter_UsesTheDisplayNameInItsMessage_AndTheFullNameAsItsSource()
    {
        string access = Source("CampusGuard.Core", "Application", "AccessLogs", "Commands", "RecordAccessEvent.cs");
        Assert.Contains("ACCESS CONFIGURATION DEGRADED at {Activity.ActivityDevices.DisplayName(request.CameraId)}:", access);
        Assert.Contains("CARD/FACE MISMATCH at {Activity.ActivityDevices.DisplayName(accessRow.CameraId)}:", access);
        Assert.Contains("but mapped camera {Activity.ActivityDevices.DisplayName(observation.CameraId)} observed", access);
        Assert.Contains("ENFORCEMENT DEGRADED at {Activity.ActivityDevices.DisplayName(source)}:", access);
        Assert.Equal(2, Count(access, "in '{area.Name}' by {Activity.ActivityDevices.DisplayName(request.CameraId)}. "));
        Assert.Equal(2, Count(access, "{name} at {Activity.ActivityDevices.DisplayName(request.CameraId)}.\""));
        Assert.Equal(3, Count(access, "AlertSource = request.CameraId,"));
        Assert.Contains("AlertSource = accessRow.CameraId,", access);
        Assert.Contains("AlertSource = source,", access);

        string worker = Source("CampusGuard.VisionWorker", "HostedServices", "CameraWorker.cs");
        const string display = "CampusGuard.Core.Application.Activity.ActivityDevices.DisplayName";
        Assert.Contains("$\"Camera '{" + display + "(cam.Name)}' offline: no frame since", worker);
        Assert.Contains("$\"Camera '{" + display + "(cam.Name)}' restored: frames again", worker);
        Assert.Contains("Blacklist plate hit at camera '{" + display + "(task.CameraName)}': read", worker);

        // The source and the health episode still carry the camera's full name.
        Assert.Contains("_healthAlerts.RaiseOpened(episode, cam.Name, message,", worker);
        Assert.Contains("new PlateObservation(track.ReservationId, now, acceptedPlate, task.CameraName,", worker);
    }

    // ====================================================================
    // Levels
    // ====================================================================

    [Theory]
    [InlineData("Critical", AlertSeverity.Critical)]
    [InlineData("High", AlertSeverity.High)]
    [InlineData("Medium", AlertSeverity.Medium)]
    [InlineData("Low", AlertSeverity.Low)]
    [InlineData("Warning", AlertSeverity.Medium)]
    [InlineData("Info", AlertSeverity.Low)]
    [InlineData(" critical ", AlertSeverity.Critical)]
    [InlineData("HIGH", AlertSeverity.High)]
    [InlineData("Error", AlertSeverity.High)]
    [InlineData("Information", AlertSeverity.Low)]
    [InlineData("", AlertSeverity.Medium)]
    [InlineData(null, AlertSeverity.Medium)]
    [InlineData("Something new", AlertSeverity.Medium)]
    public void EveryStoredLevel_IsMapped_AndAnUnknownOneIsMedium(string? level, AlertSeverity expected)
    {
        Assert.Equal(expected, AlertSeverities.Of(level));
    }

    [Fact]
    public void SeverityWordsAndColours_AreTheDesignGuides()
    {
        Assert.Equal("Critical", AlertSeverities.Label(AlertSeverity.Critical));
        Assert.Equal("High", AlertSeverities.Label(AlertSeverity.High));
        Assert.Equal("Medium", AlertSeverities.Label(AlertSeverity.Medium));
        Assert.Equal("Low", AlertSeverities.Label(AlertSeverity.Low));

        Assert.Equal(Tone.Danger, AlertsView.ToneOf(AlertSeverity.Critical));
        Assert.Equal(Tone.Warning, AlertsView.ToneOf(AlertSeverity.High));
        Assert.Equal(Tone.Info, AlertsView.ToneOf(AlertSeverity.Medium));
        Assert.Equal(Tone.Device, AlertsView.ToneOf(AlertSeverity.Low));

        // Every kind has an icon of its own.
        var icons = Enum.GetValues<AlertGroup>().Select(AlertsView.GroupIcon).ToList();
        Assert.All(icons, icon => Assert.StartsWith("M", icon));
        Assert.Equal(icons.Count, icons.Distinct().Count());
    }

    // ====================================================================
    // The list: open count, order, filters, summary
    // ====================================================================

    private static AlertDto Dto(
        int id, int minutesAgo, string level = "High", bool acknowledged = false,
        string message = WatchlistFace, string source = GateCamera, ObservationAlertGroup? group = null) =>
        new(id, Now.AddMinutes(-minutesAgo).ToUniversalTime(), Now.AddMinutes(-minutesAgo), source, message, level,
            acknowledged, null, group);

    private static AlertReading Read(string message, string source, string level = "High") =>
        AlertReader.Read(message, source, level);

    private static List<AlertItem> Board() => AlertBoard.Read(
    [
        Dto(1, minutesAgo: 2, level: "High"),
        Dto(2, minutesAgo: 41, level: "High", message: CameraOffline, source: AnprCamera),
        Dto(3, minutesAgo: 5, level: "Critical", message: WorkerSilent, source: "Vision Worker"),
        Dto(4, minutesAgo: 90, level: "Critical", acknowledged: true, message: EnrolmentPhoto, source: "EnrollmentScreening"),
        Dto(5, minutesAgo: 60 * 30, level: "Low", message: CameraRestored, source: AnprCamera),
        Dto(6, minutesAgo: 10, level: "Warning", acknowledged: true, message: GalleryConflict, source: "EnrollmentScreening"),
        Dto(7, minutesAgo: 20, level: "High", message: PlateFuzzy, source: AnprCamera)
    ]);

    [Fact]
    public void TheOpenNumber_IsTheSidebarBadgesNumber()
    {
        var items = Board();
        var alerts = items.Select(item => item.Alert).ToList();

        Assert.Equal(OpenAlertCounter.CountOpen(alerts), AlertBoard.OpenCount(items));
        Assert.Equal(5, AlertBoard.OpenCount(items));
        Assert.Equal(5, AlertsView.StatusChips(items).Single(chip => chip.Value == "open").Count);
    }

    [Fact]
    public void TheOrder_IsNotAcknowledged_ThenSeverity_ThenLongestWaiting()
    {
        var ordered = AlertBoard.Order(Board()).Select(item => item.Alert.Id).ToList();

        // Open: Critical (3); High, oldest first (2, 7, 1); Low (5). Then acknowledged: Critical (4), Medium (6).
        Assert.Equal([3, 2, 7, 1, 5, 4, 6], ordered);

        // Among acknowledged alerts of one severity the newest comes first: nobody is waiting for them.
        var done = AlertBoard.Order(AlertBoard.Read(
        [
            Dto(1, minutesAgo: 50, acknowledged: true), Dto(2, minutesAgo: 5, acknowledged: true)
        ]));
        Assert.Equal([2, 1], done.Select(item => item.Alert.Id));
    }

    [Fact]
    public void TheFilters_DefaultToOpen_AndNarrowBySeverityKindDateAndSearch()
    {
        var items = Board();
        List<int> Ids(AlertFilter filter) => AlertBoard.Apply(items, filter, Now).Select(item => item.Alert.Id).ToList();

        Assert.True(AlertFilter.Default.IsDefault);
        Assert.Equal(AlertStatusFilter.Open, AlertFilter.Default.Status);
        Assert.Equal([3, 2, 7, 1, 5], Ids(AlertFilter.Default));
        Assert.Equal([4, 6], Ids(new AlertFilter(AlertStatusFilter.Acknowledged)));
        Assert.Equal([3, 2, 7, 1, 5, 4, 6], Ids(new AlertFilter(AlertStatusFilter.All)));

        Assert.Equal([3], Ids(new AlertFilter(Severity: AlertSeverity.Critical)));
        Assert.Equal([2, 7, 1], Ids(new AlertFilter(Severity: AlertSeverity.High)));
        Assert.Equal([6], Ids(new AlertFilter(AlertStatusFilter.All, Severity: AlertSeverity.Medium)));   // "Warning" is Medium

        Assert.Equal([3, 2, 5], Ids(new AlertFilter(Group: AlertGroup.Device)));
        Assert.Equal([7], Ids(new AlertFilter(Group: AlertGroup.Plate)));
        Assert.Equal([1, 4, 6], Ids(new AlertFilter(AlertStatusFilter.All, Group: AlertGroup.Person)));

        Assert.Equal([3, 2, 7, 1], Ids(new AlertFilter(Date: AlertDateFilter.Today)));
        Assert.Equal([3, 2, 7, 1, 5], Ids(new AlertFilter(Date: AlertDateFilter.Last7Days)));

        // Search: the plain title, the place, the kind, and the stored text too.
        Assert.Equal([1], Ids(new AlertFilter(Search: "rashid")));
        Assert.Equal([2, 7, 5], Ids(new AlertFilter(Search: "anpr")));
        Assert.Equal([7], Ids(new AlertFilter(Search: "ABA1234")));
        Assert.Equal([3, 2, 5], Ids(new AlertFilter(Search: "devices")));
        Assert.Equal([2, 7, 5], Ids(new AlertFilter(Search: "Hostels")));   // the stored camera name still finds it
        Assert.Empty(Ids(new AlertFilter(Search: "nobody")));

        Assert.False(new AlertFilter(Search: "x").IsDefault);
    }

    [Fact]
    public void TheChips_MapToTheFilters_AndBack()
    {
        var items = Board();

        Assert.Equal(["open", "acknowledged", "all"], AlertsView.StatusChips(items).Select(chip => chip.Value));
        Assert.Equal([5, 2, 7], AlertsView.StatusChips(items).Select(chip => chip.Count));
        foreach (var status in Enum.GetValues<AlertStatusFilter>())
            Assert.Equal(status, AlertsView.StatusOf(AlertsView.ChipOf(status)));
        Assert.Equal(AlertStatusFilter.Open, AlertsView.StatusOf("nonsense"));

        Assert.Equal(["all", "critical", "high", "medium", "low"], AlertsView.SeverityChips.Select(chip => chip.Value));
        foreach (var severity in Enum.GetValues<AlertSeverity>())
            Assert.Equal(severity, AlertsView.SeverityOf(AlertsView.ChipOf(severity)));
        Assert.Null(AlertsView.SeverityOf("all"));

        // "Other" is a chip only while a loaded alert has that kind.
        Assert.Equal(["all", "person", "restricted", "unknown", "plate", "device"],
            AlertsView.KindChips(items).Select(chip => chip.Value));
        var withOther = AlertBoard.Read([Dto(9, 1, message: "Something nobody planned for.", source: "Lab")]);
        Assert.Equal("other", AlertsView.KindChips(withOther)[^1].Value);
        foreach (var group in Enum.GetValues<AlertGroup>())
            Assert.Equal(group, AlertsView.GroupOf(AlertsView.ChipOf(group)));
        Assert.Null(AlertsView.GroupOf("all"));

        // "Last 24 hours" is gone.
        Assert.Equal(["Today", "7 days", "All loaded"], AlertsView.DateChips.Select(chip => chip.Label));
        foreach (var date in Enum.GetValues<AlertDateFilter>())
            Assert.Equal(date, AlertsView.DateOf(AlertsView.ChipOf(date)));
    }

    [Fact]
    public void TheSummaryLine_SaysOpen_Critical_AndTheLongestWait()
    {
        Assert.Equal("5 open · 1 critical · oldest has waited 1 day", AlertBoard.Summary(Board(), Now));

        var three = AlertBoard.Read(
        [
            Dto(1, 2, "Critical"), Dto(2, 41), Dto(3, 21), Dto(4, 300, acknowledged: true)
        ]);
        Assert.Equal("3 open · 1 critical · oldest has waited 41 min", AlertBoard.Summary(three, Now));

        var calm = AlertBoard.Read([Dto(1, 12, "Low")]);
        Assert.Equal("1 open · oldest has waited 12 min", AlertBoard.Summary(calm, Now));   // no "0 critical"

        Assert.Equal("No open alerts.", AlertBoard.Summary(AlertBoard.Read([Dto(1, 5, acknowledged: true)]), Now));
        Assert.Equal("No open alerts.", AlertBoard.Summary([], Now));
    }

    [Theory]
    [InlineData(0, "under a minute")]
    [InlineData(59, "under a minute")]
    [InlineData(60, "1 min")]
    [InlineData(41 * 60 + 30, "41 min")]
    [InlineData(3600, "1 h")]
    [InlineData(3 * 3600 + 12 * 60, "3 h 12 min")]
    [InlineData(24 * 3600, "1 day")]
    [InlineData(2 * 24 * 3600 + 5 * 3600, "2 days")]
    public void TheWaitingText_IsShortAndPlain(int seconds, string expected)
    {
        Assert.Equal(expected, AlertBoard.Waited(TimeSpan.FromSeconds(seconds)));
    }

    [Fact]
    public void TheAgeLine_AndTheListItemWords()
    {
        var open = AlertBoard.Read([Dto(1, 41)])[0];
        var done = AlertBoard.Read([Dto(2, 41, acknowledged: true)])[0];

        Assert.Equal("Waiting 41 min", AlertBoard.AgeLine(open, Now));
        Assert.Equal("Acknowledged", AlertBoard.AgeLine(done, Now));
        Assert.Equal("Main Gate · 17:52:00", AlertsView.WhereLine(open, Now));
        Assert.Equal("High. Watchlist match: Rashid Saleem. Main Gate. Waiting 41 min. Show details.",
            AlertsView.OpenLabel(open, Now));
    }

    [Fact]
    public void TheTimeline_SaysOnlyWhatIsStored()
    {
        var open = AlertBoard.Read([Dto(1, 5)])[0];
        var lines = AlertBoard.Timeline(open);
        Assert.Equal(2, lines.Count);
        Assert.Equal(open.Alert.TimestampLocal, lines[0].When);
        Assert.Equal("Alert opened. Rashid Saleem is on the watchlist and was seen at Main Gate.", lines[0].Text);
        Assert.Null(lines[1].When);
        Assert.Equal("Not acknowledged yet.", lines[1].Text);

        // Who acknowledged and when is not stored on an alert: the line has no name and no time.
        var done = AlertBoard.Timeline(AlertBoard.Read([Dto(2, 5, acknowledged: true)])[0]);
        Assert.Equal("Acknowledged.", done[^1].Text);
        Assert.Null(done[^1].When);

        // A grouped alert: first sighting, the alert, the latest sighting.
        DateTime opened = Now.AddMinutes(-5).ToUniversalTime();
        var group = new ObservationAlertGroup(3, GateCamera, "Unknown", opened, opened.AddSeconds(-20), opened.AddSeconds(40), 3, "k");
        var grouped = AlertBoard.Timeline(AlertBoard.Read([Dto(3, 5, message: RestrictedUnknown, group: group)])[0]);
        Assert.Equal(4, grouped.Count);
        Assert.Equal("First sighting of this group.", grouped[0].Text);
        Assert.StartsWith("Alert opened.", grouped[1].Text);
        Assert.Equal(
            "Latest of 3 sightings at this camera, grouped into this alert. They may be different people.", grouped[2].Text);
        Assert.Equal(opened.AddSeconds(40).ToLocalTime(), grouped[2].When);
    }

    // ====================================================================
    // Guidance, and what a role may do
    // ====================================================================

    [Fact]
    public void EveryKind_HasTwoToFourSteps_AndAnUnknownKindGetsTheDefault()
    {
        foreach (var kind in Enum.GetValues<AlertKind>())
        {
            var steps = AlertGuidance.Steps(kind);
            Assert.InRange(steps.Count, 2, 4);
            Assert.All(steps, step =>
            {
                Assert.False(string.IsNullOrWhiteSpace(step));
                Assert.True(step.Length <= 110, step);
            });
        }

        Assert.Same(AlertGuidance.Default, AlertGuidance.Steps(AlertKind.Other));
        Assert.Same(AlertGuidance.Default, AlertGuidance.Steps((AlertKind)999));
        Assert.Equal(3, AlertGuidance.Default.Count);

        Assert.Equal("Compare the snapshot with the photo on record. Is it the same person?",
            AlertGuidance.Steps(AlertKind.WatchlistFace)[0]);
        Assert.Equal("Ask the nearest guard to check the power light on the camera.",
            AlertGuidance.Steps(AlertKind.CameraOffline)[0]);
        Assert.Equal("Nothing to fix: the problem has ended.", AlertGuidance.Steps(AlertKind.CameraRestored)[0]);

        // The steps never ask for something the page cannot do.
        foreach (var kind in Enum.GetValues<AlertKind>())
            Assert.All(AlertGuidance.Steps(kind), step =>
            {
                Assert.DoesNotContain("Close the alert", step);
                Assert.DoesNotContain("false alarm", step, StringComparison.OrdinalIgnoreCase);
            });
    }

    [Theory]
    [InlineData(AccessControl.Admin, true, true, true, true)]
    [InlineData(AccessControl.Operator, true, true, false, false)]
    [InlineData(AccessControl.Viewer, false, false, false, false)]
    [InlineData("", false, false, false, false)]
    [InlineData(null, false, false, false, false)]
    public void WhatARoleMayDo(string? role, bool acknowledge, bool incident, bool rules, bool adminDetails)
    {
        Assert.Equal(acknowledge, AlertsView.CanAcknowledge(role));
        Assert.Equal(incident, AlertsView.CanCreateIncident(role));
        Assert.Equal(rules, AlertsView.CanEditRules(role));
        Assert.Equal(adminDetails, AlertsView.CanSeeAdminDetails(role));
    }

    [Fact]
    public void TheLinks_GoOnlyWhereTheRoleMayGo()
    {
        var watchlist = AlertBoard.Read([Dto(11, 2) with { AccessLogId = 40 }])[0];
        var person = ActivityRecordMapper.From(
            new AccessLog
            {
                Id = 40, TimestampUtc = DateTime.UtcNow, PersonId = 7, CameraId = GateCamera, IsMatch = true,
                Decision = "Reject", Category = PersonCategory.Blacklist, EventClassification = EventClassification.Observation
            },
            new Person { Id = 7, Name = "Rashid Saleem", RegistrationNo = "V-17" }, false, []);

        var none = new AlertEvidenceDto(11, person, false, null, null);
        Assert.Equal(
            [
                new ActivityLink("Create incident", "/incidents?alertId=11"),
                new ActivityLink("Open the related record", "/camera-matches"),
                new ActivityLink("Open person", "/persons?q=V-17")
            ],
            AlertsView.Links(watchlist, none, AccessControl.Operator));

        // An incident exists: the link opens it, and no second one is offered.
        var linked = new AlertEvidenceDto(11, person, false, 5, "INC-0005");
        var withIncident = AlertsView.Links(watchlist, linked, AccessControl.Admin);
        Assert.Equal(new ActivityLink("Open incident INC-0005", "/incidents?incidentId=5"), withIncident[0]);
        Assert.DoesNotContain(withIncident, link => link.Label == "Create incident");

        // No evidence read yet (or not available): still the alert's own links.
        Assert.Equal(
            [
                new ActivityLink("Create incident", "/incidents?alertId=11"),
                new ActivityLink("Open the related record", "/camera-matches")
            ],
            AlertsView.Links(watchlist, null, AccessControl.Operator));

        // A camera problem: the cameras page is the Administrator's; system health is for everyone.
        var offline = AlertBoard.Read([Dto(12, 41, message: CameraOffline, source: AnprCamera)])[0];
        Assert.Equal(["Create incident", "Open cameras", "Open system health"],
            AlertsView.Links(offline, null, AccessControl.Admin).Select(link => link.Label));
        Assert.Equal(["Create incident", "Open system health"],
            AlertsView.Links(offline, null, AccessControl.Operator).Select(link => link.Label));

        var unknown = AlertBoard.Read([Dto(13, 3, message: RestrictedUnknown)])[0];
        Assert.Contains(new ActivityLink("Review unknown faces", "/unknowns"),
            AlertsView.Links(unknown, null, AccessControl.Operator));

        // A Viewer cannot open the page; if one ever reached these rules, nothing would create or change.
        Assert.DoesNotContain(AlertsView.Links(watchlist, none, AccessControl.Viewer), link => link.Label == "Create incident");
    }

    [Fact]
    public void HowSure_IsTheStoredOutcomeInWords_NeverANumber()
    {
        Assert.Null(AlertsView.HowSure(null));

        ActivityRecordDto Face(string category, bool isMatch, string decision, int? personId) => ActivityRecordMapper.From(
            new AccessLog
            {
                Id = 1, TimestampUtc = DateTime.UtcNow, PersonId = personId, CameraId = "Gate A", IsMatch = isMatch,
                Similarity = 0.8123, Decision = decision, Category = category,
                EventClassification = EventClassification.Observation
            },
            personId.HasValue ? new Person { Id = personId.Value, Name = "Rashid Saleem" } : null, false, []);

        var watchlist = AlertsView.HowSure(Face(PersonCategory.Blacklist, true, "Reject", 7))!;
        Assert.Equal(Tone.Danger, watchlist.Tone);
        Assert.Equal("Named as a watchlist person", watchlist.Heading);

        var unknown = AlertsView.HowSure(Face("Unknown", false, "Reject", null))!;
        Assert.Equal(Tone.Warning, unknown.Tone);
        Assert.Equal("Not recognised", unknown.Heading);

        var plate = AlertsView.HowSure(ActivityRecordMapper.From(
            new PlateEvent { Id = 2, PlateText = "AB1234", CameraId = "ANPR", Score = 0.91, Category = "Blacklist" }, []))!;
        Assert.Equal(Tone.Danger, plate.Tone);
        Assert.Equal("Read as a watchlist plate", plate.Heading);

        foreach (var confidence in new[] { watchlist, unknown, plate })
        {
            Assert.DoesNotMatch(@"\d", confidence.Heading);
            Assert.DoesNotMatch(@"\d", confidence.Line);
            Assert.DoesNotContain("%", confidence.Line);
        }

        Assert.Equal("/enrollment-photo/7", AlertsView.EnrolledPhotoUrl(7));
    }

    // ====================================================================
    // Rules and delivery (pure parts)
    // ====================================================================

    [Fact]
    public void RuleNamesAndChecks_ArePlain_AndTheSameAsTheCommands()
    {
        Assert.Equal("Watchlist face", AlertsView.RuleName("BlacklistFace"));
        Assert.Equal("Watchlist plate", AlertsView.RuleName("BlacklistPlate"));
        Assert.Equal("Camera offline", AlertsView.RuleName("CameraOffline"));
        Assert.Equal("Possible spoof", AlertsView.RuleName("SpoofAttempt"));
        Assert.Equal("Vision Worker not responding", AlertsView.RuleName("WorkerStale"));
        Assert.Equal("Dashboard unreachable", AlertsView.RuleName("DashboardUnreachable"));
        Assert.Equal("RestrictedAreaViolation", AlertsView.RuleName("RestrictedAreaViolation"));
        Assert.Equal("Unknown rule", AlertsView.RuleName(" "));

        Assert.True(AlertsView.HasThreshold("CameraOffline"));
        Assert.True(AlertsView.HasThreshold("WorkerStale"));
        Assert.True(AlertsView.HasThreshold("DashboardUnreachable"));
        Assert.False(AlertsView.HasThreshold("BlacklistFace"));

        Assert.Null(AlertsView.ValidateRule("BlacklistFace", 10, 0));
        Assert.Equal(AlertsView.CooldownError, AlertsView.ValidateRule("BlacklistFace", 0, 0));
        Assert.Null(AlertsView.ValidateRule("CameraOffline", 10, 5));
        Assert.Equal("The threshold must be between 1 and 1440 minutes.", AlertsView.ValidateRule("CameraOffline", 10, 0));
        Assert.Equal(AlertsView.ThresholdRangeError, AlertsView.ValidateRule("WorkerStale", 10, 1441));

        Assert.Equal("Nobody gets an email", AlertsView.RecipientsLine(""));
        Assert.Equal("1 person gets an email", AlertsView.RecipientsLine("a@example.test"));
        Assert.Equal("3 people get an email", AlertsView.RecipientsLine("a@example.test; b@example.test, c@example.test"));
    }

    [Fact]
    public void TheDeliveryList_FiltersAndCounts_WithNoRetry()
    {
        NotificationDto Note(int id, int minutesAgo, string rule, string status, string channel = "Email", string? error = null) =>
            new(id, Now.AddMinutes(-minutesAgo), rule, $"Subject {id}", channel, status, error);

        var history = new List<NotificationDto>
        {
            Note(1, 5, "CameraOffline", "Sent"),
            Note(2, 10, "BlacklistFace", "Failed", error: "SMTP timeout"),
            Note(3, 60 * 26, "BlacklistFace", "Sent"),
            Note(4, 1, "RestrictedAreaViolation", "sent", channel: "System"),
            Note(5, 2, "WorkerStale", "Pending"),
            Note(6, 3, "WorkerStale", "Odd")
        };

        Assert.Equal(1, AlertsView.FailedCount(history));
        Assert.Equal("Rules and delivery (1 failed)", AlertsView.DeliveryButtonLabel(1));
        Assert.Equal("Rules and delivery", AlertsView.DeliveryButtonLabel(0));
        Assert.Equal([6, 3, 1, 1], AlertsView.DeliveryStatusChips(history).Select(chip => chip.Count));

        List<int> Ids(string? status = null, string? rule = null, string? channel = null,
            AlertDateFilter date = AlertDateFilter.AllLoaded, string? search = null) =>
            AlertsView.FilterDeliveries(history, status, rule, channel, date, search, Now).Select(item => item.Id).ToList();

        Assert.Equal([4, 5, 6, 1, 2, 3], Ids());                         // newest first
        Assert.Equal([2], Ids(status: "failed"));
        Assert.Equal([4, 1, 3], Ids(status: "sent"));
        Assert.Equal([2, 3], Ids(rule: "BlacklistFace"));
        Assert.Equal([4], Ids(channel: "System"));
        Assert.Equal([4, 5, 6, 1, 2], Ids(date: AlertDateFilter.Today));
        Assert.Equal([2, 3], Ids(search: "watchlist"));                  // the plain rule name finds it
        Assert.Equal([5, 6], Ids(search: "workerstale"));

        Assert.Equal(Tone.Success, AlertsView.DeliveryTone("Sent"));
        Assert.Equal(Tone.Danger, AlertsView.DeliveryTone("Failed"));
        Assert.Equal(Tone.Warning, AlertsView.DeliveryTone("Pending"));
        Assert.Equal(Tone.Neutral, AlertsView.DeliveryTone("Odd"));
        Assert.Contains("not sent again by itself", AlertsView.NoRetryLine);
    }

    // ====================================================================
    // The evidence query (SQLite)
    // ====================================================================

    private sealed class TempDb : IDisposable
    {
        private readonly string _path = TestTempRoot.NewPath("ui3-alerts", ".db");

        public SqliteFaceDatabase Db { get; }

        public TempDb()
        {
            Db = new SqliteFaceDatabase(NullLogger<SqliteFaceDatabase>.Instance, _path);
            Db.SaveCamera(new CameraDevice { Name = "Gate A", Source = "verify-no-camera", Enabled = true, Purpose = "Face" });
            Db.SaveCamera(new CameraDevice { Name = "Gate B", Source = "verify-no-camera", Enabled = true, Purpose = "Face" });
        }

        public int Person(string name) =>
            Db.SavePerson(new Person { Name = name, RegistrationNo = "REG-" + name.Length, PersonType = "Visitor" });

        public int Sighting(string camera, int? personId, string? snapshot = null) =>
            Db.SaveAccessLog(new AccessLog
            {
                TimestampUtc = DateTime.UtcNow, PersonId = personId, CameraId = camera, Similarity = 0.81, IsMatch = personId.HasValue,
                Direction = "Entry", Decision = "Reject", Category = personId.HasValue ? PersonCategory.Blacklist : "Unknown",
                EventClassification = EventClassification.Observation, VerificationLevel = VerificationLevel.Unverified,
                SnapshotFile = snapshot
            });

        public int Alert(string source, string message, int? accessLogId = null, int? plateEventId = null) =>
            Db.SaveAlert(new Alert
            {
                TimestampUtc = DateTime.UtcNow, AlertSource = source, Message = message, AlertLevel = "High",
                AccessLogId = accessLogId, PlateEventId = plateEventId
            });

        public Task<AlertEvidenceDto?> Evidence(int alertId, UserScope? scope = null) =>
            new GetAlertEvidenceQueryHandler(Db).Handle(new GetAlertEvidenceQuery(alertId, scope), Ct);

        public void Dispose()
        {
            Db.Dispose();
            TestTempRoot.TryDelete(_path);
        }
    }

    private static UserScope ScopeOf(params string[] cameras) => new(false, cameras, [], "operator1");

    [Fact]
    public async Task Evidence_OfAnAlertInScope_IsItsRecord_WithThePersonAndTheSnapshot()
    {
        using var t = new TempDb();
        int person = t.Person("Rashid Saleem");
        int log = t.Sighting("Gate A", person, "match_20261209_183107_Gate_A.jpg");
        int alert = t.Alert("Gate A", "Blacklist face detected: Rashid Saleem at Gate A.", log);

        foreach (var scope in new[] { null, UserScope.Unscoped, ScopeOf("Gate A") })
        {
            var evidence = await t.Evidence(alert, scope);

            Assert.NotNull(evidence);
            Assert.Equal(alert, evidence!.AlertId);
            Assert.Equal($"F{log}", evidence.Record!.Key);
            Assert.Equal("Rashid Saleem", evidence.Record.DisplayName);
            Assert.Equal(ActivityOutcome.Watchlist, evidence.Record.Outcome);
            Assert.Equal("match_20261209_183107_Gate_A.jpg", evidence.Record.EvidenceFile);
            Assert.Equal(person, evidence.PersonId);
            Assert.False(evidence.EvidenceExpired);
            Assert.Null(evidence.IncidentId);
            Assert.Null(evidence.IncidentNumber);
        }
    }

    [Fact]
    public async Task Evidence_OutOfScope_OrMissing_IsNull_NeverAnError()
    {
        using var t = new TempDb();
        int log = t.Sighting("Gate B", t.Person("Rashid Saleem"), "match_other.jpg");
        int alert = t.Alert("Gate B", "Blacklist face detected: Rashid Saleem at Gate B.", log);
        int campusWide = t.Alert("Recognition health", RecognitionUnavailable);

        // The rule AcknowledgeAlertCommand uses: what the account may not acknowledge, it may not read.
        var scope = ScopeOf("Gate A");
        Assert.False(new AcknowledgeAlertCommand(alert).IsInScope(new RequestScope(t.Db, scope)));
        Assert.Null(await t.Evidence(alert, scope));
        Assert.Null(await t.Evidence(campusWide, scope));       // an alert with no record is Main Control Room only
        Assert.Null(await t.Evidence(alert, UserScope.Empty));

        Assert.Null(await t.Evidence(alert + 500));
        Assert.Null(await t.Evidence(0));
        Assert.Null(await t.Evidence(-3, scope));

        // The Main Control Room reads both; the campus-wide one has no record and no picture.
        Assert.NotNull((await t.Evidence(alert))!.Record);
        var health = await t.Evidence(campusWide, UserScope.Unscoped);
        Assert.NotNull(health);
        Assert.Null(health!.Record);
        Assert.Null(health.PersonId);
        Assert.False(health.EvidenceExpired);
    }

    [Fact]
    public async Task Evidence_SaysWhenThePictureExpired_AndNamesTheIncident()
    {
        using var t = new TempDb();
        int log = t.Sighting("Gate A", null, "unknown_20261209_181244_Gate_A.jpg");
        int alert = t.Alert("Gate A", RestrictedUnknown.Replace(GateCamera, "Gate A"), log);

        Assert.True(t.Db.MarkEvidenceExpired(
            IncidentEvidenceStorage.Snapshots, ["unknown_20261209_181244_Gate_A.jpg"], DateTime.UtcNow) > 0);

        int incident = t.Db.SaveIncident(new Incident
        {
            IncidentNumber = "INC-0007", Title = "Unknown person in the server room", Category = "Other",
            Severity = "High", Status = "New", CreatedBy = "admin"
        });
        t.Db.SaveIncidentLink(new IncidentLink { IncidentId = incident, LinkType = IncidentLinkTypes.Alert, ReferenceId = alert });

        var evidence = await t.Evidence(alert, ScopeOf("Gate A"));

        Assert.NotNull(evidence);
        Assert.True(evidence!.EvidenceExpired);
        Assert.Null(evidence.Record!.EvidenceFile);                 // the record stays, the picture is gone
        Assert.Equal(ActivitySubjectKind.Unknown, evidence.Record.SubjectKind);
        Assert.Null(evidence.PersonId);
        Assert.Equal(incident, evidence.IncidentId);
        Assert.Equal("INC-0007", evidence.IncidentNumber);
    }

    [Fact]
    public async Task Evidence_OfAPlateAlert_IsItsPlateEvent_ForTheMainControlRoomOnly()
    {
        using var t = new TempDb();
        int plate = t.Db.SavePlateEvent(new PlateEvent
        {
            TimestampUtc = DateTime.UtcNow, PlateText = "AB1234", CameraId = "Gate A", Score = 0.91,
            Category = PersonCategory.Blacklist, Decision = "Observed", Direction = "Entry", ObservationSource = "PassiveAnpr"
        });
        int alert = t.Alert("Gate A", PlateExact.Replace(AnprCamera, "Gate A"), plateEventId: plate);

        var evidence = await t.Evidence(alert, UserScope.Unscoped);
        Assert.Equal($"V{plate}", evidence!.Record!.Key);
        Assert.Equal("AB1234", evidence.Record.DisplayName);
        Assert.Equal(ActivityOutcome.WatchlistPlate, evidence.Record.Outcome);
        Assert.Null(evidence.PersonId);

        // SEC-1: a plate alert has neither an access event nor an observation group.
        Assert.Null(await t.Evidence(alert, ScopeOf("Gate A")));
    }

    // ---- helpers -------------------------------------------------------

    private static int Count(string text, string part)
    {
        int count = 0;
        for (int at = text.IndexOf(part, StringComparison.Ordinal); at >= 0;
             at = text.IndexOf(part, at + part.Length, StringComparison.Ordinal))
            count++;
        return count;
    }

    private static string Source(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "CampusGuard.slnx")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return File.ReadAllText(Path.Combine([dir!.FullName, .. parts]));
    }
}
