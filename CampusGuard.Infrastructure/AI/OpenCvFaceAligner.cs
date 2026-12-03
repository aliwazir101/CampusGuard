using CampusGuard.Core.Domain.AI;
using CampusGuard.Core.Domain.Common;
using OpenCvSharp;

namespace CampusGuard.Infrastructure.AI;

public class OpenCvFaceAligner : IFaceAligner, IDecodedFrameFaceAligner
{
    private const int AlignedSize = 112;

    // Canonical 5-point destination template for a 112x112 aligned crop
    private static readonly double[,] DstTemplate =
    {
        { 38.2946, 51.6963 },
        { 73.5318, 51.5014 },
        { 56.0252, 71.7366 },
        { 41.5493, 92.3655 },
        { 70.7299, 92.2041 }
    };

    private const double DstMeanX = 56.0262;
    private const double DstMeanY = 71.9008;

    public byte[] AlignAndCrop(byte[] frameBytes, CoreFaceDetection face)
    {
        if (frameBytes == null || frameBytes.Length == 0 || face.Landmarks.Length != 5)
            return Array.Empty<byte>();

        using var frame = Cv2.ImDecode(frameBytes, ImreadModes.Color);
        return AlignAndCrop(frame, face);
    }

    /// <summary>
    /// PERF-1: same alignment from an already-decoded frame (no JPEG decode).
    /// The caller owns <paramref name="frame"/>; it is read, never modified.
    /// </summary>
    public byte[] AlignAndCrop(Mat frame, CoreFaceDetection face)
    {
        if (frame == null || frame.Empty() || face.Landmarks.Length != 5)
            return Array.Empty<byte>();

        // Map landmarks
        var srcPoints = face.Landmarks.Select(l => new Point2f(l.X, l.Y)).ToArray();

        using var warp = GetSimilarityTransform(srcPoints);
        using var aligned = new Mat();

        Cv2.WarpAffine(
            frame,
            aligned,
            warp,
            new Size(AlignedSize, AlignedSize),
            InterpolationFlags.Linear);

        // Encode the aligned face mat into JPG bytes
        return aligned.ToBytes(".jpg");
    }

    private static Mat GetSimilarityTransform(Point2f[] src)
    {
        double srcMeanX = 0, srcMeanY = 0;
        for (int i = 0; i < 5; i++)
        {
            srcMeanX += src[i].X;
            srcMeanY += src[i].Y;
        }
        srcMeanX /= 5;
        srcMeanY /= 5;

        var srcD = new double[5, 2];
        var dstD = new double[5, 2];
        for (int i = 0; i < 5; i++)
        {
            srcD[i, 0] = src[i].X - srcMeanX;
            srcD[i, 1] = src[i].Y - srcMeanY;
            dstD[i, 0] = DstTemplate[i, 0] - DstMeanX;
            dstD[i, 1] = DstTemplate[i, 1] - DstMeanY;
        }

        double a00 = 0, a01 = 0, a10 = 0, a11 = 0;
        for (int i = 0; i < 5; i++)
        {
            a00 += dstD[i, 0] * srcD[i, 0];
            a01 += dstD[i, 0] * srcD[i, 1];
            a10 += dstD[i, 1] * srcD[i, 0];
            a11 += dstD[i, 1] * srcD[i, 1];
        }
        a00 /= 5; a01 /= 5; a10 /= 5; a11 /= 5;

        double d0 = 1.0, d1 = 1.0;
        if (a00 * a11 - a01 * a10 < 0)
            d1 = -1.0;

        using var a = new Mat(2, 2, MatType.CV_64FC1);
        a.Set(0, 0, a00); a.Set(0, 1, a01);
        a.Set(1, 0, a10); a.Set(1, 1, a11);

        using var w = new Mat();
        using var u = new Mat();
        using var vt = new Mat();
        Cv2.SVDecomp(a, w, u, vt);

        double s0 = w.Get<double>(0, 0);
        double s1 = w.Get<double>(1, 0);

        double u00 = u.Get<double>(0, 0), u01 = u.Get<double>(0, 1);
        double u10 = u.Get<double>(1, 0), u11 = u.Get<double>(1, 1);
        double v00 = vt.Get<double>(0, 0), v01 = vt.Get<double>(0, 1);
        double v10 = vt.Get<double>(1, 0), v11 = vt.Get<double>(1, 1);

        double detU = u00 * u11 - u01 * u10;
        double detVt = v00 * v11 - v01 * v10;

        double smax = Math.Max(s0, s1);
        double tol = smax * 2 * 1.17549435e-38;
        int rank = (s0 > tol ? 1 : 0) + (s1 > tol ? 1 : 0);

        double t00, t01, t10, t11;

        if (rank == 1 && detU * detVt > 0)
        {
            t00 = u00 * v00 + u01 * v10;
            t01 = u00 * v01 + u01 * v11;
            t10 = u10 * v00 + u11 * v10;
            t11 = u10 * v01 + u11 * v11;
        }
        else
        {
            double e1 = rank == 1 ? -1.0 : d1;
            t00 = u00 * d0 * v00 + u01 * e1 * v10;
            t01 = u00 * d0 * v01 + u01 * e1 * v11;
            t10 = u10 * d0 * v00 + u11 * e1 * v10;
            t11 = u10 * d0 * v01 + u11 * e1 * v11;
        }

        double var1 = 0, var2 = 0;
        for (int i = 0; i < 5; i++)
        {
            var1 += srcD[i, 0] * srcD[i, 0];
            var2 += srcD[i, 1] * srcD[i, 1];
        }
        var1 /= 5;
        var2 /= 5;

        double scale = 1.0 / (var1 + var2) * (s0 * d0 + s1 * d1);

        double tsx = t00 * srcMeanX + t01 * srcMeanY;
        double tsy = t10 * srcMeanX + t11 * srcMeanY;

        var m = new Mat(2, 3, MatType.CV_64FC1);
        m.Set(0, 0, t00 * scale);
        m.Set(0, 1, t01 * scale);
        m.Set(0, 2, DstMeanX - scale * tsx);
        m.Set(1, 0, t10 * scale);
        m.Set(1, 1, t11 * scale);
        m.Set(1, 2, DstMeanY - scale * tsy);
        return m;
    }
}
