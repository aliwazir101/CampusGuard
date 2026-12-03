using CampusGuard.Core.Application.Visitors;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;

namespace CampusGuard.Web.Services;

/// <summary>
/// Persists pass expiry independently of whether the Visitors page is open.
/// Updates are optimistic and idempotent; concurrent Web instances can race
/// safely and only one will successfully advance a given Version.
/// </summary>
public sealed class VisitorPassExpiryService : BackgroundService
{
    private readonly IFaceDatabase _database;
    private readonly ILogger<VisitorPassExpiryService> _logger;

    public VisitorPassExpiryService(
        IFaceDatabase database,
        ILogger<VisitorPassExpiryService> logger)
    {
        _database = database;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        await ExpireAsync(stoppingToken);
        while (await timer.WaitForNextTickAsync(stoppingToken))
            await ExpireAsync(stoppingToken);
    }

    private Task ExpireAsync(CancellationToken cancellationToken)
    {
        if (!_database.IsAvailable || cancellationToken.IsCancellationRequested)
            return Task.CompletedTask;

        DateTime nowUtc = DateTime.UtcNow;
        foreach (var visitor in _database.GetVisitors().Where(v => VisitorWorkflow.ShouldExpire(v, nowUtc)))
        {
            visitor.PassStatus = VisitorWorkflow.PassExpired;
            visitor.DecisionNote = visitor.Status == VisitorWorkflow.CheckedIn
                ? "Pass expired while visitor remained checked in; reception attention required."
                : "Issued visitor pass expired before check-in.";

            if (_database.SaveVisitor(visitor) <= 0)
                continue;

            _database.SaveAuditEntry(new AuditEntry
            {
                Username = "system",
                Action = "VisitorPassExpired",
                Target = visitor.PassId,
                Details = $"visitorId={visitor.Id}, status={visitor.Status}, validUntil={visitor.ValidUntilUtc:o}"
            });
            _logger.LogWarning(
                "Visitor pass {PassId} expired in visit state {Status}.",
                visitor.PassId,
                visitor.Status);
        }
        return Task.CompletedTask;
    }
}
