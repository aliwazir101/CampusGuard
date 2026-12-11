using CampusGuard.Core.Domain.Entities;

namespace CampusGuard.Core.Domain.Persistence;

public readonly record struct AccessLogSaveResult(int Id, bool Inserted);
public readonly record struct VisitorAccessSaveResult(int AccessLogId, bool Inserted);

public interface IFaceDatabase
{
    bool IsAvailable { get; }
    
    // Persons
    IEnumerable<Person> GetPersons();

    /// <summary>
    /// Database-side identity lookup for assignment pickers. The search
    /// is case-insensitive across name, registration number and PersonId.
    /// Implementations must rank exact and prefix matches first and must
    /// never return more than <paramref name="limit"/> rows.
    /// When <paramref name="allowedPersonIds"/> is non-null, only those
    /// scoped identities may be returned.
    /// </summary>
    IEnumerable<Person> SearchPersons(
        string query,
        int limit,
        IReadOnlyCollection<int>? allowedPersonIds = null);

    /// <summary>
    /// Count the complete database-side result set for the same scoped
    /// identity search without materializing every matching person.
    /// </summary>
    int CountPersons(
        string query,
        IReadOnlyCollection<int>? allowedPersonIds = null);

    /// <summary>
    /// UI-PLAN P2: one page of the People list with its total, filtered,
    /// sorted and cut by the database. Photo counts come from a grouped count
    /// and the category from the watchlist tables; no face vector is read.
    /// </summary>
    PersonPageResult GetPersonsPage(PersonPageRequest request);

    /// <summary>
    /// UI-PLAN P2: per person type, the counts behind the People page's
    /// summary line and chips, under the same search and scope as the list.
    /// </summary>
    IReadOnlyList<PersonTypeTally> GetPersonTallies(
        string? search,
        DateTime nowUtc,
        IReadOnlyCollection<int>? allowedPersonIds = null);

    /// <summary>
    /// UI-PLAN P2: the newest real (not simulated) access-log rows of ONE
    /// person in one event classification (Observation = camera sightings,
    /// Access = entries and exits), newest first, at most
    /// <paramref name="limit"/> rows.
    /// </summary>
    IReadOnlyList<AccessLog> GetRecentAccessLogsForPerson(
        int personId,
        string eventClassification,
        int limit);

    Person? GetPersonById(int id);
    int SavePerson(Person person);
    void DeletePerson(int id);

    /// <summary>
    /// REC-1 R1b: fingerprint of every person's Id, Name and Status plus the
    /// watchlist memberships (PersonRosterStamp.Compute). Cheap enough to read
    /// once a minute. An empty string means the database could not be read:
    /// the caller must treat that as "cannot tell", never as "changed".
    /// </summary>
    string GetPersonRosterStamp();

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

    // REC-1 R2: where each face template came from (FaceTemplateSources:
    // photo or camera event, who added it, when, quality numbers, removal).
    // Additive in all three implementations; a template file without a row
    // has no recorded origin. Rows are never rewritten by a gallery load and
    // a removed template keeps its row. Save returns the new Id, or -1 when
    // the database is unavailable or the row is incomplete.
    int SaveFaceTemplateSource(FaceTemplateSource source);
    IReadOnlyList<FaceTemplateSource> GetFaceTemplateSources(int personId, bool includeRemoved = false);
    FaceTemplateSource? GetFaceTemplateSourceById(int id);

    /// <summary>Marks a not-yet-removed row removed; false when there was none.</summary>
    bool MarkFaceTemplateSourceRemoved(int id, string removedBy, string reason, DateTime removedUtc);

    /// <summary>
    /// REC-1 R2a.1: the Worker records its last completed gallery load (one row,
    /// replaced each time); the dashboard compares it with the Enroll folder and
    /// the cached templates before it screens a camera template. Null = none recorded.
    /// </summary>
    bool SaveGalleryScanState(GalleryScanState state);
    GalleryScanState? GetGalleryScanState();

    // Access Logs. P7b official-data integrity: simulated/test rows
    // (IsSimulated) are EXCLUDED by default - every consumer that
    // wants them (operational/debug screens, correlation) must opt in
    // explicitly with includeSimulated: true. Official attendance,
    // analytics, reports and exports therefore stay real-only even if
    // a caller forgets to think about test data (fail-safe default).
    IEnumerable<AccessLog> GetRecentAccessLogs(int limit, bool includeSimulated = false);
    AccessLog? GetAccessLogById(int id);
    int SaveAccessLog(AccessLog log);
    // Observation + versioned admission intent are one commit. Recovery performs
    // alert admission only; it never re-enters recognition or access decisions.
    RecognitionObservationSaveResult SaveRecognitionObservation(Guid eventId, AccessLog log, ObservationAlertIntent? intent, bool accessEligible);
    AccessLog? GetRecognitionObservation(Guid eventId);
    bool IsRecognitionObservationHistorical(int accessLogId);
    /// <summary>
    /// Read receipt revocation flags for the requested observation IDs. A missing
    /// key means no durable receipt (legacy), false means a present eligible receipt.
    /// Storage/read failure throws; it must never be returned as missing receipts.
    /// Providers bound SQL parameters internally. No cross-query authority cache.
    /// </summary>
    IReadOnlyDictionary<int, bool> GetRecognitionObservationRevocations(IReadOnlyCollection<int> accessLogIds);
    void RevokeRecognitionObservationAuthority(Guid eventId);
    ObservationAlertWorkTicket SaveAccessLogWithAlertIntent(AccessLog log, ObservationAlertIntent intent);
    IReadOnlyList<Guid> GetDueObservationAlertWork(DateTime nowUtc, int limit = 25);
    ObservationAlertWorkResult TryProcessObservationAlertWork(Guid id, TimeProvider clock, CancellationToken token = default);
    IReadOnlyList<ObservationAlertWork> GetObservationAlertWork(int limit = 100);

    /// <summary>
    /// Targeted post-save correlation update on ONE AccessLogs row: link
    /// it to its counterpart and optionally upgrade its verification
    /// level or override its decision (card/face mismatch => Review).
    /// Null arguments leave that column untouched.
    /// </summary>
    void CorrelateAccessEvent(int accessLogId, int? relatedEventId, string? verificationLevel, string? decision);

    // P8a atomic card+face correlation. Formal credential events create
    // the AccessLog and its durable correlation row in one transaction.
    // ReplayKey is unique, so repeated gateway deliveries return the
    // original access id and never repeat correlation or door commands.
    AccessLogSaveResult SaveAccessLogWithCorrelation(AccessLog log, AccessCorrelation correlation);
    AccessCorrelation? GetAccessCorrelation(int accessLogId);
    AccessCorrelation? GetAccessCorrelationByReplayKey(string replayKey);
    bool TryFinalizeAccessCorrelation(
        int accessLogId, int observationId, int facePersonId, string faceCameraId,
        bool identitiesMatch, int expectedVersion, DateTime completedUtc, string reason);
    int ExpirePendingAccessCorrelations(DateTime nowUtc);
    bool TryClaimDoorCommand(
        int accessLogId, int expectedVersion, string controllerId,
        string commandToken, DateTime claimedUtc);
    bool CompleteDoorCommand(
        int accessLogId, string commandToken, bool succeeded,
        string? error, DateTime completedUtc);
    bool MarkDoorCommandSkipped(
        int accessLogId, int expectedVersion, string reason, DateTime completedUtc);

    // A genuine database-side date range (WHERE, not an in-memory scan
    // of a fixed "recent N" window) - for Reports/Search, where a
    // requested range can legitimately hold more than a few thousand
    // rows, or lie entirely outside the most-recent window.
    IEnumerable<AccessLog> GetAccessLogsInRange(DateTime fromUtc, DateTime toUtc, bool includeSimulated = false);

    // Plate Events (ANPR)
    IEnumerable<PlateEvent> GetRecentPlateEvents(int limit);
    PlateEvent? GetPlateEventById(int id);
    int SavePlateEvent(PlateEvent plateEvent);
    // Atomic passive observation + security alert + optional existing notification outbox.
    // Stable key replays return the original row; mismatched immutable payloads are rejected.
    int SavePlateObservation(PlateObservation observation);
    PlateObservationReceipt? GetPlateObservationReceipt(Guid observationId);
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
    Alert? GetAlertById(int alertId);
    // Atomically append one persisted observation and create a System notification
    // only when opening a new camera/category group. No identity/access mutation.
    ObservationAlertAdmission SaveObservationAlert(Alert alert, string category, TimeProvider clock, string? cameraRuntimeKey = null);
    ObservationAlertGroup? GetObservationAlertGroup(int alertId);
    IReadOnlyList<AlertObservation> GetAlertObservations(int alertId, int offset = 0, int limit = 50);

    // Incident management (P4a). An incident is a formal investigation
    // case; links connect it to alerts/events/people/vehicles and notes
    // form the persisted operator timeline.
    IEnumerable<Incident> GetIncidents(int limit);
    Incident? GetIncidentById(int id);
    Incident? GetIncidentByLink(string linkType, int referenceId, string referenceKey);
    int SaveIncident(Incident incident);
    bool DeleteIncident(int id);
    IEnumerable<IncidentLink> GetIncidentLinks(int incidentId);
    int SaveIncidentLink(IncidentLink link);
    bool ReplaceIncidentLink(int incidentId, string linkType, IncidentLink? replacement);
    IEnumerable<IncidentNote> GetIncidentNotes(int incidentId);
    int SaveIncidentNote(IncidentNote note);
    IEnumerable<IncidentEvidence> GetIncidentEvidence(int incidentId);
    IncidentEvidence? GetIncidentEvidenceById(int id);
    IEnumerable<IncidentEvidence> GetActiveIncidentEvidenceHolds();
    int SaveIncidentEvidence(IncidentEvidence evidence);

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

    // P10a access profiles and schedules. SaveAccessProfileBundle replaces
    // targets, weekly windows and blackout dates atomically.
    IEnumerable<AccessProfile> GetAccessProfiles();
    AccessProfile? GetAccessProfileById(int id);
    IEnumerable<AccessProfileTarget> GetAccessProfileTargets(int accessProfileId);
    IEnumerable<AccessScheduleWindow> GetAccessScheduleWindows(int accessProfileId);
    IEnumerable<AccessBlackoutDate> GetAccessBlackoutDates(int accessProfileId);
    int SaveAccessProfileBundle(
        AccessProfile profile,
        IEnumerable<AccessProfileTarget> targets,
        IEnumerable<AccessScheduleWindow> schedules,
        IEnumerable<AccessBlackoutDate> blackouts);
    bool DeleteAccessProfile(int id);

    // SEC-1: SaveCamera refuses userinfo in Source and an unprotected
    // SourceCredential (CameraCredentialFormat.EnsureStorable), identically
    // in all three implementations.
    int SaveCamera(CameraDevice camera);
    void DeleteCamera(int id);

    /// <summary>
    /// SEC-1: after the credential migration, makes sure replaced plain-text
    /// values do not survive in freed pages or the write-ahead log (SQLite:
    /// secure_delete, VACUUM, WAL truncate; PostgreSQL: VACUUM FULL Cameras;
    /// Mock: nothing to do). False when it could not finish (it is retried).
    /// </summary>
    bool ScrubFreedPages();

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

    // Registered vehicles. This directory is separate from the plate
    // watchlist and stores ownership, validity and administrative status.
    IEnumerable<RegisteredVehicle> GetRegisteredVehicles();
    RegisteredVehicle? GetRegisteredVehicleById(int id);
    RegisteredVehicle? GetRegisteredVehicleByPlateKey(string plateKey);
    int SaveRegisteredVehicle(RegisteredVehicle vehicle);

    // Visitors. Reads return detached snapshots; SaveVisitor uses the
    // entity Version as an optimistic concurrency token on updates.
    IEnumerable<Visitor> GetVisitors();
    Visitor? GetVisitorById(int id);
    Visitor? GetVisitorByPassCode(string passCode);
    int SaveVisitor(Visitor visitor);

    /// <summary>
    /// P11a atomic visitor gate transition. The visitor lifecycle update,
    /// formal AccessLog and AccessCorrelation row commit in one transaction.
    /// Replay returns the original access id without repeating the visit state
    /// transition or door command.
    /// </summary>
    VisitorAccessSaveResult SaveVisitorAccessTransition(
        Visitor visitor, AccessLog log, AccessCorrelation correlation);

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

    // SEC-1 3b: evidence downloads are checked against the records that own
    // the file. Exact, indexed match on the stored file NAME (AccessLogs
    // SnapshotFile/ClipFile, UnknownPersons.BestSnapshotFile, PlateEvents
    // CropFile/ClipFile); at most 50 owners.
    IReadOnlyList<EvidenceOwner> FindEvidenceOwners(string fileName);

    // SEC-1 3b: true when the person has an access event on one of these
    // cameras (names compare case-insensitively), so a scoped account sees
    // the enrollment photo of people its event lists show.
    bool PersonSeenOnCameras(int personId, IReadOnlyCollection<string> cameraNames);

    // SEC-1 retention (D10): after the sweep deleted these files, keep the
    // rows, clear their pointers and stamp EvidenceExpiredUtc. Snapshots:
    // AccessLogs.SnapshotFile (NULL) and UnknownPersons.BestSnapshotFile ('');
    // Clips: AccessLogs/PlateEvents.ClipFile; Plates: PlateEvents.CropFile with
    // CropStatus 'Expired'. Exact file-name match; returns the rows changed.
    int MarkEvidenceExpired(string storageArea, IReadOnlyCollection<string> fileNames, DateTime expiredUtc);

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

    // P6a durable multi-worker outbox. Enqueue is database-atomic across
    // worker processes; claims use expiring leases and completion verifies
    // ownership before changing delivery state or writing the attempt audit.
    NotificationEnqueueResult EnqueueNotification(NotificationRecord record, DateTime dedupeSinceUtc);
    NotificationRecord? TryClaimNotification(int id, string leaseOwner, DateTime nowUtc, DateTime leaseExpiresUtc);
    IEnumerable<NotificationRecord> ClaimPendingNotifications(
        DateTime nowUtc, int limit, string leaseOwner, DateTime leaseExpiresUtc);
    bool CompleteNotificationAttempt(
        NotificationRecord record, string leaseOwner, NotificationDeliveryAttempt attempt);
    IEnumerable<NotificationDeliveryAttempt> GetNotificationAttempts(int notificationId, int limit);
}

