using CampusGuard.Core.Application.AccessLogs.Queries;
using CampusGuard.Core.Application.Activity;
using CampusGuard.Core.Application.Activity.Queries;
using CampusGuard.Core.Application.CameraMatches;
using CampusGuard.Core.Application.Users;
using CampusGuard.Core.Application.Vehicles.Queries;
using CampusGuard.Core.Domain.Common;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Infrastructure.Persistence;
using Microsoft.Extensions.Logging.Abstractions;

namespace CampusGuard.Tests;

/// <summary>
/// UI-2 step 2: the record type, the mapper and the feed query behind the
/// All activity page. The mapper tests are pure; the query tests run on a
/// throwaway SQLite file (the Mock database seeds demo rows).
/// </summary>
public class Ui2ActivityFeedTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    private static readonly List<CameraDevice> Cameras =
    [
        new() { Name = "Gate A", Purpose = "Face", OperationalPurpose = CameraOperationalPurpose.Observation, Enabled = true },
        new() { Name = "Gate 1 Terminal", Purpose = "Face", OperationalPurpose = CameraOperationalPurpose.FaceAccess, Enabled = true }
    ];

    // ====================================================================
    // Mapper (pure)
    // ====================================================================

    private static AccessLogDto Sighting(
        int id = 1, string name = "Amna Riaz", string type = "Student", string regNo = "REG-101",
        string camera = "Gate A", bool isMatch = true, string decision = "Grant", string category = "Normal",
        int? personId = 7, string classification = EventClassification.Observation,
        string verification = VerificationLevel.Unverified, double? livenessScore = null, bool livenessVerified = false,
        string direction = "Entry", string? snapshot = null, bool simulated = false, bool revoked = false,
        DateTime? evidenceExpiredUtc = null, int? relatedEventId = null) =>
        new(id, new DateTime(2026, 12, 9, 10, 15, 0, DateTimeKind.Local), name, type, regNo, camera, 0.72, isMatch,
            direction, livenessVerified, livenessScore, decision, category, null, personId, classification,
            verification, relatedEventId, snapshot, simulated, revoked, evidenceExpiredUtc);

    private static PlateEventDto PlateRead(
        int id = 1, string text = "LEB 1234", string category = "Normal", string? crop = null,
        string cropStatus = "Unrecorded") =>
        new(id, new DateTime(2026, 12, 9, 10, 15, 0, DateTimeKind.Local), text, "Gate A", 0.91, category,
            "Observed", null, "Entry", "PassiveAnpr", crop, cropStatus);

    [Fact]
    public void EverySource_LandsInExactlyOnePanel()
    {
        var formal = ActivityRecordMapper.From(Sighting(classification: EventClassification.Access, camera: "Gate 1 Terminal"), Cameras);
        var seen = ActivityRecordMapper.From(Sighting(), Cameras);
        var legacy = ActivityRecordMapper.From(Sighting(classification: ""), Cameras);
        var plate = ActivityRecordMapper.From(PlateRead(), Cameras);

        Assert.Equal(ActivityPanelKind.Access, formal.Panel);
        Assert.Equal(ActivityPanelKind.Observations, seen.Panel);
        Assert.Equal(ActivityPanelKind.Observations, legacy.Panel);   // anything that is not Access is an observation
        Assert.Equal(ActivityPanelKind.Observations, plate.Panel);

        Assert.Equal("F1", formal.Key);
        Assert.Equal("V1", plate.Key);
        Assert.Equal(ActivityDeviceKind.FaceTerminal, formal.DeviceKind);
        Assert.Equal(ActivityDeviceKind.Camera, seen.DeviceKind);
        Assert.Equal(ActivityDeviceKind.Anpr, plate.DeviceKind);      // a plate event is always a plate reader's record
        Assert.Equal(ActivitySubjectKind.Vehicle, plate.SubjectKind);
        Assert.False(plate.IsFaceRecord);
        Assert.True(seen.IsFaceRecord);
    }

    public static TheoryData<CameraMatchOutcomeKind, string> OutcomeWords => new()
    {
        { CameraMatchOutcomeKind.Matched, "Recognised" },
        { CameraMatchOutcomeKind.Verified, "Recognised" },
        { CameraMatchOutcomeKind.NoMatch, "Unknown person" },
        { CameraMatchOutcomeKind.Watchlist, "Watchlist" },
        { CameraMatchOutcomeKind.CoverageReview, "Identity unverified" },
        { CameraMatchOutcomeKind.Rejected, "Needs review" },
        { CameraMatchOutcomeKind.ManualReview, "Needs review" },
        { CameraMatchOutcomeKind.LivenessFailed, "Needs review" },
        { CameraMatchOutcomeKind.Unclassified, "Needs review" },
        { CameraMatchOutcomeKind.Historical, "Authority revoked" }
    };

    [Theory]
    [MemberData(nameof(OutcomeWords))]
    public void AFaceObservation_GetsThePlainWordsOfItsCameraMatchOutcome(CameraMatchOutcomeKind kind, string words)
    {
        AccessLogDto row = kind switch
        {
            CameraMatchOutcomeKind.Matched => Sighting(),
            CameraMatchOutcomeKind.Verified => Sighting(verification: VerificationLevel.Verified),
            CameraMatchOutcomeKind.NoMatch => Sighting(isMatch: false, category: "Unknown", personId: null, decision: "Review"),
            CameraMatchOutcomeKind.Watchlist => Sighting(category: "Blacklist", decision: "Reject"),
            CameraMatchOutcomeKind.CoverageReview => Sighting(isMatch: false, category: IdentityReview.CoverageIncomplete, personId: null),
            CameraMatchOutcomeKind.Rejected => Sighting(decision: "Reject"),
            CameraMatchOutcomeKind.ManualReview => Sighting(decision: "Review"),
            CameraMatchOutcomeKind.LivenessFailed => Sighting(livenessScore: 0.2, livenessVerified: false),
            CameraMatchOutcomeKind.Unclassified => Sighting(decision: "Observed"),
            _ => Sighting(revoked: true)
        };

        // The row really is of that kind by the Camera sightings rule...
        Assert.Equal(kind, CameraMatchOutcome.Classify(
            row.AccessAuthorityRevoked, row.Category == "Blacklist", row.Category, row.IsMatch, row.Decision,
            row.LivenessScore, row.LivenessVerified, row.VerificationLevel));

        // ...and the record says it in an operator's words.
        var record = ActivityRecordMapper.From(row, Cameras);
        Assert.Equal(words, record.OutcomeLabel);
        Assert.Equal(words, ActivityOutcomes.Label(ActivityOutcomes.FromCameraMatch(kind)));
    }

    [Fact]
    public void OutcomeWords_CoverEveryCameraMatchKind()
    {
        Assert.Equal(
            Enum.GetValues<CameraMatchOutcomeKind>().OrderBy(kind => kind),
            OutcomeWords.Select(row => (CameraMatchOutcomeKind)row[0]).OrderBy(kind => kind));
    }

    [Theory]
    [InlineData("Grant", "Entry", "Entry granted")]
    [InlineData("grant", "entry", "Entry granted")]
    [InlineData("Grant", "Exit", "Exit")]
    [InlineData("Grant", "", "Entry granted")]
    [InlineData("Reject", "Entry", "Denied")]
    [InlineData("Reject", "Exit", "Denied")]
    [InlineData("Review", "Entry", "Needs review")]
    [InlineData("", "Entry", "Needs review")]
    public void AnAccessRecord_SaysEntryGrantedExitOrDenied_FromTheStoredDecisionAndDirection(
        string decision, string direction, string words)
    {
        var record = ActivityRecordMapper.From(
            Sighting(classification: EventClassification.Access, decision: decision, direction: direction, camera: "Rfid_Gate_1"),
            Cameras);

        Assert.Equal(ActivityPanelKind.Access, record.Panel);
        Assert.Equal(ActivityDeviceKind.CardReader, record.DeviceKind);
        Assert.Equal(words, record.OutcomeLabel);
    }

    [Theory]
    [InlineData("Normal", "Plate read", false)]
    [InlineData("VIP", "Plate read", false)]
    [InlineData("Blacklist", "Watchlist plate", true)]
    public void APlateRecord_SaysPlateRead_OrWatchlistPlate(string category, string words, bool watchlist)
    {
        var record = ActivityRecordMapper.From(PlateRead(category: category), Cameras);

        Assert.Equal(words, record.OutcomeLabel);
        Assert.Equal(watchlist, record.IsWatchlist);
        Assert.Equal("LEB 1234", record.DisplayName);
        Assert.Null(record.MatchScore);
    }

    [Fact]
    public void Evidence_IsNamedOnlyWhenItCanBeServed()
    {
        const string snapshot = "match_20261209_101500_123_GateA.jpg";

        Assert.Equal(snapshot, ActivityRecordMapper.From(Sighting(snapshot: snapshot), Cameras).EvidenceFile);
        Assert.Null(ActivityRecordMapper.From(Sighting(), Cameras).EvidenceFile);

        // Expired by the retention sweep: no file name, whatever the pointer says.
        Assert.Null(ActivityRecordMapper.From(
            Sighting(snapshot: snapshot, evidenceExpiredUtc: DateTime.UtcNow), Cameras).EvidenceFile);
        Assert.Null(ActivityRecordMapper.From(
            Sighting(evidenceExpiredUtc: DateTime.UtcNow), Cameras).EvidenceFile);

        // A name the snapshot route refuses is never put into a link.
        Assert.Null(ActivityRecordMapper.From(Sighting(snapshot: "..\\secret.jpg"), Cameras).EvidenceFile);
        Assert.Null(ActivityRecordMapper.From(Sighting(snapshot: "photo.png"), Cameras).EvidenceFile);

        Assert.Equal("plate_20261209_1.jpg",
            ActivityRecordMapper.From(PlateRead(crop: "plate_20261209_1.jpg", cropStatus: "Saved"), Cameras).EvidenceFile);
        Assert.Null(ActivityRecordMapper.From(PlateRead(crop: "plate_20261209_1.jpg", cropStatus: "Expired"), Cameras).EvidenceFile);
        Assert.Null(ActivityRecordMapper.From(PlateRead(crop: "crop.jpg"), Cameras).EvidenceFile);
    }

    [Fact]
    public void Flags_AreCarried()
    {
        var test = ActivityRecordMapper.From(Sighting(simulated: true, relatedEventId: 44), Cameras);
        Assert.True(test.IsSimulated);
        Assert.Equal(44, test.RelatedEventId);
        Assert.Equal(0.72, test.MatchScore);

        Assert.True(ActivityRecordMapper.From(Sighting(revoked: true), Cameras).AuthorityRevoked);

        // Only an observation can lose its authority; an access transaction keeps its own decision.
        var formal = ActivityRecordMapper.From(Sighting(revoked: true, classification: EventClassification.Access), Cameras);
        Assert.False(formal.AuthorityRevoked);
        Assert.Equal("Entry granted", formal.OutcomeLabel);

        var listed = ActivityRecordMapper.From(
            Sighting(category: "Blacklist", decision: "Reject", classification: EventClassification.Access), Cameras);
        Assert.True(listed.IsWatchlist);
        Assert.Equal("Denied", listed.OutcomeLabel);
    }

    [Fact]
    public void AnUnknownFace_IsOneRecord_WhateverTextsThePayloadCarries()
    {
        // The Worker's live payload, GetRecentAccessLogs and GetCameraMatches
        // name the same unknown row in three different ways.
        var fromWorker = Sighting(name: "Unknown", type: "Unknown", regNo: "", isMatch: false, category: "Unknown", personId: null, decision: "Review");
        var fromRecentQuery = fromWorker with { PersonName = "Unknown #12", PersonType = "Visitor", RegistrationNo = "-" };
        var fromCameraMatches = fromWorker with { PersonName = "Unknown #12", PersonType = "Unknown", RegistrationNo = "-" };

        var record = ActivityRecordMapper.From(fromWorker, Cameras);

        Assert.Equal(record, ActivityRecordMapper.From(fromRecentQuery, Cameras));
        Assert.Equal(record, ActivityRecordMapper.From(fromCameraMatches, Cameras));
        Assert.Equal(ActivitySubjectKind.Unknown, record.SubjectKind);
        Assert.Equal("Unknown person", record.DisplayName);
        Assert.Equal("", record.RegistrationNo);
        Assert.Equal("", record.PersonType);
        Assert.Null(record.PersonId);
    }

    [Fact]
    public void AKnownPerson_KeepsNameTypeAndRegistrationNo_AndIdentityUnverifiedHasNone()
    {
        var known = ActivityRecordMapper.From(Sighting(regNo: "-"), Cameras);
        Assert.Equal(ActivitySubjectKind.Person, known.SubjectKind);
        Assert.Equal("Amna Riaz", known.DisplayName);
        Assert.Equal("Student", known.PersonType);
        Assert.Equal("", known.RegistrationNo);   // "-" means none

        var review = ActivityRecordMapper.From(
            Sighting(name: IdentityReview.Label, type: IdentityReview.Reason, regNo: "", isMatch: false,
                category: IdentityReview.CoverageIncomplete, personId: null),
            Cameras);
        Assert.Equal(ActivitySubjectKind.IdentityUnverified, review.SubjectKind);
        Assert.Equal("Identity unverified", review.DisplayName);
        Assert.Equal("", review.PersonType);
    }

    [Fact]
    public void TheRecord_HasNoCnicBirthDateOrAddress()
    {
        var names = typeof(ActivityRecordDto).GetProperties().Select(property => property.Name.ToLowerInvariant()).ToList();

        Assert.DoesNotContain(names, name => name.Contains("cnic") || name.Contains("birth") || name.Contains("address") || name.Contains("phone"));
    }

    // ====================================================================
    // Query (SQLite)
    // ====================================================================

    private sealed class TempDb : IDisposable
    {
        private readonly string _path = TestTempRoot.NewPath("ui2-feed", ".db");

        public SqliteFaceDatabase Db { get; }
        public DateTime Day { get; } = DateTime.Today;

        public TempDb()
        {
            Db = new SqliteFaceDatabase(NullLogger<SqliteFaceDatabase>.Instance, _path);
        }

        /// <summary>A UTC instant <paramref name="seconds"/> into today's local day (negative = yesterday).</summary>
        public DateTime At(int seconds) =>
            DateTime.SpecifyKind(Day.AddSeconds(seconds), DateTimeKind.Local).ToUniversalTime();

        public void Camera(string name, string purpose = "Face", string role = CameraOperationalPurpose.Observation, bool enabled = true) =>
            Db.SaveCamera(new CameraDevice
            {
                Name = name, Source = "verify-no-camera", Enabled = enabled, Purpose = purpose, OperationalPurpose = role
            });

        public int Person(string name, string regNo) =>
            Db.SavePerson(new Person { Name = name, RegistrationNo = regNo, PersonType = "Student" });

        public int Seen(int seconds, string camera, int? personId = null, bool simulated = false, string? snapshot = null) =>
            Db.SaveAccessLog(new AccessLog
            {
                TimestampUtc = At(seconds), PersonId = personId, CameraId = camera, Similarity = personId.HasValue ? 0.74 : 0.31,
                IsMatch = personId.HasValue, Direction = "Entry", Decision = personId.HasValue ? "Grant" : "Review",
                Category = personId.HasValue ? "Normal" : "Unknown", EventClassification = EventClassification.Observation,
                VerificationLevel = VerificationLevel.Unverified, IsSimulated = simulated, SnapshotFile = snapshot
            });

        public int Formal(int seconds, string device, int? personId, string decision = "Grant", string direction = "Entry", bool simulated = false) =>
            Db.SaveAccessLog(new AccessLog
            {
                TimestampUtc = At(seconds), PersonId = personId, CameraId = device, Similarity = 1.0, IsMatch = personId.HasValue,
                Direction = direction, Decision = decision, Category = "Normal", EventClassification = EventClassification.Access,
                VerificationLevel = VerificationLevel.Verified, IsSimulated = simulated
            });

        public int Plate(int seconds, string camera, string text = "LEB 1234", string category = "Normal") =>
            Db.SavePlateEvent(new PlateEvent
            {
                TimestampUtc = At(seconds), PlateText = text, CameraId = camera, Score = 0.9, Category = category,
                Decision = "Observed", Direction = "Entry", ObservationSource = "PassiveAnpr"
            });

        public Task<ActivityFeedDto> Feed(
            int observations = 10, int access = 10, UserScope? scope = null, bool includeSimulated = false,
            ActivityDeviceKind? device = null) =>
            new GetActivityFeedQueryHandler(Db).Handle(
                new GetActivityFeedQuery(observations, access, scope, includeSimulated, device), Ct);

        public void Dispose()
        {
            Db.Dispose();
            TestTempRoot.TryDelete(_path);
        }
    }

    [Fact]
    public async Task BothPanels_AreNewestFirst_AndEveryRowIsInExactlyOne()
    {
        using var t = new TempDb();
        t.Camera("Gate A", "Both");
        t.Camera("Gate 1 Terminal", role: CameraOperationalPurpose.FaceAccess);
        int amna = t.Person("Amna Riaz", "REG-101");

        var seeded = new List<string>
        {
            $"F{t.Seen(100, "Gate A", amna)}",
            $"V{t.Plate(200, "Gate A")}",
            $"F{t.Formal(300, "Gate 1 Terminal", amna)}",
            $"F{t.Seen(400, "Gate A")}",
            $"F{t.Formal(500, "Rfid_Gate_1", amna, direction: "Exit")}",
            $"V{t.Plate(600, "Gate A", "ICT 4521", "Blacklist")}",
            $"F{t.Formal(700, "Gate 1 Terminal", null, decision: "Reject")}"
        };

        var feed = await t.Feed();

        Assert.Equal(new[] { seeded[5], seeded[3], seeded[1], seeded[0] }, feed.Observations.Select(r => r.Key));
        Assert.Equal(new[] { seeded[6], seeded[4], seeded[2] }, feed.Access.Select(r => r.Key));
        Assert.All(feed.Observations, r => Assert.Equal(ActivityPanelKind.Observations, r.Panel));
        Assert.All(feed.Access, r => Assert.Equal(ActivityPanelKind.Access, r.Panel));

        // Exactly one panel each: no key twice, none missing.
        var shown = feed.Observations.Concat(feed.Access).Select(r => r.Key).ToList();
        Assert.Equal(shown.Count, shown.Distinct().Count());
        Assert.Equal(seeded.OrderBy(k => k), shown.OrderBy(k => k));

        Assert.Equal(new[] { "Watchlist plate", "Unknown person", "Plate read", "Recognised" }, feed.Observations.Select(r => r.OutcomeLabel));
        Assert.Equal(new[] { "Denied", "Exit", "Entry granted" }, feed.Access.Select(r => r.OutcomeLabel));
        Assert.Equal(4, feed.ObservationsToday);
        Assert.Equal(3, feed.AccessToday);
        Assert.Equal(7, feed.TodayTotal);
    }

    [Theory]
    [InlineData(10, 10)]
    [InlineData(20, 20)]
    [InlineData(50, 50)]
    [InlineData(100, 100)]
    [InlineData(0, 10)]
    [InlineData(-5, 10)]
    [InlineData(15, 10)]
    [InlineData(25, 10)]
    [InlineData(101, 10)]
    [InlineData(1000, 10)]
    [InlineData(int.MaxValue, 10)]
    public void TopN_IsTenTwentyFiftyOrAHundred_AndAnythingElseIsTen(int asked, int used)
    {
        Assert.Equal(used, GetActivityFeedQuery.ClampCount(asked));
    }

    [Fact]
    public async Task TopN_IsAppliedToEachPanelOnItsOwn()
    {
        using var t = new TempDb();
        t.Camera("Gate A");
        for (int i = 0; i < 25; i++) t.Seen(100 + i, "Gate A");
        for (int i = 0; i < 12; i++) t.Formal(1000 + i, "Rfid_Gate_1", null, decision: "Reject");

        var feed = await t.Feed(observations: 20, access: 10);
        Assert.Equal(20, feed.Observations.Count);
        Assert.Equal(10, feed.Access.Count);
        Assert.Equal(25, feed.ObservationsToday);
        Assert.Equal(12, feed.AccessToday);

        // 25 is not a choice: it becomes 10. 100 shows all there is.
        var odd = await t.Feed(observations: 25, access: 100);
        Assert.Equal(10, odd.Observations.Count);
        Assert.Equal(12, odd.Access.Count);
    }

    [Fact]
    public async Task AScopedOperator_SeesOnlyInScopeRows_AndASparseScopeStillFillsItsPanel()
    {
        using var t = new TempDb();
        t.Camera("Gate A", "Both");
        t.Camera("Gate B", "Both");
        int amna = t.Person("Amna Riaz", "REG-101");

        // Older, in scope: 12 sightings on Gate A, one of Amna on Gate B (the
        // person half of the union), one plate on Gate A, one card entry of Amna.
        for (int i = 0; i < 12; i++) t.Seen(10 + i, "Gate A");
        int amnaElsewhere = t.Seen(30, "Gate B", amna);
        int plateInScope = t.Plate(40, "Gate A");
        int oldCard = t.Formal(50, "Rfid_Gate_9", amna);

        // Newer, out of scope: more than the recent window, so the window
        // alone holds nothing this room may see.
        t.Plate(900, "Gate B", "OUT 0001");
        for (int i = 0; i < GetActivityFeedQueryHandler.RecentWindow + 60; i++) t.Seen(1000 + i, "Gate B");

        var room = new UserScope(false, ["Gate A"], [amna], "room-a");
        var feed = await t.Feed(observations: 20, access: 10, scope: room);

        Assert.Equal(14, feed.ObservationsToday);
        Assert.Equal(14, feed.Observations.Count);
        Assert.All(feed.Observations, r => Assert.True(r.SourceDeviceId == "Gate A" || r.PersonId == amna, r.Key));
        Assert.Contains($"F{amnaElsewhere}", feed.Observations.Select(r => r.Key));
        Assert.Contains($"V{plateInScope}", feed.Observations.Select(r => r.Key));
        Assert.DoesNotContain(feed.Observations, r => r.DisplayName == "OUT 0001");   // plates: camera only

        // One Access record among more than a thousand observations is still found.
        Assert.Equal(new[] { $"F{oldCard}" }, feed.Access.Select(r => r.Key));
        Assert.Equal(1, feed.AccessToday);
        Assert.Equal(new[] { $"F{oldCard}" }, (await t.Feed()).Access.Select(r => r.Key));

        // An account with nothing assigned sees nothing (fail closed).
        var nobody = await t.Feed(scope: UserScope.Empty);
        Assert.Empty(nobody.Observations);
        Assert.Empty(nobody.Access);
        Assert.Equal(0, nobody.TodayTotal);
        Assert.Empty(nobody.ConnectedDevices);
    }

    [Fact]
    public async Task SimulatedRows_AreHiddenByDefault_FromListsAndCounts()
    {
        using var t = new TempDb();
        t.Camera("Gate A");
        int real = t.Seen(100, "Gate A");
        int testSighting = t.Seen(200, "Gate A", simulated: true);
        int testCard = t.Formal(300, "Rfid_Gate_1", null, simulated: true);

        var feed = await t.Feed();
        Assert.Equal(new[] { $"F{real}" }, feed.Observations.Select(r => r.Key));
        Assert.Empty(feed.Access);
        Assert.Equal(1, feed.ObservationsToday);
        Assert.Equal(0, feed.AccessToday);
        Assert.Equal(0, feed.TodayByDevice[ActivityDeviceKind.CardReader]);

        var withTests = await t.Feed(includeSimulated: true);
        Assert.Equal(new[] { $"F{testSighting}", $"F{real}" }, withTests.Observations.Select(r => r.Key));
        Assert.True(withTests.Observations[0].IsSimulated);
        Assert.False(withTests.Observations[1].IsSimulated);
        Assert.Equal(new[] { $"F{testCard}" }, withTests.Access.Select(r => r.Key));
        Assert.True(withTests.Access[0].IsSimulated);
        Assert.Equal(2, withTests.ObservationsToday);
        Assert.Equal(1, withTests.AccessToday);
        Assert.Equal(1, withTests.TodayByDevice[ActivityDeviceKind.CardReader]);
    }

    [Fact]
    public async Task TodayCounts_FollowTheListsRules_AndTheDeviceFilterNarrowsListsAndCounts()
    {
        using var t = new TempDb();
        t.Camera("Gate A", "Both");
        t.Camera("Gate 1 Terminal", role: CameraOperationalPurpose.FaceAccess);

        // Yesterday: in the lists (they show the newest rows), never in a today count.
        int yesterdaySeen = t.Seen(-3600, "Gate A");
        int yesterdayCard = t.Formal(-3000, "Rfid_Gate_1", null);

        t.Seen(100, "Gate A");
        t.Seen(110, "Gate A");
        t.Seen(120, "Gate 1 Terminal");            // an observation by a terminal camera
        t.Plate(130, "Gate A");
        t.Formal(140, "Gate 1 Terminal", null);
        t.Formal(150, "Rfid_Gate_1", null);
        t.Formal(160, "Turnstile-7", null);

        var all = await t.Feed();
        Assert.Equal(4, all.ObservationsToday);
        Assert.Equal(3, all.AccessToday);
        Assert.Equal(5, all.Observations.Count);
        Assert.Equal(4, all.Access.Count);
        Assert.Contains($"F{yesterdaySeen}", all.Observations.Select(r => r.Key));
        Assert.Contains($"F{yesterdayCard}", all.Access.Select(r => r.Key));

        Assert.Equal(2, all.TodayByDevice[ActivityDeviceKind.Camera]);
        Assert.Equal(2, all.TodayByDevice[ActivityDeviceKind.FaceTerminal]);
        Assert.Equal(1, all.TodayByDevice[ActivityDeviceKind.Anpr]);
        Assert.Equal(1, all.TodayByDevice[ActivityDeviceKind.CardReader]);
        Assert.Equal(1, all.TodayByDevice[ActivityDeviceKind.AccessDevice]);
        Assert.Equal(7, all.TodayTotal);

        var terminals = await t.Feed(device: ActivityDeviceKind.FaceTerminal);
        Assert.Equal(1, terminals.ObservationsToday);
        Assert.Equal(1, terminals.AccessToday);
        Assert.All(terminals.Observations.Concat(terminals.Access), r => Assert.Equal(ActivityDeviceKind.FaceTerminal, r.DeviceKind));
        Assert.Equal(all.TodayByDevice, terminals.TodayByDevice);     // the chips keep every count

        var anpr = await t.Feed(device: ActivityDeviceKind.Anpr);
        Assert.Equal(1, anpr.ObservationsToday);
        Assert.Equal(0, anpr.AccessToday);
        Assert.Single(anpr.Observations);
        Assert.Empty(anpr.Access);

        var cards = await t.Feed(device: ActivityDeviceKind.CardReader);
        Assert.Empty(cards.Observations);                            // no plates under another chip
        Assert.Equal(2, cards.Access.Count);                         // today's and yesterday's
        Assert.Equal(1, cards.AccessToday);
    }

    [Fact]
    public async Task ConnectedDevices_AreEnabledInScopeCameras_OrKindsWithARecordToday()
    {
        using var t = new TempDb();
        t.Camera("Gate A");
        t.Camera("Gate B", "Both");
        t.Camera("Gate 1 Terminal", role: CameraOperationalPurpose.FaceAccess, enabled: false);

        var none = await t.Feed();
        Assert.Equal(
            new HashSet<ActivityDeviceKind> { ActivityDeviceKind.Camera, ActivityDeviceKind.Anpr },
            none.ConnectedDevices.ToHashSet());

        // No reader is registered anywhere, but a card record today makes the chip usable.
        t.Formal(100, "Rfid_Gate_1", null);
        Assert.Contains(ActivityDeviceKind.CardReader, (await t.Feed()).ConnectedDevices);
        Assert.DoesNotContain(ActivityDeviceKind.FaceTerminal, (await t.Feed()).ConnectedDevices);

        // A room that has Gate A only has no plate reader.
        var room = await t.Feed(scope: new UserScope(false, ["Gate A"], [], "room-a"));
        Assert.Equal(new HashSet<ActivityDeviceKind> { ActivityDeviceKind.Camera }, room.ConnectedDevices.ToHashSet());

        // UI-3: Gate B's plate reader exists, but outside this room: "none in your area".
        // The card record of another gate is outside its scope too, and no card reader is registered.
        Assert.Equal(new HashSet<ActivityDeviceKind> { ActivityDeviceKind.Anpr }, room.OutsideScopeDevices!.ToHashSet());

        // The Main Control Room has no "outside"; a disabled device counts nowhere.
        Assert.Empty((await t.Feed()).OutsideScopeDevices!);
    }

    [Fact]
    public async Task APushedRecord_EqualsTheSameRowLoadedByTheQuery()
    {
        using var t = new TempDb();
        t.Camera("Gate A", "Both");
        t.Camera("Gate 1 Terminal", role: CameraOperationalPurpose.FaceAccess);
        int amna = t.Person("Amna Riaz", "REG-101");
        var person = t.Db.GetPersonById(amna)!;
        var cameras = t.Db.GetCameras().ToList();

        int known = t.Seen(100, "Gate A", amna, snapshot: "match_20261209_101500_123_GateA.jpg");
        int unknown = t.Seen(200, "Gate A", snapshot: "unknown_20261209_101600_001.jpg");
        int formal = t.Formal(300, "Gate 1 Terminal", amna);
        int coverage = t.Db.SaveAccessLog(new AccessLog
        {
            TimestampUtc = t.At(400), CameraId = "Gate A", Similarity = 0.4, IsMatch = false, Direction = "Entry",
            Decision = "Review", Category = IdentityReview.CoverageIncomplete,
            EventClassification = EventClassification.Observation, VerificationLevel = VerificationLevel.Unverified
        });
        int plate = t.Plate(500, "Gate A", "ICT 4521");

        var feed = await t.Feed();
        ActivityRecordDto Loaded(string key) => feed.Observations.Concat(feed.Access).Single(r => r.Key == key);

        // The Worker's payloads, built as CameraWorker builds them from the saved row.
        AccessLog Row(int id) => t.Db.GetAccessLogById(id)!;

        AccessLogDto Payload(AccessLog saved, string name, string type, string regNo, int? personId) => new(
            saved.Id, saved.TimestampUtc.ToLocalTime(), name, type, regNo, saved.CameraId, saved.Similarity, saved.IsMatch,
            saved.Direction, saved.LivenessVerified, saved.LivenessScore, saved.Decision, saved.Category, saved.ClipFile,
            personId, saved.EventClassification, saved.VerificationLevel, saved.RelatedEventId, saved.SnapshotFile);

        var pushedKnown = Payload(Row(known), person.Name, person.PersonType, person.RegistrationNo, amna);
        var pushedUnknown = Payload(Row(unknown), "Unknown", "Unknown", "", null);
        var pushedFormal = Payload(Row(formal), person.Name, person.PersonType, person.RegistrationNo, amna);
        var pushedCoverage = Payload(Row(coverage), IdentityReview.Label, IdentityReview.Reason, "", null);
        var savedPlate = t.Db.GetPlateEventById(plate)!;
        var pushedPlate = new PlateEventDto(savedPlate.Id, savedPlate.TimestampUtc.ToLocalTime(), savedPlate.PlateText,
            savedPlate.CameraId, savedPlate.Score, savedPlate.Category, "Observed", savedPlate.ClipFile, savedPlate.Direction,
            "PassiveAnpr", savedPlate.CropFile, savedPlate.CropStatus ?? "Unrecorded");

        Assert.Equal(Loaded($"F{known}"), ActivityRecordMapper.From(pushedKnown, cameras));
        Assert.Equal(Loaded($"F{unknown}"), ActivityRecordMapper.From(pushedUnknown, cameras));
        Assert.Equal(Loaded($"F{formal}"), ActivityRecordMapper.From(pushedFormal, cameras));
        Assert.Equal(Loaded($"F{coverage}"), ActivityRecordMapper.From(pushedCoverage, cameras));
        Assert.Equal(Loaded($"V{plate}"), ActivityRecordMapper.From(pushedPlate, cameras));

        // And what the loaded records say.
        Assert.Equal("match_20261209_101500_123_GateA.jpg", Loaded($"F{known}").EvidenceFile);
        Assert.Equal("Unknown person", Loaded($"F{unknown}").DisplayName);
        Assert.Equal(ActivityPanelKind.Access, Loaded($"F{formal}").Panel);
        Assert.Equal(ActivitySubjectKind.IdentityUnverified, Loaded($"F{coverage}").SubjectKind);
    }
}
