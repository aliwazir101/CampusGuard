# REC-1 Annex A: recognition pipeline inventory

State of `master` 40423fd, read 2026-12-04. (`master` has since moved to 2a485f4, OPS-2a: deploy scripts, docs and
one test file; no file cited here changed.) "Shipped" = `CampusGuard.VisionWorker/appsettings.json`.
"Pilot" = shipped values plus `deploy/config/production/worker.json` (which only overrides the paths and the detection cap).
Paths are relative to the repo root; `CW` = `CampusGuard.VisionWorker/HostedServices/CameraWorker.cs`,
`STAB` = `CampusGuard.VisionWorker/Pipeline/RecognitionStabilizer.cs`, `GAL` = `CampusGuard.Infrastructure/AI/OpenCvFaceGallery.cs`,
`RS` = `CampusGuard.VisionWorker/Configuration/RecognitionSettings.cs`, `RO` = `CampusGuard.Core/Configuration/RecognitionOptions.cs`.

## 1. Decision points

### Capture and sampling

| decision | where | value today | per camera? |
|---|---|---|---|
| Frame sampling interval | `appsettings.json:31` `CameraSettings:FrameIntervalMs` | 150 ms, about 6.7 processed frames/s per camera | no |
| JPEG encode at capture | `CampusGuard.Infrastructure/Hardware/OpenCvCameraAdapter.cs:540` | quality 90, every captured frame | no |
| Capture ROI crop-zoom | `RS:475` `CameraRoi`, applied at `CW:1093` | no entry in shipped or pilot config | yes, by camera NAME |
| Frame queue | `CW:274` | bounded 8, DropOldest, four shared consumers | shared |
| Freshness fence | `CW:1457`, `CaptureAdmission.cs:22` | `MaxFrameAgeSeconds` 10; frames with capture epoch 0 (tools/tests) are never fenced | no |

### Detection (YuNet, MIT)

| decision | where | value today | per camera? |
|---|---|---|---|
| Model | `OpenCvFaceDetector.cs:48` | `AI/yunet.onnx` (232,589 bytes), one instance per consumer | no |
| Score threshold | `OpenCvFaceDetector.cs:13` | 0.8, hard-coded | no |
| NMS / top-K | `OpenCvFaceDetector.cs:14-15` | 0.3 / 5000, hard-coded | no |
| Detector input size | `FaceDetectionScaling.cs:19`; `RS:488` `FaceDetectionMaxSidePx` | code default 0 (full resolution); pilot 1280 (`worker.json:7`), so 2688x1520 is detected at 1280x724 | global value |
| Per-camera cap | `RS:498` `CameraFaceDetectionMaxSidePx`, resolved at `CW:1521` | none configured | yes, by NAME (unusable while names contain ':') |
| Smallest allowed cap | `FaceDetectionSizePolicy.cs:14` | 320 | no |
| Enrollment photos | `OpenCvFaceDetector.cs:57`, `GAL:948` | always full resolution, no cap, no downscale for very large faces | n/a |

### Quality gates on live faces

| decision | where | value today | per camera? |
|---|---|---|---|
| `MinFaceSizePx` (min of box width, height) | `CW:1548`; `RS:67` | code default 80, shipped 50 (`appsettings.json:15`) | no |
| `MinDetectionScore` | `CW:1549`; `RS:73` | code default 0.90, shipped 0.60 (`appsettings.json:16`); the detector never returns below 0.8, so the effective gate is 0.8 | no |
| Alignment | `OpenCvFaceAligner.cs:12-19`, `:48-53`, `:56` | 5-point similarity transform to the 112x112 ArcFace template, `INTER_LINEAR` at any scale, result JPEG-encoded | no |
| Sharpness gate `MinAlignedSharpness` | `CW:3170-3172`, `CW:3373`; `RS:88` | Laplacian variance of the aligned crop; code default 40, shipped 25 (`appsettings.json:17`); below it the face is QualityRejected (no embedding, never an Unknown) | no |
| Liveness (MiniFASNet pair) | `CW:1027-1044`, called per recorded event (`CW:1646`); `RS:438-463` | enabled, mode Log, threshold 0.55, faces under 80 px are "not checked"; Log mode never changes a decision; Enforce is applied in `RecordAccessEvent.cs:124` | no |

### Embedding (SFace, Apache-2.0)

| decision | where | value today |
|---|---|---|
| Model | `OpenCvFaceEmbedder.cs:9-10`, `:18` | `face_recognition_sface_2021dec.onnx` (38,696,353 bytes), OpenCV DNN, 128-d |
| Input | `OpenCvFaceEmbedder.cs:54-60` | 112x112, RGB, raw 0..255, no mean or scale |
| Output | `OpenCvFaceEmbedder.cs:73` | L2-normalised; similarity is the dot product (`GAL:981`) |
| Concurrency | `OpenCvFaceEmbedder.cs:64`; `DependencyInjection.cs:90` | one singleton net behind a lock: one embedding at a time for the whole worker |
| When it runs | `CW:1545-1559`, `CW:3151-3198` | for every gate-passing face on every processed frame; there is no per-track budget |

### Gallery

| decision | where | value today |
|---|---|---|
| Templates per person | `GAL:208-270` | one per image file in the person's Enroll folder; no cap, no quality ranking |
| Which face in a photo | `GAL:956`, `GAL:962`; `RO:76` | exactly one face required (`EnrollmentRequireSingleFace` true), the largest is used |
| Photo quality gate in the loader | `GAL:943-979` | none (no size, sharpness or pose check) |
| Photo quality gate on dashboard upload | `EnrollmentScreener.cs:74`, `:82`, `:151`, `:159` | face at least 48 px, detection score at least 0.50, black padding at most 0.30, sharpness at least 8; orientation/upscale recovery in `EnrollmentScreeningService.cs:331` |
| Embedding cache | `GAL:170-250`, `GAL:349-356` | `FaceEmbeddings` rows keyed by (ProfileId, SourceFile) plus file SHA-256 |
| Model tag | `GAL:31`, `GAL:352`; `SqliteFaceDatabase.cs:1283`; `PostgreSqlFaceDatabase.cs:1123`; `MockFaceDatabase.cs:386` | `ModelId` is hard-coded 1 and `LoadActiveEmbeddings` is not filtered by model; only the dimension check at `GAL:232` separates models |
| Aggregation over templates | `FaceMatcher.cs:34-70`, `GAL:431` | person score = MAX cosine over that person's templates; runner-up = best template of any OTHER person |
| Unavailable / coverage gap | `GAL:424`, `GAL:471` | no identity is returned |

### Thresholds

| decision | where | value today | per camera? |
|---|---|---|---|
| `MatchThreshold` | `FaceMatcher.cs:82`; `RO:27`, `RS:25` | code default 0.50, shipped and pilot 0.55 (`appsettings.json:10`) | no |
| `MatchMargin` | `FaceMatcher.cs:83-86`; `RO:35` | 0.05 (code default; in no shipped config) | no |
| `ReviewThreshold` | `FaceMatcher.cs:91-96`; `RO:43` | 0.42, flag and log only | no |
| `EnrollmentScreeningThreshold` | `RO:53`; `GAL:292`, `GAL:604`; `EnrollmentScreeningService.cs:286` | 0.55, mode Block (`RO:60`); pairwise audit skipped above 5000 templates (`GAL:607`) | no |
| `AI_Models` seed row | `SqliteFaceDatabase.cs:748`; `PostgreSqlFaceDatabase.cs:672` | SQLite 128-d, 0.50/0.40; Postgres 512-d, 0.70/0.60; read by no code | n/a |

### Tracking, dwell and cooldowns (`STAB`)

| decision | where | value today |
|---|---|---|
| Track association | `STAB:314` | greedy IoU above 0.30, hard-coded |
| Track expiry | `STAB:305` | 1.0 s unseen, hard-coded |
| `KnownConfirmFrames` | `STAB:511-526`; `RS:80` | 2 consecutive frames with the same PersonId |
| Event similarity | `STAB:518` | the last frame's score, not the best or the mean |
| `IdentityHoldSeconds` | `STAB:493-499`; `RS:95` | 2.0 s, display only |
| `UnknownConfirmSeconds` | `STAB:552-558`; `RS:101` | 1.5 s of continuous Unknown evidence |
| `EventCooldownSeconds` | `STAB:580-592`, `STAB:554`, `STAB:479`; `RS:39` | 30 s: known per camera+person, unknown and review per track |
| Duplicate identity in one frame | `STAB:594-628` | the weaker claim is demoted to Unknown |
| Missing detection | `STAB:344-349` | breaks the confirm streak and the Unknown dwell |
| Recognition failure | `STAB:268-282` | clears all tracks of that camera |

## 2. What is per camera today

Only: the capture ROI (`CameraRoi`), the detection cap override, `Purpose` and `Direction` from the `Cameras` table,
and the stabilizer state and cooldown keys. Every threshold, size gate, sharpness gate, dwell and liveness setting is global.
Both name-keyed settings cannot address the pilot cameras whose names contain ':'.

## 3. Observations (hypotheses for the harness to confirm or reject)

- O1. Domain gap. Templates come from whatever photos are in the Enroll folder (webcam, phone). The person score is the MAX
  over templates, so one template that looks like the deployment camera would dominate, but nothing asks for one.
- O2. Medium range. With a wide lens at 2688 px, a 15 cm face is roughly 50 px at 3 to 4.5 m (see DATA-COLLECTION.md).
  Below 50 px the face never reaches the embedder; from 50 to 80 px the embedding is at its weakest and events use a single frame's score.
- O3. Margin rule. `best - best other person >= 0.05`. One person enrolled twice, or a lookalike, turns a clear match into Unknown.
  The integrity audit only flags template pairs at or above 0.55.
- O4. Embedding policy. Every face on every frame is embedded through one locked net: about 65 embeddings/s for the whole worker
  at the measured 15 ms. A model ten times slower cannot run under this policy on CPU.
- O5. Model tagging exists in the schema but is not enforced (see "Model tag" above). Two models of the same dimension would be compared.
- O6. `INTER_LINEAR` alignment downsamples large faces (close webcam or phone photos) without anti-aliasing. Possible contributor to O1.
- O7. YuNet's README states it detects faces of about 10x10 to 300x300 px. Enrollment photos are detected at full resolution,
  so a close-up phone photo can exceed that range. The loader then rejects the photo or aligns on poor landmarks.
- O8. The loader applies no quality gate to enrollment photos; only dashboard uploads are screened.
- O9. Liveness is skipped below 80 px, so faces of 50 to 79 px are recognised without a PAD verdict (recorded honestly as not checked).
- O10. `MinDetectionScore` 0.60 is a no-op (known backlog item).

## 4. Measured stage timings (this machine, 2026-12-04)

Existing perf harness (`FramePathPerfTests`, synthetic frames, Debug test build, i7-1065G7, 8 threads, 12 iterations, medians).

| stage | 1280x720 | 2688x1520 |
|---|---:|---:|
| JPEG decode | 4.7 ms | 20.0 ms |
| YuNet detect, full resolution | 65.5 ms | 311.9 ms |
| YuNet detect, cap 1280 | n/a | 98.8 ms (63 to 68 ms in the PERF-1 runs) |
| Align + encode 112 | 0.17 ms | 0.16 ms |
| Sharpness gate | 0.16 ms | 0.14 ms |
| SFace embedding, per face | 15.7 ms | 15.2 ms |
| Gallery scan, 500 templates x 128-d | 0.28 ms | 0.31 ms |
| Liveness pair, per event | 4.2 ms | 4.8 ms |
