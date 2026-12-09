namespace CampusGuard.Tests;

/// <summary>
/// The words the older global stylesheets match inside class names (by
/// substring, with <c>!important</c>): "active" turns green, "critical" red,
/// "card" and "panel" get a ground and a border, and so on. A class of the
/// UI-1 shell, of a shared component (<c>uic-</c>) or of a UI-2 page
/// (<c>act-</c>) that contains one of them would be repainted, so the guard
/// tests of UI-1 and UI-2 share this one list.
/// </summary>
internal static class UiClassNameRules
{
    public static readonly string[] RepaintedWords =
    [
        "active", "success", "online", "operational", "danger", "critical", "denied",
        "blacklist", "warning", "review", "amber", "info", "normal", "vip", "purple",
        "sidebar", "nav", "brand", "top", "header", "breadcrumb", "search", "profile",
        "panel", "layout", "main", "section", "title", "name", "meta", "caption",
        "summary", "stat", "metric", "kpi", "primary", "secondary", "outline", "filter",
        "person", "identity", "helper", "eyebrow", "description", "subject", "spinner",
        "-badge", "-pill", "-chip", "-card", "-table", "-modal", "-drawer", "-backdrop",
        "-popover", "-empty", "-loading"
    ];
}
