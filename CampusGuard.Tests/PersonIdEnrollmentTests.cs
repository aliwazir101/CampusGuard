using CampusGuard.Core.Application.Persons;
using CampusGuard.Core.Application.Persons.Commands;
using CampusGuard.Core.Domain.AI;
using CampusGuard.Core.Domain.Common;
using CampusGuard.Infrastructure.AI;
using CampusGuard.Infrastructure.Persistence;
using CampusGuard.VisionWorker.Configuration;
using CampusGuard.VisionWorker.Pipeline;
using Microsoft.Extensions.Options;

namespace CampusGuard.Tests;

public class PersonIdEnrollmentTests
{
    [Fact]
    public void CanonicalFolder_RoundTripsPersonIdAndCategory()
    {
        string folder = EnrollmentFolderIdentity.Build(42, "Dr Naqeeb", PersonCategory.Vip);
        var parsed = EnrollmentFolderIdentity.Parse(folder);

        Assert.Equal("person-00000042 - Dr Naqeeb [VIP]", folder);
        Assert.True(parsed.IsCanonical);
        Assert.Equal(42, parsed.PersonId);
        Assert.Equal("Dr Naqeeb", parsed.DisplayName);
        Assert.Equal(PersonCategory.Vip, parsed.Category);
    }

    [Fact]
    public void LegacyFolder_RemainsParseableWithoutInventingPersonId()
    {
        var parsed = EnrollmentFolderIdentity.Parse("Suspect X [BLACKLIST]");

        Assert.False(parsed.IsCanonical);
        Assert.Null(parsed.PersonId);
        Assert.Equal("Suspect X", parsed.DisplayName);
        Assert.Equal(PersonCategory.Blacklist, parsed.Category);
    }

    [Fact]
    public void StableSourceKey_DoesNotDependOnDisplayName()
    {
        Assert.Equal(
            "person-00000007/capture.jpg",
            EnrollmentFolderIdentity.StableSourceKey(7, @"C:\temp\capture.jpg"));
    }

    [Fact]
    public async Task UploadEnrollment_AllowsDuplicateNamesWithDifferentRegistrationNumbers()
    {
        var db = new MockFaceDatabase();
        string root = NewTempDirectory();

        try
        {
            var handler = CreateLegacyHandler(db);
            var photo = new UploadedPhoto("face.jpg", new byte[] { 1, 2, 3 });

            await handler.Handle(new EnrollPersonWithPhotosCommand(
                "Same Name", "REG-A", "Student", "Normal", new[] { photo }, root),
                CancellationToken.None);

            await handler.Handle(new EnrollPersonWithPhotosCommand(
                "Same Name", "REG-B", "Student", "Normal", new[] { photo }, root),
                CancellationToken.None);

            var people = db.GetPersons()
                .Where(p => p.Name == "Same Name")
                .OrderBy(p => p.Id)
                .ToList();

            Assert.Equal(2, people.Count);
            Assert.NotEqual(people[0].Id, people[1].Id);
            Assert.NotNull(EnrollmentFolderIdentity.FindDirectory(root, people[0].Id));
            Assert.NotNull(EnrollmentFolderIdentity.FindDirectory(root, people[1].Id));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task UploadEnrollment_UsesPersonIdFolderAfterPersonRename()
    {
        var db = new MockFaceDatabase();
        string root = NewTempDirectory();

        try
        {
            var handler = CreateLegacyHandler(db);
            var photo = new UploadedPhoto("face.jpg", new byte[] { 1, 2, 3 });

            await handler.Handle(new EnrollPersonWithPhotosCommand(
                "Original Name", "REG-RENAME", "Student", "Normal",
                new[] { photo }, root), CancellationToken.None);

            var person = db.GetPersons().Single(p => p.RegistrationNo == "REG-RENAME");
            string originalFolder = EnrollmentFolderIdentity.FindDirectory(root, person.Id)!;

            person.Name = "Renamed Person";
            db.SavePerson(person);

            Assert.Equal(originalFolder, EnrollmentFolderIdentity.FindDirectory(root, person.Id));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void Stabilizer_DoesNotDemoteDifferentPeopleWhoShareAName()
    {
        var stabilizer = CreateStabilizer();
        var now = DateTime.UtcNow;

        var frame = stabilizer.Apply(
            "Camera A",
            now,
            new[] { Face(0), Face(300) },
            new FaceMatch?[]
            {
                new(10, "Same Name", 0.92, true, PersonCategory.Normal),
                new(11, "Same Name", 0.88, true, PersonCategory.Normal)
            },
            new[] { true, true },
            true);

        Assert.Equal(new int?[] { 10, 11 }, frame.Faces.Select(f => f.PersonId).ToArray());
        Assert.All(frame.Faces, face => Assert.True(face.FireKnownEvent));
    }

    [Fact]
    public void Stabilizer_DemotesDuplicateClaimsForSamePersonId()
    {
        var stabilizer = CreateStabilizer();
        var frame = stabilizer.Apply(
            "Camera A",
            DateTime.UtcNow,
            new[] { Face(0), Face(300) },
            new FaceMatch?[]
            {
                new(10, "Display One", 0.92, true, PersonCategory.Normal),
                new(10, "Display Two", 0.70, true, PersonCategory.Normal)
            },
            new[] { true, true },
            true);

        Assert.Single(frame.Faces, face => face.PersonId == 10);
        Assert.Single(frame.Faces, face => face.PersonId == null);
    }

    [Fact]
    public void Stabilizer_HoldsPersonIdThroughMomentaryRecognitionDip()
    {
        var stabilizer = CreateStabilizer();
        var now = DateTime.UtcNow;
        var faces = new[] { Face(0) };

        stabilizer.Apply(
            "Camera A",
            now,
            faces,
            new FaceMatch?[]
            {
                new(25, "Renamed Later", 0.90, true, PersonCategory.Normal)
            },
            new[] { true },
            true);

        var held = stabilizer.Apply(
            "Camera A",
            now.AddMilliseconds(100),
            faces,
            new FaceMatch?[] { null },
            new[] { true },
            true);

        Assert.Equal(25, held.Faces[0].PersonId);
        Assert.Equal(FaceState.Held, held.Faces[0].State);
        Assert.False(held.Faces[0].FireKnownEvent);
    }

    [Fact]
    public void MockGallery_ReturnsStablePersonId()
    {
        var gallery = new MockFaceGallery(new MockFaceDatabase());
        gallery.Load();

        var match = gallery.Match(Enumerable.Repeat(0.3f, 512).ToArray());

        Assert.True(match.IsMatch);
        Assert.Equal(3, match.PersonId);
        Assert.Equal("Suspect X", match.PersonName);
    }

    private static RecognitionStabilizer CreateStabilizer()
    {
        return new RecognitionStabilizer(Options.Create(new RecognitionSettings
        {
            EventCooldownSeconds = 30,
            IdentityHoldSeconds = 2,
            UnknownConfirmSeconds = 1.5,
            // These tests pin PersonId-vs-name IDENTITY semantics under the
            // legacy single-frame firing model; the R1 known-confirm dwell
            // has its own dedicated tests in RecognitionHardeningTests.
            KnownConfirmFrames = 1
        }));
    }

    private static CoreFaceDetection Face(int x)
    {
        return new CoreFaceDetection
        {
            Box = new FaceRect(x, 0, 100, 100),
            Score = 0.99f,
            Landmarks = Array.Empty<FacePoint>()
        };
    }

    // R2: the enrollment handler now takes the screening service and the
    // recognition options. These tests are about PersonId FOLDER identity,
    // not screening, so they run with screening disabled and a pass-through
    // stub - their behavior under test is unchanged.
    private sealed class PassThroughScreening : IEnrollmentScreeningService
    {
        public EnrollmentScreeningResult Screen(
            IReadOnlyList<UploadedPhoto> photos, int? excludePersonId)
            => new(true, Array.Empty<EnrollmentScreeningConflict>());
    }

    private static EnrollPersonWithPhotosCommandHandler CreateLegacyHandler(
        MockFaceDatabase db)
        => new(db, new PassThroughScreening(),
            new CampusGuard.Core.Configuration.RecognitionOptions
            {
                EnrollmentScreeningThreshold = 0
            });

    private static string NewTempDirectory()
    {
        string path = Path.Combine(Path.GetTempPath(), "CampusGuard-P7a-" + Guid.NewGuid());
        Directory.CreateDirectory(path);
        return path;
    }
}
