using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Application.Incidents;
using CampusGuard.Core.Application.Unknowns;
using CampusGuard.Core.Application.Unknowns.Commands;
using CampusGuard.Core.Application.Unknowns.Queries;
using CampusGuard.Core.Application.Users;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Infrastructure.Persistence;
using CampusGuard.Web.Components.Pages;
using CampusGuard.Web.Components.UI;
using CampusGuard.Web.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace CampusGuard.Tests;

/// <summary>
/// UI-3 step 4: the pure rules behind the Unknown faces page. The two new DTO
/// fields (decision d), counts, filter and order, the words for a record, what
/// each status offers to each role (decisions e and j), and how a decision is
/// taken back.
/// </summary>
public class Ui3UnknownsHelpersTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;
    private static readonly DateTime Now = new(2026, 12, 9, 18, 33, 0, DateTimeKind.Local);

    private const string GateCamera = "Main Gate [Group: Gates | Bldg: Main Block]";
    private const string HostelCamera = "Hostel Door [Group: Hostels | Bldg: H1]";

    private static UnknownReviewDto Record(
        int id, string status = UnknownLifecycle.New, string camera = GateCamera, int minutesAgo = 10,
        string snapshot = "unknown_1.jpg", string note = "", string? by = null, string? person = null,
        int seen = 1, int? lastMinutesAgo = null, bool expired = false) =>
        new(id, Now.AddMinutes(-minutesAgo), camera, expired ? "" : snapshot, status, note, by,
            by == null ? null : Now.AddMinutes(-minutesAgo + 2), person == null ? null : 7, person,
            seen, lastMinutesAgo is int last ? Now.AddMinutes(-last) : Now.AddMinutes(-minutesAgo), expired);

    // ====================================================================
    // The DTO (decision d)
    // ====================================================================

    [Fact]
    public async Task TheQuery_CarriesTheRecordsOwnCountLastTimeAndExpiry()
    {
        string path = TestTempRoot.NewPath("ui3-unknowns", ".db");
        using (var db = new SqliteFaceDatabase(NullLogger<SqliteFaceDatabase>.Instance, path))
        {
            DateTime first = DateTime.UtcNow.AddHours(-2);
            int once = db.SaveUnknownPerson(new UnknownPerson
                { FirstSeenUtc = first, LastSeenUtc = first, SeenCount = 1, BestSnapshotFile = "unknown_once.jpg", CameraId = GateCamera });
            int often = db.SaveUnknownPerson(new UnknownPerson
                { FirstSeenUtc = first, LastSeenUtc = first.AddMinutes(30), SeenCount = 4, BestSnapshotFile = "unknown_often.jpg", CameraId = HostelCamera });
            int gone = db.SaveUnknownPerson(new UnknownPerson
                { FirstSeenUtc = first, LastSeenUtc = first, BestSnapshotFile = "unknown_gone.jpg", CameraId = GateCamera });
            Assert.True(db.MarkEvidenceExpired(IncidentEvidenceStorage.Snapshots, new[] { "unknown_gone.jpg" }, DateTime.UtcNow) > 0);

            var handler = new GetUnknownReviewQueueQueryHandler(db);
            var all = await handler.Handle(new GetUnknownReviewQueueQuery(), Ct);

            var one = all.Single(r => r.Id == once);
            Assert.Equal(1, one.SeenCount);
            Assert.Equal(one.FirstSeenLocal, one.LastSeenLocal);
            Assert.False(one.SnapshotExpired);

            var many = all.Single(r => r.Id == often);
            Assert.Equal(4, many.SeenCount);
            Assert.Equal(many.FirstSeenLocal.AddMinutes(30), many.LastSeenLocal);

            // Removed by the retention sweep: the record stays, and it says so. Never a guess from an empty name.
            var expired = all.Single(r => r.Id == gone);
            Assert.True(expired.SnapshotExpired);
            Assert.Equal("", expired.SnapshotFile);

            // The scope rule is the one it always was: a scoped account sees its cameras' faces.
            var scoped = await handler.Handle(new GetUnknownReviewQueueQuery(new UserScope(false, [HostelCamera], [], "operator1")), Ct);
            Assert.Equal(often, Assert.Single(scoped).Id);
        }

        TestTempRoot.TryDelete(path);
    }

    [Fact]
    public void TheNewFields_AreOptional_SoOlderCallersStillBuildARecord()
    {
        var record = new UnknownReviewDto(1, Now, GateCamera, "unknown_1.jpg", UnknownLifecycle.New, "", null, null, null, null);

        Assert.Equal(1, record.SeenCount);
        Assert.Null(record.LastSeenLocal);
        Assert.False(record.SnapshotExpired);
        Assert.Equal(record.FirstSeenLocal, UnknownBoard.LastSeen(record));
    }

    // ====================================================================
    // Counts, filter, order
    // ====================================================================

    private static List<UnknownReviewDto> Board() =>
    [
        Record(1, minutesAgo: 50),
        Record(2, minutesAgo: 5, camera: HostelCamera),
        Record(3, UnknownLifecycle.Flagged, minutesAgo: 30, note: "Tried two doors", by: "guard1"),
        Record(4, UnknownLifecycle.Dismissed, minutesAgo: 20, by: "guard2"),
        Record(5, UnknownLifecycle.Enrolled, minutesAgo: 70, by: "admin", person: "Hamza Iqbal"),
        Record(6, minutesAgo: 25)
    ];

    [Fact]
    public void FourLists_EachWithItsCount_AndPlainLabels()
    {
        var board = Board();

        Assert.Equal(new[] { "New", "Flagged", "Enrolled", "Dismissed" }, UnknownBoard.Statuses);
        Assert.Equal(new[] { "To review", "Flagged", "Enrolled", "Dismissed" }, UnknownBoard.Statuses.Select(UnknownBoard.StatusLabel));
        Assert.Equal("To review", UnknownBoard.StatusLabel(null));
        Assert.Equal("Held", UnknownBoard.StatusLabel("Held"));               // a status of a later version is shown as it is stored

        var chips = UnknownsView.StatusChips(board);
        Assert.Equal(new int?[] { 3, 1, 1, 1 }, chips.Select(c => c.Count));
        Assert.Equal(board.Count, chips.Sum(c => c.Count));                   // the old "Total" tile is the sum
        Assert.Equal(UnknownLifecycle.New, UnknownsView.StatusOf("nonsense"));
        Assert.Equal(UnknownLifecycle.Flagged, UnknownsView.StatusOf("Flagged"));
    }

    [Fact]
    public void TheList_ShowsOneStatus_NewestFirst_AndTheDefaultIsToReview()
    {
        var board = Board();

        Assert.True(UnknownFilter.Default.IsDefault);
        Assert.Equal(new[] { 2, 6, 1 }, UnknownBoard.Apply(board, UnknownFilter.Default).Select(r => r.Id));
        Assert.Equal(new[] { 3 }, UnknownBoard.Apply(board, UnknownFilter.Default with { Status = UnknownLifecycle.Flagged }).Select(r => r.Id));
        Assert.False((UnknownFilter.Default with { Search = "x" }).IsDefault);
    }

    [Fact]
    public void TheCameraChoice_UsesTheStoredName_AndShowsTheDisplayName()
    {
        var board = Board();

        Assert.Equal(new[] { HostelCamera, GateCamera }, UnknownBoard.Cameras(board));       // by display name: Hostel Door, Main Gate
        Assert.Equal("Main Gate", UnknownsView.Camera(board[0]));
        Assert.Equal("Camera not recorded", UnknownsView.Camera(Record(9, camera: "")));
        Assert.Equal(new[] { 2 }, UnknownBoard.Apply(board, UnknownFilter.Default with { Camera = HostelCamera }).Select(r => r.Id));
    }

    [Theory]
    [InlineData("6", "New", new[] { 6 })]                       // record number
    [InlineData("hostel", "New", new[] { 2 })]                  // camera
    [InlineData("guard1", "Flagged", new[] { 3 })]              // reviewer
    [InlineData("hamza", "Enrolled", new[] { 5 })]              // enrolled person
    [InlineData("to review", "New", new[] { 2, 6, 1 })]         // the status as the page says it
    [InlineData("new", "New", new[] { 2, 6, 1 })]               // the status as it is stored
    [InlineData("nobody", "New", new int[0])]
    public void TheSearch_ReadsTheSameFieldsAsBefore(string search, string status, int[] expected)
    {
        var found = UnknownBoard.Apply(Board(), UnknownFilter.Default with { Status = status, Search = search });
        Assert.Equal(expected, found.Select(r => r.Id));
    }

    [Fact]
    public void SeenMostOften_MeansSomethingOnlyWhenSomeRecordWasSeenMoreThanOnce()
    {
        // Today: every record is one sighting. Nothing is claimed, and the order stays "newest".
        var today = Board();
        Assert.False(UnknownBoard.HasRepeatSightings(today));
        Assert.Equal(new[] { 2, 6, 1 }, UnknownBoard.Apply(today, UnknownFilter.Default with { Order = UnknownOrder.SeenMostOften }).Select(r => r.Id));

        // When grouping exists, the count orders the list and the last time is the newest time.
        var grouped = new List<UnknownReviewDto>
        {
            Record(1, minutesAgo: 90, seen: 5, lastMinutesAgo: 40),
            Record(2, minutesAgo: 5),
            Record(3, minutesAgo: 60, seen: 2, lastMinutesAgo: 1)
        };
        Assert.True(UnknownBoard.HasRepeatSightings(grouped));
        Assert.Equal(new[] { 1, 3, 2 }, UnknownBoard.Apply(grouped, UnknownFilter.Default with { Order = UnknownOrder.SeenMostOften }).Select(r => r.Id));
        Assert.Equal(new[] { 3, 2, 1 }, UnknownBoard.Apply(grouped, UnknownFilter.Default).Select(r => r.Id));

        Assert.Equal(UnknownOrder.SeenMostOften, UnknownsView.OrderOf(UnknownsView.OftenValue));
        Assert.Equal(UnknownOrder.Newest, UnknownsView.OrderOf("anything"));
        Assert.Equal(UnknownsView.NewestValue, UnknownsView.ChipOf(UnknownOrder.Newest));
    }

    // ====================================================================
    // The words for a record
    // ====================================================================

    [Fact]
    public void Times_AreSaidAsADay_AndARangeOnlyWhenTheRecordHasOne()
    {
        Assert.Equal("Today 18:23", UnknownBoard.DayTime(Now.AddMinutes(-10), Now));
        Assert.Equal("Yesterday 18:33", UnknownBoard.DayTime(Now.AddDays(-1), Now));
        Assert.Equal("06 Dec 2026 18:33", UnknownBoard.DayTime(Now.AddDays(-3), Now));

        Assert.Equal("Today 18:23", UnknownBoard.WhenLine(Record(1), Now));
        Assert.Equal("Today 17:03 to 17:53", UnknownBoard.WhenLine(Record(1, minutesAgo: 90, seen: 5, lastMinutesAgo: 40), Now));
        Assert.Equal("Yesterday 18:33 to Today 18:03",
            UnknownBoard.WhenLine(Record(1, minutesAgo: 24 * 60, seen: 2, lastMinutesAgo: 30), Now));

        Assert.Equal("Seen once", UnknownBoard.SeenLine(Record(1)));
        Assert.Equal("Seen 5 times", UnknownBoard.SeenLine(Record(1, seen: 5)));
    }

    [Fact]
    public void TheDecisionLine_SaysWhoAndWhen_AndNothingForAFaceStillToReview()
    {
        Assert.Null(UnknownBoard.DecisionLine(Record(1), Now));
        // Reopened: the database keeps the last reviewer, but the face is "to review" again.
        Assert.Null(UnknownBoard.DecisionLine(Record(1, by: "guard1"), Now));

        Assert.Equal("Flagged by guard1, Today 18:05. Note: Tried two doors",
            UnknownBoard.DecisionLine(Record(3, UnknownLifecycle.Flagged, minutesAgo: 30, note: "Tried two doors", by: "guard1"), Now));
        Assert.Equal("Dismissed by guard2, Today 18:15.",
            UnknownBoard.DecisionLine(Record(4, UnknownLifecycle.Dismissed, minutesAgo: 20, by: "guard2"), Now));
        Assert.Equal("Enrolled as Hamza Iqbal by admin, Today 17:25.",
            UnknownBoard.DecisionLine(Record(5, UnknownLifecycle.Enrolled, minutesAgo: 70, by: "admin", person: "Hamza Iqbal"), Now));
        Assert.Equal("Enrolled as a person on record.",
            UnknownBoard.DecisionLine(Record(5, UnknownLifecycle.Enrolled), Now));
    }

    [Fact]
    public void TheHeading_IsThePersonsName_OnlyOnceTheFaceIsEnrolled()
    {
        Assert.Equal("Unknown person", UnknownsView.Heading(Record(1)));
        Assert.Equal("Unknown person", UnknownsView.Heading(Record(2, UnknownLifecycle.Flagged, by: "guard1")));
        Assert.Equal("Hamza Iqbal", UnknownsView.Heading(Record(3, UnknownLifecycle.Enrolled, by: "admin", person: "Hamza Iqbal")));
        // An enrolled record whose person is gone keeps the honest heading.
        Assert.Equal("Unknown person", UnknownsView.Heading(Record(4, UnknownLifecycle.Enrolled, by: "admin")));
    }

    [Fact]
    public void Facts_ShowTheCountAndTheLastTime_OnlyWhenTheDataHasThem()
    {
        var one = UnknownsView.Facts(Record(12), Now, showSeen: false);
        Assert.Equal(new[] { "Camera", "Seen", "Record" }, one.Select(f => f.Label));
        Assert.Equal(new[] { "Main Gate", "Today 18:23", "No. 12" }, one.Select(f => f.Value));

        var many = UnknownsView.Facts(Record(12, minutesAgo: 90, seen: 5, lastMinutesAgo: 40), Now, showSeen: true);
        Assert.Equal(new[] { "Camera", "First seen", "Last seen", "Seen", "Record" }, many.Select(f => f.Label));
        Assert.Equal(new[] { "Main Gate", "Today 17:03", "Today 17:53", "5 times", "No. 12" }, many.Select(f => f.Value));

        Assert.DoesNotContain("Seen", UnknownsView.OpenLabel(Record(1), Now, showSeen: false));
        Assert.Equal("Unknown face, To review, Main Gate, Today 18:23, Seen once", UnknownsView.OpenLabel(Record(1), Now, showSeen: true));
        Assert.Equal("Select the face from Main Gate, Today 18:23", UnknownsView.TickLabel(Record(1), Now));
    }

    [Fact]
    public void Tones_AndEmptyLists_HaveTheirWords()
    {
        Assert.Equal(Tone.Warning, UnknownsView.ToneOf(UnknownLifecycle.New));
        Assert.Equal(Tone.Danger, UnknownsView.ToneOf(UnknownLifecycle.Flagged));
        Assert.Equal(Tone.Success, UnknownsView.ToneOf(UnknownLifecycle.Enrolled));
        Assert.Equal(Tone.Neutral, UnknownsView.ToneOf(UnknownLifecycle.Dismissed));
        Assert.Equal(Tone.Warning, UnknownsView.ToneOf("Held"));

        Assert.Equal("No unknown faces waiting.", UnknownsView.EmptyTitle(UnknownLifecycle.New, filtered: false));
        Assert.Equal("New ones appear here as cameras see them.", UnknownsView.EmptyLine(UnknownLifecycle.New, filtered: false));
        Assert.Equal("No flagged faces.", UnknownsView.EmptyTitle(UnknownLifecycle.Flagged, filtered: false));
        // No "today" is claimed: the lists are not limited to a day.
        Assert.Equal("Nobody was enrolled from this list.", UnknownsView.EmptyTitle(UnknownLifecycle.Enrolled, filtered: false));
        Assert.Equal("Nothing was dismissed.", UnknownsView.EmptyTitle(UnknownLifecycle.Dismissed, filtered: false));
        Assert.Equal("No face matches this search.", UnknownsView.EmptyTitle(UnknownLifecycle.New, filtered: true));
        Assert.Contains("Reset", UnknownsView.EmptyLine(UnknownLifecycle.Dismissed, filtered: true));

        Assert.Equal(UnknownsView.SnapshotRemoved, UnknownsView.PictureWord(Record(1, expired: true)));
        Assert.Equal(UnknownsView.NoSnapshot, UnknownsView.PictureWord(Record(1, snapshot: "")));
    }

    // ====================================================================
    // What each status offers (decisions e and j)
    // ====================================================================

    private static UnknownActionKind[] Kinds(string status, bool canDecide = true, bool hasSnapshot = true) =>
        UnknownBoard.Actions(Record(1, status, person: status == UnknownLifecycle.Enrolled ? "Hamza Iqbal" : null), canDecide, hasSnapshot)
            .Select(a => a.Kind).ToArray();

    [Fact]
    public void EveryStatus_OffersItsActions_AndEveryOldFunctionIsKept()
    {
        Assert.Equal(
            new[] { UnknownActionKind.EnrolNew, UnknownActionKind.LinkToPerson, UnknownActionKind.Flag, UnknownActionKind.Dismiss },
            Kinds(UnknownLifecycle.New));

        // Decision e: a flagged face can still be enrolled, as a secondary action.
        Assert.Equal(
            new[] { UnknownActionKind.CreateIncident, UnknownActionKind.Unflag, UnknownActionKind.Dismiss, UnknownActionKind.EnrolNew, UnknownActionKind.LinkToPerson },
            Kinds(UnknownLifecycle.Flagged));

        // Decision e: dismissed offers Reopen, plus Enrol as a secondary action.
        Assert.Equal(
            new[] { UnknownActionKind.Reopen, UnknownActionKind.EnrolNew, UnknownActionKind.LinkToPerson },
            Kinds(UnknownLifecycle.Dismissed));

        Assert.Equal(new[] { UnknownActionKind.OpenPerson }, Kinds(UnknownLifecycle.Enrolled));

        // One main action per status, and it is the first.
        foreach (string status in UnknownBoard.Statuses)
        {
            var actions = UnknownBoard.Actions(Record(1, status, person: "Hamza Iqbal"), canDecide: true, hasSnapshot: true);
            Assert.Single(actions, a => a.IsMain);
            Assert.True(actions[0].IsMain);
            Assert.All(actions, a => Assert.False(string.IsNullOrWhiteSpace(a.Help)));
        }
    }

    [Fact]
    public void AViewer_GetsNoActions_AndNoCompareLink()
    {
        foreach (string status in UnknownBoard.Statuses)
            Assert.Empty(Kinds(status, canDecide: false));

        Assert.False(UnknownsView.CanDecide(AccessControl.Viewer));
        Assert.True(UnknownsView.CanDecide(AccessControl.Operator));
        Assert.True(UnknownsView.CanDecide(AccessControl.Admin));
        Assert.False(UnknownsView.CanDecide(null));

        Assert.Equal(new[] { "Camera matches" }, UnknownsView.Links(Record(1), AccessControl.Viewer, hasSnapshot: true).Select(l => l.Label));
        Assert.Equal(new[] { "Compare face", "Camera matches" }, UnknownsView.Links(Record(1), AccessControl.Operator, hasSnapshot: true).Select(l => l.Label));
        Assert.Equal(new[] { "Camera matches" }, UnknownsView.Links(Record(1), AccessControl.Admin, hasSnapshot: false).Select(l => l.Label));

        // The second view is for administrators only.
        Assert.True(UnknownsView.CanSeeFiles(AccessControl.Admin));
        Assert.False(UnknownsView.CanSeeFiles(AccessControl.Operator));
        Assert.False(UnknownsView.CanSeeFiles(AccessControl.Viewer));
    }

    [Fact]
    public void WithoutASnapshot_EnrolmentIsNotOffered_ButThePersonCanStillBePicked()
    {
        Assert.Equal(
            new[] { UnknownActionKind.LinkToPerson, UnknownActionKind.Flag, UnknownActionKind.Dismiss },
            Kinds(UnknownLifecycle.New, hasSnapshot: false));
        Assert.Equal(new[] { UnknownActionKind.Reopen, UnknownActionKind.LinkToPerson }, Kinds(UnknownLifecycle.Dismissed, hasSnapshot: false));
    }

    [Fact]
    public void EveryOfferedAction_IsOneTheLifecycleAllows()
    {
        foreach (string status in UnknownBoard.Statuses)
        foreach (var kind in Kinds(status))
        {
            bool allowed = kind switch
            {
                UnknownActionKind.Flag => UnknownLifecycle.CanFlag(status),
                UnknownActionKind.Unflag => UnknownLifecycle.CanUnflag(status),
                UnknownActionKind.Dismiss => UnknownLifecycle.CanDismiss(status),
                UnknownActionKind.Reopen => UnknownLifecycle.CanReopen(status),
                UnknownActionKind.EnrolNew or UnknownActionKind.LinkToPerson => UnknownLifecycle.CanMarkEnrolled(status),
                UnknownActionKind.CreateIncident => status == UnknownLifecycle.Flagged,
                UnknownActionKind.OpenPerson => status == UnknownLifecycle.Enrolled,
                _ => false
            };
            Assert.True(allowed, $"{status}: {kind}");
        }
    }

    [Fact]
    public void Links_GoWhereTheOldPageWent_AndTheIncidentIsForTheCamera()
    {
        var record = Record(42, UnknownLifecycle.Flagged, snapshot: "unknown_20261209_a b.jpg");
        var actions = UnknownBoard.Actions(record, canDecide: true, hasSnapshot: true);

        // Decision j: the case is opened for the camera, and the help says exactly that.
        var incident = actions.Single(a => a.Kind == UnknownActionKind.CreateIncident);
        Assert.Equal("Create incident", incident.Label);
        Assert.Equal("Opens a new case for this camera.", incident.Help);
        Assert.Equal("/incidents?cameraId=" + Uri.EscapeDataString(GateCamera), UnknownsView.HrefOf(incident, record));
        Assert.DoesNotContain("unknownId", UnknownsView.IncidentHref(record));
        Assert.DoesNotContain("evidence", incident.Help, StringComparison.OrdinalIgnoreCase);

        Assert.Equal("/persons?tab=gallery&enroll=unknown_20261209_a%20b.jpg&unknownId=42",
            UnknownsView.HrefOf(actions.Single(a => a.Kind == UnknownActionKind.EnrolNew), record));
        Assert.Equal("/persons?tab=compare&prefill=unknown_20261209_a%20b.jpg", UnknownsView.CompareHref(record.SnapshotFile));
        Assert.Equal("/persons?tab=gallery&enroll=unknown_old.jpg", UnknownsView.EnrolFileHref("unknown_old.jpg"));

        // Commands have no address: the page sends them.
        foreach (var command in actions.Where(a => a.Kind is UnknownActionKind.Unflag or UnknownActionKind.Dismiss or UnknownActionKind.LinkToPerson))
            Assert.Null(UnknownsView.HrefOf(command, record));

        var enrolled = Record(5, UnknownLifecycle.Enrolled, person: "Hamza Iqbal");
        Assert.Equal("/persons?q=Hamza%20Iqbal", UnknownsView.PersonHref(enrolled));
        Assert.Equal("/snapshots/unknown_1.jpg", UnknownsView.SnapshotUrl("unknown_1.jpg"));
        Assert.Null(UnknownsView.SnapshotUrl(""));
        Assert.Equal("/snapshots/unknown_full_1.jpg", UnknownsView.FullFrameUrl(Record(1)));
        Assert.Null(UnknownsView.FullFrameUrl(Record(1, snapshot: "review_1.jpg")));
    }

    // ====================================================================
    // Bulk dismiss and Undo
    // ====================================================================

    [Fact]
    public void BulkDismiss_TakesOnlyTheTickedRecordsThatCanBeDismissed()
    {
        var board = Board();
        var ticked = new HashSet<int> { 1, 3, 4, 5, 99 };

        Assert.Equal(new[] { 1, 3 }, UnknownBoard.Dismissable(board, ticked).Select(r => r.Id));
        Assert.Empty(UnknownBoard.Dismissable(board, new HashSet<int>()));
    }

    [Fact]
    public void EveryDecision_ButEnrolment_CanBeTakenBack()
    {
        var fresh = Record(1);
        var flagged = Record(2, UnknownLifecycle.Flagged, note: "Tried two doors", by: "guard1");
        var dismissed = Record(3, UnknownLifecycle.Dismissed, note: "Delivery rider", by: "guard2");

        Assert.Equal(new UnknownUndoStep(1, UnknownUndoKind.Reopen, ""), UnknownBoard.UndoOf(UnknownActionKind.Dismiss, fresh));
        Assert.Equal(new UnknownUndoStep(2, UnknownUndoKind.ReopenThenFlag, "Tried two doors"), UnknownBoard.UndoOf(UnknownActionKind.Dismiss, flagged));
        Assert.Equal(new UnknownUndoStep(1, UnknownUndoKind.Unflag, ""), UnknownBoard.UndoOf(UnknownActionKind.Flag, fresh));
        Assert.Equal(new UnknownUndoStep(2, UnknownUndoKind.Flag, "Tried two doors"), UnknownBoard.UndoOf(UnknownActionKind.Unflag, flagged));
        Assert.Equal(new UnknownUndoStep(3, UnknownUndoKind.Dismiss, "Delivery rider"), UnknownBoard.UndoOf(UnknownActionKind.Reopen, dismissed));

        // A face marked as enrolled stays enrolled: the lifecycle has no way back, so no Undo is offered.
        Assert.Null(UnknownBoard.UndoOf(UnknownActionKind.LinkToPerson, fresh));
        Assert.Null(UnknownBoard.UndoOf(UnknownActionKind.EnrolNew, fresh));
        // A decision the record could not have had is not undone.
        Assert.Null(UnknownBoard.UndoOf(UnknownActionKind.Dismiss, dismissed));
        Assert.Null(UnknownBoard.UndoOf(UnknownActionKind.Flag, flagged));
    }

    [Fact]
    public async Task AnUndo_PutsAFlaggedFaceBack_WithItsNote_ThroughTheRealCommands()
    {
        var db = new MockFaceDatabase();
        int id = db.SaveUnknownPerson(new UnknownPerson { BestSnapshotFile = "unknown_1.jpg", CameraId = GateCamera });
        await new FlagUnknownCommandHandler(db).Handle(new FlagUnknownCommand(id, "Tried two doors", "guard1"), Ct);

        var before = (await new GetUnknownReviewQueueQueryHandler(db).Handle(new GetUnknownReviewQueueQuery(), Ct)).Single(r => r.Id == id);
        await new DismissUnknownCommandHandler(db).Handle(new DismissUnknownCommand(id, "Mistake", "guard2"), Ct);

        var undo = UnknownBoard.UndoOf(UnknownActionKind.Dismiss, before);
        Assert.Equal(UnknownUndoKind.ReopenThenFlag, undo!.Kind);
        await new ReopenUnknownCommandHandler(db).Handle(new ReopenUnknownCommand(undo.Id, "guard2"), Ct);
        await new FlagUnknownCommandHandler(db).Handle(new FlagUnknownCommand(undo.Id, undo.Note, "guard2"), Ct);

        var after = db.GetUnknownPersonById(id)!;
        Assert.Equal(UnknownLifecycle.Flagged, after.Status);
        Assert.Equal("Tried two doors", after.Note);
        // The Undo is a decision of its own: it is the reviewer now, and the audit log keeps every step.
        Assert.Equal("guard2", after.ReviewedBy);
    }

    [Fact]
    public void TheMessageAfterADecision_SaysWhatWasDone()
    {
        var one = new[] { Record(1) };
        var three = new[] { Record(1), Record(2), Record(3) };

        Assert.Equal("Dismissed the face from Main Gate.", UnknownBoard.DoneLine(UnknownActionKind.Dismiss, one));
        Assert.Equal("Dismissed 3 faces.", UnknownBoard.DoneLine(UnknownActionKind.Dismiss, three));
        Assert.Equal("Flagged the face from Main Gate.", UnknownBoard.DoneLine(UnknownActionKind.Flag, one));
        Assert.Equal("Flag removed.", UnknownBoard.DoneLine(UnknownActionKind.Unflag, one));
        Assert.Equal("Reopened. It is back on the review list.", UnknownBoard.DoneLine(UnknownActionKind.Reopen, one));
        Assert.Equal("Marked the face from Main Gate as enrolled.", UnknownBoard.DoneLine(UnknownActionKind.LinkToPerson, one));
        Assert.Equal("Nothing was changed.", UnknownBoard.DoneLine(UnknownActionKind.Dismiss, []));
        Assert.Equal(10, UnknownsView.UndoSeconds);
    }

    // ====================================================================
    // The second view: snapshot files with no record
    // ====================================================================

    [Fact]
    public void FilesWithNoRecord_LeaveOutKnownSnapshotsAndTheirFullFrames_AndListAWholeFrameWhoseFaceHasNoRecord()
    {
        var files = new List<SnapshotFile>
        {
            new("unknown_1.jpg", Now.AddMinutes(-10)),              // record 1
            new("unknown_full_1.jpg", Now.AddMinutes(-10)),         // its whole frame
            new("unknown_old_a.jpg", Now.AddDays(-3)),
            new("unknown_old_b.jpg", Now.AddDays(-2)),
            new("unknown_full_old_b.jpg", Now.AddDays(-2)),         // UI-4: its face crop has no record, so it is listed
            new("unknown_full_lost.jpg", Now.AddDays(-4))           // UI-4: a whole frame whose face crop is gone
        };
        var records = new[] { Record(1, snapshot: "unknown_1.jpg"), Record(2, expired: true) };

        // The whole frame of a face that HAS a record (unknown_full_1) stays out: it is that record's picture.
        Assert.Equal(
            new[] { "unknown_old_b.jpg", "unknown_full_old_b.jpg", "unknown_old_a.jpg", "unknown_full_lost.jpg" },
            UnknownsView.NoRecordFiles(files, records, "").Select(f => f.FileName));
        Assert.Equal(new[] { "unknown_old_a.jpg" }, UnknownsView.NoRecordFiles(files, records, "OLD_A").Select(f => f.FileName));
        Assert.Equal(
            new[] { "unknown_old_b.jpg", "unknown_full_old_b.jpg" },
            UnknownsView.NoRecordFiles(files, records, "07 Dec 2026").Select(f => f.FileName));
        Assert.Empty(UnknownsView.NoRecordFiles(files, records, "nothing"));

        // A whole frame is marked, so nobody takes it for a face crop.
        Assert.Equal("Whole frame", UnknownsView.WholeFrameMark);
        Assert.True(UnknownsView.IsWholeFrame("unknown_full_lost.jpg"));
        Assert.False(UnknownsView.IsWholeFrame("unknown_old_a.jpg"));
        Assert.False(UnknownsView.IsWholeFrame("unknown_full_"));

        Assert.Equal("Snapshot files with no record (2)", UnknownsView.FilesButtonLabel(2));
        Assert.Equal("Snapshot files with no record", UnknownsView.FilesButtonLabel(0));
        Assert.Equal("/unknowns?view=files", UnknownsView.FilesHref);
    }
}
