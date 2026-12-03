using OpenCvSharp;

namespace CampusGuard.Infrastructure.AI.Anpr;

/// <summary>
/// U19.2: conservative visual disambiguation for a systematic O/Q OCR error.
/// Temporal consensus can suppress random text noise, but it cannot correct a
/// character that the CRNN reads the same wrong way on every frame. This
/// helper revisits the consensus plate at higher resolution and only changes
/// an O in the alphabetic prefix to Q when the segmented glyph contains the
/// characteristic lower-right Q tail. No dictionary, global O-to-Q rewrite or
/// registration record is required; inconclusive crops remain unchanged.
/// </summary>
public static class PlateGlyphDisambiguator
{
    private const int WarpWidth = 480;
    private const int WarpHeight = 160;

    private static readonly Point2f[] TargetVertices =
    {
        new(0, WarpHeight - 1),
        new(0, 0),
        new(WarpWidth - 1, 0),
        new(WarpWidth - 1, WarpHeight - 1)
    };

    public static PlateGlyphResolution Resolve(
        Mat frame,
        PlateResult plate,
        string? consensusText)
    {
        PlateGlyphInspection inspection = Inspect(frame, plate, consensusText);
        if (!inspection.HasCandidateGlyphs)
            return PlateGlyphResolution.Unchanged(inspection.RawPlate, inspection.Reason);

        char[] resolved = inspection.RawPlate.ToCharArray();
        var changes = new List<GlyphChange>();

        foreach (PlateGlyphObservation observation in inspection.Observations)
        {
            if (!observation.EvidenceAvailable || !observation.Analysis.LooksLikeQ)
                continue;

            resolved[observation.CharacterIndex] = 'Q';
            changes.Add(new GlyphChange(
                observation.CharacterIndex,
                'O',
                'Q',
                observation.Analysis.Score));
        }

        if (changes.Count == 0)
            return PlateGlyphResolution.Unchanged(inspection.RawPlate, "no-conclusive-q-tail");

        return PlateGlyphResolution.Resolved(
            inspection.RawPlate,
            new string(resolved),
            changes,
            "perspective-glyph-q-tail");
    }

    /// <summary>
    /// U19.4: inspect every OCR O in the alphabetic prefix and return the
    /// per-frame O/Q shape evidence without making a final character change.
    /// The VisionWorker aggregates these observations across multiple
    /// consensus cycles before it is allowed to resolve O to Q. Unavailable
    /// segmentation remains explicit and therefore cannot become a false
    /// positive Q vote.
    /// </summary>
    public static PlateGlyphInspection Inspect(
        Mat frame,
        PlateResult plate,
        string? consensusText)
    {
        string raw = Normalize(consensusText);
        if (raw.Length == 0)
            return PlateGlyphInspection.Unavailable(raw, "empty-normalized-read");

        int prefixLength = raw.TakeWhile(char.IsLetter).Count();
        int[] oIndices = Enumerable.Range(0, prefixLength)
            .Where(index => raw[index] == 'O')
            .ToArray();

        if (oIndices.Length == 0)
            return PlateGlyphInspection.NoCandidates(raw, "no-o-in-alphabetic-prefix");

        if (plate.Corners is not { Count: 4 })
            return PlateGlyphInspection.Unavailable(raw, "plate-corners-unavailable", oIndices);

        try
        {
            using var transform = Cv2.GetPerspectiveTransform(
                plate.Corners.ToArray(),
                TargetVertices);
            using var warped = new Mat();
            Cv2.WarpPerspective(
                frame,
                warped,
                transform,
                new Size(WarpWidth, WarpHeight));

            if (warped.Empty())
                return PlateGlyphInspection.Unavailable(raw, "empty-perspective-warp", oIndices);

            using var gray = new Mat();
            Cv2.CvtColor(warped, gray, ColorConversionCodes.BGR2GRAY);

            using var clahe = Cv2.CreateCLAHE(2.0, new Size(8, 8));
            using var enhanced = new Mat();
            clahe.Apply(gray, enhanced);

            CharacterRun? bestRun = null;

            using (var darkText = new Mat())
            {
                Cv2.Threshold(
                    enhanced,
                    darkText,
                    0,
                    255,
                    ThresholdTypes.BinaryInv | ThresholdTypes.Otsu);
                bestRun = FindBestCharacterRun(darkText, prefixLength);
            }

            using (var lightText = new Mat())
            {
                Cv2.Threshold(
                    enhanced,
                    lightText,
                    0,
                    255,
                    ThresholdTypes.Binary | ThresholdTypes.Otsu);
                CharacterRun? alternative = FindBestCharacterRun(lightText, prefixLength);
                if (alternative != null &&
                    (bestRun == null || alternative.Score > bestRun.Score))
                {
                    bestRun?.Binary.Dispose();
                    bestRun = alternative;
                }
                else
                {
                    alternative?.Binary.Dispose();
                }
            }

            if (bestRun == null || bestRun.Rectangles.Count < prefixLength)
                return PlateGlyphInspection.Unavailable(
                    raw,
                    "main-character-run-unavailable",
                    oIndices);

            using (bestRun.Binary)
            {
                var observations = new List<PlateGlyphObservation>();

                foreach (int index in oIndices)
                {
                    Rect rect = Clamp(bestRun.Rectangles[index], bestRun.Binary.Size());
                    if (rect.Width < 4 || rect.Height < 8)
                    {
                        observations.Add(PlateGlyphObservation.Unavailable(
                            index,
                            "segmented-glyph-too-small"));
                        continue;
                    }

                    using var glyph = new Mat(bestRun.Binary, rect);
                    byte[,] mask = ToForegroundMask(glyph);
                    QTailAnalysis analysis = AnalyzeQTail(mask);
                    observations.Add(PlateGlyphObservation.Available(index, analysis));
                }

                return new PlateGlyphInspection(
                    raw,
                    observations,
                    true,
                    "perspective-glyph-inspection");
            }
        }
        catch (Exception ex)
        {
            return PlateGlyphInspection.Unavailable(
                raw,
                $"visual-disambiguation-failed:{ex.GetType().Name}",
                oIndices);
        }
    }

    /// <summary>
    /// Pure mask analysis, public so the fail-closed shape rule is directly
    /// regression-tested without loading camera hardware or ONNX models.
    /// Foreground pixels are non-zero. The Q tail is detected by three
    /// independent signals: an enclosed bowl, a lower-hole centroid shift to
    /// the left, and extra foreground ink inside the lower-middle bowl.
    /// </summary>
    public static QTailAnalysis AnalyzeQTail(byte[,] sourceMask)
    {
        if (sourceMask == null)
            return QTailAnalysis.NotQ("null-mask");

        int sourceHeight = sourceMask.GetLength(0);
        int sourceWidth = sourceMask.GetLength(1);
        if (sourceHeight < 8 || sourceWidth < 4)
            return QTailAnalysis.NotQ("mask-too-small");

        if (!TryForegroundBounds(sourceMask, out int left, out int top, out int right, out int bottom))
            return QTailAnalysis.NotQ("empty-mask");

        int width = right - left + 1;
        int height = bottom - top + 1;
        if (width < 4 || height < 8)
            return QTailAnalysis.NotQ("glyph-too-small");

        var mask = new byte[height, width];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
                mask[y, x] = sourceMask[top + y, left + x] == 0 ? (byte)0 : (byte)1;
        }

        List<(int X, int Y)>? hole = LargestEnclosedBackground(mask);
        if (hole == null || hole.Count < Math.Max(8, (width * height) / 20))
            return QTailAnalysis.NotQ("enclosed-bowl-unavailable");

        int holeTop = hole.Min(p => p.Y);
        int holeBottom = hole.Max(p => p.Y);
        int holeSpan = holeBottom - holeTop + 1;
        if (holeSpan < height * 0.45)
            return QTailAnalysis.NotQ("bowl-too-short");

        int middleStart = holeTop + (int)Math.Floor(holeSpan * 0.30);
        int middleEnd = holeTop + (int)Math.Ceiling(holeSpan * 0.65);
        int bottomStart = holeTop + (int)Math.Floor(holeSpan * 0.78);

        RegionStats middle = Region(hole, middleStart, middleEnd);
        RegionStats lower = Region(hole, bottomStart, holeBottom);
        if (middle.PixelCount == 0 || lower.PixelCount == 0 || middle.AverageRowWidth <= 0)
            return QTailAnalysis.NotQ("bowl-regions-unavailable");

        double centroidShift = (middle.MeanX - lower.MeanX) / width;
        double narrowing = 1.0 - (lower.AverageRowWidth / middle.AverageRowWidth);
        double tailDensity = ForegroundDensity(
            mask,
            xStartFraction: 0.35,
            xEndFraction: 0.72,
            yStartFraction: 0.55,
            yEndFraction: 0.88);

        bool looksLikeQ =
            centroidShift >= 0.025 &&
            narrowing >= 0.15 &&
            tailDensity >= 0.12;

        double score = Math.Clamp(
            (centroidShift * 2.5) +
            (Math.Max(0, narrowing) * 0.25) +
            (tailDensity * 0.75),
            0,
            1);

        return new QTailAnalysis(
            looksLikeQ,
            score,
            centroidShift,
            narrowing,
            tailDensity,
            looksLikeQ ? "q-tail-confirmed" : "q-tail-threshold-not-met");
    }

    private static CharacterRun? FindBestCharacterRun(Mat thresholded, int prefixLength)
    {
        using var binary = thresholded.Clone();
        int margin = 2;
        Cv2.Rectangle(binary, new Rect(0, 0, binary.Width, margin), new Scalar(0), -1);
        Cv2.Rectangle(binary, new Rect(0, binary.Height - margin, binary.Width, margin), new Scalar(0), -1);
        Cv2.Rectangle(binary, new Rect(0, 0, margin, binary.Height), new Scalar(0), -1);
        Cv2.Rectangle(binary, new Rect(binary.Width - margin, 0, margin, binary.Height), new Scalar(0), -1);

        Cv2.FindContours(
            binary,
            out Point[][] contours,
            out HierarchyIndex[] hierarchy,
            RetrievalModes.External,
            ContourApproximationModes.ApproxSimple);

        var rectangles = contours
            .Select(contour => Cv2.BoundingRect(contour))
            .Where(rect => IsCharacterCandidate(rect, binary.Size()))
            .OrderBy(rect => rect.X)
            .ToList();

        if (rectangles.Count < prefixLength)
            return null;

        IReadOnlyList<Rect>? best = null;
        double bestScore = double.MinValue;

        for (int start = 0; start <= rectangles.Count - prefixLength; start++)
        {
            List<Rect> window = rectangles.Skip(start).Take(prefixLength).ToList();
            double averageHeight = window.Average(rect => rect.Height);
            double heightSpread = window.Max(rect => rect.Height) - window.Min(rect => rect.Height);
            double topSpread = window.Max(rect => rect.Y) - window.Min(rect => rect.Y);

            var gaps = new List<int>();
            for (int i = 1; i < window.Count; i++)
                gaps.Add(Math.Max(0, window[i].X - window[i - 1].Right));

            double gapSpread = gaps.Count > 1 ? gaps.Max() - gaps.Min() : 0;
            double leftBias = window[0].X / (double)Math.Max(1, binary.Width);

            double score =
                averageHeight -
                (heightSpread * 1.8) -
                (topSpread * 1.4) -
                gapSpread -
                (leftBias * 24.0);

            if (score > bestScore)
            {
                bestScore = score;
                best = window;
            }
        }

        if (best == null)
            return null;

        return new CharacterRun(binary.Clone(), best, bestScore);
    }

    private static bool IsCharacterCandidate(Rect rect, Size size)
    {
        if (rect.X <= 2 || rect.Y <= 2 || rect.Right >= size.Width - 2 || rect.Bottom >= size.Height - 2)
            return false;

        if (rect.Height < size.Height * 0.30 || rect.Height > size.Height * 0.86)
            return false;

        if (rect.Width < size.Width * 0.018 || rect.Width > size.Width * 0.20)
            return false;

        if (rect.Y > size.Height * 0.38 || rect.Bottom > size.Height * 0.90)
            return false;

        double fillBox = rect.Width * rect.Height;
        return fillBox >= size.Width * size.Height * 0.004;
    }

    private static Rect Clamp(Rect rect, Size size)
    {
        int x = Math.Clamp(rect.X, 0, Math.Max(0, size.Width - 1));
        int y = Math.Clamp(rect.Y, 0, Math.Max(0, size.Height - 1));
        int right = Math.Clamp(rect.Right, x + 1, size.Width);
        int bottom = Math.Clamp(rect.Bottom, y + 1, size.Height);
        return new Rect(x, y, right - x, bottom - y);
    }

    private static byte[,] ToForegroundMask(Mat glyph)
    {
        int rows = glyph.Rows;
        int cols = glyph.Cols;
        var result = new byte[rows, cols];
        for (int y = 0; y < rows; y++)
        {
            for (int x = 0; x < cols; x++)
                result[y, x] = glyph.At<byte>(y, x) == 0 ? (byte)0 : (byte)1;
        }
        return result;
    }

    private static bool TryForegroundBounds(
        byte[,] mask,
        out int left,
        out int top,
        out int right,
        out int bottom)
    {
        left = mask.GetLength(1);
        top = mask.GetLength(0);
        right = -1;
        bottom = -1;

        for (int y = 0; y < mask.GetLength(0); y++)
        {
            for (int x = 0; x < mask.GetLength(1); x++)
            {
                if (mask[y, x] == 0)
                    continue;

                left = Math.Min(left, x);
                right = Math.Max(right, x);
                top = Math.Min(top, y);
                bottom = Math.Max(bottom, y);
            }
        }

        return right >= left && bottom >= top;
    }

    private static List<(int X, int Y)>? LargestEnclosedBackground(byte[,] mask)
    {
        int height = mask.GetLength(0);
        int width = mask.GetLength(1);
        var visited = new bool[height, width];
        List<(int X, int Y)>? largest = null;

        int[] dx = { -1, 1, 0, 0 };
        int[] dy = { 0, 0, -1, 1 };

        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                if (mask[y, x] != 0 || visited[y, x])
                    continue;

                var queue = new Queue<(int X, int Y)>();
                var component = new List<(int X, int Y)>();
                bool touchesEdge = false;

                visited[y, x] = true;
                queue.Enqueue((x, y));

                while (queue.Count > 0)
                {
                    (int currentX, int currentY) = queue.Dequeue();
                    component.Add((currentX, currentY));

                    if (currentX == 0 || currentY == 0 || currentX == width - 1 || currentY == height - 1)
                        touchesEdge = true;

                    for (int direction = 0; direction < 4; direction++)
                    {
                        int nextX = currentX + dx[direction];
                        int nextY = currentY + dy[direction];
                        if (nextX < 0 || nextY < 0 || nextX >= width || nextY >= height)
                            continue;
                        if (visited[nextY, nextX] || mask[nextY, nextX] != 0)
                            continue;

                        visited[nextY, nextX] = true;
                        queue.Enqueue((nextX, nextY));
                    }
                }

                if (!touchesEdge && (largest == null || component.Count > largest.Count))
                    largest = component;
            }
        }

        return largest;
    }

    private static RegionStats Region(
        IReadOnlyCollection<(int X, int Y)> pixels,
        int startY,
        int endY)
    {
        var selected = pixels
            .Where(pixel => pixel.Y >= startY && pixel.Y <= endY)
            .ToArray();

        if (selected.Length == 0)
            return new RegionStats(0, 0, 0);

        double averageRowWidth = selected
            .GroupBy(pixel => pixel.Y)
            .Average(group => group.Count());

        return new RegionStats(
            selected.Length,
            selected.Average(pixel => pixel.X),
            averageRowWidth);
    }

    private static double ForegroundDensity(
        byte[,] mask,
        double xStartFraction,
        double xEndFraction,
        double yStartFraction,
        double yEndFraction)
    {
        int height = mask.GetLength(0);
        int width = mask.GetLength(1);

        int x0 = Math.Clamp((int)Math.Floor(width * xStartFraction), 0, width - 1);
        int x1 = Math.Clamp((int)Math.Ceiling(width * xEndFraction), x0 + 1, width);
        int y0 = Math.Clamp((int)Math.Floor(height * yStartFraction), 0, height - 1);
        int y1 = Math.Clamp((int)Math.Ceiling(height * yEndFraction), y0 + 1, height);

        int foreground = 0;
        int total = 0;
        for (int y = y0; y < y1; y++)
        {
            for (int x = x0; x < x1; x++)
            {
                total++;
                if (mask[y, x] != 0)
                    foreground++;
            }
        }

        return total == 0 ? 0 : foreground / (double)total;
    }

    private static string Normalize(string? value) =>
        new((value ?? string.Empty)
            .Where(char.IsLetterOrDigit)
            .Select(char.ToUpperInvariant)
            .ToArray());

    private sealed record CharacterRun(
        Mat Binary,
        IReadOnlyList<Rect> Rectangles,
        double Score);

    private readonly record struct RegionStats(
        int PixelCount,
        double MeanX,
        double AverageRowWidth);
}

public sealed record PlateGlyphInspection(
    string RawPlate,
    IReadOnlyList<PlateGlyphObservation> Observations,
    bool InspectionCompleted,
    string Reason)
{
    public bool HasCandidateGlyphs => Observations.Count > 0;

    public static PlateGlyphInspection NoCandidates(string raw, string reason) =>
        new(raw, Array.Empty<PlateGlyphObservation>(), true, reason);

    public static PlateGlyphInspection Unavailable(
        string raw,
        string reason,
        IEnumerable<int>? characterIndices = null)
    {
        IReadOnlyList<PlateGlyphObservation> observations = characterIndices == null
            ? Array.Empty<PlateGlyphObservation>()
            : characterIndices
                .Select(index => PlateGlyphObservation.Unavailable(index, reason))
                .ToArray();

        return new PlateGlyphInspection(raw, observations, false, reason);
    }
}

public sealed record PlateGlyphObservation(
    int CharacterIndex,
    char RawCharacter,
    bool EvidenceAvailable,
    QTailAnalysis Analysis,
    string Reason)
{
    public static PlateGlyphObservation Available(
        int characterIndex,
        QTailAnalysis analysis) =>
        new(characterIndex, 'O', true, analysis, analysis.Reason);

    public static PlateGlyphObservation Unavailable(
        int characterIndex,
        string reason) =>
        new(characterIndex, 'O', false, QTailAnalysis.NotQ(reason), reason);
}

public sealed record PlateGlyphResolution(
    string RawPlate,
    string ResolvedPlate,
    bool WasResolved,
    string Reason,
    IReadOnlyList<GlyphChange> Changes)
{
    public static PlateGlyphResolution Resolved(
        string raw,
        string resolved,
        IReadOnlyList<GlyphChange> changes,
        string reason) =>
        new(raw, resolved, true, reason, changes);

    public static PlateGlyphResolution Unchanged(string raw, string reason) =>
        new(raw, raw, false, reason, Array.Empty<GlyphChange>());
}

public sealed record GlyphChange(
    int CharacterIndex,
    char From,
    char To,
    double Score);

public sealed record QTailAnalysis(
    bool LooksLikeQ,
    double Score,
    double LowerHoleCentroidShift,
    double LowerHoleNarrowing,
    double TailDensity,
    string Reason)
{
    public static QTailAnalysis NotQ(string reason) =>
        new(false, 0, 0, 0, 0, reason);
}
