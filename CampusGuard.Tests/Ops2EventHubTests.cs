using System.Collections.Concurrent;
using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Threading.Channels;
using CampusGuard.Core.Application.AccessLogs.Queries;
using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Application.Users;
using CampusGuard.Core.Application.Vehicles.Queries;
using CampusGuard.Web.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace CampusGuard.Tests;

/// <summary>
/// OPS-2 commit 4 (D17): /eventHub is publisher-only (the Worker, by the key in the
/// X-CampusGuard-EventKey header) and the dashboard pages read the in-process,
/// scope-filtered LiveEventFeed instead of connecting to the hub.
/// </summary>
public sealed class Ops2EventHubTests
{
    private static readonly UserScope GateAOrPerson7 = new(false, new[] { "Gate A" }, new[] { 7 }, "operator");

    // ---- LiveEventFeed -----------------------------------------------------

    [Fact]
    public async Task Feed_DeliversInScopeAccessEvents_AndNeverInvokesTheHandlerForOthers()
    {
        var feed = NewFeed();
        var sink = new Sink<AccessLogDto>();
        using var subscription = feed.SubscribeAccessEvents("test", _ => Task.FromResult<UserScope?>(GateAOrPerson7), sink.Handle);

        feed.PublishAccessEvent(Access(1, "Gate B"));            // neither camera nor person
        feed.PublishAccessEvent(Access(2, "Gate B", person: 7)); // the person half of the union
        feed.PublishAccessEvent(Access(3, "Gate A"));            // the camera half

        Assert.Equal(2, (await sink.NextAsync()).Id);
        Assert.Equal(3, (await sink.NextAsync()).Id);
        await Task.Delay(100);
        Assert.True(sink.IsEmpty);
        Assert.Equal(2, sink.Count);
    }

    [Fact]
    public async Task Feed_PlateEvents_FollowTheCameraOnly()
    {
        var feed = NewFeed();
        var sink = new Sink<PlateEventDto>();
        using var subscription = feed.SubscribePlateEvents("test", _ => Task.FromResult<UserScope?>(GateAOrPerson7), sink.Handle);

        feed.PublishPlateEvent(Plate(1, "Gate B"));
        feed.PublishPlateEvent(Plate(2, "Gate A"));

        Assert.Equal(2, (await sink.NextAsync()).Id);
        Assert.Equal(1, sink.Count);
    }

    [Fact]
    public async Task Feed_ReadsTheScopeForEveryEvent_SoAChangeAppliesAtTheNextEvent()
    {
        var feed = NewFeed();
        var sink = new Sink<AccessLogDto>();
        UserScope current = new(false, new[] { "Gate A" }, Array.Empty<int>());
        int reads = 0;
        using var subscription = feed.SubscribeAccessEvents("test", _ =>
        {
            Interlocked.Increment(ref reads);
            return Task.FromResult<UserScope?>(Volatile.Read(ref current));
        }, sink.Handle);

        feed.PublishAccessEvent(Access(1, "Gate A"));
        Assert.Equal(1, (await sink.NextAsync()).Id);

        // The account's cameras changed in the database: Gate A is gone, Gate B is new.
        Volatile.Write(ref current, new UserScope(false, new[] { "Gate B" }, Array.Empty<int>()));
        feed.PublishAccessEvent(Access(2, "Gate A"));
        feed.PublishAccessEvent(Access(3, "Gate B"));

        Assert.Equal(3, (await sink.NextAsync()).Id);
        Assert.Equal(3, Volatile.Read(ref reads));
    }

    [Fact]
    public async Task Feed_NullFailingOrEmptyScope_DeliversNothing_AndAdminIsUnscoped()
    {
        var feed = NewFeed();
        var sink = new Sink<AccessLogDto>();
        int call = 0;
        using var subscription = feed.SubscribeAccessEvents("test", _ => Interlocked.Increment(ref call) switch
        {
            1 => Task.FromResult<UserScope?>(null),                           // account no longer backed
            2 => throw new InvalidOperationException("database unavailable"),  // unreadable scope
            3 => Task.FromResult<UserScope?>(UserScope.Empty),                // nothing assigned
            _ => Task.FromResult<UserScope?>(UserScope.Unscoped)              // Admin
        }, sink.Handle);

        for (int id = 1; id <= 4; id++)
            feed.PublishAccessEvent(Access(id, "Gate A", person: 7));

        Assert.Equal(4, (await sink.NextAsync()).Id);
        Assert.Equal(1, sink.Count);
    }

    [Fact]
    public async Task Feed_AThrowingOrSlowSubscriber_DoesNotAffectOthersOrThePublisher()
    {
        var feed = NewFeed();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int thrown = 0;
        var sink = new Sink<AccessLogDto>();
        Func<CancellationToken, Task<UserScope?>> admin = _ => Task.FromResult<UserScope?>(UserScope.Unscoped);
        using var throwing = feed.SubscribeAccessEvents("throwing", admin, _ =>
        {
            Interlocked.Increment(ref thrown);
            throw new InvalidOperationException("page failed");
        });
        using var slow = feed.SubscribeAccessEvents("slow", admin, _ => release.Task);
        using var healthy = feed.SubscribeAccessEvents("healthy", admin, sink.Handle);
        try
        {
            var publish = System.Diagnostics.Stopwatch.StartNew();
            for (int id = 1; id <= 3; id++)
                feed.PublishAccessEvent(Access(id, "Gate A"));
            Assert.True(publish.Elapsed < TimeSpan.FromSeconds(1), "Publishing waited for a subscriber.");

            for (int id = 1; id <= 3; id++)
                Assert.Equal(id, (await sink.NextAsync()).Id);
            await WaitUntilAsync(() => Volatile.Read(ref thrown) == 3, "the throwing handler kept receiving events");
        }
        finally
        {
            release.TrySetResult();
        }
    }

    [Fact]
    public async Task Feed_QueueIsBounded_TheOldestEventsAreDropped()
    {
        var feed = NewFeed();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var received = new ConcurrentQueue<int>();
        using var subscription = feed.SubscribeAccessEvents("slow", _ => Task.FromResult<UserScope?>(UserScope.Unscoped), async log =>
        {
            received.Enqueue(log.Id);
            if (log.Id == 1)
            {
                entered.TrySetResult();
                await release.Task;
            }
        });

        feed.PublishAccessEvent(Access(1, "Gate A"));
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        int extra = LiveEventFeed.SubscriberQueueCapacity + 10;
        for (int id = 2; id <= extra + 1; id++)
            feed.PublishAccessEvent(Access(id, "Gate A"));
        release.TrySetResult();

        await WaitUntilAsync(() => received.Count == LiveEventFeed.SubscriberQueueCapacity + 1, "the queued events were delivered");
        int[] ids = received.ToArray();
        Assert.Equal(1, ids[0]);
        Assert.Equal(extra + 2 - LiveEventFeed.SubscriberQueueCapacity, ids[1]); // the 10 oldest were dropped
        Assert.Equal(extra + 1, ids[^1]);
    }

    [Fact]
    public async Task Feed_Dispose_StopsDelivery()
    {
        var feed = NewFeed();
        var gone = new Sink<AccessLogDto>();
        var kept = new Sink<AccessLogDto>();
        Func<CancellationToken, Task<UserScope?>> admin = _ => Task.FromResult<UserScope?>(UserScope.Unscoped);
        var subscription = feed.SubscribeAccessEvents("gone", admin, gone.Handle);
        using var other = feed.SubscribeAccessEvents("kept", admin, kept.Handle);
        Assert.Equal(2, feed.SubscriberCount);

        subscription.Dispose();
        subscription.Dispose();
        feed.PublishAccessEvent(Access(1, "Gate A"));

        Assert.Equal(1, (await kept.NextAsync()).Id);
        await Task.Delay(100);
        Assert.Equal(1, feed.SubscriberCount);
        Assert.Equal(0, gone.Count);
    }

    [Fact]
    public async Task Feed_ScopeProvider_RunsWithoutTheSubscribersOrPublishersAmbientContext()
    {
        var feed = NewFeed();
        var marker = new AsyncLocal<string?>();
        var seen = new ConcurrentQueue<string?>();
        var sink = new Sink<AccessLogDto>();

        marker.Value = "subscriber circuit";
        using var subscription = feed.SubscribeAccessEvents("test", _ =>
        {
            seen.Enqueue(marker.Value);
            return Task.FromResult<UserScope?>(UserScope.Unscoped);
        }, sink.Handle);

        marker.Value = "publisher request";
        feed.PublishAccessEvent(Access(1, "Gate A"));

        await sink.NextAsync();
        Assert.Equal(new string?[] { null }, seen.ToArray());
    }

    [Fact]
    public void Feed_PublisherState_FollowsTheWorkerConnections()
    {
        var feed = NewFeed();
        int raised = 0;
        feed.PublisherStateChanged += () => throw new InvalidOperationException("a page failed");
        feed.PublisherStateChanged += () => raised++;

        Assert.False(feed.IsPublisherConnected);
        feed.PublisherConnected("a");
        feed.PublisherConnected("b");
        Assert.True(feed.IsPublisherConnected);
        Assert.Equal(1, raised);

        feed.PublisherDisconnected("a");
        Assert.True(feed.IsPublisherConnected);
        feed.PublisherDisconnected("unknown");
        feed.PublisherDisconnected("b");
        Assert.False(feed.IsPublisherConnected);
        Assert.Equal(2, raised);
    }

    // ---- The circuit's per-event scope ---------------------------------------

    [Fact]
    public async Task ReadLiveScope_ReadsTheDatabaseForEveryEvent_AndFailsClosed()
    {
        var actor = new FakeActor();
        var mediator = new FakeMediator(GateAOrPerson7);
        using var service = new CurrentUserScopeService(new AnonymousState(), mediator, actor);

        actor.Current = CurrentActor.Anonymous;
        Assert.Null(await service.ReadLiveScopeAsync(CancellationToken.None));

        actor.Current = new CurrentActor("operator", string.Empty); // the session no longer matches the database
        Assert.Null(await service.ReadLiveScopeAsync(CancellationToken.None));

        actor.Current = new CurrentActor("operator", AccessControl.Operator, PasswordChangePending: true);
        Assert.Null(await service.ReadLiveScopeAsync(CancellationToken.None));
        Assert.Empty(mediator.Usernames);

        actor.Current = new CurrentActor("operator", AccessControl.Operator);
        Assert.Same(GateAOrPerson7, await service.ReadLiveScopeAsync(CancellationToken.None));
        Assert.Same(GateAOrPerson7, await service.ReadLiveScopeAsync(CancellationToken.None));
        Assert.Equal(new[] { "operator", "operator" }, mediator.Usernames); // never cached
    }

    // ---- The hub over real Kestrel ------------------------------------------

    [Fact]
    public async Task Hub_RejectsEveryoneButTheKeyedPublisher_WithAPlain401()
    {
        await using var host = await EventHubHost.StartAsync();
        using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
        string negotiate = host.BaseUrl + "/eventHub/negotiate?negotiateVersion=1";

        async Task<HttpResponseMessage> Negotiate(string url, Action<HttpRequestMessage>? prepare = null)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, url);
            prepare?.Invoke(request);
            return await client.SendAsync(request);
        }

        // Anonymous: 401 itself, not a redirect to /login and not the /not-found page.
        var anonymous = await Negotiate(negotiate);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Null(anonymous.Headers.Location);
        Assert.Equal(string.Empty, await anonymous.Content.ReadAsStringAsync());

        var wrongKey = await Negotiate(negotiate, r => r.Headers.Add(EventPublisher.HeaderName, "not-the-key"));
        Assert.Equal(HttpStatusCode.Unauthorized, wrongKey.StatusCode);

        var twoKeys = await Negotiate(negotiate, r => r.Headers.Add(EventPublisher.HeaderName, new[] { host.Key, host.Key }));
        Assert.Equal(HttpStatusCode.Unauthorized, twoKeys.StatusCode);

        var queryKey = await Negotiate(negotiate + "&eventKey=" + Uri.EscapeDataString(host.Key));
        Assert.Equal(HttpStatusCode.Unauthorized, queryKey.StatusCode);

        // A signed-in dashboard session is not a publisher either.
        var signIn = await client.PostAsync(host.BaseUrl + "/test-sign-in", null);
        string cookie = Assert.Single(signIn.Headers.GetValues("Set-Cookie")).Split(';')[0];
        var signedIn = await Negotiate(negotiate, r => r.Headers.Add("Cookie", cookie));
        Assert.Equal(HttpStatusCode.Unauthorized, signedIn.StatusCode);
        var cookieCheck = await client.SendAsync(new HttpRequestMessage(HttpMethod.Get, host.BaseUrl + "/signed-in") { Headers = { { "Cookie", cookie } } });
        Assert.Equal(HttpStatusCode.OK, cookieCheck.StatusCode); // the cookie itself is valid

        // The WebSocket/long-polling endpoint itself, without negotiate.
        var direct = await client.GetAsync(host.BaseUrl + "/eventHub?id=unknown");
        Assert.Equal(HttpStatusCode.Unauthorized, direct.StatusCode);

        var publisher = await Negotiate(negotiate, r => r.Headers.Add(EventPublisher.HeaderName, host.Key));
        Assert.Equal(HttpStatusCode.OK, publisher.StatusCode);
        Assert.Contains("connectionToken", await publisher.Content.ReadAsStringAsync());

        // Rejections are logged with the address; the key never appears in a log line.
        Assert.Contains(host.Logs, l => l.Contains("EventHub request rejected", StringComparison.Ordinal) && l.Contains("127.0.0.1", StringComparison.Ordinal));
        Assert.DoesNotContain(host.Logs, l => l.Contains(host.Key, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Hub_PublishesIntoTheScopedFeed_AndSendsNothingBack()
    {
        await using var host = await EventHubHost.StartAsync();
        var inScope = new Sink<AccessLogDto>();
        var outOfScope = new Sink<AccessLogDto>();
        var plates = new Sink<PlateEventDto>();
        using var a = host.Feed.SubscribeAccessEvents("gate-a", _ => Task.FromResult<UserScope?>(GateAOrPerson7), inScope.Handle);
        using var z = host.Feed.SubscribeAccessEvents("gate-z", _ => Task.FromResult<UserScope?>(new UserScope(false, new[] { "Gate Z" }, Array.Empty<int>())), outOfScope.Handle);
        using var p = host.Feed.SubscribePlateEvents("plates", _ => Task.FromResult<UserScope?>(GateAOrPerson7), plates.Handle);

        await using var worker = new HubConnectionBuilder()
            .WithUrl(host.BaseUrl + "/eventHub", o => o.Headers.Add(EventPublisher.HeaderName, host.Key))
            .Build();
        int echoes = 0;
        worker.On<AccessLogDto>("ReceiveAccessEvent", _ => Interlocked.Increment(ref echoes));
        worker.On<PlateEventDto>("ReceivePlateEvent", _ => Interlocked.Increment(ref echoes));
        await worker.StartAsync();
        await WaitUntilAsync(() => host.Feed.IsPublisherConnected, "the Worker connection was registered");

        await worker.InvokeAsync("SendAccessEvent", Access(41, "Gate A"));
        await worker.InvokeAsync("SendAccessEvent", Access(42, "Gate Z"));
        await worker.InvokeAsync("SendAccessEvent", Access(43, "Gate Z", person: 7));
        await worker.InvokeAsync("SendPlateEvent", Plate(51, "Gate A"));

        Assert.Equal(41, (await inScope.NextAsync()).Id);
        Assert.Equal(43, (await inScope.NextAsync()).Id);
        Assert.Equal(42, (await outOfScope.NextAsync()).Id);
        Assert.Equal(43, (await outOfScope.NextAsync()).Id);
        Assert.Equal(51, (await plates.NextAsync()).Id);
        await Task.Delay(300);
        Assert.Equal(0, Volatile.Read(ref echoes));
        Assert.Equal(2, inScope.Count);

        // Without the key the client cannot even start.
        await using var stranger = new HubConnectionBuilder().WithUrl(host.BaseUrl + "/eventHub").Build();
        var refused = await Assert.ThrowsAsync<HttpRequestException>(() => stranger.StartAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);

        await worker.StopAsync();
        await WaitUntilAsync(() => !host.Feed.IsPublisherConnected, "the Worker disconnection was registered");
    }

    // ---- Contracts on the sources --------------------------------------------

    [Fact]
    public void Pages_NeverConnectToTheHub_AndTheHubNeverSendsToClients()
    {
        string root = RepoRoot();
        string web = Path.Combine(root, "CampusGuard.Web");
        string[] banned = { "HubConnectionBuilder", "HubConnection", "SignalR.Client", "EventHubKeyProvider", "/eventHub", "X-CampusGuard-EventKey" };
        var offenders = Directory.EnumerateFiles(Path.Combine(web, "Components"), "*.*", SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".razor", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            .SelectMany(f => banned.Where(b => File.ReadAllText(f).Contains(b, StringComparison.Ordinal)).Select(b => $"{Path.GetFileName(f)}: {b}"))
            .ToList();
        Assert.Empty(offenders);

        // Only the publisher side reads the hub key.
        var keyReaders = Directory.EnumerateFiles(web, "*.*", SearchOption.AllDirectories)
            .Where(f => !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar) &&
                        !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar))
            .Where(f => f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".razor", StringComparison.OrdinalIgnoreCase))
            .Where(f => File.ReadAllText(f).Contains("EventHubKeyProvider", StringComparison.Ordinal))
            .Select(Path.GetFileName)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(new[] { "EventHubKeyProvider.cs", "EventPublisherAuthentication.cs", "Program.cs" }, keyReaders);

        string csproj = File.ReadAllText(Path.Combine(web, "CampusGuard.Web.csproj"));
        Assert.DoesNotContain("SignalR.Client", csproj, StringComparison.Ordinal);

        string hub = File.ReadAllText(Path.Combine(web, "Services", "EventHub.cs"));
        Assert.DoesNotContain("Clients.", hub, StringComparison.Ordinal);
        Assert.Contains("[Authorize(Policy = EventPublisher.Policy)]", hub, StringComparison.Ordinal);

        string scheme = File.ReadAllText(Path.Combine(web, "Services", "EventPublisherAuthentication.cs"));
        Assert.DoesNotContain("Request.Query", scheme, StringComparison.Ordinal);

        string program = File.ReadAllText(Path.Combine(web, "Program.cs"));
        Assert.Contains("app.MapEventPublisherHub();", program, StringComparison.Ordinal);
        Assert.DoesNotContain("MapHub<", program, StringComparison.Ordinal);
    }

    [Fact]
    public async Task HubEndpoints_RequireThePublisherPolicy()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "EventHubTests" });
        builder.Configuration.Sources.Clear();
        builder.Logging.ClearProviders();
        builder.Services.AddSignalR();
        builder.Services.AddAuthorization(o => o.AddEventPublisherPolicy());
        await using var app = builder.Build();
        app.MapEventPublisherHub();

        var hubEndpoints = ((IEndpointRouteBuilder)app).DataSources.SelectMany(s => s.Endpoints)
            .Where(e => e.DisplayName?.Contains("/eventHub", StringComparison.Ordinal) == true)
            .ToList();
        Assert.NotEmpty(hubEndpoints);
        Assert.All(hubEndpoints, e =>
        {
            var policies = e.Metadata.GetOrderedMetadata<Microsoft.AspNetCore.Authorization.IAuthorizeData>().Select(d => d.Policy).ToList();
            Assert.Contains(EventPublisher.Policy, policies);
            Assert.Null(e.Metadata.GetMetadata<Microsoft.AspNetCore.Authorization.IAllowAnonymous>());
        });
    }

    // ---- Helpers ---------------------------------------------------------------

    private static LiveEventFeed NewFeed() => new(NullLogger<LiveEventFeed>.Instance);

    private static AccessLogDto Access(int id, string camera, int? person = null) =>
        new(id, DateTime.Now, "Person " + id, "Staff", "R-" + id, camera, 0.9, true, "Entry", false, null,
            "Granted", "Staff", null, PersonId: person);

    private static PlateEventDto Plate(int id, string camera) =>
        new(id, DateTime.Now, "TST" + id, camera, 0.9, "Unknown", "Observed", null);

    private static async Task WaitUntilAsync(Func<bool> condition, string what)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "Timed out waiting until " + what + ".");
            await Task.Delay(20);
        }
    }

    private static string RepoRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null && !File.Exists(Path.Combine(current.FullName, "CampusGuard.slnx")))
            current = current.Parent;
        Assert.NotNull(current);
        return current!.FullName;
    }

    private sealed class Sink<T>
    {
        private readonly Channel<T> _items = Channel.CreateUnbounded<T>();
        private int _count;

        public int Count => Volatile.Read(ref _count);

        public bool IsEmpty => !_items.Reader.TryPeek(out _);

        public Task Handle(T item)
        {
            Interlocked.Increment(ref _count);
            _items.Writer.TryWrite(item);
            return Task.CompletedTask;
        }

        public async Task<T> NextAsync()
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            return await _items.Reader.ReadAsync(timeout.Token);
        }
    }

    private sealed class FakeActor : ICurrentActor
    {
        public CurrentActor Current { get; set; } = CurrentActor.Anonymous;

        public Task<CurrentActor> GetAsync(CancellationToken cancellationToken = default) => Task.FromResult(Current);
    }

    private sealed class FakeMediator : IMediator
    {
        private readonly UserScope _scope;

        public FakeMediator(UserScope scope) => _scope = scope;

        public List<string> Usernames { get; } = new();

        public Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
        {
            var query = Assert.IsType<GetUserScopeQuery>(request);
            Usernames.Add(query.Username);
            return Task.FromResult((TResponse)(object)_scope);
        }
    }

    private sealed class AnonymousState : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync() =>
            Task.FromResult(new AuthenticationState(new ClaimsPrincipal(new ClaimsIdentity())));
    }

    /// <summary>
    /// The Web's hub wiring on real Kestrel (127.0.0.1, a free port): the cookie scheme
    /// as the default, the status-code pages that re-execute a signed-in /not-found page,
    /// the password-change gate, and the same publisher scheme, policy and hub mapping
    /// as Program.cs. The key is random per run and never leaves the process.
    /// </summary>
    private sealed class EventHubHost : IAsyncDisposable
    {
        private readonly WebApplication _app;

        private EventHubHost(WebApplication app, string key, ConcurrentQueue<string> logs)
        {
            _app = app;
            Key = key;
            Logs = logs;
            Feed = app.Services.GetRequiredService<LiveEventFeed>();
            BaseUrl = app.Urls.Single().TrimEnd('/');
        }

        public string BaseUrl { get; }

        public string Key { get; }

        public LiveEventFeed Feed { get; }

        public ConcurrentQueue<string> Logs { get; }

        public static async Task<EventHubHost> StartAsync()
        {
            string key = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            var logs = new ConcurrentQueue<string>();

            var builder = WebApplication.CreateBuilder(new WebApplicationOptions
            {
                ContentRootPath = AppContext.BaseDirectory,
                EnvironmentName = "EventHubTests"
            });
            builder.Configuration.Sources.Clear();
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { [EventHubKeyProvider.KeySetting] = key });
            builder.Logging.ClearProviders();
            builder.Logging.AddProvider(new CapturingLoggerProvider(logs));
            // As the shipped appsettings.json: framework request lines (which would show a
            // key a client put in a URL) stay below the log level; CampusGuard's own lines do not.
            builder.Logging.SetMinimumLevel(LogLevel.Information);
            builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
            builder.WebHost.UseUrls("http://127.0.0.1:0");

            // In-memory keys only: nothing is written under the user profile.
            builder.Services.AddSingleton<IDataProtectionProvider>(new EphemeralDataProtectionProvider());
            builder.Services.AddSignalR();
            builder.Services.AddSingleton<EventHubKeyProvider>();
            builder.Services.AddSingleton<LiveEventFeed>();
            builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
                .AddCookie(o => o.LoginPath = "/login")
                .AddEventPublisher();
            builder.Services.AddAuthorization(o => o.AddEventPublisherPolicy());

            var app = builder.Build();
            app.UseStatusCodePagesWithReExecute("/not-found");
            app.UseAuthentication();
            app.UseAuthorization();
            app.UsePasswordChangeGate();

            app.MapGet("/not-found", () => "the signed-in not-found page").RequireAuthorization();
            app.MapGet("/signed-in", () => "ok").RequireAuthorization();
            app.MapPost("/test-sign-in", (HttpContext context) => context.SignInAsync(
                CookieAuthenticationDefaults.AuthenticationScheme,
                new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.Name, "admin"), new Claim(ClaimTypes.Role, "Admin") },
                    CookieAuthenticationDefaults.AuthenticationScheme))));
            app.MapEventPublisherHub();

            await app.StartAsync();
            return new EventHubHost(app, key, logs);
        }

        public async ValueTask DisposeAsync()
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
        }
    }

    private sealed class CapturingLoggerProvider : ILoggerProvider
    {
        private readonly ConcurrentQueue<string> _lines;

        public CapturingLoggerProvider(ConcurrentQueue<string> lines) => _lines = lines;

        public ILogger CreateLogger(string categoryName) => new Logger(categoryName, _lines);

        public void Dispose()
        {
        }

        private sealed class Logger : ILogger
        {
            private readonly string _category;
            private readonly ConcurrentQueue<string> _lines;

            public Logger(string category, ConcurrentQueue<string> lines)
            {
                _category = category;
                _lines = lines;
            }

            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                _lines.Enqueue(_category + ": " + formatter(state, exception) + (exception is null ? string.Empty : " " + exception.Message));
        }
    }
}
