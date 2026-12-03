using OpenCvSharp;

namespace CampusGuard.Infrastructure.AI.Anpr;

/// <summary>
/// Splits a plate crop into text lines before OCR. Many Pakistani plates
/// are TWO-LINE (letters/series on top, number below - e.g. LEB-06 over
/// 5700) and CRNN reads a single line, so the crop is binarized (Otsu),
/// a horizontal ink profile finds text bands, and up to two lines are
/// OCR'd separately.
///
/// R1 changes: line bands are chosen as the two LARGEST bands (then
/// re-ordered top-to-bottom) instead of the top two by position, so a tall
/// province header (PUNJAB / SINDH / ICT) can no longer displace the real
/// second line; when the first Otsu pass finds no usable band on a
/// low-contrast embossed plate, one CLAHE-enhanced retry runs; and every
/// line carries its OCR sequence confidence for downstream arbitration.
/// </summary>
public sealed class PlateLineSplitter
{
    private readonly CrnnPlateReader _reader;

    public PlateLineSplitter(CrnnPlateReader reader)
    {
        _reader = reader;
    }

    /// <summary>Legacy shape: texts only (non-empty), in top-to-bottom order.</summary>
    public List<string> ReadLines(Mat plateBgr) =>
        ReadLinesWithConfidence(plateBgr).Select(l => l.Text).ToList();

    public List<(string Text, double Confidence)> ReadLinesWithConfidence(Mat plateBgr)
    {
        var results = new List<(string, double)>();

        if (plateBgr.Empty() || plateBgr.Width < 8 || plateBgr.Height < 8)
            return results;

        int height = Math.Max(8, (int)(300.0 * plateBgr.Height / plateBgr.Width));

        using var color = new Mat();
        Cv2.Resize(plateBgr, color, new Size(300, height));

        using var gray = new Mat();
        Cv2.CvtColor(color, gray, ColorConversionCodes.BGR2GRAY);

        var lines = BandsFor(gray, height);

        if (lines.Count == 0)
        {
            // R1: low-contrast embossed fallback - one CLAHE retry.
            using var clahe = Cv2.CreateCLAHE(2.0, new Size(8, 8));
            using var enhanced = new Mat();
            clahe.Apply(gray, enhanced);
            lines = BandsFor(enhanced, height);
        }

        foreach (var (a, b) in lines)
        {
            int pad = Math.Max(2, (b - a) / 8);
            int top = Math.Max(a - pad, 0);
            int bottom = Math.Min(b + pad, height);

            using var crop = new Mat(color, new Rect(0, top, color.Width, bottom - top));

            var (text, confidence) = _reader.ReadFullImageWithConfidence(crop);

            if (text.Length > 0)
                results.Add((text, confidence));
        }

        return results;
    }

    private static List<(int Start, int End)> BandsFor(Mat gray, int height)
    {
        using var binary = new Mat();
        Cv2.Threshold(gray, binary, 0, 255, ThresholdTypes.BinaryInv | ThresholdTypes.Otsu);

        // Horizontal ink profile: white pixels per row.
        var rows = new double[height];
        double maxRow = 0;

        using (var reduced = new Mat())
        {
            Cv2.Reduce(binary, reduced, ReduceDimension.Column, ReduceTypes.Sum, MatType.CV_32S);

            for (int i = 0; i < height; i++)
            {
                rows[i] = reduced.At<int>(i, 0) / 255.0;

                if (rows[i] > maxRow)
                    maxRow = rows[i];
            }
        }

        return SelectLineBands(ComputeBands(rows, maxRow, height), height);
    }

    /// <summary>Contiguous row bands whose ink exceeds the profile threshold.</summary>
    public static List<(int Start, int End)> ComputeBands(double[] rows, double maxRow, int height)
    {
        double threshold = Math.Max(maxRow * 0.15, 3.0);

        var bands = new List<(int Start, int End)>();
        int? start = null;

        for (int i = 0; i < height; i++)
        {
            if (rows[i] > threshold && start == null)
            {
                start = i;
            }
            else if (rows[i] <= threshold && start != null)
            {
                bands.Add((start.Value, i));
                start = null;
            }
        }

        if (start != null)
            bands.Add((start.Value, height));

        return bands;
    }

    /// <summary>
    /// R1: keep bands tall enough to be text lines, choose the two LARGEST
    /// (a tall header can no longer displace the real second line), then
    /// return them in top-to-bottom order for correct concatenation.
    /// </summary>
    public static List<(int Start, int End)> SelectLineBands(
        List<(int Start, int End)> bands, int height)
    {
        return bands
            .Where(b => (b.End - b.Start) >= 0.22 * height)
            .OrderByDescending(b => b.End - b.Start)
            .Take(2)
            .OrderBy(b => b.Start)
            .ToList();
    }
}
