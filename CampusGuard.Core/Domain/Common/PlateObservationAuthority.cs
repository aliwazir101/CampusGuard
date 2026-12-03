namespace CampusGuard.Core.Domain.Common;

/// <summary>PlateEvents is an observation ledger, never an access credential.
/// A missing/unknown producer marker cannot establish historical authority.
/// Formal access remains in AccessLogs and its existing authorization path.</summary>
public static class PlateObservationAuthority
{
    public const string PassiveAnpr = "PassiveAnpr";
    public const string Observed = "Observed";
    public static string Status(string? source) => source == PassiveAnpr
        ? "Passive plate observation — no access authority"
        : "Legacy/unidentified plate record — access authority unverified";
    public static string Display(string decision, string? source) =>
        $"Stored decision: {decision} · {Status(source)}";
}
