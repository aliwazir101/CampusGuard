# REC-1/2 Phase A report: measure recognition accuracy, then upgrade the model

Date 2026-12-04. Branch `rec/rec-1`, created from `master` 40423fd. Phase A is analysis and design only:
no code changed, nothing committed, nothing downloaded, no live data or camera touched.

Annexes: [pipeline-inventory.md](pipeline-inventory.md) (A), [evaluation-harness-design.md](evaluation-harness-design.md) (B),
[model-upgrade-design.md](model-upgrade-design.md) (C), [../DATA-COLLECTION.md](../DATA-COLLECTION.md).

## Start checks

| check | result |
|---|---|
| `git status --porcelain` empty on `master` | NOT met: the checkout was on `ops/ops-2` (same commit as `master`) with the two uncommitted OPS-2 Phase A files under `docs/ops/OPS-2/`. Owner chose to proceed; they stay untracked and untouched |
| No CampusGuard process running | pass |
| `dotnet build CampusGuard.slnx` | pass, 0 warnings, 0 errors (at 40423fd) |

**Shared checkout, needs your attention.** While Phase A ran, the OPS-2 session used the same working folder. Its commit
2a485f4 (`ops(OPS-2a)`) was made while the checkout was on `rec/rec-1`, the checkout was then switched back to
`ops/ops-2`, and `master`, `ops/ops-2` and `rec/rec-1` now all point at 2a485f4. Nothing is lost and `rec/rec-1` still
equals `master`. That commit changes deploy scripts, docs and one test file only; no recognition file changed, so
Annex A (read at 40423fd) still holds. I did not switch the checkout back. Phase B should run in its own git worktree
so two sessions never share one working tree again (D18).

## Findings in one page

1. **Every recognition setting is global and every decision uses one frame.** A face is matched when the best cosine score
   is at least 0.55 and leads the best OTHER person by 0.05; a known event fires after 2 consecutive frames and records the
   last frame's score. Only the capture ROI and the detection cap can differ per camera, and both are keyed by camera
   name, which the pilot's names (they contain ':') cannot use. Full map with file:line in Annex A.
2. **The three pilot complaints each have a visible cause in the code** (hypotheses until measured):
   webcam templates against IP-camera probes with nothing asking for a deployment-camera template (0.84-0.87 against 0.55-0.79);
   faces under 50 px, about 3 to 4.5 m on a wide lens, never reach the embedder ("Unknown at medium range");
   and the margin rule turns a duplicate or lookalike into Unknown, while the integrity audit only flags pairs at 0.55 or more.
3. **The harness can use the real worker path.** `CameraWorker.ProcessFrameAsync` is already driven with constructed
   frames by the tests, and frames with capture epoch 0 are exempt from the wall-clock fence. Two small behaviour-neutral
   additions are enough: an offline frame entry and an optional probe sink. No pipeline logic is re-implemented (Annex B).
4. **Most of the model plumbing already exists.** ONNX Runtime 1.27.1 is already a dependency (PP-OCR), and
   `AI_Models` plus `FaceEmbeddings.ModelId` are already in the schema. But the tag is not enforced: `ModelId` is
   hard-coded 1, embeddings load unfiltered, and the Postgres seed row describes SFace as 512-d. Model tagging needs
   two interface methods in all three databases and no new column (Annex C).
5. **AuraFace is Apache-2.0 on its face, with two caveats to record:** the licence file's copyright line is the unfilled
   template, and the training dataset is described as commercial but not named. Its repo also carries four
   InsightFace-pack files that must not be fetched, and InsightFace's own non-commercial pack has a file with the same
   name as the AuraFace weights, so the guard must pin the SHA-256, not the name.
6. **Do not expect a large win on paper.** AuraFace's card reports LFW 0.9965; SFace's README reports 0.9940 (without
   naming the benchmark); and AuraFace's pose numbers (CFP-FP 0.9519, CPLFW 0.9093) are modest for a ResNet100. Whether it helps at 3 to 6 m on our cameras
   is what the comparison run must show before anything ships.
7. **AuraFace is 10 to 20 times heavier than SFace** (estimate; SFace measured today at 15 ms per face). With today's
   embed-every-face-every-frame policy it cannot keep up on CPU with even one person in view. Live use needs a per-track
   embedding budget, and a GPU for any crowded site. The offline comparison is not affected.
8. **Six interns are not enough for the false-match figures.** FNIR break-downs work with 15 subjects; FPIR and FAR 1e-3
   need about 30 enrolled plus 10 never-enrolled people; FAR 1e-4 will be reported as indicative with its interval.

## Table 1. Key decision points (condensed from Annex A)

| stage | setting | value in the pilot | per camera |
|---|---|---|---|
| Detection | YuNet score / NMS (hard-coded) | 0.8 / 0.3 | no |
| Detection | input cap `FaceDetectionMaxSidePx` | 1280 (2688x1520 detected at 1280x724) | name-keyed override exists, unusable |
| Gate | `MinFaceSizePx` | 50 | no |
| Gate | `MinDetectionScore` | 0.60 configured, 0.8 effective | no |
| Gate | `MinAlignedSharpness` | 25 | no |
| Embedding | SFace 128-d, every gate-passing face, every frame | 15 ms per face, one locked net | no |
| Gallery | templates per person / aggregation | all photos, no cap / max over templates | no |
| Match | `MatchThreshold` / `MatchMargin` / `ReviewThreshold` | 0.55 / 0.05 / 0.42 | no |
| Enrollment | `EnrollmentScreeningThreshold`, single face required | 0.55, Block | no |
| Dwell | `KnownConfirmFrames` / `UnknownConfirmSeconds` | 2 frames / 1.5 s | no |
| Tracking | IoU / expiry (hard-coded) | 0.30 / 1.0 s | state only |
| Cooldown | `EventCooldownSeconds` | 30 s per camera+person | key only |
| Liveness | per event, Log mode, threshold, min face | 0.55, 80 px | no |

## Table 2. Harness metrics and what each needs

| metric | needs |
|---|---|
| Rank-1, FNIR by distance / angle / lighting / accessories | enrolled subjects, labelled single-subject clips |
| FPIR at the operating threshold and sweep | never-enrolled subjects (plus leave-one-out rotation at probe level) |
| 1:1 TAR at FAR 1e-3, 1e-4 | many identity pairs: 30 subjects give 435 |
| Detection recall by face size | ladder clips with floor marks; run at cap 1280 and full resolution |
| Time and frames to first correct recognition | walk clips |
| Webcam against deployment-camera enrollment | the three enrollment sets; no code needed |
| Gallery-size stress | synthetic distractor embeddings fitted to the measured impostor scores; lower bound |

Output is Markdown plus CSV under `D:\CampusGuardData\Eval\runs\`, subject codes only, never in the repo.

## Table 3. Latency and capacity (detail in Annex C)

| | SFace (measured) | AuraFace CPU (estimate) | AuraFace GPU (estimate) |
|---|---:|---:|---:|
| Per face | 15 ms | 150 to 350 ms | 5 to 10 ms |
| Embeddings per second per worker | about 65 | 3 to 7 | 100 to 200 |
| Faces continuously in view, current policy | about 10 | under 1 | 15 to 30 |

Commit 2 replaces the estimates with a measured `auraface_embed_112` row in the existing perf harness.

## Table 4. Pipeline improvements, ranked by expected gain against effort

| # | improvement | expected gain | effort | needs evaluation data to tune |
|---|---|---|---|---|
| 1 | Enrollment from the deployment camera, several templates per person (procedure now; guided capture and a template cap later) | high: attacks the reported score gap (0.84-0.87 against 0.55-0.79) directly | low (process), medium (UI) | to confirm and to set the template cap; measurable with zero code through enrollment sets |
| 2 | Face quality score (size, blur, pose from the 5 landmarks, detection score) | medium alone, high as the input to 3 and to template selection | low to medium | yes: weights and cut-offs |
| 3 | Multi-frame aggregation per track: embed the best-quality frames, fuse, decide on the fused vector; per-track embedding budget | high at medium range, motion blur and pose; also what makes a heavy model affordable | medium to high (stabilizer and hot path) | yes: K, weights, decision rule |
| 4 | Top-2 margin re-check on aggregated scores (person-level score, margin on the fused vector) | medium, grows with gallery size; removes margin-induced Unknowns | low once 3 exists | yes |
| 5 | Per-camera match thresholds | low to medium; hides a domain gap and can silently raise false matches on one camera | medium (must be keyed by camera Id in all three databases) | yes, per camera |

Also worth an A/B in the harness, each a one-line change with a preprocessing-version bump: anti-aliased alignment for
large faces (O6), downscaling very large enrollment photos before detection (O7), a quality gate in the gallery loader (O8).

## Table 5. Phase B plan

| commit | content | main files | tests | risk |
|---|---|---|---|---|
| 1 | Harness + synthetic self-test | `VisionWorker/Diagnostics/FaceEvalRunner.cs`, `VisionWorker/Evaluation/*` (manifest, frame source, probe sink, metrics, distractors, report), `CameraWorker.Offline.cs`, probe hook in `CameraWorker.cs`, `FaceRecognitionResult.cs`, `Program.cs`, `tools/Record-EvalClip.ps1`, `docs/rec/EVALUATION.md` | metric maths on fixed tables; manifest validator; path guard; synthetic end-to-end through the real worker entry; probe-sink neutrality; distractor generator | touches the hot path (one null check); `CameraWorker.cs` has mixed line endings |
| 2 | ORT AuraFace embedder + model-tagged gallery and re-embed; default unchanged | `Infrastructure/AI/OnnxArcFaceEmbedder.cs`, model catalog and per-model thresholds, `IAiServices.cs`, `RecognitionOptions.cs`, `IFaceDatabase.cs` + three implementations, `OpenCvFaceGallery.cs`, `EnrollmentScreeningService.cs`, `MockAiServices.cs`, `DependencyInjection.cs`, `tools/Fetch-AuraFace.ps1`, `THIRD-PARTY-NOTICES.md`, `.gitignore`, perf row | re-embed and model-tag migration on SQLite and Mock, source check on Postgres; never-compare with two 512-d models; uncalibrated model refuses to match; wrong hash means unavailable; licence guard (deny names + SHA-256 allow-list); shipped config still selects SFace with identical thresholds | three databases in step; pruning becomes model-scoped; 260 MB download; input normalisation must be verified from the graph |
| 3 | Comparison run (needs the dataset) | harness fixes found during the run; an aggregate-only results note if approved (D12) | re-run of the full suite | dataset size and label quality decide how strong the conclusions are |
| 4 | Top-ranked pipeline improvement, chosen from the comparison report | depends on the choice; behind a setting, off by default | per choice; harness before/after | behaviour change in the stabilizer if 3 is chosen |

Each commit builds 0/0 with the full suite green and stops for review.

## Decisions for the owner

| # | decision | recommendation |
|---|---|---|
| D1 | Where the harness lives | A worker mode (`--face-eval`) that drives the real `CameraWorker` through a new offline entry. No seventh project, no copy of the pipeline |
| D2 | Touching the hot path for the probe sink | Approve: one optional service, null in production, with a neutrality test |
| D3 | Manifest format and identities | CSV files, subject codes only; the name-to-code sheet stays on paper with you |
| D4 | Number of subjects | At least 30 enrolled + 10 never-enrolled (start possible at 15 + 5). Reports mark under-powered cells instead of hiding them |
| D5 | How clips are recorded | `ffmpeg` stream copy of the main stream (already installed on this machine), password typed at a prompt, never stored. No NVR export |
| D6 | Encryption at rest | `D:` has no BitLocker (open CLEAN-1 item). Turn it on, or keep `Eval\` in an encrypted container, BEFORE collection: the consent form promises a secure computer |
| D7 | Consent terms | Evaluation only, adults only, at most 12 months, deletion within 7 days of withdrawal; you fill the brackets, a native reader proofreads the Urdu, your legal adviser confirms |
| D8 | Distractor method | Cone model fitted to our own impostor scores plus the analytic curve, labelled a lower bound. No third-party faces |
| D9 | Tuning target | Thresholds chosen for FPIR at most 0.5% per unknown-person appearance at a 1,000-person gallery, then lowest FNIR. Your number to set |
| D10 | AuraFace licence position | Proceed with evaluation on the recorded evidence; before any commercial rollout ask fal for written confirmation of the licence and data rights |
| D11 | Model file handling | Outside Git, pinned revision and SHA-256, stored as `auraface_v1_glintr100.onnx` in a git-ignored `models\` folder (not under `VisionWorker\AI\`); guard = name deny-list plus hash allow-list |
| D12 | Results in the repo | Reports stay in `Eval\`. The repo gets, at most, an aggregate note with no subject-level rows |
| D13 | Schema | No new column: use the existing `AI_Models` and `ModelId`, add two interface methods to all three databases, correct the Postgres seed row |
| D14 | Uncalibrated models | A model with no thresholds of its own can be evaluated but cannot match live (fail closed). SFace values are never reused |
| D15 | Re-embed trigger | Automatic at the first load after a model change, cached per model, plus a `--reembed` pre-warm mode. Dashboard button deferred |
| D16 | ONNX Runtime version | Stay on the already-shipped 1.27.1 in this batch; GPU package by build property later, CPU default |
| D17 | Commit 4 | Decide from the comparison report. My prior: quality score + per-track aggregation with an embedding budget (items 2 and 3), off by default; deployment-camera enrollment starts now as a procedure |
| D18 | Where Phase B runs | In a separate git worktree for `rec/rec-1`, because the OPS-2 session is active in this folder (see Start checks). The start checks are repeated there before the first change |

Phase A ends here. Nothing further happens until these are approved or changed.
