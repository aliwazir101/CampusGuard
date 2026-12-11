using CampusGuard.Core.Application.SystemHealth;

namespace CampusGuard.Core.Application.Dashboard;

/// <summary>
/// UI-4b: the one reading of "is recognition working" that the Overview's
/// recognition card and the Live footer both show, so the two can never
/// disagree. The Worker's heartbeat comes first; while it reports, the
/// recognition gallery's own state decides. When the Worker reports but
/// recognition has not said anything, the state is "State not known", in the
/// warning tone: never "Running".
/// <para>
/// The top bar's status (<see cref="MonitoringStatusPolicy"/>) reads this state
/// too (UI P1): its words for the Worker and for recognition are <see cref="TopBar"/>,
/// its camera part is the shared camera state (<see cref="CameraTiles"/>). A test
/// checks that the three agree in the states running, not known and down.
/// </para>
/// </summary>
/// <param name="Value">The card's value ("Running", "State not known", "Not running" ...).</param>
/// <param name="Line">The card's line under the value: what it means, or what to do.</param>
/// <param name="Level">The tone.</param>
public sealed record RecognitionState(string Value, string Line, HealthLevel Level)
{
    /// <summary>The Live footer's words: the same value in lower case ("running", "state not known").</summary>
    public string FooterWords => Value.ToLowerInvariant();

    /// <summary>
    /// UI P1: the top bar's words for this state ("Cameras are not being watched", "No people
    /// enrolled yet" ...). Null when recognition runs with nothing to say: then the cameras speak.
    /// </summary>
    public string? TopBar { get; init; }

    /// <param name="worker">The Vision Worker's heartbeat (<see cref="SystemHealthPolicy.EvaluateService"/>).</param>
    /// <param name="recognition">The recognition gallery's state; null when the Worker never published it.</param>
    public static RecognitionState Of(HealthVerdict worker, HealthVerdict? recognition)
    {
        switch (worker.Level)
        {
            case HealthLevel.Critical:
                return new("Not running",
                    "The Vision Worker stopped reporting. Faces and plates are not being read.", HealthLevel.Critical)
                    { TopBar = "Cameras are not being watched" };
            case HealthLevel.Warning:
                return new("Slow to report", "The Vision Worker's last report is late.", HealthLevel.Warning)
                    { TopBar = "Camera reports are late" };
            case HealthLevel.Unknown:
                return new("No report yet", "The Vision Worker has not reported to this database.", HealthLevel.Unknown)
                    { TopBar = "Status not known" };
        }

        // The Worker reports, but recognition has not said whether it is ready. The top bar
        // says "Recognition state not known"; no page may say "running" beside it.
        if (recognition == null)
            return new("State not known",
                "The Vision Worker is reporting, but recognition has not reported its state. Open System health.",
                HealthLevel.Warning) { TopBar = "Recognition state not known" };

        return recognition.Label switch
        {
            "Ready" => new("Running", "Faces and plates are being read.", HealthLevel.Healthy),
            "Healthy empty" => new("Running", "Nobody is enrolled yet, so nobody can be recognised.", HealthLevel.Warning)
                { TopBar = "No people enrolled yet" },
            "Disabled" => new("Running", "Face recognition is turned off in the Worker's settings.", HealthLevel.Warning)
                { TopBar = "Face recognition turned off" },
            "Incomplete / review" => new("Running", "Some enrolled photos could not be loaded. Open System health.", HealthLevel.Warning)
                { TopBar = "Some face photos not loaded" },
            "Restart required" => new("Needs a restart",
                "Recognition is waiting for the Vision Worker to be restarted.", HealthLevel.Critical)
                { TopBar = "Recognition needs a restart" },
            _ => new("Running", "Recognition is not ready. Open System health.",
                recognition.Level == HealthLevel.Healthy ? HealthLevel.Warning : recognition.Level)
                { TopBar = "Recognition not ready" }
        };
    }
}
