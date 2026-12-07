using System.Globalization;
using CampusGuard.Core.Configuration;

namespace CampusGuard.Core.Application.Persons;

/// <summary>One of the five detector landmarks (image pixels; only ratios are used).</summary>
public readonly record struct TemplateLandmark(double X, double Y);

/// <summary>
/// What was measured on the one face found in a camera evidence image.
/// FaceSizePx is the shorter side of the detected box in the STORED image's
/// pixels (before any enlargement used only to help detection).
/// </summary>
public sealed record CameraTemplateMeasurement(
    int FaceSizePx,
    double DetectionScore,
    double Sharpness,
    IReadOnlyList<TemplateLandmark> Landmarks);

/// <summary>The gate values (RecognitionOptions.CameraTemplate*).</summary>
public sealed record CameraTemplateQualityLimits(
    int MinFacePx = 80,
    double MinSharpness = 25,
    double MinDetectionScore = 0.80)
{
    public static CameraTemplateQualityLimits From(RecognitionOptions options) => new(
        Math.Max(1, options.CameraTemplateMinFacePx),
        Math.Max(0, options.CameraTemplateMinSharpness),
        Math.Clamp(options.CameraTemplateMinDetectionScore, 0, 1));
}

/// <summary>One reason a candidate was refused, in words an administrator can act on.</summary>
public sealed record TemplateQualityIssue(string Code, string Message);

/// <summary>
/// Head pose read from the five landmarks. Roll is a real angle. Yaw and
/// pitch are RATIOS, not degrees: the nose's sideways offset from the middle
/// of the eyes divided by the eye distance (0 = frontal), and the nose's
/// position between the eye line (0) and the mouth line (1), about 0.5 on a
/// frontal face.
/// </summary>
public sealed record TemplatePose(double RollDegrees, double YawRatio, double PitchRatio);

public sealed record TemplateQualityResult(
    double Score,
    bool IsAcceptable,
    IReadOnlyList<TemplateQualityIssue> Issues,
    int FaceSizePx,
    double DetectionScore,
    double Sharpness,
    TemplatePose? Pose);

/// <summary>
/// REC-1 R2: the quality gate and score for a camera template. Pure maths on
/// numbers the screening service measured: no image, no model, no database.
///
/// The gate refuses a face that is too small, too blurred, weakly detected or
/// turned away. The score (0..100) only RANKS acceptable candidates so that,
/// at the per-person cap, a better template can replace the weakest one. The
/// pose limits and score weights are starting values, not calibrated against
/// the pilot cameras; the evaluation harness (R3) is where they get measured.
/// </summary>
public static class CameraTemplateQuality
{
    public const string FaceTooSmall = "FaceTooSmall";
    public const string Blurred = "Blurred";
    public const string LowDetectionScore = "LowDetectionScore";
    public const string LandmarksUnusable = "LandmarksUnusable";
    public const string HeadTilted = "HeadTilted";
    public const string TurnedSideways = "TurnedSideways";
    public const string LookingUpOrDown = "LookingUpOrDown";

    /// <summary>In-plane tilt of the eye line.</summary>
    public const double MaxRollDegrees = 20;

    /// <summary>Roughly a 30 degree head turn on an average face.</summary>
    public const double MaxYawRatio = 0.25;

    /// <summary>The frontal value of the pitch ratio (ArcFace reference points: 0.495).</summary>
    public const double FrontalPitchRatio = 0.50;

    public const double MaxPitchDeviation = 0.20;

    // Score references: a component is 1.0 at or above these.
    public const double FullMarksFacePx = 200;
    public const double FullMarksSharpness = 150;

    private const double SizeWeight = 0.30;
    private const double SharpnessWeight = 0.25;
    private const double DetectionWeight = 0.15;
    private const double PoseWeight = 0.30;

    public static TemplateQualityResult Assess(
        CameraTemplateMeasurement measurement, CameraTemplateQualityLimits limits)
    {
        ArgumentNullException.ThrowIfNull(measurement);
        ArgumentNullException.ThrowIfNull(limits);

        var issues = new List<TemplateQualityIssue>();
        int size = Math.Max(0, measurement.FaceSizePx);
        double detection = double.IsFinite(measurement.DetectionScore) ? measurement.DetectionScore : 0;
        double sharpness = double.IsFinite(measurement.Sharpness) ? Math.Max(0, measurement.Sharpness) : 0;

        if (size < limits.MinFacePx)
            issues.Add(new(FaceTooSmall, Text(
                $"the face is {size} px across; a camera template needs at least {limits.MinFacePx} px")));

        if (detection < limits.MinDetectionScore)
            issues.Add(new(LowDetectionScore, Text(
                $"the detection score is {detection:F2}; at least {limits.MinDetectionScore:F2} is needed")));

        if (sharpness < limits.MinSharpness)
            issues.Add(new(Blurred, Text(
                $"the face is blurred (sharpness {sharpness:F0}; at least {limits.MinSharpness:F0} is needed)")));

        TemplatePose? pose = EstimatePose(measurement.Landmarks);

        if (pose == null)
        {
            issues.Add(new(LandmarksUnusable,
                "the eyes, nose and mouth could not be located reliably"));
        }
        else
        {
            double roll = Math.Abs(pose.RollDegrees) / MaxRollDegrees;
            double yaw = Math.Abs(pose.YawRatio) / MaxYawRatio;
            double pitch = Math.Abs(pose.PitchRatio - FrontalPitchRatio) / MaxPitchDeviation;

            if (roll > 1)
                issues.Add(new(HeadTilted, Text(
                    $"the head is tilted {Math.Abs(pose.RollDegrees):F0} degrees; the limit is {MaxRollDegrees:F0}")));

            if (yaw > 1)
                issues.Add(new(TurnedSideways,
                    "the face is turned too far to the side; a frontal face is needed"));

            if (pitch > 1)
                issues.Add(new(LookingUpOrDown, pose.PitchRatio > FrontalPitchRatio
                    ? "the face is looking down too far; a frontal face is needed"
                    : "the face is looking up too far; a frontal face is needed"));
        }

        double score = Score(size, detection, sharpness, pose);

        return new TemplateQualityResult(
            Math.Round(score, 1, MidpointRounding.AwayFromZero),
            issues.Count == 0,
            issues,
            size,
            detection,
            sharpness,
            pose);
    }

    /// <summary>
    /// The ranking score alone (0..100, not rounded): size, sharpness,
    /// detection score and pose, with no gate and no message. REC-1 R4 uses
    /// it as the weight of a frame in track fusion, so a camera template and
    /// a fused frame are ranked by the same rule. A null pose scores 0 for
    /// the pose part.
    /// </summary>
    public static double Score(int faceSizePx, double detectionScore, double sharpness, TemplatePose? pose)
    {
        double size = Math.Max(0, faceSizePx);
        double detection = double.IsFinite(detectionScore) ? detectionScore : 0;
        double sharp = double.IsFinite(sharpness) ? Math.Max(0, sharpness) : 0;
        double poseScore = 0;

        if (pose != null)
        {
            double roll = Math.Abs(pose.RollDegrees) / MaxRollDegrees;
            double yaw = Math.Abs(pose.YawRatio) / MaxYawRatio;
            double pitch = Math.Abs(pose.PitchRatio - FrontalPitchRatio) / MaxPitchDeviation;
            poseScore = 1 - Math.Clamp(Math.Max(roll, Math.Max(yaw, pitch)), 0, 1);
        }

        return 100 * (
            SizeWeight * Math.Clamp(size / FullMarksFacePx, 0, 1) +
            SharpnessWeight * Math.Clamp(sharp / FullMarksSharpness, 0, 1) +
            DetectionWeight * Math.Clamp((detection - 0.5) / 0.5, 0, 1) +
            PoseWeight * poseScore);
    }

    /// <summary>
    /// Pose from the detector's five points (two eyes, nose, two mouth
    /// corners, in that order). Null when a point is missing or the geometry
    /// is not a face (eyes on top of each other, mouth not below the eyes).
    /// </summary>
    public static TemplatePose? EstimatePose(IReadOnlyList<TemplateLandmark>? landmarks)
    {
        if (landmarks == null || landmarks.Count != 5)
            return null;

        foreach (var point in landmarks)
        {
            if (!double.IsFinite(point.X) || !double.IsFinite(point.Y))
                return null;
        }

        // The image-left eye first, whichever order the detector used.
        var (eyeA, eyeB) = landmarks[0].X <= landmarks[1].X
            ? (landmarks[0], landmarks[1])
            : (landmarks[1], landmarks[0]);
        var nose = landmarks[2];
        double mouthX = (landmarks[3].X + landmarks[4].X) / 2;
        double mouthY = (landmarks[3].Y + landmarks[4].Y) / 2;

        double dx = eyeB.X - eyeA.X;
        double dy = eyeB.Y - eyeA.Y;
        double eyeDistance = Math.Sqrt(dx * dx + dy * dy);
        if (eyeDistance < 1e-6)
            return null;

        // Unit vectors along the eye line and from the eyes towards the mouth.
        double ux = dx / eyeDistance, uy = dy / eyeDistance;
        double nx = -uy, ny = ux;

        double midX = (eyeA.X + eyeB.X) / 2;
        double midY = (eyeA.Y + eyeB.Y) / 2;

        double mouthDown = (mouthX - midX) * nx + (mouthY - midY) * ny;
        if (mouthDown < eyeDistance * 0.05)
            return null;

        double noseAlong = (nose.X - midX) * ux + (nose.Y - midY) * uy;
        double noseDown = (nose.X - midX) * nx + (nose.Y - midY) * ny;

        return new TemplatePose(
            Math.Atan2(dy, dx) * 180 / Math.PI,
            noseAlong / eyeDistance,
            noseDown / mouthDown);
    }

    private static string Text(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
