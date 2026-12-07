using System.Globalization;
using Microsoft.Extensions.Configuration;

namespace CampusGuard.Infrastructure.AI;

/// <summary>
/// OPS-2 (D19): the one face-detection score threshold. YuNet keeps only faces
/// scored at or above it, and the Worker's quality gate and enrollment capture
/// use the same value. Read from RecognitionSettings:MinDetectionScore; absent
/// = 0.8, the value YuNet had hard-coded before OPS-2, so detection is
/// unchanged. Outside [0.5, 0.99] or not a number: a warning, then 0.8.
/// </summary>
public sealed record FaceDetectionThreshold(double Value, string? Warning)
{
    public const double Default = 0.8;
    public const double Minimum = 0.5;
    public const double Maximum = 0.99;
    public const string SettingKey = "RecognitionSettings:MinDetectionScore";

    public static FaceDetectionThreshold From(double configured) =>
        double.IsFinite(configured) && configured >= Minimum && configured <= Maximum
            ? new FaceDetectionThreshold(configured, null)
            : new FaceDetectionThreshold(Default,
                $"{SettingKey}={configured.ToString(CultureInfo.InvariantCulture)} is outside {Minimum.ToString(CultureInfo.InvariantCulture)} to " +
                $"{Maximum.ToString(CultureInfo.InvariantCulture)}; the face detector and the quality gate use {Default.ToString(CultureInfo.InvariantCulture)}.");

    public static FaceDetectionThreshold FromConfiguration(IConfiguration configuration)
    {
        string? text = configuration[SettingKey];
        if (string.IsNullOrWhiteSpace(text))
            return new FaceDetectionThreshold(Default, null);
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
            ? From(value)
            : new FaceDetectionThreshold(Default,
                $"{SettingKey}='{text}' is not a number; the face detector and the quality gate use {Default.ToString(CultureInfo.InvariantCulture)}.");
    }
}
