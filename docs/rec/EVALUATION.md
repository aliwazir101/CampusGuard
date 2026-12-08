# Face recognition evaluation harness (REC-1 R3)

Measures open-set accuracy of the production face pipeline on labelled recordings. Design: Annex B
(`docs/rec/REC-1/evaluation-harness-design.md`). Collecting the data: `docs/rec/DATA-COLLECTION.md`.

## Rules

- Data and results live only under `D:\CampusGuardData\Eval\` (`Evaluation:Root`). The harness refuses the
  repository, `%TEMP%`, the configured live data folder, `D:\CampusGuardRuntime`, `D:\CampusGuardDevelopment` and
  `D:\CGTmp`; the command line has no bypass.
- Reports name subjects by code only. `embeddings-<model>.bin` and the run's `work\` folder (a copy of the enrolment
  photos and the run's database) are biometric: they stay in the run folder. When a subject withdraws, delete their
  dataset files (`--face-eval-validate` lists them) and every run folder made with them.
- A run never touches a camera, the hub, e-mail, the Event Log or retention, and never the live database.

## Commands

Build first (`dotnet build CampusGuard.slnx`), then from the Worker's output folder:

    CampusGuard.VisionWorker.exe --face-eval-validate D:\CampusGuardData\Eval\datasets\<dataset>
    CampusGuard.VisionWorker.exe --face-eval D:\CampusGuardData\Eval\datasets\<dataset> [--face-eval-config <json>] [--face-eval-label <text>] [--face-eval-compare fusion]

`--face-eval-validate` checks every row, code, file and vocabulary and lists the files of withdrawn subjects; it builds
no host and writes nothing. Exit code 0 = valid, 2 = errors or a refused path.

`--face-eval-compare fusion` runs the dataset twice on one gallery and compares: see "Track fusion comparison".

`--face-eval` writes `D:\CampusGuardData\Eval\Reports\<yyyyMMdd-HHmmss UTC>-<model>-<label>\`. The configuration under
test is the Worker's own (appsettings, `--runtime-config`, environment) plus the optional `--face-eval-config` JSON, so a
threshold or cap experiment is one small file, for example:

    { "RecognitionSettings": { "MatchThreshold": 0.50, "FaceDetectionMaxSidePx": 1280 },
      "CameraSettings": { "FrameIntervalMs": 150 },
      "Evaluation": { "CameraNames": { "GATE": "Main Gate", "ANPR": "ANPR" }, "EnrollSets": [ "webcam" ] } }

| key | default | meaning |
|---|---|---|
| `Evaluation:Root` | `D:\CampusGuardData\Eval` | evaluation root (base configuration only) |
| `Evaluation:CameraNames:<code>` | the code | camera NAME a clip runs under, so per-camera settings (caps, ROI) apply |
| `Evaluation:EnrollSets` | all | enrolment sets used for the gallery (`webcam`, `phone`, `ipcam`); one run per set compares them |
| `Evaluation:ModelLabel` | `sface2021dec` | model part of the run folder name |
| `Evaluation:StressMaxProbes` | 2000 | probes re-scored in the gallery-size stress |

These are forced for a run and cannot be changed: the database and Enroll folder (`work\Data\facerec.db`,
`work\Enroll`), mock hardware, SQLite, no e-mail, no Event Log source, no hub, no retention, no clips, a key ring in
`work\Keys`. The Worker's logs go to `work\Logs`.

## What a run does

1. Enrols every `S` subject that has photos in the chosen sets: a person row named by the code, photos copied into a
   canonical `person-XXXXXXXX` folder, then the real `OpenCvFaceGallery.Load()`. A subject without a usable template is
   left out of the run (and named in the report): otherwise every match would become a coverage review.
2. Plays each clip in `clip_id` order. Frames are decoded with OpenCV's FFmpeg backend and encoded with the camera
   adapter's encoder (JPEG 90); the newest frame at each `FrameIntervalMs` tick of VIDEO time is kept, nothing else is
   dropped, so a run is deterministic and independent of machine speed. Each clip has its own runtime key (fresh tracks
   and cooldowns) and a simulated time window of its own.
3. Every frame goes through `CameraWorker.ProcessFrameAsync`, the live per-frame path (detection, gates, alignment,
   sharpness, embedding, matching, stabilizer, liveness, events, access logs), through the offline entry in
   `CameraWorker.Offline.cs`. A probe copies what the pipeline computed; with no probe attached (production) the path
   is unchanged (test `Probe_IsNeutral_SameCommandsEventsAndDecodes`).
4. Probes are re-scored against the gallery's own templates with the gallery's similarity and the production
   `FaceMatcher.Decide` (threshold plus second-best margin). The report counts any disagreement with the pipeline's
   own score (expected 0).

## Outputs

| file | content |
|---|---|
| `report.md` | summary, honest limits, operating point, system outcomes, 1:1, recall, stress |
| `summary.csv` | one row per metric at the operating point, with trials, subjects and a 95% interval |
| `det-curve.csv` | FNIR (Unknown, wrong identity), FPIR (never-enrolled, rotation) and rank-1 for thresholds 0.20 to 0.90 and margins 0, 0.03, 0.05, 0.08 and the configured one |
| `verification.csv` | 1:1 TAR at FAR 1e-3 and 1e-4 from every probe-template pair, with subject-bootstrap intervals |
| `breakdown-<factor>.csv` | distance, angle, lighting, accessories, motion, camera, enroll_set, face_size: FNIR, FPIR, rank-1, clip success, Wilson intervals, cells under 5 subjects marked insufficient |
| `detection-recall.csv` | detection recall by face size |
| `time-to-first.csv` | per enrolled-subject clip: first face, first face at the size gate, first correct event |
| `gallery-stress.csv` | FPIR and FNIR with 0 to 30,000 synthetic distractor identities, and the analytic curve |
| `per-clip.csv`, `per-probe.csv` | raw rows |
| `events.csv` | every event the stabilizer fired, with time, person, score, track, the face's box, its path and the possible-bystander flag (EVAL-1; boxes only, never pixels) |
| `embeddings-<model>.bin` | templates and single-frame probe embeddings (biometric) |
| `config-effective.json` | thresholds, gates, stabilizer, track fusion, liveness, capture, model SHA-256, commit of the build |

`summary.csv` has a `fused_probes` row and `per-probe.csv` a `fused_frames` column (R4): 0 unless track fusion is on.

## Definitions

- A probe is the largest face of a frame of a single-subject clip without bystanders that reached the embedder.
  Frames of one clip are not independent trials: interval columns marked "subject bootstrap" resample subjects
  (1,000 resamples, fixed seed); the others are Wilson intervals over trials.
- FNIR: enrolled-subject probes not returned as the true identity (split into Unknown and wrong identity). FPIR:
  probes of never-enrolled subjects returned as anyone, plus a rotation that removes each enrolled subject from the
  gallery in turn and re-decides its probes. Rank-1 ignores the threshold.
- System outcome: what the stabilizer fired. Enrolled clip: correct, wrong (any event naming someone else wins),
  missed. Never-enrolled clip: false match, Unknown event, no event. Group clips are scored by set: an identity outside
  the clip's subject list is a false match.
- Time to first: from the first frame whose largest face is at or above `MinFaceSizePx` to the first correct known
  event (also from the first face at any size); never when no correct event fired.
- Distance and angle per probe: `segments.csv` when present, else the protocol's 8-second cadence from the start of
  the clip (ladder 8, 6, 4, 3, 2, 1 m; angles 0, 30, 30, 60, 60 degrees at 2 or 4 m), else the clip's columns.
- Detection recall: single-subject clips; a frame is expected between the clip's first and last detection; a missed
  frame takes the face size interpolated from its neighbours. Frames before the first or after the last detection are
  not counted, so recall at the far end of a walk is an upper bound. Run once with the pilot cap (1280) and once at
  full resolution (`FaceDetectionMaxSidePx: 0`) to compare.
- Event list (EVAL-1, `events.csv` and "Known events" in `report.md` and `comparison.md`): every event of every clip,
  bystanders or not. The harness records the detection box of every face (coordinates and size only). An event's path
  is its face followed frame to frame, backwards and forwards (the nearest face within one face width and a size factor
  of 1.5, gaps up to 2 s): an approximation of the stabilizer's track. `same_place_share` is the share of the clip's
  frames with a face at about the event face's place (centre within half a face width, size within a factor 1.5). A
  Known event on the clip's own subject with a share of 0.5 or more is listed as a possible bystander match, apart from
  the subject's own recognitions: a person seated in view all clip long scores near 1, a subject standing at one
  ladder mark about the share of the clip spent there. The flag changes no other figure: clip outcomes and time to first
  still count every correct event.
- Liveness: pass rate of the run's access logs with a liveness check, per clip. Access logs carry the wall clock, so a
  clip's logs are those written while it was played.
- Gallery stress: distractor identities are embeddings from a cone around the mean direction of the real identities,
  fitted so probe-to-distractor scores have the measured impostor mean and spread (KS distance printed). A model-based
  LOWER bound: no lookalikes. FPIR is non-decreasing in gallery size only without a margin; with a margin, a close
  distractor can also turn a wrong match into Unknown.

## Track fusion comparison (REC-1 R4)

Track fusion (`RecognitionSettings:TrackFusionEnabled`, off in the shipped configuration) decides a face from the
quality-weighted mean of its track's recent embeddings: `docs/rec/REC-1/R4-track-fusion.md`. To see what it does on
a dataset:

    CampusGuard.VisionWorker.exe --face-eval D:\CampusGuardData\Eval\datasets\<dataset> --face-eval-config D:\CampusGuardData\Eval\configs\pilot-baseline.json --face-eval-compare fusion --face-eval-label fusion

The gallery is enrolled once. Every clip is then played twice, with the flag off and with it on: same frames, same
order, fresh tracks and cooldowns for every clip of every pass. Whatever the configuration says about the flag is
ignored for this run. Output:

| file | content |
|---|---|
| `comparison.md`, `comparison.csv` | both passes side by side with the change (on minus off) and both 95% intervals |
| `fusion-off\`, `fusion-on\` | the full report of each pass (every file of the table above) |

The comparison's rows: scored probes and how many were decided from a fused embedding; genuine scores (probe against
its own identity: mean, median, 5th percentile, share at or above the threshold); impostor scores (probe against its
best OTHER identity: mean, median, 95th and 99th percentile, highest, share at or above the threshold); rank-1; FNIR
with its split; FPIR for never-enrolled subjects, rotation and both; clip outcomes; time to first correct recognition
(clips recognised, median, mean, p90, and the median change in the clips both passes recognised, with the clips only
one pass recognised listed by id); processing time per frame.

How to read it: with fusion on, a probe is scored with the embedding its decision was made from (the fused one from the
third agreeing frame of a track, else the frame's own), so FNIR and FPIR are those of the decisions actually taken.
Fusion raises impostor scores as well as genuine ones: the FPIR rows and the strong end of the impostor scores are
the price, FNIR and time to first the gain. Frames of one clip are not independent and fused embeddings share frames,
so read the intervals.

A single run with fusion on (for a threshold sweep with it, `det-curve.csv`) uses
`D:\CampusGuardData\Eval\configs\pilot-baseline-r4-fusion.json`: the pilot baseline with `TrackFusionEnabled` `true`
and nothing else changed.

## Pilot baseline

`D:\CampusGuardData\Eval\configs\pilot-baseline.json` holds the pilot's recognition and detection values (release
20261203-1433-17b0ae9: threshold 0.55, margin 0.05, min face 50 px, detection cap 1280, 150 ms, track fusion off;
detection score 0.8 since OPS-2, see below) and
the camera names `GATE` = `Main Gate`, `ANPR` = `ANPR`. It holds no camera source, key, password or path. Pass it with
`--face-eval-config`. Rebuild it when the pilot's configuration changes, and `pilot-baseline-r4-fusion.json` with it.

## Limits and later options

- Later options (Annex B, not built): a `realtime` mode that drops frames the way a saturated Worker would (for the
  CPU-budget question), and a detection replay cache so a second model reuses the first run's detections.
- `RecognitionSettings:CameraRoi` is applied by the camera capture loop, which a run does not use: a run ignores it.
  The pilot sets no face ROI today. Applying it in the clip reader is a later option.
- `MinDetectionScore` (0.5 to 0.99, else a warning and 0.8) is YuNet's own score threshold and the quality gate's since
  OPS-2. Before, YuNet had 0.8 hard-coded and a lower value changed nothing, so runs made then with 0.6 match runs
  with 0.8 now; both pilot baselines set 0.8. A lower value now returns weaker faces as well.
- The commit in `config-effective.json` is the build's; it does not flag uncommitted changes.

## Self-test without faces

The test suite runs the harness on drawn squares with a fake detector and embedder (known rank-1, FNIR, FPIR and
time-to-first) and the real models on synthetic frames. For a manual smoke run of the command line, make a dataset
with ffmpeg test patterns (no faces): one `S01` photo (`color=c=gray`), one `U01` clip
(`testsrc=duration=3:size=640x360:rate=10`, `-c:v mjpeg`, `.avi`) and the four CSV files. Expected: `S01` is left
out (no usable template), the clip has about 20 frames, no probes, and every report file is written. Delete the
dataset and the run folder afterwards.

## Cost

About 6.7 processed frames per second of video at 150 ms. On the dev laptop one hour of 4 MP video takes roughly one
hour (decode included). The re-scoring, sweep and stress add minutes, not hours.
