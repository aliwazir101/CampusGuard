using System.Threading.Channels;
using CampusGuard.Core.Application.AccessLogs.Queries;
using CampusGuard.Core.Application.Users;
using CampusGuard.Core.Application.Vehicles.Queries;

namespace CampusGuard.Web.Services;

/// <summary>
/// OPS-2 D17: the dashboard's live events, in process. The Worker publishes through
/// /eventHub (publisher-only, <see cref="EventPublisher"/>); the hub hands each event
/// to this singleton, and the pages subscribe here instead of connecting to the hub.
///
/// Scope is enforced HERE, on the server: before every delivery the feed asks the
/// subscriber's scope provider for the circuit's CURRENT database scope and calls the
/// handler only when that scope allows the event (access events by camera OR person,
/// plate events by camera). A null scope, or a scope provider that throws, delivers
/// nothing; Admin is unscoped. A scope change therefore applies at the next event.
///
/// Every subscription has its own bounded queue and reader, so a slow or throwing
/// page never delays the publisher or another page; when a queue is full the oldest
/// events are dropped (the page's polling loop catches up).
/// </summary>
public sealed class LiveEventFeed
{
    public const int SubscriberQueueCapacity = 200;

    private readonly ILogger<LiveEventFeed> _logger;
    private readonly object _sync = new();
    private readonly HashSet<string> _publishers = new(StringComparer.Ordinal);
    private Subscription<AccessLogDto>[] _accessSubscribers = Array.Empty<Subscription<AccessLogDto>>();
    private Subscription<PlateEventDto>[] _plateSubscribers = Array.Empty<Subscription<PlateEventDto>>();

    public LiveEventFeed(ILogger<LiveEventFeed> logger)
    {
        _logger = logger;
    }

    /// <summary>Raised when the first publisher connects or the last one leaves.</summary>
    public event Action? PublisherStateChanged;

    /// <summary>True while at least one Worker connection is publishing.</summary>
    public bool IsPublisherConnected
    {
        get { lock (_sync) return _publishers.Count > 0; }
    }

    public int SubscriberCount
    {
        get { lock (_sync) return _accessSubscribers.Length + _plateSubscribers.Length; }
    }

    public void PublisherConnected(string connectionId)
    {
        bool changed;
        lock (_sync)
            changed = _publishers.Add(connectionId) && _publishers.Count == 1;
        if (changed)
            RaisePublisherStateChanged();
    }

    public void PublisherDisconnected(string connectionId)
    {
        bool changed;
        lock (_sync)
            changed = _publishers.Remove(connectionId) && _publishers.Count == 0;
        if (changed)
            RaisePublisherStateChanged();
    }

    public void PublishAccessEvent(AccessLogDto? log)
    {
        if (log is null)
            return;
        foreach (var subscriber in Volatile.Read(ref _accessSubscribers))
            subscriber.Offer(log);
    }

    public void PublishPlateEvent(PlateEventDto? plateEvent)
    {
        if (plateEvent is null)
            return;
        foreach (var subscriber in Volatile.Read(ref _plateSubscribers))
            subscriber.Offer(plateEvent);
    }

    /// <summary>
    /// Face and access events the subscriber's scope allows (camera OR person).
    /// Dispose the result to stop delivery.
    /// </summary>
    public IDisposable SubscribeAccessEvents(
        string subscriber,
        Func<CancellationToken, Task<UserScope?>> scope,
        Func<AccessLogDto, Task> handler)
    {
        var subscription = new Subscription<AccessLogDto>(
            this, subscriber, scope, handler,
            static (s, log) => s.AllowsAccessEvent(log.CameraId, log.PersonId));
        lock (_sync)
            _accessSubscribers = _accessSubscribers.Append(subscription).ToArray();
        subscription.Start();
        return subscription;
    }

    /// <summary>Plate events the subscriber's scope allows (by camera only).</summary>
    public IDisposable SubscribePlateEvents(
        string subscriber,
        Func<CancellationToken, Task<UserScope?>> scope,
        Func<PlateEventDto, Task> handler)
    {
        var subscription = new Subscription<PlateEventDto>(
            this, subscriber, scope, handler,
            static (s, plate) => s.AllowsPlateEvent(plate.CameraId));
        lock (_sync)
            _plateSubscribers = _plateSubscribers.Append(subscription).ToArray();
        subscription.Start();
        return subscription;
    }

    private void Remove(object subscription)
    {
        lock (_sync)
        {
            _accessSubscribers = _accessSubscribers.Where(s => !ReferenceEquals(s, subscription)).ToArray();
            _plateSubscribers = _plateSubscribers.Where(s => !ReferenceEquals(s, subscription)).ToArray();
        }
    }

    private void RaisePublisherStateChanged()
    {
        if (PublisherStateChanged is not { } handlers)
            return;
        foreach (Action handler in handlers.GetInvocationList().Cast<Action>())
        {
            try { handler(); }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "A live feed publisher-state handler failed.");
            }
        }
    }

    private sealed class Subscription<T> : IDisposable where T : class
    {
        private readonly LiveEventFeed _feed;
        private readonly string _name;
        private readonly Func<CancellationToken, Task<UserScope?>> _scope;
        private readonly Func<T, Task> _handler;
        private readonly Func<UserScope, T, bool> _allows;
        private readonly Channel<T> _queue;
        private readonly CancellationTokenSource _stop = new();
        private int _dropLogged;
        private int _disposed;

        public Subscription(
            LiveEventFeed feed,
            string name,
            Func<CancellationToken, Task<UserScope?>> scope,
            Func<T, Task> handler,
            Func<UserScope, T, bool> allows)
        {
            ArgumentNullException.ThrowIfNull(scope);
            ArgumentNullException.ThrowIfNull(handler);
            _feed = feed;
            _name = string.IsNullOrWhiteSpace(name) ? "subscriber" : name;
            _scope = scope;
            _handler = handler;
            _allows = allows;
            _queue = Channel.CreateBounded<T>(
                new BoundedChannelOptions(SubscriberQueueCapacity)
                {
                    FullMode = BoundedChannelFullMode.DropOldest,
                    SingleReader = true,
                    SingleWriter = false
                },
                _ => OnDropped());
        }

        public void Start()
        {
            // The reader must not inherit the subscriber's ExecutionContext (a circuit or
            // a request): the scope provider reads the circuit's own services, never an
            // ambient HttpContext of whoever happened to subscribe or publish.
            if (ExecutionContext.IsFlowSuppressed())
            {
                _ = Task.Run(RunAsync);
                return;
            }
            using (ExecutionContext.SuppressFlow())
                _ = Task.Run(RunAsync);
        }

        public void Offer(T item)
        {
            if (Volatile.Read(ref _disposed) == 0)
                _queue.Writer.TryWrite(item);
        }

        private void OnDropped()
        {
            if (Interlocked.Exchange(ref _dropLogged, 1) == 0)
                _feed._logger.LogWarning(
                    "Live feed queue for {Subscriber} is full ({Capacity}); the oldest events are dropped.",
                    _name, SubscriberQueueCapacity);
        }

        private async Task RunAsync()
        {
            var token = _stop.Token;
            try
            {
                await foreach (var item in _queue.Reader.ReadAllAsync(token))
                {
                    UserScope? scope;
                    try
                    {
                        scope = await _scope(token);
                    }
                    catch (Exception ex) when (!token.IsCancellationRequested)
                    {
                        // Fail closed: an unreadable scope delivers nothing.
                        _feed._logger.LogWarning(ex, "Live feed scope check failed for {Subscriber}; event not delivered.", _name);
                        continue;
                    }

                    if (token.IsCancellationRequested)
                        return;
                    if (scope is null || !_allows(scope, item))
                        continue;

                    try
                    {
                        await _handler(item);
                    }
                    catch (Exception ex) when (!token.IsCancellationRequested)
                    {
                        _feed._logger.LogError(ex, "Live feed handler failed for {Subscriber}.", _name);
                    }
                }
            }
            catch (Exception) when (token.IsCancellationRequested)
            {
                // Stopped: cancellation, or a page that threw while it was being disposed.
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;
            _feed.Remove(this);
            _queue.Writer.TryComplete();
            _stop.Cancel();
        }
    }
}
