using CampusGuard.VisionWorker.Configuration;
using CampusGuard.Core.Domain.Persistence;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CampusGuard.VisionWorker.Retention;

/// <summary>
/// Hosts the SEC-1 retention sweep (<see cref="RetentionSweeper"/>): per
/// category ages, incident holds, dry run, pointer expiry and one audit row
/// per sweep. At start it audits the settings when they changed and warns
/// about the pre-SEC-1 keys. Shipped OFF and in dry run. The Enroll folder,
/// the ANPR review ledger, benchmarks and backups are never touched; logs
/// roll in the loggers themselves (90 days). Fail-soft: a retention error
/// is logged and never affects recognition.
/// </summary>
public sealed class RetentionService : BackgroundService
{
    private static readonly TimeSpan StartupDelay = TimeSpan.FromMinutes(2);

    private readonly ILogger<RetentionService> _logger;
    private readonly RetentionSettings _settings;
    private readonly string _dataDirectory;
    private readonly IFaceDatabase _database;
    private readonly string[] _obsoleteKeys;

    public RetentionService(
        ILogger<RetentionService> logger,
        IOptions<RecognitionSettings> recognition,
        IOptions<RetentionSettings> settings,
        IFaceDatabase database,
        IConfiguration configuration)
    {
        _logger = logger;
        _settings = settings.Value;
        _database = database;
        _dataDirectory = RetentionSweeper.ResolveDataDirectory(recognition.Value.DatabasePath);
        _obsoleteKeys = RetentionSettings.ObsoleteKeys
            .Where(k => configuration.GetSection($"{RetentionSettings.SectionName}:{k}").Exists())
            .ToArray();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();

        if (_obsoleteKeys.Length > 0)
        {
            _logger.LogWarning(
                "Retention: obsolete setting(s) {Keys} are ignored since SEC-1; use the per-category keys (docs/DEPLOYMENT.md).",
                string.Join(", ", _obsoleteKeys));
        }

        RetentionSweeper.RecordSettingsIfChanged(_database, _settings, _logger);

        if (!_settings.Enabled)
        {
            _logger.LogInformation(
                "Retention is DISABLED (Retention:Enabled=false): no evidence file is deleted. Settings: {Settings}",
                _settings.Summary());
            return;
        }

        int sweepHours = Math.Max(1, _settings.SweepIntervalHours);
        _logger.LogInformation(
            "Retention ENABLED{Mode}, sweep every {Hours}h, data folder {Folder}. Settings: {Settings}",
            _settings.DryRun ? " in DRY RUN (nothing is deleted; each sweep writes a RetentionDryRun audit row)" : "",
            sweepHours, _dataDirectory, _settings.Summary());

        try
        {
            // Let cameras connect and the first events land before churning
            // the disk.
            await Task.Delay(StartupDelay, stoppingToken);

            while (!stoppingToken.IsCancellationRequested)
            {
                RunSweep();
                await Task.Delay(TimeSpan.FromHours(sweepHours), stoppingToken);
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown.
        }
    }

    private void RunSweep()
    {
        try
        {
            new RetentionSweeper(_database, _settings, _dataDirectory, _logger).Run();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Retention sweep failed; the next sweep retries.");
        }
    }
}
