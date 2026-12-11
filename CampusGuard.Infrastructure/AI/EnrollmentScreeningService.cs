using CampusGuard.Core.Application.Persons;
using CampusGuard.Core.Application.Persons.Commands;
using CampusGuard.Core.Configuration;
using CampusGuard.Core.Domain.AI;
using CampusGuard.Core.Domain.Common;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OpenCvSharp;

namespace CampusGuard.Infrastructure.AI;

/// <summary>
/// R2: dashboard-side enrollment screening. Computes an embedding for each
/// uploaded photo and compares it against every
/// ACTIVE cached embedding in the database, resolved to persons via face
/// profiles - no loaded gallery required, so it works inside the Web
/// process.
///
/// R2.1 validates enrollment-photo hygiene as part of the same pass:
/// every photo must contain exactly one usable face by default. When the AI
/// models or cached gallery data are unavailable the result reports that
/// explicitly; Block mode fails closed before any person row or photo is
/// written.
/// </summary>
public sealed class EnrollmentScreeningService : IEnrollmentScreeningService, ICameraTemplateEvaluator
{
    private readonly ILogger<EnrollmentScreeningService> _logger;
    private readonly IServiceProvider _services;
    private readonly IFaceDatabase _database;
    private readonly RecognitionOptions _options;

    public EnrollmentScreeningService(
        ILogger<EnrollmentScreeningService> logger,
        IServiceProvider services,
        IFaceDatabase database,
        IOptions<RecognitionOptions> options)
    {
        _logger = logger;
        _services = services;
        _database = database;
        _options = options.Value;
    }

    public EnrollmentScreeningResult Screen(
        IReadOnlyList<UploadedPhoto> photos, int? excludePersonId)
    {
        using var scope = _services.CreateScope();

        IFaceDetector detector;
        IFaceAligner aligner;
        IFaceEmbedder embedder;

        try
        {
            detector = scope.ServiceProvider.GetRequiredService<IFaceDetector>();
            aligner = scope.ServiceProvider.GetRequiredService<IFaceAligner>();
            embedder = scope.ServiceProvider.GetRequiredService<IFaceEmbedder>();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "Enrollment screening unavailable: face AI services could not be created in this process.");
            return new EnrollmentScreeningResult(
                false,
                Array.Empty<EnrollmentScreeningConflict>(),
                "Face AI models are not available in the dashboard process.");
        }

        if (detector is MockFaceDetector ||
            aligner is MockFaceAligner ||
            embedder is MockFaceEmbedder)
        {
            _logger.LogError(
                "Enrollment screening refused to run with mock AI services. " +
                "CampusGuard.Web must use the same real OpenCV/SFace pipeline " +
                "as CampusGuard.VisionWorker.");

            return new EnrollmentScreeningResult(
                false,
                Array.Empty<EnrollmentScreeningConflict>(),
                "Face Compare is in demo AI mode. Restart CampusGuard after " +
                "enabling the real OpenCV/SFace models.");
        }

        List<(int PersonId, string Name, string Category, float[] Embedding)> gallery;

        try
        {
            gallery = BuildGallerySet(_database.LoadActiveEmbeddings());
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "Enrollment screening unavailable: cached embeddings could not be loaded.");
            return new EnrollmentScreeningResult(
                false,
                Array.Empty<EnrollmentScreeningConflict>(),
                "Cached face embeddings could not be loaded for screening.");
        }

        var conflicts = new List<EnrollmentScreeningConflict>();
        var candidates = new List<EnrollmentScreeningCandidate>();
        var previews = new List<EnrollmentScreeningPreview>();
        var diagnostics = new List<EnrollmentScreeningDiagnostic>();
        var problems = new List<EnrollmentScreeningProblem>();
        var detectedPhotos = new List<EnrollmentScreeningDetectedPhoto>();

        for (int i = 0; i < photos.Count; i++)
        {
            var photo = photos[i];
            string fileName = photo.FileName ?? $"photo {i + 1}";

            try
            {
                var detection =
                    DetectWithOrientationRecovery(
                        detector,
                        photo.Content,
                        fileName);

                var faces = detection.Faces;

                if (faces.Length == 0)
                {
                    problems.Add(new EnrollmentScreeningProblem(
                        i,
                        fileName,
                        EnrollmentScreeningProblem.NoClearFaceCode,
                        EnrollmentScreeningProblem.NoClearFaceMessage));
                    continue;
                }

                if (_options.EnrollmentRequireSingleFace && faces.Length != 1)
                {
                    problems.Add(new EnrollmentScreeningProblem(
                        i,
                        fileName,
                        "MultipleFaces",
                        $"{faces.Length} faces were detected; exactly one is required"));
                    continue;
                }

                var subject = faces
                    .OrderByDescending(f => (long)f.Box.Width * f.Box.Height)
                    .First();

                using var sourceImage = Cv2.ImDecode(
                    detection.SourceBytes,
                    ImreadModes.Color);

                if (sourceImage.Empty())
                {
                    problems.Add(new EnrollmentScreeningProblem(
                        i,
                        fileName,
                        "UnreadableImage",
                        "the source image could not be decoded"));
                    continue;
                }

                byte[] aligned = aligner.AlignAndCrop(
                    detection.SourceBytes,
                    subject);

                if (aligned.Length == 0)
                {
                    problems.Add(new EnrollmentScreeningProblem(
                        i,
                        fileName,
                        "AlignmentFailed",
                        "the detected face could not be aligned"));
                    continue;
                }

                previews.Add(new EnrollmentScreeningPreview(
                    i,
                    fileName,
                    aligned));

                using var alignedImage = Cv2.ImDecode(
                    aligned,
                    ImreadModes.Color);

                if (alignedImage.Empty())
                {
                    problems.Add(new EnrollmentScreeningProblem(
                        i,
                        fileName,
                        "AlignmentFailed",
                        "the aligned face crop could not be decoded"));
                    continue;
                }

                double blackPaddingRatio =
                    MeasureBlackPaddingRatio(alignedImage);

                double sharpness =
                    MeasureAlignedSharpness(aligned);

                var quality =
                    EnrollmentScreener.EvaluateFaceComparisonQuality(
                        sourceImage.Width,
                        sourceImage.Height,
                        subject.Box.X,
                        subject.Box.Y,
                        subject.Box.Width,
                        subject.Box.Height,
                        subject.Score,
                        subject.Landmarks
                            .Select(point =>
                                (
                                    X: (double)point.X,
                                    Y: (double)point.Y
                                ))
                            .ToArray(),
                        blackPaddingRatio,
                        sharpness);

                if (!quality.IsUsable)
                {
                    _logger.LogInformation(
                        "Face comparison quality rejected '{File}': " +
                        "{Code}; padding={Padding:F3}; sharpness={Sharpness:F1}.",
                        fileName,
                        quality.Code,
                        blackPaddingRatio,
                        sharpness);

                    problems.Add(new EnrollmentScreeningProblem(
                        i,
                        fileName,
                        quality.Code,
                        quality.Message));
                    continue;
                }

                float[]? embedding = embedder.GetEmbedding(aligned);

                if (embedding == null || embedding.Length == 0)
                {
                    problems.Add(new EnrollmentScreeningProblem(
                        i,
                        fileName,
                        "EmbeddingFailed",
                        "a recognition template could not be generated"));
                    continue;
                }

                // REC-2: the enrolment command saves exactly these bytes, so
                // the Worker's gallery detects on the image this face was
                // found in (the upload itself unless recovery was needed).
                detectedPhotos.Add(new EnrollmentScreeningDetectedPhoto(
                    i,
                    detection.SourceBytes,
                    Recovered: !ReferenceEquals(
                        detection.SourceBytes,
                        photo.Content)));

                int comparableTemplateCount = gallery.Count(item =>
                    item.Embedding.Length == embedding.Length &&
                    item.Embedding.Length > 0);

                diagnostics.Add(new EnrollmentScreeningDiagnostic(
                    i,
                    embedding.Length,
                    gallery.Count,
                    comparableTemplateCount));

                if (gallery.Count > 0 &&
                    comparableTemplateCount == 0)
                {
                    _logger.LogWarning(
                        "Face Compare embedding dimension {CandidateDimension} " +
                        "has no compatible cached gallery template among {GalleryCount} rows.",
                        embedding.Length,
                        gallery.Count);
                }

                var nearest =
                    EnrollmentScreener.FindBestOtherPersonCandidate(
                        embedding,
                        gallery,
                        excludePersonId);

                if (nearest is { } candidate)
                {
                    candidates.Add(new EnrollmentScreeningCandidate(
                        i,
                        fileName,
                        candidate.PersonId,
                        candidate.PersonName,
                        candidate.Category,
                        candidate.Similarity));

                    if (candidate.Similarity >=
                        _options.EnrollmentScreeningThreshold)
                    {
                        conflicts.Add(new EnrollmentScreeningConflict(
                            i,
                            fileName,
                            candidate.PersonId,
                            candidate.PersonName,
                            candidate.Category,
                            candidate.Similarity));
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex,
                    "Enrollment screening failed for photo '{File}'.",
                    fileName);

                problems.Add(new EnrollmentScreeningProblem(
                    i,
                    fileName,
                    "ProcessingError",
                    "the photo could not be processed by face screening"));
            }
        }

        return new EnrollmentScreeningResult(
            true,
            conflicts,
            Problems: problems,
            Candidates: candidates,
            ScreeningThreshold:
                _options.EnrollmentScreeningThreshold,
            Previews: previews,
            Diagnostics: diagnostics,
            DetectedPhotos: detectedPhotos);
    }

    /// <summary>
    /// REC-1 R2: measures the one face in a camera evidence image (the crop
    /// the Worker saved for a Camera Matches or Unknown Persons event) and
    /// compares it with the cached gallery. It only measures; every decision
    /// (quality gate, block, warning, cap) is made in Core by
    /// CameraTemplateReview.
    ///
    /// Exactly one face must be found. The stored image is tried first; a
    /// small crop the detector cannot read is enlarged (never rotated) and
    /// tried once more. TemplateBytes are the bytes detection succeeded on, so
    /// the Worker's gallery, which detects on the saved file as it is, finds
    /// the same single face. The face size is reported in the STORED image's
    /// pixels.
    /// </summary>
    public CameraTemplateEvaluation Evaluate(byte[] imageBytes, int personId, IReadOnlyList<FaceEmbedding> galleryTemplates)
    {
        using var scope = _services.CreateScope();

        IFaceDetector detector;
        IFaceAligner aligner;
        IFaceEmbedder embedder;

        try
        {
            detector = scope.ServiceProvider.GetRequiredService<IFaceDetector>();
            aligner = scope.ServiceProvider.GetRequiredService<IFaceAligner>();
            embedder = scope.ServiceProvider.GetRequiredService<IFaceEmbedder>();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "Camera template screening unavailable: face AI services could not be created in this process.");
            return new CameraTemplateEvaluation(
                false, "Face AI models are not available in the dashboard process.");
        }

        if (detector is MockFaceDetector ||
            aligner is MockFaceAligner ||
            embedder is MockFaceEmbedder)
        {
            _logger.LogError(
                "Camera template screening refused to run with mock AI services.");
            return new CameraTemplateEvaluation(
                false, "The dashboard is in demo AI mode; the real face models are required.");
        }

        List<(int PersonId, string Name, string Category, float[] Embedding)> gallery;

        try
        {
            gallery = BuildGallerySet(galleryTemplates ?? throw new ArgumentNullException(nameof(galleryTemplates)));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "Camera template screening unavailable: cached embeddings could not be loaded.");
            return new CameraTemplateEvaluation(
                false, "Cached face embeddings could not be loaded for screening.");
        }

        try
        {
            using var original = Cv2.ImDecode(imageBytes, ImreadModes.Color);

            if (original.Empty())
            {
                return CameraTemplateProblem(
                    "UnreadableImage", "the snapshot could not be decoded");
            }

            byte[] source = imageBytes;
            int sourceWidth = original.Width;
            int sourceHeight = original.Height;
            double scale = 1d;

            CoreFaceDetection[] faces =
                detector.Detect(source) ?? Array.Empty<CoreFaceDetection>();

            if (faces.Length == 0)
            {
                double upscale = EnrollmentScreener.GetDetectionUpscaleFactor(
                    original.Width, original.Height);

                if (upscale > 1.001d)
                {
                    byte[] enlarged = CreateDetectionVariant(original, 0d, upscale);

                    if (enlarged.Length > 0)
                    {
                        faces = detector.Detect(enlarged) ?? Array.Empty<CoreFaceDetection>();

                        if (faces.Length > 0)
                        {
                            source = enlarged;
                            scale = upscale;
                            sourceWidth = Math.Max(1, (int)Math.Round(original.Width * upscale));
                            sourceHeight = Math.Max(1, (int)Math.Round(original.Height * upscale));
                        }
                    }
                }
            }

            if (faces.Length == 0)
            {
                return CameraTemplateProblem(
                    "NoFace", "no face was detected in the snapshot");
            }

            if (faces.Length != 1)
            {
                return CameraTemplateProblem(
                    "MultipleFaces",
                    $"{faces.Length} faces were detected in the snapshot; exactly one is required");
            }

            var subject = faces[0];
            byte[] aligned = aligner.AlignAndCrop(source, subject);

            if (aligned.Length == 0)
            {
                return CameraTemplateProblem(
                    "AlignmentFailed", "the detected face could not be aligned");
            }

            using var alignedImage = Cv2.ImDecode(aligned, ImreadModes.Color);

            if (alignedImage.Empty())
            {
                return CameraTemplateProblem(
                    "AlignmentFailed", "the aligned face crop could not be decoded");
            }

            double blackPaddingRatio = MeasureBlackPaddingRatio(alignedImage);
            double sharpness = MeasureAlignedSharpness(aligned);

            var structure = EnrollmentScreener.EvaluateFaceComparisonQuality(
                sourceWidth,
                sourceHeight,
                subject.Box.X,
                subject.Box.Y,
                subject.Box.Width,
                subject.Box.Height,
                subject.Score,
                subject.Landmarks
                    .Select(point => (X: (double)point.X, Y: (double)point.Y))
                    .ToArray(),
                blackPaddingRatio,
                sharpness);

            // A face that is cut off or has no usable landmarks stops here.
            // Size, blur and detection score go to the stricter Core gate,
            // which reports them with their numbers.
            if (!structure.IsUsable &&
                structure.Code is "InvalidFaceGeometry" or "IncompleteFace" or "PartialFace")
            {
                return CameraTemplateProblem(structure.Code, structure.Message);
            }

            float[]? embedding = embedder.GetEmbedding(aligned);

            if (embedding == null || embedding.Length == 0)
            {
                return CameraTemplateProblem(
                    "EmbeddingFailed", "a recognition template could not be generated");
            }

            // A gallery that cannot be compared with this model must never
            // look like "matches nobody": the block would silently pass.
            if (gallery.Count > 0 &&
                !gallery.Any(item => item.Embedding.Length == embedding.Length))
            {
                _logger.LogWarning(
                    "Camera template screening unavailable: embedding dimension {Dimension} " +
                    "matches none of the {GalleryCount} cached gallery templates.",
                    embedding.Length,
                    gallery.Count);
                return new CameraTemplateEvaluation(
                    false, "The cached gallery templates are not comparable with the current face model.");
            }

            var nearestOther = EnrollmentScreener.FindBestOtherPersonCandidate(
                embedding, gallery, personId);
            var own = EnrollmentScreener.BestSimilarityForPerson(
                embedding, gallery, personId);

            int faceSizePx = (int)Math.Round(
                Math.Min(subject.Box.Width, subject.Box.Height) / scale);

            return new CameraTemplateEvaluation(
                true,
                TemplateBytes: source,
                Measurement: new CameraTemplateMeasurement(
                    faceSizePx,
                    subject.Score,
                    sharpness,
                    subject.Landmarks
                        .Select(point => new TemplateLandmark(point.X, point.Y))
                        .ToArray()),
                OwnTemplateCount: own.Count,
                BestOwnSimilarity: own.Best,
                BestOther: nearestOther is { } hit
                    ? new CameraTemplateOtherMatch(
                        hit.PersonId, hit.PersonName, hit.Category, hit.Similarity)
                    : null);
        }
        catch (Exception ex)
        {
            // The exception text can carry a path; the type is enough here.
            _logger.LogWarning(
                "Camera template screening failed for PersonId {PersonId} ({ErrorType}).",
                personId,
                ex.GetType().Name);

            return CameraTemplateProblem(
                "ProcessingError", "the snapshot could not be processed by face screening");
        }
    }

    private static CameraTemplateEvaluation CameraTemplateProblem(
        string code, string message) =>
        new(true, ProblemCode: code, ProblemMessage: message);

    private readonly record struct DetectionAttempt(
        byte[] SourceBytes,
        CoreFaceDetection[] Faces,
        double RotationDegrees,
        double Scale,
        string Mode);

    private DetectionAttempt DetectWithOrientationRecovery(
        IFaceDetector detector,
        byte[] originalBytes,
        string fileName)
    {
        CoreFaceDetection[] originalFaces =
            detector.Detect(originalBytes) ??
            Array.Empty<CoreFaceDetection>();

        // Preserve existing behavior whenever the production detector
        // succeeds on the original image. Recovery is fallback-only.
        if (originalFaces.Length > 0)
        {
            return new DetectionAttempt(
                originalBytes,
                originalFaces,
                0d,
                1d,
                "Original");
        }

        using var original = Cv2.ImDecode(
            originalBytes,
            ImreadModes.Color);

        if (original.Empty())
        {
            return new DetectionAttempt(
                originalBytes,
                Array.Empty<CoreFaceDetection>(),
                0d,
                1d,
                "Unreadable");
        }

        // REC-2: a large image is first retried smaller at angle 0 (YuNet
        // misses a face that fills a close-up), then the U13.5 sweep runs as
        // before, then the other angles at the smaller sizes.
        var plan =
            EnrollmentScreener.GetDetectionRecoveryPlan(
                original.Width,
                original.Height);

        DetectionAttempt? bestSingle = null;
        DetectionAttempt? firstMultiple = null;

        foreach (var step in plan)
        {
            double angle = step.AngleDegrees;
            double scale = step.Scale;

            byte[] variantBytes =
                CreateDetectionVariant(
                    original,
                    angle,
                    scale);

            if (variantBytes.Length == 0)
            {
                continue;
            }

            CoreFaceDetection[] variantFaces =
                detector.Detect(variantBytes) ??
                Array.Empty<CoreFaceDetection>();

            if (variantFaces.Length == 0)
            {
                continue;
            }

            var attempt = new DetectionAttempt(
                variantBytes,
                variantFaces,
                angle,
                scale,
                "OrientationRecovery");

            if (variantFaces.Length > 1)
            {
                firstMultiple ??= attempt;
                continue;
            }

            var face = variantFaces[0];

            if (bestSingle is null ||
                DetectionRank(face) >
                DetectionRank(bestSingle.Value.Faces[0]))
            {
                bestSingle = attempt;
            }

            if (face.Score >= 0.75f &&
                Math.Min(
                    face.Box.Width,
                    face.Box.Height) >= 80)
            {
                break;
            }
        }

        if (bestSingle is { } recovered)
        {
            _logger.LogInformation(
                "Face Compare orientation recovery succeeded for " +
                "'{File}': rotation={Rotation:F0} deg, scale={Scale:F2}, " +
                "score={Score:F2}, face={Width}x{Height}.",
                fileName,
                recovered.RotationDegrees,
                recovered.Scale,
                recovered.Faces[0].Score,
                recovered.Faces[0].Box.Width,
                recovered.Faces[0].Box.Height);

            return recovered;
        }

        if (firstMultiple is { } multiple)
        {
            _logger.LogInformation(
                "Face Compare orientation recovery found {Count} faces " +
                "for '{File}'.",
                multiple.Faces.Length,
                fileName);

            return multiple;
        }

        _logger.LogInformation(
            "Face Compare orientation recovery found no usable face " +
            "for '{File}' after {Count} orientation and scale attempts.",
            fileName,
            plan.Count);

        return new DetectionAttempt(
            originalBytes,
            Array.Empty<CoreFaceDetection>(),
            0d,
            1d,
            "NotFound");
    }

    private static double DetectionRank(
        CoreFaceDetection face)
    {
        double side =
            Math.Min(
                face.Box.Width,
                face.Box.Height);

        return face.Score * 1000d + side;
    }

    private static byte[] CreateDetectionVariant(
        Mat original,
        double angleDegrees,
        double scale)
    {
        int scaledWidth = Math.Max(
            1,
            (int)Math.Round(original.Width * scale));

        int scaledHeight = Math.Max(
            1,
            (int)Math.Round(original.Height * scale));

        using var scaled = new Mat();

        // REC-2: a reduced copy uses INTER_AREA (as the camera path does);
        // enlargement and the same-size copy are unchanged.
        Cv2.Resize(
            original,
            scaled,
            new Size(scaledWidth, scaledHeight),
            0d,
            0d,
            scale > 1d
                ? InterpolationFlags.Cubic
                : scale < 1d
                    ? InterpolationFlags.Area
                    : InterpolationFlags.Linear);

        using var output = new Mat();

        if (Math.Abs(angleDegrees) < 0.001d)
        {
            scaled.CopyTo(output);
        }
        else
        {
            var center = new Point2f(
                scaled.Width / 2f,
                scaled.Height / 2f);

            using var matrix =
                Cv2.GetRotationMatrix2D(
                    center,
                    angleDegrees,
                    1d);

            double radians =
                angleDegrees * Math.PI / 180d;

            double absCos = Math.Abs(Math.Cos(radians));
            double absSin = Math.Abs(Math.Sin(radians));

            int boundWidth = Math.Max(
                1,
                (int)Math.Ceiling(
                    scaled.Height * absSin +
                    scaled.Width * absCos));

            int boundHeight = Math.Max(
                1,
                (int)Math.Ceiling(
                    scaled.Height * absCos +
                    scaled.Width * absSin));

            matrix.Set<double>(
                0,
                2,
                matrix.At<double>(0, 2) +
                boundWidth / 2d -
                center.X);

            matrix.Set<double>(
                1,
                2,
                matrix.At<double>(1, 2) +
                boundHeight / 2d -
                center.Y);

            Cv2.WarpAffine(
                scaled,
                output,
                matrix,
                new Size(
                    boundWidth,
                    boundHeight),
                InterpolationFlags.Linear,
                BorderTypes.Reflect101);
        }

        // A recovered copy may be saved as the enrolment file (REC-2), under
        // this extension.
        Cv2.ImEncode(
            EnrollmentScreeningDetectedPhoto.RecoveredExtension,
            output,
            out var encoded);

        return encoded ?? Array.Empty<byte>();
    }

    private static double MeasureBlackPaddingRatio(
        Mat alignedImage)
    {
        if (alignedImage.Empty() ||
            alignedImage.Rows <= 0 ||
            alignedImage.Cols <= 0)
        {
            return 1d;
        }

        using var blackMask = new Mat();

        Cv2.InRange(
            alignedImage,
            new Scalar(0, 0, 0),
            new Scalar(6, 6, 6),
            blackMask);

        double blackPixels = Cv2.CountNonZero(blackMask);
        double totalPixels =
            (double)alignedImage.Rows * alignedImage.Cols;

        return totalPixels <= 0d
            ? 1d
            : blackPixels / totalPixels;
    }

    private static double MeasureAlignedSharpness(
        byte[] alignedBytes)
    {
        using var gray = Cv2.ImDecode(
            alignedBytes,
            ImreadModes.Grayscale);

        if (gray.Empty())
        {
            return 0d;
        }

        using var laplacian = new Mat();

        Cv2.Laplacian(
            gray,
            laplacian,
            MatType.CV_64F);

        Cv2.MeanStdDev(
            laplacian,
            out _,
            out var sigma);

        return sigma.Val0 * sigma.Val0;
    }

    private List<(int PersonId, string Name, string Category, float[] Embedding)> BuildGallerySet(IEnumerable<FaceEmbedding> rows)
    {
        var persons = _database.GetPersons().ToList();
        var profileToPerson = new Dictionary<int, Person>();

        foreach (var person in persons)
        {
            foreach (var profile in _database.GetFaceProfiles(person.Id))
                profileToPerson[profile.Id] = person;
        }

        var categories = BuildCategories();
        var gallery = new List<(int, string, string, float[])>();

        foreach (var row in rows)
        {
            if (row.Embedding.Length == 0)
                continue;

            if (!profileToPerson.TryGetValue(row.ProfileId, out var person))
                continue;

            string category = categories.TryGetValue(person.Id, out var c)
                ? c
                : PersonCategory.Normal;

            gallery.Add((person.Id, person.Name, category, row.Embedding));
        }

        return gallery;
    }

    private Dictionary<int, string> BuildCategories()
    {
        var categories = new Dictionary<int, string>();

        foreach (var watchlist in _database.GetWatchlists())
        {
            string category;

            if (watchlist.Name.Equals("Blacklist", StringComparison.OrdinalIgnoreCase))
                category = PersonCategory.Blacklist;
            else if (watchlist.Name.Equals("VIP", StringComparison.OrdinalIgnoreCase))
                category = PersonCategory.Vip;
            else
                continue;

            foreach (var entry in _database.GetWatchlistEntries(watchlist.Id))
            {
                if (entry.PersonId is int personId)
                {
                    // Blacklist wins if a person is somehow on both lists.
                    if (category == PersonCategory.Blacklist ||
                        !categories.ContainsKey(personId))
                    {
                        categories[personId] = category;
                    }
                }
            }
        }

        return categories;
    }
}
