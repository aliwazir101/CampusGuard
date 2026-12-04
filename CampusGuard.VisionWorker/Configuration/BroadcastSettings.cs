namespace CampusGuard.VisionWorker.Configuration;

public class BroadcastSettings
{
    /// <summary>Configuration section name in appsettings.json.</summary>
    public const string SectionName = "BroadcastSettings";

    /// <summary>
    /// SignalR hub URL on the dashboard (CampusGuard.Web) that live
    /// events are pushed to. The default matches the Web app's standard
    /// local port so existing single-machine setups keep working with
    /// no config change; point it at the dashboard machine when the
    /// worker runs elsewhere.
    /// </summary>
    public string EventHubUrl { get; set; } = "http://localhost:5142/eventHub";

    /// <summary>
    /// Shared secret the hub requires on every connection (Issue #2:
    /// the hub is fail-closed against anonymous clients). Must equal
    /// the Web app's EventHub:SharedKey. Empty = live push disabled;
    /// events persist and the dashboard's polling is unaffected.
    /// Never logged.
    /// </summary>
    public string? EventHubKey { get; set; }

    /// <summary>
    /// OPS-2 (D2): the key-ring-protected hub key file the Web creates on its
    /// first start (secrets\hubkey\&lt;config&gt;.hubkey.dp under the runtime root).
    /// Used when <see cref="EventHubKey"/> is empty, as under the Windows
    /// service. A missing file is retried every 30 seconds.
    /// </summary>
    public string? EventHubKeyFile { get; set; }
}
