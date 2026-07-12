using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.Logging;
using CampusGuard.Core.Application.AccessLogs.Queries;

namespace CampusGuard.VisionWorker.Pipeline;

public class LiveEventBroadcaster : IAsyncDisposable
{
    private readonly ILogger<LiveEventBroadcaster> _logger;
    private HubConnection? _connection;
    private readonly object _sync = new();
    private bool _isDisposed;

    public LiveEventBroadcaster(ILogger<LiveEventBroadcaster> logger)
    {
        _logger = logger;
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            if (_connection != null)
                return;

            _connection = new HubConnectionBuilder()
                .WithUrl("http://localhost:5142/eventHub")
                .WithAutomaticReconnect()
                .Build();
        }

        _connection.Closed += async (error) =>
        {
            _logger.LogWarning("SignalR connection closed: {Error}. Retrying...", error?.Message);
            await Task.Delay(new Random().Next(0, 5) * 1000, cancellationToken);
            try
            {
                await _connection.StartAsync(cancellationToken);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to reconnect to EventHub.");
            }
        };

        try
        {
            _logger.LogInformation("Connecting to EventHub at http://localhost:5142/eventHub...");
            await _connection.StartAsync(cancellationToken);
            _logger.LogInformation("Connected to EventHub.");
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Could not connect to EventHub on startup: {Error}. Reconnection will occur automatically.", ex.Message);
        }
    }

    public async Task BroadcastEventAsync(AccessLogDto log)
    {
        if (_connection == null || _connection.State != HubConnectionState.Connected)
        {
            _logger.LogWarning("Cannot broadcast event - SignalR Client is not connected (State: {State}).", _connection?.State);
            return;
        }

        try
        {
            await _connection.SendAsync("SendAccessEvent", log);
            _logger.LogDebug("Successfully broadcast event for {Name} to EventHub.", log.PersonName);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to broadcast event to EventHub.");
        }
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
