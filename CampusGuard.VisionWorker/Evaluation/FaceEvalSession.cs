using CampusGuard.Core.Application.Persons;
using CampusGuard.Core.Domain.AI;
using CampusGuard.Core.Domain.Common;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;
using CampusGuard.VisionWorker.Configuration;
using CampusGuard.VisionWorker.HostedServices;

namespace CampusGuard.VisionWorker.Evaluation;

/// <summary>Settings of one evaluation run (from Evaluation:* and the command line).</summary>
public sealed class FaceEvalSessionOptions
{
    /// <summary>The run's own Enroll folder (inside the run's work folder).</summary>
    public string EnrollRoot { get; init; } = "";

    public int FrameIntervalMs { get; init; } = 150;

    /// <summary>camera_code to camera NAME (per-camera settings are keyed by name).</summary>
    public IReadOnlyDictionary<string, string> CameraNames { get; init; } = new Dictionary<string, string>();

    /// <summary>Enrollment sets used for the gallery; empty = all.</summary>
    public IReadOnlyCollection<string> EnrollSets { get; init; } = Array.Empty<string>();

    /// <summary>Simulated UTC time of the first clip.</summary>
    public DateTime StartUtc { get; init; } = DateTime.UtcNow;
}

public sealed record EvalPerson(string SubjectCode, int PersonId);

/// <summary>
/// One clip of one pass. StartUtc and EndUtc are the SIMULATED frame times;
/// the wall-clock pair is when the clip was actually played. Access logs are
/// stamped with the wall clock, so they are found by the wall-clock window.
/// </summary>
public sealed record EvalClipRun(EvalClip Clip, string CameraName, DateTime StartUtc, DateTime EndUtc, int Frames, string Error,
    DateTime WallStartUtc = default, DateTime WallEndUtc = default);

/// <summary>Everything a run observed, ready for the analysis.</summary>
public sealed class EvalRunData
{
    public required EvalDataset Dataset { get; init; }
    public List<EvalPerson> Persons { get; } = new();
    public List<string> NotInGallery { get; } = new();
    public List<GalleryTemplateVector> Templates { get; } = new();
    public EvalRecorder Recorder { get; } = new();
    public List<EvalClipRun> Clips { get; } = new();
    public List<AccessLog> AccessLogs { get; } = new();
    public int FrameIntervalMs { get; set; }
    public IReadOnlyCollection<string> EnrollSets { get; set; } = Array.Empty<string>();

    /// <summary>Wall-clock time spent playing the clips of this pass.</summary>
    public TimeSpan PlayTime { get; set; }
}

/// <summary>
/// REC-1 R3: one offline run through the REAL worker path. Enrols the
/// dataset's S subjects with the real gallery loader into the run's own
/// Enroll folder, then plays every clip, frame by frame and in order, into
/// CameraWorker.ProcessFrameAsync through the offline entry, with the probe
/// attached. Nothing here decides anything about a face.
/// </summary>
public sealed class FaceEvalSession
{
    private readonly CameraWorker _worker;
    private readonly IFaceGallery _gallery;
    private readonly IFaceDatabase _database;
    private readonly Func<IFaceDetector> _detectorFactory;
    private readonly IFaceAligner _aligner;
    private readonly Func<EvalClip, IEvalFrameSource> _frames;
    private readonly FaceEvalSessionOptions _options;
    private readonly Action<string> _log;
    // Every clip of every pass gets its own camera id (a fresh runtime key:
    // fresh tracks and cooldowns) and its own stretch of simulated time.
    private int _cameraId = 100000;
    private DateTime _nextClipStart;

    public FaceEvalSession(
        CameraWorker worker, IFaceGallery gallery, IFaceDatabase database,
        Func<IFaceDetector> detectorFactory, IFaceAligner aligner,
        Func<EvalClip, IEvalFrameSource> frames, FaceEvalSessionOptions options, Action<string>? log = null)
    {
        _worker = worker;
        _gallery = gallery;
        _database = database;
        _detectorFactory = detectorFactory;
        _aligner = aligner;
        _frames = frames;
        _options = options;
        _log = log ?? (_ => { });
        _nextClipStart = options.StartUtc;
    }

    public async Task<EvalRunData> RunAsync(EvalDataset dataset, CancellationToken cancellationToken = default) =>
        (await RunPassesAsync(dataset, new Action?[] { null }, cancellationToken))[0];

    /// <summary>
    /// REC-1 R4: enrols once, then plays every clip once per entry of
    /// <paramref name="beforePass"/>, calling the entry first (it switches the
    /// setting under comparison). All passes see the same gallery, the same
    /// frames and the same order; only what the entry changed differs.
    /// </summary>
    public async Task<IReadOnlyList<EvalRunData>> RunPassesAsync(
        EvalDataset dataset, IReadOnlyList<Action?> beforePass, CancellationToken cancellationToken = default)
    {
        if (!dataset.IsValid) throw new InvalidOperationException("The dataset has errors; run --face-eval-validate.");
        if (_gallery is not IFaceGalleryTemplateSnapshot snapshot)
            throw new InvalidOperationException("The gallery cannot expose its templates.");
        if (beforePass.Count == 0) throw new ArgumentException("At least one pass is needed.", nameof(beforePass));

        var passes = new List<EvalRunData>();
        for (int pass = 0; pass < beforePass.Count; pass++)
        {
            var data = new EvalRunData
            {
                Dataset = dataset, FrameIntervalMs = _options.FrameIntervalMs, EnrollSets = _options.EnrollSets
            };
            if (pass == 0)
                Enrol(dataset, data, snapshot);
            else
            {
                data.Persons.AddRange(passes[0].Persons);
                data.NotInGallery.AddRange(passes[0].NotInGallery);
                data.Templates.AddRange(passes[0].Templates);
            }

            beforePass[pass]?.Invoke();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            await PlayAsync(dataset, data, cancellationToken);
            data.PlayTime = clock.Elapsed;
            passes.Add(data);
        }
        return passes;
    }

    private async Task PlayAsync(EvalDataset dataset, EvalRunData data, CancellationToken cancellationToken)
    {
        _worker.BeginOfflineEvaluation(data.Recorder);
        // One detector for the run, as one camera consumer has one (not thread-safe).
        // Its owner (the service container or the test) disposes it.
        var faceDetector = _detectorFactory();

        DateTime passWallStart = DateTime.UtcNow;
        DateTime clipStart = _nextClipStart;
        foreach (var clip in dataset.Clips.OrderBy(c => c.ClipId, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            string cameraName = _options.CameraNames.TryGetValue(clip.CameraCode, out var name) && !string.IsNullOrWhiteSpace(name)
                ? name : clip.CameraCode;
            var camera = new CameraConfig { Id = ++_cameraId, Name = cameraName, Purpose = "Face", Enabled = true };
            string key = _worker.OpenOfflineSession(camera, 1);
            data.Recorder.BeginClip(clip.ClipId);
            int frames = 0;
            double lastSeconds = 0;
            string error = "";
            DateTime wallStart = DateTime.UtcNow;
            try
            {
                using var source = _frames(clip);
                foreach (var frame in source.Frames(_options.FrameIntervalMs))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    data.Recorder.Expect(frame.Sequence, frame.VideoSeconds);
                    var task = new CameraFrameTask(
                        cameraName, "Entry", "Face", frame.Jpeg, clipStart.AddSeconds(frame.VideoSeconds),
                        CameraOperationalPurpose.Observation, false, key, 1, frame.Sequence);
                    await _worker.ProcessOfflineFrameAsync(task, faceDetector, _aligner, cancellationToken);
                    frames++;
                    lastSeconds = frame.VideoSeconds;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                error = ex.GetType().Name;
                _log($"Clip {clip.ClipId}: stopped ({error}).");
            }
            finally
            {
                _worker.CloseOfflineSession(key);
            }

            DateTime end = clipStart.AddSeconds(lastSeconds + 1);
            data.Clips.Add(new EvalClipRun(clip, cameraName, clipStart, end, frames, error, wallStart, DateTime.UtcNow));
            _log($"Clip {clip.ClipId}: {frames} frames.");
            // Clips never share a time window: cooldowns and access-log windows stay apart.
            clipStart = end.AddHours(1) > clipStart.AddHours(2) ? end.AddHours(1) : clipStart.AddHours(2);
        }

        _nextClipStart = clipStart;
        // The handler stamps an access log with the wall clock, not the frame's simulated time.
        if (data.Clips.Count > 0)
            data.AccessLogs.AddRange(_database.GetAccessLogsInRange(passWallStart, DateTime.UtcNow.AddSeconds(1), includeSimulated: true));
    }

    private void Enrol(EvalDataset dataset, EvalRunData data, IFaceGalleryTemplateSnapshot snapshot)
    {
        Directory.CreateDirectory(_options.EnrollRoot);
        var sets = _options.EnrollSets.Count == 0 ? null : _options.EnrollSets.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var folders = new Dictionary<int, string>();

        foreach (var subject in dataset.Subjects.Where(s => s.Enrolled && !s.Withdrawn).OrderBy(s => s.Code, StringComparer.Ordinal))
        {
            var photos = dataset.Enroll
                .Where(e => e.SubjectCode == subject.Code && (sets == null || sets.Contains(e.EnrollSet)))
                .ToList();
            if (photos.Count == 0)
            {
                data.NotInGallery.Add(subject.Code);
                continue;
            }

            int id = _database.SavePerson(new Person
            {
                Name = subject.Code, RegistrationNo = subject.Code, Status = "Active", PersonType = "Student",
                ValidFrom = DateTime.UtcNow.AddYears(-1), ValidTo = DateTime.UtcNow.AddYears(10)
            });
            string folder = Path.Combine(_options.EnrollRoot, EnrollmentFolderIdentity.Build(id, subject.Code, PersonCategory.Normal));
            Directory.CreateDirectory(folder);
            int n = 0;
            foreach (var photo in photos)
                File.Copy(dataset.FullPath(photo.File), Path.Combine(folder, $"{++n:D3}_{Path.GetFileName(photo.File)}"), overwrite: false);
            folders[id] = folder;
            data.Persons.Add(new EvalPerson(subject.Code, id));
        }

        // The real loader; a subject without a usable template would turn every
        // match into a coverage review, so it leaves the gallery (and the run).
        for (int attempt = 0; attempt < 3; attempt++)
        {
            _gallery.Load();
            var covered = snapshot.GetTemplateSnapshot().Select(t => t.PersonId).ToHashSet();
            var uncovered = data.Persons
                .Where(p => !covered.Contains(p.PersonId) || (_gallery.Health.UncoveredPersonIds?.Contains(p.PersonId) ?? false))
                .ToList();
            if (uncovered.Count == 0) break;
            foreach (var person in uncovered)
            {
                _log($"{person.SubjectCode}: no usable enrollment template; left out of this run.");
                data.Persons.Remove(person);
                data.NotInGallery.Add(person.SubjectCode);
                // Its photos were copied a moment ago: the delete retries briefly, inside the run's Enroll only.
                if (folders.TryGetValue(person.PersonId, out var folder))
                    EvalScratchDelete.DeleteFolder(_options.EnrollRoot, folder, _log);
                _database.DeletePerson(person.PersonId);
            }
        }

        data.Templates.AddRange(snapshot.GetTemplateSnapshot().Where(t => data.Persons.Any(p => p.PersonId == t.PersonId)));
    }
}
