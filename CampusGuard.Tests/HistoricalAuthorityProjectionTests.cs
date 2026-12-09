using System.Reflection;
using System.Net;
using System.Text;
using CampusGuard.Core.Application.AccessLogs.Queries;
using CampusGuard.Core.Application.AccessLogs.Commands;
using CampusGuard.Core.Application.Attendance.Queries;
using CampusGuard.Core.Application.Activity.Queries;
using CampusGuard.Core.Application.Cameras.Queries;
using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Application.Vehicles.Queries;
using CampusGuard.Core.Application.AccessEvents.Queries;
using CampusGuard.Core.Application.CameraMatches.Queries;
using CampusGuard.Core.Application.Dashboard.Queries;
using CampusGuard.Core.Application.Analytics.Queries;
using CampusGuard.Core.Application.Reports.Queries;
using CampusGuard.Core.Application.Users;
using CampusGuard.Core.Domain.Common;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;
using CampusGuard.Web.Components.Pages;
using CampusGuard.Web.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;

namespace CampusGuard.Tests;

public sealed partial class RecognitionFailureTests
{
    private const string HistoricalLabel = "Historical observation — access authority revoked";
    private const BindingFlags P9Private = BindingFlags.Instance | BindingFlags.NonPublic;

    // Real stabilizer -> worker -> handler -> SQLite receipt. Invalidation lands
    // after the handler chose Grant, while the initial save is blocked.
    private static async Task<AccessLog> P9Historical(Fixture f, IFaceDatabase db)
    {
        var now = DateTime.UtcNow;
        int id = db.SavePerson(new Person { Name = "P9 historical", Status = "Active" });
        db.SaveCamera(new CameraDevice { Name = Camera, Enabled = true, Purpose = "Face", OperationalPurpose = CameraOperationalPurpose.AccessVerification });
        f.Gallery.Result = new(id, "P9 historical", .95, true, "Normal");
        var clock = new GroupingClock(now); ObservationClock(f, clock);
        var (effective, fault) = ObservationFault(db, "Gate"); AttachGroupingDatabase(f, effective, clock);
        await f.Process(1, now);
        var pending = Task.Run(() => f.Process(2, now.AddSeconds(.1)));
        try
        {
            await fault.Entered.Task.WaitAsync(TestWaits.Signal);
            await f.Process(3, now.AddSeconds(.2), detector: new FixedDetector(new[] { FaceAt(50, .1f) }));
        }
        finally { fault.Release.Set(); await pending.WaitAsync(TestWaits.Signal); }
        var row = Assert.Single(db.GetRecentAccessLogs(100));
        Assert.Equal("Grant", row.Decision); Assert.True(db.IsRecognitionObservationHistorical(row.Id));
        Assert.Equal(EventClassification.Observation, row.EventClassification);
        return row;
    }

    [Fact]
    public async Task P9_DurableRevocationIsProjectedWithoutRewritingAuditDecision()
    {
        using var f = new Fixture(); using var db = RecoveryDatabase(Path.Combine(f.Root, "p9-projection.db"));
        var row = await P9Historical(f, db);
        var recent = Assert.Single(await new GetRecentAccessLogsQueryHandler(db).Handle(new(), default));
        var matches = await new GetCameraMatchesQueryHandler(db).Handle(new(), default);
        var report = Assert.Single(await new GetReportEventsQueryHandler(db).Handle(new(DateTime.Today, DateTime.Today, null, null, null), default));
        foreach (var dto in new object[] { recent, Assert.Single(matches.Events), report })
        {
            Assert.Equal("Grant", dto.GetType().GetProperty("Decision")!.GetValue(dto));
            Assert.True((bool?)dto.GetType().GetProperty("AccessAuthorityRevoked")?.GetValue(dto) == true,
                "Production projection must carry the durable revocation flag separately from stored Grant.");
        }
        Assert.Equal("Grant", db.GetAccessLogById(row.Id)!.Decision);
        Assert.Equal(0, matches.Stats.VerifiedToday);
        string json = System.Text.Json.JsonSerializer.Serialize(recent);
        Assert.Contains("\"Decision\":\"Grant\"", json);
        Assert.Contains("\"AccessAuthorityRevoked\":true", json);
    }

    [Fact]
    public async Task P9_HistoricalGrantIsNotCountedAsAuthoritativeButObservationRemains()
    {
        using var f = new Fixture(); using var db = RecoveryDatabase(Path.Combine(f.Root, "p9-counts.db"));
        await P9Historical(f, db);
        var dashboard = await new GetDashboardStatsQueryHandler(db).Handle(new(), default);
        var camera = await new GetCameraMatchesQueryHandler(db).Handle(new(), default);
        var analytics = await new GetAnalyticsQueryHandler(db).Handle(new(), default);
        Assert.Equal(0, dashboard.GrantedToday); Assert.Equal(1, dashboard.EventsToday);
        Assert.Equal(0, camera.Stats.VerifiedToday); Assert.Equal(1, camera.Stats.DetectionsToday);
        Assert.Equal(0, analytics.Grants); Assert.Equal(1, analytics.TotalEvents);
        Assert.Empty(await new GetAccessEventsQueryHandler(db).Handle(new(), default));
        var access = await new GetEntryExitStatsQueryHandler(db).Handle(new(), default);
        Assert.Equal(0, access.EntriesToday); Assert.Equal(0, access.CurrentlyInside);
    }

    [Theory]
    [InlineData("camera-list")]
    [InlineData("camera-details")]
    [InlineData("report")]
    public async Task P9_ProductionMarkupIdentifiesHistoricalGrant(string surface)
    {
        using var f = new Fixture(); using var db = RecoveryDatabase(Path.Combine(f.Root, "p9-render.db"));
        await P9Historical(f, db);
        var camera = await new GetCameraMatchesQueryHandler(db).Handle(new(), default);
        var reports = await new GetReportEventsQueryHandler(db).Handle(new(DateTime.Today, DateTime.Today, null, null, null), default);
        var page = P9Page(surface, camera, reports);
        using var services = new ServiceCollection().AddLogging().BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        string html = await renderer.Dispatcher.InvokeAsync(async () => (await renderer.RenderComponentAsync<P9MarkupProbe>(
            ParameterView.FromDictionary(new Dictionary<string, object?> { [nameof(P9MarkupProbe.Page)] = page }))).ToHtmlString());
        html = WebUtility.HtmlDecode(html);
        Assert.Contains(HistoricalLabel, html);
        Assert.DoesNotContain(">VERIFIED<", html); Assert.DoesNotContain(">Identity verified<", html);
        Assert.DoesNotContain("text-success\">GRANT", html);
        if (surface == "camera-details" || surface == "report") Assert.Contains("Stored decision", html);
        if (surface.StartsWith("camera")) Assert.Matches("md-feed-security-status review\"[^>]*>HISTORICAL</b>", html);
        if (Environment.GetEnvironmentVariable("CAMPUSGUARD_P9_EVIDENCE_DIR") is { Length: > 0 } directory)
        {
            Directory.CreateDirectory(directory);
            await File.WriteAllTextAsync(Path.Combine(directory, "P9-" + surface + ".html"), html);
        }
    }

    // UI-4: the old first page (Home) became Overview and Live. This is the "home" case of
    // the test above, on the page that now shows records: Live's feed, rendered whole
    // against the same database.
    [Fact]
    public async Task P9_TheLivePageIdentifiesHistoricalGrant()
    {
        using var f = new Fixture(); using var db = RecoveryDatabase(Path.Combine(f.Root, "p9-live.db"));
        await P9Historical(f, db);
        using var host = new Ui4PageHost(AccessControl.Admin, database: db);

        string html = WebUtility.HtmlDecode(await host.RenderAsync<Live>());

        Assert.Contains("P9 historical", html);
        Assert.Contains(">Authority revoked<", html);                       // the feed's words for a historical grant
        Assert.DoesNotContain(">VERIFIED<", html); Assert.DoesNotContain(">Identity verified<", html);
        Assert.DoesNotContain("text-success\">GRANT", html);
        Assert.DoesNotContain(">Entry granted<", html);                     // the stored Grant is never shown as an entry
        Assert.DoesNotContain(">Recognised<", html);
        Assert.Contains(LiveView.EntriesLine, html);                        // and it is not counted as one
        Assert.DoesNotContain("Entries today:", html);
    }

    // Render production markup, skipping live timers/hub connections.
    public sealed class P9MarkupProbe : ComponentBase
    {
        [Parameter] public ComponentBase Page { get; set; } = null!;
        protected override void BuildRenderTree(RenderTreeBuilder builder) =>
            Page.GetType().GetMethod("BuildRenderTree", P9Private)!.Invoke(Page, new object[] { builder });
    }

    private static ComponentBase P9Page(string surface, CameraMatchesResultDto matches, List<ReportEventDto> reports)
    {
        ComponentBase page = surface == "report" ? new Reports() : new CameraMatches();
        void Set(string field, object value) => page.GetType().GetField(field, P9Private)!.SetValue(page, value);
        Set("_ctx", new CurrentUserContext("isolated", "Admin", UserScope.Unscoped));
        if (surface == "report") { Set("_events", reports); Set("_activeTab", "ledger"); }
        else { Set("_matches", matches.Events); Set("_stats", matches.Stats); Set("_detailTab", surface == "camera-details" ? "Technical" : "Context"); }
        return page;
    }

    public sealed class P9DownloadSink : IJSRuntime
    {
        public byte[] Bytes { get; private set; } = [];
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) => InvokeAsync<TValue>(identifier, default, args);
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken token, object?[]? args)
        {
            Assert.Equal("downloadFileFromBytes", identifier); Bytes = Convert.FromBase64String((string)args![2]!);
            return ValueTask.FromResult(default(TValue)!);
        }
    }

    [Fact]
    public async Task P9_ReportCsvSeparatesStoredDecisionAndAuthority()
    {
        using var f = new Fixture(); using var db = RecoveryDatabase(Path.Combine(f.Root, "p9-export.db"));
        var row = await P9Historical(f, db);
        var rows = await new GetReportEventsQueryHandler(db).Handle(new(DateTime.Today, DateTime.Today, null, null, null), default);
        var page = P9Page("report", new(new(0, 0, 0, 0, 0, 0), []), rows); var sink = new P9DownloadSink();
        typeof(Reports).GetProperty("JS", P9Private)!.SetValue(page, sink);
        await (Task)typeof(Reports).GetMethod("ExportCsvAsync", P9Private)!.Invoke(page, null)!;
        string csv = Encoding.UTF8.GetString(sink.Bytes);
        Assert.Contains("StoredDecision,AuthorityStatus", csv); Assert.Contains(HistoricalLabel, csv);
        Assert.Contains("Grant", csv); Assert.Equal("Grant", db.GetAccessLogById(row.Id)!.Decision);
    }

    [Theory]
    [InlineData("Known", "Grant")]
    [InlineData("Formal", "Grant")]
    [InlineData("Unknown", "Review")]
    [InlineData("Review", "Review")]
    public async Task P9_HealthyCategoriesAndFormalAccessKeepTheirExistingMeaning(string kind, string decision)
    {
        using var f = new Fixture(); using var db = RecoveryDatabase(Path.Combine(f.Root, "p9-healthy.db"));
        int person = db.SavePerson(new Person { Name = "P9 fresh", Status = "Active" });
        bool known = kind is "Known" or "Formal", formal = kind == "Formal";
        var row = await GroupingHandler(db, TimeProvider.System).Handle(new RecordAccessEventCommand(known ? person : null, null,
            formal ? "P9-rfid-reader" : Camera, known ? .95 : .1, known, "Entry", true, 1,
            kind == "Review" ? IdentityReview.CoverageIncomplete : known ? "Normal" : "Unknown", null,
            EventClassification: formal ? EventClassification.Access : EventClassification.Observation,
            VerificationLevel: formal ? VerificationLevel.Verified : VerificationLevel.Inferred,
            Recognition: formal ? null : new RecognitionObservationContext(Guid.NewGuid(), DateTime.UtcNow, () => true)), default);
        // Query the persisted row's actual local day.
        var day = row.TimestampUtc.ToLocalTime().Date;
        var dto = Assert.Single(await new GetRecentAccessLogsQueryHandler(db).Handle(new(), default));
        var report = Assert.Single(await new GetReportEventsQueryHandler(db).Handle(new(day, day, null, null, null), default));
        Assert.Equal(decision, dto.Decision); Assert.Equal(decision, report.Decision);
        Assert.False(dto.AccessAuthorityRevoked); Assert.False(report.AccessAuthorityRevoked);
        Assert.DoesNotContain(HistoricalLabel, dto.DecisionDisplay);
        var access = await new GetAccessEventsQueryHandler(db).Handle(new(DateLocal: DateOnly.FromDateTime(day)), default);
        var attendance = Assert.Single(await new GetAttendanceProjectionQueryHandler(db).Handle(new(day), default));
        Assert.Equal(formal, attendance.Present); Assert.Equal(formal ? 1 : 0, access.Count);
        if (formal) Assert.Equal("Grant", access[0].Decision);
        if (!known) { Assert.Null(dto.PersonId); Assert.False(dto.IsMatch); Assert.NotEqual("Grant", dto.Decision); }
        if (kind == "Review") Assert.Equal(IdentityReview.Label, dto.PersonName);
        Assert.Equal(decision, db.GetAccessLogById(row.Id)!.Decision);

        ComponentBase page;
        if (formal)
        {
            page = new EntryExit();
            ((List<AccessEventDto>)typeof(EntryExit).GetField("_buffer", P9Private)!.GetValue(page)!).AddRange(access);
            typeof(EntryExit).GetField("_selectedEvent", P9Private)!.SetValue(page, access[0]);
        }
        else page = P9Page("camera-list", new(new(1, known ? 1 : 0, 0, known ? 0 : 1, 0, known ? 0 : 1), [dto]), [report]);
        using var services = new ServiceCollection().AddLogging().BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        string html = await renderer.Dispatcher.InvokeAsync(async () => (await renderer.RenderComponentAsync<P9MarkupProbe>(
            ParameterView.FromDictionary(new Dictionary<string, object?> { [nameof(P9MarkupProbe.Page)] = page }))).ToHtmlString());
        html = WebUtility.HtmlDecode(html);
        Assert.DoesNotContain(HistoricalLabel, html);
        Assert.Contains(kind switch { "Formal" => "Allowed", "Known" => "Identity verified", "Review" => "Gallery coverage incomplete", _ => "No enrolled identity" }, html);
    }

    [Fact]
    public async Task P9_LiveLegacyPayloadIsRehydratedFromReceiptAndMetadataFailureDoesNotInventAuthority()
    {
        using var f = new Fixture(); using var db = RecoveryDatabase(Path.Combine(f.Root, "p9-live.db"));
        await P9Historical(f, db);
        var row = Assert.Single(await new GetRecentAccessLogsQueryHandler(db).Handle(new(), default));
        var legacyPayload = row with { AccessAuthorityRevoked = false };
        Assert.True(new AccessAuthorityProjection(db).Apply(legacyPayload).AccessAuthorityRevoked);
        var effective = DispatchProxy.Create<IFaceDatabase, FaultDatabase>();
        var fault = (FaultDatabase)(object)effective; fault.Inner = db; fault.Available = true;
        fault.FailMethod = "IsRecognitionObservationHistorical";
        Assert.ThrowsAny<Exception>(() => new AccessAuthorityProjection(effective).Apply(legacyPayload));
        fault.FailMethod = nameof(IFaceDatabase.GetRecognitionObservationRevocations);
        await Assert.ThrowsAnyAsync<Exception>(() => new GetRecentAccessLogsQueryHandler(effective).Handle(new(), default));
        Assert.Equal("Grant", db.GetAccessLogById(row.Id)!.Decision);
    }

    [Fact]
    public async Task P9_LiveProjectionReadFailureCannotInterruptIndependentObservationPersistence()
    {
        using var f = new Fixture(); SetSnapshotImage(f);
        using var db = RecoveryDatabase(Path.Combine(f.Root, "p9-push-failure.db")); SeedGroupingCamera(db, Camera);
        var effective = DispatchProxy.Create<IFaceDatabase, FaultDatabase>();
        var fault = (FaultDatabase)(object)effective; fault.Inner = db; fault.Available = true;
        fault.FailMethod = "IsRecognitionObservationHistorical";
        var clock = new GroupingClock(T0); ObservationClock(f, clock); AttachGroupingDatabase(f, effective, clock);
        await f.Process(1, T0, detector: SnapshotFaces(2));
        await f.Process(2, T0.AddSeconds(.3), detector: SnapshotFaces(2));
        var rows = db.GetRecentAccessLogs(100).ToArray();
        Assert.Equal(2, rows.Length); Assert.Equal(2, db.GetUnknownPersons().Count());
        Assert.Equal(2, rows.Select(r => r.SnapshotFile).Distinct().Count());
        Assert.All(rows, r => { Assert.Null(r.PersonId); Assert.NotEqual("Grant", r.Decision); });
        Assert.Equal(0, f.Worker.PendingRecognitionObservationCount);
        await f.Process(3, T0.AddSeconds(.5), detector: SnapshotFaces(2));
        Assert.Equal(2, db.GetRecentAccessLogs(100).Count()); // projection failure never replays persistence
    }

    [Fact]
    public async Task P9_ProjectionRefreshReadsDurableMetadataAndPreservesScopeAndLegacyRows()
    {
        using var f = new Fixture(); string path = Path.Combine(f.Root, "p9-refresh.db");
        int id; var key = Guid.NewGuid();
        using (var db = RecoveryDatabase(path))
        {
            var row = new AccessLog { CameraId = Camera, IsMatch = true, Decision = "Grant", TimestampUtc = DateTime.UtcNow.AddYears(-1) };
            id = db.SaveRecognitionObservation(key, row, null, true).AccessLogId;
            var query = new GetRecentAccessLogsQueryHandler(db);
            Assert.False(Assert.Single(await query.Handle(new(), default)).AccessAuthorityRevoked); // age is irrelevant
            db.RevokeRecognitionObservationAuthority(key);
            Assert.True(Assert.Single(await query.Handle(new(), default)).AccessAuthorityRevoked); // no long-lived cache
            Assert.Empty(await query.Handle(new(Scope: UserScope.Empty), default));
        }
        using var reopened = RecoveryDatabase(path);
        var historical = Assert.Single(await new GetRecentAccessLogsQueryHandler(reopened).Handle(new(), default));
        Assert.True(historical.AccessAuthorityRevoked); Assert.Equal("Grant", historical.Decision); Assert.Equal(id, historical.Id);
        int legacy = reopened.SaveAccessLog(new AccessLog { CameraId = Camera, Decision = "Grant", TimestampUtc = DateTime.UtcNow.AddYears(-2) });
        var legacyDto = (await new GetRecentAccessLogsQueryHandler(reopened).Handle(new(), default)).Single(r => r.Id == legacy);
        Assert.False(legacyDto.AccessAuthorityRevoked); // no invented revocation for absent receipt metadata
        Assert.Contains("not a formal access transaction", legacyDto.AuthorityStatus);
    }

    [Fact]
    public async Task P9_RevokedObservationDoesNotRevokeOrRelabelAnIndependentFormalTransaction()
    {
        using var f = new Fixture(); using var db = RecoveryDatabase(Path.Combine(f.Root, "p9-formal.db"));
        var historical = await P9Historical(f, db);
        var formal = await GroupingHandler(db, TimeProvider.System).Handle(new RecordAccessEventCommand(
            historical.PersonId, null, "P9-rfid-reader", 1, true, "Entry", true, 1, "Normal", null,
            EventClassification: EventClassification.Access, VerificationLevel: VerificationLevel.Verified), default);
        // Historical linkage is not evidence that the formal transaction itself was revoked.
        db.CorrelateAccessEvent(formal.Id, historical.Id, null, null);
        var access = Assert.Single(await new GetAccessEventsQueryHandler(db).Handle(new(), default));
        Assert.Equal("Grant", access.Decision);
        var recent = await new GetRecentAccessLogsQueryHandler(db).Handle(new(), default);
        Assert.True(recent.Single(r => r.Id == historical.Id).AccessAuthorityRevoked);
        Assert.False(recent.Single(r => r.Id == formal.Id).AccessAuthorityRevoked);
        Assert.Equal(1, (await new GetDashboardStatsQueryHandler(db).Handle(new(), default)).GrantedToday);
        var stats = await new GetEntryExitStatsQueryHandler(db).Handle(new(), default);
        Assert.Equal(1, stats.EntriesToday); Assert.Equal(1, stats.CurrentlyInside);
        Assert.True(Assert.Single(await new GetAttendanceProjectionQueryHandler(db).Handle(new(DateTime.Today), default)).Present);
        Assert.Equal("Grant", db.GetAccessLogById(historical.Id)!.Decision);
        Assert.Equal("Grant", db.GetAccessLogById(formal.Id)!.Decision);
    }

    [Fact]
    public async Task P9_LateHistoricalAcknowledgementCannotConsumeNewerPersonsEligibilityOrCooldown()
    {
        using var f = new Fixture(); using var db = RecoveryDatabase(Path.Combine(f.Root, "p9-newer.db"));
        int a = db.SavePerson(new Person { Name = "Old A", RegistrationNo = "P9-A", Status = "Active" });
        int b = db.SavePerson(new Person { Name = "Fresh B", RegistrationNo = "P9-B", Status = "Active" });
        var now = DateTime.UtcNow; var clock = new GroupingClock(now); ObservationClock(f, clock);
        var (effective, fault) = ObservationFault(db, "Gate"); AttachGroupingDatabase(f, effective, clock);
        f.Gallery.Result = new(a, "Old A", .95, true, "Normal");
        await f.Process(1, now); var old = Task.Run(() => f.Process(2, now.AddSeconds(.1)));
        try
        {
            await fault.Entered.Task.WaitAsync(TestWaits.Signal); fault.Mode = "";
            f.Gallery.Result = new(b, "Fresh B", .96, true, "Normal");
            await f.Process(3, now.AddSeconds(.2)); Assert.Empty(db.GetRecentAccessLogs(100));
            await f.Process(4, now.AddSeconds(.3));
            Assert.Equal(b, Assert.Single(db.GetRecentAccessLogs(100)).PersonId);
        }
        finally { fault.Release.Set(); await old.WaitAsync(TestWaits.Signal); }
        var rows = await new GetRecentAccessLogsQueryHandler(db).Handle(new(), default);
        Assert.Equal(2, rows.Count); Assert.True(rows.Single(r => r.PersonId == a).AccessAuthorityRevoked);
        Assert.False(rows.Single(r => r.PersonId == b).AccessAuthorityRevoked);
        await f.Process(5, now.AddSeconds(.4)); await f.Process(6, now.AddSeconds(.5));
        Assert.Equal(2, db.GetRecentAccessLogs(100).Count()); // B's valid cooldown survives A's late acknowledgement
        Assert.Equal(1, (await new GetDashboardStatsQueryHandler(db).Handle(new(), default)).GrantedToday);
        Assert.Equal(0, f.Worker.PendingRecognitionObservationCount);
        Assert.Empty(await new GetAccessEventsQueryHandler(db).Handle(new(), default));
    }

    [Fact]
    public async Task P9_ProductionPdfExportRetainsHistoricalDecisionAndCanBeRendered()
    {
        using var f = new Fixture(); using var db = RecoveryDatabase(Path.Combine(f.Root, "p9-pdf.db"));
        await P9Historical(f, db);
        var rows = await new GetReportEventsQueryHandler(db).Handle(new(DateTime.Today, DateTime.Today, null, null, null), default);
        var page = P9Page("report", new(new(0, 0, 0, 0, 0, 0), []), rows); var sink = new P9DownloadSink();
        typeof(Reports).GetProperty("JS", P9Private)!.SetValue(page, sink);
        QuestPDF.Settings.License = QuestPDF.Infrastructure.LicenseType.Community;
        await (Task)typeof(Reports).GetMethod("ExportPdfAsync", P9Private)!.Invoke(page, null)!;
        Assert.StartsWith("%PDF", Encoding.ASCII.GetString(sink.Bytes.Take(8).ToArray()));
        Assert.True(sink.Bytes.Length > 1000);
        // Optional artifact for independent text/visual verification, synthetic data only.
        if (Environment.GetEnvironmentVariable("CAMPUSGUARD_P9_EVIDENCE_DIR") is { Length: > 0 } directory)
        {
            Directory.CreateDirectory(directory);
            await File.WriteAllBytesAsync(Path.Combine(directory, "P9-historical-report.pdf"), sink.Bytes);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task P9_CameraDeviceContextAndInvestigationDoNotShowRevokedGrantAsOk(bool drawer)
    {
        using var f = new Fixture(); using var db = RecoveryDatabase(Path.Combine(f.Root, "p9-camera-context.db"));
        await P9Historical(f, db);
        var camera = Assert.Single(await new GetCamerasQueryHandler(db).Handle(new(), default));
        var page = new Cameras();
        typeof(Cameras).GetProperty("Database", P9Private)!.SetValue(page, db);
        typeof(Cameras).GetField("_ctx", P9Private)!.SetValue(page, new CurrentUserContext("test", "Admin", UserScope.Unscoped));
        await (Task)typeof(Cameras).GetMethod("LoadCameraContextAsync", P9Private)!.Invoke(page, new object?[] { camera, drawer, null })!;
        using var services = new ServiceCollection().AddLogging().BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        string html = WebUtility.HtmlDecode(await renderer.Dispatcher.InvokeAsync(async () => (await renderer.RenderComponentAsync<P9MarkupProbe>(
            ParameterView.FromDictionary(new Dictionary<string, object?> { [nameof(P9MarkupProbe.Page)] = page }))).ToHtmlString()));
        Assert.Contains(HistoricalLabel, html); Assert.Contains("Stored decision: Grant", html);
        Assert.DoesNotContain("Observation / Inferred / Grant", html);
    }

    private sealed class P9ActivityMediator(IFaceDatabase db) : IMediator
    {
        public async Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
        {
            object result = request switch
            {
                GetRecentAccessLogsQuery q => await new GetRecentAccessLogsQueryHandler(db).Handle(q, cancellationToken),
                GetRecentPlateEventsQuery q => await new GetRecentPlateEventsQueryHandler(db).Handle(q, cancellationToken),
                _ => throw new NotSupportedException()
            };
            return (TResponse)result;
        }
    }

    [Fact]
    public async Task P9_UnifiedActivityProjectionDoesNotDropDurableAuthorityMetadata()
    {
        using var f = new Fixture(); using var db = RecoveryDatabase(Path.Combine(f.Root, "p9-activity.db"));
        await P9Historical(f, db);
        var row = Assert.Single(await new GetRecentActivityQueryHandler(new P9ActivityMediator(db)).Handle(new(), default));
        Assert.Equal("Grant", row.Decision);
        Assert.True((bool?)row.GetType().GetProperty("AccessAuthorityRevoked")?.GetValue(row) == true);
    }
}
