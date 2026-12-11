using CampusGuard.Core.Application.Persons.Commands;
using CampusGuard.Core.Configuration;
using CampusGuard.Core.Domain.AI;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Infrastructure.AI;
using CampusGuard.Infrastructure.Persistence;
using Xunit;

namespace CampusGuard.Tests;

/// <summary>
/// R2 EnrollmentScreening: pure screener logic, the cross-person gallery
/// integrity audit, and the dashboard upload handler's block / admin
/// override / warn / honest-degrade behavior.
/// </summary>
public class EnrollmentScreeningTests
{
    // ------------------------------------------------------------------
    // Pure screener: FindBestOtherPersonMatch
    // ------------------------------------------------------------------

    private static readonly float[] AxisX = { 1f, 0f, 0f };
    private static readonly float[] AxisY = { 0f, 1f, 0f };

    private static (int, string, string, float[]) T(
        int personId, string name, string category, float[] embedding)
        => (personId, name, category, embedding);

    [Fact]
    public void FaceQuality_CompleteFace_Passes()
    {
        var quality =
            EnrollmentScreener.EvaluateFaceComparisonQuality(
                imageWidth: 640,
                imageHeight: 480,
                boxX: 200,
                boxY: 100,
                boxWidth: 180,
                boxHeight: 220,
                detectionScore: 0.94,
                landmarks: new[]
                {
                    (245d, 165d),
                    (330d, 165d),
                    (288d, 215d),
                    (255d, 270d),
                    (320d, 270d)
                },
                blackPaddingRatio: 0.01,
                alignedSharpness: 80d);

        Assert.True(quality.IsUsable);
        Assert.Equal("Usable", quality.Code);
    }

    [Fact]
    public void FaceQuality_BlackPaddedPartialCrop_IsRejected()
    {
        var quality =
            EnrollmentScreener.EvaluateFaceComparisonQuality(
                imageWidth: 640,
                imageHeight: 480,
                boxX: 200,
                boxY: 100,
                boxWidth: 180,
                boxHeight: 220,
                detectionScore: 0.94,
                landmarks: new[]
                {
                    (245d, 165d),
                    (330d, 165d),
                    (288d, 215d),
                    (255d, 270d),
                    (320d, 270d)
                },
                blackPaddingRatio: 0.42,
                alignedSharpness: 80d);

        Assert.False(quality.IsUsable);
        Assert.Equal("PartialFace", quality.Code);
    }

    [Fact]
    public void FaceQuality_MissingEyeToMouthGeometry_IsRejected()
    {
        var quality =
            EnrollmentScreener.EvaluateFaceComparisonQuality(
                imageWidth: 640,
                imageHeight: 480,
                boxX: 200,
                boxY: 100,
                boxWidth: 180,
                boxHeight: 220,
                detectionScore: 0.94,
                landmarks: new[]
                {
                    (245d, 220d),
                    (330d, 220d),
                    (288d, 205d),
                    (255d, 270d),
                    (320d, 270d)
                },
                blackPaddingRatio: 0.01,
                alignedSharpness: 80d);

        Assert.False(quality.IsUsable);
        Assert.Equal("IncompleteFace", quality.Code);
    }

    [Fact]
    public void FaceQuality_TinyFace_IsRejected()
    {
        var quality =
            EnrollmentScreener.EvaluateFaceComparisonQuality(
                imageWidth: 640,
                imageHeight: 480,
                boxX: 200,
                boxY: 100,
                boxWidth: 40,
                boxHeight: 45,
                detectionScore: 0.94,
                landmarks: new[]
                {
                    (210d, 115d),
                    (235d, 115d),
                    (223d, 130d),
                    (213d, 145d),
                    (233d, 145d)
                },
                blackPaddingRatio: 0.01,
                alignedSharpness: 80d);

        Assert.False(quality.IsUsable);
        Assert.Equal("FaceTooSmall", quality.Code);
    }

    [Fact]
    public void FaceQuality_BlurredAlignedCrop_IsRejected()
    {
        var quality =
            EnrollmentScreener.EvaluateFaceComparisonQuality(
                imageWidth: 640,
                imageHeight: 480,
                boxX: 200,
                boxY: 100,
                boxWidth: 180,
                boxHeight: 220,
                detectionScore: 0.94,
                landmarks: new[]
                {
                    (245d, 165d),
                    (330d, 165d),
                    (288d, 215d),
                    (255d, 270d),
                    (320d, 270d)
                },
                blackPaddingRatio: 0.01,
                alignedSharpness: 7d);

        Assert.False(quality.IsUsable);
        Assert.Equal("BlurredFace", quality.Code);
    }

    [Fact]
    public void FaceQuality_CompleteLowResolutionCrop_PassesAfterEnhancement()
    {
        var quality =
            EnrollmentScreener.EvaluateFaceComparisonQuality(
                imageWidth: 320,
                imageHeight: 320,
                boxX: 70,
                boxY: 45,
                boxWidth: 120,
                boxHeight: 150,
                detectionScore: 0.66,
                landmarks: new[]
                {
                    (98d, 92d),
                    (158d, 92d),
                    (128d, 126d),
                    (105d, 160d),
                    (151d, 160d)
                },
                blackPaddingRatio: 0.24,
                alignedSharpness: 12d);

        Assert.True(quality.IsUsable);
    }

    [Fact]
    public void DetectionUpscaleFactor_EnlargesSmallStoredCrop()
    {
        double factor =
            EnrollmentScreener.GetDetectionUpscaleFactor(
                110,
                105);

        Assert.InRange(factor, 3.04d, 3.06d);
    }

    [Fact]
    public void DetectionRecoveryAngles_CoverTiltedAndSidewaysFaces()
    {
        var angles =
            EnrollmentScreener.GetDetectionRecoveryAngles();

        Assert.Contains(-40d, angles);
        Assert.Contains(40d, angles);
        Assert.Contains(-90d, angles);
        Assert.Contains(90d, angles);
        Assert.Contains(180d, angles);
    }

    // ------------------------------------------------------------------
    // REC-2: down-scale recovery for close-up photos
    // ------------------------------------------------------------------

    [Theory]
    [InlineData(1160, 1280, new[] { 960, 640, 480 })]  // the rehearsal close-up
    [InlineData(4000, 3000, new[] { 960, 640, 480 })]  // a 12 MP phone photo
    [InlineData(1280, 720, new[] { 960, 640, 480 })]
    [InlineData(800, 600, new[] { 640, 480 })]         // 960 would enlarge it
    [InlineData(641, 300, new[] { 640, 480 })]
    [InlineData(640, 480, new int[0])]                  // not above 640: never reduced
    [InlineData(480, 640, new int[0])]
    [InlineData(110, 105, new int[0])]
    [InlineData(0, 0, new int[0])]
    public void DetectionDownscale_OnlyLargeImages_ToLongSides960_640_480(
        int width, int height, int[] expectedLongSides)
    {
        var factors = EnrollmentScreener.GetDetectionDownscaleFactors(width, height);

        int longSide = Math.Max(width, height);
        Assert.Equal(
            expectedLongSides,
            factors.Select(f => (int)Math.Round(longSide * f)).ToArray());
        Assert.All(factors, f => Assert.InRange(f, 0.0001d, 0.9999d));
    }

    [Fact]
    public void DetectionRecoveryPlan_LargeImage_SmallerAtAngleZeroFirst_ThenTheOldSweep_ThenAnglesSmaller()
    {
        var plan = EnrollmentScreener.GetDetectionRecoveryPlan(1160, 1280);
        var downscales = new[] { 960 / 1280d, 640 / 1280d, 480 / 1280d };
        var otherAngles = EnrollmentScreener.GetDetectionRecoveryAngles()
            .Where(angle => angle != 0d)
            .ToArray();

        var expected = new List<EnrollmentScreener.DetectionVariantStep>();
        expected.AddRange(downscales.Select(s => new EnrollmentScreener.DetectionVariantStep(0d, s)));
        expected.AddRange(otherAngles.Select(a => new EnrollmentScreener.DetectionVariantStep(a, 1d)));
        foreach (double angle in otherAngles)
            expected.AddRange(downscales.Select(s => new EnrollmentScreener.DetectionVariantStep(angle, s)));

        Assert.Equal(expected, plan);
        // The original (angle 0, scale 1) is tried before the plan, never in it.
        Assert.DoesNotContain(new EnrollmentScreener.DetectionVariantStep(0d, 1d), plan);
    }

    [Fact]
    public void DetectionRecoveryPlan_SmallImage_StillEnlarged_NeverReduced()
    {
        var plan = EnrollmentScreener.GetDetectionRecoveryPlan(110, 105);
        double upscale = EnrollmentScreener.GetDetectionUpscaleFactor(110, 105);

        // Exactly the U13.5 sweep: every angle (0 included) at the enlargement.
        Assert.Equal(
            EnrollmentScreener.GetDetectionRecoveryAngles()
                .Select(a => new EnrollmentScreener.DetectionVariantStep(a, upscale)),
            plan);
        Assert.All(plan, step => Assert.True(step.Scale > 3d));
    }

    [Fact]
    public void DetectionRecoveryPlan_MidSizeImage_IsTheOldRotationSweep()
    {
        var plan = EnrollmentScreener.GetDetectionRecoveryPlan(640, 480);

        Assert.Equal(
            EnrollmentScreener.GetDetectionRecoveryAngles()
                .Where(a => a != 0d)
                .Select(a => new EnrollmentScreener.DetectionVariantStep(a, 1d)),
            plan);
    }

    [Fact]
    public void OtherPersonMatch_ExcludesOwnPerson()
    {
        var templates = new[] { T(7, "Self", PersonCategory.Normal, AxisX) };

        var hit = EnrollmentScreener.FindBestOtherPersonMatch(
            AxisX, templates, excludePersonId: 7, threshold: 0.55);

        Assert.Null(hit);
    }

    [Fact]
    public void OtherPersonMatch_BelowThreshold_ReturnsNull()
    {
        var templates = new[] { T(1, "Other", PersonCategory.Normal, AxisY) };

        var hit = EnrollmentScreener.FindBestOtherPersonMatch(
            AxisX, templates, excludePersonId: null, threshold: 0.55);

        Assert.Null(hit);
    }

    [Fact]
    public void BestCandidate_BelowThreshold_IsStillReturned()
    {
        float[] belowThreshold =
        {
            0.50f,
            0.8660254f,
            0f
        };

        var templates = new[]
        {
            T(
                8,
                "Closest Person",
                PersonCategory.Normal,
                belowThreshold)
        };

        var candidate =
            EnrollmentScreener.FindBestOtherPersonCandidate(
                AxisX,
                templates,
                excludePersonId: null);

        var strictHit =
            EnrollmentScreener.FindBestOtherPersonMatch(
                AxisX,
                templates,
                excludePersonId: null,
                threshold: 0.55);

        Assert.NotNull(candidate);
        Assert.Equal(8, candidate!.Value.PersonId);
        Assert.InRange(
            candidate.Value.Similarity,
            0.49d,
            0.51d);
        Assert.Null(strictHit);
    }

    [Fact]
    public void BestCandidate_ZeroSimilarity_ReturnsNullInsteadOfFirstPerson()
    {
        var candidate =
            EnrollmentScreener.FindBestOtherPersonCandidate(
                AxisX,
                new[]
                {
                    T(1, "First Person", PersonCategory.Normal, AxisY),
                    T(2, "Second Person", PersonCategory.Vip, AxisY)
                },
                excludePersonId: null);

        Assert.Null(candidate);
    }

    [Fact]
    public void BestCandidate_DimensionMismatch_ReturnsNull()
    {
        var candidate =
            EnrollmentScreener.FindBestOtherPersonCandidate(
                AxisX,
                new[]
                {
                    T(
                        1,
                        "Wrong Dimension",
                        PersonCategory.Normal,
                        new[] { 1f, 0f })
                },
                excludePersonId: null);

        Assert.Null(candidate);
    }

    [Fact]
    public void BestCandidate_PicksNearestEvenWhenAllAreBelowThreshold()
    {
        float[] weaker =
        {
            0.30f,
            0.9539392f,
            0f
        };

        float[] stronger =
        {
            0.52f,
            0.8541663f,
            0f
        };

        var candidate =
            EnrollmentScreener.FindBestOtherPersonCandidate(
                AxisX,
                new[]
                {
                    T(1, "Weaker", PersonCategory.Normal, weaker),
                    T(2, "Stronger", PersonCategory.Vip, stronger)
                },
                excludePersonId: null);

        Assert.NotNull(candidate);
        Assert.Equal(2, candidate!.Value.PersonId);
        Assert.Equal(PersonCategory.Vip, candidate.Value.Category);
        Assert.InRange(
            candidate.Value.Similarity,
            0.51d,
            0.53d);
    }

    [Fact]
    public void OtherPersonMatch_PicksBestAcrossPersons()
    {
        float[] close = { 0.8f, 0.6f, 0f };   // dot with AxisX = 0.80
        float[] closer = { 0.95f, 0.312f, 0f }; // dot with AxisX = 0.95

        var templates = new[]
        {
            T(1, "Near", PersonCategory.Normal, close),
            T(2, "Nearer", PersonCategory.Vip, closer),
            T(3, "Far", PersonCategory.Normal, AxisY)
        };

        var hit = EnrollmentScreener.FindBestOtherPersonMatch(
            AxisX, templates, excludePersonId: null, threshold: 0.55);

        Assert.NotNull(hit);
        Assert.Equal(2, hit!.Value.PersonId);
        Assert.Equal("Nearer", hit.Value.PersonName);
        Assert.True(hit.Value.Similarity > 0.9);
    }

    [Fact]
    public void OtherPersonMatch_NormalizesUnnormalizedEmbeddings()
    {
        float[] candidate = { 2f, 0f, 0f };
        float[] sameDirection = { 5f, 0f, 0f };
        var templates = new[]
        {
            T(4, "Same Direction", PersonCategory.Normal, sameDirection)
        };

        var hit = EnrollmentScreener.FindBestOtherPersonMatch(
            candidate, templates, excludePersonId: null, threshold: 0.99);

        Assert.NotNull(hit);
        Assert.Equal(1d, hit!.Value.Similarity, precision: 8);
        Assert.InRange(hit.Value.Similarity, -1d, 1d);
    }

    [Fact]
    public void OtherPersonMatch_ZeroVectorCannotMatch()
    {
        float[] zero = { 0f, 0f, 0f };
        var templates = new[]
        {
            T(4, "Other", PersonCategory.Normal, AxisX)
        };

        var hit = EnrollmentScreener.FindBestOtherPersonMatch(
            zero, templates, excludePersonId: null, threshold: 0.55);

        Assert.Null(hit);
    }

    [Fact]
    public void OtherPersonMatch_CarriesCategory()
    {
        var templates = new[] { T(4, "Listed", PersonCategory.Blacklist, AxisX) };

        var hit = EnrollmentScreener.FindBestOtherPersonMatch(
            AxisX, templates, excludePersonId: null, threshold: 0.55);

        Assert.NotNull(hit);
        Assert.Equal(PersonCategory.Blacklist, hit!.Value.Category);
    }

    [Fact]
    public void OtherPersonMatch_EmptyTemplates_ReturnsNull()
    {
        var hit = EnrollmentScreener.FindBestOtherPersonMatch(
            AxisX,
            Array.Empty<(int, string, string, float[])>(),
            excludePersonId: null,
            threshold: 0.55);

        Assert.Null(hit);
    }

    [Fact]
    public void OtherPersonMatch_ThresholdZero_Disabled()
    {
        var templates = new[] { T(1, "Other", PersonCategory.Normal, AxisX) };

        var hit = EnrollmentScreener.FindBestOtherPersonMatch(
            AxisX, templates, excludePersonId: null, threshold: 0);

        Assert.Null(hit);
    }

    [Fact]
    public void CompleteFreshCandidateSet_BothConflictingPersonsAreRejected()
    {
        var completeCandidates = new[]
        {
            T(10, "Fresh A", PersonCategory.Normal, AxisX),
            T(20, "Fresh B", PersonCategory.Normal, AxisX)
        };

        var hitForA = EnrollmentScreener.FindBestOtherPersonMatch(
            AxisX,
            completeCandidates,
            excludePersonId: 10,
            threshold: 0.55);

        var hitForB = EnrollmentScreener.FindBestOtherPersonMatch(
            AxisX,
            completeCandidates,
            excludePersonId: 20,
            threshold: 0.55);

        Assert.NotNull(hitForA);
        Assert.Equal(20, hitForA!.Value.PersonId);
        Assert.NotNull(hitForB);
        Assert.Equal(10, hitForB!.Value.PersonId);
    }

    // ------------------------------------------------------------------
    // Pure screener: FindCrossPersonConflicts (gallery integrity audit)
    // ------------------------------------------------------------------

    [Fact]
    public void CrossConflicts_DetectsPair_DedupedAtMaxSimilarity()
    {
        float[] near = { 0.9f, 0.435889894f, 0f }; // dot with AxisX ~= 0.90

        var templates = new List<(int, string, string, float[])>
        {
            T(1, "Ali", PersonCategory.Normal, AxisX),
            T(1, "Ali", PersonCategory.Normal, near),
            T(4, "Ali New", PersonCategory.Blacklist, AxisX)
        };

        var conflicts = EnrollmentScreener.FindCrossPersonConflicts(templates, 0.55);

        var conflict = Assert.Single(conflicts);
        Assert.Equal(1, conflict.PersonAId);
        Assert.Equal(4, conflict.PersonBId);
        Assert.Equal(PersonCategory.Blacklist, conflict.CategoryB);
        // Two template pairs cross the threshold (1.00 and ~0.90); the
        // deduped conflict keeps the stronger one.
        Assert.True(conflict.Similarity > 0.99);
    }

    [Fact]
    public void CrossConflicts_IgnoresSamePerson()
    {
        var templates = new List<(int, string, string, float[])>
        {
            T(1, "Ali", PersonCategory.Normal, AxisX),
            T(1, "Ali", PersonCategory.Normal, AxisX)
        };

        var conflicts = EnrollmentScreener.FindCrossPersonConflicts(templates, 0.55);

        Assert.Empty(conflicts);
    }

    [Fact]
    public void CrossConflicts_RespectsThreshold()
    {
        var templates = new List<(int, string, string, float[])>
        {
            T(1, "A", PersonCategory.Normal, AxisX),
            T(2, "B", PersonCategory.Normal, AxisY)
        };

        var conflicts = EnrollmentScreener.FindCrossPersonConflicts(templates, 0.55);

        Assert.Empty(conflicts);
    }

    // ------------------------------------------------------------------
    // Handler behavior (stubbed screening service, Mock parity database)
    // ------------------------------------------------------------------

    private sealed class StubScreeningService : IEnrollmentScreeningService
    {
        public EnrollmentScreeningResult Result { get; set; } =
            new(true, Array.Empty<EnrollmentScreeningConflict>());

        public (IReadOnlyList<UploadedPhoto> Photos, int? ExcludePersonId)? LastCall
        { get; private set; }

        public EnrollmentScreeningResult Screen(
            IReadOnlyList<UploadedPhoto> photos, int? excludePersonId)
        {
            LastCall = (photos, excludePersonId);
            return Result;
        }
    }

    private static EnrollPersonWithPhotosCommandHandler BuildHandler(
        MockFaceDatabase db,
        StubScreeningService stub,
        double threshold = 0.55,
        string mode = "Block",
        bool failClosedWhenUnavailable = true)
    {
        var options = new RecognitionOptions
        {
            EnrollmentScreeningThreshold = threshold,
            EnrollmentScreeningMode = mode,
            EnrollmentScreeningFailClosedWhenUnavailable =
                failClosedWhenUnavailable
        };

        return new EnrollPersonWithPhotosCommandHandler(db, stub, options);
    }

    private static List<UploadedPhoto> OnePhoto()
        => new() { new UploadedPhoto("candidate.jpg", new byte[] { 1, 2, 3 }) };

    private static EnrollmentScreeningResult ConflictResult(
        string category, double similarity = 0.72)
        => new(true, new[]
        {
            new EnrollmentScreeningConflict(
                0, "candidate.jpg", 1, "Existing Person", category, similarity)
        });

    private static string TempEnrollRoot()
    {
        return TestTempRoot.NewDirectory("r2-enroll");
    }

    [Fact]
    public async Task Handler_BlockMode_Conflict_Throws_NoPersonCreated_AlertSaved()
    {
        var db = new MockFaceDatabase();
        var stub = new StubScreeningService
        {
            Result = ConflictResult(PersonCategory.Normal)
        };
        var handler = BuildHandler(db, stub);
        int personsBefore = db.GetPersons().Count();
        string root = TempEnrollRoot();

        try
        {
            var ex = await Assert.ThrowsAsync<ArgumentException>(() => handler.Handle(
                new EnrollPersonWithPhotosCommand(
                    "R2 Blocked", "R2-BLOCK-01", "Student", "Normal",
                    OnePhoto(), root, CreatedByUsername: null),
                CancellationToken.None));

            Assert.Contains("Face screening", ex.Message);
            Assert.Contains("Existing Person", ex.Message);
            Assert.Equal(personsBefore, db.GetPersons().Count());
            Assert.Contains(db.GetRecentAlerts(50),
                a => a.AlertSource == "EnrollmentScreening");
            Assert.Contains(db.GetRecentAuditEntries(50),
                e => e.Action == "EnrollmentScreeningBlocked");
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task Handler_BlacklistConflict_MessageStartsWithSecurity()
    {
        var db = new MockFaceDatabase();
        var stub = new StubScreeningService
        {
            Result = ConflictResult(PersonCategory.Blacklist)
        };
        var handler = BuildHandler(db, stub);
        string root = TempEnrollRoot();

        try
        {
            var ex = await Assert.ThrowsAsync<ArgumentException>(() => handler.Handle(
                new EnrollPersonWithPhotosCommand(
                    "R2 Blacklist Hit", "R2-BLOCK-02", "Student", "Normal",
                    OnePhoto(), root, CreatedByUsername: null),
                CancellationToken.None));

            Assert.StartsWith("SECURITY", ex.Message);
            Assert.Contains(db.GetRecentAlerts(50), a =>
                a.AlertSource == "EnrollmentScreening" && a.AlertLevel == "Critical");
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task Handler_AdminOverride_Proceeds_PersonCreated_Audited()
    {
        var db = new MockFaceDatabase();
        db.SaveUser(new User
        {
            Username = "r2-admin",
            PasswordHash = "x",
            DisplayName = "R2 Admin",
            Role = "Admin",
            IsActive = true
        });
        var stub = new StubScreeningService
        {
            Result = ConflictResult(PersonCategory.Blacklist)
        };
        var handler = BuildHandler(db, stub);
        string root = TempEnrollRoot();

        try
        {
            bool ok = await handler.Handle(
                new EnrollPersonWithPhotosCommand(
                    "R2 Twin Case", "R2-OVR-01", "Student", "Normal",
                    OnePhoto(), root,
                    CreatedByUsername: "r2-admin",
                    OverrideScreeningConflict: true),
                CancellationToken.None);

            Assert.True(ok);
            var person = db.GetPersons().FirstOrDefault(p =>
                p.RegistrationNo == "R2-OVR-01");
            Assert.NotNull(person);
            Assert.Contains(db.GetRecentAuditEntries(50),
                e => e.Action == "EnrollmentScreeningOverridden");
            Assert.Contains(db.GetRecentAuditEntries(50),
                e => e.Action == "EnrollmentScreeningOverrideFile" &&
                     e.Target == $"PersonId {person!.Id}" &&
                     e.Details.Contains("sourceKey=", StringComparison.Ordinal) &&
                     e.Details.Contains("sha256=", StringComparison.Ordinal));
            // The photo really lands on disk despite the conflict.
            Assert.True(Directory
                .EnumerateFiles(root, "*.jpg", SearchOption.AllDirectories)
                .Any());
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task Handler_NonAdminOverride_IsRefused()
    {
        var db = new MockFaceDatabase();
        db.SaveUser(new User
        {
            Username = "r2-operator",
            PasswordHash = "x",
            DisplayName = "R2 Operator",
            Role = "Operator",
            IsActive = true
        });
        var stub = new StubScreeningService
        {
            Result = ConflictResult(PersonCategory.Normal)
        };
        var handler = BuildHandler(db, stub);
        string root = TempEnrollRoot();

        try
        {
            var ex = await Assert.ThrowsAsync<ArgumentException>(() => handler.Handle(
                new EnrollPersonWithPhotosCommand(
                    "R2 Operator Try", "R2-OVR-02", "Student", "Normal",
                    OnePhoto(), root,
                    CreatedByUsername: "r2-operator",
                    OverrideScreeningConflict: true),
                CancellationToken.None));

            Assert.Contains("administrator", ex.Message,
                StringComparison.OrdinalIgnoreCase);
            Assert.Null(db.GetPersons().FirstOrDefault(p =>
                p.RegistrationNo == "R2-OVR-02"));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task Handler_WarnMode_Proceeds_AlertSaved()
    {
        var db = new MockFaceDatabase();
        var stub = new StubScreeningService
        {
            Result = ConflictResult(PersonCategory.Normal)
        };
        var handler = BuildHandler(db, stub, mode: "Warn");
        string root = TempEnrollRoot();

        try
        {
            bool ok = await handler.Handle(
                new EnrollPersonWithPhotosCommand(
                    "R2 Warned", "R2-WARN-01", "Student", "Normal",
                    OnePhoto(), root, CreatedByUsername: null),
                CancellationToken.None);

            Assert.True(ok);
            Assert.NotNull(db.GetPersons().FirstOrDefault(p =>
                p.RegistrationNo == "R2-WARN-01"));
            Assert.Contains(db.GetRecentAuditEntries(50),
                e => e.Action == "EnrollmentScreeningWarned");
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task Handler_ScreeningUnavailable_BlockMode_FailsClosed()
    {
        var db = new MockFaceDatabase();
        var stub = new StubScreeningService
        {
            Result = new EnrollmentScreeningResult(
                false,
                Array.Empty<EnrollmentScreeningConflict>(),
                "Face AI models are not available in the dashboard process.")
        };
        var handler = BuildHandler(db, stub);
        int personsBefore = db.GetPersons().Count();
        string root = TempEnrollRoot();

        try
        {
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                handler.Handle(
                    new EnrollPersonWithPhotosCommand(
                        "R2.1 Unscreened", "R21-BLOCK-01", "Student", "Normal",
                        OnePhoto(), root, CreatedByUsername: null),
                    CancellationToken.None));

            Assert.Contains("temporarily unavailable", ex.Message);
            Assert.Equal(personsBefore, db.GetPersons().Count());
            Assert.Contains(db.GetRecentAuditEntries(50),
                entry => entry.Action == "EnrollmentScreeningUnavailableBlocked");
            Assert.Contains(db.GetRecentAlerts(50),
                alert => alert.AlertSource == "EnrollmentScreening");
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task Handler_ScreeningUnavailable_ExplicitFailOpen_Proceeds()
    {
        var db = new MockFaceDatabase();
        var stub = new StubScreeningService
        {
            Result = new EnrollmentScreeningResult(
                false,
                Array.Empty<EnrollmentScreeningConflict>(),
                "Face AI models are not available in the dashboard process.")
        };
        var handler = BuildHandler(
            db,
            stub,
            failClosedWhenUnavailable: false);
        string root = TempEnrollRoot();

        try
        {
            bool ok = await handler.Handle(
                new EnrollPersonWithPhotosCommand(
                    "R2.1 Availability Mode", "R21-SKIP-01", "Student", "Normal",
                    OnePhoto(), root, CreatedByUsername: null),
                CancellationToken.None);

            Assert.True(ok);
            Assert.Contains(db.GetRecentAuditEntries(50),
                entry => entry.Action == "EnrollmentScreeningSkipped");
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task Handler_InvalidEnrollmentPhoto_BlocksBeforePersonWrite()
    {
        var db = new MockFaceDatabase();
        var stub = new StubScreeningService
        {
            Result = new EnrollmentScreeningResult(
                true,
                Array.Empty<EnrollmentScreeningConflict>(),
                Problems: new[]
                {
                    new EnrollmentScreeningProblem(
                        0,
                        "candidate.jpg",
                        "MultipleFaces",
                        "2 faces were detected; exactly one is required")
                })
        };
        var handler = BuildHandler(db, stub);
        int personsBefore = db.GetPersons().Count();
        string root = TempEnrollRoot();

        try
        {
            var ex = await Assert.ThrowsAsync<ArgumentException>(() =>
                handler.Handle(
                    new EnrollPersonWithPhotosCommand(
                        "R2.1 Group Photo", "R21-PHOTO-01", "Student", "Normal",
                        OnePhoto(), root, CreatedByUsername: null),
                    CancellationToken.None));

            Assert.Contains("exactly one usable face", ex.Message);
            Assert.Equal(personsBefore, db.GetPersons().Count());
            Assert.Contains(db.GetRecentAuditEntries(50),
                entry => entry.Action == "EnrollmentPhotoValidationBlocked");
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task Handler_ThresholdZero_SkipsScreeningEntirely()
    {
        var db = new MockFaceDatabase();
        var stub = new StubScreeningService
        {
            Result = ConflictResult(PersonCategory.Blacklist)
        };
        var handler = BuildHandler(db, stub, threshold: 0);
        string root = TempEnrollRoot();

        try
        {
            bool ok = await handler.Handle(
                new EnrollPersonWithPhotosCommand(
                    "R2 Disabled", "R2-OFF-01", "Student", "Normal",
                    OnePhoto(), root, CreatedByUsername: null),
                CancellationToken.None);

            Assert.True(ok);
            Assert.Null(stub.LastCall);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task Handler_AppendMode_PassesExcludePersonId()
    {
        var db = new MockFaceDatabase();
        int personId = db.SavePerson(new Person
        {
            Name = "R2 Existing",
            RegistrationNo = "R2-APPEND-01",
            PersonType = "Student",
            Status = "Active"
        });
        // SEC-1: adding photos to an existing person needs an Admin or the
        // person in the creator's scope (fail closed for an unknown creator).
        db.SaveUser(new User { Username = "r2-admin", Role = "Admin", IsActive = true });
        var stub = new StubScreeningService();
        var handler = BuildHandler(db, stub);
        string root = TempEnrollRoot();

        try
        {
            bool ok = await handler.Handle(
                new EnrollPersonWithPhotosCommand(
                    "R2 Existing", "R2-APPEND-01", "Student", "Normal",
                    OnePhoto(), root, CreatedByUsername: "r2-admin"),
                CancellationToken.None);

            Assert.True(ok);
            Assert.NotNull(stub.LastCall);
            Assert.Equal(personId, stub.LastCall!.Value.ExcludePersonId);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
}
