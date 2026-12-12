using CampusGuard.Core.Application.Search;

namespace CampusGuard.Web.Navigation;

/// <summary>
/// UI-PLAN P4 (5.9): the top bar's search. The hint names what is searched,
/// a result opens a page the account's role may open, and a search that
/// fails says so instead of looking empty.
/// </summary>
public static class ShellSearch
{
    public const string Placeholder = "Search people, plates, cameras or cards";
    public const string FailedLine = "The search did not work. Try again in a moment.";

    /// <summary>The small word in front of a result, in the hint's words.</summary>
    public static string KindLabel(string? kind) => kind switch
    {
        "Person" => "Person",
        "Vehicle" => "Plate",
        "Camera" => "Camera",
        "Credential" => "Card",
        _ => kind ?? ""
    };

    /// <summary>
    /// Where a result goes for this role: its own page when the role may open it;
    /// a camera result opens Live for an account that may not open Cameras &amp; devices;
    /// anything else the account's first page.
    /// </summary>
    public static string Target(SearchHit hit, string? role)
    {
        if (NavigationModel.CanOpen(hit.Url, role))
            return hit.Url;

        return hit.Kind == "Camera" ? NavigationModel.LiveRoute : NavigationModel.LandingRoute(role);
    }
}

/// <summary>UI-PLAN P4 (5.9): the clock's zone is the server's, not a fixed "PKT".</summary>
public static class ShellClock
{
    /// <summary>"PKT" for Pakistan, "UTC" for UTC, otherwise the offset ("UTC+4", "UTC+5:30").</summary>
    public static string Zone(TimeZoneInfo zone, DateTime utcNow)
    {
        if (zone.Id is "Pakistan Standard Time" or "Asia/Karachi")
            return "PKT";

        var offset = zone.GetUtcOffset(DateTime.SpecifyKind(utcNow, DateTimeKind.Utc));
        if (offset == TimeSpan.Zero)
            return "UTC";

        string sign = offset < TimeSpan.Zero ? "-" : "+";
        var size = offset.Duration();
        return size.Minutes == 0
            ? $"UTC{sign}{size.Hours}"
            : $"UTC{sign}{size.Hours}:{size.Minutes:00}";
    }
}
