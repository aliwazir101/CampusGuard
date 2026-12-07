using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using CampusGuard.Core.Domain.AI;
using CampusGuard.Core.Domain.Common;
using CampusGuard.Infrastructure.AI;
using CampusGuard.VisionWorker.Configuration;
using CampusGuard.VisionWorker.Pipeline;
using Microsoft.Extensions.Logging.Abstractions;
using OpenCvSharp;
using OpenCvSharp.Dnn;
using Xunit.Abstractions;

namespace CampusGuard.Tests;

/// <summary>
/// PERF-1 frame-path harness. Times every stage of the VisionWorker face path
/// in isolation with Stopwatch over N iterations, on SYNTHETIC frames (drawn
/// shapes + mild noise; no camera data, no faces, no biometric material).
///
/// Detection cost depends on input resolution, not on picture content, so the
/// synthetic frames are representative for YuNet/SFace/MiniFASNet timing. JPEG
/// encode/decode cost DOES depend on content; the synthetic JPEG size is
/// printed so those rows can be read against a real camera frame's size.
///
/// Opt-in only (see <see cref="PerfFactAttribute"/>). Writes a Markdown report
/// to &lt;test bin&gt;/perf-results/ (override the folder with CAMPUSGUARD_PERF_OUT)
/// and echoes it to the test output.
/// </summary>
[Trait("Category", "Perf")]
public sealed class FramePathPerfTests
{
    private readonly ITestOutputHelper _output;

    public FramePathPerfTests(ITestOutputHelper output) => _output = output;

    // Pilot cameras from the PERF-1 brief: gate (Dahua .208 sub-stream) and the
    // VC office main stream. Add a row here to measure another resolution.
    private static readonly (string Name, int Width, int Height)[] Cameras =
    {
        ("Gate 1280x720", 1280, 720),
        ("Office 2688x1520", 2688, 1520),
    };

    // Candidate detection long sides from the brief; 0 = full resolution.
    private static readonly int[] CandidateLongSides = { 640, 960, 1280, 0 };

    // Mirrors OpenCvFaceDetector's constants (private there).
    private const float YuNetScoreThreshold = 0.8f;
    private const float YuNetNmsThreshold = 0.3f;
    private const int YuNetTopK = 5000;

    // CameraSettings:MaxCvThreads in the pilot appsettings.
    private const int PilotCvThreads = 8;

    private sealed record Stat(
        string Stage, string Subject, int Iterations,
        double MedianMs, double MeanMs, double MinMs, double MaxMs, string Note = "");

    private static string Ai(string file) => Path.Combine(AppContext.BaseDirectory, "AI", file);

    [PerfFact]
    public void MeasureFramePathStages()
    {
        int heavy = IterationsFromEnvironment("CAMPUSGUARD_PERF_ITERATIONS", 12);
        int light = Math.Max(heavy * 4, 40);

        var report = new StringBuilder();
        var stats = new List<Stat>();

        report.AppendLine("# PERF-1 frame-path measurements");
        report.AppendLine();
        report.AppendLine($"- Date: {DateTime.Now:yyyy-MM-dd HH:mm:ss} (local)");
        report.AppendLine($"- CPU: {CpuName()}");
        report.AppendLine($"- Logical processors: {Environment.ProcessorCount}");
        report.AppendLine($"- OS: {RuntimeInformation.OSDescription}; .NET {Environment.Version}");
        report.AppendLine($"- OpenCV: {Cv2.GetVersionString()} (OpenCvSharp build {typeof(Cv2).Assembly.GetName().Version})");
        report.AppendLine($"- Build configuration: {BuildConfiguration()}");
        report.AppendLine($"- Iterations: heavy stages {heavy}, light stages {light}; 2 warm-up calls each, medians reported.");
        report.AppendLine($"- YuNet model: {FileSummary(Ai("yunet.onnx"))}");
        report.AppendLine($"- SFace model: {FileSummary(Ai("face_recognition_sface_2021dec.onnx"))}");
        report.AppendLine($"- MiniFASNet models: {FileSummary(Ai("minifasnet_v2_scale2_7_80x80.onnx"))}; {FileSummary(Ai("minifasnet_v1se_scale4_0_80x80.onnx"))}");
        report.AppendLine();

        Assert.True(File.Exists(Ai("yunet.onnx")), "yunet.onnx must be present in the test output's AI folder.");

        // ---- Model structure probe (strides -> face-size floor) ------------
        report.AppendLine("## YuNet output heads at 640x640 input (grid cells per head)");
        report.AppendLine();
        report.AppendLine("| head | dims | grid cells | implied stride |");
        report.AppendLine("|---|---|---:|---:|");
        foreach (var line in ProbeYuNetHeads(640, 640))
            report.AppendLine(line);
        report.AppendLine();

        Cv2.SetNumThreads(PilotCvThreads);
        report.AppendLine($"OpenCV threads for the main pass: requested {PilotCvThreads}, effective {Cv2.GetNumThreads()}.");
        report.AppendLine();

        foreach (var cam in Cameras)
        {
            using var frame = SyntheticFrame(cam.Width, cam.Height, seed: cam.Width);
            byte[] jpeg = EncodeQ90(frame);
            report.AppendLine($"## {cam.Name}: synthetic JPEG q90 = {jpeg.Length / 1024.0:F0} KB (a real camera frame of this size is typically larger: more texture).");
            report.AppendLine();

            // --- Producer: Mat -> JPEG (OpenCvCameraAdapter.Encode) ----------
            stats.Add(Time("jpeg_encode_q90", cam.Name, heavy, () => EncodeQ90(frame),
                "producer, every frame (OpenCvCameraAdapter.Encode)"));

            // --- Consumer decodes: JPEG -> Mat ------------------------------
            stats.Add(Time("jpeg_decode", cam.Name, heavy, () =>
            {
                using var m = Cv2.ImDecode(jpeg, ImreadModes.Color);
            }, "per call; today 2-4 calls per frame (detector, aligner, snapshot, liveness)"));

            // --- Resize to candidate detection sizes ------------------------
            foreach (int longSide in CandidateLongSides)
            {
                if (longSide == 0) continue;
                var size = DetectionSize(cam.Width, cam.Height, longSide);
                if (size.Width >= cam.Width) continue; // no downscale possible
                stats.Add(Time($"resize_area_{longSide}", cam.Name, light, () =>
                {
                    using var r = new Mat();
                    Cv2.Resize(frame, r, size, 0, 0, InterpolationFlags.Area);
                }, $"full -> {size.Width}x{size.Height}, INTER_AREA"));
                stats.Add(Time($"resize_linear_{longSide}", cam.Name, light, () =>
                {
                    using var r = new Mat();
                    Cv2.Resize(frame, r, size, 0, 0, InterpolationFlags.Linear);
                }, $"full -> {size.Width}x{size.Height}, INTER_LINEAR"));
            }

            // --- YuNet detection at each candidate size, 8 threads -----------
            foreach (int longSide in CandidateLongSides)
            {
                var size = longSide == 0 ? new Size(cam.Width, cam.Height) : DetectionSize(cam.Width, cam.Height, longSide);
                if (longSide != 0 && size.Width >= cam.Width) continue;
                using var input = ResizeTo(frame, size);
                using var det = FaceDetectorYN.Create(Ai("yunet.onnx"), "", size, YuNetScoreThreshold, YuNetNmsThreshold, YuNetTopK);
                string label = longSide == 0 ? "yunet_detect_full" : $"yunet_detect_{longSide}";
                stats.Add(Time(label, cam.Name, heavy, () =>
                {
                    using var faces = new Mat();
                    det.Detect(input, faces);
                }, $"input {size.Width}x{size.Height}, {Cv2.GetNumThreads()} threads"));
            }

            // --- Production detector entry points -------------------------------
            using (var production = new OpenCvFaceDetector(Ai("yunet.onnx")))
            {
                stats.Add(Time("detector_detect_bytes_full", cam.Name, heavy, () => production.Detect(jpeg),
                    "legacy OpenCvFaceDetector.Detect(byte[]): decode + full-res YuNet"));
                stats.Add(Time("detector_detect_mat_full", cam.Name, heavy, () => production.Detect(frame, 0),
                    "PERF-1 path, cap 0: full-res YuNet on the shared Mat (no decode)"));
                foreach (int longSide in CandidateLongSides)
                {
                    if (longSide == 0) continue;
                    var size = DetectionSize(cam.Width, cam.Height, longSide);
                    if (size.Width >= cam.Width) continue;
                    stats.Add(Time($"detector_detect_mat_{longSide}", cam.Name, heavy, () => production.Detect(frame, longSide),
                        $"PERF-1 path, cap {longSide}: INTER_AREA resize + YuNet + map-back"));
                }
            }

            // --- Detector (re)creation cost: FaceDetectorYN.Create -----------
            stats.Add(Time("yunet_create", cam.Name, heavy, () =>
            {
                using var d = FaceDetectorYN.Create(Ai("yunet.onnx"), "", new Size(cam.Width, cam.Height), YuNetScoreThreshold, YuNetNmsThreshold, YuNetTopK);
            }, "paid on every input-size change (EnsureDetector)"));

            // --- ROI crop-zoom (ApplyRoi equivalent) -------------------------
            stats.Add(Time("roi_crop_zoom_x2", cam.Name, heavy, () =>
            {
                using var src = Cv2.ImDecode(jpeg, ImreadModes.Color);
                var rect = new Rect(src.Width / 4, src.Height / 4, src.Width / 2, src.Height / 2);
                using var crop = new Mat(src, rect);
                using var zoomed = new Mat();
                Cv2.Resize(crop, zoomed, new Size(rect.Width * 2, rect.Height * 2), 0, 0, InterpolationFlags.Cubic);
                Cv2.ImEncode(".jpg", zoomed, out _);
            }, "legacy ApplyRoi: decode + 50% crop + cubic x2 + re-encode (only cameras with a CameraRoi entry)"));
            var roiRegion = new RoiRegion { X = .25, Y = .25, W = .5, H = .5, Zoom = 2.0 };
            stats.Add(Time("roi_crop_zoom_x2_capture", cam.Name, heavy, () =>
            {
                using var zoomed = RoiCropZoom.Apply(frame, roiRegion);
                Cv2.ImEncode(".jpg", zoomed!, out _);
            }, "PERF-1 capture-time ROI: crop + cubic x2 + the one encode (no decode)"));

            // --- Alignment --------------------------------------------------
            var face = SyntheticDetection(cam.Width, cam.Height, boxSize: 160);
            var aligner = new OpenCvFaceAligner();
            byte[] aligned = aligner.AlignAndCrop(jpeg, face);
            Assert.NotEmpty(aligned);
            stats.Add(Time("aligner_align_and_crop_bytes", cam.Name, heavy, () => aligner.AlignAndCrop(jpeg, face),
                "legacy path per quality-passing face: decode full frame + warp + encode 112"));
            stats.Add(Time("aligner_align_and_crop_mat", cam.Name, light, () => aligner.AlignAndCrop(frame, face),
                "PERF-1 path: warp + encode 112 from the shared Mat"));
            using (var warp = Cv2.GetRotationMatrix2D(new Point2f(face.Box.X + face.Box.Width / 2f, face.Box.Y + face.Box.Height / 2f), 0, 112.0 / face.Box.Width))
            {
                stats.Add(Time("warp_affine_112", cam.Name, light, () =>
                {
                    using var dst = new Mat();
                    Cv2.WarpAffine(frame, dst, warp, new Size(112, 112), InterpolationFlags.Linear);
                }, "warp alone, from a decoded full-res Mat"));
            }
            using (var alignedMat = Cv2.ImDecode(aligned, ImreadModes.Color))
            {
                stats.Add(Time("jpeg_encode_112", cam.Name, light, () => alignedMat.ToBytes(".jpg"),
                    "aligner's encode of the 112x112 crop"));
            }
            stats.Add(Time("jpeg_decode_112", cam.Name, light, () =>
            {
                using var a = Cv2.ImDecode(aligned, ImreadModes.Color);
            }, "decode of the 112x112 aligned JPEG (sharpness gate + embedder each do one)"));

            // --- Sharpness gate (AlignedSharpness equivalent) -----------------
            stats.Add(Time("sharpness_laplacian_112", cam.Name, light, () =>
            {
                using var gray = Cv2.ImDecode(aligned, ImreadModes.Grayscale);
                using var lap = new Mat();
                Cv2.Laplacian(gray, lap, MatType.CV_64F);
                Cv2.MeanStdDev(lap, out _, out _);
            }, "decode gray + Laplacian + MeanStdDev"));

            // --- Embedding (SFace) --------------------------------------------
            using (var embedder = new OpenCvFaceEmbedder(Ai("face_recognition_sface_2021dec.onnx")))
            {
                if (embedder.IsAvailable)
                {
                    stats.Add(Time("sface_embed_112", cam.Name, heavy, () => embedder.GetEmbedding(aligned),
                        "decode 112 + BlobFromImage + forward + normalize"));
                }
                else
                {
                    report.AppendLine("SFace model unavailable in the test output; embedding not measured.");
                }
            }

            // --- Liveness (MiniFASNet x2) --------------------------------------
            using (var liveness = new OpenCvLivenessDetector(NullLogger<OpenCvLivenessDetector>.Instance))
            {
                if (liveness.IsAvailable)
                {
                    stats.Add(Time("liveness_minifasnet_pair", cam.Name, heavy,
                        () => liveness.VerifyLivenessAsync(jpeg, face).GetAwaiter().GetResult(),
                        "legacy per EVENT: decode full frame + 2 crops + 2 forwards"));
                    stats.Add(Time("liveness_minifasnet_pair_mat", cam.Name, heavy,
                        () => liveness.VerifyLivenessAsync(frame, face).GetAwaiter().GetResult(),
                        "PERF-1 per EVENT: 2 crops + 2 forwards from the shared Mat"));
                }
                else
                {
                    report.AppendLine("MiniFASNet models unavailable in the test output; liveness not measured.");
                }
            }

            // --- Gallery scan (FaceMatcher over synthetic templates) --------------
            {
                var templates = SyntheticTemplates(500, 128, seed: 7);
                var probe = UnitVector(128, seed: 11);
                stats.Add(Time("gallery_scan_500_templates", cam.Name, light, () =>
                {
                    FaceMatcher.ScanTopTwoDistinct(Project(templates, probe));
                }, "dot products + top-2-distinct scan, 500 x 128-d"));
            }

            // --- Snapshot crop encode (per event) -------------------------------
            stats.Add(Time("snapshot_crop_encode", cam.Name, light, () =>
            {
                int mx = face.Box.Width / 4, my = face.Box.Height / 4;
                var r = new Rect(Math.Max(0, face.Box.X - mx), Math.Max(0, face.Box.Y - my),
                    Math.Min(frame.Width - Math.Max(0, face.Box.X - mx), face.Box.Width + 2 * mx),
                    Math.Min(frame.Height - Math.Max(0, face.Box.Y - my), face.Box.Height + 2 * my));
                using var crop = new Mat(frame, r).Clone();
                Cv2.ImEncode(".jpg", crop, out _);
            }, "per EVENT: clone + encode of the evidence crop (disk write excluded)"));
        }

        // ---- Single-thread pass for detection: what one consumer costs when ----
        // ---- four consumers compete for the same cores. -----------------------
        Cv2.SetNumThreads(1);
        report.AppendLine($"OpenCV threads for the single-thread pass: effective {Cv2.GetNumThreads()}.");
        report.AppendLine();
        foreach (var cam in Cameras)
        {
            using var frame = SyntheticFrame(cam.Width, cam.Height, seed: cam.Width);
            foreach (int longSide in CandidateLongSides)
            {
                var size = longSide == 0 ? new Size(cam.Width, cam.Height) : DetectionSize(cam.Width, cam.Height, longSide);
                if (longSide != 0 && size.Width >= cam.Width) continue;
                using var input = ResizeTo(frame, size);
                using var det = FaceDetectorYN.Create(Ai("yunet.onnx"), "", size, YuNetScoreThreshold, YuNetNmsThreshold, YuNetTopK);
                string label = longSide == 0 ? "yunet_detect_full_1thread" : $"yunet_detect_{longSide}_1thread";
                stats.Add(Time(label, cam.Name, heavy, () =>
                {
                    using var faces = new Mat();
                    det.Detect(input, faces);
                }, $"input {size.Width}x{size.Height}, 1 thread"));
            }
            byte[] jpeg = EncodeQ90(frame);
            stats.Add(Time("jpeg_decode_1thread", cam.Name, heavy, () =>
            {
                using var m = Cv2.ImDecode(jpeg, ImreadModes.Color);
            }, "1 thread"));
            stats.Add(Time("jpeg_encode_q90_1thread", cam.Name, heavy, () => EncodeQ90(frame), "1 thread"));
        }
        Cv2.SetNumThreads(PilotCvThreads);

        // ---- Table --------------------------------------------------------------
        report.AppendLine("## Stage timings (ms)");
        report.AppendLine();
        report.AppendLine("| camera | stage | median | mean | min | max | n | note |");
        report.AppendLine("|---|---|---:|---:|---:|---:|---:|---|");
        foreach (var s in stats)
        {
            report.AppendLine(string.Create(CultureInfo.InvariantCulture,
                $"| {s.Subject} | {s.Stage} | {s.MedianMs:F2} | {s.MeanMs:F2} | {s.MinMs:F2} | {s.MaxMs:F2} | {s.Iterations} | {s.Note} |"));
        }

        string text = report.ToString();
        _output.WriteLine(text);

        string dir = Environment.GetEnvironmentVariable("CAMPUSGUARD_PERF_OUT")
                     ?? Path.Combine(AppContext.BaseDirectory, "perf-results");
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, $"frame-path-{DateTime.Now:yyyyMMdd-HHmmss}.md");
        File.WriteAllText(path, text, new UTF8Encoding(false));
        _output.WriteLine($"Report written to {path}");

        Assert.NotEmpty(stats);
    }

    /// <summary>
    /// REC-1 R4: what per-track fusion adds to a frame. One face in a steady
    /// track; the stabilizer's Apply is timed with the flag off and on, for
    /// several gallery sizes (the fused embedding costs one more gallery scan).
    /// Synthetic 128-dimension vectors; no model, no image. Each sample is a
    /// batch of calls, reported per call in microseconds.
    /// </summary>
    [PerfFact]
    public void MeasureTrackFusionCost()
    {
        const int dims = 128;
        const int batch = 200;
        int samples = Math.Max(IterationsFromEnvironment("CAMPUSGUARD_PERF_ITERATIONS", 12) * 4, 40);
        int[] gallerySizes = { 300, 3000, 15000 };       // templates; three per person
        var report = new StringBuilder();
        var rows = new List<(string Stage, string Subject, Stat Stat)>();

        report.AppendLine("# REC-1 R4 track fusion cost");
        report.AppendLine();
        report.AppendLine($"- Date: {DateTime.Now:yyyy-MM-dd HH:mm:ss} (local)");
        report.AppendLine($"- CPU: {CpuName()}");
        report.AppendLine($"- Logical processors: {Environment.ProcessorCount}; .NET {Environment.Version}; build {BuildConfiguration()}");
        report.AppendLine($"- {samples} samples of {batch} calls each, 2 warm-up batches, per-call medians. One face per frame, frames 150 ms apart,");
        report.AppendLine("  buffer in steady state (2 s window = 14 frames, the best 5 fused), 128-dimension embeddings.");
        report.AppendLine();

        var face = SyntheticDetection(1280, 720, boxSize: 160);
        rows.Add(("quality_weight", "per face", Micro(samples, batch, _ => TrackFusion.QualityWeight(face, 120))));
        var five = Enumerable.Range(0, 5).Select(i => new TrackFusionSample(UnitVector(dims, 900 + i), 40 + i)).ToList();
        rows.Add(("fuse_5x128", "per fused decision", Micro(samples, batch, _ => TrackFusion.Fuse(five))));

        foreach (int size in gallerySizes)
        {
            var templates = SyntheticTemplates(size, dims, seed: 7);
            // Probes of person 1: its first template plus a little noise, a new one every frame.
            var probes = Enumerable.Range(0, 64).Select(i => NoisyCopy(templates[0].Embedding, 0.25f, 5000 + i)).ToArray();
            FaceMatch Match(float[] embedding)
            {
                // The production scan: OpenCvFaceGallery's own similarity, FaceMatcher's top-two and decision.
                var top = FaceMatcher.ScanTopTwoDistinct(templates.Select(t => (t.PersonId, OpenCvFaceGallery.Similarity(embedding, t.Embedding))));
                var decision = FaceMatcher.Decide(top, 0.55, 0.05, 0.42);
                return new FaceMatch(decision.IsMatch ? top.BestPersonId : null, decision.IsMatch ? "P" : "Unknown",
                    top.BestSimilarity, decision.IsMatch, PersonCategory.Normal, top.SecondBestDistinctSimilarity,
                    decision.ReviewCandidate, BestCandidateId: top.BestPersonId);
            }
            var singles = probes.Select(Match).ToArray();
            Assert.All(singles, m => Assert.True(m.IsMatch));
            string subject = $"{size} templates";

            rows.Add(("gallery_match", subject, Micro(samples, batch, i => Match(probes[i % probes.Length]))));

            foreach (bool on in new[] { false, true })
            {
                var settings = new RecognitionSettings { TrackFusionEnabled = on };
                var stabilizer = new RecognitionStabilizer(Microsoft.Extensions.Options.Options.Create(settings));
                var faces = new[] { face };
                var quality = new[] { true };
                var start = new DateTime(2026, 12, 7, 8, 0, 0, DateTimeKind.Utc);
                long frame = 0;
                int fused = 0;
                rows.Add((on ? "stabilizer_apply_fusion_on" : "stabilizer_apply_fusion_off", subject, Micro(samples, batch, i =>
                {
                    int p = i % probes.Length;
                    var result = stabilizer.Apply("Perf", start.AddMilliseconds(150 * frame++), faces, new FaceMatch?[] { singles[p] }, quality, true,
                        fusion: on ? new TrackFusionInput(new TrackFusionSample?[] { new(probes[p], 60) }, Match) : null);
                    if (result.Faces[0].FusedFrames > 0) fused++;
                })));
                if (on) Assert.True(fused > frame - 3, "every frame from the third on must be fused");
                else Assert.Equal(0, fused);
            }
        }

        report.AppendLine("| stage | subject | median (us) | mean (us) | min (us) | max (us) | samples |");
        report.AppendLine("|---|---|---:|---:|---:|---:|---:|");
        foreach (var (stage, subject, s) in rows)
            report.AppendLine(string.Create(CultureInfo.InvariantCulture,
                $"| {stage} | {subject} | {s.MedianMs:F2} | {s.MeanMs:F2} | {s.MinMs:F2} | {s.MaxMs:F2} | {s.Iterations} |"));
        report.AppendLine();
        report.AppendLine("Added per fused face and frame (median, fusion on minus off):");
        report.AppendLine();
        foreach (int size in gallerySizes)
        {
            string subject = $"{size} templates";
            double off = rows.Single(r => r.Stage == "stabilizer_apply_fusion_off" && r.Subject == subject).Stat.MedianMs;
            double onMedian = rows.Single(r => r.Stage == "stabilizer_apply_fusion_on" && r.Subject == subject).Stat.MedianMs;
            report.AppendLine(string.Create(CultureInfo.InvariantCulture,
                $"- {subject}: {onMedian - off:F1} us = {(onMedian - off) / 1000.0 / 150.0 * 100:F4} % of one 150 ms frame interval on one core."));
        }

        string text = report.ToString();
        _output.WriteLine(text);
        string dir = Environment.GetEnvironmentVariable("CAMPUSGUARD_PERF_OUT")
                     ?? Path.Combine(AppContext.BaseDirectory, "perf-results");
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, $"track-fusion-{DateTime.Now:yyyyMMdd-HHmmss}.md");
        File.WriteAllText(path, text, new UTF8Encoding(false));
        _output.WriteLine($"Report written to {path}");
    }

    /// <summary>Times batches of calls; the returned figures are MICROSECONDS per call.</summary>
    private static Stat Micro(int samples, int batch, Action<int> body)
    {
        int call = 0;
        var stat = Time("", "", samples, () =>
        {
            for (int i = 0; i < batch; i++) body(call++);
        });
        double scale = 1000.0 / batch;
        return stat with { MedianMs = stat.MedianMs * scale, MeanMs = stat.MeanMs * scale, MinMs = stat.MinMs * scale, MaxMs = stat.MaxMs * scale };
    }

    private static float[] NoisyCopy(float[] source, float noise, int seed)
    {
        var random = UnitVector(source.Length, seed);
        var v = new float[source.Length];
        double norm = 0;
        for (int i = 0; i < v.Length; i++) { v[i] = source[i] + noise * random[i]; norm += v[i] * v[i]; }
        norm = Math.Sqrt(norm);
        for (int i = 0; i < v.Length; i++) v[i] = (float)(v[i] / norm);
        return v;
    }

    // ------------------------------------------------------------------------
    // Helpers
    // ------------------------------------------------------------------------

    private static Stat Time(string stage, string subject, int iterations, Action body, string note = "", int warmup = 2)
    {
        for (int i = 0; i < warmup; i++) body();

        var samples = new double[iterations];
        for (int i = 0; i < iterations; i++)
        {
            long t0 = Stopwatch.GetTimestamp();
            body();
            samples[i] = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
        }

        Array.Sort(samples);
        double median = iterations % 2 == 1
            ? samples[iterations / 2]
            : (samples[iterations / 2 - 1] + samples[iterations / 2]) / 2.0;

        return new Stat(stage, subject, iterations, median, samples.Average(), samples[0], samples[^1], note);
    }

    private static int IterationsFromEnvironment(string variable, int fallback)
    {
        string? raw = Environment.GetEnvironmentVariable(variable);
        return int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) && n > 0 ? n : fallback;
    }

    /// <summary>Long-side fit preserving aspect ratio; never upscales.</summary>
    internal static Size DetectionSize(int width, int height, int longSide)
    {
        int currentLong = Math.Max(width, height);
        if (longSide <= 0 || longSide >= currentLong) return new Size(width, height);
        double scale = longSide / (double)currentLong;
        return new Size(
            Math.Max(1, (int)Math.Round(width * scale)),
            Math.Max(1, (int)Math.Round(height * scale)));
    }

    private static Mat ResizeTo(Mat frame, Size size)
    {
        if (size.Width == frame.Width && size.Height == frame.Height) return frame.Clone();
        var dst = new Mat();
        Cv2.Resize(frame, dst, size, 0, 0, InterpolationFlags.Area);
        return dst;
    }

    private static byte[] EncodeQ90(Mat frame) =>
        frame.ToBytes(".jpg", new[] { new ImageEncodingParam(ImwriteFlags.JpegQuality, 90) });

    /// <summary>
    /// Deterministic synthetic scene: smooth colour blobs, drawn shapes and text,
    /// plus mild per-pixel noise so JPEG work is not trivially small. Contains no
    /// faces and no camera material.
    /// </summary>
    private static Mat SyntheticFrame(int width, int height, int seed)
    {
        var frame = new Mat(height, width, MatType.CV_8UC3);
        Cv2.Randu(frame, new Scalar(0, 0, 0), new Scalar(255, 255, 255));
        Cv2.GaussianBlur(frame, frame, new Size(0, 0), sigmaX: Math.Max(8, width / 60.0));

        var rng = new Random(seed);
        for (int i = 0; i < 80; i++)
        {
            var color = new Scalar(rng.Next(256), rng.Next(256), rng.Next(256));
            int x = rng.Next(width), y = rng.Next(height);
            int w = rng.Next(20, Math.Max(21, width / 6)), h = rng.Next(20, Math.Max(21, height / 6));
            if (i % 3 == 0)
                Cv2.Rectangle(frame, new Rect(x, y, Math.Min(w, width - x), Math.Min(h, height - y)), color, rng.Next(2) == 0 ? -1 : 3);
            else if (i % 3 == 1)
                Cv2.Circle(frame, new Point(x, y), rng.Next(10, Math.Max(11, height / 8)), color, rng.Next(2) == 0 ? -1 : 2);
            else
                Cv2.Line(frame, new Point(x, y), new Point(rng.Next(width), rng.Next(height)), color, rng.Next(1, 6));
        }
        for (int i = 0; i < 24; i++)
        {
            Cv2.PutText(frame, $"CG-{seed}-{i:D2}", new Point(rng.Next(width), rng.Next(20, height)),
                HersheyFonts.HersheySimplex, 0.6 + rng.NextDouble() * 1.5, new Scalar(rng.Next(256), rng.Next(256), rng.Next(256)), 2);
        }

        using var noise = new Mat(height, width, MatType.CV_8UC3);
        Cv2.Randu(noise, new Scalar(0, 0, 0), new Scalar(14, 14, 14));
        Cv2.Add(frame, noise, frame);
        return frame;
    }

    /// <summary>A plausible frontal 5-point landmark layout for a centred box (no real face).</summary>
    private static CoreFaceDetection SyntheticDetection(int width, int height, int boxSize)
    {
        int x = width / 2 - boxSize / 2, y = height / 2 - boxSize / 2;
        float cx = x + boxSize / 2f, cy = y + boxSize / 2f, u = boxSize / 100f;
        return new CoreFaceDetection
        {
            Box = new FaceRect(x, y, boxSize, boxSize),
            Score = 0.95f,
            Landmarks = new[]
            {
                new FacePoint(cx - 18 * u, cy - 14 * u),
                new FacePoint(cx + 18 * u, cy - 14 * u),
                new FacePoint(cx, cy + 6 * u),
                new FacePoint(cx - 14 * u, cy + 26 * u),
                new FacePoint(cx + 14 * u, cy + 26 * u),
            }
        };
    }

    private static List<(int PersonId, float[] Embedding)> SyntheticTemplates(int count, int dims, int seed)
    {
        var list = new List<(int, float[])>(count);
        for (int i = 0; i < count; i++)
            list.Add((i / 3 + 1, UnitVector(dims, seed + i)));
        return list;
    }

    private static float[] UnitVector(int dims, int seed)
    {
        var rng = new Random(seed);
        var v = new float[dims];
        double norm = 0;
        for (int i = 0; i < dims; i++) { v[i] = (float)(rng.NextDouble() * 2 - 1); norm += v[i] * v[i]; }
        norm = Math.Sqrt(norm);
        for (int i = 0; i < dims; i++) v[i] = (float)(v[i] / norm);
        return v;
    }

    private static IEnumerable<(int PersonId, double Similarity)> Project(List<(int PersonId, float[] Embedding)> templates, float[] probe)
    {
        foreach (var (personId, embedding) in templates)
        {
            double dot = 0;
            for (int i = 0; i < probe.Length; i++) dot += probe[i] * embedding[i];
            yield return (personId, dot);
        }
    }

    /// <summary>
    /// Runs the raw ONNX graph once and reports each head's output shape. The
    /// grid-cell count per head gives the stride (input / sqrt(cells)), which is
    /// what bounds the smallest face the detector can place.
    /// </summary>
    private static IEnumerable<string> ProbeYuNetHeads(int width, int height)
    {
        using var net = CvDnn.ReadNetFromOnnx(Ai("yunet.onnx"));
        if (net == null || net.Empty())
        {
            yield return "| (model failed to load) | | | |";
            yield break;
        }

        using var input = new Mat(height, width, MatType.CV_8UC3, Scalar.All(127));
        using var blob = CvDnn.BlobFromImage(input, 1.0, new Size(width, height), default, swapRB: false, crop: false);
        net.SetInput(blob);

        string[] heads = { "cls_8", "obj_8", "bbox_8", "kps_8", "cls_16", "obj_16", "bbox_16", "kps_16", "cls_32", "obj_32", "bbox_32", "kps_32" };
        var outputs = heads.Select(_ => new Mat()).ToArray();
        try
        {
            net.Forward(outputs, heads);
            for (int i = 0; i < heads.Length; i++)
            {
                var m = outputs[i];
                var dims = Enumerable.Range(0, m.Dims).Select(d => m.Size(d)).ToArray();
                // Shape is [1, cells, channels]; cells = (W/stride)*(H/stride).
                long cells = dims.Length >= 2 ? dims[1] : 0;
                double stride = cells > 0 ? Math.Sqrt((double)width * height / cells) : double.NaN;
                yield return $"| {heads[i]} | {string.Join("x", dims)} | {cells} | {stride:F1} |";
            }
        }
        finally
        {
            foreach (var m in outputs) m.Dispose();
        }
    }

    private static string CpuName()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                object? name = Microsoft.Win32.Registry.GetValue(
                    @"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString", null);
                if (name is string s && !string.IsNullOrWhiteSpace(s)) return s.Trim();
            }
        }
        catch
        {
            // Fall through to the architecture string.
        }
        return RuntimeInformation.ProcessArchitecture.ToString();
    }

    private static string BuildConfiguration()
    {
#if DEBUG
        return "Debug (test project); OpenCV native is a release binary either way";
#else
        return "Release";
#endif
    }

    private static string FileSummary(string path) =>
        File.Exists(path) ? $"{Path.GetFileName(path)} ({new FileInfo(path).Length:N0} bytes)" : $"{Path.GetFileName(path)} (missing)";
}
