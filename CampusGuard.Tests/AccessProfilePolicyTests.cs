using CampusGuard.Core.Application.AccessLogs.Commands;
using CampusGuard.Core.Application.AccessProfiles;
using CampusGuard.Core.Application.Hardware.Commands;
using CampusGuard.Core.Domain.Common;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Hardware;
using CampusGuard.Infrastructure.Hardware;
using CampusGuard.Infrastructure.Persistence;
using Microsoft.Extensions.Logging.Abstractions;

namespace CampusGuard.Tests;

public class AccessProfilePolicyTests
{
    private static readonly DateTime NowUtc = DateTime.UtcNow;

    private static Person MakePerson(int id = 7, int department = 10, string type = "Student") => new()
    {
        Id = id,
        Name = "Policy User",
        RegistrationNo = $"REG-{id}",
        DepartmentId = department,
        PersonType = type,
        Status = "Active",
        ValidFrom = NowUtc.AddDays(-1),
        ValidTo = NowUtc.AddYears(1)
    };

    private static AccessProfile Profile(
        int id = 1,
        string subjectType = AccessProfileSubjectType.Person,
        int? subjectId = 7,
        string subjectKey = "",
        bool enabled = true,
        DateTime? from = null,
        DateTime? until = null) => new()
        {
            Id = id,
            Name = $"Profile {id}",
            Enabled = enabled,
            SubjectType = subjectType,
            SubjectId = subjectId,
            SubjectKey = subjectKey,
            ValidFromUtc = from,
            ValidUntilUtc = until,
            Priority = 100
        };

    private static AccessProfileDecision Evaluate(
        IReadOnlyList<AccessProfile> profiles,
        Person person,
        IEnumerable<AccessProfileTarget>? targets = null,
        IEnumerable<AccessScheduleWindow>? schedules = null,
        IEnumerable<AccessBlackoutDate>? blackouts = null,
        DateTime? now = null) => AccessProfilePolicy.Evaluate(
            profiles,
            _ => targets ?? Array.Empty<AccessProfileTarget>(),
            _ => schedules ?? Array.Empty<AccessScheduleWindow>(),
            _ => blackouts ?? Array.Empty<AccessBlackoutDate>(),
            p =>
                (p.SubjectType == AccessProfileSubjectType.Person && p.SubjectId == person.Id) ||
                (p.SubjectType == AccessProfileSubjectType.Department && p.SubjectId == person.DepartmentId) ||
                (p.SubjectType == AccessProfileSubjectType.PersonType &&
                    string.Equals(p.SubjectKey, person.PersonType, StringComparison.OrdinalIgnoreCase)),
            AccessProfileTargetType.AccessPoint,
            "Gate-A",
            now ?? NowUtc);

    private static AccessProfileTarget Gate(string key = "Gate-A") => new()
    {
        AccessProfileId = 1,
        TargetType = AccessProfileTargetType.AccessPoint,
        TargetKey = key
    };

    [Fact]
    public void No_enabled_profiles_keeps_migration_compatible_mode()
    {
        var result = Evaluate(Array.Empty<AccessProfile>(), MakePerson());
        Assert.False(result.EnforcementActive);
        Assert.True(result.Allowed);
    }

    [Fact]
    public void Exact_person_profile_grants_allowed_gate()
    {
        var result = Evaluate(new[] { Profile() }, MakePerson(), new[] { Gate() });
        Assert.True(result.EnforcementActive);
        Assert.True(result.Allowed);
        Assert.Equal(1, result.AccessProfileId);
    }

    [Fact]
    public void Department_profile_applies_to_department_member()
    {
        var profile = Profile(subjectType: AccessProfileSubjectType.Department, subjectId: 10);
        Assert.True(Evaluate(new[] { profile }, MakePerson(department: 10), new[] { Gate() }).Allowed);
    }

    [Fact]
    public void Person_type_profile_is_case_insensitive()
    {
        var profile = Profile(subjectType: AccessProfileSubjectType.PersonType, subjectId: null, subjectKey: "student");
        Assert.True(Evaluate(new[] { profile }, MakePerson(type: "Student"), new[] { Gate() }).Allowed);
    }

    [Fact]
    public void Missing_assignment_is_default_deny_after_enforcement_activates()
    {
        var profile = Profile(subjectId: 99);
        var result = Evaluate(new[] { profile }, MakePerson(), new[] { Gate() });
        Assert.False(result.Allowed);
        Assert.Equal("NoApplicableProfile", result.Code);
    }

    [Fact]
    public void Wrong_gate_is_denied()
    {
        var result = Evaluate(new[] { Profile() }, MakePerson(), new[] { Gate("Gate-B") });
        Assert.False(result.Allowed);
        Assert.Equal("TargetNotAllowed", result.Code);
    }

    [Fact]
    public void Wildcard_target_allows_any_access_point()
    {
        var result = Evaluate(new[] { Profile() }, MakePerson(), new[] { Gate("*") });
        Assert.True(result.Allowed);
    }

    [Fact]
    public void Expired_profile_is_denied()
    {
        var result = Evaluate(
            new[] { Profile(until: NowUtc.AddMinutes(-1)) },
            MakePerson(), new[] { Gate() });
        Assert.False(result.Allowed);
        Assert.Equal("ProfileOutsideValidity", result.Code);
    }

    [Fact]
    public void Not_yet_valid_profile_is_denied()
    {
        var result = Evaluate(
            new[] { Profile(from: NowUtc.AddMinutes(1)) },
            MakePerson(), new[] { Gate() });
        Assert.False(result.Allowed);
    }

    [Fact]
    public void Current_local_schedule_window_allows()
    {
        DateTime local = NowUtc.ToLocalTime();
        int minute = local.Hour * 60 + local.Minute;
        var window = new AccessScheduleWindow
        {
            AccessProfileId = 1,
            DayOfWeek = (int)local.DayOfWeek,
            StartMinute = Math.Max(0, minute - 5),
            EndMinute = Math.Min(1439, minute + 5)
        };
        Assert.True(Evaluate(new[] { Profile() }, MakePerson(), new[] { Gate() }, new[] { window }).Allowed);
    }

    [Fact]
    public void Outside_weekly_schedule_is_denied()
    {
        DateTime local = NowUtc.ToLocalTime();
        int differentDay = ((int)local.DayOfWeek + 2) % 7;
        var window = new AccessScheduleWindow { AccessProfileId = 1, DayOfWeek = differentDay, StartMinute = 0, EndMinute = 1439 };
        var result = Evaluate(new[] { Profile() }, MakePerson(), new[] { Gate() }, new[] { window });
        Assert.False(result.Allowed);
        Assert.Equal("OutsideSchedule", result.Code);
    }

    [Fact]
    public void Blackout_date_denies_otherwise_valid_profile()
    {
        var blackout = new AccessBlackoutDate
        {
            AccessProfileId = 1,
            DateUtc = DateTime.SpecifyKind(NowUtc.ToLocalTime().Date, DateTimeKind.Utc),
            Reason = "Holiday"
        };
        var result = Evaluate(new[] { Profile() }, MakePerson(), new[] { Gate() }, blackouts: new[] { blackout });
        Assert.False(result.Allowed);
        Assert.Equal("BlackoutDate", result.Code);
    }

    [Fact]
    public void Mock_bundle_replace_is_atomic_from_caller_view()
    {
        var db = new MockFaceDatabase();
        int id = db.SaveAccessProfileBundle(Profile(id: 0), new[] { Gate("Gate-A") }, Array.Empty<AccessScheduleWindow>(), Array.Empty<AccessBlackoutDate>());
        var updated = Profile(id: id);
        db.SaveAccessProfileBundle(updated, new[] { Gate("Gate-B") }, Array.Empty<AccessScheduleWindow>(), Array.Empty<AccessBlackoutDate>());
        Assert.Single(db.GetAccessProfileTargets(id));
        Assert.Equal("Gate-B", db.GetAccessProfileTargets(id).Single().TargetKey);
    }

    [Fact]
    public void Visitor_profile_uses_stable_visitor_id()
    {
        var db = new MockFaceDatabase();
        var visitor = new Visitor { Id = 44, Name = "Guest", PassId = "VIS-44" };
        db.SaveAccessProfileBundle(
            Profile(id: 0, subjectType: AccessProfileSubjectType.Visitor, subjectId: 44),
            new[] { Gate("Main Gate") }, Array.Empty<AccessScheduleWindow>(), Array.Empty<AccessBlackoutDate>());
        var result = AccessProfilePolicy.EvaluateVisitor(db, visitor, "Main Gate", NowUtc);
        Assert.True(result.Allowed);
    }
}

public class AccessProfileDoorIntegrationTests
{
    private const string Reader = "Rfid_Profile_Gate";
    private const string Camera = "Profile_Camera";
    private const string DoorId = "Profile_Door";

    private sealed class RealDoor : IDoorControllerAdapter
    {
        public string DeviceId => DoorId;
        public string DeviceName => DoorId;
        public bool IsConnected => true;
        public bool IsSimulated => false;
        public int Opens { get; private set; }
        public Task<DeviceStatus> GetStatusAsync() => Task.FromResult(DeviceStatus.Online);
        public Task<bool> OpenDoorAsync() { Opens++; return Task.FromResult(true); }
        public Task<bool> CloseDoorAsync() => Task.FromResult(true);
    }

    private static (MockFaceDatabase Db, RecordAccessEventCommandHandler Handler, RealDoor Door, int PersonId) Setup(bool requireFace)
    {
        var db = new MockFaceDatabase();
        int personId = db.SavePerson(new Person
        {
            Name = "Access Profile User", RegistrationNo = Guid.NewGuid().ToString("N"),
            PersonType = "Student", DepartmentId = 55, Status = "Active",
            ValidFrom = DateTime.UtcNow.AddDays(-1), ValidTo = DateTime.UtcNow.AddYears(1)
        });
        db.SaveCamera(new CameraDevice
        {
            Name = requireFace ? Camera : Reader,
            Source = "test", Enabled = true, Direction = "Entry",
            OperationalPurpose = requireFace ? CameraOperationalPurpose.AccessVerification : CameraOperationalPurpose.Observation,
            AssociatedAccessPointId = requireFace ? Reader : "",
            DoorControllerId = DoorId
        });
        var registry = new MockHardwareRegistry();
        var door = new RealDoor();
        registry.RegisterAdapter(door);
        return (db, new RecordAccessEventCommandHandler(db, registry, NullLogger<RecordAccessEventCommandHandler>.Instance), door, personId);
    }

    private static void SaveProfile(MockFaceDatabase db, int personId, string gate)
    {
        db.SaveAccessProfileBundle(new AccessProfile
        {
            Name = "Gate policy", Enabled = true, SubjectType = AccessProfileSubjectType.Person,
            SubjectId = personId, Priority = 1, CreatedUtc = DateTime.UtcNow, UpdatedUtc = DateTime.UtcNow
        }, new[] { new AccessProfileTarget { TargetType = AccessProfileTargetType.AccessPoint, TargetKey = gate } },
        Array.Empty<AccessScheduleWindow>(), Array.Empty<AccessBlackoutDate>());
    }

    private static RecordAccessEventCommand Card(int personId, string key, bool requireFace) => new(
        personId, null, Reader, 1, true, "Entry", true, 1, "Normal", null,
        EventClassification.Access, VerificationLevel.Verified, IsSimulated: false,
        FaceVerificationRequired: requireFace, CredentialReference: "PROFILE-CARD", CorrelationReplayKey: key);

    [Fact]
    public async Task Configured_wrong_gate_rejects_before_door_actuation()
    {
        var (db, handler, door, personId) = Setup(requireFace: false);
        SaveProfile(db, personId, "Other Gate");
        var result = await handler.Handle(Card(personId, "profile-deny", false), default);
        Assert.Equal("Reject", result.Decision);
        Assert.Equal(0, door.Opens);
    }

    [Fact]
    public async Task Configured_allowed_gate_preserves_card_only_grant()
    {
        var (db, handler, door, personId) = Setup(requireFace: false);
        SaveProfile(db, personId, Reader);
        var result = await handler.Handle(Card(personId, "profile-allow", false), default);
        Assert.Equal("Grant", result.Decision);
        Assert.Equal(1, door.Opens);
    }

    [Fact]
    public async Task Profile_changed_during_face_wait_blocks_final_door_command()
    {
        var (db, handler, door, personId) = Setup(requireFace: true);
        SaveProfile(db, personId, Reader);
        var access = await handler.Handle(Card(personId, "profile-change", true), default);
        Assert.Equal("Review", access.Decision);

        var profile = db.GetAccessProfiles().Single();
        db.SaveAccessProfileBundle(profile,
            new[] { new AccessProfileTarget { TargetType = AccessProfileTargetType.AccessPoint, TargetKey = "Other Gate" } },
            Array.Empty<AccessScheduleWindow>(), Array.Empty<AccessBlackoutDate>());

        await handler.Handle(new RecordAccessEventCommand(
            personId, null, Camera, .95, true, "Entry", true, .9, "Normal", null,
            EventClassification.Observation, VerificationLevel.Unverified), default);

        Assert.Equal("Reject", db.GetAccessLogById(access.Id)!.Decision);
        Assert.Equal(0, door.Opens);
        Assert.Equal("Skipped", db.GetAccessCorrelation(access.Id)!.DoorCommandState);
    }
}
