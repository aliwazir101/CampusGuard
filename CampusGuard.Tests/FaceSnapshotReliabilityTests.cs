using System.Security.Claims;
using System.Text.Encodings.Web;
using CampusGuard.Core.Application.AccessLogs.Commands;
using CampusGuard.Core.Application.Persons;
using CampusGuard.Core.Application.Persons.Commands;
using CampusGuard.Core.Application.Unknowns;
using CampusGuard.Core.Application.Unknowns.Commands;
using CampusGuard.Core.Application.Unknowns.Queries;
using CampusGuard.Core.Configuration;
using CampusGuard.Core.Domain.Persistence;
using CampusGuard.Infrastructure.Hardware;
using CampusGuard.Infrastructure.Persistence;
using CampusGuard.VisionWorker.HostedServices;
using CampusGuard.Web.Configuration;
using CampusGuard.Web.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using OpenCvSharp;

namespace CampusGuard.Tests;

public sealed partial class RecognitionFailureTests
{
    private static void SnapshotWriter(Fixture f, Func<string, Mat, bool> write) =>
        typeof(CameraWorker).GetField("_writeFaceImage", SnapshotPrivate)!.SetValue(f.Worker, write);

    [Theory]
    [InlineData("unknown", "false")]
    [InlineData("unknown", "throw")]
    [InlineData("unknown", "empty")]
    [InlineData("unknown", "missing")]
    [InlineData("known", "false")]
    [InlineData("known", "throw")]
    [InlineData("review", "false")]
    [InlineData("review", "throw")]
    public async Task P41_FailedCropKeepsObservationWithoutClaimingEvidenceOrChangingAuthority(string kind, string failure)
    {
        using var f = new Fixture(); SetSnapshotImage(f);
        if (kind == "known") f.Known();
        if (kind == "review")
        {
            var gallery = CoverageGallery(f);
            File.Move(gallery.PhotoB, gallery.PhotoB + ".disabled"); f.LoadGallery();
        }
        SnapshotWriter(f, (path, _) =>
        {
            if (failure == "missing") { File.Delete(path); return true; }
            if (failure == "empty") return true; // reservation remains empty
            File.WriteAllBytes(path, new byte[] { 1, 2, 3 }); // partial output must not become evidence
            if (failure == "throw") throw new IOException("Isolated image-writer failure");
            return false;
        });
        await f.Process(1, T0, detector: SnapshotFaces(1));
        await f.Process(2, T0.AddMilliseconds(300), detector: SnapshotFaces(1));
        var command = Assert.Single(f.Mediator.Commands);
        Assert.Null(command.SnapshotFile); Assert.Null(command.UnknownPersonId);
        var log = Assert.Single(f.Db.GetRecentAccessLogs(100), r => r.CameraId == Camera);
        Assert.Null(log.SnapshotFile); Assert.Null(log.UnknownPersonId);
        Assert.DoesNotContain(f.Db.GetUnknownPersons(), u => u.CameraId == Camera);
        Assert.Empty(Directory.GetFiles(SnapshotDirectory(f)));
        Assert.True(f.CurrentHealth()); // evidence failure does not fabricate inference failure
        if (kind == "known") { Assert.True(command.IsMatch); Assert.Equal(f.PersonId, command.PersonId); }
        else if (kind == "review") { AssertReview(command); Assert.Equal("Review", log.Decision); }
        else { Assert.False(command.IsMatch); Assert.Null(command.PersonId); Assert.Equal("Unknown", command.Category); }
        Assert.Contains(f.Logger.Entries, line => line.Contains("Face evidence unavailable"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task P41_OptionalFullFrameFailureKeepsCorrectCropOnly(bool throws)
    {
        using var f = new Fixture(); SetSnapshotImage(f, 0);
        SnapshotWriter(f, (path, image) =>
        {
            if (image.Width < 780) return Cv2.ImWrite(path, image);
            File.WriteAllBytes(path, new byte[] { 1, 2, 3 });
            if (throws) throw new IOException("Isolated context-image failure");
            return false;
        });
        await f.Process(1, T0, detector: SnapshotFaces(1));
        await f.Process(2, T0.AddMilliseconds(300), detector: SnapshotFaces(1));
        var command = Assert.Single(f.Mediator.Commands);
        Assert.NotNull(command.UnknownPersonId); Assert.NotNull(command.SnapshotFile);
        AssertSnapshotColor(await File.ReadAllBytesAsync(Path.Combine(SnapshotDirectory(f), command.SnapshotFile!)), 0, "Crop survives context failure");
        Assert.False(File.Exists(Path.Combine(SnapshotDirectory(f), UnknownEvidenceFiles.GetFullFrameFileName(command.SnapshotFile)!)));
        Assert.Single(Directory.GetFiles(SnapshotDirectory(f)));
    }

    [Fact]
    public async Task P41_UnwritableDestinationKeepsObservationAndDoesNotCreateUnknownRecord()
    {
        using var f = new Fixture(); SetSnapshotImage(f);
        File.WriteAllText(SnapshotDirectory(f), "test-owned blocking file");
        await f.Process(1, T0, detector: SnapshotFaces(1));
        await f.Process(2, T0.AddMilliseconds(300), detector: SnapshotFaces(1));
        var command = Assert.Single(f.Mediator.Commands);
        Assert.Equal("Unknown", command.Category); Assert.Null(command.SnapshotFile); Assert.Null(command.UnknownPersonId);
        Assert.Null(Assert.Single(f.Db.GetRecentAccessLogs(100), r => r.CameraId == Camera).SnapshotFile);
        Assert.DoesNotContain(f.Db.GetUnknownPersons(), u => u.CameraId == Camera);
        Assert.Equal("test-owned blocking file", File.ReadAllText(SnapshotDirectory(f)));
    }

    private static string SnapshotPathOfLength(Fixture f, int length)
    {
        string path = f.Root;
        while (path.Length < length) path = Path.Combine(path, new string('d', Math.Min(40, length - path.Length - 1)));
        return path;
    }

    [Theory]
    [InlineData(0)]
    [InlineData(180)]
    public async Task P41_MissingDirectoryAndSupportedLongFinalPathProduceRetrievableEvidence(int directoryLength)
    {
        using var f = new Fixture(); using var image = SnapshotImage(1);
        if (directoryLength > 0)
            typeof(CameraWorker).GetField("_snapshotDir", SnapshotPrivate)!.SetValue(f.Worker, SnapshotPathOfLength(f, directoryLength));
        Assert.False(Directory.Exists(SnapshotDirectory(f)));
        string? name = SaveSnapshotDirect(f, image, T0);
        Assert.NotNull(name);
        string path = Path.Combine(SnapshotDirectory(f), name!);
        if (directoryLength > 0) Assert.True(path.Length > 260);
        AssertSnapshotColor(await File.ReadAllBytesAsync(path), 1, "Published supported path");
        var served = await RetrieveSnapshot(SnapshotDirectory(f), name!);
        Assert.Equal(200, served.Status); AssertSnapshotColor(served.Bytes, 1, "Authorized long-path retrieval");
    }

    [Fact]
    public void P41_NativeLongDirectoryFailureNeverPublishesAnUnusableReference()
    {
        using var f = new Fixture(); using var image = SnapshotImage(0);
        typeof(CameraWorker).GetField("_snapshotDir", SnapshotPrivate)!.SetValue(f.Worker, SnapshotPathOfLength(f, 300));
        string? name = SaveSnapshotDirect(f, image, T0);
        // Native path support varies by platform/runtime. In either case the
        // contract is strict: a returned name must resolve to the correct crop.
        if (name != null)
            AssertSnapshotColor(File.ReadAllBytes(Path.Combine(SnapshotDirectory(f), name)), 0, "Native long-path success");
        else
        {
            Assert.Empty(Directory.GetFiles(SnapshotDirectory(f)));
            Assert.Contains(f.Logger.Entries, line => line.Contains("Face evidence unavailable"));
        }
    }

    [Fact]
    public void P41_FinalPublicationCannotOverwriteExistingEvidence()
    {
        using var f = new Fixture(); using var first = SnapshotImage(0); using var second = SnapshotImage(2);
        Directory.CreateDirectory(SnapshotDirectory(f));
        const string name = "unknown_existing.jpg";
        Assert.True(Cv2.ImWrite(Path.Combine(SnapshotDirectory(f), name), first));
        byte[] before = File.ReadAllBytes(Path.Combine(SnapshotDirectory(f), name));
        bool written = (bool)typeof(CameraWorker).GetMethod("TryWriteFaceSnapshot", SnapshotPrivate)!.Invoke(f.Worker, new object[] { second, name })!;
        Assert.False(written);
        Assert.Equal(before, File.ReadAllBytes(Path.Combine(SnapshotDirectory(f), name)));
        Assert.Single(Directory.GetFiles(SnapshotDirectory(f)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void P41_KnownAndReviewCropsAlsoRemainUnique(bool verified)
    {
        using var f = new Fixture();
        var names = new List<string>();
        for (int i = 0; i < 2; i++)
        {
            using var image = SnapshotImage(i);
            var name = (string?)typeof(CameraWorker).GetMethod("SaveMatchSnapshot", SnapshotPrivate)!.Invoke(f.Worker,
                new object[] { image, new CampusGuard.Core.Domain.Common.FaceRect(50, 60, 120, 120), T0, Camera, "Same identity", verified });
            Assert.NotNull(name); names.Add(name!);
            Assert.StartsWith(verified ? "match_" : "review_", name);
        }
        Assert.NotEqual(names[0], names[1]);
        for (int i = 0; i < 2; i++)
            AssertSnapshotColor(File.ReadAllBytes(Path.Combine(SnapshotDirectory(f), names[i])), i, "Known/review crop");
    }

    [Fact]
    public async Task P41_StagingImageIsNotExposedBeforePublication()
    {
        using var f = new Fixture(); SetSnapshotImage(f, 0);
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        SnapshotWriter(f, (path, image) =>
        {
            bool result = Cv2.ImWrite(path, image);
            entered.TrySetResult(path);
            if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
            return result;
        });
        await f.Process(1, T0, detector: SnapshotFaces(1));
        var work = Task.Run(() => f.Process(2, T0.AddMilliseconds(300), detector: SnapshotFaces(1)));
        try
        {
            string staged = await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Empty(f.Mediator.Commands);
            Assert.Empty(Directory.GetFiles(SnapshotDirectory(f), "unknown_*.jpg"));
            Assert.Equal(404, (await RetrieveSnapshot(SnapshotDirectory(f), Path.GetFileName(staged))).Status);
        }
        finally { release.Set(); await work.WaitAsync(TimeSpan.FromSeconds(5)); }
        var command = Assert.Single(f.Mediator.Commands);
        AssertSnapshotColor(File.ReadAllBytes(Path.Combine(SnapshotDirectory(f), command.SnapshotFile!)), 0, "Completed crop");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task P41_PersistedReviewRetrievalAndEnrollmentConsumeExactCrop(bool sqlite)
    {
        using var f = new Fixture(); SetSnapshotImage(f);
        using var diskDb = sqlite ? new SqliteFaceDatabase(NullLogger<SqliteFaceDatabase>.Instance,
            Path.Combine(f.Root, "snapshot-consumption.db")) : null;
        IFaceDatabase db = diskDb ?? (IFaceDatabase)f.Db;
        var mediator = f.Mediator;
        if (diskDb != null)
        {
            Assert.True(diskDb.IsAvailable);
            mediator = new RecordingMediator(new RecordAccessEventCommandHandler(db, new MockHardwareRegistry(),
                NullLogger<RecordAccessEventCommandHandler>.Instance));
            typeof(CameraWorker).GetField("_database", SnapshotPrivate)!.SetValue(f.Worker, db);
            typeof(CameraWorker).GetField("_mediator", SnapshotPrivate)!.SetValue(f.Worker, mediator);
        }
        await f.Process(1, T0, detector: SnapshotFaces(3));
        await f.Process(2, T0.AddMilliseconds(300), detector: SnapshotFaces(3));
        var queue = await new GetUnknownReviewQueueQueryHandler(db).Handle(new(), default);
        for (int i = 0; i < 3; i++)
        {
            var command = mediator.Commands[i];
            var review = Assert.Single(queue, r => r.Id == command.UnknownPersonId);
            var served = await RetrieveSnapshot(SnapshotDirectory(f), review.SnapshotFile);
            Assert.Equal(200, served.Status); AssertSnapshotColor(served.Bytes, i, "Review HTTP response");
            // The Persons UI uses this exact basename to read UploadedPhoto bytes.
            byte[] bytes = await File.ReadAllBytesAsync(Path.Combine(SnapshotDirectory(f), review.SnapshotFile));
            Assert.Equal(bytes, served.Bytes);
            var enrollment = new EnrollPersonWithPhotosCommandHandler(db, new SnapshotScreening(), new RecognitionOptions());
            string registration = $"P41-{i}";
            Assert.True(await enrollment.Handle(new($"Snapshot person {i}", registration, "Student", "Normal",
                new[] { new UploadedPhoto(review.SnapshotFile, bytes) }, f.EnrollRoot), default));
            var person = Assert.Single(db.GetPersons(), p => p.RegistrationNo == registration);
            Assert.True(await new MarkUnknownEnrolledCommandHandler(db).Handle(new(review.Id, person.Id), default));
            Assert.Equal(person.Id, db.GetUnknownPersonById(review.Id)!.EnrolledPersonId);
            string folder = EnrollmentFolderIdentity.FindDirectory(f.EnrollRoot, person.Id)!;
            string enrolledFile = Assert.Single(Directory.GetFiles(folder, "*.jpg"));
            byte[] enrolled = await File.ReadAllBytesAsync(enrolledFile);
            Assert.Equal(bytes, enrolled); AssertSnapshotColor(enrolled, i, "Persisted enrollment photo");
        }
    }

    private sealed class SnapshotScreening : IEnrollmentScreeningService
    {
        public EnrollmentScreeningResult Screen(IReadOnlyList<UploadedPhoto> photos, int? excludePersonId) =>
            new(true, Array.Empty<EnrollmentScreeningConflict>());
    }

    [Theory]
    [InlineData("unknown_legacy_20260723_153507_123.jpg")]
    [InlineData("match_legacy_20260723_153507_123_Name.jpg")]
    public async Task P41_ExistingAuthorizedRouteStillServesLegacyPrefixesAndRejectsAnonymous(string name)
    {
        using var f = new Fixture(); using var image = SnapshotImage(2);
        Directory.CreateDirectory(SnapshotDirectory(f));
        Assert.True(Cv2.ImWrite(Path.Combine(SnapshotDirectory(f), name), image));
        var authenticated = await RetrieveSnapshot(SnapshotDirectory(f), name);
        Assert.Equal(200, authenticated.Status); AssertSnapshotColor(authenticated.Bytes, 2, "Legacy retrieval");
        var anonymous = await RetrieveSnapshot(SnapshotDirectory(f), name, authenticated: false);
        Assert.Equal(401, anonymous.Status); Assert.Empty(anonymous.Bytes);
    }

    [Theory]
    [InlineData("../unknown_crop.jpg")]
    [InlineData("unknown_.._crop.jpg")]
    [InlineData("unknown_crop.txt")]
    [InlineData("review_existing.jpg")]
    [InlineData(".face-existing.jpg")]
    public async Task P41_RouteFilenamePolicyIsUnchanged(string name)
    {
        using var f = new Fixture(); Directory.CreateDirectory(SnapshotDirectory(f));
        Assert.Equal(404, (await RetrieveSnapshot(SnapshotDirectory(f), name)).Status);
    }

    // Build only the production endpoint and authorization pipeline in memory.
    // No application entry point, hosted service, listener or live DI graph runs.
    private static async Task<(int Status, byte[] Bytes)> RetrieveSnapshot(string directory, string name, bool authenticated = true)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = directory, EnvironmentName = "SnapshotTests" });
        builder.Configuration.Sources.Clear(); builder.Logging.ClearProviders();
        builder.Services.Configure<DashboardSettings>(o => o.SnapshotsPath = directory);
        // SEC-1 3b: the endpoint reads the caller's scope from the database. An
        // Admin account is unscoped, so these tests keep their focus on the file
        // policy; Sec1ScopeTests covers scoped accounts.
        var accounts = new MockFaceDatabase();
        accounts.SaveUser(new CampusGuard.Core.Domain.Entities.User
        {
            Username = "snapshot-test", Role = CampusGuard.Core.Application.Common.AccessControl.Admin,
            IsActive = true, PasswordHash = "h"
        });
        builder.Services.AddSingleton<IFaceDatabase>(accounts);
        builder.Services.AddSingleton<EvidenceAccess>();
        builder.Services.AddAuthorization();
        builder.Services.AddAuthentication("snapshot-tests")
            .AddScheme<AuthenticationSchemeOptions, SnapshotAuthentication>("snapshot-tests", _ => { });
        await using var app = builder.Build();
        app.MapFaceSnapshots();
        var endpoint = Assert.Single(((IEndpointRouteBuilder)app).DataSources.SelectMany(s => s.Endpoints).OfType<RouteEndpoint>());
        Assert.Equal("/snapshots/{name}", endpoint.RoutePattern.RawText);
        Assert.NotNull(endpoint.Metadata.GetMetadata<IAuthorizeData>());
        var context = new DefaultHttpContext { RequestServices = app.Services };
        context.SetEndpoint(endpoint); context.Request.RouteValues["name"] = name; context.Request.Method = "GET";
        if (authenticated) context.User = AccountSession.CreatePrincipal(accounts.GetUserByUsername("snapshot-test")!);
        using var response = new MemoryStream(); context.Response.Body = response;
        var pipeline = new ApplicationBuilder(app.Services);
        pipeline.UseAuthorization(); pipeline.Run(endpoint.RequestDelegate!);
        await pipeline.Build()(context);
        return (context.Response.StatusCode, response.ToArray());
    }

    private sealed class SnapshotAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger, UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync() => Task.FromResult(AuthenticateResult.NoResult());
        protected override Task HandleChallengeAsync(AuthenticationProperties properties)
        {
            Response.StatusCode = 401;
            return Task.CompletedTask;
        }
    }
}
