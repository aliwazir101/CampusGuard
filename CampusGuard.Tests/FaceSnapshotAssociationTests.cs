using System.Reflection;
using CampusGuard.Core.Application.AccessLogs.Commands;
using CampusGuard.Core.Application.Unknowns;
using CampusGuard.Core.Application.Unknowns.Queries;
using CampusGuard.Core.Domain.Common;
using CampusGuard.Core.Domain.Persistence;
using CampusGuard.Infrastructure.Hardware;
using CampusGuard.Infrastructure.Persistence;
using CampusGuard.VisionWorker.HostedServices;
using Microsoft.Extensions.Logging.Abstractions;
using OpenCvSharp;

namespace CampusGuard.Tests;

public sealed partial class RecognitionFailureTests
{
    private const BindingFlags SnapshotPrivate = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly Scalar[] SnapshotColors = { new(220, 20, 20), new(20, 220, 20), new(20, 20, 220) };

    private static Mat SnapshotImage(int? solid = null)
    {
        var image = new Mat(240, 780, MatType.CV_8UC3, Scalar.All(0));
        for (int i = 0; i < 3; i++)
            Cv2.Rectangle(image, new Rect(i * 260, 0, 260, 240), SnapshotColors[solid ?? i], -1);
        return image;
    }

    private static void SetSnapshotImage(Fixture f, int? solid = null)
    {
        using var image = SnapshotImage(solid);
        typeof(Fixture).GetField("_frame", SnapshotPrivate)!.SetValue(f, image.ToBytes(".jpg"));
    }

    private static FixedDetector SnapshotFaces(int count) => new(Enumerable.Range(0, count)
        .Select(i => new CoreFaceDetection { Box = new FaceRect(50 + i * 260, 60, 120, 120), Score = .99f }).ToArray());

    private static string SnapshotDirectory(Fixture f) =>
        (string)typeof(CameraWorker).GetField("_snapshotDir", SnapshotPrivate)!.GetValue(f.Worker)!;

    private static void AssertSnapshotColor(byte[] bytes, int expected, string context)
    {
        using var image = Cv2.ImDecode(bytes, ImreadModes.Color);
        Assert.False(image.Empty());
        var mean = Cv2.Mean(image);
        var channels = new[] { mean.Val0, mean.Val1, mean.Val2 };
        Assert.True(channels[expected] > 180 && channels.Where((_, i) => i != expected).All(v => v < 60),
            $"{context}: expected color channel {expected}, actual BGR means [{mean.Val0:F1}, {mean.Val1:F1}, {mean.Val2:F1}]");
    }

    [Theory]
    [InlineData(2, false)]
    [InlineData(3, false)]
    [InlineData(2, true)]
    [InlineData(3, true)]
    public async Task P41_SameFrameUnknownRecordsRetainTheirOwnActualCrops(int count, bool sqlite)
    {
        using var f = new Fixture(); SetSnapshotImage(f);
        using var diskDb = sqlite ? new SqliteFaceDatabase(NullLogger<SqliteFaceDatabase>.Instance,
            Path.Combine(f.Root, "snapshot-association.db")) : null;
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
        await f.Process(1, T0, detector: SnapshotFaces(count));
        await f.Process(2, T0.AddMilliseconds(300), detector: SnapshotFaces(count));
        Assert.Equal(count, mediator.Commands.Count);
        var queue = await new GetUnknownReviewQueueQueryHandler(db).Handle(new(), default);
        Assert.Equal(count, queue.Count(r => r.CameraId == Camera));
        var logs = db.GetRecentAccessLogs(100).Where(r => r.CameraId == Camera).ToArray();
        Assert.Equal(count, logs.Length);
        for (int i = 0; i < count; i++)
        {
            var command = mediator.Commands[i];
            Assert.False(command.IsMatch); Assert.Null(command.PersonId); Assert.NotNull(command.UnknownPersonId);
            var unknown = db.GetUnknownPersonById(command.UnknownPersonId!.Value)!;
            var log = Assert.Single(logs, r => r.UnknownPersonId == unknown.Id);
            var review = Assert.Single(queue, r => r.Id == unknown.Id);
            Assert.Equal(command.SnapshotFile, log.SnapshotFile);
            Assert.Equal(log.SnapshotFile, unknown.BestSnapshotFile);
            Assert.Equal(unknown.BestSnapshotFile, review.SnapshotFile);
            // Same file consumed by review and enrollment; content, not just names.
            var bytes = await File.ReadAllBytesAsync(Path.Combine(SnapshotDirectory(f), review.SnapshotFile));
            AssertSnapshotColor(bytes, i, $"Persisted face {i}, UnknownPerson {unknown.Id}");
            string full = UnknownEvidenceFiles.GetFullFrameFileName(review.SnapshotFile)!;
            Assert.True(File.Exists(Path.Combine(SnapshotDirectory(f), full)));
        }
        Assert.Equal(count, mediator.Commands.Select(c => c.SnapshotFile).Distinct().Count());
    }

    [Fact]
    public async Task P41_RepeatedTimestampsAcrossEpochsDoNotReplaceEarlierEvidence()
    {
        using var f = new Fixture(); SetSnapshotImage(f, 0);
        await f.Process(1, T0, detector: SnapshotFaces(1));
        await f.Process(2, T0.AddMilliseconds(300), detector: SnapshotFaces(1));
        f.Register(2); SetSnapshotImage(f, 2);
        await f.Process(1, T0, epoch: 2, detector: SnapshotFaces(1));
        await f.Process(2, T0.AddMilliseconds(300), epoch: 2, detector: SnapshotFaces(1));
        Assert.Equal(2, f.Mediator.Commands.Count);
        for (int i = 0; i < 2; i++)
            AssertSnapshotColor(await File.ReadAllBytesAsync(Path.Combine(SnapshotDirectory(f),
                f.Mediator.Commands[i].SnapshotFile!)), i * 2, $"Repeated timestamp observation {i}");
        Assert.NotEqual(f.Mediator.Commands[0].SnapshotFile, f.Mediator.Commands[1].SnapshotFile);
    }

    private static string? SaveSnapshotDirect(Fixture f, Mat image, DateTime timestamp, string camera = Camera) =>
        (string?)typeof(CameraWorker).GetMethod("SaveSnapshot", SnapshotPrivate)!.Invoke(f.Worker,
            new object[] { image, new FaceRect(50, 60, 120, 120), timestamp, camera });

    [Fact]
    public async Task P41_ConcurrentProductionSnapshotWritesKeepEveryCrop()
    {
        using var f = new Fixture(); f.Settings.SaveUnknownFullFrames = false;
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var writes = Enumerable.Range(0, 12).Select(async i =>
        {
            await release.Task;
            return await Task.Run(() =>
            {
                using var image = SnapshotImage(i % 3);
                return (Color: i % 3, Name: SaveSnapshotDirect(f, image, T0));
            });
        }).ToArray();
        release.SetResult();
        var results = await Task.WhenAll(writes).WaitAsync(TimeSpan.FromSeconds(10));
        foreach (var result in results)
        {
            Assert.NotNull(result.Name);
            AssertSnapshotColor(await File.ReadAllBytesAsync(Path.Combine(SnapshotDirectory(f), result.Name!)),
                result.Color, "Concurrent crop");
        }
        Assert.Equal(12, results.Select(r => r.Name).Distinct().Count());
    }

    [Fact]
    public void P41_UnsupportedFilenameCannotPublishMissingEvidence()
    {
        using var f = new Fixture(); using var image = SnapshotImage(0);
        // Exceeds the filesystem component limit; baseline ImWrite returns false
        // but the production method still claims success by returning a filename.
        string? name = SaveSnapshotDirect(f, image, T0, new string('X', 300));
        Assert.Null(name);
        Assert.Empty(Directory.Exists(SnapshotDirectory(f))
            ? Directory.GetFiles(SnapshotDirectory(f)) : Array.Empty<string>());
    }
}
