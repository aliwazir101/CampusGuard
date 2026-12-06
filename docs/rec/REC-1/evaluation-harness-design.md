# REC-1 Annex B: evaluation harness design

Goal: run the production recognition path offline on labelled recordings and report open-set accuracy.
Rule: no second implementation of the pipeline. The harness feeds frames to the real worker code and only observes.

## 1. Same code path

The per-frame logic lives in `CameraWorker.ProcessFrameAsync` (detect, gates, align, sharpness, embed, gallery match,
stabilizer, liveness, event persistence). The test suite already drives that method with constructed frames
(`DecodeOncePipelineTests`), and `CaptureAdmission` never fences frames whose capture epoch is 0, so offline frames
with simulated timestamps are admitted without touching the clock.

The harness is a new worker mode, next to `--anpr-benchmark`:

    CampusGuard.VisionWorker.exe --face-eval <dataset folder> [--face-eval-config <json>] [--face-eval-label <text>]
    CampusGuard.VisionWorker.exe --face-eval-validate <dataset folder>

It builds the same service container as the worker, with these overrides only:

- `DatabasePath` and `EnrollPath` point into the run's own work folder (a fresh SQLite file per run);
- no camera registry, no capture loop, no SignalR hub, no e-mail, no retention, mock hardware;
- everything else (models, thresholds, caps, gates, stabilizer settings) comes from the configuration under test.

Two small, behaviour-neutral additions to production code are needed:

1. `CameraWorker.Offline.cs` (new partial file): open an offline camera session (registers the pipeline session and the
   stabilizer epoch, exactly what the tests do by reflection), process one frame, close the session.
2. A probe sink: an optional service called once per processed frame with what the pipeline already computed
   (boxes, detection scores, gate results, sharpness, embedding, match, stabilizer state, fire flags, track id).
   `FaceRecognitionResult` gains optional `Embedding` and `Sharpness` fields that are filled only when a sink is registered.
   With no sink (production) the path is unchanged; a test proves identical events and commands.

Frames come from `OpenCvCameraAdapter` opened on the clip file: same FFmpeg decode, same quality-90 JPEG encode, same ROI
transform. The harness keeps the newest frame at each `FrameIntervalMs` tick of VIDEO time, stamps it with a simulated
UTC time (run start + clip offset + video time) and a sequence number, and processes frames in order with one consumer.
Nothing is dropped, so results are deterministic and independent of machine speed. An optional `realtime` switch drops
frames the way a saturated worker would (for the CPU-budget question in Annex C).

Each clip gets its own runtime key (fresh tracks and cooldowns) but keeps its camera NAME, so per-camera settings apply.
The gallery is enrolled by the real `OpenCvFaceGallery.Load()` from the dataset's enrollment photos, copied into
canonical `person-XXXXXXXX` folders inside the run's work folder (the loader renames folders and writes rows; the dataset
itself is never modified).

## 2. Dataset layout (under `D:\CampusGuardData\Eval\datasets\<dataset id>\`)

    subjects.csv        subject_code, enrolled (yes/no), consent_form_no, withdrawn (yes/no), attributes (beard, glasses_usual, ...)
    cameras.csv         camera_code, model, resolution, fps, codec, bitrate_kbps, lens_mm, mount_height_m, notes
    enroll\<subject_code>\<file>.jpg
    enroll.csv          file, subject_code, enroll_set (webcam | phone | ipcam), camera_code, captured_on
    clips\<camera_code>\<clip_id>.mkv
    clips.csv           clip_id, file, camera_code, subjects, protocol, distance_m, angle_deg, lighting, accessories,
                        motion, group_size, bystanders, recorded_on, notes
    segments.csv        (optional) clip_id, start_s, end_s, distance_m, angle_deg   - overrides the protocol's fixed cadence

- Subjects are codes only: `S01...` enrolled, `U01...` never enrolled. The name-to-code sheet is kept by the owner, outside the dataset.
- `subjects` in `clips.csv` is one code, or several separated by `;` for group clips.
- CSV on purpose: the interns fill it in Excel. `--face-eval-validate` checks every row, file, code and vocabulary before a run.
- A withdrawn subject is skipped by every run; `--face-eval-validate` lists the files to delete.

## 3. Path guard

The dataset and the output must be inside the evaluation root (`Evaluation:Root`, default `D:\CampusGuardData\Eval`).
The runner refuses the repo, `%TEMP%`, the live data folder, `D:\CampusGuardRuntime` and `D:\CampusGuardDevelopment`.
Tests use synthetic, non-biometric fixtures under `TestTempRoot` through an internal constructor; the command line has no bypass.

## 4. Output (under `D:\CampusGuardData\Eval\runs\<yyyyMMdd-HHmmss>-<model>-<label>\`)

    report.md             summary tables (subject codes only, no images)
    summary.csv           one row per metric at the operating point, with n and 95% interval
    det-curve.csv         FPIR, FNIR, misidentification per threshold and margin
    verification.csv      1:1 TAR at FAR 1e-3 and 1e-4, thresholds, pair counts
    breakdown-<factor>.csv  distance, angle, lighting, accessories, motion, camera, enroll_set, face size
    detection-recall.csv  recall per face-size bucket and detection cap
    time-to-first.csv     per clip: seconds and frames to the first correct known event
    gallery-stress.csv    FPIR and FNIR against gallery size
    per-clip.csv, per-probe.csv   raw rows for later analysis
    embeddings-<model>.bin  probe and template embeddings (biometric; stays here)
    config-effective.json   every threshold and gate, model name/version/SHA-256, git commit
    work\                 the run's database, Enroll copies and evidence files

## 5. Metrics

Two levels. Probe level uses every face that reached the embedder. System level uses what the stabilizer fired
and what was written to the run's `AccessLogs`.

| metric | definition | level |
|---|---|---|
| Rank-1 accuracy | enrolled-subject probes whose best-scoring person is the true one (no threshold) | probe, clip |
| FNIR (miss rate) | enrolled-subject trials not returned as the true identity under the production rule (`FaceMatcher.Decide`: threshold + margin); reported split into Unknown and wrong identity | probe, clip |
| FPIR (false match on unknowns) | trials of people not in the gallery for which any identity is returned | probe, clip |
| Sweep | FPIR/FNIR for thresholds 0.20 to 0.90 step 0.01 and margins 0, 0.03, 0.05, 0.08; operating point marked | probe |
| 1:1 TAR at FAR 1e-3, 1e-4 | every probe-template pair; threshold from the impostor quantile; interval by resampling SUBJECTS | probe |
| Detection recall by face size | single-subject clips; a frame counts when the subject is expected in view; missed frames take the size interpolated from neighbouring detections, or the segment's median; run at cap 1280 and full resolution | frame |
| Time and frames to first correct recognition | from the first detection at or above `MinFaceSizePx` to the first correct known event; median, p90, and "never" rate; also from first detection at any size | clip/track |
| System outcome per clip | correct, wrong identity, missed; for unknown subjects: false match, Unknown event, no event | clip |
| Track fragmentation | stabilizer tracks per subject appearance | clip |
| Liveness by-product | PAD pass rate on live subjects per scenario | event |
| Break-downs | every metric by distance, angle, lighting, accessories, motion, camera, enrollment set and face-size bucket, each cell with n subjects, n clips and a Wilson 95% interval; cells under 5 subjects are marked insufficient | all |

Open-set trials come from two sources: the never-enrolled `U` subjects (probe and system level), and, at probe level
only, a rotation that removes each enrolled subject from the gallery in turn and re-scores the cached embeddings with
the real decision function. Group clips are scored by set: an identity outside the clip's subject list is a false match.

Honest limits printed in every report: the number of subjects and identity pairs behind each figure; FAR 1e-4 is
"indicative" below about 30 subjects; frames of one clip are not independent trials, so intervals are computed over subjects.

## 6. Gallery-size stress (synthetic distractors, no third-party faces)

Question: how do false matches and margin-induced misses grow from tens of people to thousands?

- Distractor IDENTITIES are embeddings only. Generator: a two-parameter cone model fitted to the run's own data,
  `c = normalize(a*mu + sqrt(1-a^2)*u)`, where `mu` is the mean direction of the real identities and `u` a random unit
  vector in a subspace of effective dimension `d`. `a` and `d` are solved so that distractor-to-real impostor scores have
  the measured impostor mean and standard deviation. Templates per distractor and their spread come from the measured
  same-person template similarity.
- Validation in the report: the synthetic-vs-real impostor histogram against the real-vs-real one (KS distance).
- For N = 0, 100, 300, 1000, 3000, 10000, 30000 added identities: FPIR(N) and FNIR(N) at the operating point and across
  the sweep, by re-scoring cached probe embeddings with `FaceMatcher`.
- Also printed: the analytic curve `FPIR(N) = 1 - (1 - FMR(t))^(N*k)` from the measured per-comparison false match rate.
- Labelled as a model-based lower bound: a Gaussian tail has no siblings or lookalikes in it.

## 7. Tests (no real faces)

- Metric maths on fixed score tables: FNIR, FPIR, TAR at FAR, Wilson interval, subject bootstrap with a fixed seed.
- Manifest reader and validator: good and bad rows, unknown codes, missing files, withdrawn subjects.
- Path guard: repo, `%TEMP%`, live, runtime and development folders are refused.
- Synthetic end-to-end: a synthetic world (drawn shapes as "faces", a fake detector and embedder with known genuine and
  impostor similarities) pushed through the real `CameraWorker` offline entry; the report must reproduce the known
  rank-1, FNIR, FPIR and time-to-first values.
- Probe-sink neutrality: with and without the sink, identical commands, events and decode counts.
- Distractor generator: fitted moments match the targets; FPIR is non-decreasing in N; fixed seed gives identical output.
- Real models on synthetic frames: the mode runs, finds no faces and writes an empty but valid report.

## 8. Cost of a full run

About 6.7 processed frames per second of video. On the dev laptop a 4 MP frame costs roughly 120 ms plus 15 ms per face
with SFace, so one hour of video is roughly one hour of processing (video decoding included). A detection replay cache (detections keyed by clip
hash and detector settings, served through an `IFaceDetector` wrapper) lets the second model reuse the first run's
detections; it is optional and off for the first baseline.
