namespace CampusGuard.VisionWorker.Configuration;

public class RecognitionSettings
{
    /// <summary>Configuration section name in appsettings.json.</summary>
    public const string SectionName = "RecognitionSettings";

    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Enrollment folder: one sub-folder per person, containing that
    /// person's face images (jpg/jpeg/png/bmp). Relative paths resolve
    /// against the exe folder.
    /// </summary>
    public string EnrollPath { get; set; } = "Enroll";

    /// <summary>
    /// Cosine similarity threshold for a positive match. 0.363 is
    /// OpenCV's generic web-photo number; with same-camera --enroll
    /// photos, genuine scores sit around 0.7+ while borderline
    /// lookalikes (e.g. family members) peak near 0.35, so 0.50 is
    /// the calibrated default. Raise toward 0.55 to be stricter,
    /// lower only if genuine users show red with good enrollment.
    /// </summary>
    public double MatchThreshold { get; set; } = 0.50;

    /// <summary>
    /// SQLite database file for persons, cached embeddings and
    /// recognition events. Relative paths resolve against the exe
    /// folder.
    /// </summary>
    public string DatabasePath { get; set; } = "Data/facerec.db";

    /// <summary>
    /// Minimum seconds between two recorded events for the same person
    /// (or for consecutive Unknown faces). Prevents event flooding
    /// while someone stands in front of the camera.
    /// </summary>
    public int EventCooldownSeconds { get; set; } = 30;

    /// <summary>
    /// Save a cropped snapshot of every Unknown-face event under
    /// [database folder]\unknown for later review.
    /// </summary>
    public bool SaveUnknownSnapshots { get; set; } = true;

    /// <summary>
    /// Save the live camera face crop whenever a known person match event
    /// is recorded. Camera Matches uses this real event image beside the
    /// enrolled profile photo. One image is written per stabilizer-approved
    /// event, not per frame, so normal camera processing is not flooded.
    /// </summary>
    public bool SaveMatchSnapshots { get; set; } = true;

    /// <summary>
    /// Faces smaller than this (min of width/height, in pixels) are
    /// not passed to recognition - tiny crops produce unreliable
    /// embeddings.
    /// </summary>
    public int MinFaceSizePx { get; set; } = 80;

    /// <summary>
    /// Minimum YuNet detection score before a face is passed to
    /// recognition (filters blurred / partial faces).
    /// </summary>
    public double MinDetectionScore { get; set; } = 0.90;

    /// <summary>
    /// After a positive match, the identity is held on screen for
    /// this many seconds through momentary dips (blur, off-angle)
    /// instead of flickering to Unknown.
    /// </summary>
    public double IdentityHoldSeconds { get; set; } = 2.0;

    /// <summary>
    /// A face must stay unrecognized this long before an Unknown
    /// event is recorded - a single bad frame is not an intruder.
    /// </summary>
    public double UnknownConfirmSeconds { get; set; } = 1.5;

    /// <summary>Photos captured per person by --enroll mode.</summary>
    public int EnrollCaptureCount { get; set; } = 5;

    /// <summary>Record short video clips around alert events.</summary>
    public bool ClipsEnabled { get; set; } = true;

    /// <summary>Seconds of video kept BEFORE the event moment.</summary>
    public double ClipPreSeconds { get; set; } = 8;

    /// <summary>Seconds recorded AFTER the event moment.</summary>
    public double ClipPostSeconds { get; set; } = 8;

    /// <summary>Minimum seconds between two clips from one camera.</summary>
    public double ClipCooldownSeconds { get; set; } = 20;

    /// <summary>Record a clip when an Unknown-face event fires.</summary>
    public bool ClipOnUnknown { get; set; } = false;

    /// <summary>Record a clip when a Blacklist person is recognized.</summary>
    public bool ClipOnBlacklist { get; set; } = true;

    /// <summary>
    /// License-plate detection confidence threshold (LPD-YuNet).
    /// Validated against Pakistani plate samples at 0.60.
    /// </summary>
    public float AnprConfThreshold { get; set; } = 0.60f;

    /// <summary>Minimum seconds between two plate events on the same camera.</summary>
    public double PlateEventCooldownSeconds { get; set; } = 15;

    /// <summary>
    /// A plate read shorter than this many characters is discarded as
    /// noise (garbage detections on out-of-distribution frames tend to
    /// read very short or very long; genuine Pakistani plates normalize
    /// to 6-8 characters).
    /// </summary>
    public int PlateMinReadLength { get; set; } = 4;

    /// <summary>Record a clip when a Blacklisted plate is read.</summary>
    public bool ClipOnPlateBlacklist { get; set; } = true;

    /// <summary>
    /// Save a cropped image of every plate that fires an event, under
    /// [database folder]\plates, with the OCR read and score in the
    /// filename. Diagnostic tool for tuning the OCR on real Pakistani
    /// plates (collect samples with a live camera, then replay them via
    /// --anpr-test). Turn OFF after collecting - one image per event.
    /// </summary>
    public bool SavePlateCrops { get; set; } = false;

    /// <summary>
    /// When a plate read has no EXACT watchlist match, try a close
    /// (edit-distance) match instead - OCR on a real gate frame can be
    /// off by a character or two (confirmed live: a clean Balochistan
    /// plate 'AB1234' read as 'ABA1234', distance 1). An exact-only
    /// lookup would let a blacklisted plate straight through on any
    /// OCR noise.
    /// </summary>
    public bool PlateFuzzyMatchEnabled { get; set; } = true;

    /// <summary>
    /// Maximum edit distance (character insertions/substitutions/
    /// deletions) for a fuzzy plate match. Kept conservative (1) by
    /// default: this trades a small amount of missed-fuzzy-match risk
    /// against not casting too wide a net on short plate strings.
    /// </summary>
    public int PlateFuzzyMatchMaxDistance { get; set; } = 1;

    /// <summary>
    /// Fuzzy matching only applies when the READ is at least this many
    /// characters. A short garbage read (e.g. 4-char noise off a
    /// two-line plate) has a much looser effective tolerance at a
    /// fixed edit distance - distance 1 on 4 characters is a 25%
    /// difference, vs ~15% on a real 6-7 character plate - so short
    /// reads require an EXACT match; only longer, plate-length reads
    /// get the fuzzy allowance.
    /// </summary>
    public int PlateFuzzyMatchMinLength { get; set; } = 6;

    /// <summary>
    /// How often (seconds) the worker re-reads the plate watchlist from
    /// the database. The Vehicles page edits the table from the web
    /// process, so a short poll replaces the old JSON file watcher.
    /// Clamped to a 5-second minimum.
    /// </summary>
    public int PlateWatchlistRefreshSeconds { get; set; } = 30;

    /// <summary>
    /// Master switch for passive liveness / anti-spoofing (MiniFASNet
    /// dual-model PAD). Runs once per stabilizer-approved face EVENT -
    /// never per frame - so the CPU cost is negligible. When off (or
    /// when the model files are missing) events record liveness as
    /// not-checked; a verdict is never invented.
    /// </summary>
    public bool LivenessEnabled { get; set; } = true;

    /// <summary>
    /// "Log" (default): failed checks are recorded, badged on the
    /// dashboard and alerted, but decisions are untouched - the safe
    /// pilot mode while thresholds settle on real cameras. "Enforce":
    /// a FAILED check on a known-person match downgrades the decision
    /// to Reject (unknown faces already sit at Review).
    /// </summary>
    public string LivenessMode { get; set; } = "Log";

    /// <summary>
    /// Minimum averaged genuine-probability (0..1) for a face to count
    /// as live. Calibrated on the official labeled samples: genuine
    /// scores ~1.0, print/screen spoofs 0.00-0.23, so 0.55 leaves wide
    /// margin both ways. Raise toward 0.7 only if real spoof attempts
    /// score high on the gate cameras.
    /// </summary>
    public double LivenessThreshold { get; set; } = 0.55;

    /// <summary>
    /// Faces smaller than this (min of width/height, px) skip the
    /// liveness check and record not-checked - PAD verdicts on tiny
    /// crops are noise, and honesty beats guessing.
    /// </summary>
    public int LivenessMinFacePx { get; set; } = 80;
}
