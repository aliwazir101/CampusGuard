using CampusGuard.Core.Application.Hardware;
using System.Reflection;
using CampusGuard.Core.Application.AccessLogs.Commands;
using CampusGuard.Core.Application.Alerts;
using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Domain.AI;
using CampusGuard.Core.Domain.Common;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;
using CampusGuard.Infrastructure.Hardware;
using CampusGuard.Infrastructure.Persistence;
using CampusGuard.VisionWorker.HostedServices;
using CampusGuard.Web.Components.Common;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace CampusGuard.Tests;

public sealed partial class RecognitionFailureTests
{
    private sealed class GroupingClock(DateTime now) : TimeProvider
    {
        private long _ticks = now.Ticks;
        public void Set(DateTime time) => Interlocked.Exchange(ref _ticks, time.Ticks);
        public override DateTimeOffset GetUtcNow() => new(new DateTime(Interlocked.Read(ref _ticks), DateTimeKind.Utc));
    }

    // Production System notifications are persisted display records, not SMTP
    // sends. This fake display sink consumes their real CQRS feed exactly once.
    private sealed class GroupingNotificationSink
    {
        private readonly HashSet<int> _seen = new();
        public List<NotificationDto> Delivered { get; } = new();
        public async Task Poll(IFaceDatabase db)
        {
            var rows = await new GetNotificationsQueryHandler(db).Handle(new(500), default);
            Delivered.AddRange(rows.Where(n => n.Channel == "System" && _seen.Add(n.Id)));
        }
    }

    private static RecordAccessEventCommand GroupingUnknown(string camera = Camera, string category = "Unknown") =>
        new(null, null, camera, .1, false, "Entry", false, null, category, null);
    private static RecordAccessEventCommandHandler GroupingHandler(IFaceDatabase db, TimeProvider clock) =>
        new(db, new MockHardwareRegistry(), NullLogger<RecordAccessEventCommandHandler>.Instance, clock);
    private static Alert[] GroupingAlerts(IFaceDatabase db) => db.GetRecentAlerts(1000)
        .Where(a => db.GetObservationAlertGroup(a.Id) != null).OrderBy(a => a.Id).ToArray();

    [Fact]
    public async Task P42_ThirtyChurnObservationsPerMinuteProduceTwoNotificationsAndRetainEveryCrop()
    {
        using var f = new Fixture(); SetSnapshotImage(f);
        using var db = new SqliteFaceDatabase(NullLogger<SqliteFaceDatabase>.Instance, Path.Combine(f.Root, "minute.db"));
        SeedGroupingCamera(db, Camera);
        var clock = new GroupingClock(T0);
        var mediator = AttachGroupingDatabase(f, db, clock);
        var sink = new GroupingNotificationSink();
        for (int i = 0; i < 30; i++)
        {
            SetSnapshotImage(f, i % 3);
            var start = T0.AddSeconds(i * 2);
            clock.Set(start);
            await f.Process(i * 2 + 1, start, detector: SnapshotFaces(1));
            clock.Set(start.AddMilliseconds(300));
            await f.Process(i * 2 + 2, start.AddMilliseconds(300), detector: SnapshotFaces(1));
            await sink.Poll(db);
        }
        Assert.Equal(30, mediator.Commands.Count);
        var alerts = GroupingAlerts(db);
        Assert.Equal(2, alerts.Length);
        Assert.Equal(2, sink.Delivered.Count);
        var groups = alerts.Select(a => db.GetObservationAlertGroup(a.Id)!).ToArray();
        Assert.Equal(new[] { 15, 15 }, groups.Select(g => g.ObservationCount));
        Assert.Equal(TimeSpan.FromSeconds(30), groups[1].OpenedUtc - groups[0].OpenedUtc);
        var observations = alerts.SelectMany(a => db.GetAlertObservations(a.Id)).OrderBy(o => o.AccessLogId).ToArray();
        Assert.Equal(30, observations.Length);
        for (int i = 0; i < observations.Length; i++)
        {
            var item = observations[i];
            var stored = db.GetAccessLogById(item.AccessLogId)!;
            Assert.Null(stored.PersonId); Assert.False(stored.IsMatch);
            Assert.Equal(EventClassification.Observation, stored.EventClassification);
            Assert.Equal(VerificationLevel.Unverified, stored.VerificationLevel);
            Assert.NotEqual("Grant", stored.Decision);
            Assert.Equal(stored.SnapshotFile, db.GetUnknownPersonById(item.UnknownPersonId!.Value)!.BestSnapshotFile);
            var served = await RetrieveSnapshot(SnapshotDirectory(f), item.SnapshotFile!);
            Assert.Equal(200, served.Status);
            AssertSnapshotColor(served.Bytes, i % 3, "Grouped observation retrieval");
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task P42_WindowBoundaryAcknowledgementAndBackwardClockAreDeterministic(bool sqlite)
    {
        using var f = new Fixture();
        using var disk = sqlite ? new SqliteFaceDatabase(NullLogger<SqliteFaceDatabase>.Instance, Path.Combine(f.Root, "boundary.db")) : null;
        IFaceDatabase db = disk ?? (IFaceDatabase)f.Db;
        if (sqlite) SeedGroupingCamera(db, Camera);
        var clock = new GroupingClock(T0); var handler = GroupingHandler(db, clock);
        var first = await handler.Handle(GroupingUnknown(), default);
        var alert = Assert.Single(GroupingAlerts(db));
        Assert.True(db.AcknowledgeAlert(alert.Id));
        clock.Set(T0.AddSeconds(29.999)); await handler.Handle(GroupingUnknown(), default);
        clock.Set(T0.AddSeconds(-10)); await handler.Handle(GroupingUnknown(), default);
        Assert.Single(GroupingAlerts(db));
        Assert.True(db.GetAlertById(alert.Id)!.IsAcknowledged);
        var group = db.GetObservationAlertGroup(alert.Id)!;
        Assert.Equal(3, group.ObservationCount);
        Assert.Equal(T0.AddSeconds(-10), group.FirstObservedUtc);
        Assert.Equal(T0.AddSeconds(29.999), group.LatestObservedUtc);
        clock.Set(T0.AddSeconds(30)); await handler.Handle(GroupingUnknown(), default);
        clock.Set(T0.AddSeconds(59.999)); await handler.Handle(GroupingUnknown(), default);
        clock.Set(T0.AddSeconds(60)); await handler.Handle(GroupingUnknown(), default);
        Assert.Equal(new[] { 3, 2, 1 }, GroupingAlerts(db).Select(a => db.GetObservationAlertGroup(a.Id)!.ObservationCount));
        var notifications = db.GetRecentNotifications(100).Where(n => n.RuleKey == "RestrictedAreaViolation")
            .OrderBy(n => n.TimestampUtc).ToArray();
        Assert.Equal(new[] { T0, T0.AddSeconds(30), T0.AddSeconds(60) }, notifications.Select(n => n.TimestampUtc.ToUniversalTime()));
        var duplicate = db.SaveObservationAlert(new Alert { AlertSource = Camera, AccessLogId = first.Id },
            ObservationAlertPolicy.Unknown, clock);
        Assert.False(duplicate.Created); Assert.Equal(alert.Id, duplicate.AlertId);
        Assert.Equal(3, db.GetObservationAlertGroup(alert.Id)!.ObservationCount);
    }

    [Fact]
    public async Task P42_ConcurrentHandlersAndDatabaseInstancesAdmitOneGroupAndEveryObservation()
    {
        using var f = new Fixture(); var path = Path.Combine(f.Root, "concurrent.db");
        var databases = Enumerable.Range(0, 4).Select(_ => new SqliteFaceDatabase(NullLogger<SqliteFaceDatabase>.Instance, path)).ToArray();
        try
        {
            SeedGroupingCamera(databases[0], Camera);
            var clock = new GroupingClock(T0);
            var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var tasks = Enumerable.Range(0, 32).Select(async i => {
                await start.Task;
                return await Task.Run(() => GroupingHandler(databases[i % databases.Length], clock).Handle(GroupingUnknown(), default));
            }).ToArray();
            start.SetResult();
            var rows = await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(30));
            Assert.Equal(32, rows.Select(r => r.Id).Distinct().Count());
            var alert = Assert.Single(GroupingAlerts(databases[0]));
            Assert.Equal(32, databases[0].GetObservationAlertGroup(alert.Id)!.ObservationCount);
            Assert.Equal(rows.Select(r => r.Id).OrderBy(id => id), databases[0].GetAlertObservations(alert.Id).Select(o => o.AccessLogId));
            Assert.Single(databases[0].GetRecentNotifications(100), n => n.RuleKey == "RestrictedAreaViolation");
        }
        finally { foreach (var db in databases) db.Dispose(); }
    }

    [Fact]
    public async Task P42_CameraAndReviewCategoriesStayIndependentThroughWorker()
    {
        using var f = new Fixture(); SetSnapshotImage(f);
        using var db = new SqliteFaceDatabase(NullLogger<SqliteFaceDatabase>.Instance, Path.Combine(f.Root, "categories.db"));
        SeedGroupingCamera(db, Camera); SeedGroupingCamera(db, "Other camera");
        var clock = new GroupingClock(T0); AttachGroupingDatabase(f, db, clock);
        await f.Process(1, T0, detector: SnapshotFaces(3));
        await f.Process(2, T0.AddMilliseconds(300), detector: SnapshotFaces(3));
        // Actual coverage-review decision path, not a fabricated Unknown.
        var g = CoverageGallery(f); File.Move(g.PhotoB, g.PhotoB + ".disabled"); f.LoadGallery();
        g.Embedder.Probe = CoverageVector(1, 0); g.Embedder.Alternate = true;
        await f.Process(3, T0.AddMilliseconds(400), detector: SnapshotFaces(3));
        await f.Process(4, T0.AddMilliseconds(700), detector: SnapshotFaces(3));
        await GroupingHandler(db, clock).Handle(GroupingUnknown("Other camera"), default);
        var groups = GroupingAlerts(db).Select(a => db.GetObservationAlertGroup(a.Id)!).ToArray();
        Assert.Equal(3, groups.Length);
        Assert.Equal(3, Assert.Single(groups, g => g.CameraId == Camera && g.Category == ObservationAlertPolicy.Unknown).ObservationCount);
        var review = Assert.Single(groups, g => g.CameraId == Camera && g.Category == ObservationAlertPolicy.Review);
        Assert.Equal(3, review.ObservationCount);
        Assert.Equal(1, Assert.Single(groups, g => g.CameraId == "Other camera").ObservationCount);
        Assert.All(db.GetAlertObservations(review.AlertId), o => {
            var log = db.GetAccessLogById(o.AccessLogId)!;
            Assert.Equal(IdentityReview.CoverageIncomplete, o.Category); Assert.Equal("Review", log.Decision);
            Assert.Null(log.PersonId); Assert.Null(log.UnknownPersonId); Assert.False(log.IsMatch);
            Assert.Equal(VerificationLevel.Unverified, log.VerificationLevel);
        });
        var reviewAlert = db.GetAlertById(review.AlertId)!;
        Assert.Contains("Identity unverified", reviewAlert.Message);
        Assert.DoesNotContain("VIOLATION", reviewAlert.Message);
        Assert.Equal(3, db.GetRecentNotifications(100).Count(n => n.Channel == "System"));
    }

    [Fact]
    public async Task P42_EpochAndFreshWorkerWithReopenedDatabaseCannotResetNotificationLimit()
    {
        using var first = new Fixture(); SetSnapshotImage(first, 0);
        var path = Path.Combine(first.Root, "restart.db"); var clock = new GroupingClock(T0);
        using (var db = new SqliteFaceDatabase(NullLogger<SqliteFaceDatabase>.Instance, path))
        {
            SeedGroupingCamera(db, Camera); AttachGroupingDatabase(first, db, clock);
            await first.Process(1, T0, detector: SnapshotFaces(1)); await first.Process(2, T0.AddMilliseconds(300), detector: SnapshotFaces(1));
            first.Register(2); clock.Set(T0.AddSeconds(5)); SetSnapshotImage(first, 1);
            await first.Process(1, T0.AddSeconds(5), epoch: 2, detector: SnapshotFaces(1));
            await first.Process(2, T0.AddSeconds(5.3), epoch: 2, detector: SnapshotFaces(1));
            Assert.Equal(2, db.GetObservationAlertGroup(Assert.Single(GroupingAlerts(db)).Id)!.ObservationCount);
        }
        using var second = new Fixture(); SetSnapshotImage(second, 2);
        typeof(CameraWorker).GetField("_snapshotDir", SnapshotPrivate)!.SetValue(second.Worker, SnapshotDirectory(first));
        using var reopened = new SqliteFaceDatabase(NullLogger<SqliteFaceDatabase>.Instance, path);
        AttachGroupingDatabase(second, reopened, clock); clock.Set(T0.AddSeconds(10));
        await second.Process(1, T0.AddSeconds(10), detector: SnapshotFaces(1));
        await second.Process(2, T0.AddSeconds(10.3), detector: SnapshotFaces(1));
        var group = reopened.GetObservationAlertGroup(Assert.Single(GroupingAlerts(reopened)).Id)!;
        Assert.Equal(3, group.ObservationCount);
        Assert.Single(reopened.GetRecentNotifications(100), n => n.RuleKey == "RestrictedAreaViolation");
        var members = reopened.GetAlertObservations(group.AlertId);
        for (int i = 0; i < 3; i++) AssertSnapshotColor(await File.ReadAllBytesAsync(Path.Combine(SnapshotDirectory(first), members[i].SnapshotFile!)), i, "Restart evidence");
    }

    [Fact]
    public async Task P42_KnownRestrictedViolationsAreNotGroupedAndGroupCannotAcceptKnownOrFormalAccess()
    {
        using var f = new Fixture(); var clock = new GroupingClock(T0); var handler = GroupingHandler(f.Db, clock);
        var known = GroupingUnknown() with { IsMatch = true, PersonId = f.PersonId, Category = PersonCategory.Normal,
            VerificationLevel = VerificationLevel.Verified };
        var a = await handler.Handle(known, default); await handler.Handle(known, default);
        Assert.Empty(GroupingAlerts(f.Db));
        Assert.Equal(2, f.Db.GetRecentAlerts(1000).Count(r => r.AlertSource == Camera));
        Assert.Throws<ArgumentException>(() => f.Db.SaveObservationAlert(new Alert { AccessLogId = a.Id, AlertSource = Camera },
            ObservationAlertPolicy.Unknown, clock));
        var formal = await handler.Handle(GroupingUnknown() with { EventClassification = EventClassification.Access }, default);
        Assert.Throws<ArgumentException>(() => f.Db.SaveObservationAlert(new Alert { AccessLogId = formal.Id, AlertSource = Camera },
            ObservationAlertPolicy.Unknown, clock));
        Assert.Empty(GroupingAlerts(f.Db));
    }

    [Fact]
    public async Task P42_GroupedUnknownAndReviewCannotCompletePendingCard()
    {
        using var f = new Fixture(); var clock = new GroupingClock(DateTime.UtcNow); var handler = GroupingHandler(f.Db, clock);
        var card = await handler.Handle(new(f.PersonId, null, "P42-reader", 1, true, "Entry", true, 1,
            PersonCategory.Normal, null, EventClassification: EventClassification.Access,
            FaceVerificationRequired: true, CredentialReference: "P42-card", CorrelationReplayKey: "P42-card-replay"), default);
        for (int i = 0; i < 5; i++)
        {
            await handler.Handle(GroupingUnknown(), default);
            await handler.Handle(GroupingUnknown(category: IdentityReview.CoverageIncomplete) with {
                IsMatch = true, PersonId = f.PersonId, EventClassification = EventClassification.Access,
                VerificationLevel = VerificationLevel.Verified }, default);
        }
        Assert.Equal(AccessCorrelationState.AwaitingFace, f.Db.GetAccessCorrelation(card.Id)!.State);
        Assert.Equal(2, GroupingAlerts(f.Db).Length);
        Assert.All(f.Db.GetRecentAccessLogs(100).Where(l => l.CameraId == Camera), row => {
            Assert.Null(row.PersonId); Assert.False(row.IsMatch); Assert.NotEqual("Grant", row.Decision);
            Assert.Equal(EventClassification.Observation, row.EventClassification);
        });
    }

    private sealed class GroupingQueryMediator(IFaceDatabase db) : IMediator
    {
        public async Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default) =>
            request is GetAlertObservationsQuery query
                ? (TResponse)(object)await new GetAlertObservationsQueryHandler(db).Handle(query, cancellationToken)
                : request is CampusGuard.Core.Application.Users.GetUserScopeQuery
                    ? (TResponse)(object)CampusGuard.Core.Application.Users.UserScope.Unscoped
                    : throw new InvalidOperationException("Unexpected UI request in isolated render.");
    }

    // SEC-1 3b: AlertObservationList reads the signed-in account's scope. These
    // renders are the Main Control Room (an Admin, unscoped).
    private static ServiceProvider GroupingRenderServices(IFaceDatabase db) =>
        new ServiceCollection()
            .AddLogging()
            .AddSingleton<IMediator>(new GroupingQueryMediator(db))
            .AddSingleton<ICurrentActor>(new GroupingAdminActor())
            .AddSingleton<Microsoft.AspNetCore.Components.Authorization.AuthenticationStateProvider, GroupingAuthenticationState>()
            .AddSingleton<CampusGuard.Web.Services.CurrentUserScopeService>()
            .AddSingleton<Microsoft.JSInterop.IJSRuntime>(new GroupingNoScript())   // UI-PLAN P4: EvidencePicture
            .BuildServiceProvider();

    /// <summary>Static rendering never calls into the browser (the shared picture injects IJSRuntime).</summary>
    private sealed class GroupingNoScript : Microsoft.JSInterop.IJSRuntime
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) =>
            throw new InvalidOperationException("No browser in a render test.");

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) =>
            throw new InvalidOperationException("No browser in a render test.");
    }

    private sealed class GroupingAdminActor : ICurrentActor
    {
        public Task<CurrentActor> GetAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new CurrentActor("grouping.admin", AccessControl.Admin));
    }

    private sealed class GroupingAuthenticationState : Microsoft.AspNetCore.Components.Authorization.AuthenticationStateProvider
    {
        public override Task<Microsoft.AspNetCore.Components.Authorization.AuthenticationState> GetAuthenticationStateAsync() =>
            Task.FromResult(new Microsoft.AspNetCore.Components.Authorization.AuthenticationState(
                new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity())));
    }

    [Fact]
    public async Task P42_AlertQueryAndRenderedGroupExposeAllObservationPagesAndSafeEvidenceLinks()
    {
        using var f = new Fixture(); var clock = new GroupingClock(T0); var handler = GroupingHandler(f.Db, clock);
        for (int i = 0; i < 27; i++) await handler.Handle(GroupingUnknown() with {
            SnapshotFile = i == 0 ? null : i == 1 ? "../not-authorized.jpg" : $"unknown_test_{i}.jpg",
            ClipFile = i == 2 ? "clip_test.mp4" : null }, default);
        var alerts = await new GetRecentAlertsQueryHandler(f.Db).Handle(new(), default);
        var alert = Assert.Single(alerts, a => a.AlertSource == Camera);
        Assert.Equal(27, alert.ObservationGroup!.ObservationCount);
        var query = new GetAlertObservationsQueryHandler(f.Db);
        var page1 = await query.Handle(new(alert.Id, 0, 25), default);
        var page2 = await query.Handle(new(alert.Id, 25, 25), default);
        Assert.Equal(25, page1.Count); Assert.Equal(2, page2.Count);
        Assert.Equal(27, page1.Concat(page2).Select(o => o.AccessLogId).Distinct().Count());
        using var services = GroupingRenderServices(f.Db);
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        string html = await renderer.Dispatcher.InvokeAsync(async () => {
            var output = await renderer.RenderComponentAsync<AlertObservationList>(ParameterView.FromDictionary(new Dictionary<string, object?> {
                [nameof(AlertObservationList.Group)] = alert.ObservationGroup }));
            return output.ToHtmlString();
        });
        // UI-PLAN P4: plain words ("sightings"); the same facts, links and paging.
        Assert.Contains("27 sightings", html); Assert.Contains("First ", html); Assert.Contains("latest ", html);
        Assert.Contains("different people", html); Assert.Contains("Next sightings", html);
        Assert.Contains("/clips/clip_test.mp4", html);
        Assert.Contains(AlertObservationList.NoPhotoKept, html); Assert.Contains("/snapshots/unknown_test_2.jpg", html);
        Assert.DoesNotContain("href=\"/snapshots/..", html); Assert.DoesNotContain("unique people", html);
    }
}
