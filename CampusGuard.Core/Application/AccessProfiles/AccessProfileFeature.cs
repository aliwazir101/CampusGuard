using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;

namespace CampusGuard.Core.Application.AccessProfiles;

public static class AccessProfileSubjectType
{
    public const string Person = "Person";
    public const string Department = "Department";
    public const string PersonType = "PersonType";
    public const string Visitor = "Visitor";
}

public static class AccessProfileTargetType
{
    public const string AccessPoint = "AccessPoint";
    public const string RestrictedArea = "RestrictedArea";
}

public sealed record AccessProfileAccessTargetDto(
    string TargetKey,
    string DisplayName,
    string TargetKind,
    string DeviceContext,
    bool AnyDeviceEnabled,
    bool HasDoorController,
    bool DoorControllerAmbiguous,
    string DoorControllerId,
    string Warning);

/// <summary>
/// Builds the formal access-target catalog from explicit device mappings.
/// Ordinary Observation, FaceMonitoring, RestrictedArea and ANPR camera
/// names are never access targets. A target exists only when a device has
/// an explicit AssociatedAccessPointId, or when a FaceAccess/AiEntryExit
/// device is configured as a formal Entry/Exit source.
/// </summary>
public static class AccessProfileTargetCatalog
{
    private sealed record Candidate(
        string TargetKey,
        string TargetKind,
        string DeviceName,
        bool Enabled,
        string DoorControllerId);

    public static List<AccessProfileAccessTargetDto> Build(
        IEnumerable<CameraDevice>? devices)
    {
        var candidates = new List<Candidate>();

        foreach (CameraDevice device in devices ?? Enumerable.Empty<CameraDevice>())
        {
            string deviceName = (device.Name ?? "").Trim();
            string mappedAccessPoint = (device.AssociatedAccessPointId ?? "").Trim();
            string doorControllerId = (device.DoorControllerId ?? "").Trim();

            if (mappedAccessPoint.Length > 0)
            {
                candidates.Add(new Candidate(
                    mappedAccessPoint,
                    "Reader / access point",
                    deviceName.Length == 0 ? "Mapped device" : deviceName,
                    device.Enabled,
                    doorControllerId));
            }

            bool formalOwnDevice =
                device.IsEntryExitSource &&
                (string.Equals(
                    device.OperationalPurpose,
                    Domain.Common.CameraOperationalPurpose.FaceAccess,
                    StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(
                    device.OperationalPurpose,
                    Domain.Common.CameraOperationalPurpose.AiEntryExit,
                    StringComparison.OrdinalIgnoreCase));

            if (formalOwnDevice && deviceName.Length > 0)
            {
                string targetKind = string.Equals(
                    device.OperationalPurpose,
                    Domain.Common.CameraOperationalPurpose.FaceAccess,
                    StringComparison.OrdinalIgnoreCase)
                    ? "Face access terminal"
                    : "AI entry / exit gate";

                candidates.Add(new Candidate(
                    deviceName,
                    targetKind,
                    deviceName,
                    device.Enabled,
                    doorControllerId));
            }
        }

        return candidates
            .GroupBy(
                candidate => candidate.TargetKey,
                StringComparer.OrdinalIgnoreCase)
            .Select(group =>
            {
                List<Candidate> rows = group.ToList();
                List<string> kinds = rows
                    .Select(row => row.TargetKind)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(value => value, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                List<string> deviceNames = rows
                    .Select(row => row.DeviceName)
                    .Where(value => !string.IsNullOrWhiteSpace(value))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(value => value, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                List<string> controllers = rows
                    .Select(row => row.DoorControllerId)
                    .Where(value => !string.IsNullOrWhiteSpace(value))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(value => value, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                bool anyEnabled = rows.Any(row => row.Enabled);
                bool controllerAmbiguous = controllers.Count > 1;
                string warning = !anyEnabled
                    ? "All devices mapped to this access point are disabled."
                    : controllerAmbiguous
                        ? "Multiple door-controller mappings conflict; door actuation will fail closed."
                        : controllers.Count == 0
                            ? "No door controller is mapped; policy can evaluate but no physical door will open."
                            : string.Empty;

                return new AccessProfileAccessTargetDto(
                    group.Key,
                    group.Key,
                    string.Join(" + ", kinds),
                    string.Join(", ", deviceNames),
                    anyEnabled,
                    controllers.Count == 1,
                    controllerAmbiguous,
                    controllers.Count == 1 ? controllers[0] : string.Empty,
                    warning);
            })
            .OrderBy(target => target.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}

public record GetAccessProfileTargetCatalogQuery()
    : IRequest<List<AccessProfileAccessTargetDto>>;

public sealed class GetAccessProfileTargetCatalogQueryHandler
    : IRequestHandler<GetAccessProfileTargetCatalogQuery, List<AccessProfileAccessTargetDto>>
{
    private readonly IFaceDatabase _database;

    public GetAccessProfileTargetCatalogQueryHandler(IFaceDatabase database) =>
        _database = database;

    public Task<List<AccessProfileAccessTargetDto>> Handle(
        GetAccessProfileTargetCatalogQuery request,
        CancellationToken cancellationToken) =>
        Task.FromResult(
            AccessProfileTargetCatalog.Build(_database.GetCameras()));
}

public sealed record AccessProfileDecision(
    bool EnforcementActive,
    bool Allowed,
    int? AccessProfileId,
    string AccessProfileName,
    string Code,
    string Reason)
{
    public static AccessProfileDecision LegacyCompatible() => new(
        false, true, null, "", "NoProfilesConfigured",
        "No enabled access profiles exist; legacy-compatible mode is active until an administrator configures the first profile.");

    public static AccessProfileDecision Deny(string code, string reason) =>
        new(true, false, null, "", code, reason);
}

/// <summary>
/// Pure schedule/target evaluator. Once at least one enabled profile exists,
/// access is default-deny: the subject needs an applicable, active profile,
/// an allowed target, no blackout and a matching weekly time window.
/// </summary>
public static class AccessProfilePolicy
{
    public static AccessProfileDecision EvaluatePerson(
        IFaceDatabase database,
        Person person,
        string targetType,
        string targetKey,
        DateTime nowUtc)
    {
        var profiles = database.GetAccessProfiles().ToList();
        return Evaluate(
            profiles,
            id => database.GetAccessProfileTargets(id),
            id => database.GetAccessScheduleWindows(id),
            id => database.GetAccessBlackoutDates(id),
            p => SubjectMatchesPerson(p, person),
            targetType,
            targetKey,
            nowUtc);
    }

    public static AccessProfileDecision EvaluateVisitor(
        IFaceDatabase database,
        Visitor visitor,
        string accessPointId,
        DateTime nowUtc)
    {
        var profiles = database.GetAccessProfiles().ToList();
        return Evaluate(
            profiles,
            id => database.GetAccessProfileTargets(id),
            id => database.GetAccessScheduleWindows(id),
            id => database.GetAccessBlackoutDates(id),
            p => SubjectMatchesVisitor(p, visitor),
            AccessProfileTargetType.AccessPoint,
            accessPointId,
            nowUtc);
    }

    public static AccessProfileDecision Evaluate(
        IReadOnlyList<AccessProfile> profiles,
        Func<int, IEnumerable<AccessProfileTarget>> getTargets,
        Func<int, IEnumerable<AccessScheduleWindow>> getSchedules,
        Func<int, IEnumerable<AccessBlackoutDate>> getBlackouts,
        Func<AccessProfile, bool> subjectMatches,
        string targetType,
        string targetKey,
        DateTime nowUtc)
    {
        var enabled = profiles.Where(p => p.Enabled).OrderBy(p => p.Priority).ThenBy(p => p.Id).ToList();
        if (enabled.Count == 0)
            return AccessProfileDecision.LegacyCompatible();

        var applicable = enabled.Where(subjectMatches).ToList();
        if (applicable.Count == 0)
            return AccessProfileDecision.Deny(
                "NoApplicableProfile",
                "No enabled access profile is assigned to this person/visitor, department or person type.");

        bool sawTarget = false;
        bool sawValidProfile = false;
        bool sawSchedule = false;
        bool sawBlackout = false;

        foreach (var profile in applicable)
        {
            if (profile.ValidFromUtc.HasValue && nowUtc < profile.ValidFromUtc.Value)
                continue;
            if (profile.ValidUntilUtc.HasValue && nowUtc > profile.ValidUntilUtc.Value)
                continue;

            sawValidProfile = true;

            var targets = getTargets(profile.Id).ToList();
            bool targetAllowed = targets.Any(t =>
                string.Equals(t.TargetType, targetType, StringComparison.OrdinalIgnoreCase) &&
                (string.Equals(t.TargetKey, targetKey, StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(t.TargetKey, "*", StringComparison.OrdinalIgnoreCase)));
            if (!targetAllowed)
                continue;

            sawTarget = true;

            bool blackedOut = getBlackouts(profile.Id).Any(b => b.DateUtc.Date == nowUtc.ToLocalTime().Date);
            if (blackedOut)
            {
                sawBlackout = true;
                continue;
            }

            var windows = getSchedules(profile.Id).ToList();
            bool inSchedule = windows.Count == 0 || windows.Any(w => WindowMatches(w, nowUtc));
            if (!inSchedule)
            {
                sawSchedule = true;
                continue;
            }

            return new AccessProfileDecision(
                true, true, profile.Id, profile.Name,
                "Allowed",
                $"Allowed by access profile '{profile.Name}'.");
        }

        if (!sawValidProfile)
            return AccessProfileDecision.Deny("ProfileOutsideValidity", "All assigned access profiles are not yet valid or have expired.");
        if (!sawTarget)
            return AccessProfileDecision.Deny("TargetNotAllowed", $"No active profile permits target '{targetKey}'.");
        if (sawBlackout)
            return AccessProfileDecision.Deny("BlackoutDate", "Access is blocked by an active holiday/blackout date.");
        if (sawSchedule)
            return AccessProfileDecision.Deny("OutsideSchedule", "Access is outside the allowed weekly schedule.");

        return AccessProfileDecision.Deny("Denied", "Access profile policy denied the request.");
    }

    public static bool SubjectMatchesPerson(AccessProfile profile, Person person)
    {
        if (string.Equals(profile.SubjectType, AccessProfileSubjectType.Person, StringComparison.OrdinalIgnoreCase))
            return profile.SubjectId == person.Id;
        if (string.Equals(profile.SubjectType, AccessProfileSubjectType.Department, StringComparison.OrdinalIgnoreCase))
            return profile.SubjectId == person.DepartmentId;
        if (string.Equals(profile.SubjectType, AccessProfileSubjectType.PersonType, StringComparison.OrdinalIgnoreCase))
            return string.Equals(profile.SubjectKey, person.PersonType, StringComparison.OrdinalIgnoreCase);
        return false;
    }

    /// <summary>
    /// P10b: visitor subject match. A per-visitor profile matches its
    /// SubjectId; SubjectKey "*" is the Admin-created "all approved
    /// visitors" blanket, so first-profile activation cannot strand every
    /// visitor behind per-person rows. Without such a profile, behavior is
    /// bit-identical to P10a.
    /// </summary>
    public static bool SubjectMatchesVisitor(AccessProfile profile, Visitor visitor)
    {
        if (!string.Equals(profile.SubjectType, AccessProfileSubjectType.Visitor, StringComparison.OrdinalIgnoreCase))
            return false;
        if (profile.SubjectId.HasValue && profile.SubjectId == visitor.Id)
            return true;
        return string.Equals((profile.SubjectKey ?? "").Trim(), "*", StringComparison.Ordinal);
    }

    private static bool WindowMatches(AccessScheduleWindow window, DateTime nowUtc)
    {
        DateTime local = nowUtc.ToLocalTime();
        int minute = local.Hour * 60 + local.Minute;
        int day = (int)local.DayOfWeek;
        int start = Math.Clamp(window.StartMinute, 0, 1439);
        int end = Math.Clamp(window.EndMinute, 0, 1439);

        if (start <= end)
            return window.DayOfWeek == day && minute >= start && minute <= end;

        // Cross-midnight window, e.g. Monday 22:00 -> Tuesday 06:00.
        int previousDay = (day + 6) % 7;
        return (window.DayOfWeek == day && minute >= start) ||
               (window.DayOfWeek == previousDay && minute <= end);
    }
}

public sealed record AccessScheduleWindowInput(int DayOfWeek, int StartMinute, int EndMinute);
public sealed record AccessBlackoutInput(DateTime DateUtc, string Reason);

public sealed record AccessProfileDto(
    int Id,
    string Name,
    string Description,
    bool Enabled,
    string SubjectType,
    int? SubjectId,
    string SubjectKey,
    DateTime? ValidFromUtc,
    DateTime? ValidUntilUtc,
    int Priority,
    List<AccessProfileTarget> Targets,
    List<AccessScheduleWindow> Schedules,
    List<AccessBlackoutDate> Blackouts);

public record GetAccessProfilesQuery() : IRequest<List<AccessProfileDto>>;

public sealed class GetAccessProfilesQueryHandler : IRequestHandler<GetAccessProfilesQuery, List<AccessProfileDto>>
{
    private readonly IFaceDatabase _database;
    public GetAccessProfilesQueryHandler(IFaceDatabase database) => _database = database;

    public Task<List<AccessProfileDto>> Handle(GetAccessProfilesQuery request, CancellationToken cancellationToken)
    {
        var result = _database.GetAccessProfiles()
            .OrderBy(p => p.Priority).ThenBy(p => p.Name)
            .Select(p => new AccessProfileDto(
                p.Id, p.Name, p.Description, p.Enabled, p.SubjectType, p.SubjectId,
                p.SubjectKey, p.ValidFromUtc, p.ValidUntilUtc, p.Priority,
                _database.GetAccessProfileTargets(p.Id).ToList(),
                _database.GetAccessScheduleWindows(p.Id).ToList(),
                _database.GetAccessBlackoutDates(p.Id).ToList()))
            .ToList();
        return Task.FromResult(result);
    }
}

[RequiresRole(AccessControl.Admin)]
public record SaveAccessProfileCommand(
    int Id,
    string Name,
    string Description,
    bool Enabled,
    string SubjectType,
    int? SubjectId,
    string SubjectKey,
    DateTime? ValidFromUtc,
    DateTime? ValidUntilUtc,
    int Priority,
    List<string> AccessPointIds,
    List<int> RestrictedAreaIds,
    List<AccessScheduleWindowInput> Schedules,
    List<AccessBlackoutInput> Blackouts,
    string? PerformedBy = null,
    // P10b: server-side acknowledgement, required only when THIS save is the
    // one that flips the campus from legacy-compatible into default-deny
    // while active people or approved visitors would be left uncovered.
    bool AcknowledgeDefaultDenyActivation = false,
    // U17.1: wildcard targets cover every present and future access-point
    // identifier. The backend requires a separate explicit acknowledgement;
    // a bypassed or stale UI cannot silently persist "*".
    bool AcknowledgeWildcardTarget = false) : IRequest<int>, IAuthorizedRequest;

public sealed class SaveAccessProfileCommandHandler : IRequestHandler<SaveAccessProfileCommand, int>
{
    private readonly IFaceDatabase _database;
    public SaveAccessProfileCommandHandler(IFaceDatabase database) => _database = database;

    public Task<int> Handle(SaveAccessProfileCommand request, CancellationToken cancellationToken)
    {
        string name = (request.Name ?? "").Trim();
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Profile name is required.");
        if (!ValidSubject(request.SubjectType, request.SubjectId, request.SubjectKey))
            throw new ArgumentException("Select a valid profile subject.");
        if (request.ValidFromUtc.HasValue && request.ValidUntilUtc.HasValue &&
            request.ValidUntilUtc < request.ValidFromUtc)
            throw new ArgumentException("Valid-until must be after valid-from.");

        List<string> requestedAccessPoints = (request.AccessPointIds ?? new())
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        bool wildcardRequested = requestedAccessPoints.Contains(
            "*",
            StringComparer.OrdinalIgnoreCase);

        if (wildcardRequested && requestedAccessPoints.Count > 1)
            throw new ArgumentException(
                "The wildcard target cannot be combined with specific access points.");

        if (wildcardRequested && !request.AcknowledgeWildcardTarget)
            throw new InvalidOperationException(
                "Wildcard access requires explicit acknowledgement because it covers every present and future access point.");

        if (!wildcardRequested)
        {
            HashSet<string> validAccessPointIds = AccessProfileTargetCatalog
                .Build(_database.GetCameras())
                .Select(target => target.TargetKey)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            List<string> invalidAccessPoints = requestedAccessPoints
                .Where(value => !validAccessPointIds.Contains(value))
                .OrderBy(value => value, StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (invalidAccessPoints.Count > 0)
            {
                throw new ArgumentException(
                    "Unknown or non-controlled access target(s): " +
                    string.Join(", ", invalidAccessPoints) +
                    ". Configure an explicit reader/access-point mapping or a formal Face Access / AI Entry-Exit source first.");
            }
        }

        List<int> requestedRestrictedAreas = (request.RestrictedAreaIds ?? new())
            .Distinct()
            .ToList();
        HashSet<int> validRestrictedAreaIds = _database
            .GetRestrictedAreas()
            .Select(area => area.Id)
            .ToHashSet();
        List<int> invalidRestrictedAreas = requestedRestrictedAreas
            .Where(id => !validRestrictedAreaIds.Contains(id))
            .OrderBy(id => id)
            .ToList();

        if (invalidRestrictedAreas.Count > 0)
            throw new ArgumentException(
                "Unknown restricted-area target(s): " +
                string.Join(", ", invalidRestrictedAreas));

        var targets = new List<AccessProfileTarget>();
        targets.AddRange(requestedAccessPoints
            .Select(value => new AccessProfileTarget
            {
                TargetType = AccessProfileTargetType.AccessPoint,
                TargetKey = value
            }));
        targets.AddRange(requestedRestrictedAreas
            .Select(id => new AccessProfileTarget
            {
                TargetType = AccessProfileTargetType.RestrictedArea,
                TargetKey = id.ToString()
            }));
        if (targets.Count == 0)
            throw new ArgumentException("Select at least one controlled access point or restricted area.");

        var schedules = (request.Schedules ?? new()).Select(w =>
        {
            if (w.DayOfWeek is < 0 or > 6 || w.StartMinute is < 0 or > 1439 || w.EndMinute is < 0 or > 1439)
                throw new ArgumentException("Schedule day/time is invalid.");
            return new AccessScheduleWindow
            {
                DayOfWeek = w.DayOfWeek,
                StartMinute = w.StartMinute,
                EndMinute = w.EndMinute
            };
        }).ToList();

        var blackouts = (request.Blackouts ?? new())
            .Select(b => new AccessBlackoutDate { DateUtc = DateTime.SpecifyKind(b.DateUtc.Date, DateTimeKind.Utc), Reason = (b.Reason ?? "").Trim() })
            .GroupBy(b => b.DateUtc.Date).Select(g => g.First()).ToList();

        DateTime nowUtc = DateTime.UtcNow;
        var profileEntity = new AccessProfile
        {
            Id = request.Id,
            Name = name,
            Description = (request.Description ?? "").Trim(),
            Enabled = request.Enabled,
            SubjectType = request.SubjectType.Trim(),
            SubjectId = request.SubjectId,
            SubjectKey = (request.SubjectKey ?? "").Trim(),
            ValidFromUtc = request.ValidFromUtc,
            ValidUntilUtc = request.ValidUntilUtc,
            Priority = Math.Clamp(request.Priority, 1, 9999),
            CreatedUtc = nowUtc,
            UpdatedUtc = nowUtc
        };

        // P10b activation safety guard. Enabling the FIRST profile flips the
        // whole campus from legacy-compatible mode into default-deny, so the
        // save that does it is checked against the would-be coverage state
        // and refused while active people or approved visitors are uncovered,
        // unless the Admin explicitly acknowledged the high-risk activation.
        // (UI shows the impact preview first; this server-side check is the
        // enforcement, so a bypassed UI still cannot activate silently.)
        string actor = string.IsNullOrWhiteSpace(request.PerformedBy) ? "system" : request.PerformedBy.Trim();
        AccessProfileActivationImpact? activationImpact = null;
        bool defaultDenyActivation =
            request.Enabled && !_database.GetAccessProfiles().Any(p => p.Enabled);
        if (defaultDenyActivation)
        {
            activationImpact = AccessProfileActivationGuard.Compute(
                _database, profileEntity, targets, nowUtc);

            if (activationImpact.RequiresExplicitConfirmation &&
                !request.AcknowledgeDefaultDenyActivation)
            {
                _database.SaveAuditEntry(new AuditEntry
                {
                    Username = actor,
                    Action = "AccessProfileActivationBlocked",
                    Target = name,
                    Details = $"Default-deny activation refused without explicit confirmation: partialPersons={activationImpact.ActivePersonsPartiallyCovered}; uncoveredPersons={activationImpact.ActivePersonsUncovered}; totalPersons={activationImpact.ActivePersonsTotal}; partialVisitors={activationImpact.UpcomingVisitorsPartiallyCovered}; uncoveredVisitors={activationImpact.UpcomingVisitorsUncovered}; totalVisitors={activationImpact.UpcomingVisitorsTotal}."
                });
                throw new InvalidOperationException(
                    "Enabling the first access profile activates campus-wide DEFAULT-DENY while " +
                    $"{activationImpact.ActivePersonsPartiallyCovered + activationImpact.ActivePersonsUncovered} active person(s) and " +
                    $"{activationImpact.UpcomingVisitorsPartiallyCovered + activationImpact.UpcomingVisitorsUncovered} approved visitor(s) are only partially covered " +
                    "or not covered at the affected gates. Add blanket profiles first, or complete the explicit high-risk confirmation in the impact preview.");
            }
        }

        int id = _database.SaveAccessProfileBundle(profileEntity, targets, schedules, blackouts);

        if (id <= 0)
            throw new InvalidOperationException("Access profile was not saved.");

        if (defaultDenyActivation && activationImpact != null)
        {
            _database.SaveAuditEntry(new AuditEntry
            {
                Username = actor,
                Action = "AccessProfileDefaultDenyActivated",
                Target = name,
                Details = $"Campus switched from legacy-compatible to DEFAULT-DENY by enabling the first access profile. acknowledged={request.AcknowledgeDefaultDenyActivation}; personsFull={activationImpact.ActivePersonsFullyCovered}; personsPartial={activationImpact.ActivePersonsPartiallyCovered}; personsUncovered={activationImpact.ActivePersonsUncovered}; totalPersons={activationImpact.ActivePersonsTotal}; visitorsFull={activationImpact.UpcomingVisitorsFullyCovered}; visitorsPartial={activationImpact.UpcomingVisitorsPartiallyCovered}; visitorsUncovered={activationImpact.UpcomingVisitorsUncovered}; totalVisitors={activationImpact.UpcomingVisitorsTotal}; gates={activationImpact.AffectedAccessPoints.Count}; restrictedAreas={activationImpact.AffectedRestrictedAreas}."
            });
        }

        _database.SaveAuditEntry(new AuditEntry
        {
            Username = string.IsNullOrWhiteSpace(request.PerformedBy) ? "system" : request.PerformedBy.Trim(),
            Action = request.Id == 0 ? "AccessProfileCreated" : "AccessProfileUpdated",
            Target = name,
            Details = $"subject={request.SubjectType}:{request.SubjectId}:{request.SubjectKey}; targets={targets.Count}; schedules={schedules.Count}; blackouts={blackouts.Count}; enabled={request.Enabled}; wildcardAcknowledged={request.AcknowledgeWildcardTarget}"
        });

        return Task.FromResult(id);
    }

    private static bool ValidSubject(string? type, int? id, string? key) =>
        (string.Equals(type, AccessProfileSubjectType.Person, StringComparison.OrdinalIgnoreCase) && id > 0) ||
        (string.Equals(type, AccessProfileSubjectType.Department, StringComparison.OrdinalIgnoreCase) && id > 0) ||
        (string.Equals(type, AccessProfileSubjectType.PersonType, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(key)) ||
        (string.Equals(type, AccessProfileSubjectType.Visitor, StringComparison.OrdinalIgnoreCase) &&
         (id > 0 || string.Equals((key ?? "").Trim(), "*", StringComparison.Ordinal)));
}

[RequiresRole(AccessControl.Admin)]
public record DeleteAccessProfileCommand(int Id, string? PerformedBy = null) : IRequest<bool>, IAuthorizedRequest;

public sealed class DeleteAccessProfileCommandHandler : IRequestHandler<DeleteAccessProfileCommand, bool>
{
    private readonly IFaceDatabase _database;
    public DeleteAccessProfileCommandHandler(IFaceDatabase database) => _database = database;

    public Task<bool> Handle(DeleteAccessProfileCommand request, CancellationToken cancellationToken)
    {
        var profile = _database.GetAccessProfileById(request.Id);
        bool deleted = _database.DeleteAccessProfile(request.Id);
        if (deleted)
        {
            _database.SaveAuditEntry(new AuditEntry
            {
                Username = string.IsNullOrWhiteSpace(request.PerformedBy) ? "system" : request.PerformedBy.Trim(),
                Action = "AccessProfileDeleted",
                Target = profile?.Name ?? $"Profile #{request.Id}",
                Details = "Targets, schedules and blackout dates were removed with the profile."
            });
        }
        return Task.FromResult(deleted);
    }
}
