namespace CampusGuard.Core.Domain.Entities;

public class AIModel
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string Type { get; set; } = "Face";
    public string Version { get; set; } = "1.0.0";
    public int Dimension { get; set; } = 512;
    public double AcceptThreshold { get; set; } = 0.70;
    public double ReviewThreshold { get; set; } = 0.60;
    public bool IsActive { get; set; } = true;
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
}

public class Person
{
    public int Id { get; set; }
    public string RegistrationNo { get; set; } = "";
    public string Name { get; set; } = "";
    public string PersonType { get; set; } = "Student"; // Student, Faculty, Employee, Visitor
    public int CampusId { get; set; } = 1;
    public int DepartmentId { get; set; } = 1;
    public string Status { get; set; } = "Active"; // Active, Inactive
    public DateTime ValidFrom { get; set; } = DateTime.UtcNow;
    public DateTime ValidTo { get; set; } = DateTime.UtcNow.AddYears(4);
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
}

public class FaceProfile
{
    public int Id { get; set; }
    public int PersonId { get; set; }
    public double EnrollQualityScore { get; set; }
    public bool IsDefault { get; set; } = true;
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
}

public class FaceEmbedding
{
    public int Id { get; set; }
    public int ProfileId { get; set; }
    public int ModelId { get; set; }
    public string SourceFile { get; set; } = "";
    public string FileSha256 { get; set; } = "";
    public float[] Embedding { get; set; } = Array.Empty<float>();
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
}

public class UnknownPerson
{
    public int Id { get; set; }
    public DateTime FirstSeenUtc { get; set; } = DateTime.UtcNow;
    public DateTime LastSeenUtc { get; set; } = DateTime.UtcNow;
    public int SeenCount { get; set; } = 1;
    public string BestSnapshotFile { get; set; } = "";
}

public class AccessLog
{
    public int Id { get; set; }
    public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;
    public int? PersonId { get; set; }
    public int? UnknownPersonId { get; set; }
    public string CameraId { get; set; } = "";
    public double Similarity { get; set; }
    public bool IsMatch { get; set; }
    public string Direction { get; set; } = "Entry"; // Entry, Exit
    public bool LivenessVerified { get; set; }
    public double? LivenessScore { get; set; }
    public string Decision { get; set; } = "Grant"; // Grant, Review, Reject
    public string Category { get; set; } = "Normal"; // Normal, VIP, Blacklist, Unknown
    public string? ClipFile { get; set; }
}

public class PlateEvent
{
    public int Id { get; set; }
    public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;
    public string PlateText { get; set; } = "";
    public string CameraId { get; set; } = "";
    public double Score { get; set; }
    public string Category { get; set; } = "Normal"; // Normal, VIP, Blacklist
    public string Decision { get; set; } = "Grant"; // Grant, Reject
    public string Direction { get; set; } = "Entry"; // Entry, Exit (from the camera's configured direction)
    public string? ClipFile { get; set; }
}

public class DeviceHealth
{
    public int Id { get; set; }
    public string DeviceId { get; set; } = "";
    public string DeviceType { get; set; } = ""; // Camera, RFIDReader, DoorController
    public bool IsOnline { get; set; }
    public double? Fps { get; set; }
    public string? Resolution { get; set; }
    public DateTime LastSeenUtc { get; set; } = DateTime.UtcNow;
}

public class Watchlist
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string AlertLevel { get; set; } = "Medium";
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
}

public class WatchlistEntry
{
    public int Id { get; set; }
    public int WatchlistId { get; set; }
    public int PersonId { get; set; }
    public string? Notes { get; set; }
}

public class Alert
{
    public int Id { get; set; }
    public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;
    public string AlertSource { get; set; } = "";
    public string Message { get; set; } = "";
    public string AlertLevel { get; set; } = "Medium";
    public bool IsAcknowledged { get; set; }
    public int? AccessLogId { get; set; }
}

public class Notification
{
    public int Id { get; set; }
    public int AlertId { get; set; }
    public string Channel { get; set; } = ""; // Email, SMS, Push, WhatsApp
    public string Recipient { get; set; } = "";
    public string Status { get; set; } = "Pending"; // Pending, Sent, Failed
    public DateTime? SentUtc { get; set; }
    public string? ErrorMessage { get; set; }
}

public class OutboxMessage
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Type { get; set; } = "";
    public string Content { get; set; } = "";
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime? ProcessedUtc { get; set; }
    public string? Error { get; set; }
}

public class CameraDevice
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string Source { get; set; } = "";
    public bool Enabled { get; set; }
    public bool ShowPreview { get; set; }
    public string Direction { get; set; } = "Entry";
    public string Purpose { get; set; } = "Both";
}

public class User
{
    public int Id { get; set; }
    public string Username { get; set; } = "";
    public string PasswordHash { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string Role { get; set; } = "Viewer"; // Admin | Operator | Viewer
    public bool IsActive { get; set; } = true;
    public bool MustChangePassword { get; set; }
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime? LastLoginUtc { get; set; }
}

/// <summary>
/// One dashboard/admin ACTION (who did what) - the human audit trail.
/// Recognition events are NOT audited here; they already live in
/// AccessLogs and PlateEvents.
/// </summary>
public class AuditEntry
{
    public int Id { get; set; }
    public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;
    public string Username { get; set; } = "";   // who acted (or attempted login)
    public string Action { get; set; } = "";     // e.g. UserCreated, CameraDeleted, LoginFailed
    public string Target { get; set; } = "";     // what/whom it acted on
    public string Details { get; set; } = "";
}

public class AlertRule
{
    public int Id { get; set; }
    public string RuleKey { get; set; } = ""; // BlacklistFace, BlacklistPlate, CameraOffline
    public string DisplayName { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public string Recipients { get; set; } = ""; // "a@x; b@y"
    public int CooldownMinutes { get; set; } = 10;
    public int ThresholdMinutes { get; set; } // CameraOffline only
}

public class NotificationRecord
{
    public int Id { get; set; }
    public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;
    public string RuleKey { get; set; } = "";
    public string Subject { get; set; } = "";
    public string Channel { get; set; } = "";
    public string Status { get; set; } = ""; // Sent, Failed
    public string? Error { get; set; }
}
