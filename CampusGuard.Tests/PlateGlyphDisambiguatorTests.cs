using CampusGuard.Infrastructure.AI.Anpr;

namespace CampusGuard.Tests;

public sealed class PlateGlyphDisambiguatorTests
{
    [Fact]
    public void EmptyMask_IsNotQ()
    {
        QTailAnalysis result = PlateGlyphDisambiguator.AnalyzeQTail(new byte[40, 20]);

        Assert.False(result.LooksLikeQ);
        Assert.Equal("empty-mask", result.Reason);
    }

    [Fact]
    public void TinyMask_IsRejected()
    {
        var mask = new byte[4, 3];
        mask[1, 1] = 1;

        QTailAnalysis result = PlateGlyphDisambiguator.AnalyzeQTail(mask);

        Assert.False(result.LooksLikeQ);
        Assert.Equal("mask-too-small", result.Reason);
    }

    [Fact]
    public void ClosedSymmetricO_IsNotChangedToQ()
    {
        QTailAnalysis result = PlateGlyphDisambiguator.AnalyzeQTail(
            CreateRing(withTail: false));

        Assert.False(result.LooksLikeQ);
        Assert.True(result.LowerHoleCentroidShift < 0.025);
    }

    [Fact]
    public void LowerRightTail_IsRecognizedAsQ()
    {
        QTailAnalysis result = PlateGlyphDisambiguator.AnalyzeQTail(
            CreateRing(withTail: true));

        Assert.True(result.LooksLikeQ);
        Assert.Equal("q-tail-confirmed", result.Reason);
        Assert.True(result.LowerHoleCentroidShift >= 0.025);
        Assert.True(result.TailDensity >= 0.12);
    }

    [Fact]
    public void QTailScoresHigherThanSymmetricO()
    {
        QTailAnalysis letterO = PlateGlyphDisambiguator.AnalyzeQTail(
            CreateRing(withTail: false));
        QTailAnalysis letterQ = PlateGlyphDisambiguator.AnalyzeQTail(
            CreateRing(withTail: true));

        Assert.True(letterQ.Score > letterO.Score);
    }

    [Fact]
    public void OpenCShapeWithoutEnclosedBowl_IsNotQ()
    {
        byte[,] mask = CreateRing(withTail: false);
        int height = mask.GetLength(0);
        int width = mask.GetLength(1);

        for (int y = height / 3; y < (height * 2) / 3; y++)
        {
            for (int x = (width * 3) / 4; x < width; x++)
                mask[y, x] = 0;
        }

        QTailAnalysis result = PlateGlyphDisambiguator.AnalyzeQTail(mask);

        Assert.False(result.LooksLikeQ);
    }

    [Fact]
    public void SymmetricBottomBarAlone_DoesNotCreateQDecision()
    {
        byte[,] mask = CreateRing(withTail: false);
        int height = mask.GetLength(0);
        int width = mask.GetLength(1);

        DrawLine(
            mask,
            width / 3,
            (height * 4) / 5,
            (width * 2) / 3,
            (height * 4) / 5,
            thickness: 2);

        QTailAnalysis result = PlateGlyphDisambiguator.AnalyzeQTail(mask);

        Assert.False(result.LooksLikeQ);
    }

    [Fact]
    public void SmallBackgroundNoise_DoesNotHideQTail()
    {
        byte[,] mask = CreateRing(withTail: true);

        mask[5, 5] = 1;
        mask[7, 35] = 1;
        mask[65, 4] = 1;

        QTailAnalysis result = PlateGlyphDisambiguator.AnalyzeQTail(mask);

        Assert.True(result.LooksLikeQ);
    }

    private static byte[,] CreateRing(bool withTail)
    {
        const int width = 45;
        const int height = 75;
        var mask = new byte[height, width];

        double centerX = (width - 1) / 2.0;
        double centerY = (height - 1) / 2.0;
        double outerRadiusX = width * 0.46;
        double outerRadiusY = height * 0.48;
        double innerRadiusX = width * 0.28;
        double innerRadiusY = height * 0.34;

        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                double outer =
                    Math.Pow((x - centerX) / outerRadiusX, 2) +
                    Math.Pow((y - centerY) / outerRadiusY, 2);
                double inner =
                    Math.Pow((x - centerX) / innerRadiusX, 2) +
                    Math.Pow((y - centerY) / innerRadiusY, 2);

                if (outer <= 1.0 && inner >= 1.0)
                    mask[y, x] = 1;
            }
        }

        if (withTail)
        {
            DrawLine(
                mask,
                (int)(width * 0.52),
                (int)(height * 0.55),
                (int)(width * 0.78),
                (int)(height * 0.88),
                thickness: 4);
        }

        return mask;
    }

    private static void DrawLine(
        byte[,] mask,
        int x0,
        int y0,
        int x1,
        int y1,
        int thickness)
    {
        int dx = Math.Abs(x1 - x0);
        int sx = x0 < x1 ? 1 : -1;
        int dy = -Math.Abs(y1 - y0);
        int sy = y0 < y1 ? 1 : -1;
        int error = dx + dy;

        while (true)
        {
            Fill(mask, x0, y0, thickness);
            if (x0 == x1 && y0 == y1)
                break;

            int twice = 2 * error;
            if (twice >= dy)
            {
                error += dy;
                x0 += sx;
            }
            if (twice <= dx)
            {
                error += dx;
                y0 += sy;
            }
        }
    }

    private static void Fill(byte[,] mask, int centerX, int centerY, int thickness)
    {
        int radius = Math.Max(1, thickness / 2);
        for (int y = centerY - radius; y <= centerY + radius; y++)
        {
            for (int x = centerX - radius; x <= centerX + radius; x++)
            {
                if (y >= 0 && x >= 0 && y < mask.GetLength(0) && x < mask.GetLength(1))
                    mask[y, x] = 1;
            }
        }
    }
}
