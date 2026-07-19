using CampusGuard.Core.Domain.Entities;

namespace CampusGuard.Core.Domain.Persistence;

public interface IFaceDatabase
{
    bool IsAvailable { get; }
    
    // Persons
    IEnumerable<Person> GetPersons();
    Person? GetPersonById(int id);
    int SavePerson(Person person);
    void DeletePerson(int id);

    // Face Profiles & Embeddings
    IEnumerable<FaceProfile> GetFaceProfiles(int personId);
    int SaveFaceProfile(FaceProfile profile);
    int SaveFaceEmbedding(FaceEmbedding embedding);
    IEnumerable<FaceEmbedding> LoadActiveEmbeddings();

    /// <summary>
    /// Row count of FaceEmbeddings WITHOUT materializing the BLOB vectors.
    /// The dashboard polls this every few seconds per connected viewer;
    /// calling LoadActiveEmbeddings().Count() for that loaded every
    /// embedding into memory each tick (audit F6).
    /// </summary>
    int CountActiveEmbeddings();

    void DeleteFaceEmbedding(int id);

    // Access Logs
    IEnumerable<AccessLog> GetRecentAccessLogs(int limit);
    int SaveAccessLog(AccessLog log);

    /// <summary>
    /// Targeted post-save correlation update on ONE AccessLogs row: link
    /// it to its counterpart and optionally upgrade its verification
    /// level or override its decision (card/face mismatch => Review).
    /// Null arguments leave that column untouched.
    /// </summary>
    void CorrelateAccessEvent(int accessLogId, int? relatedEventId, string? verificationLevel, string? decision);

    // A genuine database-side date range (WHERE, not an in-memory scan
    // of a fixed "recent N" window) - for Reports/Search, where a
    // requested range can legitimately hold more than a few thousand
    // rows, or lie entirely outside the most-recent window.
    IEnumerable<AccessLog> GetAccessLogsInRange(DateTime fromUtc, DateTime toUtc);

    // Plate Events (ANPR)
    IEnumerable<PlateEvent> GetRecentPlateEvents(int limit);
    int SavePlateEvent(PlateEvent plateEvent);
    IEnumerable<PlateEvent> GetPlateEventsInRange(DateTime fromUtc, DateTime toUtc);

    // Device Health
    IEnumerable<DeviceHealth> GetDeviceHealths();
    void SaveDeviceHealth(DeviceHealth health);

    // Watchlists & Alerts
    IEnumerable<Watchlist> GetWatchlists();
    IEnumerable<WatchlistEntry> GetWatchlistEntries(int watchlistId);
    int SaveWatchlistEntry(WatchlistEntry entry);
    void DeleteWatchlistEntriesForPerson(int personId);
    int SaveAlert(Alert alert);
    IEnumerable<Alert> GetRecentAlerts(int limit);
    bool AcknowledgeAlert(int alertId);

    // Transactional Outbox
    void SaveOutboxMessage(OutboxMessage message);
    IEnumerable<OutboxMessage> GetUnprocessedOutboxMessages();
    void MarkOutboxMessageProcessed(Guid id, string? error);

    // Cameras
    IEnumerable<CameraDevice> GetCameras();

    // ---- Restricted areas (default-deny zones) ----
    IEnumerable<RestrictedArea> GetRestrictedAreas();
    int SaveRestrictedArea(RestrictedArea area);
    void DeleteRestrictedArea(int id);
    /// <summary>PersonIds authorized for the area; everyone else is denied.</summary>
    IEnumerable<int> GetRestrictedAreaMembers(int areaId);
    void SetRestrictedAreaMembers(int areaId, IEnumerable<int> personIds);
    int SaveCamera(CameraDevice camera);
    void DeleteCamera(int id);

    // Credentials (physical cards/fobs -> persons). Lookup by the id the
    // reader transmits is case-insensitive; storage is one row per
    // physical credential (unique CredentialId).
    IEnumerable<Credential> GetCredentials();
    Credential? GetCredentialByCredentialId(string credentialId);
    int SaveCredential(Credential credential);
    void DeleteCredential(int id);

    // Unknown-face review records (P2c). Newest first; impls cap the
    // list at 1000 rows - the review queue is a working set, not an
    // archive (AccessLogs remain the full history).
    IEnumerable<UnknownPerson> GetUnknownPersons();
    UnknownPerson? GetUnknownPersonById(int id);
    int SaveUnknownPerson(UnknownPerson unknownPerson);

    // Plate watchlist (ANPR) - P2d. Small admin table; the worker
    // polls it for lookups, the web page manages it.
    IEnumerable<PlateWatchEntry> GetPlateWatchEntries();
    int SavePlateWatchEntry(PlateWatchEntry entry);
    bool DeletePlateWatchEntry(int id);

    // Visitors (reception desk passes - P2a). Newest first.
    IEnumerable<Visitor> GetVisitors();
    int SaveVisitor(Visitor visitor);

    // Users
    IEnumerable<User> GetUsers();
    User? GetUserByUsername(string username);
    int SaveUser(User user);
    void DeleteUser(int id);

    // User scope assignments (Sub Control Room). Camera scope keys on
    // the camera NAME string because AccessLogs.CameraId and
    // PlateEvents.CameraId store free-text camera names, not FKs to
    // Cameras.Id.
    IEnumerable<string> GetUserCameras(int userId);
    void SetUserCameras(int userId, IEnumerable<string> cameraNames);
    IEnumerable<int> GetUserPersons(int userId);
    void SetUserPersons(int userId, IEnumerable<int> personIds);
    void AddUserPerson(int userId, int personId);

    // Audit trail (dashboard/admin actions - who did what)
    int SaveAuditEntry(AuditEntry entry);
    IEnumerable<AuditEntry> GetRecentAuditEntries(int limit);

    // Alert notification rules + delivery history (rules are
    // dashboard-managed; appsettings only seeds an empty table)
    IEnumerable<AlertRule> GetAlertRules();
    int SaveAlertRule(AlertRule rule);
    IEnumerable<NotificationRecord> GetRecentNotifications(int limit);
    int SaveNotification(NotificationRecord record);
    // Outbox retry (P2e): pending records whose NextAttemptUtc is due,
    // and an in-place status/attempt update after each retry.
    IEnumerable<NotificationRecord> GetPendingNotifications(DateTime dueUtc, int limit);
    bool UpdateNotificationStatus(NotificationRecord record);
}

