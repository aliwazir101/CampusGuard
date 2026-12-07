namespace CampusGuard.Core.Configuration;

/// <summary>
/// Recognition options consumed by Core/Infrastructure services (the
/// gallery). Bound from the same "RecognitionSettings" configuration
/// section the VisionWorker uses, so both layers stay in sync without a
/// project-reference from Infrastructure to the worker.
/// </summary>
public class RecognitionOptions
{
    public const string SectionName = "RecognitionSettings";

    /// <summary>
    /// Enrollment folder: canonical folders begin with a stable PersonId,
    /// for example "person-00000042 - Dr Naqeeb [VIP]". The readable
    /// name is decorative; recognition resolves identity by PersonId. Legacy
    /// name-only folders are migrated by the gallery when unambiguous.
    /// Relative paths resolve against the exe folder.
    /// </summary>
    public string EnrollPath { get; set; } = "Enroll";

    /// <summary>
    /// Cosine similarity threshold for a positive match. Calibrated
    /// live: genuine same-camera scores ~0.7+, hardest lookalikes peak
    /// near 0.35, so 0.50 is the default.
    /// </summary>
    public double MatchThreshold { get; set; } = 0.50;

    /// <summary>
    /// R1 second-best margin: a match is accepted only when the best
    /// similarity leads the best DIFFERENT enrolled person by at least
    /// this much. Protects against enrolled lookalikes both hovering near
    /// the threshold. 0 disables (legacy top-1 behavior).
    /// </summary>
    public double MatchMargin { get; set; } = 0.05;

    /// <summary>
    /// R1 review band: scores at or above this (but below the accept
    /// threshold, or refused by the margin) are flagged as review
    /// candidates for threshold tuning. Flag/log only - never a match.
    /// 0 disables.
    /// </summary>
    public double ReviewThreshold { get; set; } = 0.42;

    /// <summary>
    /// R2 enrollment screening: minimum cosine similarity at which a photo
    /// being enrolled counts as matching an EXISTING different person. Used
    /// by the dashboard upload handler (block/override) and by the gallery
    /// loader (fail-closed skip of conflicting new files + integrity
    /// audit). Same-photo genuine matches sit well above this; unrelated
    /// people sit well below. 0 disables all screening.
    /// </summary>
    public double EnrollmentScreeningThreshold { get; set; } = 0.55;

    /// <summary>
    /// R2: "Block" (default) refuses a conflicting enrollment unless an
    /// administrator overrides; "Warn" allows it but records the conflict
    /// in the audit trail and operational alerts.
    /// </summary>
    public string EnrollmentScreeningMode { get; set; } = "Block";

    /// <summary>
    /// R2.1: when true (default), Block mode refuses enrollment if the
    /// dashboard process cannot run face screening. Set false only when an
    /// audited availability-first workflow is explicitly required; the
    /// VisionWorker gallery remains a later backstop.
    /// </summary>
    public bool EnrollmentScreeningFailClosedWhenUnavailable { get; set; } = true;

    /// <summary>
    /// R2.1 enrollment hygiene: require exactly one detectable face in every
    /// uploaded enrollment photo. This prevents a bystander or group photo
    /// from becoming the enrolled template. Set false only for a controlled
    /// legacy workflow that intentionally uses the largest-face heuristic.
    /// </summary>
    public bool EnrollmentRequireSingleFace { get; set; } = true;

    /// <summary>
    /// REC-1 R2 camera templates (a face from a Camera Matches or Unknown
    /// Persons event added to a person). Minimum face size in pixels (the
    /// shorter side of the detected box, in the stored evidence image).
    /// </summary>
    public int CameraTemplateMinFacePx { get; set; } = 80;

    /// <summary>
    /// REC-1 R2: camera templates kept per person. At the cap a better one
    /// replaces the weakest camera template; photo templates are never
    /// replaced.
    /// </summary>
    public int CameraTemplateMaxPerPerson { get; set; } = 5;

    /// <summary>
    /// REC-1 R2: minimum sharpness (Laplacian variance of the aligned crop),
    /// the same measure and value as the Worker's MinAlignedSharpness.
    /// </summary>
    public double CameraTemplateMinSharpness { get; set; } = 25;

    /// <summary>REC-1 R2: minimum face detection score for a camera template.</summary>
    public double CameraTemplateMinDetectionScore { get; set; } = 0.80;

    /// <summary>
    /// REC-1 R2: the one similarity both camera-template checks use. A
    /// candidate that reaches it against a DIFFERENT person is blocked (no
    /// override); one that stays below it against the person's OWN templates
    /// needs a confirmation. It is the review threshold; a disabled review
    /// band (0) never disables these checks.
    /// </summary>
    public double CameraTemplateSimilarityThreshold =>
        ReviewThreshold > 0 ? ReviewThreshold : 0.42;
}
