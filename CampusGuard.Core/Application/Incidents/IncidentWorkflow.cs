namespace CampusGuard.Core.Application.Incidents;

/// <summary>
/// Pure incident-case rules shared by the UI and command handlers.
/// The workflow is intentionally small and auditable:
/// New -> Assigned/Investigating/Resolved
/// Assigned -> New/Investigating/Resolved
/// Investigating -> Assigned/Resolved
/// Resolved -> Investigating/Closed
/// Closed -> Investigating (explicit reopen)
/// </summary>
public static class IncidentWorkflow
{
    public const string New = "New";
    public const string Assigned = "Assigned";
    public const string Investigating = "Investigating";
    public const string Resolved = "Resolved";
    public const string Closed = "Closed";

    public const string Low = "Low";
    public const string Medium = "Medium";
    public const string High = "High";
    public const string Critical = "Critical";

    public const string AccessViolation = "Access Violation";
    public const string RestrictedArea = "Restricted Area";
    public const string Watchlist = "Watchlist";
    public const string UnknownPerson = "Unknown Person";
    public const string Vehicle = "Vehicle";
    public const string DeviceFailure = "Device Failure";
    public const string Other = "Other";

    public static readonly string[] Statuses =
        { New, Assigned, Investigating, Resolved, Closed };

    public static readonly string[] Severities =
        { Low, Medium, High, Critical };

    public static readonly string[] Categories =
        { AccessViolation, RestrictedArea, Watchlist, UnknownPerson, Vehicle, DeviceFailure, Other };

    public static bool CanTransition(string? current, string? next)
    {
        if (string.IsNullOrWhiteSpace(current) || string.IsNullOrWhiteSpace(next))
            return false;

        if (string.Equals(current, next, StringComparison.Ordinal))
            return true;

        return current switch
        {
            New => next is Assigned or Investigating or Resolved,
            Assigned => next is New or Investigating or Resolved,
            Investigating => next is Assigned or Resolved,
            Resolved => next is Investigating or Closed,
            Closed => next is Investigating,
            _ => false
        };
    }

    public static string? CanonicalStatus(string? value) => Canonical(value, Statuses);
    public static string? CanonicalSeverity(string? value) => Canonical(value, Severities);
    public static string? CanonicalCategory(string? value) => Canonical(value, Categories);

    public static string BuildIncidentNumber(DateTime nowUtc, Guid entropy)
        => $"INC-{nowUtc:yyyyMMdd}-{entropy:N}"[..20].ToUpperInvariant();

    public static string? Validate(
        string? title,
        string? category,
        string? severity,
        string? status)
    {
        if (string.IsNullOrWhiteSpace(title))
            return "Incident title is required.";
        if (title.Trim().Length > 180)
            return "Incident title cannot exceed 180 characters.";
        if (CanonicalCategory(category) == null)
            return $"Category must be one of: {string.Join(", ", Categories)}.";
        if (CanonicalSeverity(severity) == null)
            return $"Severity must be one of: {string.Join(", ", Severities)}.";
        if (CanonicalStatus(status) == null)
            return $"Status must be one of: {string.Join(", ", Statuses)}.";
        return null;
    }

    private static string? Canonical(string? value, IEnumerable<string> allowed)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        string trimmed = value.Trim();
        return allowed.FirstOrDefault(x =>
            string.Equals(x, trimmed, StringComparison.OrdinalIgnoreCase));
    }
}
