using CampusGuard.Core.Application.Common;
using CampusGuard.Web.Components.Common;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Common;
using OpenCvSharp;

namespace CampusGuard.Tests;

public sealed partial class RecognitionFailureTests
{
    [Fact]
    public async Task P6_ProductionReviewCropsRemainIndependentAndAuthorizedAfterSqlitePersistence()
    {
        using var f = new Fixture(); SetSnapshotImage(f);
        var gallery = CoverageGallery(f); File.Move(gallery.PhotoB, gallery.PhotoB + ".disabled"); f.LoadGallery();
        using var db = RecoveryDatabase(Path.Combine(f.Root, "p6-review.db")); SeedGroupingCamera(db, Camera);
        AttachGroupingDatabase(f, db, new GroupingClock(T0));
        await f.Process(1, T0, detector: SnapshotFaces(3));
        var rows = db.GetRecentAccessLogs(100).OrderBy(r => r.Id).ToArray();
        Assert.Equal(3, rows.Length); Assert.Equal(3, rows.Select(r => r.SnapshotFile).Distinct().Count());
        for (int i = 0; i < rows.Length; i++)
        {
            var row = rows[i]; Assert.Null(row.PersonId); Assert.False(row.IsMatch); Assert.Equal("Review", row.Decision);
            Assert.Equal(IdentityReview.CoverageIncomplete, row.Category); Assert.Null(row.UnknownPersonId);
            Assert.Equal(EventClassification.Observation, row.EventClassification); Assert.Equal(VerificationLevel.Unverified, row.VerificationLevel);
            AssertSnapshotColor(await File.ReadAllBytesAsync(Path.Combine(SnapshotDirectory(f), row.SnapshotFile!)), i, "Stored Review crop");
            var served = await RetrieveSnapshot(SnapshotDirectory(f), row.SnapshotFile!);
            Assert.Equal(200, served.Status); AssertSnapshotColor(served.Bytes, i, "Authorized Review response");
            Assert.Equal(401, (await RetrieveSnapshot(SnapshotDirectory(f), row.SnapshotFile!, authenticated: false)).Status);
        }
        Assert.Empty(db.GetUnknownPersons()); // retrieval does not broaden enrollment policy
        Assert.Equal(3, db.GetAlertObservations(Assert.Single(GroupingAlerts(db)).Id).Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task P6_FailedReviewWriteRetainsObservationWithoutClaimingEvidence(bool throws)
    {
        using var f = new Fixture(); SetSnapshotImage(f);
        var gallery = CoverageGallery(f); File.Move(gallery.PhotoB, gallery.PhotoB + ".disabled"); f.LoadGallery();
        SnapshotWriter(f, (_, _) => throws ? throw new IOException("Isolated image failure") : false);
        await f.Process(1, T0);
        var row = Assert.Single(f.Db.GetRecentAccessLogs(100), r => r.CameraId == Camera);
        Assert.Equal("Review", row.Decision); Assert.Null(row.PersonId); Assert.Null(row.SnapshotFile);
        Assert.Empty(Directory.GetFiles(SnapshotDirectory(f)));
    }

    [Theory]
    [InlineData("review_camera_20261026_100000_123_coverage-review-50-60.jpg")]
    [InlineData("review_camera_with_underscores_20261026_100000_123_coverage-review-50-60_1234567890abcdef1234567890abcdef.jpg")]
    public async Task P6_ActualLegacyAndCurrentReviewFormatsAreRetrievable(string name)
    {
        using var f = new Fixture(); Directory.CreateDirectory(SnapshotDirectory(f)); using var image = SnapshotImage(2);
        Assert.True(Cv2.ImWrite(Path.Combine(SnapshotDirectory(f), name), image));
        var served = await RetrieveSnapshot(SnapshotDirectory(f), name);
        Assert.Equal(200, served.Status); AssertSnapshotColor(served.Bytes, 2, "Review format");
    }

    [Theory]
    [InlineData("review_arbitrary.jpg")]
    [InlineData("review_camera_20261026_100000_123_Name_1234567890abcdef1234567890abcdef.jpg")]
    [InlineData("review_camera_20261026_100000_123_coverage-review-50-60_bad.jpg")]
    [InlineData("review_camera_20261026_100000_123_coverage-review-50-60.jpg.exe")]
    [InlineData("review_%2f_camera_20261026_100000_123_coverage-review-50-60.jpg")]
    [InlineData("review_%255c_camera_20261026_100000_123_coverage-review-50-60.jpg")]
    [InlineData("review_camera_20261026_100000_123_coverage-review-50-60:stream.jpg")]
    [InlineData(".face-1234567890abcdef1234567890abcdef.jpg")]
    public async Task P6_ExistingArbitraryOrEscapedFilesAreNotExposed(string name)
    {
        using var f = new Fixture(); Directory.CreateDirectory(SnapshotDirectory(f));
        if (!name.Contains(':')) { using var image = SnapshotImage(0); File.WriteAllBytes(Path.Combine(SnapshotDirectory(f), name), image.ToBytes(".jpg")); }
        Assert.Equal(404, (await RetrieveSnapshot(SnapshotDirectory(f), name)).Status);
        Assert.Equal(404, (await RetrieveSnapshot(SnapshotDirectory(f), "../" + name)).Status);
        Assert.Equal(404, (await RetrieveSnapshot(SnapshotDirectory(f), "C:\\" + name)).Status);
    }
    [Fact]
    public async Task P6_OperatorGroupDisplaysWorkingReviewEvidenceLinksWithoutEnrollmentAuthority()
    {
        using var f = new Fixture(); SetSnapshotImage(f);
        var g = CoverageGallery(f); File.Move(g.PhotoB, g.PhotoB + ".disabled"); f.LoadGallery();
        using var db = RecoveryDatabase(Path.Combine(f.Root, "p6-ui.db")); SeedGroupingCamera(db, Camera);
        AttachGroupingDatabase(f, db); await f.Process(1, T0, detector: SnapshotFaces(2));
        var group = db.GetObservationAlertGroup(Assert.Single(GroupingAlerts(db)).Id)!;
        using var services = new ServiceCollection().AddLogging().AddSingleton<IMediator>(new GroupingQueryMediator(db)).BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        string html = await renderer.Dispatcher.InvokeAsync(async () => (await renderer.RenderComponentAsync<AlertObservationList>(
            ParameterView.FromDictionary(new Dictionary<string, object?> { [nameof(AlertObservationList.Group)] = group }))).ToHtmlString());
        Assert.Contains("Identity unverified", html); Assert.Contains("2 observations", html);
        foreach (var row in db.GetRecentAccessLogs(100)) Assert.Contains("/snapshots/" + row.SnapshotFile, html);
        Assert.DoesNotContain("Preview unavailable", html); Assert.DoesNotContain("Review/enrollment record", html);
    }

}
