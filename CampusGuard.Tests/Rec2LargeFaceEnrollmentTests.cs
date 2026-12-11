using System.Security.Cryptography;
using CampusGuard.Core.Application.Persons;
using CampusGuard.Core.Application.Persons.Commands;
using CampusGuard.Core.Configuration;
using CampusGuard.Core.Domain.AI;
using CampusGuard.Core.Domain.Common;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Infrastructure.AI;
using CampusGuard.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using OpenCvSharp;
using Xunit;

namespace CampusGuard.Tests;

/// <summary>
/// REC-2: enrolment photos with a large face. YuNet misses a face that fills a
/// close-up, so screening retries smaller copies; the enrolment command saves
/// the image the face was found in, so the Worker's gallery (which detects on
/// the saved file as it is) finds the same face. Flat grey images and stub
/// detectors only: no real face image anywhere.
/// </summary>
public class Rec2LargeFaceEnrollmentTests
{
    // The size of the photo refused on the rehearsal PC (width x height).
    private const int CloseUpWidth = 1160;
    private const int CloseUpHeight = 1280;

    /// <summary>The stub's stand-in for YuNet missing a face that is too large in the frame.</summary>
    private static bool FoundBelow1000(int width, int height) => Math.Max(width, height) <= 1000;

    // ------------------------------------------------------- screening order

    [Fact]
    public void Screening_TriesTheOriginalFirst_ThenSmallerCopiesAtAngleZero_ThenAngles()
    {
        using var w = new World();
        w.Detector.Finds = (_, _) => false;                // no face anywhere

        var result = w.Screen(Image(CloseUpWidth, CloseUpHeight), "nothing.jpg");

        var problem = Assert.Single(result.Problems!);
        Assert.Equal(EnrollmentScreeningProblem.NoClearFaceCode, problem.Code);
        Assert.Equal(EnrollmentScreeningProblem.NoClearFaceMessage, problem.Message);
        Assert.Empty(result.DetectedPhotos!);

        var calls = w.Detector.Calls;
        Assert.Equal(1 + 3 + 7 + 7 * 3, calls.Count);      // original, 3 smaller, 7 angles, 7 angles x 3 smaller
        Assert.Equal((1160, 1280), calls[0]);              // the original first
        Assert.Equal((870, 960), calls[1]);                // then smaller copies at angle 0
        Assert.Equal((580, 640), calls[2]);
        Assert.Equal((435, 480), calls[3]);
        // Then the rotation sweep at full size, as before REC-2 (a rotated
        // image's bounding box is at least as long as the original).
        Assert.All(calls.Skip(4).Take(7), c => Assert.True(Math.Max(c.Width, c.Height) >= 1280));
    }

    [Fact]
    public void Screening_ACloseUp_IsFoundInASmallerCopy_AndThatCopyIsReturned()
    {
        using var w = new World();
        w.Detector.Finds = FoundBelow1000;

        var result = w.Screen(Image(CloseUpWidth, CloseUpHeight), "closeup.jpg");

        Assert.Empty(result.Problems!);
        Assert.Equal(new[] { (1160, 1280), (870, 960) }, w.Detector.Calls);
        var detected = Assert.Single(result.DetectedPhotos!);
        Assert.Equal(0, detected.PhotoIndex);
        Assert.True(detected.Recovered);
        Assert.Equal((870, 960), Dimensions(detected.Content));
    }

    [Fact]
    public void Screening_AnOriginalWithAFace_WinsAndIsReturnedAsUploaded()
    {
        using var w = new World();
        w.Detector.Finds = (_, _) => true;
        byte[] upload = Image(CloseUpWidth, CloseUpHeight);

        var result = w.Screen(upload, "found.jpg");

        Assert.Empty(result.Problems!);
        Assert.Equal(new[] { (1160, 1280) }, w.Detector.Calls);
        var detected = Assert.Single(result.DetectedPhotos!);
        Assert.False(detected.Recovered);
        Assert.Same(upload, detected.Content);
    }

    [Fact]
    public void Screening_ASmallImage_IsStillEnlarged_NeverReduced()
    {
        using var w = new World();
        w.Detector.Finds = (width, _) => width >= 400;

        var result = w.Screen(Image(200, 150), "small.jpg");

        Assert.Empty(result.Problems!);
        // 320/150 = 2.13: the U13.5 enlargement at angle 0, as before.
        Assert.Equal(new[] { (200, 150), (427, 320) }, w.Detector.Calls);
        Assert.True(Assert.Single(result.DetectedPhotos!).Recovered);
    }

    // -------------------------------------- one image for screening and gallery

    [Fact]
    public async Task ScreeningAndGallery_SeeTheSameImage_ACloseUpEnrols_AndTheWorkerLoadsItsTemplate()
    {
        using var w = new World();
        w.Detector.Finds = FoundBelow1000;
        byte[] upload = Image(CloseUpWidth, CloseUpHeight, ".png");
        Assert.Empty(w.Detector.Detect(upload));           // the face cannot be found in the upload as it is

        Assert.True(await w.Enrol(w.Service, "closeup.png", upload, "REC2-E2E-01"));

        int personId = w.PersonId("REC2-E2E-01");
        string file = w.SavedFile(personId);
        Assert.Equal($"person_{personId}_0.jpg", Path.GetFileName(file));   // a recovered copy is a JPEG
        byte[] saved = File.ReadAllBytes(file);
        Assert.Equal((870, 960), Dimensions(saved));
        Assert.Equal(Sha(saved), Assert.Single(w.Db.GetFaceTemplateSources(personId)).FileSha256);

        // The Worker's gallery, with the same detector, embeds the saved file.
        var gallery = w.Gallery();
        gallery.Load();
        Assert.Equal(GalleryLoadState.Ready, gallery.LoadState);
        Assert.False(gallery.Health.HasCoverageGap);
        Assert.Equal(1, gallery.TemplateCount);
        Assert.Equal(1, gallery.PersonCount);
    }

    [Fact]
    public async Task Control_WithoutTheDetectedImage_TheWorkerCannotEmbedTheCloseUp()
    {
        // Before REC-2: screening accepted, the upload was saved as it was,
        // the Worker found no face in it, and the person had no template
        // (a coverage gap: no one is named while it lasts).
        using var w = new World();
        w.Detector.Finds = FoundBelow1000;
        var acceptedWithoutImage = new FixedScreening(
            new EnrollmentScreeningResult(true, Array.Empty<EnrollmentScreeningConflict>()));

        Assert.True(await w.Enrol(acceptedWithoutImage, "closeup.jpg",
            Image(CloseUpWidth, CloseUpHeight), "REC2-CTRL-01"));

        var gallery = w.Gallery();
        gallery.Load();
        Assert.Equal(0, gallery.TemplateCount);
        Assert.True(gallery.Health.HasCoverageGap);
    }

    // ------------------------------------------------------------ the command

    [Fact]
    public async Task Command_OriginalRead_SavesTheUploadUnchanged_WithItsOwnExtension()
    {
        using var w = new World();
        byte[] upload = Image(400, 400, ".png");
        var screening = new FixedScreening(new EnrollmentScreeningResult(
            true, Array.Empty<EnrollmentScreeningConflict>(),
            DetectedPhotos: new[] { new EnrollmentScreeningDetectedPhoto(0, upload, Recovered: false) }));

        Assert.True(await w.Enrol(screening, "face.png", upload, "REC2-ORIG-01"));

        int personId = w.PersonId("REC2-ORIG-01");
        string file = w.SavedFile(personId);
        Assert.Equal($"person_{personId}_0.png", Path.GetFileName(file));
        Assert.Equal(upload, File.ReadAllBytes(file));
        Assert.Equal(Sha(upload), Assert.Single(w.Db.GetFaceTemplateSources(personId)).FileSha256);
    }

    [Fact]
    public async Task Command_AdminOverride_RecordsTheHashOfTheSavedCopy()
    {
        using var w = new World();
        w.Db.SaveUser(new User
        {
            Username = "rec2-admin", PasswordHash = "x", DisplayName = "REC-2 Admin",
            Role = "Admin", IsActive = true
        });
        byte[] upload = Image(CloseUpWidth, CloseUpHeight, ".png");
        byte[] copy = Image(870, 960);
        var screening = new FixedScreening(new EnrollmentScreeningResult(
            true,
            new[] { new EnrollmentScreeningConflict(0, "twin.png", 1, "Existing Person", PersonCategory.Normal, 0.7) },
            DetectedPhotos: new[] { new EnrollmentScreeningDetectedPhoto(0, copy, Recovered: true) }));

        Assert.True(await w.Enrol(screening, "twin.png", upload, "REC2-OVR-01",
            createdBy: "rec2-admin", overrideConflict: true));

        int personId = w.PersonId("REC2-OVR-01");
        string file = w.SavedFile(personId);
        Assert.Equal($"person_{personId}_0.jpg", Path.GetFileName(file));
        Assert.Equal(copy, File.ReadAllBytes(file));
        // The gallery honours an override by the saved file's SHA-256.
        string sha = Sha(copy);
        Assert.Contains(w.Db.GetRecentAuditEntries(50), e =>
            e.Action == "EnrollmentScreeningOverrideFile" &&
            e.Target == $"PersonId {personId}" &&
            e.Details.Contains($"sha256={sha};", StringComparison.Ordinal));
        Assert.Equal(sha, Assert.Single(w.Db.GetFaceTemplateSources(personId)).FileSha256);
    }

    [Fact]
    public async Task Command_NoClearFace_TellsTheOperatorWhatToDo_Once()
    {
        using var w = new World();
        var screening = new FixedScreening(new EnrollmentScreeningResult(
            true, Array.Empty<EnrollmentScreeningConflict>(),
            Problems: new[]
            {
                new EnrollmentScreeningProblem(0, "closeup.jpg",
                    EnrollmentScreeningProblem.NoClearFaceCode,
                    EnrollmentScreeningProblem.NoClearFaceMessage)
            }));
        int personsBefore = w.Db.GetPersons().Count();

        var error = await Assert.ThrowsAsync<ArgumentException>(() =>
            w.Enrol(screening, "closeup.jpg", Image(CloseUpWidth, CloseUpHeight), "REC2-MSG-01"));

        Assert.Contains(
            "No clear face found. Use a front-facing photo taken from about 1 to 1.5 m, " +
            "with the whole head in the picture.",
            error.Message);
        Assert.DoesNotContain("exactly one usable face", error.Message);
        Assert.Equal(personsBefore, w.Db.GetPersons().Count());
        Assert.Contains(w.Db.GetRecentAuditEntries(50),
            e => e.Action == "EnrollmentPhotoValidationBlocked");
        Assert.Empty(Directory.GetFileSystemEntries(w.EnrollRoot));
    }

    // ---------------------------------------------------------------- helpers

    private static byte[] Image(int width, int height, string extension = ".jpg")
    {
        using var mat = new Mat(height, width, MatType.CV_8UC3, Scalar.All(120));
        return mat.ToBytes(extension);
    }

    private static (int Width, int Height) Dimensions(byte[] bytes)
    {
        using var mat = Cv2.ImDecode(bytes, ImreadModes.Color);
        return (mat.Width, mat.Height);
    }

    private static string Sha(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    /// <summary>A frontal face box with its five points inside it.</summary>
    private static CoreFaceDetection Face(int x, int y, int side) => new()
    {
        Box = new FaceRect(x, y, side, side),
        Score = 0.93f,
        Landmarks = new[]
        {
            new FacePoint(x + side * 0.30f, y + side * 0.35f), new FacePoint(x + side * 0.70f, y + side * 0.35f),
            new FacePoint(x + side * 0.50f, y + side * 0.55f),
            new FacePoint(x + side * 0.35f, y + side * 0.75f), new FacePoint(x + side * 0.65f, y + side * 0.75f)
        }
    };

    /// <summary>
    /// A Mock database without its demo people, the real screening service on
    /// stub AI, the real enrolment command and the real Worker gallery, all on
    /// one temporary Enroll folder.
    /// </summary>
    private sealed class World : IDisposable
    {
        private readonly ServiceProvider _services;

        public MockFaceDatabase Db { get; } = new();
        public SizeDetector Detector { get; } = new();
        public TextureAligner Aligner { get; } = new();
        public UnitEmbedder Embedder { get; } = new();
        public EnrollmentScreeningService Service { get; }
        public string EnrollRoot { get; } = TestTempRoot.NewDirectory("rec2-enroll");

        public World()
        {
            foreach (var demo in Db.GetPersons().ToArray()) Db.DeletePerson(demo.Id);
            foreach (var row in Db.LoadActiveEmbeddings().ToArray()) Db.DeleteFaceEmbedding(row.Id);

            var services = new ServiceCollection();
            services.AddLogging();
            services.AddSingleton<IFaceDetector>(Detector);
            services.AddSingleton<IFaceAligner>(Aligner);
            services.AddSingleton<IFaceEmbedder>(Embedder);
            _services = services.BuildServiceProvider();
            Service = new EnrollmentScreeningService(
                NullLogger<EnrollmentScreeningService>.Instance, _services, Db,
                Options.Create(new RecognitionOptions()));
        }

        public EnrollmentScreeningResult Screen(byte[] image, string fileName) =>
            Service.Screen(new[] { new UploadedPhoto(fileName, image) }, excludePersonId: null);

        public Task<bool> Enrol(
            IEnrollmentScreeningService screening, string fileName, byte[] content, string registration,
            string? createdBy = null, bool overrideConflict = false) =>
            new EnrollPersonWithPhotosCommandHandler(Db, screening, new RecognitionOptions()).Handle(
                new EnrollPersonWithPhotosCommand(
                    $"Synthetic {registration}", registration, "Student", "Normal",
                    new[] { new UploadedPhoto(fileName, content) }, EnrollRoot,
                    CreatedByUsername: createdBy, OverrideScreeningConflict: overrideConflict),
                CancellationToken.None);

        public int PersonId(string registration) =>
            Db.GetPersons().Single(p => p.RegistrationNo == registration).Id;

        public string SavedFile(int personId) =>
            Assert.Single(Directory.GetFiles(EnrollmentFolderIdentity.FindDirectory(EnrollRoot, personId)!));

        public OpenCvFaceGallery Gallery() => new(
            NullLogger<OpenCvFaceGallery>.Instance, Detector, Aligner, Embedder, Db,
            Options.Create(new RecognitionOptions { EnrollPath = EnrollRoot }));

        public void Dispose()
        {
            _services.Dispose();
            TestTempRoot.TryDelete(EnrollRoot);
        }
    }

    /// <summary>Records each decoded input size; finds one face when Finds says so.</summary>
    private sealed class SizeDetector : IFaceDetector
    {
        public List<(int Width, int Height)> Calls { get; } = new();
        public Func<int, int, bool> Finds { get; set; } = (_, _) => false;

        public CoreFaceDetection[] Detect(byte[] frameBytes)
        {
            using var image = Cv2.ImDecode(frameBytes, ImreadModes.Color);
            if (image.Empty()) throw new InvalidFaceInputException();
            Calls.Add((image.Width, image.Height));
            if (!Finds(image.Width, image.Height)) return Array.Empty<CoreFaceDetection>();
            return new[] { Face(image.Width / 4, image.Height / 4, Math.Min(image.Width, image.Height) / 2) };
        }
    }

    /// <summary>A fixed sharp, padding-free crop, so the quality gate judges the stub, not the grey image.</summary>
    private sealed class TextureAligner : IFaceAligner
    {
        private static readonly byte[] Crop = Checkerboard();

        public byte[] AlignAndCrop(byte[] frameBytes, CoreFaceDetection face) => Crop;

        private static byte[] Checkerboard()
        {
            using var mat = new Mat(112, 112, MatType.CV_8UC3, Scalar.All(60));
            for (int y = 0; y < 112; y += 8)
                for (int x = (y / 8) % 2 * 8; x < 112; x += 16)
                    Cv2.Rectangle(mat, new Rect(x, y, 8, 8), Scalar.All(200), -1);
            return mat.ToBytes(".png");
        }
    }

    private sealed class UnitEmbedder : IFaceEmbedder
    {
        public float[]? GetEmbedding(byte[] alignedFaceBytes)
        {
            var vector = new float[128];
            vector[0] = 1f;
            return vector;
        }
    }

    private sealed class FixedScreening(EnrollmentScreeningResult result) : IEnrollmentScreeningService
    {
        public EnrollmentScreeningResult Screen(IReadOnlyList<UploadedPhoto> photos, int? excludePersonId) => result;
    }
}
