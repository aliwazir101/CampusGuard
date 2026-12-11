using System.Text.Json;
using CampusGuard.Core.Application.Audit;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Common;
using CampusGuard.Core.Domain.Persistence;
using CampusGuard.Core.Application.Visitors;
using CampusGuard.Core.Application.Incidents;

namespace CampusGuard.Infrastructure.Persistence;

public class MockFaceDatabase : IFaceDatabase
{
    private readonly List<Person> _persons = new();
    private readonly List<FaceProfile> _profiles = new();
    private readonly List<FaceEmbedding> _embeddings = new();
    private readonly List<AccessLog> _accessLogs = new();
    private readonly List<AccessCorrelation> _accessCorrelations = new();
    private readonly object _accessSync = new();
    private readonly List<PlateEvent> _plateEvents = new();
    private readonly List<DeviceHealth> _deviceHealths = new();
    private readonly List<Watchlist> _watchlists = new();
    private readonly List<WatchlistEntry> _watchlistEntries = new();
    private readonly List<Alert> _alerts = new();
    private readonly object _alertSync = new();
    private readonly Dictionary<int, ObservationAlertGroup> _observationAlertGroups = new();
    private readonly Dictionary<int, int> _observationAlertMembers = new();
    private readonly List<OutboxMessage> _outbox = new();
    private readonly object _outboxSync = new();
    private readonly Dictionary<Guid, ObservationAlertWork> _observationAlertWork = new();
    private readonly List<CameraDevice> _cameras = new();
    private readonly List<User> _users = new();
    private readonly List<Credential> _credentials = new();
    private readonly List<Visitor> _visitors = new();
    private readonly object _visitorSync = new();
    private readonly List<UnknownPerson> _unknownPersons = new();
    private readonly List<PlateWatchEntry> _plateWatch = new();
    private readonly List<RegisteredVehicle> _registeredVehicles = new();
    private readonly List<(int UserId, string CameraName)> _userCameras = new();
    private readonly List<(int UserId, int PersonId)> _userPersons = new();
    private readonly List<AuditEntry> _auditEntries = new();
    private readonly List<Incident> _incidents = new();
    private readonly List<IncidentLink> _incidentLinks = new();
    private readonly List<IncidentNote> _incidentNotes = new();
    private readonly List<IncidentEvidence> _incidentEvidence = new();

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

    public IEnumerable<Person> SearchPersons(
        string query,
        int limit,
        IReadOnlyCollection<int>? allowedPersonIds = null)
    {
        string token = (query ?? string.Empty).Trim();

        if (token.Length == 0)
        {
            return Array.Empty<Person>();
        }

        int safeLimit = Math.Clamp(limit, 1, 50);
        HashSet<int>? allowed = allowedPersonIds == null
            ? null
            : new HashSet<int>(allowedPersonIds);

        if (allowed is { Count: 0 })
        {
            return Array.Empty<Person>();
        }

        return _persons
            .Where(person =>
                allowed == null || allowed.Contains(person.Id))
            .Where(person =>
                person.Name.Contains(
                    token,
                    StringComparison.OrdinalIgnoreCase) ||
                person.RegistrationNo.Contains(
                    token,
                    StringComparison.OrdinalIgnoreCase) ||
                person.Id.ToString().Contains(
                    token,
                    StringComparison.OrdinalIgnoreCase))
            .OrderBy(person => PersonSearchRank(person, token))
            .ThenBy(
                person => person.Name,
                StringComparer.OrdinalIgnoreCase)
            .ThenBy(
                person => person.RegistrationNo,
                StringComparer.OrdinalIgnoreCase)
            .ThenBy(person => person.Id)
            .Take(safeLimit)
            .ToList();
    }

    public int CountPersons(
        string query,
        IReadOnlyCollection<int>? allowedPersonIds = null)
    {
        string token = (query ?? string.Empty).Trim();

        if (token.Length == 0)
        {
            return 0;
        }

        HashSet<int>? allowed = allowedPersonIds == null
            ? null
            : new HashSet<int>(allowedPersonIds);

        if (allowed is { Count: 0 })
        {
            return 0;
        }

        return _persons.Count(person =>
            (allowed == null || allowed.Contains(person.Id)) &&
            (
                person.Name.Contains(
                    token,
                    StringComparison.OrdinalIgnoreCase) ||
                person.RegistrationNo.Contains(
                    token,
                    StringComparison.OrdinalIgnoreCase) ||
                person.Id.ToString().Contains(
                    token,
                    StringComparison.OrdinalIgnoreCase)
            ));
    }

    // UI-PLAN P2: the same rules as PersonPageStore (SQLite, PostgreSQL).
    private List<PersonPageRow> PersonPageBase(string? search, IReadOnlyCollection<int>? allowedPersonIds)
    {
        string token = (search ?? string.Empty).Trim();
        HashSet<int>? allowed = allowedPersonIds == null ? null : new HashSet<int>(allowedPersonIds);

        var photos = _embeddings
            .Join(_profiles, e => e.ProfileId, p => p.Id, (e, p) => p.PersonId)
            .GroupBy(personId => personId)
            .ToDictionary(g => g.Key, g => g.Count());

        var watchlistNames = _watchlists.ToDictionary(w => w.Id, w => w.Name);
        var marks = _watchlistEntries
            .GroupBy(e => e.PersonId)
            .ToDictionary(
                g => g.Key,
                g => g.Max(e => watchlistNames.TryGetValue(e.WatchlistId, out var name)
                    ? name == "Blacklist" ? 2 : name == "VIP" ? 1 : 0
                    : 0));

        return _persons
            .Where(p => allowed == null || allowed.Contains(p.Id))
            .Where(p => token.Length == 0 ||
                        p.Name.Contains(token, StringComparison.OrdinalIgnoreCase) ||
                        p.RegistrationNo.Contains(token, StringComparison.OrdinalIgnoreCase))
            .Select(p => new PersonPageRow(
                p.Id, p.RegistrationNo, p.Name, p.PersonType, p.Status, p.ValidFrom, p.ValidTo, p.CreatedUtc,
                photos.TryGetValue(p.Id, out int count) ? count : 0,
                (marks.TryGetValue(p.Id, out int mark) ? mark : 0) switch { 2 => "Blacklist", 1 => "VIP", _ => "Normal" }))
            .ToList();
    }

    public PersonPageResult GetPersonsPage(PersonPageRequest request)
    {
        if (request.AllowedPersonIds is { Count: 0 }) return PersonPageResult.Empty;

        DateTime now = request.NowUtc == default ? DateTime.UtcNow : request.NowUtc.ToUniversalTime();
        string? status = PersonPageStatus.Normalize(request.Status);

        var rows = PersonPageBase(request.Search, request.AllowedPersonIds)
            .Where(r => string.IsNullOrWhiteSpace(request.PersonType) ||
                        string.Equals(r.PersonType, request.PersonType.Trim(), StringComparison.OrdinalIgnoreCase))
            .Where(r => string.IsNullOrWhiteSpace(request.Category) || r.Category == request.Category.Trim())
            .Where(r => status == null || PersonPageStatus.Of(r.Status, r.ValidTo, now) == status)
            .Where(r => !request.NeedsPhotos || r.PhotoCount == 0)
            .ToList();

        IOrderedEnumerable<PersonPageRow> Primary<TKey>(Func<PersonPageRow, TKey> key, IComparer<TKey>? comparer = null) =>
            request.Descending ? rows.OrderByDescending(key, comparer) : rows.OrderBy(key, comparer);

        var byName = StringComparer.OrdinalIgnoreCase;
        IEnumerable<PersonPageRow> ordered = PersonPageSort.Normalize(request.Sort) switch
        {
            PersonPageSort.Type => Primary(r => r.PersonType, byName).ThenBy(r => r.Name, byName).ThenBy(r => r.Id),
            PersonPageSort.Photos => Primary(r => r.PhotoCount).ThenBy(r => r.Name, byName).ThenBy(r => r.Id),
            PersonPageSort.Newest => Primary(r => r.ValidFrom.ToUniversalTime()).ThenBy(r => r.Name, byName).ThenBy(r => r.Id),
            PersonPageSort.Expiry => Primary(r => r.ValidTo.ToUniversalTime()).ThenBy(r => r.Name, byName).ThenBy(r => r.Id),
            _ => request.Descending
                ? rows.OrderByDescending(r => r.Name, byName).ThenByDescending(r => r.Id)
                : rows.OrderBy(r => r.Name, byName).ThenBy(r => r.Id)
        };

        return new PersonPageResult(
            ordered.Skip(Math.Max(0, request.Skip)).Take(PersonPageLimits.ClampTake(request.Take)).ToList(),
            rows.Count);
    }

    public IReadOnlyList<PersonTypeTally> GetPersonTallies(
        string? search,
        DateTime nowUtc,
        IReadOnlyCollection<int>? allowedPersonIds = null)
    {
        if (allowedPersonIds is { Count: 0 }) return Array.Empty<PersonTypeTally>();

        DateTime now = nowUtc == default ? DateTime.UtcNow : nowUtc.ToUniversalTime();
        return PersonPageBase(search, allowedPersonIds)
            .GroupBy(r => r.PersonType)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => new PersonTypeTally(
                g.Key,
                g.Count(),
                g.Count(r => r.PhotoCount > 0),
                g.Count(r => r.PhotoCount == 0),
                g.Count(r => r.Category == "Blacklist"),
                g.Count(r => r.Category == "VIP"),
                g.Count(r => PersonPageStatus.Of(r.Status, r.ValidTo, now) == PersonPageStatus.Active),
                g.Count(r => PersonPageStatus.Of(r.Status, r.ValidTo, now) == PersonPageStatus.Inactive),
                g.Count(r => PersonPageStatus.Of(r.Status, r.ValidTo, now) == PersonPageStatus.Expired)))
            .ToList();
    }

    public IReadOnlyList<AccessLog> GetRecentAccessLogsForPerson(
        int personId,
        string eventClassification,
        int limit) =>
        _accessLogs
            .Where(l => l.PersonId == personId && !l.IsSimulated &&
                        string.Equals(l.EventClassification, eventClassification, StringComparison.Ordinal))
            .OrderByDescending(l => l.TimestampUtc)
            .ThenByDescending(l => l.Id)
            .Take(Math.Clamp(limit, 1, 50))
            .ToList();

    private static int PersonSearchRank(Person person, string token)
    {
        if (person.RegistrationNo.Equals(
            token,
            StringComparison.OrdinalIgnoreCase))
        {
            return 0;
        }

        if (person.Name.Equals(
            token,
            StringComparison.OrdinalIgnoreCase))
        {
            return 1;
        }

        if (person.Id.ToString().Equals(
            token,
            StringComparison.OrdinalIgnoreCase))
        {
            return 2;
        }

        if (person.RegistrationNo.StartsWith(
            token,
            StringComparison.OrdinalIgnoreCase))
        {
            return 3;
        }

        if (person.Name.StartsWith(
            token,
            StringComparison.OrdinalIgnoreCase))
        {
            return 4;
        }

        if (person.Id.ToString().StartsWith(
            token,
            StringComparison.OrdinalIgnoreCase))
        {
            return 5;
        }

        return 6;
    }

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

    // REC-1 R1b: same rows and the same function as SQLite and PostgreSQL.
    public string GetPersonRosterStamp()
    {
        var persons = _persons.ToList()
            .Select(p => (p.Id, p.Name ?? string.Empty, p.Status ?? string.Empty));
        var watchlists = _watchlists.ToList();
        var entries = _watchlistEntries.ToList()
            .Select(e => (Watchlist: watchlists.FirstOrDefault(w => w.Id == e.WatchlistId)?.Name, e.PersonId))
            .Where(e => e.Watchlist != null)
            .Select(e => (e.Watchlist!, e.PersonId));
        return CampusGuard.Core.Application.Persons.PersonRosterStamp.Compute(persons, entries);
    }

    // REC-1 R2: template origins, the same rows FaceTemplateSourceStore keeps
    // in SQLite and PostgreSQL (normalized by the same function; copies in and
    // out, so a caller can never edit a stored row).
    private readonly object _templateSourceSync = new();
    private readonly List<FaceTemplateSource> _templateSources = new();

    public int SaveFaceTemplateSource(FaceTemplateSource source)
    {
        var row = FaceTemplateSourceStore.Normalize(source);
        if (!FaceTemplateSourceStore.IsStorable(row))
            return -1;

        lock (_templateSourceSync)
        {
            row.Id = _templateSources.Count > 0 ? _templateSources.Max(r => r.Id) + 1 : 1;
            _templateSources.Add(row);
            return row.Id;
        }
    }

    public IReadOnlyList<FaceTemplateSource> GetFaceTemplateSources(int personId, bool includeRemoved = false)
    {
        lock (_templateSourceSync)
        {
            return _templateSources
                .Where(r => r.PersonId == personId && (includeRemoved || r.RemovedUtc == null))
                .OrderBy(r => r.Id)
                .Select(FaceTemplateSourceStore.Normalize)
                .ToList();
        }
    }

    public FaceTemplateSource? GetFaceTemplateSourceById(int id)
    {
        lock (_templateSourceSync)
        {
            var row = _templateSources.FirstOrDefault(r => r.Id == id);
            return row == null ? null : FaceTemplateSourceStore.Normalize(row);
        }
    }

    public bool MarkFaceTemplateSourceRemoved(int id, string removedBy, string reason, DateTime removedUtc)
    {
        lock (_templateSourceSync)
        {
            var row = _templateSources.FirstOrDefault(r => r.Id == id && r.RemovedUtc == null);
            if (row == null)
                return false;

            row.RemovedUtc = removedUtc.ToUniversalTime();
            row.RemovedBy = FaceTemplateSourceStore.Clip(removedBy, 100);
            row.RemovedReason = FaceTemplateSourceStore.Clip(reason, 100);
            return true;
        }
    }

    // REC-1 R2a.1: the one-row gallery scan record, normalized as in SQLite and PostgreSQL.
    private GalleryScanState? _galleryScan;

    public bool SaveGalleryScanState(GalleryScanState state)
    {
        var row = GalleryScanStateStore.Normalize(state);
        if (row.Fingerprint.Length == 0)
            return false;

        lock (_templateSourceSync)
        {
            _galleryScan = row;
            return true;
        }
    }

    public GalleryScanState? GetGalleryScanState()
    {
        lock (_templateSourceSync)
        {
            return _galleryScan == null ? null : GalleryScanStateStore.Normalize(_galleryScan);
        }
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

    public IEnumerable<AccessLog> GetRecentAccessLogs(int limit, bool includeSimulated = false)
    {
        // P7b: simulated/test rows excluded unless explicitly requested
        // (same semantics as the SQLite and PostgreSQL implementations).
        return _accessLogs
            .Where(l => includeSimulated || !l.IsSimulated)
            .OrderByDescending(l => l.TimestampUtc).Take(limit).ToList();
    }

    public AccessLog? GetAccessLogById(int id) => _accessLogs.FirstOrDefault(x => x.Id == id);

    public void CorrelateAccessEvent(int accessLogId, int? relatedEventId, string? verificationLevel, string? decision)
    {
        var row = _accessLogs.FirstOrDefault(l => l.Id == accessLogId);
        if (row == null) return;
        if (relatedEventId.HasValue) row.RelatedEventId = relatedEventId;
        if (!string.IsNullOrWhiteSpace(verificationLevel)) row.VerificationLevel = verificationLevel!;
        if (!string.IsNullOrWhiteSpace(decision)) row.Decision = decision!;
    }

    private readonly Dictionary<Guid, (int Id, bool AccessEligible)> _recognitionObservations = new();

    public RecognitionObservationSaveResult SaveRecognitionObservation(Guid eventId, AccessLog log, ObservationAlertIntent? intent, bool accessEligible)
    {
        if (eventId == Guid.Empty || log.EventClassification != "Observation") throw new ArgumentException("Recognition observation required.");
        lock (_accessSync)
        {
            if (_recognitionObservations.TryGetValue(eventId, out var existing)) return new(existing.Id, false, null);
            int id; Guid? work = null;
            if (intent != null) { var saved = SaveAccessLogWithAlertIntent(log, intent); id = saved.AccessLogId; work = saved.WorkId; }
            else id = SaveAccessLog(log);
            _recognitionObservations.Add(eventId, (id, accessEligible));
            return new(id, true, work);
        }
    }

    public AccessLog? GetRecognitionObservation(Guid eventId)
    {
        lock (_accessSync) return _recognitionObservations.TryGetValue(eventId, out var row) ? GetAccessLogById(row.Id) : null;
    }

    public bool IsRecognitionObservationHistorical(int accessLogId)
    {
        lock (_accessSync) return _recognitionObservations.Values.Any(r => r.Id == accessLogId && !r.AccessEligible);
    }

    public IReadOnlyDictionary<int, bool> GetRecognitionObservationRevocations(IReadOnlyCollection<int> accessLogIds)
    {
        var ids = accessLogIds.ToHashSet();
        lock (_accessSync) return _recognitionObservations.Values.Where(r => ids.Contains(r.Id))
            .ToDictionary(r => r.Id, r => !r.AccessEligible);
    }

    public void RevokeRecognitionObservationAuthority(Guid eventId)
    {
        lock (_accessSync) if (_recognitionObservations.TryGetValue(eventId, out var row))
            _recognitionObservations[eventId] = (row.Id, false);
    }

    public ObservationAlertWorkTicket SaveAccessLogWithAlertIntent(AccessLog log, ObservationAlertIntent intent)
    {
        intent.Validate(log);
        lock (_accessSync)
        lock (_outboxSync)
        {
            int accessId = _accessLogs.Count > 0 ? _accessLogs.Max(l => l.Id) + 1 : 1;
            var message = new OutboxMessage { Type = ObservationAlertIntent.WorkType,
                Content = JsonSerializer.Serialize(intent with { AccessLogId = accessId }), CreatedUtc = intent.ObservedUtc };
            log.Id = accessId;
            _accessLogs.Add(log);
            _outbox.Add(message);
            _observationAlertWork.Add(message.Id, new(message.Id, accessId, "Pending", 0, intent.ObservedUtc, null, null, intent.ObservedUtc, null));
            return new(accessId, message.Id);
        }
    }

    public IReadOnlyList<Guid> GetDueObservationAlertWork(DateTime nowUtc, int limit = 25)
    {
        lock (_outboxSync) return _observationAlertWork.Values
            .Where(w => w.State == "Pending" && w.NextAttemptUtc <= nowUtc)
            .OrderBy(w => w.NextAttemptUtc).ThenBy(w => w.AccessLogId).Take(Math.Clamp(limit, 1, 100)).Select(w => w.Id).ToArray();
    }

    public IReadOnlyList<ObservationAlertWork> GetObservationAlertWork(int limit = 100)
    {
        lock (_outboxSync) return _observationAlertWork.Values.OrderByDescending(w => w.AccessLogId).Take(Math.Clamp(limit, 1, 1000)).ToArray();
    }

    public ObservationAlertWorkResult TryProcessObservationAlertWork(Guid id, TimeProvider clock, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        lock (_accessSync)
        lock (_alertSync)
        lock (_outboxSync)
        {
            if (!_observationAlertWork.TryGetValue(id, out var work)) return new("NotClaimed", false);
            var now = clock.GetUtcNow().UtcDateTime;
            if (work.State != "Pending" || work.NextAttemptUtc == null || work.NextAttemptUtc > now)
                return new(work.State, false, work.AlertId);
            var message = _outbox.Single(m => m.Id == id);
            token.ThrowIfCancellationRequested();
            try
            {
                var intent = JsonSerializer.Deserialize<ObservationAlertIntent>(message.Content);
                var log = _accessLogs.Single(l => l.Id == work.AccessLogId);
                if (message.Type != ObservationAlertIntent.WorkType || intent == null)
                    throw new ArgumentException("Invalid observation alert intent.");
                intent.Validate(log);
                token.ThrowIfCancellationRequested();
                var admission = SaveObservationAlert(new Alert { AccessLogId = log.Id, TimestampUtc = intent.ObservedUtc,
                    AlertSource = intent.CameraSource, Message = intent.Message, AlertLevel = intent.AlertLevel },
                    intent.Category, clock, intent.CameraKey);
                message.ProcessedUtc = clock.GetUtcNow().UtcDateTime; message.Error = null;
                _observationAlertWork[id] = work with { State = "Completed", Attempts = work.Attempts + 1,
                    NextAttemptUtc = null, FailureCode = null, AlertId = admission.AlertId, CompletedUtc = message.ProcessedUtc };
                return new("Completed", true, admission.AlertId);
            }
            catch (Exception ex) when (ex is JsonException or ArgumentException)
            {
                message.Error = "InvalidIntent";
                _observationAlertWork[id] = work with { State = "Failed", Attempts = work.Attempts + 1,
                    NextAttemptUtc = null, FailureCode = "InvalidIntent" };
                return new("Failed", true);
            }
        }
    }

    public int SaveAccessLog(AccessLog log)
    {
        lock (_accessSync)
        {
            log.Id = _accessLogs.Count > 0 ? _accessLogs.Max(l => l.Id) + 1 : 1;
            _accessLogs.Add(log);
            return log.Id;
        }
    }


    public AccessLogSaveResult SaveAccessLogWithCorrelation(
        AccessLog log, AccessCorrelation correlation)
    {
        lock (_accessSync)
        {
            var recent = _accessCorrelations
                .Where(c => !string.IsNullOrWhiteSpace(correlation.CredentialReference) &&
                            string.Equals(c.CredentialReference, correlation.CredentialReference, StringComparison.Ordinal) &&
                            string.Equals(c.AccessPointId, correlation.AccessPointId, StringComparison.OrdinalIgnoreCase) &&
                            c.StartedUtc >= log.TimestampUtc.AddSeconds(-3))
                .Select(c => new { Correlation = c, Log = _accessLogs.FirstOrDefault(a => a.Id == c.AccessLogId) })
                .FirstOrDefault(x => x.Log != null &&
                                     string.Equals(x.Log.Direction, log.Direction, StringComparison.OrdinalIgnoreCase) &&
                                     x.Log.IsSimulated == log.IsSimulated);
            if (recent != null)
                return new(recent.Correlation.AccessLogId, false);

            var existing = _accessCorrelations.FirstOrDefault(c =>
                string.Equals(c.ReplayKey, correlation.ReplayKey, StringComparison.Ordinal));
            if (existing != null)
                return new(existing.AccessLogId, false);

            log.Id = _accessLogs.Count > 0 ? _accessLogs.Max(l => l.Id) + 1 : 1;
            correlation.AccessLogId = log.Id;
            _accessLogs.Add(log);
            _accessCorrelations.Add(correlation);
            return new(log.Id, true);
        }
    }

    public AccessCorrelation? GetAccessCorrelation(int accessLogId)
    {
        lock (_accessSync)
            return _accessCorrelations.FirstOrDefault(c => c.AccessLogId == accessLogId);
    }

    public AccessCorrelation? GetAccessCorrelationByReplayKey(string replayKey)
    {
        lock (_accessSync)
            return _accessCorrelations.FirstOrDefault(c =>
                string.Equals(c.ReplayKey, replayKey, StringComparison.Ordinal));
    }

    public bool TryFinalizeAccessCorrelation(
        int accessLogId, int observationId, int facePersonId, string faceCameraId,
        bool identitiesMatch, int expectedVersion, DateTime completedUtc, string reason)
    {
        lock (_accessSync)
        {
            var c = _accessCorrelations.FirstOrDefault(x => x.AccessLogId == accessLogId);
            var a = _accessLogs.FirstOrDefault(x => x.Id == accessLogId);
            var observation = _accessLogs.FirstOrDefault(x => x.Id == observationId);
            var camera = _cameras.FirstOrDefault(x =>
                string.Equals(x.Name, faceCameraId, StringComparison.OrdinalIgnoreCase));
            bool observationAlreadyUsed = _accessCorrelations.Any(x =>
                x.FaceObservationId == observationId);

            if (c == null || a == null || observation == null || camera == null ||
                !string.Equals(c.State, "AwaitingFace", StringComparison.OrdinalIgnoreCase) ||
                c.Version != expectedVersion ||
                (c.ExpiresUtc.HasValue && c.ExpiresUtc.Value <= completedUtc) ||
                IsRecognitionObservationHistorical(observationId) ||
                observationAlreadyUsed || observation.RelatedEventId.HasValue ||
                !string.Equals(observation.EventClassification, "Observation", StringComparison.OrdinalIgnoreCase) ||
                !observation.IsMatch || observation.PersonId != facePersonId ||
                !string.Equals(observation.CameraId, faceCameraId, StringComparison.OrdinalIgnoreCase) ||
                observation.IsSimulated != a.IsSimulated ||
                !c.CredentialPersonId.HasValue ||
                _persons.All(p => p.Id != c.CredentialPersonId.Value ||
                    !string.Equals(p.Status, "Active", StringComparison.OrdinalIgnoreCase)) ||
                !string.Equals(observation.Direction, a.Direction, StringComparison.OrdinalIgnoreCase) ||
                !camera.Enabled ||
                !string.Equals(camera.AssociatedAccessPointId, c.AccessPointId, StringComparison.OrdinalIgnoreCase) ||
                !(string.Equals(camera.OperationalPurpose, "AccessVerification", StringComparison.OrdinalIgnoreCase) ||
                  string.Equals(camera.OperationalPurpose, "FaceAccess", StringComparison.OrdinalIgnoreCase)))
                return false;

            bool actualMatch = c.CredentialPersonId.HasValue &&
                               c.CredentialPersonId.Value == facePersonId;
            if (actualMatch != identitiesMatch)
                return false;

            c.State = identitiesMatch ? "Granted" : "Denied";
            c.CompletedUtc = completedUtc;
            c.FaceObservationId = observationId;
            c.FacePersonId = facePersonId;
            c.FaceCameraId = faceCameraId ?? "";
            c.Reason = reason ?? "";
            c.Version++;
            if (!identitiesMatch)
            {
                c.DoorCommandState = "Skipped";
                c.DoorCommandError = c.Reason;
            }

            a.RelatedEventId = observationId;
            a.Decision = identitiesMatch ? "Grant" : "Reject";
            a.VerificationLevel = identitiesMatch ? "Correlated" : "Unverified";
            observation.RelatedEventId = accessLogId;
            return true;
        }
    }

    public int ExpirePendingAccessCorrelations(DateTime nowUtc)
    {
        lock (_accessSync)
        {
            var expired = _accessCorrelations
                .Where(c => string.Equals(c.State, "AwaitingFace", StringComparison.OrdinalIgnoreCase) &&
                            c.ExpiresUtc.HasValue && c.ExpiresUtc.Value <= nowUtc)
                .ToList();

            foreach (var c in expired)
            {
                c.State = "Expired";
                c.CompletedUtc = nowUtc;
                c.Reason = "Face verification timed out.";
                c.Version++;
                c.DoorCommandState = "Skipped";
                c.DoorCommandError = c.Reason;

                var a = _accessLogs.FirstOrDefault(x => x.Id == c.AccessLogId);
                if (a != null)
                {
                    a.Decision = "Reject";
                    a.VerificationLevel = "Unverified";
                }
            }

            return expired.Count;
        }
    }

    public bool TryClaimDoorCommand(
        int accessLogId, int expectedVersion, string controllerId,
        string commandToken, DateTime claimedUtc)
    {
        lock (_accessSync)
        lock (_visitorSync)
        {
            var c = _accessCorrelations.FirstOrDefault(x => x.AccessLogId == accessLogId);
            var a = _accessLogs.FirstOrDefault(x => x.Id == accessLogId);
            if (c == null || a == null ||
                c.Version != expectedVersion ||
                !(string.Equals(c.State, "NotRequired", StringComparison.OrdinalIgnoreCase) ||
                  string.Equals(c.State, "Granted", StringComparison.OrdinalIgnoreCase)) ||
                !string.Equals(c.DoorCommandState, "NotRequested", StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(a.EventClassification, "Access", StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(a.Decision, "Grant", StringComparison.OrdinalIgnoreCase) ||
                !(string.Equals(a.VerificationLevel, "Verified", StringComparison.OrdinalIgnoreCase) ||
                  string.Equals(a.VerificationLevel, "Correlated", StringComparison.OrdinalIgnoreCase)) ||
                a.IsSimulated)
                return false;

            bool validPerson = a.PersonId.HasValue && _persons.Any(p =>
                p.Id == a.PersonId.Value &&
                string.Equals(p.Status, "Active", StringComparison.OrdinalIgnoreCase));
            bool validVisitor = !a.PersonId.HasValue && c.VisitorId.HasValue && _visitors.Any(v =>
                v.Id == c.VisitorId.Value &&
                string.Equals(v.Gate, a.CameraId, StringComparison.OrdinalIgnoreCase) &&
                ((string.Equals(a.Direction, "Entry", StringComparison.OrdinalIgnoreCase) &&
                  string.Equals(v.Status, VisitorWorkflow.CheckedIn, StringComparison.OrdinalIgnoreCase) &&
                  string.Equals(v.PassStatus, VisitorWorkflow.PassActive, StringComparison.OrdinalIgnoreCase) &&
                  v.ValidUntilUtc.HasValue && v.ValidUntilUtc.Value >= claimedUtc) ||
                 (string.Equals(a.Direction, "Exit", StringComparison.OrdinalIgnoreCase) &&
                  string.Equals(v.Status, VisitorWorkflow.CheckedOut, StringComparison.OrdinalIgnoreCase))));
            if (!validPerson && !validVisitor)
                return false;

            c.DoorControllerId = controllerId;
            c.DoorCommandState = "Claimed";
            c.DoorCommandToken = commandToken;
            c.DoorCommandClaimedUtc = claimedUtc;
            return true;
        }
    }

    public bool CompleteDoorCommand(
        int accessLogId, string commandToken, bool succeeded,
        string? error, DateTime completedUtc)
    {
        lock (_accessSync)
        {
            var c = _accessCorrelations.FirstOrDefault(x => x.AccessLogId == accessLogId);
            if (c == null ||
                !string.Equals(c.DoorCommandState, "Claimed", StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(c.DoorCommandToken, commandToken, StringComparison.Ordinal))
                return false;

            c.DoorCommandState = succeeded ? "Succeeded" : "Failed";
            c.DoorCommandCompletedUtc = completedUtc;
            c.DoorCommandError = error ?? "";
            return true;
        }
    }

    public bool MarkDoorCommandSkipped(
        int accessLogId, int expectedVersion, string reason, DateTime completedUtc)
    {
        lock (_accessSync)
        {
            var c = _accessCorrelations.FirstOrDefault(x => x.AccessLogId == accessLogId);
            if (c == null || c.Version != expectedVersion ||
                !string.Equals(c.DoorCommandState, "NotRequested", StringComparison.OrdinalIgnoreCase))
                return false;

            c.DoorCommandState = "Skipped";
            c.DoorCommandCompletedUtc = completedUtc;
            c.DoorCommandError = reason ?? "";
            return true;
        }
    }

    public IEnumerable<AccessLog> GetAccessLogsInRange(DateTime fromUtc, DateTime toUtc, bool includeSimulated = false) =>
        _accessLogs.Where(l => l.TimestampUtc >= fromUtc && l.TimestampUtc < toUtc)
                    .Where(l => includeSimulated || !l.IsSimulated)
                    .OrderByDescending(l => l.TimestampUtc).ToList();

    public IEnumerable<PlateEvent> GetRecentPlateEvents(int limit) =>
        _plateEvents.OrderByDescending(p => p.TimestampUtc).Take(limit).ToList();

    public PlateEvent? GetPlateEventById(int id) => _plateEvents.FirstOrDefault(x => x.Id == id);

    public IEnumerable<PlateEvent> GetPlateEventsInRange(DateTime fromUtc, DateTime toUtc) =>
        _plateEvents.Where(p => p.TimestampUtc >= fromUtc && p.TimestampUtc < toUtc)
                     .OrderByDescending(p => p.TimestampUtc).ToList();

    private readonly Dictionary<Guid, PlateObservationReceipt> _plateReceipts = new();
    public PlateObservationReceipt? GetPlateObservationReceipt(Guid observationId)
    {
        lock (_outboxSync) return _plateReceipts.GetValueOrDefault(observationId);
    }
    public int SavePlateObservation(PlateObservation observation)
    {
        observation.Validate();
        lock (_outboxSync)
        {
            if (_plateReceipts.TryGetValue(observation.ObservationId, out var prior))
            {
                if (prior.PayloadHash != observation.PayloadHash) throw new InvalidOperationException("Plate observation key/payload mismatch.");
                return prior.PlateEventId;
            }
            int id = SavePlateEvent(observation.ToEvent());
            int? alert = observation.AlertMessage == null ? null : SaveAlert(new Alert { TimestampUtc = observation.ObservedUtc,
                AlertSource = observation.CameraId, Message = observation.AlertMessage, AlertLevel = "High", PlateEventId = id });
            int? notification = null;
            if (observation.Notification is { } n)
            {
                var now = DateTime.UtcNow;
                notification = EnqueueNotification(new NotificationRecord { TimestampUtc = now, RuleKey = "BlacklistPlate",
                    Subject = n.Subject, Channel = n.Channel, Status = "Pending", Recipients = n.Recipients, Body = n.Body,
                    NextAttemptUtc = now, IdempotencyKey = n.IdempotencyKey }, now.AddMinutes(-Math.Max(1, n.CooldownMinutes))).NotificationId;
            }
            _plateReceipts.Add(observation.ObservationId, new(observation.ObservationId, id, observation.PayloadHash, alert, notification));
            return id;
        }
    }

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
            existing.DeviceType = health.DeviceType;
            existing.IsOnline = health.IsOnline;
            existing.Fps = health.Fps;
            existing.Resolution = health.Resolution;
            existing.ReconnectCount = health.ReconnectCount;
            existing.EmptyReads = health.EmptyReads;
            existing.Details = health.Details;
            existing.LastSeenUtc = health.LastSeenUtc;
            // OPS-2c: like the SQL upserts, null keeps the stored last frame time.
            existing.LastFrameUtc = health.LastFrameUtc ?? existing.LastFrameUtc;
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

    public ObservationAlertAdmission SaveObservationAlert(Alert alert, string category, TimeProvider clock, string? cameraRuntimeKey = null)
    {
        lock (_accessSync)
        lock (_alertSync)
        {
            var log = _accessLogs.FirstOrDefault(l => l.Id == alert.AccessLogId);
            if (category is not (ObservationAlertPolicy.Unknown or ObservationAlertPolicy.Review) ||
                log == null || log.IsSimulated || log.CameraId != alert.AlertSource || ObservationAlertPolicy.CategoryFor(log) != category)
                throw new ArgumentException("A matching persisted Unknown/Review observation is required.");
            if (_observationAlertMembers.TryGetValue(log.Id, out int existing))
            {
                SynchronizeGroupIncidentEvidence(existing, log.Id);
                return new(existing, false);
            }
            DateTime now = clock.GetUtcNow().UtcDateTime;
            string cameraKey = ObservationAlertPolicy.CameraKey(alert.AlertSource, cameraRuntimeKey);
            var group = _observationAlertGroups.Values.Where(g => g.CameraKey == cameraKey && g.Category == category)
                .OrderByDescending(g => g.AlertId).FirstOrDefault();
            bool created = group == null || now - group.OpenedUtc >= ObservationAlertPolicy.Window;
            if (created)
            {
                int id = SaveAlert(alert);
                group = new(id, alert.AlertSource, category, now, log.TimestampUtc, log.TimestampUtc, 1, cameraKey);
                SaveNotification(ObservationAlertPolicy.Notification(alert, category, now, id));
            }
            else
            {
                group = group! with { ObservationCount = group.ObservationCount + 1,
                    FirstObservedUtc = log.TimestampUtc < group.FirstObservedUtc ? log.TimestampUtc : group.FirstObservedUtc,
                    LatestObservedUtc = log.TimestampUtc > group.LatestObservedUtc ? log.TimestampUtc : group.LatestObservedUtc };
            }
            _observationAlertGroups[group.AlertId] = group;
            _observationAlertMembers.Add(log.Id, group.AlertId);
            SynchronizeGroupIncidentEvidence(group.AlertId, log.Id);
            return new(group.AlertId, created);
        }
    }

    public ObservationAlertGroup? GetObservationAlertGroup(int alertId)
    {
        lock (_alertSync) return _observationAlertGroups.GetValueOrDefault(alertId);
    }

    public IReadOnlyList<AlertObservation> GetAlertObservations(int alertId, int offset = 0, int limit = 50)
    {
        lock (_accessSync)
        lock (_alertSync)
            return _observationAlertMembers.Where(m => m.Value == alertId).OrderBy(m => m.Key)
                .Skip(Math.Max(0, offset)).Take(Math.Clamp(limit, 1, 100))
                .Select(m => _accessLogs.Single(l => l.Id == m.Key))
                .Select(l => new AlertObservation(l.Id, l.TimestampUtc, l.SnapshotFile, l.UnknownPersonId, l.Category, l.Decision, l.ClipFile)).ToList();
    }

    public int SaveAlert(Alert alert)
    {
        lock (_alertSync)
        {
            alert.Id = _alerts.Count > 0 ? _alerts.Max(a => a.Id) + 1 : 1;
            _alerts.Add(alert);
            return alert.Id;
        }
    }

    public IEnumerable<Alert> GetRecentAlerts(int limit)
    {
        lock (_alertSync) return _alerts.OrderByDescending(a => a.TimestampUtc).Take(limit).ToList();
    }

    public bool AcknowledgeAlert(int alertId)
    {
        lock (_alertSync)
        {
            var alert = _alerts.FirstOrDefault(a => a.Id == alertId);
            if (alert == null) return false;
            alert.IsAcknowledged = true;
            return true;
        }
    }

    public Alert? GetAlertById(int alertId)
    {
        lock (_alertSync) return _alerts.FirstOrDefault(a => a.Id == alertId);
    }

    public IEnumerable<Incident> GetIncidents(int limit)
        => _incidents.OrderByDescending(i => i.UpdatedUtc)
            .ThenByDescending(i => i.Id)
            .Take(Math.Clamp(limit, 1, 1000))
            .ToList();

    public Incident? GetIncidentById(int id)
        => _incidents.FirstOrDefault(i => i.Id == id);

    public Incident? GetIncidentByLink(string linkType, int referenceId, string referenceKey)
    {
        var link = _incidentLinks.LastOrDefault(l =>
            string.Equals(l.LinkType, linkType, StringComparison.OrdinalIgnoreCase) &&
            l.ReferenceId == Math.Max(0, referenceId) &&
            string.Equals(l.ReferenceKey, referenceKey ?? "", StringComparison.Ordinal));
        return link == null ? null : GetIncidentById(link.IncidentId);
    }

    public int SaveIncident(Incident incident)
    {
        if (incident.Id <= 0)
        {
            incident.Id = _incidents.Count == 0 ? 1 : _incidents.Max(i => i.Id) + 1;
            _incidents.Add(incident);
        }
        else
        {
            var existing = _incidents.FirstOrDefault(i => i.Id == incident.Id);
            if (existing == null) return -1;
            existing.IncidentNumber = incident.IncidentNumber;
            existing.Title = incident.Title;
            existing.Description = incident.Description;
            existing.Category = incident.Category;
            existing.Severity = incident.Severity;
            existing.Status = incident.Status;
            existing.AssignedTo = incident.AssignedTo;
            existing.CreatedBy = incident.CreatedBy;
            existing.CreatedUtc = incident.CreatedUtc;
            existing.UpdatedUtc = incident.UpdatedUtc;
            existing.ResolvedUtc = incident.ResolvedUtc;
            existing.ResolutionSummary = incident.ResolutionSummary;
        }
        return incident.Id;
    }

    public bool DeleteIncident(int id)
    {
        bool removed = _incidents.RemoveAll(i => i.Id == id) > 0;
        if (removed)
        {
            _incidentLinks.RemoveAll(l => l.IncidentId == id);
            _incidentNotes.RemoveAll(n => n.IncidentId == id);
            _incidentEvidence.RemoveAll(e => e.IncidentId == id);
        }
        return removed;
    }

    public IEnumerable<IncidentLink> GetIncidentLinks(int incidentId)
        => _incidentLinks.Where(l => l.IncidentId == incidentId).OrderBy(l => l.Id).ToList();

    public int SaveIncidentLink(IncidentLink link)
    {
        lock (_accessSync)
        lock (_alertSync)
        {
        bool duplicate = _incidentLinks.Any(l =>
            l.IncidentId == link.IncidentId &&
            string.Equals(l.LinkType, link.LinkType, StringComparison.Ordinal) &&
            l.ReferenceId == link.ReferenceId &&
            string.Equals(l.ReferenceKey, link.ReferenceKey ?? "", StringComparison.Ordinal));
        bool alertAlreadyOwned =
            string.Equals(link.LinkType, "Alert", StringComparison.Ordinal) &&
            link.ReferenceId > 0 &&
            _incidentLinks.Any(l =>
                string.Equals(l.LinkType, "Alert", StringComparison.Ordinal) &&
                l.ReferenceId == link.ReferenceId);
        if (duplicate || alertAlreadyOwned)
        {
            if (link.LinkType == "Alert") SynchronizeGroupIncidentEvidence(link.ReferenceId);
            return -1;
        }

        link.Id = _incidentLinks.Count == 0 ? 1 : _incidentLinks.Max(l => l.Id) + 1;
        _incidentLinks.Add(link);
        if (link.LinkType == "Alert") SynchronizeGroupIncidentEvidence(link.ReferenceId);
        return link.Id;
        }
    }

    // Caller holds access then alert lock, matching admission. The in-memory
    // provider mirrors durable association and never reactivates released holds.
    private void SynchronizeGroupIncidentEvidence(int alertId, int? onlyObservation = null)
    {
        var incidents = _incidentLinks.Where(l => l.LinkType == "Alert" && l.ReferenceId == alertId)
            .Select(l => l.IncidentId).Where(id => _incidents.Any(i => i.Id == id &&
                i.Status is IncidentWorkflow.New or IncidentWorkflow.Assigned or IncidentWorkflow.Investigating)).ToArray();
        var logs = _observationAlertMembers.Where(m => m.Value == alertId && (!onlyObservation.HasValue || m.Key == onlyObservation))
            .Select(m => _accessLogs.Single(l => l.Id == m.Key)).ToArray();
        foreach (int incident in incidents)
        foreach (var log in logs)
        {
            if (!_incidentLinks.Any(l => l.IncidentId == incident && l.LinkType == "AccessLog" && l.ReferenceId == log.Id && l.ReferenceKey == ""))
                _incidentLinks.Add(new IncidentLink { Id = _incidentLinks.Count == 0 ? 1 : _incidentLinks.Max(l => l.Id) + 1,
                    IncidentId = incident, LinkType = "AccessLog", ReferenceId = log.Id, DisplayLabel = $"Observation #{log.Id}", CreatedUtc = DateTime.UtcNow });
            foreach (var file in ObservationEvidenceReferences.For(log))
            {
                if (_incidentEvidence.Any(e => e.IncidentId == incident && e.StorageArea == file.StorageArea && e.FileName == file.FileName)) continue;
                SaveIncidentEvidence(new IncidentEvidence { IncidentId = incident, EvidenceType = file.EvidenceType,
                    StorageArea = file.StorageArea, FileName = file.FileName, SourceType = "AccessLog", SourceId = log.Id,
                    DisplayName = file.DisplayName, Status = IncidentEvidenceStatuses.Pending,
                    HoldReason = "Observation associated with an incident-linked alert group.", HeldBy = "system" });
            }
        }
    }

    public bool ReplaceIncidentLink(int incidentId, string linkType, IncidentLink? replacement)
    {
        if (incidentId <= 0 || string.IsNullOrWhiteSpace(linkType)) return false;

        _incidentLinks.RemoveAll(l =>
            l.IncidentId == incidentId &&
            string.Equals(l.LinkType, linkType, StringComparison.Ordinal));

        if (replacement == null) return true;

        replacement.IncidentId = incidentId;
        replacement.LinkType = linkType;
        replacement.ReferenceId = Math.Max(0, replacement.ReferenceId);
        replacement.ReferenceKey ??= "";
        replacement.DisplayLabel ??= "";
        replacement.Id = _incidentLinks.Count == 0 ? 1 : _incidentLinks.Max(l => l.Id) + 1;
        _incidentLinks.Add(replacement);
        return true;
    }

    public IEnumerable<IncidentNote> GetIncidentNotes(int incidentId)
        => _incidentNotes.Where(n => n.IncidentId == incidentId)
            .OrderByDescending(n => n.Id).ToList();

    public int SaveIncidentNote(IncidentNote note)
    {
        note.Id = _incidentNotes.Count == 0 ? 1 : _incidentNotes.Max(n => n.Id) + 1;
        _incidentNotes.Add(note);
        return note.Id;
    }

    public IEnumerable<IncidentEvidence> GetIncidentEvidence(int incidentId) =>
        _incidentEvidence.Where(e => e.IncidentId == incidentId).OrderByDescending(e => e.Id).ToList();

    public IncidentEvidence? GetIncidentEvidenceById(int id) =>
        _incidentEvidence.FirstOrDefault(e => e.Id == id);

    public IEnumerable<IncidentEvidence> GetActiveIncidentEvidenceHolds() =>
        _incidentEvidence.Where(e => e.Status == "Pending" || e.Status == "Held").ToList();

    public int SaveIncidentEvidence(IncidentEvidence evidence)
    {
        if (evidence.Id <= 0)
        {
            var existing = _incidentEvidence.FirstOrDefault(e => e.IncidentId == evidence.IncidentId &&
                string.Equals(e.StorageArea, evidence.StorageArea, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(e.FileName, evidence.FileName, StringComparison.OrdinalIgnoreCase));
            if (existing != null) evidence.Id = existing.Id;
            else
            {
                evidence.Id = _incidentEvidence.Count == 0 ? 1 : _incidentEvidence.Max(e => e.Id) + 1;
                _incidentEvidence.Add(evidence);
                return evidence.Id;
            }
        }
        var row = _incidentEvidence.FirstOrDefault(e => e.Id == evidence.Id);
        if (row == null) return -1;
        row.EvidenceType=evidence.EvidenceType; row.StorageArea=evidence.StorageArea; row.FileName=evidence.FileName; row.SourceType=evidence.SourceType; row.SourceId=evidence.SourceId; row.DisplayName=evidence.DisplayName; row.Status=evidence.Status; row.Sha256=evidence.Sha256; row.FileSizeBytes=evidence.FileSizeBytes; row.HoldReason=evidence.HoldReason; row.HeldBy=evidence.HeldBy; row.HeldUtc=evidence.HeldUtc; row.ReleasedBy=evidence.ReleasedBy; row.ReleasedUtc=evidence.ReleasedUtc; row.ReleaseReason=evidence.ReleaseReason; row.UpdatedUtc=evidence.UpdatedUtc;
        return row.Id;
    }

    public void SaveOutboxMessage(OutboxMessage message)
    {
        lock (_outboxSync) _outbox.Add(message);
    }

    public IEnumerable<OutboxMessage> GetUnprocessedOutboxMessages()
    {
        lock (_outboxSync) return _outbox.Where(m => m.ProcessedUtc == null).ToArray();
    }

    public void MarkOutboxMessageProcessed(Guid id, string? error)
    {
        lock (_outboxSync)
        {
            var msg = _outbox.FirstOrDefault(m => m.Id == id);
            if (msg != null)
            {
                msg.ProcessedUtc = DateTime.UtcNow;
                msg.Error = error;
            }
        }
    }

    public IEnumerable<CameraDevice> GetCameras() => _cameras;

    private readonly List<RestrictedArea> _areas = new();
    private readonly Dictionary<int, HashSet<int>> _areaMembers = new();
    private int _nextAreaId = 1;

    private readonly List<AccessProfile> _accessProfiles = new();
    private readonly List<AccessProfileTarget> _accessProfileTargets = new();
    private readonly List<AccessScheduleWindow> _accessScheduleWindows = new();
    private readonly List<AccessBlackoutDate> _accessBlackoutDates = new();
    private readonly object _accessProfileSync = new();
    private int _nextAccessProfileId = 1;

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

    public IEnumerable<AccessProfile> GetAccessProfiles()
    {
        lock (_accessProfileSync) return _accessProfiles.Select(CloneAccessProfile).OrderBy(p => p.Priority).ThenBy(p => p.Name).ToList();
    }

    public AccessProfile? GetAccessProfileById(int id)
    {
        lock (_accessProfileSync)
        {
            var profile = _accessProfiles.FirstOrDefault(p => p.Id == id);
            return profile == null ? null : CloneAccessProfile(profile);
        }
    }

    public IEnumerable<AccessProfileTarget> GetAccessProfileTargets(int accessProfileId)
    {
        lock (_accessProfileSync) return _accessProfileTargets.Where(t => t.AccessProfileId == accessProfileId)
            .Select(t => new AccessProfileTarget { Id=t.Id, AccessProfileId=t.AccessProfileId, TargetType=t.TargetType, TargetKey=t.TargetKey }).ToList();
    }

    public IEnumerable<AccessScheduleWindow> GetAccessScheduleWindows(int accessProfileId)
    {
        lock (_accessProfileSync) return _accessScheduleWindows.Where(w => w.AccessProfileId == accessProfileId)
            .Select(w => new AccessScheduleWindow { Id=w.Id, AccessProfileId=w.AccessProfileId, DayOfWeek=w.DayOfWeek, StartMinute=w.StartMinute, EndMinute=w.EndMinute }).ToList();
    }

    public IEnumerable<AccessBlackoutDate> GetAccessBlackoutDates(int accessProfileId)
    {
        lock (_accessProfileSync) return _accessBlackoutDates.Where(b => b.AccessProfileId == accessProfileId)
            .Select(b => new AccessBlackoutDate { Id=b.Id, AccessProfileId=b.AccessProfileId, DateUtc=b.DateUtc, Reason=b.Reason }).ToList();
    }

    public int SaveAccessProfileBundle(
        AccessProfile profile, IEnumerable<AccessProfileTarget> targets,
        IEnumerable<AccessScheduleWindow> schedules, IEnumerable<AccessBlackoutDate> blackouts)
    {
        lock (_accessProfileSync)
        {
            AccessProfile stored;
            if (profile.Id > 0)
            {
                stored = _accessProfiles.FirstOrDefault(p => p.Id == profile.Id) ?? throw new InvalidOperationException("Access profile not found.");
                stored.Name=profile.Name; stored.Description=profile.Description; stored.Enabled=profile.Enabled;
                stored.SubjectType=profile.SubjectType; stored.SubjectId=profile.SubjectId; stored.SubjectKey=profile.SubjectKey;
                stored.ValidFromUtc=profile.ValidFromUtc; stored.ValidUntilUtc=profile.ValidUntilUtc; stored.Priority=profile.Priority; stored.UpdatedUtc=profile.UpdatedUtc;
            }
            else
            {
                stored = CloneAccessProfile(profile);
                stored.Id = _nextAccessProfileId++;
                _accessProfiles.Add(stored);
            }

            int id = stored.Id;
            _accessProfileTargets.RemoveAll(t => t.AccessProfileId == id);
            _accessScheduleWindows.RemoveAll(w => w.AccessProfileId == id);
            _accessBlackoutDates.RemoveAll(b => b.AccessProfileId == id);

            int nextTarget = _accessProfileTargets.Count == 0 ? 1 : _accessProfileTargets.Max(t => t.Id) + 1;
            foreach (var t in targets.DistinctBy(t => $"{t.TargetType}|{t.TargetKey}", StringComparer.OrdinalIgnoreCase))
                _accessProfileTargets.Add(new AccessProfileTarget { Id=nextTarget++, AccessProfileId=id, TargetType=t.TargetType, TargetKey=t.TargetKey });

            int nextWindow = _accessScheduleWindows.Count == 0 ? 1 : _accessScheduleWindows.Max(w => w.Id) + 1;
            foreach (var w in schedules.DistinctBy(w => $"{w.DayOfWeek}|{w.StartMinute}|{w.EndMinute}"))
                _accessScheduleWindows.Add(new AccessScheduleWindow { Id=nextWindow++, AccessProfileId=id, DayOfWeek=w.DayOfWeek, StartMinute=w.StartMinute, EndMinute=w.EndMinute });

            int nextBlackout = _accessBlackoutDates.Count == 0 ? 1 : _accessBlackoutDates.Max(b => b.Id) + 1;
            foreach (var b in blackouts.DistinctBy(b => b.DateUtc.Date))
                _accessBlackoutDates.Add(new AccessBlackoutDate { Id=nextBlackout++, AccessProfileId=id, DateUtc=DateTime.SpecifyKind(b.DateUtc.Date, DateTimeKind.Utc), Reason=b.Reason });

            return id;
        }
    }

    public bool DeleteAccessProfile(int id)
    {
        lock (_accessProfileSync)
        {
            bool removed = _accessProfiles.RemoveAll(p => p.Id == id) > 0;
            _accessProfileTargets.RemoveAll(t => t.AccessProfileId == id);
            _accessScheduleWindows.RemoveAll(w => w.AccessProfileId == id);
            _accessBlackoutDates.RemoveAll(b => b.AccessProfileId == id);
            return removed;
        }
    }

    private static AccessProfile CloneAccessProfile(AccessProfile p) => new()
    {
        Id=p.Id, Name=p.Name, Description=p.Description, Enabled=p.Enabled, SubjectType=p.SubjectType,
        SubjectId=p.SubjectId, SubjectKey=p.SubjectKey, ValidFromUtc=p.ValidFromUtc, ValidUntilUtc=p.ValidUntilUtc,
        Priority=p.Priority, CreatedUtc=p.CreatedUtc, UpdatedUtc=p.UpdatedUtc
    };

    public int SaveCamera(CameraDevice camera)
    {
        CampusGuard.Core.Domain.Common.CameraCredentialFormat.EnsureStorable(camera);
        var existing = _cameras.FirstOrDefault(c => c.Id == camera.Id);
        if (existing != null)
        {
            existing.Name = camera.Name;
            existing.Source = camera.Source;
            existing.SourceCredential = camera.SourceCredential;
            existing.Enabled = camera.Enabled;
            existing.ShowPreview = camera.ShowPreview;
            existing.Direction = camera.Direction;
            existing.Purpose = camera.Purpose;
            existing.OperationalPurpose = camera.OperationalPurpose;
            existing.IsEntryExitSource = camera.IsEntryExitSource;
            existing.AssociatedAccessPointId = camera.AssociatedAccessPointId;
            existing.DoorControllerId = camera.DoorControllerId;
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

    // In memory: nothing persists, so there is nothing to scrub.
    public bool ScrubFreedPages() => true;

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

    public IReadOnlyList<EvidenceOwner> FindEvidenceOwners(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
            return Array.Empty<EvidenceOwner>();

        List<AccessLog> logs;
        lock (_accessSync)
            logs = _accessLogs.ToList();

        var owners = new List<EvidenceOwner>();
        owners.AddRange(logs
            .Where(l => string.Equals(l.SnapshotFile, fileName, StringComparison.Ordinal) ||
                        string.Equals(l.ClipFile, fileName, StringComparison.Ordinal))
            .Select(l => new EvidenceOwner(EvidenceOwnerKinds.AccessLog, l.Id, l.CameraId ?? "", l.PersonId)));
        owners.AddRange(_unknownPersons.ToList()
            .Where(u => string.Equals(u.BestSnapshotFile, fileName, StringComparison.Ordinal))
            .Select(u => new EvidenceOwner(EvidenceOwnerKinds.UnknownPerson, u.Id, u.CameraId ?? "", null)));
        owners.AddRange(_plateEvents.ToList()
            .Where(p => string.Equals(p.CropFile, fileName, StringComparison.Ordinal) ||
                        string.Equals(p.ClipFile, fileName, StringComparison.Ordinal))
            .Select(p => new EvidenceOwner(EvidenceOwnerKinds.PlateEvent, p.Id, p.CameraId ?? "", null)));
        return owners.Take(50).ToList();
    }

    public bool PersonSeenOnCameras(int personId, IReadOnlyCollection<string> cameraNames)
    {
        if (personId <= 0 || cameraNames == null)
            return false;

        var names = new HashSet<string>(
            cameraNames.Where(n => !string.IsNullOrWhiteSpace(n)), StringComparer.OrdinalIgnoreCase);
        if (names.Count == 0)
            return false;

        List<AccessLog> logs;
        lock (_accessSync)
            logs = _accessLogs.ToList();
        return logs.Any(l => l.PersonId == personId && names.Contains(l.CameraId ?? ""));
    }

    public int MarkEvidenceExpired(string storageArea, IReadOnlyCollection<string> fileNames, DateTime expiredUtc)
    {
        if (fileNames == null || EvidenceExpiryStatements.For(storageArea).Length == 0) return 0;
        var names = new HashSet<string>(EvidenceExpiryStatements.Names(fileNames), StringComparer.Ordinal);
        if (names.Count == 0) return 0;
        var stamp = expiredUtc.Kind == DateTimeKind.Utc ? expiredUtc : expiredUtc.ToUniversalTime();
        bool Hit(string? file) => file != null && names.Contains(file);
        int changed = 0;

        if (string.Equals(storageArea, IncidentEvidenceStorage.Snapshots, StringComparison.OrdinalIgnoreCase))
        {
            lock (_accessSync)
                foreach (var log in _accessLogs.Where(l => Hit(l.SnapshotFile)))
                { log.SnapshotFile = null; log.EvidenceExpiredUtc ??= stamp; changed++; }
            foreach (var unknown in _unknownPersons.Where(u => Hit(u.BestSnapshotFile)))
            { unknown.BestSnapshotFile = ""; unknown.EvidenceExpiredUtc ??= stamp; changed++; }
        }
        else if (string.Equals(storageArea, IncidentEvidenceStorage.Clips, StringComparison.OrdinalIgnoreCase))
        {
            lock (_accessSync)
                foreach (var log in _accessLogs.Where(l => Hit(l.ClipFile)))
                { log.ClipFile = null; log.EvidenceExpiredUtc ??= stamp; changed++; }
            foreach (var plate in _plateEvents.Where(p => Hit(p.ClipFile)))
            { plate.ClipFile = null; plate.EvidenceExpiredUtc ??= stamp; changed++; }
        }
        else
        {
            foreach (var plate in _plateEvents.Where(p => Hit(p.CropFile)))
            {
                plate.CropFile = null;
                plate.CropStatus = EvidenceExpiryStatements.ExpiredCropStatus;
                plate.EvidenceExpiredUtc ??= stamp;
                changed++;
            }
        }
        return changed;
    }

    private readonly List<AlertRule> _alertRules = new();
    private readonly List<NotificationRecord> _notifications = new();
    private readonly List<NotificationDeliveryAttempt> _notificationAttempts = new();
    private readonly object _notificationSync = new();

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
    {
        lock (_notificationSync)
            return _notifications.OrderByDescending(n => n.Id).Take(limit).Select(CloneNotification).ToList();
    }

    public int SaveNotification(NotificationRecord record)
    {
        lock (_notificationSync)
        {
            record.Id = _notifications.Count == 0 ? 1 : _notifications.Max(n => n.Id) + 1;
            _notifications.Add(CloneNotification(record));
            return record.Id;
        }
    }

    public IEnumerable<NotificationRecord> GetPendingNotifications(DateTime dueUtc, int limit)
    {
        lock (_notificationSync)
            return _notifications
                .Where(n => n.Status == "Pending" &&
                            (n.NextAttemptUtc == null || n.NextAttemptUtc <= dueUtc))
                .OrderBy(n => n.Id)
                .Take(limit)
                .Select(CloneNotification)
                .ToList();
    }

    public bool UpdateNotificationStatus(NotificationRecord record)
    {
        lock (_notificationSync)
        {
            var existing = _notifications.FirstOrDefault(n => n.Id == record.Id);
            if (existing == null) return false;
            CopyNotificationState(record, existing);
            return true;
        }
    }

    public NotificationEnqueueResult EnqueueNotification(NotificationRecord record, DateTime dedupeSinceUtc)
    {
        lock (_notificationSync)
        {
            var existing = _notifications
                .Where(n => string.Equals(n.IdempotencyKey, record.IdempotencyKey, StringComparison.Ordinal) &&
                            ((n.Status == "Pending" || n.Status == "Processing") ||
                             n.TimestampUtc >= dedupeSinceUtc))
                .OrderByDescending(n => n.Id)
                .FirstOrDefault();
            if (existing != null)
                return new NotificationEnqueueResult(existing.Id, false);

            record.Id = _notifications.Count == 0 ? 1 : _notifications.Max(n => n.Id) + 1;
            _notifications.Add(CloneNotification(record));
            return new NotificationEnqueueResult(record.Id, true);
        }
    }

    public NotificationRecord? TryClaimNotification(
        int id, string leaseOwner, DateTime nowUtc, DateTime leaseExpiresUtc)
    {
        lock (_notificationSync)
        {
            var row = _notifications.FirstOrDefault(n => n.Id == id && IsClaimable(n, nowUtc));
            if (row == null) return null;
            bool recovered = string.Equals(row.Status, "Processing", StringComparison.OrdinalIgnoreCase);
            ApplyClaim(row, leaseOwner, nowUtc, leaseExpiresUtc);
            var result = CloneNotification(row);
            result.LeaseRecovered = recovered;
            return result;
        }
    }

    public IEnumerable<NotificationRecord> ClaimPendingNotifications(
        DateTime nowUtc, int limit, string leaseOwner, DateTime leaseExpiresUtc)
    {
        lock (_notificationSync)
        {
            var rows = _notifications
                .Where(n => IsClaimable(n, nowUtc))
                .OrderBy(n => n.Id)
                .Take(Math.Max(0, limit))
                .ToList();
            var result = new List<NotificationRecord>(rows.Count);
            foreach (var row in rows)
            {
                bool recovered = string.Equals(row.Status, "Processing", StringComparison.OrdinalIgnoreCase);
                ApplyClaim(row, leaseOwner, nowUtc, leaseExpiresUtc);
                var copy = CloneNotification(row);
                copy.LeaseRecovered = recovered;
                result.Add(copy);
            }
            return result;
        }
    }

    public bool CompleteNotificationAttempt(
        NotificationRecord record, string leaseOwner, NotificationDeliveryAttempt attempt)
    {
        lock (_notificationSync)
        {
            var existing = _notifications.FirstOrDefault(n =>
                n.Id == record.Id && n.Status == "Processing" &&
                string.Equals(n.LeaseOwner, leaseOwner, StringComparison.Ordinal));
            if (existing == null) return false;

            CopyNotificationState(record, existing);
            existing.LeaseOwner = null;
            existing.LeaseExpiresUtc = null;

            attempt.Id = _notificationAttempts.Count == 0
                ? 1
                : _notificationAttempts.Max(a => a.Id) + 1;
            _notificationAttempts.Add(CloneAttempt(attempt));
            return true;
        }
    }

    public IEnumerable<NotificationDeliveryAttempt> GetNotificationAttempts(int notificationId, int limit)
    {
        lock (_notificationSync)
            return _notificationAttempts
                .Where(a => a.NotificationId == notificationId)
                .OrderByDescending(a => a.Id)
                .Take(limit)
                .Select(CloneAttempt)
                .ToList();
    }

    private static bool IsClaimable(NotificationRecord row, DateTime nowUtc) =>
        (row.Status == "Pending" &&
         (!row.NextAttemptUtc.HasValue || row.NextAttemptUtc.Value <= nowUtc)) ||
        (row.Status == "Processing" &&
         row.LeaseExpiresUtc.HasValue && row.LeaseExpiresUtc.Value <= nowUtc);

    private static void ApplyClaim(
        NotificationRecord row, string leaseOwner, DateTime nowUtc, DateTime leaseExpiresUtc)
    {
        row.Status = "Processing";
        row.LeaseOwner = leaseOwner;
        row.LeaseExpiresUtc = leaseExpiresUtc;
        row.LastAttemptUtc = nowUtc;
        row.NextAttemptUtc = null;
        row.AttemptCount++;
    }

    private static NotificationRecord CloneNotification(NotificationRecord source) => new()
    {
        Id = source.Id,
        TimestampUtc = source.TimestampUtc,
        RuleKey = source.RuleKey,
        Subject = source.Subject,
        Channel = source.Channel,
        Status = source.Status,
        Error = source.Error,
        Recipients = source.Recipients,
        Body = source.Body,
        AttemptCount = source.AttemptCount,
        NextAttemptUtc = source.NextAttemptUtc,
        IdempotencyKey = source.IdempotencyKey,
        LeaseOwner = source.LeaseOwner,
        LeaseExpiresUtc = source.LeaseExpiresUtc,
        LastAttemptUtc = source.LastAttemptUtc,
        FailureKind = source.FailureKind,
        CompletedUtc = source.CompletedUtc,
        LeaseRecovered = source.LeaseRecovered
    };

    private static void CopyNotificationState(NotificationRecord source, NotificationRecord target)
    {
        target.Status = source.Status;
        target.Error = source.Error;
        target.AttemptCount = source.AttemptCount;
        target.NextAttemptUtc = source.NextAttemptUtc;
        target.IdempotencyKey = source.IdempotencyKey;
        target.LeaseOwner = source.LeaseOwner;
        target.LeaseExpiresUtc = source.LeaseExpiresUtc;
        target.LastAttemptUtc = source.LastAttemptUtc;
        target.FailureKind = source.FailureKind;
        target.CompletedUtc = source.CompletedUtc;
    }

    private static NotificationDeliveryAttempt CloneAttempt(NotificationDeliveryAttempt source) => new()
    {
        Id = source.Id,
        NotificationId = source.NotificationId,
        AttemptNumber = source.AttemptNumber,
        StartedUtc = source.StartedUtc,
        CompletedUtc = source.CompletedUtc,
        WorkerId = source.WorkerId,
        Outcome = source.Outcome,
        FailureKind = source.FailureKind,
        Error = source.Error,
        LeaseRecovered = source.LeaseRecovered
    };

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

    public IEnumerable<RegisteredVehicle> GetRegisteredVehicles()
        => _registeredVehicles
            .OrderBy(v => v.PlateKey, StringComparer.Ordinal)
            .Select(CloneRegisteredVehicle)
            .ToList();

    public RegisteredVehicle? GetRegisteredVehicleById(int id)
    {
        var vehicle = _registeredVehicles.FirstOrDefault(v => v.Id == id);
        return vehicle == null ? null : CloneRegisteredVehicle(vehicle);
    }

    public RegisteredVehicle? GetRegisteredVehicleByPlateKey(string plateKey)
    {
        var vehicle = _registeredVehicles.FirstOrDefault(v =>
            string.Equals(v.PlateKey, plateKey, StringComparison.Ordinal));

        return vehicle == null ? null : CloneRegisteredVehicle(vehicle);
    }

    public int SaveRegisteredVehicle(RegisteredVehicle vehicle)
    {
        if (vehicle.Id <= 0)
        {
            vehicle.Id = _registeredVehicles.Count > 0
                ? _registeredVehicles.Max(v => v.Id) + 1
                : 1;

            _registeredVehicles.Add(CloneRegisteredVehicle(vehicle));
            return vehicle.Id;
        }

        var existing = _registeredVehicles.FirstOrDefault(v => v.Id == vehicle.Id);
        if (existing == null) return -1;

        CopyRegisteredVehicle(vehicle, existing);
        return existing.Id;
    }

    private static RegisteredVehicle CloneRegisteredVehicle(
        RegisteredVehicle vehicle)
    {
        var clone = new RegisteredVehicle();
        CopyRegisteredVehicle(vehicle, clone);
        return clone;
    }

    private static void CopyRegisteredVehicle(
        RegisteredVehicle source,
        RegisteredVehicle target)
    {
        target.Id = source.Id;
        target.Plate = source.Plate;
        target.PlateKey = source.PlateKey;
        target.OwnershipType = source.OwnershipType;
        target.OwnerPersonId = source.OwnerPersonId;
        target.Department = source.Department;
        target.VehicleType = source.VehicleType;
        target.MakeModel = source.MakeModel;
        target.Color = source.Color;
        target.RegistrationNumber = source.RegistrationNumber;
        target.ValidFromUtc = source.ValidFromUtc;
        target.ValidUntilUtc = source.ValidUntilUtc;
        target.Status = source.Status;
        target.SecurityCategory = source.SecurityCategory;
        target.AllowedGates = source.AllowedGates;
        target.Notes = source.Notes;
        target.CreatedBy = source.CreatedBy;
        target.CreatedUtc = source.CreatedUtc;
        target.UpdatedBy = source.UpdatedBy;
        target.UpdatedUtc = source.UpdatedUtc;
    }

    public IEnumerable<Visitor> GetVisitors()
    {
        lock (_visitorSync)
            return _visitors.OrderByDescending(v => v.Id).Select(CloneVisitor).ToList();
    }

    public Visitor? GetVisitorById(int id)
    {
        lock (_visitorSync)
        {
            var visitor = _visitors.FirstOrDefault(v => v.Id == id);
            return visitor == null ? null : CloneVisitor(visitor);
        }
    }

    public Visitor? GetVisitorByPassCode(string passCode)
    {
        lock (_visitorSync)
        {
            var visitor = _visitors.FirstOrDefault(v =>
                string.Equals(v.PassCode, passCode?.Trim(), StringComparison.OrdinalIgnoreCase));
            return visitor == null ? null : CloneVisitor(visitor);
        }
    }

    public int SaveVisitor(Visitor visitor)
    {
        lock (_visitorSync)
        {
            if (visitor.Id <= 0)
            {
                bool duplicateActive = _visitors.Any(v =>
                    !VisitorWorkflow.IsTerminal(v) &&
                    string.Equals(v.Cnic.Trim(), visitor.Cnic.Trim(), StringComparison.OrdinalIgnoreCase));
                bool duplicatePassCode = !string.IsNullOrWhiteSpace(visitor.PassCode) &&
                    _visitors.Any(v => string.Equals(v.PassCode, visitor.PassCode, StringComparison.OrdinalIgnoreCase));
                if (duplicateActive || duplicatePassCode) return -1;

                visitor.Id = _visitors.Count > 0 ? _visitors.Max(v => v.Id) + 1 : 1;
                visitor.Version = 1;
                _visitors.Add(CloneVisitor(visitor));
                return visitor.Id;
            }

            var existing = _visitors.FirstOrDefault(v => v.Id == visitor.Id);
            if (existing == null || existing.Version != visitor.Version) return -1;
            if (!string.IsNullOrWhiteSpace(visitor.PassCode) && _visitors.Any(v =>
                v.Id != visitor.Id && string.Equals(v.PassCode, visitor.PassCode, StringComparison.OrdinalIgnoreCase)))
                return -1;

            var replacement = CloneVisitor(visitor);
            replacement.Version = existing.Version + 1;
            int index = _visitors.IndexOf(existing);
            _visitors[index] = replacement;
            return visitor.Id;
        }
    }

    public VisitorAccessSaveResult SaveVisitorAccessTransition(
        Visitor visitor, AccessLog log, AccessCorrelation correlation)
    {
        lock (_accessSync)
        lock (_visitorSync)
        {
            var existing = _accessCorrelations
                .Where(c => string.Equals(c.ReplayKey, correlation.ReplayKey, StringComparison.Ordinal) ||
                    (!string.IsNullOrWhiteSpace(correlation.CredentialReference) &&
                     string.Equals(c.CredentialReference, correlation.CredentialReference, StringComparison.Ordinal) &&
                     string.Equals(c.AccessPointId, correlation.AccessPointId, StringComparison.OrdinalIgnoreCase) &&
                     c.StartedUtc >= log.TimestampUtc.AddSeconds(-3)))
                .Select(c => new { Correlation = c, Log = _accessLogs.FirstOrDefault(a => a.Id == c.AccessLogId) })
                .FirstOrDefault(x => x.Log != null &&
                    string.Equals(x.Log.Direction, log.Direction, StringComparison.OrdinalIgnoreCase) &&
                    x.Log.IsSimulated == log.IsSimulated);
            if (existing != null)
                return new(existing.Correlation.AccessLogId, false);

            var stored = _visitors.FirstOrDefault(v => v.Id == visitor.Id);
            if (stored == null || stored.Version != visitor.Version)
                return new(-1, false);

            var replacement = CloneVisitor(visitor);
            replacement.Version = stored.Version + 1;
            _visitors[_visitors.IndexOf(stored)] = replacement;

            log.Id = _accessLogs.Count > 0 ? _accessLogs.Max(l => l.Id) + 1 : 1;
            correlation.AccessLogId = log.Id;
            _accessLogs.Add(log);
            _accessCorrelations.Add(correlation);
            return new(log.Id, true);
        }
    }

    private static Visitor CloneVisitor(Visitor v) => new()
    {
        Id = v.Id,
        PassId = v.PassId,
        PassCode = v.PassCode,
        PassType = v.PassType,
        PassStatus = v.PassStatus,
        ApprovalStatus = v.ApprovalStatus,
        Name = v.Name,
        Cnic = v.Cnic,
        Phone = v.Phone,
        Organization = v.Organization,
        Purpose = v.Purpose,
        HostPersonId = v.HostPersonId,
        HostRegistrationNo = v.HostRegistrationNo,
        HostName = v.HostName,
        HostDepartment = v.HostDepartment,
        Destination = v.Destination,
        AllowedArea = v.AllowedArea,
        Gate = v.Gate,
        Status = v.Status,
        ValidHours = v.ValidHours,
        ExpectedAtUtc = v.ExpectedAtUtc,
        ValidFromUtc = v.ValidFromUtc,
        CheckInUtc = v.CheckInUtc,
        CheckOutUtc = v.CheckOutUtc,
        ValidUntilUtc = v.ValidUntilUtc,
        ApprovedBy = v.ApprovedBy,
        ApprovedUtc = v.ApprovedUtc,
        RejectedBy = v.RejectedBy,
        RejectedUtc = v.RejectedUtc,
        RevokedBy = v.RevokedBy,
        RevokedUtc = v.RevokedUtc,
        DecisionNote = v.DecisionNote,
        Version = v.Version,
        CreatedUtc = v.CreatedUtc
    };

    public int SaveAuditEntry(AuditEntry entry)
    {
        AuditText.Bounded(entry);
        entry.Id = _auditEntries.Count > 0 ? _auditEntries.Max(a => a.Id) + 1 : 1;
        _auditEntries.Add(entry);
        return entry.Id;
    }

    public IEnumerable<AuditEntry> GetRecentAuditEntries(int limit) =>
        _auditEntries.OrderByDescending(a => a.Id).Take(limit).ToList();
}
