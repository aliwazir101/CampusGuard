using CampusGuard.Core.Application.AccessEvents.Queries;
using CampusGuard.Core.Application.Users;
using CampusGuard.Core.Domain.Common;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Infrastructure.Persistence;
using Microsoft.Extensions.Logging.Abstractions;

namespace CampusGuard.Tests;

/// <summary>
/// UI-2 step 1: pins the exact output of <see cref="GetAccessEventsQuery"/>
/// (the Entry/Exit page's stream) before its device-kind logic moved into
/// <c>ActivityDevices</c>. Written against the old private helpers and kept
/// unchanged after the move: every field of every row, the order, the
/// simulated rule, the day filter and the scope.
/// </summary>
public class Ui2AccessEventsCharacterizationTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    private sealed class Seeded : IDisposable
    {
        private readonly string _path = TestTempRoot.NewPath("ui2-access", ".db");

        public SqliteFaceDatabase Db { get; }
        public DateTime Day { get; } = DateTime.Today;
        public int Amna { get; }
        public int Bilal { get; }
        public int Observation { get; }
        public Dictionary<string, int> Ids { get; } = new();

        public Seeded()
        {
            Db = new SqliteFaceDatabase(NullLogger<SqliteFaceDatabase>.Instance, _path);

            Amna = Db.SavePerson(new Person { Name = "Amna Riaz", RegistrationNo = "REG-101", PersonType = "Student" });
            Bilal = Db.SavePerson(new Person { Name = "Bilal Shah", RegistrationNo = "EMP-202", PersonType = "Staff" });

            Camera("Gate 1 Terminal [Group: Gates | Bldg: Main]", CameraOperationalPurpose.FaceAccess);
            Camera("Library Cam", CameraOperationalPurpose.Observation);
            Camera("Rfid Cam", CameraOperationalPurpose.FaceAccess);

            // A camera observation: never part of the Access stream.
            Observation = Db.SaveAccessLog(new AccessLog
            {
                TimestampUtc = At(1), PersonId = Amna, CameraId = "Library Cam", Similarity = 0.71, IsMatch = true,
                Direction = "Entry", Decision = "Grant", Category = "Normal",
                EventClassification = EventClassification.Observation, VerificationLevel = VerificationLevel.Unverified
            });

            Ids["card"] = Access(2, "Rfid_Gate_1", Amna, relatedEventId: Observation);
            Ids["terminal"] = Access(3, "Gate 1 Terminal [Group: Gates | Bldg: Main]", Bilal, direction: "Exit");
            Ids["turnstile"] = Access(4, "Turnstile-7", null, isMatch: false, decision: "Reject", category: "Unknown",
                verification: VerificationLevel.Unverified);
            Ids["plainCamera"] = Access(5, "Library Cam", null, verification: VerificationLevel.Inferred);
            Ids["rfidCamera"] = Access(6, "Rfid Cam", Bilal, decision: "Review", category: "Blacklist", clip: "clip_blacklist_1.mp4");
            Ids["blank"] = Access(7, "", Amna);
            Ids["metaOnly"] = Access(8, " [Group: Lab]", Amna);
            Ids["simulated"] = Access(9, "Rfid_Gate_1", Bilal, simulated: true);
        }

        public DateTime At(int hour) =>
            DateTime.SpecifyKind(Day.AddHours(hour), DateTimeKind.Local).ToUniversalTime();

        public DateTime Local(int hour) => At(hour).ToLocalTime();

        private void Camera(string name, string operationalPurpose) => Db.SaveCamera(new CameraDevice
        {
            Name = name, Source = "verify-no-camera", Enabled = false, Purpose = "Face", OperationalPurpose = operationalPurpose
        });

        private int Access(
            int hour, string device, int? personId, bool isMatch = true, string direction = "Entry",
            string decision = "Grant", string category = "Normal", string verification = VerificationLevel.Verified,
            int? relatedEventId = null, string? clip = null, bool simulated = false) =>
            Db.SaveAccessLog(new AccessLog
            {
                TimestampUtc = At(hour), PersonId = personId, CameraId = device, Similarity = 1.0, IsMatch = isMatch,
                Direction = direction, Decision = decision, Category = category, ClipFile = clip,
                EventClassification = EventClassification.Access, VerificationLevel = verification,
                RelatedEventId = relatedEventId, IsSimulated = simulated
            });

        public void Dispose()
        {
            Db.Dispose();
            TestTempRoot.TryDelete(_path);
        }
    }

    /// <summary>The seven real rows, newest first, exactly as the page receives them.</summary>
    private static List<AccessEventDto> Expected(Seeded s) =>
    [
        new($"F{s.Ids["metaOnly"]}", s.Local(8), "Person", "Amna Riaz", "REG-101", s.Amna,
            "[Group: Lab]", " [Group: Lab]", "Access Device", "Entry", "Grant", "Verified", "Normal", null, "Face"),
        new($"F{s.Ids["blank"]}", s.Local(7), "Person", "Amna Riaz", "REG-101", s.Amna,
            "Access Point", "", "Access Device", "Entry", "Grant", "Verified", "Normal", null, "Face"),
        new($"F{s.Ids["rfidCamera"]}", s.Local(6), "Person", "Bilal Shah", "EMP-202", s.Bilal,
            "Rfid Cam", "Rfid Cam", "RFID Card", "Entry", "Review", "Verified", "Blacklist", "clip_blacklist_1.mp4", "Face"),
        new($"F{s.Ids["plainCamera"]}", s.Local(5), "Person", "Person", "", null,
            "Library Cam", "Library Cam", "Access Device", "Entry", "Grant", "Inferred", "Normal", null, "Face"),
        new($"F{s.Ids["turnstile"]}", s.Local(4), "Person", "Unknown", "", null,
            "Turnstile-7", "Turnstile-7", "Access Device", "Entry", "Reject", "Unverified", "Unknown", null, "Face"),
        new($"F{s.Ids["terminal"]}", s.Local(3), "Person", "Bilal Shah", "EMP-202", s.Bilal,
            "Gate 1 Terminal", "Gate 1 Terminal [Group: Gates | Bldg: Main]", "Face Access", "Exit", "Grant", "Verified", "Normal", null, "Face"),
        new($"F{s.Ids["card"]}", s.Local(2), "Person", "Amna Riaz", "REG-101", s.Amna,
            "Rfid_Gate_1", "Rfid_Gate_1", "RFID Card + Face", "Entry", "Grant", "Verified", "Normal", null, "Face")
    ];

    private static AccessEventDto SimulatedRow(Seeded s) =>
        new($"F{s.Ids["simulated"]}", s.Local(9), "Person", "Bilal Shah", "EMP-202", s.Bilal,
            "Rfid_Gate_1", "Rfid_Gate_1", "RFID Card", "Entry", "Grant", "Verified", "Normal", null, "Face", IsSimulated: true);

    [Fact]
    public async Task RollingStream_IsTheAccessRowsOnly_NewestFirst_WithEveryFieldAsBefore()
    {
        using var s = new Seeded();

        var rows = await new GetAccessEventsQueryHandler(s.Db).Handle(new GetAccessEventsQuery(), Ct);

        Assert.Equal(Expected(s), rows);
    }

    [Fact]
    public async Task DayFilter_GivesTheSameRows()
    {
        using var s = new Seeded();

        var rows = await new GetAccessEventsQueryHandler(s.Db)
            .Handle(new GetAccessEventsQuery(DateLocal: DateOnly.FromDateTime(s.Day)), Ct);

        Assert.Equal(Expected(s), rows);

        var dayBefore = await new GetAccessEventsQueryHandler(s.Db)
            .Handle(new GetAccessEventsQuery(DateLocal: DateOnly.FromDateTime(s.Day.AddDays(-1))), Ct);
        Assert.Empty(dayBefore);
    }

    [Fact]
    public async Task SimulatedRows_ComeOnlyWhenAsked_AndFlagged()
    {
        using var s = new Seeded();
        var expected = Expected(s);
        expected.Insert(0, SimulatedRow(s));

        var rows = await new GetAccessEventsQueryHandler(s.Db)
            .Handle(new GetAccessEventsQuery(IncludeSimulated: true), Ct);

        Assert.Equal(expected, rows);
    }

    [Fact]
    public async Task ASmallCount_StillReturnsTen_AndAScope_KeepsCameraOrPersonRows()
    {
        using var s = new Seeded();
        var handler = new GetAccessEventsQueryHandler(s.Db);

        // Count is a buffer size with a floor of ten.
        Assert.Equal(Expected(s), await handler.Handle(new GetAccessEventsQuery(Count: 1), Ct));

        // Scope: the card reader by name, Bilal by person.
        var scope = new UserScope(false, ["Rfid_Gate_1"], [s.Bilal], "room-b");
        var scoped = await handler.Handle(new GetAccessEventsQuery(Scope: scope), Ct);

        Assert.Equal(
            Expected(s).Where(e => e.SourceDeviceId == "Rfid_Gate_1" || e.PersonId == s.Bilal).ToList(),
            scoped);
        Assert.Equal(3, scoped.Count);
    }
}
