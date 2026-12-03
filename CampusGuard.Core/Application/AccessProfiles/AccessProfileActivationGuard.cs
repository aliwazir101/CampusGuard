using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Application.Visitors;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;

namespace CampusGuard.Core.Application.AccessProfiles;

/// <summary>
/// P10b impact preview for the default-deny mode switch. Computed BEFORE the
/// first enabled profile is saved, and again in current-state mode for the
/// persistent banner. Counts follow the same subject/validity semantics the
/// runtime policy uses, so the preview can never claim coverage the policy
/// would later refuse.
/// </summary>
public sealed record AccessProfileActivationImpact(
    // True when at least one enabled profile is already persisted - the
    // campus is ALREADY in default-deny mode.
    bool DefaultDenyCurrentlyActive,
    // True when the candidate save would flip legacy-compatible mode into
    // default-deny (zero enabled profiles persisted + candidate enabled).
    bool WouldActivateDefaultDeny,
    int ActivePersonsTotal,
    // GATE-AWARE coverage (v1.1). A subject counts as FULLY covered only
    // when applicable, currently-valid profiles cover EVERY relevant
    // access point (an AccessPoint "*" target means all of them);
    // PARTIALLY covered when some but not all relevant gates are covered;
    // UNCOVERED when none are. RestrictedArea targets contribute nothing
    // to gate coverage - a RestrictedArea-only profile leaves its subject
    // UNCOVERED at every reader.
    int ActivePersonsFullyCovered,
    int ActivePersonsPartiallyCovered,
    int ActivePersonsUncovered,
    // Distinct PersonType values among PARTIALLY covered and UNCOVERED
    // active persons - drives the blanket-profile guidance.
    IReadOnlyList<string> AtRiskPersonTypes,
    // Approved, still-Expected visitors with an issued, unexpired pass: the
    // population whose ENTRY the profiles will gate. Checked-in visitors are
    // excluded because P11a safe egress never blocks exit on profiles. A
    // visitor is judged against their OWN configured gate (that is the only
    // place their pass scans); with no gate configured they are judged
    // against every affected access point.
    int UpcomingVisitorsTotal,
    int UpcomingVisitorsFullyCovered,
    int UpcomingVisitorsPartiallyCovered,
    int UpcomingVisitorsUncovered,
    // Formal access identifiers where enforcement bites: reader/access-point
    // ids referenced by enabled cameras plus enabled FaceAccess terminals.
    // When this list is EMPTY there is no gate surface to be denied at, so
    // every subject is vacuously fully covered.
    IReadOnlyList<string> AffectedAccessPoints,
    int AffectedRestrictedAreas,
    // Activation with ANY active subject partially covered or uncovered
    // demands the explicit high-risk Admin confirmation before the save.
    bool RequiresExplicitConfirmation);

/// <summary>
/// Pure computation (list inputs, no I/O) plus a database convenience
/// overload. Because every read goes through IFaceDatabase, the guard is
/// automatically equivalent across the SQLite, PostgreSQL and Mock
/// implementations - no per-provider logic exists.
/// </summary>
public static class AccessProfileActivationGuard
{
    public static AccessProfileActivationImpact Compute(
        IFaceDatabase database,
        AccessProfile? candidate,
        IReadOnlyList<AccessProfileTarget>? candidateTargets,
        DateTime nowUtc)
    {
        var profiles = database.GetAccessProfiles().ToList();
        return Compute(
            profiles,
            id => database.GetAccessProfileTargets(id),
            candidate,
            candidateTargets,
            database.GetPersons().ToList(),
            database.GetVisitors().ToList(),
            database.GetCameras().ToList(),
            database.GetRestrictedAreas().ToList(),
            nowUtc);
    }

    public static AccessProfileActivationImpact Compute(
        IReadOnlyList<AccessProfile> existingProfiles,
        Func<int, IEnumerable<AccessProfileTarget>> getTargets,
        AccessProfile? candidate,
        IReadOnlyList<AccessProfileTarget>? candidateTargets,
        IReadOnlyList<Person> persons,
        IReadOnlyList<Visitor> visitors,
        IReadOnlyList<CameraDevice> cameras,
        IReadOnlyList<RestrictedArea> restrictedAreas,
        DateTime nowUtc)
    {
        // Activation is judged against the PERSISTED state: default-deny is
        // already active when any stored profile is enabled, regardless of
        // what the candidate edit does.
        bool currentlyActive = existingProfiles.Any(p => p.Enabled);
        bool candidateEnabled = candidate is { Enabled: true };
        bool wouldActivate = !currentlyActive && candidateEnabled;

        // Coverage is computed against the WOULD-BE state after the save:
        // stored enabled profiles (minus the row being edited) + candidate.
        var effective = new List<(AccessProfile Profile, IReadOnlyList<AccessProfileTarget> Targets)>();
        foreach (var profile in existingProfiles)
        {
            if (!profile.Enabled) continue;
            if (candidate != null && candidate.Id > 0 && profile.Id == candidate.Id) continue;
            effective.Add((profile, getTargets(profile.Id).ToList()));
        }
        if (candidateEnabled)
            effective.Add((candidate!, candidateTargets ?? Array.Empty<AccessProfileTarget>()));

        // ---- gate-aware coverage (v1.1) -------------------------------
        // Affected access points are computed FIRST because classification
        // is relative to them.
        var affectedPoints = AccessProfileTargetCatalog
            .Build(cameras)
            .Where(target => target.AnyDeviceEnabled)
            .Select(target => target.TargetKey)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(value => value, StringComparer.OrdinalIgnoreCase)
            .ToList();

        // Gate set covered by the applicable profiles of one subject.
        // AccessPoint targets only; "*" short-circuits to full coverage.
        CoverageClass Classify(Func<AccessProfile, bool> subjectMatches, IReadOnlyCollection<string> relevantGates)
        {
            if (relevantGates.Count == 0)
                return CoverageClass.Full; // no gate surface exists to deny at

            bool wildcard = false;
            var covered = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in effective)
            {
                if (!subjectMatches(e.Profile) || !WithinValidity(e.Profile, nowUtc))
                    continue;
                foreach (var target in e.Targets)
                {
                    if (!string.Equals(target.TargetType, AccessProfileTargetType.AccessPoint,
                            StringComparison.OrdinalIgnoreCase))
                        continue; // RestrictedArea targets are NOT gate coverage
                    string key = (target.TargetKey ?? "").Trim();
                    if (key.Length == 0) continue;
                    if (key == "*") { wildcard = true; break; }
                    covered.Add(key);
                }
                if (wildcard) break;
            }

            if (wildcard) return CoverageClass.Full;
            int hit = relevantGates.Count(g => covered.Contains(g));
            if (hit == relevantGates.Count) return CoverageClass.Full;
            return hit > 0 ? CoverageClass.Partial : CoverageClass.None;
        }

        var activePersons = persons
            .Where(p => string.Equals(p.Status, "Active", StringComparison.OrdinalIgnoreCase))
            .ToList();

        int personsFull = 0, personsPartial = 0, personsNone = 0;
        var atRiskTypes = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var person in activePersons)
        {
            var cls = Classify(profile => AccessProfilePolicy.SubjectMatchesPerson(profile, person), affectedPoints);
            if (cls == CoverageClass.Full) personsFull++;
            else
            {
                if (cls == CoverageClass.Partial) personsPartial++; else personsNone++;
                atRiskTypes.Add(string.IsNullOrWhiteSpace(person.PersonType) ? "(no type)" : person.PersonType.Trim());
            }
        }

        var upcomingVisitors = visitors
            .Where(v =>
                string.Equals(v.Status, VisitorWorkflow.Expected, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(v.ApprovalStatus, VisitorWorkflow.ApprovalApproved, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(VisitorWorkflow.EffectivePassStatus(v, nowUtc), VisitorWorkflow.PassIssued, StringComparison.OrdinalIgnoreCase))
            .ToList();

        int visitorsFull = 0, visitorsPartial = 0, visitorsNone = 0;
        foreach (var visitor in upcomingVisitors)
        {
            IReadOnlyCollection<string> relevant =
                string.IsNullOrWhiteSpace(visitor.Gate)
                    ? affectedPoints
                    : new[] { visitor.Gate.Trim() };
            var cls = Classify(profile => AccessProfilePolicy.SubjectMatchesVisitor(profile, visitor), relevant);
            if (cls == CoverageClass.Full) visitorsFull++;
            else if (cls == CoverageClass.Partial) visitorsPartial++;
            else visitorsNone++;
        }

        int atRiskCount = personsPartial + personsNone + visitorsPartial + visitorsNone;

        return new AccessProfileActivationImpact(
            DefaultDenyCurrentlyActive: currentlyActive,
            WouldActivateDefaultDeny: wouldActivate,
            ActivePersonsTotal: activePersons.Count,
            ActivePersonsFullyCovered: personsFull,
            ActivePersonsPartiallyCovered: personsPartial,
            ActivePersonsUncovered: personsNone,
            AtRiskPersonTypes: atRiskTypes.ToList(),
            UpcomingVisitorsTotal: upcomingVisitors.Count,
            UpcomingVisitorsFullyCovered: visitorsFull,
            UpcomingVisitorsPartiallyCovered: visitorsPartial,
            UpcomingVisitorsUncovered: visitorsNone,
            AffectedAccessPoints: affectedPoints,
            AffectedRestrictedAreas: restrictedAreas.Count(a => a.Enabled),
            RequiresExplicitConfirmation: wouldActivate && atRiskCount > 0);
    }

    private enum CoverageClass { Full, Partial, None }

    private static bool WithinValidity(AccessProfile profile, DateTime nowUtc) =>
        (!profile.ValidFromUtc.HasValue || nowUtc >= profile.ValidFromUtc.Value) &&
        (!profile.ValidUntilUtc.HasValue || nowUtc <= profile.ValidUntilUtc.Value);
}

/// <summary>
/// Impact preview query. Candidate = null returns the current-state impact
/// (drives the persistent "Default-deny active" banner); a populated
/// candidate previews the exact save the Admin is about to make.
/// </summary>
public record GetAccessProfileActivationImpactQuery(
    SaveAccessProfileCommand? Candidate = null) : IRequest<AccessProfileActivationImpact>;

public sealed class GetAccessProfileActivationImpactQueryHandler
    : IRequestHandler<GetAccessProfileActivationImpactQuery, AccessProfileActivationImpact>
{
    private readonly IFaceDatabase _database;
    public GetAccessProfileActivationImpactQueryHandler(IFaceDatabase database) => _database = database;

    public Task<AccessProfileActivationImpact> Handle(
        GetAccessProfileActivationImpactQuery request, CancellationToken cancellationToken)
    {
        AccessProfile? candidate = null;
        List<AccessProfileTarget>? targets = null;

        if (request.Candidate is { } c)
        {
            candidate = new AccessProfile
            {
                Id = c.Id,
                Name = (c.Name ?? "").Trim(),
                Enabled = c.Enabled,
                SubjectType = (c.SubjectType ?? "").Trim(),
                SubjectId = c.SubjectId,
                SubjectKey = (c.SubjectKey ?? "").Trim(),
                ValidFromUtc = c.ValidFromUtc,
                ValidUntilUtc = c.ValidUntilUtc,
                Priority = c.Priority
            };
            targets = new List<AccessProfileTarget>();
            targets.AddRange((c.AccessPointIds ?? new()).Where(x => !string.IsNullOrWhiteSpace(x))
                .Select(x => new AccessProfileTarget { TargetType = AccessProfileTargetType.AccessPoint, TargetKey = x.Trim() }));
            targets.AddRange((c.RestrictedAreaIds ?? new()).Distinct()
                .Select(id => new AccessProfileTarget { TargetType = AccessProfileTargetType.RestrictedArea, TargetKey = id.ToString() }));
        }

        return Task.FromResult(AccessProfileActivationGuard.Compute(
            _database, candidate, targets, DateTime.UtcNow));
    }
}
