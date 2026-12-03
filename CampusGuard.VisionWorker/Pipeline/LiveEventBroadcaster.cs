using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using CampusGuard.Core.Application.AccessLogs.Queries;
using CampusGuard.Core.Application.Vehicles.Queries;
using CampusGuard.VisionWorker.Configuration;

namespace CampusGuard.VisionWorker.Pipeline;

public class LiveEventBroadcaster : IAsyncDisposable
{
    private readonly ILogger<LiveEventBroadcaster> _logger;
    private readonly string _hubUrl;
    private readonly string? _hubKey;
    private HubConnection? _connection;
    private readonly object _sync = new();
    private bool _isDisposed;

    // Connection-state logging is ONE warning per disconnect and ONE
    // info per recovery - never one line per event while the Web app
    // is down (a busy camera fires events continuously, and the
    // dashboard's polling fallback shows them regardless).
    // 0 = presumed connected, 1 = the disconnect warning was logged.
    private int _offline;
    private int _reconnectLoopRunning;
    private CancellationToken _stoppingToken;

    /// <summary>True when a shared key is configured for live push.</summary>
    public bool IsConfigured => !string.IsNullOrWhiteSpace(_hubKey);

    /// <summary>Real SignalR client state; no optimistic inference.</summary>
    public bool IsConnected => _connection?.State == HubConnectionState.Connected;

    public LiveEventBroadcaster(
        ILogger<LiveEventBroadcaster> logger,
        IOptions<BroadcastSettings> options)
    {
        _logger = logger;
        _hubUrl = options.Value.EventHubUrl;
        _hubKey = options.Value.EventHubKey;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        // Issue #2: the hub rejects keyless connections (fail-closed).
        // Without a configured key, do not build a connection at all -
        // no reconnect churn against guaranteed rejections. Events keep
        // persisting and the dashboard's polling still shows them.
        if (string.IsNullOrWhiteSpace(_hubKey))
        {
            Interlocked.Exchange(ref _offline, 1); // suppress the generic "not connected" warning
            _logger.LogWarning(
                "BroadcastSettings:EventHubKey is not configured - live dashboard push is " +
                "DISABLED. Events persist and the dashboard's polling still shows them. " +
                "Set the same value as the Web app's EventHub:SharedKey to enable push.");
            return Task.CompletedTask;
        }

        HubConnection connection;

        lock (_sync)
        {
            if (_connection != null)
                return Task.CompletedTask;

            _stoppingToken = cancellationToken;

            connection = new HubConnectionBuilder()
                .WithUrl(_hubUrl, o =>
                    o.Headers.Add("X-CampusGuard-EventKey", _hubKey))
                .WithAutomaticReconnect()
                .Build();

            _connection = connection;
        }

        connection.Reconnecting += error =>
        {
            if (!IsShuttingDown())
                LogDisconnectedOnce(error?.Message);
            return Task.CompletedTask;
        };

        connection.Reconnected += _ =>
        {
            LogReconnected();
            return Task.CompletedTask;
        };

        // Automatic reconnect only covers an ESTABLISHED connection
        // whose drop recovers within the retry window; Closed fires
        // once that window is exhausted. From there, keep retrying
        // quietly until the Web app comes back. Closed ALSO fires on
        // our own deliberate dispose - that is a shutdown, not an
        // outage, so it must not warn or spawn a retry loop.
        connection.Closed += async error =>
        {
            if (IsShuttingDown())
                return;

            LogDisconnectedOnce(error?.Message);
            await ReconnectLoopAsync();
        };

        _logger.LogInformation("Connecting to EventHub at {HubUrl}...", _hubUrl);

        // The first connect runs in the BACKGROUND: the broadcaster is
        // best-effort (events persist and the dashboard polls regardless),
        // and the now-configurable hub URL can point at a remote machine -
        // an unreachable one must not hold camera pipeline startup hostage
        // for the TCP connect timeout. A failed FIRST start is also
        // outside automatic reconnect's scope (worker launched before the
        // Web app is a normal boot order), so failures hand off to the
        // same background retry loop.
        _ = Task.Run(async () =>
        {
            try
            {
                await connection.StartAsync(_stoppingToken);

                // Clear quietly: an event broadcast while we were still
                // connecting may already have warned "not connected".
                Interlocked.Exchange(ref _offline, 0);
                _logger.LogInformation("Connected to EventHub.");
            }
            catch (OperationCanceledException)
            {
                // Normal on shutdown - not a lost connection.
            }
            catch (Exception ex)
            {
                LogDisconnectedOnce(ex.Message);
                await ReconnectLoopAsync();
            }
        }, CancellationToken.None);

        return Task.CompletedTask;
    }

    private bool IsShuttingDown()
    {
        lock (_sync)
        {
            return _isDisposed || _stoppingToken.IsCancellationRequested;
        }
    }

    public Task BroadcastEventAsync(AccessLogDto log)
        => SendAsync("SendAccessEvent", log, log.PersonName);

    public Task BroadcastPlateEventAsync(PlateEventDto plateEvent)
        => SendAsync("SendPlateEvent", plateEvent, plateEvent.PlateText);

    private async Task SendAsync(string method, object payload, string subject)
    {
        var connection = _connection;

        if (connection == null || connection.State != HubConnectionState.Connected)
        {
            // Dropped silently ON PURPOSE: the outage itself is warned
            // exactly once, and the dashboard's polling fallback still
            // shows the event.
            LogDisconnectedOnce(reason: null);
            return;
        }

        try
        {
            await connection.SendAsync(method, payload);
            _logger.LogDebug(
                "Broadcast {Method} for {Subject} to EventHub.", method, subject);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to broadcast event to EventHub.");
        }
    }

    private async Task ReconnectLoopAsync()
    {
        // One loop at a time: Closed and a failed first start can race.
        if (Interlocked.Exchange(ref _reconnectLoopRunning, 1) == 1)
            return;

        try
        {
            while (!_stoppingToken.IsCancellationRequested)
            {
                HubConnection? connection;

                lock (_sync)
                {
                    if (_isDisposed)
                        return;

                    connection = _connection;
                }

                if (connection == null)
                    return;

                try
                {
                    await connection.StartAsync(_stoppingToken);
                    LogReconnected();
                    return;
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception ex)
                {
                    // Quiet by design: this outage was already warned once.
                    _logger.LogDebug(
                        "EventHub reconnect attempt failed: {Error}", ex.Message);
                }

                await Task.Delay(TimeSpan.FromSeconds(5), _stoppingToken);
            }
        }
        catch (OperationCanceledException)
        {
            // Normal on shutdown.
        }
        finally
        {
            Interlocked.Exchange(ref _reconnectLoopRunning, 0);
        }
    }

    private void LogDisconnectedOnce(string? reason)
    {
        if (Interlocked.Exchange(ref _offline, 1) == 1)
            return;

        _logger.LogWarning(
            "EventHub connection lost ({Reason}). Live dashboard push is " +
            "paused; events keep persisting and the dashboard's polling " +
            "still shows them. Reconnecting in the background...",
            reason ?? "not connected");
    }

    private void LogReconnected()
    {
        if (Interlocked.Exchange(ref _offline, 0) == 0)
            return;

        _logger.LogInformation(
            "EventHub connection restored - live dashboard push resumed.");
    }

    public async ValueTask DisposeAsync()
    {
        lock (_sync)
        {
            if (_isDisposed)
                return;
            _isDisposed = true;
        }

        if (_connection != null)
        {
            await _connection.DisposeAsync();
        }

        GC.SuppressFinalize(this);
    }
}
