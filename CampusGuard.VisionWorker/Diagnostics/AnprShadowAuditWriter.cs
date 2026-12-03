using System.Text.Json;
using CampusGuard.VisionWorker.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CampusGuard.VisionWorker.Diagnostics;

public sealed record AnprShadowAuditRecord(
    DateTime TimestampUtc,
    string Camera,
    string PrimaryRaw,
    double PrimaryReadConfidence,
    string ConsensusPlate,
    string CanonicalPlate,
    string ShadowModel,
    string ShadowText,
    double ShadowConfidence,
    double ShadowLatencyMs,
    bool RawAgreement,
    bool CanonicalAgreement,
    string Status,
    string? Detail);

public sealed record AnprShadowCropAuditRecord(
    DateTime TimestampUtc,
    string Camera,
    float DetectorScore,
    int CropWidth,
    int CropHeight,
    double MeanBrightness,
    double Sharpness,
    string PrimaryDirect,
    string PrimaryLines,
    string PrimaryChosen,
    double PrimaryReadConfidence,
    string ShadowModel,
    string ShadowText,
    double ShadowConfidence,
    double ShadowLatencyMs,
    string Status,
    string? Detail,
    string? CropFile);

/// <summary>
/// Append-only JSONL audit for U20 shadow-mode comparisons. It never writes
/// to the operational plate-event table and therefore cannot alter alerts,
/// access decisions or dashboard counts.
/// </summary>
public sealed class AnprShadowAuditWriter
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly object _gate = new();
    private readonly bool _enabled;
    private readonly string _directory;
    private readonly ILogger<AnprShadowAuditWriter> _logger;

    public AnprShadowAuditWriter(
        IOptions<RecognitionSettings> options,
        ILogger<AnprShadowAuditWriter> logger)
    {
        _logger = logger;
        RecognitionSettings settings = options.Value;
        _enabled = settings.AnprPaddleShadowWriteAudit;

        string dbPath = settings.DatabasePath;
        if (!Path.IsPathRooted(dbPath))
            dbPath = Path.Combine(AppContext.BaseDirectory, dbPath);

        string dataDirectory = Path.GetDirectoryName(dbPath)
            ?? AppContext.BaseDirectory;

        _directory = Path.Combine(dataDirectory, "anpr-shadow");
    }

    public void Write(AnprShadowAuditRecord record) =>
        Append(record, record.TimestampUtc, "shadow");

    public void WriteCrop(AnprShadowCropAuditRecord record) =>
        Append(record, record.TimestampUtc, "crop-shadow");

    private void Append<T>(T record, DateTime timestampUtc, string prefix)
    {
        if (!_enabled)
            return;

        try
        {
            lock (_gate)
            {
                Directory.CreateDirectory(_directory);
                string path = Path.Combine(
                    _directory,
                    $"{prefix}-{timestampUtc:yyyyMMdd}.jsonl");

                string json = JsonSerializer.Serialize(record, JsonOptions);
                File.AppendAllText(path, json + Environment.NewLine);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not append ANPR shadow audit record.");
        }
    }
}
