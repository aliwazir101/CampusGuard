namespace CampusGuard.Infrastructure.AI;

/// <summary>
/// R2: pure, unit-tested enrollment screening logic. Answers two questions
/// without touching models, disk or the database:
///
///  1. Does a CANDIDATE embedding (a photo someone is trying to enrol)
///     match any template belonging to a DIFFERENT person? This is the
///     enrollment-time gate: a blacklisted face re-enrolling as a fresh
///     "student" must hit their existing identity here, not sail through.
///
///  2. Do any two ALREADY-LOADED templates of different persons match each
///     other? This is the gallery integrity audit that flags duplicate
///     identities (the same face enrolled twice under two PersonIds) - the
///     root cause of margin fights and false Unknowns.
///
/// The embedder normally produces L2-normalized vectors. This class still
/// computes cosine similarity defensively so an unnormalized or numerically
/// imperfect vector can never produce a score outside the valid -1..1 range.
/// </summary>
public static class EnrollmentScreener
{
    public readonly record struct ScreeningHit(
        int PersonId,
        string PersonName,
        string Category,
        double Similarity);

    public readonly record struct CrossPersonConflict(
        int PersonAId,
        string PersonAName,
        string CategoryA,
        int PersonBId,
        string PersonBName,
        string CategoryB,
        double Similarity);

    public readonly record struct FaceQualityAssessment(
        bool IsUsable,
        string Code,
        string Message);

    /// <summary>
    /// U13.5.3: validates that a detected/aligned face contains enough
    /// complete facial geometry for a reliable one-image comparison.
    ///
    /// The black-padding ratio specifically catches alignment transforms
    /// that project a partial face outside the source image. Such crops can
    /// otherwise contain only a mouth or beard while still producing an
    /// embedding and a misleading nearest candidate.
    /// </summary>
    public static FaceQualityAssessment EvaluateFaceComparisonQuality(
        int imageWidth,
        int imageHeight,
        int boxX,
        int boxY,
        int boxWidth,
        int boxHeight,
        double detectionScore,
        IReadOnlyList<(double X, double Y)> landmarks,
        double blackPaddingRatio,
        double alignedSharpness)
    {
        if (imageWidth <= 0 ||
            imageHeight <= 0 ||
            boxWidth <= 0 ||
            boxHeight <= 0)
        {
            return Reject(
                "InvalidFaceGeometry",
                "the detected face geometry is invalid");
        }

        if (Math.Min(boxWidth, boxHeight) < 48)
        {
            return Reject(
                "FaceTooSmall",
                "the detected face is too small for a reliable comparison");
        }

        if (!double.IsFinite(detectionScore) ||
            detectionScore < 0.50d)
        {
            return Reject(
                "LowDetectionConfidence",
                "the face detection confidence is too low");
        }

        if (landmarks.Count != 5)
        {
            return Reject(
                "IncompleteFace",
                "both eyes, nose and mouth landmarks were not detected");
        }

        foreach (var landmark in landmarks)
        {
            if (!double.IsFinite(landmark.X) ||
                !double.IsFinite(landmark.Y) ||
                landmark.X < 0d ||
                landmark.Y < 0d ||
                landmark.X >= imageWidth ||
                landmark.Y >= imageHeight)
            {
                return Reject(
                    "IncompleteFace",
                    "one or more required facial landmarks are outside the image");
            }
        }

        var rightEye = landmarks[0];
        var leftEye = landmarks[1];
        var nose = landmarks[2];
        var rightMouth = landmarks[3];
        var leftMouth = landmarks[4];

        double eyeY = (rightEye.Y + leftEye.Y) / 2d;
        double mouthY = (rightMouth.Y + leftMouth.Y) / 2d;
        double eyeDistance = Distance(rightEye, leftEye);
        double mouthDistance = Distance(rightMouth, leftMouth);
        double verticalSpan = mouthY - eyeY;

        if (eyeY >= nose.Y ||
            nose.Y >= mouthY ||
            eyeDistance < boxWidth * 0.18d ||
            mouthDistance < boxWidth * 0.10d ||
            verticalSpan < boxHeight * 0.20d)
        {
            return Reject(
                "IncompleteFace",
                "the detected face is partial or its facial landmarks are incomplete");
        }

        double expandedLeft = boxX - boxWidth * 0.20d;
        double expandedTop = boxY - boxHeight * 0.20d;
        double expandedRight = boxX + boxWidth * 1.20d;
        double expandedBottom = boxY + boxHeight * 1.20d;

        if (landmarks.Any(point =>
            point.X < expandedLeft ||
            point.X > expandedRight ||
            point.Y < expandedTop ||
            point.Y > expandedBottom))
        {
            return Reject(
                "IncompleteFace",
                "the detected facial landmarks do not fit the face region");
        }

        if (!double.IsFinite(blackPaddingRatio) ||
            blackPaddingRatio > 0.30d)
        {
            return Reject(
                "PartialFace",
                "the aligned face is incomplete and contains excessive empty padding");
        }

        if (!double.IsFinite(alignedSharpness) ||
            alignedSharpness < 8d)
        {
            return Reject(
                "BlurredFace",
                "the detected face is too blurred for a reliable comparison");
        }

        return new FaceQualityAssessment(
            true,
            "Usable",
            "the detected face passed the comparison quality gate");
    }

    /// <summary>
    /// U13.5.4: small stored face crops are enlarged only for detection.
    /// The aligned recognition crop is still produced by the production
    /// aligner from the chosen normalized source variant.
    /// </summary>
    public static double GetDetectionUpscaleFactor(
        int width,
        int height)
    {
        if (width <= 0 || height <= 0)
        {
            return 1d;
        }

        int shortSide = Math.Min(width, height);

        if (shortSide >= 320)
        {
            return 1d;
        }

        return Math.Clamp(
            320d / shortSide,
            1d,
            3.5d);
    }

    /// <summary>
    /// Common orientation recovery angles, ordered from least disruptive
    /// to strongest correction. Used only when original detection fails.
    /// </summary>
    public static IReadOnlyList<double> GetDetectionRecoveryAngles() =>
        new[]
        {
            0d,
            -25d,
            25d,
            -40d,
            40d,
            -90d,
            90d,
            180d
        };

    /// <summary>
    /// REC-2: only an image whose long side is above this is down-scaled.
    /// </summary>
    public const int DetectionDownscaleMinLongSide = 640;

    /// <summary>
    /// REC-2: long sides of the down-scaled detection copies, largest first.
    /// YuNet misses a face that is very large in the frame (a close-up phone
    /// photo: a 530 px face in 1160x1280 is missed, the same photo at 960,
    /// 640 or 480 px is found), so a close-up is retried smaller.
    /// </summary>
    public static IReadOnlyList<int> DetectionDownscaleLongSides { get; } =
        new[] { 960, 640, 480 };

    /// <summary>
    /// REC-2: scale factors for the down-scaled detection copies, largest
    /// first. Empty unless the long side is above
    /// <see cref="DetectionDownscaleMinLongSide"/>; a target at or above the
    /// image's own long side is skipped (never an enlargement).
    /// </summary>
    public static IReadOnlyList<double> GetDetectionDownscaleFactors(
        int width,
        int height)
    {
        if (width <= 0 || height <= 0)
        {
            return Array.Empty<double>();
        }

        int longSide = Math.Max(width, height);

        if (longSide <= DetectionDownscaleMinLongSide)
        {
            return Array.Empty<double>();
        }

        return DetectionDownscaleLongSides
            .Where(target => target < longSide)
            .Select(target => target / (double)longSide)
            .ToArray();
    }

    /// <summary>One detection copy: rotated by AngleDegrees after scaling by Scale.</summary>
    public readonly record struct DetectionVariantStep(
        double AngleDegrees,
        double Scale);

    /// <summary>
    /// REC-2: every copy recovery tries, in order, after the original image
    /// (angle 0, scale 1) found no face. The original is never in the list.
    ///
    ///  1. A large image: angle 0 at each down-scale.
    ///  2. The U13.5 sweep exactly as before: every recovery angle at the
    ///     up-scale factor (1 unless the image is small; angle 0 only when it
    ///     is actually enlarged).
    ///  3. A large image: every other recovery angle at each down-scale.
    /// </summary>
    public static IReadOnlyList<DetectionVariantStep> GetDetectionRecoveryPlan(
        int width,
        int height)
    {
        var plan = new List<DetectionVariantStep>();
        var downscales = GetDetectionDownscaleFactors(width, height);
        double upscale = GetDetectionUpscaleFactor(width, height);
        var angles = GetDetectionRecoveryAngles();

        foreach (double factor in downscales)
        {
            plan.Add(new DetectionVariantStep(0d, factor));
        }

        foreach (double angle in angles)
        {
            // The unscaled original at angle 0 is tried before any plan.
            if (Math.Abs(angle) < 0.001d &&
                upscale <= 1.001d)
            {
                continue;
            }

            plan.Add(new DetectionVariantStep(angle, upscale));
        }

        foreach (double angle in angles)
        {
            if (Math.Abs(angle) < 0.001d)
            {
                continue;
            }

            foreach (double factor in downscales)
            {
                plan.Add(new DetectionVariantStep(angle, factor));
            }
        }

        return plan;
    }

    private static FaceQualityAssessment Reject(
        string code,
        string message) =>
        new(false, code, message);

    private static double Distance(
        (double X, double Y) first,
        (double X, double Y) second)
    {
        double dx = first.X - second.X;
        double dy = first.Y - second.Y;

        return Math.Sqrt(dx * dx + dy * dy);
    }

    /// <summary>
    /// Nearest active-gallery identity among templates not belonging to
    /// excludePersonId. The result is returned even when it is below the
    /// strict enrollment-conflict threshold so operator-facing diagnostics
    /// can distinguish "below threshold" from "no gallery candidate".
    /// </summary>
    public static ScreeningHit? FindBestOtherPersonCandidate(
        float[] candidate,
        IEnumerable<(int PersonId, string Name, string Category, float[] Embedding)> templates,
        int? excludePersonId)
    {
        ScreeningHit? best = null;

        foreach (var (personId, name, category, embedding) in templates)
        {
            if (excludePersonId.HasValue &&
                personId == excludePersonId.Value)
            {
                continue;
            }

            if (!TryCosineSimilarity(
                    candidate,
                    embedding,
                    out double similarity))
            {
                continue;
            }

            // A zero or negative score is not a useful identity candidate.
            // U13.5 previously treated the first zero-score template as the
            // winner, which made PersonId 1 appear for arbitrary images.
            if (similarity <= 0d)
            {
                continue;
            }

            if (best is null ||
                similarity > best.Value.Similarity ||
                (Math.Abs(similarity - best.Value.Similarity) < 0.0000001d &&
                 personId < best.Value.PersonId))
            {
                best = new ScreeningHit(
                    personId,
                    name,
                    category,
                    similarity);
            }
        }

        return best;
    }

    /// <summary>
    /// REC-1 R2: how many comparable templates the given person has and the
    /// best similarity of the candidate to any of them (the "does this face
    /// look like this person" evidence for a camera template). Best is 0 when
    /// Count is 0.
    /// </summary>
    public static (int Count, double Best) BestSimilarityForPerson(
        float[] candidate,
        IEnumerable<(int PersonId, string Name, string Category, float[] Embedding)> templates,
        int personId)
    {
        int count = 0;
        double best = 0d;

        foreach (var (templatePersonId, _, _, embedding) in templates)
        {
            if (templatePersonId != personId ||
                !TryCosineSimilarity(candidate, embedding, out double similarity))
            {
                continue;
            }

            count++;

            if (count == 1 || similarity > best)
            {
                best = similarity;
            }
        }

        return (count, best);
    }

    /// <summary>
    /// Best match that reaches the strict enrollment-conflict threshold.
    /// </summary>
    public static ScreeningHit? FindBestOtherPersonMatch(
        float[] candidate,
        IEnumerable<(int PersonId, string Name, string Category, float[] Embedding)> templates,
        int? excludePersonId,
        double threshold)
    {
        if (threshold <= 0d)
        {
            return null;
        }

        ScreeningHit? candidateHit =
            FindBestOtherPersonCandidate(
                candidate,
                templates,
                excludePersonId);

        return candidateHit is { } hit &&
               hit.Similarity >= threshold
            ? hit
            : null;
    }

    /// <summary>
    /// Cross-person template conflicts in a loaded gallery. Deduplicated
    /// per person PAIR, keeping the highest similarity for that pair, and
    /// ordered by similarity descending. O(n^2) - callers cap the input.
    /// </summary>
    public static List<CrossPersonConflict> FindCrossPersonConflicts(
        IReadOnlyList<(int PersonId, string Name, string Category, float[] Embedding)> templates,
        double threshold)
    {
        var byPair = new Dictionary<(int, int), CrossPersonConflict>();

        if (threshold <= 0)
            return new List<CrossPersonConflict>();

        for (int i = 0; i < templates.Count; i++)
        {
            for (int j = i + 1; j < templates.Count; j++)
            {
                if (templates[i].PersonId == templates[j].PersonId)
                    continue;

                double sim = CosineSimilarity(templates[i].Embedding, templates[j].Embedding);

                if (sim < threshold)
                    continue;

                var (a, b) = templates[i].PersonId < templates[j].PersonId
                    ? (templates[i], templates[j])
                    : (templates[j], templates[i]);

                var key = (a.PersonId, b.PersonId);

                if (!byPair.TryGetValue(key, out var existing) || sim > existing.Similarity)
                {
                    byPair[key] = new CrossPersonConflict(
                        a.PersonId, a.Name, a.Category,
                        b.PersonId, b.Name, b.Category,
                        sim);
                }
            }
        }

        return byPair.Values.OrderByDescending(c => c.Similarity).ToList();
    }

    private static double CosineSimilarity(float[] a, float[] b) =>
        TryCosineSimilarity(a, b, out double similarity)
            ? similarity
            : 0d;

    private static bool TryCosineSimilarity(
        float[] a,
        float[] b,
        out double similarity)
    {
        similarity = 0d;

        if (a.Length == 0 ||
            b.Length == 0 ||
            a.Length != b.Length)
        {
            return false;
        }

        double dot = 0d;
        double normA = 0d;
        double normB = 0d;

        for (int i = 0; i < a.Length; i++)
        {
            double left = a[i];
            double right = b[i];
            dot += left * right;
            normA += left * left;
            normB += right * right;
        }

        if (!double.IsFinite(dot) ||
            !double.IsFinite(normA) ||
            !double.IsFinite(normB) ||
            normA <= 0d ||
            normB <= 0d)
        {
            return false;
        }

        double denominator =
            Math.Sqrt(normA) * Math.Sqrt(normB);

        if (!double.IsFinite(denominator) ||
            denominator <= 0d)
        {
            return false;
        }

        double computed = dot / denominator;

        if (!double.IsFinite(computed))
        {
            return false;
        }

        similarity = Math.Clamp(computed, -1d, 1d);
        return true;
    }
}
