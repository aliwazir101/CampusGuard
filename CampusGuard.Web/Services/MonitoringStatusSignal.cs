namespace CampusGuard.Web.Services;

/// <summary>
/// UI P1 (UI-PLAN 5.3): tells this circuit's top bar to read its status again at once,
/// after a camera was added, changed, turned off or on, or removed. Without it the pill
/// waited for its 30-second tick and could say "No cameras yet" beside a new camera.
/// One per circuit (scoped), like <see cref="OpenAlertCounter"/>.
/// </summary>
public sealed class MonitoringStatusSignal
{
    public event Action? Changed;

    public void Notify() => Changed?.Invoke();
}
