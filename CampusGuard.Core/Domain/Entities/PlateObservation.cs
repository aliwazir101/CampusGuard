using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace CampusGuard.Core.Domain.Entities;

// Immutable retry envelope. No frames, model work, access decision or hardware command.
public sealed record PlateObservation(Guid ObservationId, DateTime ObservedUtc, string PlateText,
    string CameraId, double Score, string Category, string Direction, string? ClipFile,
    string? AlertMessage = null, PlateNotification? Notification = null)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? CropFile { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? CropStatus { get; init; }

    public string PayloadHash => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(this,
        new JsonSerializerOptions { IgnoreReadOnlyProperties = true }))));

    public void Validate()
    {
        if ((CropStatus == "Available") != (CropFile != null) ||
            (CropFile != null && !CampusGuard.Core.Application.Evidence.PlateCropFiles.IsSupported(CropFile)) ||
            (CropStatus != null && CropStatus is not ("Available" or "Unavailable" or "Disabled")))
            throw new ArgumentException("Invalid plate evidence reference.");
        if (ObservationId == Guid.Empty || ObservedUtc.Kind != DateTimeKind.Utc ||
            string.IsNullOrWhiteSpace(PlateText) || string.IsNullOrWhiteSpace(CameraId) || !double.IsFinite(Score) ||
            (AlertMessage != null && Category != "Blacklist") || (Notification != null && AlertMessage == null))
            throw new ArgumentException("Invalid passive plate observation envelope.");
    }
    public PlateEvent ToEvent() => new() { TimestampUtc = ObservedUtc, PlateText = PlateText,
        CameraId = CameraId, Score = Score, Category = Category, Direction = Direction, ClipFile = ClipFile,
        Decision = "Observed", ObservationSource = "PassiveAnpr", CropFile = CropFile, CropStatus = CropStatus ?? "Unrecorded" };
}

public sealed record PlateNotification(string Subject, string Body, string Channel, string Recipients,
    string IdempotencyKey, int CooldownMinutes);
public sealed record PlateObservationReceipt(Guid ObservationId, int PlateEventId, string PayloadHash,
    int? AlertId, int? NotificationId);
