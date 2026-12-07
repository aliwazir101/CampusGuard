using CampusGuard.Core.Domain.AI;
using CampusGuard.Core.Domain.Common;
using CampusGuard.Core.Domain.Persistence;

namespace CampusGuard.Infrastructure.AI;

// 1. Mock Face Detector
public class MockFaceDetector : IFaceDetector
{
    public CoreFaceDetection[] Detect(byte[] frameBytes)
    {
        // Simulate finding exactly one face in the frame
        return new[]
        {
            new CoreFaceDetection
            {
                Box = new FaceRect(200, 150, 112, 112),
                Score = 0.96f,
                Landmarks = new[]
                {
                    new FacePoint(230, 180), // Right Eye
                    new FacePoint(282, 180), // Left Eye
                    new FacePoint(256, 210), // Nose Tip
                    new FacePoint(235, 235), // Right Mouth
                    new FacePoint(277, 235)  // Left Mouth
                }
            }
        };
    }
}

// 2. Mock Face Aligner
public class MockFaceAligner : IFaceAligner
{
    public byte[] AlignAndCrop(byte[] frameBytes, CoreFaceDetection face)
    {
        // Returns a dummy 112x112 "cropped" face array representation
        return new byte[50];
    }
}

// 3. Mock Face Embedder
public class MockFaceEmbedder : IFaceEmbedder
{
    public int EmbeddingDimensions => 512;
    private readonly Random _rand = new();

    public float[] GetEmbedding(byte[] alignedFaceBytes)
    {
        // Simulates generating a 512-dim vector
        // For the mock, we randomise it slightly or align to model dimensions
        float[] vector = new float[512];
        for (int i = 0; i < 512; i++)
            vector[i] = (float)_rand.NextDouble();
        return vector;
    }
}

// 4. Mock Face Gallery (In-Memory RAM Cache matching)
public class MockFaceGallery : IFaceGallery
{
    private readonly IFaceDatabase _database;
    private sealed record Snapshot(
        List<(int PersonId, string Name, string Category, float[] Embedding)> Cache, GalleryLoadState State);
    private volatile Snapshot _snapshot = new(new(), GalleryLoadState.NotLoaded);
    public GalleryLoadState LoadState => _snapshot.State;
    private readonly object _loadSync = new();

    public MockFaceGallery(IFaceDatabase database)
    {
        _database = database;
    }

    public void Load()
    {
        lock (_loadSync)
        {
            try { LoadCore(); }
            catch { _snapshot = _snapshot with { State = GalleryLoadState.Failed }; }
        }
    }

    private void LoadCore()
    {
        if (!_database.IsAvailable) throw new InvalidOperationException("Gallery unavailable.");
        var cache = new List<(int PersonId, string Name, string Category, float[] Embedding)>();

        var persons = _database.GetPersons().ToDictionary(p => p.Id);
        var profiles = persons.Values
            .SelectMany(person => _database.GetFaceProfiles(person.Id))
            .ToDictionary(profile => profile.Id);

        var vipIds = ResolveWatchlistPersonIds("VIP");
        var blacklistIds = ResolveWatchlistPersonIds("Blacklist");

        foreach (var embedding in _database.LoadActiveEmbeddings())
        {
            if (!profiles.TryGetValue(embedding.ProfileId, out var profile) ||
                !persons.TryGetValue(profile.PersonId, out var person))
            {
                continue;
            }

            string category = blacklistIds.Contains(person.Id)
                ? PersonCategory.Blacklist
                : vipIds.Contains(person.Id)
                    ? PersonCategory.Vip
                    : PersonCategory.Normal;

            cache.Add((person.Id, person.Name, category, embedding.Embedding));
        }
        _snapshot = new(cache, cache.Count == 0 ? GalleryLoadState.Empty : GalleryLoadState.Ready);
    }

    public FaceMatch Match(float[] embedding)
    {
        var snapshot = _snapshot;
        if (snapshot.State is not (GalleryLoadState.Ready or GalleryLoadState.Empty))
            throw new InvalidOperationException("Gallery unavailable.");
        if (snapshot.Cache.Count == 0)
            return new FaceMatch(null, "Unknown", 0.0f, false, PersonCategory.Normal);

        int? bestPersonId = null;
        string bestName = "Unknown";
        string bestCategory = PersonCategory.Normal;
        double bestSim = -1.0;

        foreach (var cached in snapshot.Cache)
        {
            double sim = Dot(embedding, cached.Embedding);
            if (sim > bestSim)
            {
                bestSim = sim;
                bestPersonId = cached.PersonId;
                bestName = cached.Name;
                bestCategory = cached.Category;
            }
        }

        bool isMatch = bestPersonId.HasValue && bestSim >= 0.75;
        return new FaceMatch(
            isMatch ? bestPersonId : null,
            isMatch ? bestName : "Unknown",
            bestSim,
            isMatch,
            isMatch ? bestCategory : PersonCategory.Normal,
            BestCandidateId: bestPersonId);
    }

    private HashSet<int> ResolveWatchlistPersonIds(string name)
    {
        var watchlist = _database.GetWatchlists()
            .FirstOrDefault(w => w.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

        return watchlist == null
            ? new HashSet<int>()
            : _database.GetWatchlistEntries(watchlist.Id)
                .Select(entry => entry.PersonId)
                .ToHashSet();
    }

    private static double Dot(float[] a, float[] b)
    {
        double sum = 0;
        int n = Math.Min(a.Length, b.Length);
        for (int i = 0; i < n; i++)
            sum += (double)a[i] * b[i];
        return sum;
    }
}

// 5. Mock Liveness Detector
public class MockLivenessDetector : ILivenessDetector
{
    private readonly Random _rand = new();

    public bool IsAvailable => true;

    public Task<LivenessResult> VerifyLivenessAsync(byte[] imageBytes, CoreFaceDetection detection)
    {
        // 98% chance of genuine, 2% of fake spoof
        double dice = _rand.NextDouble();
        bool isLive = dice > 0.02;
        float score = isLive ? (float)(0.75 + _rand.NextDouble() * 0.25) : (float)(_rand.NextDouble() * 0.4);

        return Task.FromResult(new LivenessResult(isLive, score));
    }
}
