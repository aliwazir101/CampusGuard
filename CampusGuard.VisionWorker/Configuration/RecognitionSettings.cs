namespace CampusGuard.VisionWorker.Configuration;

public class RecognitionSettings
{
    /// <summary>Configuration section name in appsettings.json.</summary>
    public const string SectionName = "RecognitionSettings";

    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Enrollment folder: canonical folders begin with the stable PersonId
    /// (for example "person-00000042 - Display Name") and contain that
    /// person's face images. Relative paths resolve against the exe folder.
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
    /// Save the original full camera frame beside every saved unknown-face
    /// crop. The paired file is named unknown_full_*.jpg and is linked by
    /// UnknownEvidenceFiles without changing the database schema.
    /// </summary>
    public bool SaveUnknownFullFrames { get; set; } = true;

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
    /// recognition (filters blurred / partial faces). OPS-2 (D19): YuNet's own
    /// score threshold too (it was hard-coded 0.8), so 0.8 everywhere keeps
    /// detection unchanged. Outside 0.5 to 0.99: a startup warning, then 0.8
    /// (FaceDetectionThreshold).
    /// </summary>
    public double MinDetectionScore { get; set; } = 0.8;

    /// <summary>
    /// R1: consecutive confirming frames a track needs before a KNOWN
    /// match fires an event (Unknowns already had UnknownConfirmSeconds;
    /// known matches previously fired on a single frame). 1 = legacy.
    /// </summary>
    public int KnownConfirmFrames { get; set; } = 2;

    /// <summary>
    /// R1: minimum Laplacian variance of the ALIGNED 112x112 face crop.
    /// Below this the crop is treated as motion-blurred: no embedding is
    /// computed and the face counts as LowQuality (never a false Unknown
    /// event). 0 disables. Typical sharp gate crops sit well above 100.
    /// </summary>
    public double MinAlignedSharpness { get; set; } = 40.0;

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

    /// <summary>
    /// REC-1 R4: per-track embedding fusion. While a face track's frames all
    /// point at the same gallery candidate, the best-quality embeddings of
    /// the last TrackFusionWindowSeconds (at most TrackFusionMaxFrames) are
    /// combined into a quality-weighted, L2-normalised mean and matched with
    /// the SAME threshold, margin and review rules. The fused decision is
    /// used only when the buffer holds at least TrackFusionMinFrames frames;
    /// otherwise the single-frame decision stands. A frame whose best
    /// candidate differs empties the buffer. Off by default: averaging raises
    /// impostor scores as well as genuine ones, so it stays off until the
    /// evaluation harness has measured FPIR with it (docs/rec/EVALUATION.md).
    /// </summary>
    public bool TrackFusionEnabled { get; set; } = false;

    /// <summary>R4: most embeddings fused per decision (the best by quality).</summary>
    public int TrackFusionMaxFrames { get; set; } = 5;

    /// <summary>R4: only frames this recent are fused.</summary>
    public double TrackFusionWindowSeconds { get; set; } = 2.0;

    /// <summary>R4: below this many buffered frames the single-frame decision is used (never under 2).</summary>
    public int TrackFusionMinFrames { get; set; } = 3;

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

    /// <summary>
    /// OPS-2: camera-specific ANPR-only plate search areas keyed by camera Id
    /// as text (Cameras.Id, the "Camera #" on the Cameras page), for example
    /// { "2": { "X": 0.30, ... } }. Unlike CameraRoi, this crop is applied only
    /// inside the plate detector; face recognition, evidence frames, clips and
    /// the dashboard stream remain full-frame. An Id entry wins over a name
    /// entry, also when it is disabled (that camera then searches the full
    /// frame). Empty by default: no camera gets a search area unless the live
    /// config gives it one. docs/DEPLOYMENT.md keeps the U20.7 "Office"
    /// calibration as a starting point.
    /// </summary>
    public Dictionary<string, AnprRoiRegion> AnprCameraRoiById { get; set; } = new();

    /// <summary>
    /// U20.7, deprecated by AnprCameraRoiById: plate search areas keyed by
    /// camera NAME, case-insensitively. A short key such as "Gate" also
    /// matches a decorated runtime label beginning "Gate [", and "*" is a final
    /// fallback. Applied only when the camera has no Id entry; one startup note
    /// per key. Empty by default since OPS-2 (the "Office" default matched no
    /// camera and would have applied to any camera later given that name).
    /// </summary>
    public Dictionary<string, AnprRoiRegion> AnprCameraRoi { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Save one full-frame diagnostic overlay per configured camera/run,
    /// proving the exact ANPR detector region before OCR tuning begins.
    /// </summary>
    public bool AnprRoiSaveOverlay { get; set; } = true;

    /// <summary>
    /// U20.1.2: reject geometrically impossible LPD-YuNet candidates before
    /// CRNN or PP-OCRv6 inference. This removes the observed wall/sky crops
    /// while preserving normal close and distant plates.
    /// </summary>
    public bool AnprCandidateIntegrityEnabled { get; set; } = true;

    /// <summary>Absolute minimum candidate width after frame clamping.</summary>
    public int AnprCandidateMinimumWidthPixels { get; set; } = 40;

    /// <summary>Absolute minimum candidate height after frame clamping.</summary>
    public int AnprCandidateMinimumHeightPixels { get; set; } = 12;

    /// <summary>Maximum candidate width as a fraction of frame width.</summary>
    public double AnprCandidateMaximumWidthRatio { get; set; } = 0.45;

    /// <summary>Maximum candidate height as a fraction of frame height.</summary>
    public double AnprCandidateMaximumHeightRatio { get; set; } = 0.20;

    /// <summary>
    /// Maximum candidate box area as a fraction of the full frame. The live
    /// false positives occupied 8-12%; real plates normally stay far below 5%.
    /// </summary>
    public double AnprCandidateMaximumFrameAreaRatio { get; set; } = 0.05;

    /// <summary>Minimum width/height ratio, including compact two-line plates.</summary>
    public double AnprCandidateMinimumAspectRatio { get; set; } = 1.50;

    /// <summary>Maximum width/height ratio for a plausible plate candidate.</summary>
    public double AnprCandidateMaximumAspectRatio { get; set; } = 7.50;

    /// <summary>
    /// Candidate center must be at or below this normalized frame Y. A value
    /// of 0.25 rejects sky/roof detections but keeps normal gate-camera plates.
    /// Set to 0 to disable the vertical ROI floor for unusual installations.
    /// </summary>
    public double AnprCandidateMinimumCenterYRatio { get; set; } = 0.25;

    /// <summary>Allowed corner overshoot beyond the frame, as a frame fraction.</summary>
    public double AnprCandidateCornerToleranceRatio { get; set; } = 0.03;

    /// <summary>
    /// Minimum perspective quad area divided by its bounding-box area. Tiny or
    /// self-collapsed quads are detector artifacts and are unsafe for OCR.
    /// </summary>
    public double AnprCandidateMinimumQuadToBoxAreaRatio { get; set; } = 0.20;

    /// <summary>Save a rate-limited full-frame overlay for rejected candidates.</summary>
    public bool AnprCandidateSaveRejectedOverlays { get; set; } = true;

    /// <summary>Minimum seconds between rejected-candidate overlays per camera.</summary>
    public double AnprCandidateRejectedOverlayIntervalSeconds { get; set; } = 2.0;

    /// <summary>Minimum seconds between two plate events on the same camera.</summary>
    public double PlateEventCooldownSeconds { get; set; } = 15;

    /// <summary>
    /// R1: short per-camera floor between plate events, absorbing
    /// frame-burst rereads while letting a DIFFERENT car through - the
    /// full cooldown above is now keyed per (camera, plate text).
    /// </summary>
    public double PlateSameCameraFloorSeconds { get; set; } = 2.0;

    /// <summary>
    /// R1: minimum OCR sequence confidence (greedy-CTC softmax mean of
    /// the emitted characters) before a plate read is persisted. Rejected
    /// reads never consume the cooldown. 0 disables.
    /// </summary>
    public double PlateMinReadConfidence { get; set; } = 0.35;

    /// <summary>
    /// A plate read shorter than this many characters is discarded as
    /// noise (garbage detections on out-of-distribution frames tend to
    /// read very short or very long; genuine Pakistani plates normalize
    /// to 6-8 characters).
    /// </summary>
    public int PlateMinReadLength { get; set; } = 4;

    /// <summary>U19: number of recent reads required before ANPR may emit an event.</summary>
    public int PlateConsensusMinimumSamples { get; set; } = 5;

    /// <summary>U19: minimum similar candidates supporting the accepted text.</summary>
    public int PlateConsensusMinimumSupport { get; set; } = 3;

    /// <summary>U19: minimum fraction of the rolling sample window supporting the winner.</summary>
    public double PlateConsensusMinimumSupportRatio { get; set; } = 0.60;

    /// <summary>U19: seconds for which recent OCR candidates remain eligible.</summary>
    public double PlateConsensusWindowSeconds { get; set; } = 8.0;

    /// <summary>U19: maximum edit distance used to group noisy reads of one plate.</summary>
    public int PlateConsensusMaximumEditDistance { get; set; } = 1;

    /// <summary>U19: suppress a stationary plate and close OCR variants after acceptance.</summary>
    public double PlateConsensusDuplicateCooldownSeconds { get; set; } = 45.0;

    /// <summary>
    /// U19.3: sustained time with no credible plate detection before the
    /// canonical active-vehicle track is closed. While a plate remains in
    /// view, confusion-equivalent rereads stay suppressed indefinitely; a
    /// new event is allowed only after this leave interval and re-entry.
    /// </summary>
    public double PlateTrackLeaveSeconds { get; set; } = 12.0;

    /// <summary>
    /// U19.4: consensus-level glyph inspections required before an O/Q
    /// character decision may be finalized. A single crop can never rewrite
    /// O to Q.
    /// </summary>
    public int PlateGlyphVoteMinimumSamples { get; set; } = 5;

    /// <summary>U19.4: minimum positive Q-tail observations in the vote window.</summary>
    public int PlateGlyphVoteMinimumQVotes { get; set; } = 4;

    /// <summary>U19.4: minimum fraction of all glyph observations voting Q.</summary>
    public double PlateGlyphVoteMinimumQRatio { get; set; } = 0.75;

    /// <summary>
    /// U19.4: minimum average strength of the positive Q-tail observations.
    /// Runtime BQE-469 evidence clustered around 0.50-0.68; requiring 0.50
    /// keeps that genuine Q while rejecting weak one-frame artifacts.
    /// </summary>
    public double PlateGlyphVoteMinimumAverageQStrength { get; set; } = 0.50;

    /// <summary>
    /// U20: enable PP-OCRv6 ONNX recognition in diagnostic shadow mode.
    /// Shadow output is logged/audited but never changes operational events.
    /// Missing model assets degrade safely to disabled shadow mode.
    /// </summary>
    public bool AnprPaddleShadowEnabled { get; set; } = true;

    /// <summary>Relative to the worker output folder unless absolute.</summary>
    public string AnprPaddleShadowModelPath { get; set; } =
        "AI/PP-OCRv6/PP-OCRv6_rec_small.onnx";

    /// <summary>Matching PP-OCRv6 dictionary; decoder supports blank + dictionary + space.</summary>
    public string AnprPaddleShadowDictionaryPath { get; set; } =
        "AI/PP-OCRv6/ppocrv6_dict.txt";

    /// <summary>PP-OCRv6 recognition input height.</summary>
    public int AnprPaddleShadowInputHeight { get; set; } = 48;

    /// <summary>Maximum padded/dynamic input width for plate crops.</summary>
    public int AnprPaddleShadowMaxWidth { get; set; } = 320;

    /// <summary>CPU threads used by the shared ONNX Runtime session.</summary>
    public int AnprPaddleShadowIntraOpThreads { get; set; } = 2;

    /// <summary>
    /// U20.1.5: evaluate original, CLAHE, gamma, inverted, adaptive and
    /// top-hat variants in shadow mode. This never changes operational ANPR.
    /// </summary>
    public bool AnprPaddleShadowPreprocessingEnsembleEnabled { get; set; } = true;

    /// <summary>Minimum exact preprocessing-variant votes for a shadow result.</summary>
    public int AnprPaddleShadowEnsembleMinimumVotes { get; set; } = 2;

    /// <summary>Minimum average PP-OCR confidence across agreeing variants.</summary>
    public double AnprPaddleShadowEnsembleMinimumAverageConfidence { get; set; } = 0.25;

    /// <summary>
    /// Reject diagnostic hallucinations that do not contain at least one
    /// ASCII letter and one digit, for example a lone "1" or "A".
    /// </summary>
    public bool AnprPaddleShadowEnsembleRequireLetterAndDigit { get; set; } = true;

    /// <summary>Append one JSONL comparison for each accepted vehicle track.</summary>
    public bool AnprPaddleShadowWriteAudit { get; set; } = true;

    /// <summary>
    /// U20.1.1: run the PP-OCR shadow reader on a rate-limited detector crop
    /// even when the production CRNN returned blank/short/low-confidence text.
    /// This is diagnostic-only and cannot enter consensus or persistence.
    /// </summary>
    public bool AnprPaddleShadowEveryCropDiagnosticsEnabled { get; set; } = true;

    /// <summary>Minimum seconds between diagnostic shadow reads per camera.</summary>
    public double AnprPaddleShadowDiagnosticIntervalSeconds { get; set; } = 2.0;

    /// <summary>
    /// Save each rate-limited detector crop under Data\anpr-shadow\crops so
    /// detector framing, contrast and OCR failures can be inspected directly.
    /// </summary>
    public bool AnprPaddleShadowSaveDiagnosticCrops { get; set; } = true;

    /// <summary>
    /// U20.3: allow PP-OCRv6 to replace the CRNN candidate only after strict
    /// exact multi-variant and multi-frame confirmation. Missing/weak shadow
    /// evidence never weakens an otherwise plausible CRNN plate.
    /// </summary>
    public bool AnprPaddlePromotionEnabled { get; set; } = true;

    /// <summary>Minimum exact ensemble variants supporting a promotable read.</summary>
    public int AnprPaddlePromotionMinimumVariantVotes { get; set; } = 4;

    /// <summary>Minimum average PP-OCR confidence for a promotable read.</summary>
    public double AnprPaddlePromotionMinimumConfidence { get; set; } = 0.85;

    /// <summary>Independent frames required with the exact same PP-OCR text.</summary>
    public int AnprPaddlePromotionMinimumFrameConfirmations { get; set; } = 2;

    /// <summary>Seconds strong PP-OCR frame evidence remains eligible.</summary>
    public double AnprPaddlePromotionObservationWindowSeconds { get; set; } = 6.0;

    /// <summary>Minimum interval between expensive production-promotion reads.</summary>
    public double AnprPaddlePromotionEvaluationIntervalSeconds { get; set; } = 0.75;

    /// <summary>Fail-closed minimum normalized operational plate length.</summary>
    public int AnprOperationalPlateMinimumLength { get; set; } = 6;

    /// <summary>Fail-closed maximum normalized operational plate length.</summary>
    public int AnprOperationalPlateMaximumLength { get; set; } = 8;

    /// <summary>
    /// When true, an all-letter/all-digit/partial CRNN result cannot create an
    /// event. A strict PP-OCR promotion or a later valid CRNN consensus is
    /// required, preventing values such as CZPZ from reaching watchlists.
    /// </summary>
    public bool AnprRejectStructurallyInvalidOperationalPlate { get; set; } = true;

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

    /// <summary>
    /// Per-camera digital crop-zoom (region of interest). For a FIXED
    /// wide-view camera whose subjects sit small and far, restrict
    /// detection to a sub-rectangle of the frame and optionally upscale
    /// it, so faces and plates occupy more pixels and clear the size
    /// gates. Keyed by camera NAME (exactly as shown on the Cameras
    /// page). A camera with no entry - or Enabled=false - is processed
    /// full-frame, unchanged. This cannot add detail the lens never
    /// captured; it rescues "somewhat small", not "tiny / very far".
    /// </summary>
    public Dictionary<string, RoiRegion> CameraRoi { get; set; } = new();

    /// <summary>
    /// PERF-1: cap on the face DETECTOR input long side, in pixels, for every
    /// camera without its own entry below. 0 = detect at native resolution
    /// (legacy behaviour). Values of 320 or more downscale the frame for
    /// detection only - alignment, sharpness, liveness, embedding and
    /// evidence crops still use the full-resolution frame, so recognition
    /// quality is unchanged while detection cost falls with the pixel count.
    /// Smaller faces shrink with the frame: consult the PERF-1 size-floor
    /// table before lowering this. Values between 1 and 319, or below 0,
    /// are rejected at startup with one warning and treated as 0.
    /// </summary>
    public int FaceDetectionMaxSidePx { get; set; } = 0;

    /// <summary>
    /// OPS-2 (D20): per-camera override of FaceDetectionMaxSidePx, keyed by
    /// camera Id as text (Cameras.Id, the "Camera #" on the Cameras page), for
    /// example { "1": 1280 }. Wins over a name entry and survives a rename.
    /// Meant for the live config, not the repo defaults. A key that is not a
    /// whole number above 0, or an Id no loaded camera has, logs one startup
    /// warning; an invalid value is skipped with a warning.
    /// </summary>
    public Dictionary<string, int> CameraFaceDetectionMaxSidePxById { get; set; } = new();

    /// <summary>
    /// PERF-1, deprecated by CameraFaceDetectionMaxSidePxById: per-camera
    /// override keyed by camera NAME (case-insensitive). A rename on the
    /// dashboard drops it, and a name containing ':' (the configuration
    /// separator) cannot be written at all. Still applied after the Id form,
    /// with one startup note per key. A key that matches no loaded camera logs
    /// one startup warning; an invalid value falls back to the global value.
    /// </summary>
    public Dictionary<string, int> CameraFaceDetectionMaxSidePx { get; set; } = new();
}

/// <summary>One camera's crop-zoom region. Coordinates are fractions of the frame (0..1).</summary>
public class RoiRegion
{
    public bool Enabled { get; set; } = true;
    public double X { get; set; }            // left edge, 0..1
    public double Y { get; set; }            // top edge, 0..1
    public double W { get; set; } = 1.0;     // width, 0..1
    public double H { get; set; } = 1.0;     // height, 0..1
    public double Zoom { get; set; } = 1.0;  // upscale factor applied to the crop
}

/// <summary>
/// One camera's ANPR-only detector region. Coordinates are fractions of the
/// frame (0..1). Zoom upscales the trusted lane crop before LPD-YuNet; the
/// detector result is mapped back to full-frame coordinates before integrity,
/// OCR, evidence and overlays. DetectorConfidenceThreshold applies only inside
/// this trusted ROI, leaving the global ANPR threshold unchanged elsewhere.
/// </summary>
public class AnprRoiRegion
{
    public bool Enabled { get; set; } = true;
    public double X { get; set; }
    public double Y { get; set; }
    public double W { get; set; } = 1.0;
    public double H { get; set; } = 1.0;
    public double Zoom { get; set; } = 1.0;
    public double DetectorConfidenceThreshold { get; set; } = 0.0;
}

