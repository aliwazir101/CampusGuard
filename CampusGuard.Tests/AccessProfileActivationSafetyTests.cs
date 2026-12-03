using CampusGuard.Core.Application.AccessProfiles;
using CampusGuard.Core.Application.Visitors;
using CampusGuard.Core.Domain.Common;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Infrastructure.Persistence;

namespace CampusGuard.Tests;

/// <summary>
/// P10b - Access Profile Activation Safety Guard.
///
/// The first enabled access profile flips the campus from legacy-compatible
/// mode into default-deny (P10a). These tests pin the guard around that
/// switch: activation detection, coverage math for persons and visitors,
/// the server-side block without explicit Admin acknowledgement, the
/// acknowledged path, no-guard behavior once default-deny is already
/// active, and the fact that existing evaluation semantics are unchanged.
/// </summary>
public class AccessProfileActivationSafetyTests
{
    private static readonly DateTime NowUtc = new(2026, 7, 21, 10, 0, 0, DateTimeKind.Utc);

    // ------------------------------------------------------------------
    // Builders
    // ------------------------------------------------------------------

    private static Person ActivePerson(int id, string type, int dept = 1, string status = "Active") => new()
    {
        Id = id,
        RegistrationNo = $"P10B-{id:D3}",
        Name = $"Person {id}",
        PersonType = type,
        DepartmentId = dept,
        Status = status
    };

    private static Visitor UpcomingVisitor(int id, DateTime? validUntilUtc = null,
        string status = VisitorWorkflow.Expected,
        string approval = VisitorWorkflow.ApprovalApproved,
        string pass = VisitorWorkflow.PassIssued,
        string gate = "Rfid_Gate_1") => new()
    {
        Id = id,
        Name = $"Visitor {id}",
        PassId = $"VIS-{id:D4}",
        PassCode = $"CODE{id:D4}",
        Status = status,
        ApprovalStatus = approval,
        PassStatus = pass,
        Gate = gate,
        ValidUntilUtc = validUntilUtc ?? NowUtc.AddHours(6)
    };

    private static AccessProfile Profile(int id, string subjectType, int? subjectId, string subjectKey,
        bool enabled = true, DateTime? validFromUtc = null, DateTime? validUntilUtc = null) => new()
    {
        Id = id,
        Name = $"Profile {id}",
        Enabled = enabled,
        SubjectType = subjectType,
        SubjectId = subjectId,
        SubjectKey = subjectKey,
        ValidFromUtc = validFromUtc,
        ValidUntilUtc = validUntilUtc
    };

    private static AccessProfileTarget Gate(string key = "Rfid_Gate_1") =>
        new() { TargetType = AccessProfileTargetType.AccessPoint, TargetKey = key };

    /// <summary>One enabled watcher referencing Rfid_Gate_1: the default
    /// single affected access point, so a Gate("Rfid_Gate_1") target means
    /// full coverage unless a test supplies its own camera set.</summary>
    private static List<CameraDevice> DefaultCameras() => new()
    {
        new CameraDevice { Name = "Cam_Watcher", Enabled = true, AssociatedAccessPointId = "Rfid_Gate_1" }
    };

    private static CameraDevice Watcher(string gate, string name = "") => new()
    {
        Name = string.IsNullOrEmpty(name) ? $"Cam_{gate}" : name,
        Enabled = true,
        AssociatedAccessPointId = gate
    };

    private static AccessProfileActivationImpact Compute(
        IReadOnlyList<AccessProfile> existing,
        Dictionary<int, List<AccessProfileTarget>> targetsById,
        AccessProfile? candidate,
        IReadOnlyList<AccessProfileTarget>? candidateTargets,
        IReadOnlyList<Person>? persons = null,
        IReadOnlyList<Visitor>? visitors = null,
        IReadOnlyList<CameraDevice>? cameras = null,
        IReadOnlyList<RestrictedArea>? areas = null) =>
        AccessProfileActivationGuard.Compute(
            existing,
            id => targetsById.TryGetValue(id, out var t) ? t : Enumerable.Empty<AccessProfileTarget>(),
            candidate,
            candidateTargets,
            persons ?? new List<Person>(),
            visitors ?? new List<Visitor>(),
            cameras ?? DefaultCameras(),
            areas ?? new List<RestrictedArea>(),
            NowUtc);

    private static SaveAccessProfileCommand SaveCommand(
        int id, bool enabled, string subjectType, int? subjectId, string subjectKey,
        bool acknowledge = false, string name = "Guarded profile") =>
        new(id, name, "", enabled, subjectType, subjectId, subjectKey,
            null, null, 100,
            new List<string> { "Rfid_Gate_1" }, new List<int>(),
            new List<AccessScheduleWindowInput>(), new List<AccessBlackoutInput>(),
            "p10b-test", acknowledge);

    // ------------------------------------------------------------------
    // 1. First-profile activation detection
    // ------------------------------------------------------------------

    [Fact]
    public void Compute_FirstEnabledProfile_FlagsActivation()
    {
        var candidate = Profile(0, AccessProfileSubjectType.PersonType, null, "Student");
        var impact = Compute(new List<AccessProfile>(), new(), candidate, new[] { Gate() });

        Assert.False(impact.DefaultDenyCurrentlyActive);
        Assert.True(impact.WouldActivateDefaultDeny);
    }

    [Fact]
    public void Compute_DisabledCandidate_IsNotActivation()
    {
        var candidate = Profile(0, AccessProfileSubjectType.PersonType, null, "Student", enabled: false);
        var impact = Compute(new List<AccessProfile>(), new(), candidate, new[] { Gate() });

        Assert.False(impact.WouldActivateDefaultDeny);
        Assert.False(impact.RequiresExplicitConfirmation);
    }

    [Fact]
    public void Compute_WhenAlreadyActive_IsNotActivation()
    {
        var existing = new List<AccessProfile> { Profile(5, AccessProfileSubjectType.PersonType, null, "Staff") };
        var targets = new Dictionary<int, List<AccessProfileTarget>> { [5] = new() { Gate() } };
        var candidate = Profile(0, AccessProfileSubjectType.PersonType, null, "Student");

        var impact = Compute(existing, targets, candidate, new[] { Gate() },
            persons: new[] { ActivePerson(1, "Contractor") });

        Assert.True(impact.DefaultDenyCurrentlyActive);
        Assert.False(impact.WouldActivateDefaultDeny);
        // Uncovered people exist, but this save is not the mode switch.
        Assert.Equal(1, impact.ActivePersonsUncovered);
        Assert.False(impact.RequiresExplicitConfirmation);
    }

    [Fact]
    public void Compute_EditingSoleEnabledProfile_UsesCandidateNotStaleRow()
    {
        // Stored row 5 covers nobody; the edit re-targets it to Students.
        var existing = new List<AccessProfile> { Profile(5, AccessProfileSubjectType.Person, 999, "") };
        var targets = new Dictionary<int, List<AccessProfileTarget>> { [5] = new() { Gate() } };
        var candidate = Profile(5, AccessProfileSubjectType.PersonType, null, "Student");

        var impact = Compute(existing, targets, candidate, new[] { Gate() },
            persons: new[] { ActivePerson(1, "Student") });

        Assert.True(impact.DefaultDenyCurrentlyActive);      // mode already on
        Assert.False(impact.WouldActivateDefaultDeny);        // editing, not activating
        Assert.Equal(0, impact.ActivePersonsUncovered);       // coverage from the EDIT
        Assert.Equal(1, impact.ActivePersonsFullyCovered);
    }

    // ------------------------------------------------------------------
    // 2. Coverage calculation - persons
    // ------------------------------------------------------------------

    [Fact]
    public void Compute_PersonCoverage_BySubjectKinds()
    {
        var persons = new[]
        {
            ActivePerson(1, "Student"),            // covered by PersonType blanket
            ActivePerson(2, "Staff", dept: 7),     // covered by Department profile
            ActivePerson(3, "Contractor"),         // covered by direct Person profile
            ActivePerson(4, "Guard"),              // uncovered
            ActivePerson(5, "Student", status: "Inactive") // excluded from totals entirely
        };
        var candidate = Profile(0, AccessProfileSubjectType.PersonType, null, "Student");
        var existing = new List<AccessProfile>
        {
            Profile(11, AccessProfileSubjectType.Department, 7, ""),
            Profile(12, AccessProfileSubjectType.Person, 3, "")
        };
        // Existing profiles are DISABLED (legacy mode) - they only count once
        // the candidate turns... no: coverage uses ENABLED profiles. Flip them
        // enabled=false to prove disabled rows never cover anyone.
        existing[0].Enabled = false;
        existing[1].Enabled = false;

        var targets = new Dictionary<int, List<AccessProfileTarget>>
        {
            [11] = new() { Gate() },
            [12] = new() { Gate() }
        };

        var impact = Compute(existing, targets, candidate, new[] { Gate() }, persons);

        // Only the candidate (Student blanket) is enabled in the would-be
        // state: persons 2/3/4 stay uncovered, inactive person 5 ignored.
        Assert.Equal(4, impact.ActivePersonsTotal);
        Assert.Equal(1, impact.ActivePersonsFullyCovered);
        Assert.Equal(3, impact.ActivePersonsUncovered);
        Assert.Contains("Staff", impact.AtRiskPersonTypes);
        Assert.Contains("Contractor", impact.AtRiskPersonTypes);
        Assert.Contains("Guard", impact.AtRiskPersonTypes);
        Assert.True(impact.RequiresExplicitConfirmation);

        // Now enable the existing rows: everyone except the Guard is covered.
        existing[0].Enabled = true;
        existing[1].Enabled = true;
        impact = Compute(existing, targets, candidate, new[] { Gate() }, persons);

        Assert.Equal(3, impact.ActivePersonsFullyCovered);
        Assert.Equal(1, impact.ActivePersonsUncovered);
        Assert.Equal(new[] { "Guard" }, impact.AtRiskPersonTypes);
    }

    [Fact]
    public void Compute_ProfileOutsideValidityOrWithoutTargets_DoesNotCover()
    {
        var persons = new[] { ActivePerson(1, "Student") };

        // Valid only from tomorrow -> covers nobody today.
        var future = Profile(0, AccessProfileSubjectType.PersonType, null, "Student",
            validFromUtc: NowUtc.AddDays(1));
        var impact = Compute(new List<AccessProfile>(), new(), future, new[] { Gate() }, persons);
        Assert.Equal(1, impact.ActivePersonsUncovered);
        Assert.True(impact.RequiresExplicitConfirmation);

        // No targets selected -> covers nobody either.
        var noTargets = Profile(0, AccessProfileSubjectType.PersonType, null, "Student");
        impact = Compute(new List<AccessProfile>(), new(), noTargets, Array.Empty<AccessProfileTarget>(), persons);
        Assert.Equal(1, impact.ActivePersonsUncovered);
    }

    [Fact]
    public void Compute_FullCoverage_NeedsNoExplicitConfirmation()
    {
        var persons = new[] { ActivePerson(1, "Student"), ActivePerson(2, "Student") };
        var candidate = Profile(0, AccessProfileSubjectType.PersonType, null, "Student");

        var impact = Compute(new List<AccessProfile>(), new(), candidate, new[] { Gate("*") }, persons);

        Assert.True(impact.WouldActivateDefaultDeny);
        Assert.Equal(0, impact.ActivePersonsUncovered);
        Assert.Equal(0, impact.UpcomingVisitorsUncovered);
        Assert.False(impact.RequiresExplicitConfirmation);
    }

    // ------------------------------------------------------------------
    // 3. Coverage calculation - visitors
    // ------------------------------------------------------------------

    [Fact]
    public void Compute_VisitorCoverage_PerVisitorAndBlanket()
    {
        var visitors = new[]
        {
            UpcomingVisitor(1),
            UpcomingVisitor(2),
            UpcomingVisitor(3, validUntilUtc: NowUtc.AddHours(-1)),          // expired pass: not at risk
            UpcomingVisitor(4, status: VisitorWorkflow.CheckedIn)            // inside: exit is safe (P11a)
        };
        var candidate = Profile(0, AccessProfileSubjectType.Visitor, 1, "");

        var impact = Compute(new List<AccessProfile>(), new(), candidate, new[] { Gate() },
            visitors: visitors);

        Assert.Equal(2, impact.UpcomingVisitorsTotal);   // visitors 1 and 2 only
        Assert.Equal(1, impact.UpcomingVisitorsFullyCovered); // per-visitor profile covers #1
        Assert.Equal(1, impact.UpcomingVisitorsUncovered);
        Assert.True(impact.RequiresExplicitConfirmation);

        // The Admin-created blanket ("*") covers every upcoming visitor.
        var blanket = Profile(0, AccessProfileSubjectType.Visitor, null, "*");
        impact = Compute(new List<AccessProfile>(), new(), blanket, new[] { Gate() },
            visitors: visitors);

        Assert.Equal(2, impact.UpcomingVisitorsFullyCovered);
        Assert.Equal(0, impact.UpcomingVisitorsUncovered);
        Assert.False(impact.RequiresExplicitConfirmation);
    }

    // ------------------------------------------------------------------
    // 4. Affected gates / restricted areas
    // ------------------------------------------------------------------

    [Fact]
    public void Compute_AffectedAccessPoints_ReadersAndFaceTerminals()
    {
        var cameras = new[]
        {
            new CameraDevice { Name = "Cam_Watcher", Enabled = true, AssociatedAccessPointId = "Rfid_Gate_1" },
            new CameraDevice { Name = "FaceTerminal_A", Enabled = true, OperationalPurpose = CameraOperationalPurpose.FaceAccess, IsEntryExitSource = true },
            new CameraDevice { Name = "Cam_Disabled", Enabled = false, AssociatedAccessPointId = "Rfid_Gate_9" },
            new CameraDevice { Name = "Cam_ObserveOnly", Enabled = true } // no access point, not FaceAccess
        };
        var areas = new[]
        {
            new RestrictedArea { Id = 1, Name = "Server Room", Enabled = true },
            new RestrictedArea { Id = 2, Name = "Old Lab", Enabled = false }
        };
        var candidate = Profile(0, AccessProfileSubjectType.PersonType, null, "Student");

        var impact = Compute(new List<AccessProfile>(), new(), candidate, new[] { Gate() },
            cameras: cameras, areas: areas);

        Assert.Equal(new[] { "FaceTerminal_A", "Rfid_Gate_1" }, impact.AffectedAccessPoints);
        Assert.Equal(1, impact.AffectedRestrictedAreas);
    }

    // ------------------------------------------------------------------
    // 5-6. Server-side block + explicit Admin confirmation (Mock db,
    //       same handler the UI calls; equivalent across all providers
    //       because the guard only reads through IFaceDatabase)
    // ------------------------------------------------------------------

    [Fact]
    public async Task Save_FirstEnabledProfile_BlockedWithoutAcknowledgement()
    {
        var db = new MockFaceDatabase(); // seeds ACTIVE persons, zero profiles
        db.SaveCamera(Watcher("Rfid_Gate_1")); // seed has no mapped gates
        var handler = new SaveAccessProfileCommandHandler(db);
        Assert.DoesNotContain(db.GetAccessProfiles(), p => p.Enabled);

        var narrow = SaveCommand(0, enabled: true,
            AccessProfileSubjectType.PersonType, null, "NobodyHasThisType");

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => handler.Handle(narrow, CancellationToken.None));

        Assert.Contains("DEFAULT-DENY", ex.Message);
        // Nothing persisted: the campus is still in legacy-compatible mode.
        Assert.Empty(db.GetAccessProfiles());
    }

    [Fact]
    public async Task Save_FirstEnabledProfile_SucceedsWithExplicitAcknowledgement()
    {
        var db = new MockFaceDatabase();
        db.SaveCamera(Watcher("Rfid_Gate_1")); // seed has no mapped gates
        var handler = new SaveAccessProfileCommandHandler(db);

        var narrow = SaveCommand(0, enabled: true,
            AccessProfileSubjectType.PersonType, null, "NobodyHasThisType",
            acknowledge: true);

        int id = await handler.Handle(narrow, CancellationToken.None);

        Assert.True(id > 0);
        Assert.Contains(db.GetAccessProfiles(), p => p.Id == id && p.Enabled);
    }

    [Fact]
    public async Task Save_DisabledFirstProfile_NeedsNoGuard()
    {
        var db = new MockFaceDatabase();
        db.SaveCamera(Watcher("Rfid_Gate_1")); // seed has no mapped gates
        var handler = new SaveAccessProfileCommandHandler(db);

        int id = await handler.Handle(
            SaveCommand(0, enabled: false, AccessProfileSubjectType.PersonType, null, "Anything"),
            CancellationToken.None);

        Assert.True(id > 0);
        Assert.DoesNotContain(db.GetAccessProfiles(), p => p.Enabled); // still legacy mode
    }

    // ------------------------------------------------------------------
    // 7. Already-active default-deny mode: later saves are not guarded
    // ------------------------------------------------------------------

    [Fact]
    public async Task Save_WhenDefaultDenyAlreadyActive_DoesNotRequireAcknowledgement()
    {
        var db = new MockFaceDatabase();
        db.SaveCamera(Watcher("Rfid_Gate_1")); // seed has no mapped gates
        var handler = new SaveAccessProfileCommandHandler(db);

        // Activate once, explicitly acknowledged.
        await handler.Handle(SaveCommand(0, true,
            AccessProfileSubjectType.PersonType, null, "NobodyHasThisType",
            acknowledge: true, name: "First"), CancellationToken.None);

        // A second narrow profile, still leaving people uncovered, saves
        // WITHOUT any acknowledgement - it is not the mode switch.
        int second = await handler.Handle(SaveCommand(0, true,
            AccessProfileSubjectType.PersonType, null, "AlsoNobody",
            name: "Second"), CancellationToken.None);
        Assert.True(second > 0);

        // Editing the sole/first enabled profile is not an activation either.
        var first = db.GetAccessProfiles().First(p => p.Name == "First");
        int edited = await handler.Handle(SaveCommand(first.Id, true,
            AccessProfileSubjectType.PersonType, null, "NobodyHasThisType",
            name: "First"), CancellationToken.None);
        Assert.Equal(first.Id, edited);
    }

    // ------------------------------------------------------------------
    // 8. Impact preview query (current-state mode drives the banner)
    // ------------------------------------------------------------------

    [Fact]
    public async Task ImpactQuery_CurrentStateAndCandidateModes()
    {
        var db = new MockFaceDatabase();
        db.SaveCamera(Watcher("Rfid_Gate_1")); // seed has no mapped gates
        var query = new GetAccessProfileActivationImpactQueryHandler(db);

        var current = await query.Handle(
            new GetAccessProfileActivationImpactQuery(), CancellationToken.None);
        Assert.False(current.DefaultDenyCurrentlyActive);
        Assert.False(current.WouldActivateDefaultDeny);
        Assert.True(current.ActivePersonsTotal > 0); // Mock seeds active people

        var candidate = await query.Handle(new GetAccessProfileActivationImpactQuery(
            SaveCommand(0, true, AccessProfileSubjectType.PersonType, null, "NobodyHasThisType")),
            CancellationToken.None);
        Assert.True(candidate.WouldActivateDefaultDeny);
        Assert.True(candidate.RequiresExplicitConfirmation);
        Assert.Equal(candidate.ActivePersonsTotal, candidate.ActivePersonsUncovered);
    }

    // ------------------------------------------------------------------
    // 9. Existing policy behavior unaffected
    // ------------------------------------------------------------------

    [Fact]
    public void Policy_LegacyCompatibleAndDenyPaths_Unchanged()
    {
        var person = ActivePerson(1, "Student");

        // Zero enabled profiles: legacy-compatible, allowed, enforcement off.
        var none = AccessProfilePolicy.Evaluate(
            new List<AccessProfile>(), _ => Enumerable.Empty<AccessProfileTarget>(),
            _ => Enumerable.Empty<AccessScheduleWindow>(), _ => Enumerable.Empty<AccessBlackoutDate>(),
            p => AccessProfilePolicy.SubjectMatchesPerson(p, person),
            AccessProfileTargetType.AccessPoint, "Rfid_Gate_1", NowUtc);
        Assert.False(none.EnforcementActive);
        Assert.True(none.Allowed);

        // One unrelated enabled profile: default-deny bites exactly as before.
        var unrelated = new List<AccessProfile> { Profile(9, AccessProfileSubjectType.PersonType, null, "Staff") };
        var denied = AccessProfilePolicy.Evaluate(
            unrelated, id => new[] { Gate() },
            _ => Enumerable.Empty<AccessScheduleWindow>(), _ => Enumerable.Empty<AccessBlackoutDate>(),
            p => AccessProfilePolicy.SubjectMatchesPerson(p, person),
            AccessProfileTargetType.AccessPoint, "Rfid_Gate_1", NowUtc);
        Assert.True(denied.EnforcementActive);
        Assert.False(denied.Allowed);
        Assert.Equal("NoApplicableProfile", denied.Code);
    }

    [Fact]
    public void EvaluateVisitor_PerVisitorUnchanged_BlanketIsNewOptIn()
    {
        var db = new MockFaceDatabase();
        var visitor = UpcomingVisitor(701);

        // Without any profile: legacy-compatible (unchanged P10a behavior).
        var legacy = AccessProfilePolicy.EvaluateVisitor(db, visitor, "Rfid_Gate_1", NowUtc);
        Assert.False(legacy.EnforcementActive);
        Assert.True(legacy.Allowed);

        // An unrelated person profile activates default-deny; the visitor
        // has no profile -> denied (unchanged P10a behavior).
        db.SaveAccessProfileBundle(
            Profile(0, AccessProfileSubjectType.PersonType, null, "Staff"),
            new List<AccessProfileTarget> { Gate() },
            new List<AccessScheduleWindow>(), new List<AccessBlackoutDate>());
        var denied = AccessProfilePolicy.EvaluateVisitor(db, visitor, "Rfid_Gate_1", NowUtc);
        Assert.True(denied.EnforcementActive);
        Assert.False(denied.Allowed);

        // The Admin-created "*" blanket is the NEW, explicit opt-in allow.
        db.SaveAccessProfileBundle(
            Profile(0, AccessProfileSubjectType.Visitor, null, "*"),
            new List<AccessProfileTarget> { Gate() },
            new List<AccessScheduleWindow>(), new List<AccessBlackoutDate>());
        var allowed = AccessProfilePolicy.EvaluateVisitor(db, visitor, "Rfid_Gate_1", NowUtc);
        Assert.True(allowed.EnforcementActive);
        Assert.True(allowed.Allowed);
    }

    [Fact]
    public void SubjectMatchesVisitor_Semantics()
    {
        var visitor = UpcomingVisitor(42);

        Assert.True(AccessProfilePolicy.SubjectMatchesVisitor(
            Profile(1, AccessProfileSubjectType.Visitor, 42, ""), visitor));
        Assert.True(AccessProfilePolicy.SubjectMatchesVisitor(
            Profile(2, AccessProfileSubjectType.Visitor, null, "*"), visitor));
        Assert.False(AccessProfilePolicy.SubjectMatchesVisitor(
            Profile(3, AccessProfileSubjectType.Visitor, 43, ""), visitor));
        Assert.False(AccessProfilePolicy.SubjectMatchesVisitor(
            Profile(4, AccessProfileSubjectType.PersonType, null, "*"), visitor));
    }

    // ------------------------------------------------------------------
    // 10. v1.1 gate-aware coverage
    // ------------------------------------------------------------------

    [Fact]
    public void Compute_RestrictedAreaOnlyProfile_LeavesSubjectUncovered()
    {
        var persons = new[] { ActivePerson(1, "Student") };
        var candidate = Profile(0, AccessProfileSubjectType.PersonType, null, "Student");
        var areaOnly = new[] { new AccessProfileTarget
            { TargetType = AccessProfileTargetType.RestrictedArea, TargetKey = "1" } };

        var impact = Compute(new List<AccessProfile>(), new(), candidate, areaOnly, persons);

        // A RestrictedArea target is NOT gate coverage: the student would be
        // denied at every reader despite having a matching profile.
        Assert.Equal(0, impact.ActivePersonsFullyCovered);
        Assert.Equal(0, impact.ActivePersonsPartiallyCovered);
        Assert.Equal(1, impact.ActivePersonsUncovered);
        Assert.True(impact.RequiresExplicitConfirmation);
    }

    [Fact]
    public void Compute_OneGateProfile_WithMultipleAffectedGates_IsPartial()
    {
        var cameras = new List<CameraDevice> { Watcher("Rfid_Gate_1"), Watcher("Rfid_Gate_2") };
        var persons = new[] { ActivePerson(1, "Student") };
        var candidate = Profile(0, AccessProfileSubjectType.PersonType, null, "Student");

        var partial = Compute(new List<AccessProfile>(), new(), candidate,
            new[] { Gate("Rfid_Gate_1") }, persons, cameras: cameras);
        Assert.Equal(0, partial.ActivePersonsFullyCovered);
        Assert.Equal(1, partial.ActivePersonsPartiallyCovered);
        Assert.Equal(0, partial.ActivePersonsUncovered);
        Assert.Contains("Student", partial.AtRiskPersonTypes);
        Assert.True(partial.RequiresExplicitConfirmation); // partial demands ACTIVATE too

        // Covering both gates explicitly restores full coverage.
        var both = Compute(new List<AccessProfile>(), new(), candidate,
            new[] { Gate("Rfid_Gate_1"), Gate("Rfid_Gate_2") }, persons, cameras: cameras);
        Assert.Equal(1, both.ActivePersonsFullyCovered);
        Assert.False(both.RequiresExplicitConfirmation);
    }

    [Fact]
    public void Compute_AllGatesWildcard_IsFullCoverage_AcrossManyGates()
    {
        var cameras = new List<CameraDevice> { Watcher("Rfid_Gate_1"), Watcher("Rfid_Gate_2"), Watcher("Rfid_Gate_3") };
        var persons = new[] { ActivePerson(1, "Student") };
        var candidate = Profile(0, AccessProfileSubjectType.PersonType, null, "Student");

        var impact = Compute(new List<AccessProfile>(), new(), candidate,
            new[] { Gate("*") }, persons, cameras: cameras);

        Assert.Equal(1, impact.ActivePersonsFullyCovered);
        Assert.Equal(0, impact.ActivePersonsPartiallyCovered + impact.ActivePersonsUncovered);
        Assert.False(impact.RequiresExplicitConfirmation);
    }

    [Fact]
    public void Compute_VisitorJudgedAgainstOwnGate()
    {
        var cameras = new List<CameraDevice> { Watcher("Rfid_Gate_1"), Watcher("Visitor_Gate") };
        var visitors = new[]
        {
            UpcomingVisitor(1, gate: "Visitor_Gate"),
            UpcomingVisitor(2, gate: "Rfid_Gate_1")
        };
        // Visitor blanket profile that only targets the visitor gate.
        var blanket = Profile(0, AccessProfileSubjectType.Visitor, null, "*");

        var impact = Compute(new List<AccessProfile>(), new(), blanket,
            new[] { Gate("Visitor_Gate") }, visitors: visitors, cameras: cameras);

        // Visitor 1 scans at Visitor_Gate -> fully covered for THEIR gate,
        // even though other campus gates exist. Visitor 2's gate is not
        // targeted -> uncovered.
        Assert.Equal(1, impact.UpcomingVisitorsFullyCovered);
        Assert.Equal(0, impact.UpcomingVisitorsPartiallyCovered);
        Assert.Equal(1, impact.UpcomingVisitorsUncovered);
        Assert.True(impact.RequiresExplicitConfirmation);
    }

    [Fact]
    public void Compute_NoAffectedAccessPoints_IsVacuouslyFullCovered()
    {
        var persons = new[] { ActivePerson(1, "Student") };
        var visitors = new[] { UpcomingVisitor(1, gate: "") };
        var candidate = Profile(0, AccessProfileSubjectType.PersonType, null, "Student");

        var impact = Compute(new List<AccessProfile>(), new(), candidate,
            new[] { Gate() }, persons, visitors,
            cameras: new List<CameraDevice>()); // nothing maps a gate

        Assert.Empty(impact.AffectedAccessPoints);
        Assert.Equal(1, impact.ActivePersonsFullyCovered);
        Assert.Equal(1, impact.UpcomingVisitorsFullyCovered);
        Assert.Equal(0, impact.ActivePersonsPartiallyCovered + impact.ActivePersonsUncovered +
                        impact.UpcomingVisitorsPartiallyCovered + impact.UpcomingVisitorsUncovered);
        // No gate surface exists to lock anyone out of.
        Assert.False(impact.RequiresExplicitConfirmation);
    }
}
