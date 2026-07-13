using OpenCvSharp;

namespace CampusGuard.Infrastructure.AI.Anpr;

/// <summary>
/// Splits a plate crop into text lines before OCR. Many Pakistani plates
/// are TWO-LINE (letters/series on top, number below - e.g. LEB-06 over
/// 5700) and CRNN reads a single line, so the crop is binarized (Otsu),
/// a horizontal ink profile finds text bands, small header/footer rows
/// (PUNJAB, SINDH, city names) are dropped by a height filter, and up to
/// two dominant bands are OCR'd separately. Port of the validated Python
/// harness; known-weak on low-contrast embossed plates - iterated in the
/// next milestone against real gate photos.
/// </summary>
public sealed class PlateLineSplitter
{
    private readonly CrnnPlateReader _reader;

    public PlateLineSplitter(CrnnPlateReader reader)
    {
        _reader = reader;
    }

    public List<string> ReadLines(Mat plateBgr)
    {
        var results = new List<string>();

        if (plateBgr.Empty() || plateBgr.Width < 8 || plateBgr.Height < 8)
            return results;

        int height = Math.Max(8, (int)(300.0 * plateBgr.Height / plateBgr.Width));

        using var color = new Mat();
        Cv2.Resize(plateBgr, color, new Size(300, height));

        using var gray = new Mat();
        Cv2.CvtColor(color, gray, ColorConversionCodes.BGR2GRAY);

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

        double threshold = Math.Max(maxRow * 0.15, 3.0);

        // Contiguous bands above the threshold.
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

        // Drop small header/footer text rows; keep up to two dominant lines.
        var lines = bands
            .Where(b => (b.End - b.Start) >= 0.22 * height)
            .OrderBy(b => b.Start)
            .Take(2)
            .ToList();

        foreach (var (a, b) in lines)
        {
            int pad = Math.Max(2, (b - a) / 8);
            int top = Math.Max(a - pad, 0);
            int bottom = Math.Min(b + pad, height);

            using var crop = new Mat(color, new Rect(0, top, color.Width, bottom - top));

            string text = _reader.ReadFullImage(crop);

            if (text.Length > 0)
                results.Add(text);
        }

        return results;
    }
}
