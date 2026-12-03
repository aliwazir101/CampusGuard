using System.Text.RegularExpressions;

namespace CampusGuard.Infrastructure.AI.Anpr;

/// <summary>
/// R1: chooses between the two OCR paths (direct perspective read vs
/// line-split read) by CONFIDENCE plus a Pakistani plate-format bonus,
/// replacing the old "line-split always wins when non-empty" rule that let
/// a garbage band read override a good direct read.
///
/// Normalized text is A-Z0-9 (the CRNN charset strips dashes/spaces).
/// Format families (normalized): 2-4 letters followed by 1-4 digits
/// (LEB5700, ABC123, LEA071234 collapses to letters+digits too), with an
/// optional single trailing letter (some series suffixes). Matching a
/// family earns a bonus; a plausible letters+digits shape earns a smaller
/// one. The bonus breaks near-ties toward plate-shaped text without ever
/// overriding a decisively more confident read.
/// </summary>
public static class PlateTextArbiter
{
    private static readonly Regex FullFamily = new(
        "^[A-Z]{2,4}[0-9]{1,4}[A-Z]?$", RegexOptions.Compiled);

    private static readonly Regex LooseShape = new(
        "^[A-Z]{1,5}[0-9]{1,5}$", RegexOptions.Compiled);

    private const double FullFamilyBonus = 0.15;
    private const double LooseShapeBonus = 0.05;
    // With equal adjusted scores prefer the two-line read: two-line
    // Pakistani plates are the reason the splitter exists.
    private const double TieBreakEpsilon = 0.01;

    public readonly record struct Choice(string Text, double Confidence, string Source);

    public static double FormatBonus(string normalizedText)
    {
        if (string.IsNullOrEmpty(normalizedText))
            return 0;
        if (FullFamily.IsMatch(normalizedText))
            return FullFamilyBonus;
        if (LooseShape.IsMatch(normalizedText))
            return LooseShapeBonus;
        return 0;
    }

    public static Choice Choose(
        string directText,
        double directConfidence,
        IReadOnlyList<string> lines,
        IReadOnlyList<double>? lineConfidences)
    {
        string direct = (directText ?? "").Trim();
        string joined = lines is { Count: > 0 } ? string.Concat(lines) : "";

        // The confidence of a multi-line read is its weakest line.
        double linesConf = 0;
        if (lines is { Count: > 0 })
        {
            linesConf = 1;
            for (int i = 0; i < lines.Count; i++)
            {
                double c = lineConfidences != null && i < lineConfidences.Count
                    ? lineConfidences[i]
                    : 0;
                if (c < linesConf) linesConf = c;
            }
        }

        bool hasDirect = direct.Length > 0;
        bool hasLines = joined.Length > 0;

        if (!hasDirect && !hasLines)
            return new Choice("", 0, "none");
        if (!hasLines)
            return new Choice(direct, directConfidence, "direct");
        if (!hasDirect)
            return new Choice(joined, linesConf, "lines");

        double directScore = directConfidence + FormatBonus(direct);
        double linesScore = linesConf + FormatBonus(joined);

        // Two-line reads win ties; otherwise the higher adjusted score.
        return linesScore >= directScore - TieBreakEpsilon
            ? new Choice(joined, linesConf, "lines")
            : new Choice(direct, directConfidence, "direct");
    }
}
