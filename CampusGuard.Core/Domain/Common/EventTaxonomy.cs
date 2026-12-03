namespace CampusGuard.Core.Domain.Common;

/// <summary>
/// Controlled vocabulary for the three-stream event architecture:
/// ACCESS EVENTS (formal entry/exit transactions), CAMERA OBSERVATIONS
/// (things a camera saw) and SECURITY ALERTS. Core principle:
/// "Every Entry/Exit event may have a camera observation, but every
/// camera observation is not an Entry/Exit event."
/// String constants (not enums) to match the project's existing
/// Decision/Category/Direction conventions and TEXT storage.
/// </summary>
public static class EventClassification
{
    /// <summary>Formal entry/exit transaction from a controlled source.</summary>
    public const string Access = "Access";

    /// <summary>Something a camera saw; never changes campus presence.</summary>
    public const string Observation = "Observation";
}

/// <summary>
/// P7b official-data integrity vocabulary. Simulated/test events keep
/// their value for demos and troubleshooting but must NEVER be mistaken
/// for real traffic: everything that renders a simulated row uses THIS
/// label (single source, unit-tested) so a test record can never look
/// identical to a real access record.
/// </summary>
public static class DataIntegrity
{
    /// <summary>Badge text for simulated/test rows wherever they render.</summary>
    public const string TestLabel = "TEST";

    /// <summary>TEST for simulated rows, null for real ones.</summary>
    public static string? Label(bool isSimulated) => isSimulated ? TestLabel : null;
}

public static class VerificationLevel
{
    /// <summary>Confirmed by a formal credential or controlled access device.</summary>
    public const string Verified = "Verified";

    /// <summary>Multiple sources confirmed one event (e.g. RFID + face).</summary>
    public const string Correlated = "Correlated";

    /// <summary>AI movement analysis estimated it (gate crossing analytics).</summary>
    public const string Inferred = "Inferred";

    /// <summary>Observation only - no valid access transaction behind it.</summary>
    public const string Unverified = "Unverified";
}

/// <summary>
/// The camera's OPERATIONAL role in the security architecture. This is
/// deliberately separate from CameraDevice.Purpose ("Face"/"Plate"/"Both"),
/// which selects the AI pipelines that run; OperationalPurpose decides how
/// the resulting face events are CLASSIFIED.
/// </summary>
/// <summary>
/// THE single correlation constant (spec: "Do not hard-code the
/// correlation window in multiple files"). A reader transaction and a
/// face observation at the SAME access point, for the SAME person, in a
/// compatible direction, within this many seconds of each other are one
/// correlated event.
/// </summary>
public static class CorrelationDefaults
{
    public const int WindowSeconds = 8;
    public const int ExpirySweepSeconds = 2;
    public const int ControllerCommandTimeoutSeconds = 5;
}

public static class CameraOperationalPurpose
{
    public const string Observation = "Observation";
    public const string FaceMonitoring = "FaceMonitoring";
    public const string AccessVerification = "AccessVerification";
    public const string AiEntryExit = "AiEntryExit";
    public const string FaceAccess = "FaceAccess";
    public const string RestrictedArea = "RestrictedArea";
    public const string Anpr = "Anpr";

    public static readonly string[] All =
    {
        Observation, FaceMonitoring, AccessVerification,
        AiEntryExit, FaceAccess, RestrictedArea, Anpr
    };

    public static bool IsValid(string? value) =>
        !string.IsNullOrWhiteSpace(value) &&
        All.Contains(value, StringComparer.Ordinal);
}

/// <summary>Durable observation category: never an authoritative identity or an Unknown person.</summary>
public static class IdentityReview
{
    public const string CoverageIncomplete = "CoverageIncomplete";
    public const string Label = "Identity unverified";
    public const string Reason = "Gallery coverage incomplete";
    public static bool IsCoverageReview(string? category) =>
        string.Equals(category, CoverageIncomplete, StringComparison.OrdinalIgnoreCase);
}
