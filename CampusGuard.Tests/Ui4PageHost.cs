using System.Text.RegularExpressions;
using CampusGuard.Core.Application.Activity.Queries;
using CampusGuard.Core.Application.Alerts;
using CampusGuard.Core.Application.Audit.Queries;
using CampusGuard.Core.Application.Cameras;
using CampusGuard.Core.Application.Cameras.Queries;
using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Application.Dashboard;
using CampusGuard.Core.Application.Incidents;
using CampusGuard.Core.Application.Persons.Commands;
using CampusGuard.Core.Application.Persons.Queries;
using CampusGuard.Core.Application.RestrictedAreas;
using CampusGuard.Core.Application.SystemHealth;
using CampusGuard.Core.Application.Unknowns.Queries;
using CampusGuard.Core.Application.Users;
using CampusGuard.Core.Application.Visitors;
using CampusGuard.Core.Application.Visitors.Queries;
using CampusGuard.Core.Domain.AI;
using CampusGuard.Core.Domain.Common;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Hardware;
using CampusGuard.Core.Domain.Persistence;
using CampusGuard.Infrastructure.Persistence;
using CampusGuard.Web.Configuration;
using CampusGuard.Web.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.HtmlRendering.Infrastructure;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.JSInterop;

namespace CampusGuard.Tests;

/// <summary>
/// UI-4: a temporary SQLite database, the real query handlers and one signed-in
/// account, for rendering the Live and Overview pages once, to HTML, the way
/// the server prerenders them. The health banner's snapshot is handed in, so a
/// test can say which camera the banner lists as offline.
/// </summary>
internal sealed class Ui4PageHost : IDisposable
{
    public const string GateA = "Gate A";
    public const string GateB = "Gate B [Group: Hostels | Side: North]";

    private readonly string _path = TestTempRoot.NewPath("ui4-page", ".db");
    private readonly ServiceProvider _services;
    private readonly PageAddress _address;
    private readonly bool _ownsDatabase;

    public SqliteFaceDatabase Db { get; }
    public BannerSource Banner { get; } = new();
    public PageMediator Mediator { get; }
    public string Username { get; }

    /// <param name="database">
    /// A database another test filled and owns (it is not disposed here); by
    /// default the host makes an empty one of its own.
    /// </param>
    /// <param name="dataFolder">
    /// UI-PLAN P3: a scratch folder (under TestTempRoot) the pages read as their data
    /// folder: <c>Data\unknown</c> for camera photos, <c>Enroll</c> for face photos. By
    /// default the settings name no folder and a test must not read files.
    /// </param>
    public Ui4PageHost(string role, UserScope? scope = null, string address = "http://localhost/live", SqliteFaceDatabase? database = null,
        string? dataFolder = null)
    {
        Username = "ui4." + role.ToLowerInvariant();
        _ownsDatabase = database == null;
        Db = database ?? new SqliteFaceDatabase(NullLogger<SqliteFaceDatabase>.Instance, _path);
        Mediator = new PageMediator(Db, scope ?? UserScope.Unscoped, role);

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IJSRuntime>(new NoScript());
        services.AddSingleton<IFaceDatabase>(Db);
        services.AddSingleton<IMediator>(Mediator);
        services.AddSingleton<ICurrentActor>(new PageActor(Username, role));
        services.AddSingleton<AuthenticationStateProvider, SignedOutState>();
        services.AddSingleton<NavigationManager>(_address = new PageAddress(address));
        services.AddSingleton(Options.Create(dataFolder == null
            ? new DashboardSettings()
            : new DashboardSettings { DatabasePath = Path.Combine(dataFolder, "Data", "facerec.db") }));
        services.AddSingleton(new LiveEventFeed(NullLogger<LiveEventFeed>.Instance));
        services.AddSingleton<IHealthBannerSource>(Banner);
        services.AddSingleton<IOnvifService>(new NoOnvif());
        services.AddSingleton<IEnrollmentScreeningService>(new NoScreening());
        services.AddSingleton<MonitoringStatusSignal>();
        services.AddSupplyValueFromQueryProvider();
        services.AddSingleton<CurrentUserScopeService>();
        services.AddSingleton<OpenAlertCounter>();
        _services = services.BuildServiceProvider();
    }

    public OpenAlertCounter OpenAlerts => _services.GetRequiredService<OpenAlertCounter>();

    /// <summary>Where the rendered page asked to be taken, or null when it stayed.</summary>
    public string? NavigatedTo => _address.AskedFor;

    /// <summary>A moment of today, local time, that is never tomorrow.</summary>
    public static DateTime TodayUtc(int minute = 0) =>
        DateTime.SpecifyKind(DateTime.Today, DateTimeKind.Local).AddMinutes(1 + minute).ToUniversalTime();

    public int Camera(string name, bool enabled = true) =>
        Db.SaveCamera(new CameraDevice { Name = name, Source = "verify-no-camera", Enabled = enabled, Purpose = "Face" });

    public int Person(string name) =>
        Db.SavePerson(new Person { Name = name, RegistrationNo = "REG-" + name.Replace(" ", ""), PersonType = "Student" });

    public int Sighting(string camera, int? personId, int minute = 0, string? snapshot = null,
        string category = "Normal", bool simulated = false) =>
        Db.SaveAccessLog(new AccessLog
        {
            TimestampUtc = TodayUtc(minute), PersonId = personId, CameraId = camera, Similarity = 0.8,
            IsMatch = personId.HasValue, Direction = "Entry", Decision = personId.HasValue ? "Grant" : "Review",
            Category = personId.HasValue ? category : "Unknown", EventClassification = EventClassification.Observation,
            VerificationLevel = VerificationLevel.Unverified, SnapshotFile = snapshot, IsSimulated = simulated
        });

    public int Plate(string camera, string text, int minute = 0) =>
        Db.SavePlateEvent(new PlateEvent { TimestampUtc = TodayUtc(minute), PlateText = text, CameraId = camera, Score = 0.9 });

    public int Alert(string source, string message, string level = "High", int? accessLogId = null) =>
        Db.SaveAlert(new Alert
        {
            TimestampUtc = DateTime.UtcNow, AlertSource = source, Message = message, AlertLevel = level, AccessLogId = accessLogId
        });

    public int Unknown(string camera, string status = "New") =>
        Db.SaveUnknownPerson(new UnknownPerson
        {
            FirstSeenUtc = TodayUtc(), LastSeenUtc = TodayUtc(), CameraId = camera, Status = status,
            BestSnapshotFile = $"unknown_{Guid.NewGuid():N}.jpg"
        });

    public int Visitor(string name, string status) =>
        Db.SaveVisitor(new Visitor { Name = name, PassId = "VP-" + Guid.NewGuid().ToString("N")[..8], PassCode = Guid.NewGuid().ToString("N"),
            Cnic = "TEST-" + Guid.NewGuid().ToString("N")[..10], Status = status, Purpose = "Meeting" });

    public int Incident(string title, string status = "New", string assignedTo = "") =>
        Db.SaveIncident(new Incident
        {
            IncidentNumber = "INC-TEST-" + Guid.NewGuid().ToString("N")[..6], Title = title, Status = status,
            AssignedTo = assignedTo, CreatedBy = Username
        });

    public int Audit(string username, string action, string target, int minutesAgo = 0) =>
        Db.SaveAuditEntry(new AuditEntry
        {
            TimestampUtc = DateTime.UtcNow.AddMinutes(-minutesAgo), Username = username, Action = action, Target = target,
            Details = "details stay on the audit page"
        });

    /// <summary>A stored face photo of a person: taken by a camera, or uploaded.</summary>
    public int FacePhoto(int personId, bool fromCamera) =>
        Db.SaveFaceTemplateSource(new FaceTemplateSource
        {
            PersonId = personId, SourceKey = "src-" + Guid.NewGuid().ToString("N")[..8], FileSha256 = Guid.NewGuid().ToString("N"),
            Origin = fromCamera ? FaceTemplateOrigins.Camera : FaceTemplateOrigins.Photo, CameraName = fromCamera ? GateA : ""
        });

    public void CameraHealth(string camera, int frameAgeSeconds = 2) =>
        Db.SaveDeviceHealth(new DeviceHealth
        {
            DeviceId = camera, DeviceType = "Camera", IsOnline = true,
            LastSeenUtc = DateTime.UtcNow, LastFrameUtc = DateTime.UtcNow.AddSeconds(-frameAgeSeconds)
        });

    public void WorkerHeartbeat() =>
        Db.SaveDeviceHealth(new DeviceHealth
        {
            DeviceId = SystemHealthDeviceIds.VisionWorker, DeviceType = "Service", IsOnline = true, LastSeenUtc = DateTime.UtcNow
        });

    public Task<string> RenderAsync<TComponent>() where TComponent : IComponent =>
        RenderAsync<TComponent>(null, null);

    /// <summary>
    /// UI-PLAN P3: renders a component with parameters, and, when <paramref name="act"/> is
    /// given, lets the test call the page as a click would (a static render runs no clicks),
    /// then renders it again. Only an interactive page (one with a render mode) can be acted on.
    /// </summary>
    public async Task<string> RenderAsync<TComponent>(IDictionary<string, object?>? parameters, Func<TComponent, Task>? act = null)
        where TComponent : IComponent
    {
        await using var renderer = new PageRenderer(_services, _services.GetRequiredService<ILoggerFactory>());
        return await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var root = renderer.BeginRenderingComponent(typeof(TComponent),
                parameters == null ? ParameterView.Empty : ParameterView.FromDictionary(parameters));
            await root.QuiescenceTask;

            if (act != null)
            {
                TComponent page = renderer.Created.OfType<TComponent>().Single();
                await act(page);
                typeof(ComponentBase)
                    .GetMethod("StateHasChanged", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                    .Invoke(page, null);
            }

            return root.ToHtmlString();
        });
    }

    /// <summary>Calls a page's own method, as its button would.</summary>
    public static async Task CallAsync(object page, string method, params object?[] args)
    {
        object? result = page.GetType()
            .GetMethod(method, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(page, args);
        if (result is Task task)
            await task;
    }

    /// <summary>A page's own field, read the way the page holds it.</summary>
    public static T Field<T>(object page, string name) =>
        (T)page.GetType()
            .GetField(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .GetValue(page)!;

    /// <summary>The next render starts at this address, as if a link had been followed.</summary>
    public void Navigate(string address) => _address.Set(address);

    public void Dispose()
    {
        _services.Dispose();
        if (!_ownsDatabase)
            return;

        Db.Dispose();
        TestTempRoot.TryDelete(_path);
    }

    // ---- source helpers --------------------------------------------------

    /// <summary>The folder that holds CampusGuard.slnx.</summary>
    public static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "CampusGuard.slnx")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
    }

    public static string Source(params string[] parts) => File.ReadAllText(Path.Combine([Root(), .. parts]));

    /// <summary>Class names in a page's markup; <c>@(flag ? "is-x" : "")</c> reads as <c>is-x</c>.</summary>
    public static IEnumerable<string> ClassNames(string page)
    {
        string flat = Regex.Replace(page, @"@\([^()]* \? ""([a-z0-9-]*)"" : """"\)", "$1");
        return Regex.Matches(flat, @"class=""([^""]*)""")
            .SelectMany(m => m.Groups[1].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Distinct();
    }

    public static int Count(string text, string part)
    {
        int count = 0;
        for (int at = text.IndexOf(part, StringComparison.Ordinal); at >= 0;
             at = text.IndexOf(part, at + part.Length, StringComparison.Ordinal))
            count++;
        return count;
    }

    /// <summary>The text of an element with this class, tags removed (the first one found).</summary>
    public static string TextOf(string html, string cssClass)
    {
        var match = Regex.Match(html, @"<(\w+)[^>]*class=""[^""]*\b" + Regex.Escape(cssClass) + @"\b[^""]*""[^>]*>(.*?)</\1>", RegexOptions.Singleline);
        return match.Success ? Regex.Replace(match.Groups[2].Value, "<[^>]+>", " ").Trim() : "";
    }

    // ---- the pieces ------------------------------------------------------

    /// <summary>The banner's snapshot as the test sets it; empty (nothing down, Worker not judged) by default.</summary>
    public sealed class BannerSource : IHealthBannerSource
    {
        public HealthBannerSnapshot Current { get; private set; } = HealthBannerSnapshot.Empty;

#pragma warning disable CS0067 // a static render never waits for the next check
        public event Action? Changed;
#pragma warning restore CS0067

        /// <summary>The banner saw the Vision Worker's heartbeat just now (it reports; nothing is down).</summary>
        public void WorkerReporting() =>
            Current = Current with { Worker = new WorkerHealthAssessment(false, false, false, null, DateTime.UtcNow) };

        public void CameraOffline(string camera, int minutesAgo) =>
            Current = new HealthBannerSnapshot(DateTime.UtcNow, WorkerHealthAssessment.NoHeartbeat,
            [
                .. Current.Items,
                new HealthBannerItem(HealthBannerSeverity.Critical, HealthEpisodeKind.CameraOffline, camera,
                    $"Camera {camera} offline", "", DateTime.UtcNow.AddMinutes(-minutesAgo))
            ]);
    }

    /// <summary>
    /// The pages' read requests, answered by the real handlers. The role check
    /// of an authorized request is the real rule too. A command here is a
    /// test's mistake.
    /// </summary>
    public sealed class PageMediator(IFaceDatabase db, UserScope scope, string role) : IMediator
    {
        /// <summary>Every request the page sent, by type name.</summary>
        public List<string> Sent { get; } = [];

        /// <summary>When set, a request of this type fails (a database that went away).</summary>
        public Type? Fail { get; set; }

        /// <summary>
        /// UI-PLAN P3: a command a test answers itself (a stub: no files, no face models);
        /// each such request is kept in <see cref="Answered"/>. Any other command is still a mistake.
        /// </summary>
        public Dictionary<Type, Func<object, object>> Answers { get; } = [];

        public List<object> Answered { get; } = [];

        public async Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
        {
            Sent.Add(request.GetType().Name);
            if (request.GetType() == Fail)
                throw new InvalidOperationException("The database is not available.");

            if (Answers.TryGetValue(request.GetType(), out var answer))
            {
                Answered.Add(request);
                return (TResponse)answer(request);
            }

            return request switch
            {
                GetUserScopeQuery => (TResponse)(object)scope,
                GetLiveBoardQuery query => (TResponse)(object)await new GetLiveBoardQueryHandler(db).Handle(query, cancellationToken),
                GetServiceHealthQuery query => (TResponse)(object)await new GetServiceHealthQueryHandler(db).Handle(query, cancellationToken),
                GetPeopleWithoutCameraPhotoQuery query => (TResponse)(object)await new GetPeopleWithoutCameraPhotoQueryHandler(db).Handle(query, cancellationToken),
                GetRecentAlertsQuery query => (TResponse)(object)await new GetRecentAlertsQueryHandler(db).Handle(query, cancellationToken),
                GetUnknownReviewQueueQuery query => (TResponse)(object)await new GetUnknownReviewQueueQueryHandler(db).Handle(query, cancellationToken),
                GetVisitorsQuery query => (TResponse)(object)await new GetVisitorsQueryHandler(db).Handle(query, cancellationToken),
                GetActivityFeedQuery query => (TResponse)(object)await new GetActivityFeedQueryHandler(db).Handle(query, cancellationToken),
                GetIncidentsQuery query => (TResponse)(object)await new GetIncidentsQueryHandler(db).Handle(query, cancellationToken),
                // UI P1: the Cameras page (Admin only, like the page).
                GetCamerasQuery query => (TResponse)(object)await new GetCamerasQueryHandler(db).Handle(query, cancellationToken),
                GetCameraHealthQuery query => (TResponse)(object)(await new GetCameraHealthQueryHandler(db).Handle(query, cancellationToken))!,
                GetCameraInvestigationQuery query => (TResponse)(object)await new GetCameraInvestigationQueryHandler(db).Handle(query, cancellationToken),
                GetRestrictedAreasQuery query => (TResponse)(object)await new GetRestrictedAreasQueryHandler(db).Handle(query, cancellationToken),
                // UI-PLAN P2: the People list, its counts and the chosen person's sightings.
                GetPersonsPageQuery query => (TResponse)(object)await new GetPersonsPageQueryHandler(db).Handle(query, cancellationToken),
                GetPersonCountsQuery query => (TResponse)(object)await new GetPersonCountsQueryHandler(db).Handle(query, cancellationToken),
                GetPersonActivityQuery query => (TResponse)(object)await new GetPersonActivityQueryHandler(db).Handle(query, cancellationToken),
                // UI-PLAN P3: Records to fix (and the header's count), and the person's face photos.
                GetPersonDuplicatesQuery query => (TResponse)(object)await new GetPersonDuplicatesQueryHandler(db).Handle(query, cancellationToken),
                GetPersonFaceTemplatesQuery query => (TResponse)(object)await new GetPersonFaceTemplatesQueryHandler(db).Handle(query, cancellationToken),
                GetAuditEntriesQuery query => AccessControl.IsAdmin(role)
                    ? (TResponse)(object)await new GetAuditEntriesQueryHandler(db).Handle(query, cancellationToken)
                    : throw new AccessDeniedException("GetAuditEntriesQuery", "role"),
                _ => throw new InvalidOperationException("Unexpected request in a render test: " + request.GetType().Name)
            };
        }
    }

    /// <summary>
    /// The page is an interactive page; here it is rendered once, to HTML. The
    /// stock HtmlRenderer refuses a page with a render mode.
    /// </summary>
    private sealed class PageRenderer(IServiceProvider services, ILoggerFactory loggers) : StaticHtmlRenderer(services, loggers)
    {
        /// <summary>The interactive pages this render made (a test may act on one).</summary>
        public List<IComponent> Created { get; } = [];

        protected override IComponent ResolveComponentForRenderMode(
            Type componentType, int? parentComponentId, IComponentActivator componentActivator, IComponentRenderMode renderMode)
        {
            IComponent component = componentActivator.CreateInstance(componentType);
            Created.Add(component);
            return component;
        }
    }

    private sealed class PageActor(string username, string role) : ICurrentActor
    {
        public Task<CurrentActor> GetAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new CurrentActor(username, role));
    }

    private sealed class SignedOutState : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync() =>
            Task.FromResult(new AuthenticationState(new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity())));
    }

    private sealed class PageAddress : NavigationManager
    {
        public PageAddress(string address) => Initialize("http://localhost/", address);

        /// <summary>The address the next render starts at (a link a test follows).</summary>
        public void Set(string address) => Uri = ToAbsoluteUri(address).ToString();

        /// <summary>Where the page last asked to go, if it did.</summary>
        public string? AskedFor { get; private set; }

        // A render test stays where it is; what the page asked for is kept for the test.
        protected override void NavigateToCore(string uri, NavigationOptions options) => AskedFor = uri;
    }

    /// <summary>A render test never looks for cameras on a network.</summary>
    private sealed class NoOnvif : IOnvifService
    {
        public Task<List<OnvifDevice>> DiscoverDevicesAsync(int timeoutMs) => Task.FromResult(new List<OnvifDevice>());

        public Task<OnvifDevice> GetDeviceDetailsAsync(string serviceUrl, string username, string password) =>
            throw new InvalidOperationException("No network in a render test.");

        public Task<List<OnvifProfile>> GetProfilesAsync(string serviceUrl, string username, string password) =>
            Task.FromResult(new List<OnvifProfile>());

        public Task<string> GetStreamUriAsync(string serviceUrl, string profileToken, string username, string password) =>
            Task.FromResult("");
    }

    /// <summary>The People page's enrolment form is never sent in a render test.</summary>
    private sealed class NoScreening : IEnrollmentScreeningService
    {
        public EnrollmentScreeningResult Screen(IReadOnlyList<UploadedPhoto> photos, int? excludePersonId) =>
            throw new InvalidOperationException("No face screening in a render test.");
    }

    /// <summary>Static rendering never calls into the browser.</summary>
    private sealed class NoScript : IJSRuntime
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) =>
            throw new InvalidOperationException("No browser in a render test.");

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) =>
            throw new InvalidOperationException("No browser in a render test.");
    }
}
