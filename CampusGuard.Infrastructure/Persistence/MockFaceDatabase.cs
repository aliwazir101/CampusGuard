using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;

namespace CampusGuard.Infrastructure.Persistence;

public class MockFaceDatabase : IFaceDatabase
{
    private readonly List<Person> _persons = new();
    private readonly List<FaceProfile> _profiles = new();
    private readonly List<FaceEmbedding> _embeddings = new();
    private readonly List<AccessLog> _accessLogs = new();
    private readonly List<PlateEvent> _plateEvents = new();
    private readonly List<DeviceHealth> _deviceHealths = new();
    private readonly List<Watchlist> _watchlists = new();
    private readonly List<WatchlistEntry> _watchlistEntries = new();
    private readonly List<Alert> _alerts = new();
    private readonly List<OutboxMessage> _outbox = new();
    private readonly List<CameraDevice> _cameras = new();
    private readonly List<User> _users = new();
    private readonly List<Credential> _credentials = new();
    private readonly List<Visitor> _visitors = new();
    private readonly List<UnknownPerson> _unknownPersons = new();
    private readonly List<PlateWatchEntry> _plateWatch = new();
    private readonly List<(int UserId, string CameraName)> _userCameras = new();
    private readonly List<(int UserId, int PersonId)> _userPersons = new();
    private readonly List<AuditEntry> _auditEntries = new();

    public bool IsAvailable => true;

    public MockFaceDatabase()
    {
        SeedData();
    }

    private void SeedData()
    {
        // 1. Seed Models
        var model = new AIModel
        {
            Id = 1,
            Name = "SFace-2021dec",
            Type = "Face",
            Version = "1.0",
            Dimension = 512,
            AcceptThreshold = 0.70,
            ReviewThreshold = 0.60
        };

        // 2. Seed Persons
        var p1 = new Person
        {
            Id = 1,
            RegistrationNo = "CS-2023-001",
            Name = "Khan Bhai",
            PersonType = "Student",
            CampusId = 1,
            DepartmentId = 10,
            Status = "Active"
        };
        var p2 = new Person
        {
            Id = 2,
            RegistrationNo = "FAC-102",
            Name = "Dr Naqeeb",
            PersonType = "Faculty",
            CampusId = 1,
            DepartmentId = 10,
            Status = "Active"
        };
        var p3 = new Person
        {
            Id = 3,
            RegistrationNo = "EMP-501",
            Name = "Suspect X",
            PersonType = "Visitor",
            CampusId = 1,
            DepartmentId = 5,
            Status = "Active"
        };

        _persons.AddRange(new[] { p1, p2, p3 });

        // 3. Seed Profiles & Embeddings (Simulated 512-dim floats)
        var prof1 = new FaceProfile { Id = 1, PersonId = 1, EnrollQualityScore = 0.95 };
        var prof2 = new FaceProfile { Id = 2, PersonId = 2, EnrollQualityScore = 0.98 };
        var prof3 = new FaceProfile { Id = 3, PersonId = 3, EnrollQualityScore = 0.88 };

        _profiles.AddRange(new[] { prof1, prof2, prof3 });

        _embeddings.Add(new FaceEmbedding
        {
            Id = 1,
            ProfileId = 1,
            ModelId = 1,
            SourceFile = "kb1.jpg",
            FileSha256 = "SHA_KB1",
            Embedding = Enumerable.Repeat(0.1f, 512).ToArray()
        });
        _embeddings.Add(new FaceEmbedding
        {
            Id = 2,
            ProfileId = 2,
            ModelId = 1,
            SourceFile = "dn1.jpg",
            FileSha256 = "SHA_DN1",
            Embedding = Enumerable.Repeat(0.2f, 512).ToArray()
        });
        _embeddings.Add(new FaceEmbedding
        {
            Id = 3,
            ProfileId = 3,
            ModelId = 1,
            SourceFile = "sx1.jpg",
            FileSha256 = "SHA_SX1",
            Embedding = Enumerable.Repeat(0.3f, 512).ToArray()
        });

        // 4. Seed Watchlists
        var wVip = new Watchlist { Id = 1, Name = "VIP", AlertLevel = "Low" };
        var wBlack = new Watchlist { Id = 2, Name = "Blacklist", AlertLevel = "High" };
        _watchlists.AddRange(new[] { wVip, wBlack });

        _watchlistEntries.Add(new WatchlistEntry { Id = 1, WatchlistId = 1, PersonId = 2, Notes = "Chief Guest Coordinator" });
        _watchlistEntries.Add(new WatchlistEntry { Id = 2, WatchlistId = 2, PersonId = 3, Notes = "Banned from Main Building" });

        // Seed Cameras
        _cameras.Add(new CameraDevice { Id = 1, Name = "USB Camera", Source = "0", Enabled = true, ShowPreview = true, Direction = "Entry", Purpose = "Both" });
        _cameras.Add(new CameraDevice { Id = 2, Name = "IP Camera - Gate", Source = "rtsp://192.168.1.100/main", Enabled = true, ShowPreview = true, Direction = "Entry", Purpose = "Both" });

        // 5. Seed Device Health
        _deviceHealths.Add(new DeviceHealth { Id = 1, DeviceId = "Cam_Gate_1", DeviceType = "Camera", IsOnline = true, Fps = 25.0, Resolution = "1920x1080" });
        _deviceHealths.Add(new DeviceHealth { Id = 2, DeviceId = "Cam_Office_2", DeviceType = "Camera", IsOnline = true, Fps = 25.0, Resolution = "1280x720" });
        _deviceHealths.Add(new DeviceHealth { Id = 3, DeviceId = "Rfid_Gate_1", DeviceType = "RFIDReader", IsOnline = true });
        _deviceHealths.Add(new DeviceHealth { Id = 4, DeviceId = "Door_Cam_Gate_1", DeviceType = "DoorController", IsOnline = true });

        // 6. Seed Historical logs (Last 3 days)
        var now = DateTime.UtcNow;
        var r = new Random();

        for (int i = 1; i <= 30; i++)
        {
            var logTime = now.AddHours(-i * 2).AddMinutes(r.Next(-30, 30));
            int choice = r.Next(0, 4);

            var log = new AccessLog
            {
                Id = i,
                TimestampUtc = logTime,
                CameraId = choice % 2 == 0 ? "Cam_Gate_1" : "Cam_Office_2",
                Direction = choice % 2 == 0 ? "Entry" : "Exit",
                LivenessVerified = true,
                LivenessScore = 0.95,
                ClipFile = i % 5 == 0 ? $"clip_evt_{i}.mp4" : null
            };

            if (choice == 0) // Khan Bhai (Student)
            {
                log.PersonId = 1;
                log.IsMatch = true;
                log.Similarity = 0.85;
                log.Decision = "Grant";
            }
            else if (choice == 1) // Dr Naqeeb (VIP Faculty)
            {
                log.PersonId = 2;
                log.IsMatch = true;
                log.Similarity = 0.92;
                log.Decision = "Grant";
            }
            else if (choice == 2) // Suspect X (Blacklisted)
            {
                log.PersonId = 3;
                log.IsMatch = true;
                log.Similarity = 0.78;
                log.Decision = "Reject";
            }
            else // Unknown
            {
                log.IsMatch = false;
                log.Similarity = 0.32;
                log.UnknownPersonId = r.Next(100, 120);
                log.Decision = "Review";
            }

            _accessLogs.Add(log);
        }
    }

    public IEnumerable<Person> GetPersons() => _persons;

    public Person? GetPersonById(int id) => _persons.FirstOrDefault(p => p.Id == id);

    public int SavePerson(Person person)
    {
        if (person.Id <= 0)
        {
            person.Id = _persons.Count > 0 ? _persons.Max(p => p.Id) + 1 : 1;
            _persons.Add(person);
        }
        else
        {
            var existing = GetPersonById(person.Id);
            if (existing != null)
            {
                existing.Name = person.Name;
                existing.RegistrationNo = person.RegistrationNo;
                existing.PersonType = person.PersonType;
                existing.Status = person.Status;
                existing.ValidFrom = person.ValidFrom;
                existing.ValidTo = person.ValidTo;
            }
        }
        return person.Id;
    }

    public void DeletePerson(int id)
    {
        _persons.RemoveAll(p => p.Id == id);
        // No FK cascades in the in-memory mock - mirror them by hand.
        _userPersons.RemoveAll(a => a.PersonId == id);
    }

    public IEnumerable<FaceProfile> GetFaceProfiles(int personId) => _profiles.Where(p => p.PersonId == personId);

    public int SaveFaceProfile(FaceProfile profile)
    {
        profile.Id = _profiles.Count > 0 ? _profiles.Max(p => p.Id) + 1 : 1;
        _profiles.Add(profile);
        return profile.Id;
    }

    public int SaveFaceEmbedding(FaceEmbedding embedding)
    {
        embedding.Id = _embeddings.Count > 0 ? _embeddings.Max(e => e.Id) + 1 : 1;
        _embeddings.Add(embedding);
        return embedding.Id;
    }

    public IEnumerable<FaceEmbedding> LoadActiveEmbeddings() => _embeddings;

    public int CountActiveEmbeddings() => _embeddings.Count;

    public void DeleteFaceEmbedding(int id) => _embeddings.RemoveAll(e => e.Id == id);

    public IEnumerable<AccessLog> GetRecentAccessLogs(int limit)
    {
        return _accessLogs.OrderByDescending(l => l.TimestampUtc).Take(limit).ToList();
    }

    public void CorrelateAccessEvent(int accessLogId, int? relatedEventId, string? verificationLevel, string? decision)
    {
        var row = _accessLogs.FirstOrDefault(l => l.Id == accessLogId);
        if (row == null) return;
        if (relatedEventId.HasValue) row.RelatedEventId = relatedEventId;
        if (!string.IsNullOrWhiteSpace(verificationLevel)) row.VerificationLevel = verificationLevel!;
        if (!string.IsNullOrWhiteSpace(decision)) row.Decision = decision!;
    }

    public int SaveAccessLog(AccessLog log)
    {
        log.Id = _accessLogs.Count > 0 ? _accessLogs.Max(l => l.Id) + 1 : 1;
        _accessLogs.Add(log);
        return log.Id;
    }

    public IEnumerable<AccessLog> GetAccessLogsInRange(DateTime fromUtc, DateTime toUtc) =>
        _accessLogs.Where(l => l.TimestampUtc >= fromUtc && l.TimestampUtc < toUtc)
                    .OrderByDescending(l => l.TimestampUtc).ToList();

    public IEnumerable<PlateEvent> GetRecentPlateEvents(int limit) =>
        _plateEvents.OrderByDescending(p => p.TimestampUtc).Take(limit).ToList();

    public IEnumerable<PlateEvent> GetPlateEventsInRange(DateTime fromUtc, DateTime toUtc) =>
        _plateEvents.Where(p => p.TimestampUtc >= fromUtc && p.TimestampUtc < toUtc)
                     .OrderByDescending(p => p.TimestampUtc).ToList();

    public int SavePlateEvent(PlateEvent plateEvent)
    {
        plateEvent.Id = _plateEvents.Count > 0 ? _plateEvents.Max(p => p.Id) + 1 : 1;
        _plateEvents.Add(plateEvent);
        return plateEvent.Id;
    }

    public IEnumerable<DeviceHealth> GetDeviceHealths() => _deviceHealths;

    public void SaveDeviceHealth(DeviceHealth health)
    {
        var existing = _deviceHealths.FirstOrDefault(d => d.DeviceId == health.DeviceId);
        if (existing != null)
        {
            existing.IsOnline = health.IsOnline;
            existing.Fps = health.Fps;
            existing.Resolution = health.Resolution;
            existing.LastSeenUtc = DateTime.UtcNow;
        }
        else
        {
            health.Id = _deviceHealths.Count > 0 ? _deviceHealths.Max(d => d.Id) + 1 : 1;
            _deviceHealths.Add(health);
        }
    }

    public IEnumerable<Watchlist> GetWatchlists() => _watchlists;

    public IEnumerable<WatchlistEntry> GetWatchlistEntries(int watchlistId) => _watchlistEntries.Where(e => e.WatchlistId == watchlistId);

    public int SaveWatchlistEntry(WatchlistEntry entry)
    {
        entry.Id = _watchlistEntries.Count > 0 ? _watchlistEntries.Max(e => e.Id) + 1 : 1;
        _watchlistEntries.Add(entry);
        return entry.Id;
    }

    public void DeleteWatchlistEntriesForPerson(int personId) =>
        _watchlistEntries.RemoveAll(e => e.PersonId == personId);

    public int SaveAlert(Alert alert)
    {
        alert.Id = _alerts.Count > 0 ? _alerts.Max(a => a.Id) + 1 : 1;
        _alerts.Add(alert);
        return alert.Id;
    }

    public IEnumerable<Alert> GetRecentAlerts(int limit)
    {
        return _alerts.OrderByDescending(a => a.TimestampUtc).Take(limit).ToList();
    }

    public bool AcknowledgeAlert(int alertId)
    {
        var alert = _alerts.FirstOrDefault(a => a.Id == alertId);
        if (alert == null) return false;
        alert.IsAcknowledged = true;
        return true;
    }

    public void SaveOutboxMessage(OutboxMessage message)
    {
        _outbox.Add(message);
    }

    public IEnumerable<OutboxMessage> GetUnprocessedOutboxMessages() => _outbox.Where(m => m.ProcessedUtc == null);

    public void MarkOutboxMessageProcessed(Guid id, string? error)
    {
        var msg = _outbox.FirstOrDefault(m => m.Id == id);
        if (msg != null)
        {
            msg.ProcessedUtc = DateTime.UtcNow;
            msg.Error = error;
        }
    }

    public IEnumerable<CameraDevice> GetCameras() => _cameras;

    private readonly List<RestrictedArea> _areas = new();
    private readonly Dictionary<int, HashSet<int>> _areaMembers = new();
    private int _nextAreaId = 1;

    public IEnumerable<RestrictedArea> GetRestrictedAreas() => _areas.OrderBy(a => a.Name);

    public int SaveRestrictedArea(RestrictedArea area)
    {
        var existing = _areas.FirstOrDefault(a => a.Id == area.Id);
        if (existing != null)
        {
            existing.Name = area.Name;
            existing.Description = area.Description;
            existing.Enabled = area.Enabled;
            return existing.Id;
        }
        area.Id = _nextAreaId++;
        _areas.Add(area);
        return area.Id;
    }

    public void DeleteRestrictedArea(int id)
    {
        _areas.RemoveAll(a => a.Id == id);
        _areaMembers.Remove(id);
        foreach (var cam in _cameras.Where(c => c.RestrictedAreaId == id))
            cam.RestrictedAreaId = null;
    }

    public IEnumerable<int> GetRestrictedAreaMembers(int areaId) =>
        _areaMembers.TryGetValue(areaId, out var set) ? set.ToList() : Enumerable.Empty<int>();

    public void SetRestrictedAreaMembers(int areaId, IEnumerable<int> personIds) =>
        _areaMembers[areaId] = personIds.ToHashSet();

    public int SaveCamera(CameraDevice camera)
    {
        var existing = _cameras.FirstOrDefault(c => c.Id == camera.Id);
        if (existing != null)
        {
            existing.Name = camera.Name;
            existing.Source = camera.Source;
            existing.Enabled = camera.Enabled;
            existing.ShowPreview = camera.ShowPreview;
            existing.Direction = camera.Direction;
            existing.Purpose = camera.Purpose;
            existing.OperationalPurpose = camera.OperationalPurpose;
            existing.IsEntryExitSource = camera.IsEntryExitSource;
            existing.AssociatedAccessPointId = camera.AssociatedAccessPointId;
            existing.RestrictedAreaId = camera.RestrictedAreaId;
        }
        else
        {
            camera.Id = _cameras.Count > 0 ? _cameras.Max(c => c.Id) + 1 : 1;
            _cameras.Add(camera);
        }
        return camera.Id;
    }

    public void DeleteCamera(int id) => _cameras.RemoveAll(c => c.Id == id);

    public IEnumerable<User> GetUsers() => _users;

    public User? GetUserByUsername(string username) =>
        _users.FirstOrDefault(u => u.Username.Equals(username, StringComparison.OrdinalIgnoreCase));

    public int SaveUser(User user)
    {
        var existing = _users.FirstOrDefault(u => u.Id == user.Id || u.Username.Equals(user.Username, StringComparison.OrdinalIgnoreCase));
        if (existing != null)
        {
            existing.Username = user.Username;
            existing.PasswordHash = user.PasswordHash;
            existing.DisplayName = user.DisplayName;
            existing.Role = user.Role;
            existing.IsActive = user.IsActive;
            existing.MustChangePassword = user.MustChangePassword;
            existing.LastLoginUtc = user.LastLoginUtc;
        }
        else
        {
            user.Id = _users.Count > 0 ? _users.Max(u => u.Id) + 1 : 1;
            _users.Add(user);
        }
        return user.Id;
    }

    public void DeleteUser(int id)
    {
        _users.RemoveAll(u => u.Id == id);
        // No FK cascades in the in-memory mock - mirror them by hand.
        _userCameras.RemoveAll(a => a.UserId == id);
        _userPersons.RemoveAll(a => a.UserId == id);
    }

    public IEnumerable<string> GetUserCameras(int userId) =>
        _userCameras.Where(a => a.UserId == userId).Select(a => a.CameraName).ToList();

    public void SetUserCameras(int userId, IEnumerable<string> cameraNames)
    {
        _userCameras.RemoveAll(a => a.UserId == userId);
        foreach (var name in cameraNames.Distinct(StringComparer.OrdinalIgnoreCase))
            _userCameras.Add((userId, name));
    }

    public IEnumerable<int> GetUserPersons(int userId) =>
        _userPersons.Where(a => a.UserId == userId).Select(a => a.PersonId).ToList();

    public void SetUserPersons(int userId, IEnumerable<int> personIds)
    {
        _userPersons.RemoveAll(a => a.UserId == userId);
        foreach (var personId in personIds.Distinct())
            _userPersons.Add((userId, personId));
    }

    public void AddUserPerson(int userId, int personId)
    {
        if (!_userPersons.Contains((userId, personId)))
            _userPersons.Add((userId, personId));
    }

    private readonly List<AlertRule> _alertRules = new();
    private readonly List<NotificationRecord> _notifications = new();

    public IEnumerable<AlertRule> GetAlertRules() => _alertRules.ToList();

    public int SaveAlertRule(AlertRule rule)
    {
        if (rule.Id <= 0)
        {
            rule.Id = _alertRules.Count == 0 ? 1 : _alertRules.Max(r => r.Id) + 1;
            _alertRules.Add(rule);
        }
        else
        {
            var i = _alertRules.FindIndex(r => r.Id == rule.Id);
            if (i >= 0) _alertRules[i] = rule; else _alertRules.Add(rule);
        }
        return rule.Id;
    }

    public IEnumerable<NotificationRecord> GetRecentNotifications(int limit)
        => _notifications.OrderByDescending(n => n.Id).Take(limit).ToList();

    public int SaveNotification(NotificationRecord record)
    {
        record.Id = _notifications.Count == 0 ? 1 : _notifications.Max(n => n.Id) + 1;
        _notifications.Add(record);
        return record.Id;
    }

    public IEnumerable<NotificationRecord> GetPendingNotifications(DateTime dueUtc, int limit)
        => _notifications
            .Where(n => n.Status == "Pending" &&
                        (n.NextAttemptUtc == null || n.NextAttemptUtc <= dueUtc))
            .OrderBy(n => n.Id)
            .Take(limit)
            .ToList();

    public bool UpdateNotificationStatus(NotificationRecord record)
    {
        var existing = _notifications.FirstOrDefault(n => n.Id == record.Id);
        if (existing == null) return false;
        existing.Status = record.Status;
        existing.Error = record.Error;
        existing.AttemptCount = record.AttemptCount;
        existing.NextAttemptUtc = record.NextAttemptUtc;
        return true;
    }

    public IEnumerable<Credential> GetCredentials()
        => _credentials.OrderBy(c => c.CredentialId, StringComparer.OrdinalIgnoreCase).ToList();

    public Credential? GetCredentialByCredentialId(string credentialId)
        => string.IsNullOrWhiteSpace(credentialId)
            ? null
            : _credentials.FirstOrDefault(c =>
                string.Equals(c.CredentialId, credentialId.Trim(), StringComparison.OrdinalIgnoreCase));

    public int SaveCredential(Credential credential)
    {
        if (credential.Id <= 0)
        {
            credential.Id = _credentials.Count > 0 ? _credentials.Max(c => c.Id) + 1 : 1;
            _credentials.Add(credential);
        }
        else
        {
            var existing = _credentials.FirstOrDefault(c => c.Id == credential.Id);
            if (existing == null) return -1;
            existing.CredentialId = credential.CredentialId;
            existing.Type = credential.Type;
            existing.PersonId = credential.PersonId;
            existing.Status = credential.Status;
            existing.ValidFrom = credential.ValidFrom;
            existing.ValidTo = credential.ValidTo;
            existing.Notes = credential.Notes;
        }
        return credential.Id;
    }

    public void DeleteCredential(int id)
        => _credentials.RemoveAll(c => c.Id == id);

    public IEnumerable<UnknownPerson> GetUnknownPersons()
        => _unknownPersons.OrderByDescending(u => u.Id).Take(1000).ToList();

    public UnknownPerson? GetUnknownPersonById(int id)
        => _unknownPersons.FirstOrDefault(u => u.Id == id);

    public int SaveUnknownPerson(UnknownPerson unknownPerson)
    {
        if (unknownPerson.Id <= 0)
        {
            unknownPerson.Id = _unknownPersons.Count > 0 ? _unknownPersons.Max(u => u.Id) + 1 : 1;
            _unknownPersons.Add(unknownPerson);
        }
        else
        {
            var existing = _unknownPersons.FirstOrDefault(u => u.Id == unknownPerson.Id);
            if (existing == null) return -1;
            existing.FirstSeenUtc = unknownPerson.FirstSeenUtc;
            existing.LastSeenUtc = unknownPerson.LastSeenUtc;
            existing.SeenCount = unknownPerson.SeenCount;
            existing.BestSnapshotFile = unknownPerson.BestSnapshotFile;
            existing.CameraId = unknownPerson.CameraId;
            existing.Status = unknownPerson.Status;
            existing.Note = unknownPerson.Note;
            existing.ReviewedBy = unknownPerson.ReviewedBy;
            existing.ReviewedUtc = unknownPerson.ReviewedUtc;
            existing.EnrolledPersonId = unknownPerson.EnrolledPersonId;
        }
        return unknownPerson.Id;
    }

    public IEnumerable<PlateWatchEntry> GetPlateWatchEntries()
        => _plateWatch.OrderBy(e => e.Id).ToList();

    public int SavePlateWatchEntry(PlateWatchEntry entry)
    {
        if (entry.Id <= 0)
        {
            entry.Id = _plateWatch.Count > 0 ? _plateWatch.Max(e => e.Id) + 1 : 1;
            _plateWatch.Add(entry);
        }
        else
        {
            var existing = _plateWatch.FirstOrDefault(e => e.Id == entry.Id);
            if (existing == null) return -1;
            existing.Plate = entry.Plate;
            existing.PlateKey = entry.PlateKey;
            existing.Category = entry.Category;
            existing.Notes = entry.Notes;
            existing.CreatedBy = entry.CreatedBy;
            existing.CreatedUtc = entry.CreatedUtc;
        }
        return entry.Id;
    }

    public bool DeletePlateWatchEntry(int id)
        => _plateWatch.RemoveAll(e => e.Id == id) > 0;

    public IEnumerable<Visitor> GetVisitors()
        => _visitors.OrderByDescending(v => v.Id).ToList();

    public int SaveVisitor(Visitor visitor)
    {
        if (visitor.Id <= 0)
        {
            visitor.Id = _visitors.Count > 0 ? _visitors.Max(v => v.Id) + 1 : 1;
            _visitors.Add(visitor);
        }
        else
        {
            var existing = _visitors.FirstOrDefault(v => v.Id == visitor.Id);
            if (existing == null) return -1;
            existing.PassId = visitor.PassId;
            existing.Name = visitor.Name;
            existing.Cnic = visitor.Cnic;
            existing.Phone = visitor.Phone;
            existing.Organization = visitor.Organization;
            existing.Purpose = visitor.Purpose;
            existing.HostName = visitor.HostName;
            existing.HostDepartment = visitor.HostDepartment;
            existing.Destination = visitor.Destination;
            existing.Gate = visitor.Gate;
            existing.Status = visitor.Status;
            existing.ValidHours = visitor.ValidHours;
            existing.ExpectedAtUtc = visitor.ExpectedAtUtc;
            existing.CheckInUtc = visitor.CheckInUtc;
            existing.CheckOutUtc = visitor.CheckOutUtc;
            existing.ValidUntilUtc = visitor.ValidUntilUtc;
        }
        return visitor.Id;
    }

    public int SaveAuditEntry(AuditEntry entry)
    {
        entry.Id = _auditEntries.Count > 0 ? _auditEntries.Max(a => a.Id) + 1 : 1;
        _auditEntries.Add(entry);
        return entry.Id;
    }

    public IEnumerable<AuditEntry> GetRecentAuditEntries(int limit) =>
        _auditEntries.OrderByDescending(a => a.Id).Take(limit).ToList();
}
