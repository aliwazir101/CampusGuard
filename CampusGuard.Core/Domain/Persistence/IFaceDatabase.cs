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
    void DeleteFaceEmbedding(int id);

    // Access Logs
    IEnumerable<AccessLog> GetRecentAccessLogs(int limit);
    int SaveAccessLog(AccessLog log);

    // Plate Events (ANPR)
    IEnumerable<PlateEvent> GetRecentPlateEvents(int limit);
    int SavePlateEvent(PlateEvent plateEvent);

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

    // Transactional Outbox
    void SaveOutboxMessage(OutboxMessage message);
    IEnumerable<OutboxMessage> GetUnprocessedOutboxMessages();
    void MarkOutboxMessageProcessed(Guid id, string? error);
}
