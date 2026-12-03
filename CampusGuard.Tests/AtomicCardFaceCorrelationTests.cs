using CampusGuard.Core.Application.AccessLogs.Commands;
using CampusGuard.Core.Application.Hardware;
using CampusGuard.Core.Application.Hardware.Commands;
using CampusGuard.Core.Domain.Common;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Hardware;
using CampusGuard.Infrastructure.Hardware;
using CampusGuard.Infrastructure.Persistence;
using Microsoft.Extensions.Logging.Abstractions;

namespace CampusGuard.Tests;

public class AtomicCardFaceCorrelationTests
{
    private const string Reader = "Rfid_Gate_1";
    private const string Camera = "Cam_Gate_1";
    private const string Door = "Door_Gate_1";

    private sealed class RealDoorAdapter : IDoorControllerAdapter
    {
        public string DeviceId { get; }
        public string DeviceName => DeviceId;
        public bool IsConnected { get; set; } = true;
        public bool IsSimulated => false;
        public int OpenCount { get; private set; }

        public RealDoorAdapter(string id) => DeviceId = id;
        public Task<DeviceStatus> GetStatusAsync() =>
            Task.FromResult(IsConnected ? DeviceStatus.Online : DeviceStatus.Offline);
        public Task<bool> OpenDoorAsync() { OpenCount++; return Task.FromResult(true); }
        public Task<bool> CloseDoorAsync() => Task.FromResult(true);
    }

    private static (MockFaceDatabase Db, RecordAccessEventCommandHandler Handler, RealDoorAdapter Door)
        Setup()
    {
        var db = new MockFaceDatabase();
        db.SaveCamera(new CameraDevice
        {
            Name = Camera,
            Source = "test",
            Enabled = true,
            Direction = "Entry",
            Purpose = "Face",
            OperationalPurpose = CameraOperationalPurpose.AccessVerification,
            AssociatedAccessPointId = Reader,
            DoorControllerId = Door
        });

        var registry = new MockHardwareRegistry();
        var door = new RealDoorAdapter(Door);
        registry.RegisterAdapter(door);

        return (db, new RecordAccessEventCommandHandler(
            db, registry, NullLogger<RecordAccessEventCommandHandler>.Instance), door);
    }

    private static (MockFaceDatabase Db, RecordAccessEventCommandHandler Handler, RealDoorAdapter Door)
        SetupCardOnly()
    {
        var db = new MockFaceDatabase();
        db.SaveCamera(new CameraDevice
        {
            Name = Reader,
            Source = "test",
            Enabled = true,
            Direction = "Entry",
            Purpose = "RFID",
            OperationalPurpose = CameraOperationalPurpose.FaceAccess,
            DoorControllerId = Door
        });

        var registry = new MockHardwareRegistry();
        var door = new RealDoorAdapter(Door);
        registry.RegisterAdapter(door);
        return (db, new RecordAccessEventCommandHandler(
            db, registry, NullLogger<RecordAccessEventCommandHandler>.Instance), door);
    }

    private static Person Person(string name, string registration) => new()
    {
        Name = name,
        RegistrationNo = registration,
        PersonType = "Student",
        Status = "Active",
        ValidFrom = DateTime.UtcNow.AddDays(-1),
        ValidTo = DateTime.UtcNow.AddYears(1)
    };

    private static RecordAccessEventCommand Card(
        int personId, string replayKey, bool requireFace = true, bool simulated = false) => new(
        PersonId: personId,
        UnknownPersonId: null,
        CameraId: Reader,
        Similarity: 1,
        IsMatch: true,
        Direction: "Entry",
        LivenessVerified: true,
        LivenessScore: 1,
        Category: "Normal",
        ClipFile: null,
        EventClassification: EventClassification.Access,
        VerificationLevel: VerificationLevel.Verified,
        IsSimulated: simulated,
        FaceVerificationRequired: requireFace,
        CredentialReference: "ABCDEF0123456789",
        CorrelationReplayKey: replayKey);

    private static RecordAccessEventCommand Face(int personId, string camera = Camera) => new(
        PersonId: personId,
        UnknownPersonId: null,
        CameraId: camera,
        Similarity: .94,
        IsMatch: true,
        Direction: "Entry",
        LivenessVerified: true,
        LivenessScore: .91,
        Category: "Normal",
        ClipFile: null,
        EventClassification: EventClassification.Observation,
        VerificationLevel: VerificationLevel.Unverified);

    [Fact]
    public async Task Matching_card_and_face_finalize_then_open_once()
    {
        var (db, handler, door) = Setup();
        int personId = db.SavePerson(Person("Ali", "REG-1"));

        var access = await handler.Handle(Card(personId, "match-1"), default);
        Assert.Equal("Review", access.Decision);
        Assert.Equal(0, door.OpenCount);
        Assert.Equal(AccessCorrelationState.AwaitingFace,
            db.GetAccessCorrelation(access.Id)!.State);

        await handler.Handle(Face(personId), default);

        var final = db.GetAccessLogById(access.Id)!;
        var correlation = db.GetAccessCorrelation(access.Id)!;
        Assert.Equal("Grant", final.Decision);
        Assert.Equal(VerificationLevel.Correlated, final.VerificationLevel);
        Assert.Equal(AccessCorrelationState.Granted, correlation.State);
        Assert.Equal(DoorCommandState.Succeeded, correlation.DoorCommandState);
        Assert.Equal(1, door.OpenCount);

        await handler.Handle(Face(personId), default);
        Assert.Equal(1, door.OpenCount);
    }

    [Fact]
    public async Task Mismatched_face_denies_and_never_opens()
    {
        var (db, handler, door) = Setup();
        int cardOwner = db.SavePerson(Person("Card Owner", "REG-2"));
        int other = db.SavePerson(Person("Other Person", "REG-3"));

        var access = await handler.Handle(Card(cardOwner, "mismatch-1"), default);
        await handler.Handle(Face(other), default);

        Assert.Equal("Reject", db.GetAccessLogById(access.Id)!.Decision);
        Assert.Equal(AccessCorrelationState.Denied,
            db.GetAccessCorrelation(access.Id)!.State);
        Assert.Equal(0, door.OpenCount);
    }

    [Fact]
    public async Task Caller_cannot_suppress_configured_face_requirement()
    {
        var (db, handler, door) = Setup();
        int personId = db.SavePerson(Person("Ali", "REG-FORCED-FACE"));

        var access = await handler.Handle(
            Card(personId, "forced-face", requireFace: false), default);

        Assert.Equal("Review", access.Decision);
        Assert.Equal(VerificationLevel.Unverified, access.VerificationLevel);
        Assert.True(db.GetAccessCorrelation(access.Id)!.FaceVerificationRequired);
        Assert.Equal(AccessCorrelationState.AwaitingFace,
            db.GetAccessCorrelation(access.Id)!.State);
        Assert.Equal(0, door.OpenCount);
    }

    [Fact]
    public async Task Unknown_or_low_confidence_face_never_grants()
    {
        var (db, handler, door) = Setup();
        int personId = db.SavePerson(Person("Ali", "REG-LOW"));
        var access = await handler.Handle(Card(personId, "low-confidence"), default);

        await handler.Handle(new RecordAccessEventCommand(
            PersonId: null,
            UnknownPersonId: null,
            CameraId: Camera,
            Similarity: .31,
            IsMatch: false,
            Direction: "Entry",
            LivenessVerified: false,
            LivenessScore: null,
            Category: "Unknown",
            ClipFile: null,
            EventClassification: EventClassification.Observation,
            VerificationLevel: VerificationLevel.Unverified), default);

        Assert.Equal("Review", db.GetAccessLogById(access.Id)!.Decision);
        Assert.Equal(AccessCorrelationState.AwaitingFace,
            db.GetAccessCorrelation(access.Id)!.State);
        Assert.Equal(0, door.OpenCount);
    }

    [Fact]
    public async Task Wrong_camera_does_not_correlate()
    {
        var (db, handler, door) = Setup();
        int personId = db.SavePerson(Person("Ali", "REG-4"));
        var access = await handler.Handle(Card(personId, "wrong-camera"), default);

        await handler.Handle(Face(personId, "Unmapped_CCTV"), default);

        Assert.Equal(AccessCorrelationState.AwaitingFace,
            db.GetAccessCorrelation(access.Id)!.State);
        Assert.Equal("Review", db.GetAccessLogById(access.Id)!.Decision);
        Assert.Equal(0, door.OpenCount);
    }

    [Fact]
    public async Task Timeout_is_terminal_and_late_face_cannot_grant()
    {
        var (db, handler, door) = Setup();
        int personId = db.SavePerson(Person("Ali", "REG-5"));
        var access = await handler.Handle(Card(personId, "timeout-1"), default);

        Assert.Equal(1, db.ExpirePendingAccessCorrelations(
            DateTime.UtcNow.AddSeconds(CorrelationDefaults.WindowSeconds + 1)));
        await handler.Handle(Face(personId), default);

        Assert.Equal("Reject", db.GetAccessLogById(access.Id)!.Decision);
        Assert.Equal(AccessCorrelationState.Expired,
            db.GetAccessCorrelation(access.Id)!.State);
        Assert.Equal(0, door.OpenCount);
    }

    [Fact]
    public async Task Replayed_card_event_returns_original_transaction()
    {
        var (db, handler, door) = SetupCardOnly();
        int personId = db.SavePerson(Person("Ali", "REG-6"));

        var first = await handler.Handle(
            Card(personId, "same-replay-key", requireFace: false), default);
        var second = await handler.Handle(
            Card(personId, "same-replay-key", requireFace: false), default);

        Assert.Equal(first.Id, second.Id);
        Assert.Equal(1, db.GetRecentAccessLogs(100, includeSimulated: true)
            .Count(x => x.Id == first.Id));
        Assert.Equal(1, door.OpenCount);
    }

    [Fact]
    public async Task Formal_access_without_explicit_replay_key_is_still_deduplicated()
    {
        var (db, handler, door) = SetupCardOnly();
        int personId = db.SavePerson(Person("Face Terminal User", "REG-DIRECT"));
        var direct = Card(personId, "ignored", requireFace: false) with
        {
            CorrelationReplayKey = null,
            CredentialReference = null
        };

        var first = await handler.Handle(direct, default);
        var second = await handler.Handle(direct, default);

        Assert.Equal(first.Id, second.Id);
        Assert.Equal(1, door.OpenCount);
    }

    [Fact]
    public async Task Person_deactivated_during_correlation_never_opens()
    {
        var (db, handler, door) = Setup();
        int personId = db.SavePerson(Person("Ali", "REG-DEACTIVATE"));
        var access = await handler.Handle(Card(personId, "deactivate"), default);

        db.GetPersonById(personId)!.Status = "Inactive";
        await handler.Handle(Face(personId), default);

        Assert.Equal("Review", db.GetAccessLogById(access.Id)!.Decision);
        Assert.Equal(AccessCorrelationState.AwaitingFace,
            db.GetAccessCorrelation(access.Id)!.State);
        Assert.Equal(0, door.OpenCount);

        db.ExpirePendingAccessCorrelations(DateTime.UtcNow.AddSeconds(9));
        Assert.Equal("Reject", db.GetAccessLogById(access.Id)!.Decision);
    }

    [Fact]
    public async Task Missing_controller_mapping_never_opens_after_valid_match()
    {
        var db = new MockFaceDatabase();
        db.SaveCamera(new CameraDevice
        {
            Name = Camera,
            Source = "test",
            Enabled = true,
            Direction = "Entry",
            Purpose = "Face",
            OperationalPurpose = CameraOperationalPurpose.AccessVerification,
            AssociatedAccessPointId = Reader,
            DoorControllerId = ""
        });
        int personId = db.SavePerson(Person("Ali", "REG-NO-DOOR"));
        var registry = new MockHardwareRegistry();
        var handler = new RecordAccessEventCommandHandler(
            db, registry, NullLogger<RecordAccessEventCommandHandler>.Instance);

        var access = await handler.Handle(Card(personId, "no-controller"), default);
        await handler.Handle(Face(personId), default);

        Assert.Equal("Grant", db.GetAccessLogById(access.Id)!.Decision);
        Assert.Equal(DoorCommandState.Skipped,
            db.GetAccessCorrelation(access.Id)!.DoorCommandState);
    }

    [Fact]
    public async Task Simulated_event_never_opens_real_controller()
    {
        var (db, handler, door) = SetupCardOnly();
        int personId = db.SavePerson(Person("Ali", "REG-7"));

        var access = await handler.Handle(
            Card(personId, "simulated", requireFace: false, simulated: true), default);

        Assert.Equal("Grant", access.Decision);
        Assert.Equal(DoorCommandState.Skipped,
            db.GetAccessCorrelation(access.Id)!.DoorCommandState);
        Assert.Equal(0, door.OpenCount);
    }

    [Fact]
    public async Task Mock_controller_is_treated_as_simulated_and_blocked()
    {
        var db = new MockFaceDatabase();
        db.SaveCamera(new CameraDevice
        {
            Name = Reader,
            Enabled = true,
            DoorControllerId = Door
        });
        int personId = db.SavePerson(Person("Ali", "REG-8"));
        var registry = new MockHardwareRegistry();
        var mockDoor = new MockDoorControllerAdapter(Door, "Mock Door");
        registry.RegisterAdapter(mockDoor);
        var handler = new RecordAccessEventCommandHandler(
            db, registry, NullLogger<RecordAccessEventCommandHandler>.Instance);

        var access = await handler.Handle(
            Card(personId, "mock-controller", requireFace: false), default);

        Assert.False(mockDoor.IsOpen);
        Assert.Equal(DoorCommandState.Skipped,
            db.GetAccessCorrelation(access.Id)!.DoorCommandState);
    }


    [Fact]
    public async Task Direct_open_command_cannot_bypass_atomic_access_workflow()
    {
        var registry = new MockHardwareRegistry();
        var door = new RealDoorAdapter(Door);
        registry.RegisterAdapter(door);
        var handler = new ControlDoorCommandHandler(registry);

        Assert.False(await handler.Handle(
            new ControlDoorCommand(Door, Open: true), default));
        Assert.Equal(0, door.OpenCount);
    }

    [Fact]
    public void Stale_version_cannot_claim_door_command()
    {
        var db = new MockFaceDatabase();
        var log = new AccessLog
        {
            TimestampUtc = DateTime.UtcNow,
            PersonId = 1,
            CameraId = Reader,
            IsMatch = true,
            Direction = "Entry",
            Decision = "Grant",
            EventClassification = EventClassification.Access,
            VerificationLevel = VerificationLevel.Verified
        };
        var save = db.SaveAccessLogWithCorrelation(log, new AccessCorrelation
        {
            ReplayKey = "stale-version",
            CredentialPersonId = 1,
            AccessPointId = Reader,
            State = AccessCorrelationState.NotRequired,
            StartedUtc = DateTime.UtcNow,
            CompletedUtc = DateTime.UtcNow,
            Version = 2
        });

        Assert.False(db.TryClaimDoorCommand(
            save.Id, expectedVersion: 1, Door, "token", DateTime.UtcNow));
        Assert.Equal(DoorCommandState.NotRequested,
            db.GetAccessCorrelation(save.Id)!.DoorCommandState);
    }

    [Fact]
    public void Face_requirement_needs_explicit_enabled_access_camera_mapping()
    {
        var devices = new[]
        {
            new CameraDevice
            {
                Name = Camera,
                Enabled = true,
                AssociatedAccessPointId = Reader,
                OperationalPurpose = CameraOperationalPurpose.AccessVerification
            },
            new CameraDevice
            {
                Name = "General CCTV",
                Enabled = true,
                AssociatedAccessPointId = "Other",
                OperationalPurpose = CameraOperationalPurpose.Observation
            }
        };

        Assert.True(AccessCorrelationPolicy.RequiresFace(devices, Reader));
        Assert.False(AccessCorrelationPolicy.RequiresFace(devices, "Other"));
    }

    [Fact]
    public void Door_policy_blocks_incomplete_face_required_transaction()
    {
        var decision = DoorAccessPolicy.Evaluate(
            EventClassification.Access,
            "Grant",
            VerificationLevel.Verified,
            isSimulated: false,
            hasMappedConnectedController: true,
            controllerIsSimulated: false,
            faceVerificationRequired: true,
            correlationState: AccessCorrelationState.AwaitingFace);

        Assert.False(decision.Open);
        Assert.Equal(DoorDecisionReason.BlockedCorrelationIncomplete, decision.Reason);
    }
    [Fact]
    public void Sqlite_atomic_finalize_and_one_shot_claim_round_trip()
    {
        string path = Path.Combine(Path.GetTempPath(), $"campusguard-p8a-{Guid.NewGuid():N}.db");
        try
        {
            using var db = new SqliteFaceDatabase(
                NullLogger<SqliteFaceDatabase>.Instance, path);
            int sqlitePersonId = db.SavePerson(Person("SQLite User", "REG-SQLITE"));
            db.SaveCamera(new CameraDevice
            {
                Name = Camera,
                Source = "test",
                Enabled = true,
                Direction = "Entry",
                Purpose = "Face",
                OperationalPurpose = CameraOperationalPurpose.AccessVerification,
                AssociatedAccessPointId = Reader
            });
            var log = new AccessLog
            {
                TimestampUtc = DateTime.UtcNow,
                PersonId = sqlitePersonId,
                CameraId = Reader,
                Similarity = 1,
                IsMatch = true,
                Direction = "Entry",
                LivenessVerified = true,
                Decision = "Review",
                Category = "Normal",
                EventClassification = EventClassification.Access,
                VerificationLevel = VerificationLevel.Unverified
            };
            var correlation = new AccessCorrelation
            {
                ReplayKey = "sqlite-atomic-1",
                CredentialReference = "CREDREF",
                CredentialPersonId = sqlitePersonId,
                AccessPointId = Reader,
                FaceVerificationRequired = true,
                State = AccessCorrelationState.AwaitingFace,
                StartedUtc = DateTime.UtcNow,
                ExpiresUtc = DateTime.UtcNow.AddSeconds(8),
                Version = 1
            };

            var save = db.SaveAccessLogWithCorrelation(log, correlation);
            Assert.True(save.Inserted);
            Assert.False(db.SaveAccessLogWithCorrelation(log, correlation).Inserted);

            int observationId = db.SaveAccessLog(new AccessLog
            {
                TimestampUtc = DateTime.UtcNow,
                PersonId = sqlitePersonId,
                CameraId = Camera,
                Similarity = .94,
                IsMatch = true,
                Direction = "Entry",
                Decision = "Grant",
                Category = "Normal",
                EventClassification = EventClassification.Observation,
                VerificationLevel = VerificationLevel.Unverified
            });

            Assert.True(db.TryFinalizeAccessCorrelation(
                save.Id, observationId: observationId, facePersonId: sqlitePersonId,
                faceCameraId: Camera, identitiesMatch: true,
                expectedVersion: 1, completedUtc: DateTime.UtcNow,
                reason: "match"));

            var final = db.GetAccessLogById(save.Id)!;
            var state = db.GetAccessCorrelation(save.Id)!;
            Assert.Equal("Grant", final.Decision);
            Assert.Equal(VerificationLevel.Correlated, final.VerificationLevel);
            Assert.Equal(AccessCorrelationState.Granted, state.State);
            Assert.Equal(2, state.Version);
            Assert.Equal(save.Id, db.GetAccessLogById(observationId)!.RelatedEventId);

            var secondLog = new AccessLog
            {
                TimestampUtc = DateTime.UtcNow,
                PersonId = sqlitePersonId,
                CameraId = Reader,
                Similarity = 1,
                IsMatch = true,
                Direction = "Entry",
                LivenessVerified = true,
                Decision = "Review",
                Category = "Normal",
                EventClassification = EventClassification.Access,
                VerificationLevel = VerificationLevel.Unverified
            };
            var secondSave = db.SaveAccessLogWithCorrelation(secondLog, new AccessCorrelation
            {
                ReplayKey = "sqlite-atomic-2",
                CredentialReference = "OTHER-CREDREF",
                CredentialPersonId = sqlitePersonId,
                AccessPointId = Reader,
                FaceVerificationRequired = true,
                State = AccessCorrelationState.AwaitingFace,
                StartedUtc = DateTime.UtcNow,
                ExpiresUtc = DateTime.UtcNow.AddSeconds(8),
                Version = 1
            });
            Assert.False(db.TryFinalizeAccessCorrelation(
                secondSave.Id, observationId, sqlitePersonId, Camera, true, 1,
                DateTime.UtcNow, "reused observation"));

            Assert.True(db.TryClaimDoorCommand(
                save.Id, state.Version, Door, "claim-1", DateTime.UtcNow));
            Assert.False(db.TryClaimDoorCommand(
                save.Id, state.Version, Door, "claim-2", DateTime.UtcNow));
            Assert.True(db.CompleteDoorCommand(
                save.Id, "claim-1", true, null, DateTime.UtcNow));
            Assert.Equal(DoorCommandState.Succeeded,
                db.GetAccessCorrelation(save.Id)!.DoorCommandState);
        }
        finally
        {
            try { File.Delete(path); } catch { }
        }
    }


    [Fact]
    public async Task Duplicate_card_delivery_rechecks_legacy_evidence_without_reopening_door()
    {
        var db = new MockFaceDatabase();
        db.SaveCamera(new CameraDevice
        {
            Name = Reader,
            Source = "test-reader",
            Enabled = true,
            Direction = "Entry",
            Purpose = "RFID",
            OperationalPurpose = CameraOperationalPurpose.Observation,
            DoorControllerId = Door
        });
        db.SaveCamera(new CameraDevice
        {
            Name = Camera,
            Source = "test-camera",
            Enabled = true,
            Direction = "Entry",
            Purpose = "Face",
            OperationalPurpose = CameraOperationalPurpose.Observation,
            AssociatedAccessPointId = Reader
        });

        int personId = db.SavePerson(Person("Legacy Card User", "REG-LEGACY-LINK"));
        var registry = new MockHardwareRegistry();
        var door = new RealDoorAdapter(Door);
        registry.RegisterAdapter(door);
        var handler = new RecordAccessEventCommandHandler(
            db, registry, NullLogger<RecordAccessEventCommandHandler>.Instance);

        var first = await handler.Handle(
            Card(personId, "legacy-evidence-link", requireFace: false), default);
        Assert.Null(first.RelatedEventId);
        Assert.Equal(1, door.OpenCount);

        int observationId = db.SaveAccessLog(new AccessLog
        {
            TimestampUtc = DateTime.UtcNow,
            PersonId = personId,
            CameraId = Camera,
            Similarity = .96,
            IsMatch = true,
            Direction = "Entry",
            Decision = "Grant",
            Category = "Normal",
            EventClassification = EventClassification.Observation,
            VerificationLevel = VerificationLevel.Unverified
        });

        // Same replay key returns the original formal transaction, but it must
        // re-evaluate newly arrived evidence without issuing another command.
        var duplicate = await handler.Handle(
            Card(personId, "legacy-evidence-link", requireFace: false), default);

        Assert.Equal(first.Id, duplicate.Id);
        Assert.Equal(observationId, duplicate.RelatedEventId);
        Assert.Equal(VerificationLevel.Correlated, duplicate.VerificationLevel);
        Assert.Equal(duplicate.Id, db.GetAccessLogById(observationId)!.RelatedEventId);
        Assert.Equal(AccessCorrelationState.NotRequired,
            db.GetAccessCorrelation(duplicate.Id)!.State);
        Assert.Equal(1, door.OpenCount);
    }

}
