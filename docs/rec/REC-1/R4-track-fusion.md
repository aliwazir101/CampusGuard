# REC-1 R4: per-track embedding fusion

Status: built, OFF. `RecognitionSettings:TrackFusionEnabled` is `false` in the code default, in the shipped
`appsettings.json` and in the pilot baseline. Nothing changes for the pilot until the owner switches it on, and that
waits for the comparison on real recordings (`docs/rec/EVALUATION.md`, "Track fusion comparison").

## What it does

A weak single frame of an enrolled person (far away, slightly turned, a little blurred) often scores just under the
threshold, frame after frame. Each frame's embedding is the person's direction plus noise that differs from frame to
frame. The mean of several frames keeps the direction and averages the noise away, so its score against the right
template is higher than any single frame's.

With the flag on, each face track keeps the embeddings of its recent frames and, from the third frame on, decides
from their mean instead of the newest frame alone.

## The rules

| rule | value | setting |
|---|---|---|
| Frames kept | those of the last 2 s (hard bound 32) | `TrackFusionWindowSeconds` |
| Frames fused | the best 5 by quality (ties: newest) | `TrackFusionMaxFrames` |
| Weight of a frame | the camera-template ranking score, 1..100 | `CameraTemplateQuality.Score` |
| Fused embedding | quality-weighted mean, L2-normalised | `TrackFusion.Fuse` |
| Match | the gallery's own `Match`: same threshold, margin, review band | unchanged |
| Fused decision used | only with 3 or more frames in the buffer; else the single-frame decision | `TrackFusionMinFrames` |

The weight is the same score that ranks camera templates (R2): face size, sharpness of the aligned crop, detection
score and pose from the five landmarks. `CameraTemplateQuality.Score` is that formula without the gate and the
messages; `Assess` now calls it (same numbers as before).

### When the buffer is emptied

- **A frame disagrees with the track.** Every match now also carries `FaceMatch.BestCandidateId`: the best-scoring
  person even when the match was not accepted. The buffer only holds frames with the same candidate. A frame whose
  best candidate is someone else empties the buffer and becomes its first frame. A plain single-frame "Unknown" is not
  a disagreement (it still points at a candidate); otherwise weak tracks could never collect three frames.
- The fused embedding is accepted as a person no single frame pointed at: the buffer is dropped and the frame's own
  decision is used.
- The face is not detected for a frame (the track is "unobserved"), the gallery's coverage changes, the track's
  evidence is invalidated, the track loses a duplicate-identity demotion, recognition fails for the camera, or the flag
  is switched off.
- No candidate at all (empty gallery, or a gallery that does not fill `BestCandidateId`).

A frame below the size, score or sharpness gate adds nothing and empties nothing: the buffer waits, and the 2 s
window ages it out.

### When the single-frame decision is used although the buffer is full

- The fused match has no valid answer, is a coverage review, or comes from another gallery revision than the frame.

## What does not change

- With the flag off the path is the old one: the worker keeps no embedding, measures nothing extra, and the stabilizer
  gets no fusion input (test `FlagOff_IgnoresTheFusionInput_AndSwitchingOffEmptiesTheBuffer`; the R3 neutrality test
  still passes).
- The dwell (`KnownConfirmFrames`), the Unknown dwell, the cooldowns, duplicate-identity demotion, liveness, events,
  evidence and access logs work on the decision they are given, fused or not. A weak subject therefore fires on the
  fourth good frame at the earliest (three frames to fuse, then the two-frame dwell). A strong subject still fires on
  the second frame from single-frame decisions.
- Consecutive fused decisions share most of their frames. The two-frame dwell is weaker evidence with fusion on than
  with independent frames. That is one reason the flag stays off until FPIR is measured.
- The event, the access log and the dashboard show the fused score when the decision was fused.

## The risk: impostor scores rise too

`score(mean) = mean of the scores / length of the mean`, and that length is below 1. So fusion raises the score
against EVERY template the frames lean towards: the right person's, and a lookalike's. For a never-enrolled person
whose frames all point at the same enrolled lookalike, the fused score against that lookalike is higher than the
single-frame scores. The candidate rule limits fusion to consistent tracks; it cannot tell a consistent lookalike from
the real person. Only measured FPIR can.

## Where the code is

| file | what |
|---|---|
| `CampusGuard.VisionWorker/Pipeline/TrackFusion.cs` | weight and weighted mean (pure) |
| `CampusGuard.VisionWorker/Pipeline/RecognitionStabilizer.cs` | buffer per track, reset rules, `FuseTrack`, `StabilizedFace.FusedFrames/FusedEmbedding` |
| `CampusGuard.VisionWorker/HostedServices/CameraWorker.cs` | keeps embedding and sharpness when the flag is on, `MatchFusedEmbedding` |
| `CampusGuard.Core/Domain/AI/IAiServices.cs`, `OpenCvFaceGallery.cs`, `MockAiServices.cs` | `FaceMatch.BestCandidateId` |
| `CampusGuard.Core/Application/Persons/CameraTemplateQuality.cs` | `Score` |
| `CampusGuard.VisionWorker/Evaluation/FaceEvalComparison.cs`, `FaceEvalSession.cs`, `Diagnostics/FaceEvalRunner.cs` | two passes on one gallery, side-by-side report |

## CPU cost (perf harness, 2026-12-07)

`FramePathPerfTests.MeasureTrackFusionCost`, Release build, i7-1065G7, one face per frame in a steady track, 128
dimensions, medians per call:

| what | 300 templates | 3,000 templates | 15,000 templates |
|---|---:|---:|---:|
| One gallery match (every face pays it once per frame already) | 0.105 ms | 1.089 ms | 5.497 ms |
| Stabilizer per frame, fusion off | 0.002 ms | 0.001 ms | 0.001 ms |
| Stabilizer per frame, fusion on | 0.108 ms | 1.093 ms | 5.482 ms |
| Added per fused face and frame | 0.106 ms | 1.092 ms | 5.481 ms |
| Share of one 150 ms frame interval (one core) | 0.07 % | 0.73 % | 3.65 % |

The weighted mean of 5 embeddings takes 0.006 ms and the quality weight 0.0005 ms. So fusion costs one more gallery
scan per fused face and frame, and nothing else that can be measured: the matching part of a face doubles from the
third frame of its track on. For comparison, YuNet detection at the pilot's 1280 cap is about 63 ms per frame (PERF-1).
The pilot's gallery is far below 300 templates. The fused match runs inside the camera's stabilizer lock; at 15,000
templates that holds the lock for about 5 ms per face, which is a reason to move it out of the lock before a gallery
of that size, not before.

Run it again:

    $env:CAMPUSGUARD_PERF = '1'
    dotnet test CampusGuard.Tests -c Release --filter "FullyQualifiedName~MeasureTrackFusionCost" --logger "console;verbosity=detailed"

## Tests (no real faces)

- `Rec1TrackFusionTests`: the weighted mean, the weight, flag off, fewer than three frames, the fused decision and its
  dwell, best-five-by-quality inside the window, the disagreement reset, a fused answer naming a stranger, no fused
  answer or another gallery revision, low-quality frame against a detection gap, a gallery without candidates, the
  shipped configuration.
- `Rec1EvalHarnessTests.FusionComparison_OffThenOn_OnOneGallery_ReportsBothPassesSideBySide`: through the real
  `CameraWorker`; a subject whose frames score 0.45 each is missed with the flag off and recognised with it on (fused
  0.6576, then 0.7098; first correct event 0.45 s after the gate frame); FNIR 4/12 against 2/12; FPIR unchanged; the
  re-score of every fused probe agrees with the pipeline.
- `Rec1EvalHarnessTests.FusionOn_ThroughTheRealWorker_FiresTheWeakSubjectOnce_AndKeepsEverythingElse`.

## Found on the way: R3 liveness figures were always empty

The access-log handler stamps a log with the wall clock, not the frame's simulated time. The R3 harness looked a
clip's logs up by simulated time, so `liveness_checked` and `liveness_pass` could never find any on a real run (the R3
self-test ran with liveness off and did not notice). Fixed here: each clip run records the wall-clock window in which
it was played, and the logs are found by it (test `Liveness_IsCountedPerClip_FromTheLogsWrittenWhileTheClipPlayed`). No
R3 report on real data exists yet, so no published figure was wrong.

## Open points

- The thresholds stay as they are. If the comparison shows a clear FNIR gain and no FPIR rise, the flag can go on with
  the same threshold; a different threshold for fused scores is a separate decision and would need its own sweep
  (`fusion-on\det-curve.csv` has it).
- Pose in the weight uses the R2 starting values, not calibrated ones.
- The worker's per-frame log line and the dashboard do not say that a decision was fused. If the flag goes on, add
  that to the event's detail first.
