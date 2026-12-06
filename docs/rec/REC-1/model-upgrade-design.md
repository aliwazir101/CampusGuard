# REC-1 Annex C: model upgrade design (AuraFace behind `IFaceEmbedder`)

SFace stays the default. AuraFace is added as a selectable model and can only become the default after the comparison
run shows a win on our own data. Detection stays YuNet. No InsightFace weights are downloaded, bundled or called.

## 1. Licence evidence (checked 2026-12-04, to be copied into `THIRD-PARTY-NOTICES.md` in Phase B)

| item | fact | source |
|---|---|---|
| Repository | `fal/AuraFace-v1`, revision `af6d057c9b0ec4071d4c49c80e3539258798b609`, last modified 2024-08-26, not gated | huggingface.co/api/models/fal/AuraFace-v1 |
| Licence | card front matter `license: apache-2.0`; `LICENSE.md` (12,624 bytes) is the standard Apache-2.0 text | repo `README.md`, `LICENSE.md` |
| Caveat 1 | the copyright line in `LICENSE.md` is the unfilled Apache template | `LICENSE.md` |
| Caveat 2 | the card says the model was trained on a commercial dataset for commercial use, but does not name the dataset | `README.md` |
| Recognition file | `glintr100.onnx`, 260,694,151 bytes, SHA-256 `a7933ea5330113b01c9b60351d8f4c33003f145d8470ac5f0e52ee2effe25c60` (LFS oid published by the API; re-verified on the downloaded bytes) | huggingface.co/api/models/fal/AuraFace-v1/tree/main |
| Files NOT to fetch | `scrfd_10g_bnkps.onnx`, `1k3d68.onnx`, `2d106det.onnx`, `genderage.onnx`: InsightFace pack file names; the card states neither their origin nor their licence | same |
| File roles | the card does not map files to roles; "glintr100.onnx is the recognition model" is inferred from the name and from the card's use of InsightFace's loader. Phase B confirms it from the graph (input 1x3x112x112, output 512) | `README.md` |
| Name collision | InsightFace's own non-commercial `antelopev2` pack also contains a `glintr100.onnx`. A file-name guard cannot tell the two apart | - |
| ONNX Runtime | `Microsoft.ML.OnnxRuntime` 1.27.1 is ALREADY referenced (`CampusGuard.Infrastructure.csproj:12`, used by `PaddleOnnxPlateReader`); MIT, Copyright (c) Microsoft Corporation; latest stable is 1.32.0 | nuget.org |
| Published accuracy | AuraFace card: LFW 0.9965, CFP-FP 0.9519, AgeDB 0.9610, CALFW 0.9470, CPLFW 0.9093. SFace (OpenCV zoo README): 0.9940, benchmark not named there | model card, opencv_zoo |

Consequences:

- The fetch script downloads exactly one URL, pinned to the revision, and refuses any other hash:
  `https://huggingface.co/fal/AuraFace-v1/resolve/af6d057c9b0ec4071d4c49c80e3539258798b609/glintr100.onnx`.
- Our copy is stored as `auraface_v1_glintr100.onnx`, outside Git (260 MB), under a git-ignored `models\` folder at the repo
  root for development; the runtime path is a configuration value. It is NOT placed under `CampusGuard.VisionWorker\AI\`,
  because the Web project copies that whole folder into its own output.
- The licence guard test is an allow-list, not only a deny-list: every `.onnx` in the Worker, Web and Tests outputs must
  appear in a manifest with its SHA-256, and no file name may match `buffalo_*`, `antelopev2*`, `det_*.onnx`, `scrfd_*` or `w600k_*`.
- On paper the gain over SFace is modest and unproven for our conditions. That is the reason for measuring first.

## 2. Embedder

`OnnxArcFaceEmbedder : IFaceEmbedder` in `CampusGuard.Infrastructure/AI`, following the `PaddleOnnxPlateReader` pattern.

- Input: the aligner's existing 112x112 crop. The alignment template in `OpenCvFaceAligner.cs:12-19` is numerically
  identical to InsightFace's `arcface_dst`, and both use a similarity transform, so one aligned crop serves both models.
- Normalisation: InsightFace's loader uses RGB and `(x - 127.5) / 127.5`, unless the first 8 graph nodes contain a
  Sub and a Mul (then raw 0..255). Phase B reads the graph once, records the answer in the notices file and pins it in a
  test. Cross-check: with the wrong normalisation genuine and impostor scores collapse together.
- Output: 512-d, L2-normalised here (the reference loader returns the raw vector and normalises in the similarity).
- `InferenceSession.Run` is thread-safe: no global lock, the four consumers can embed concurrently.
  `IntraOpThreads` is a setting so ORT and OpenCV do not oversubscribe the cores.
- Fail closed: missing file or wrong SHA-256 gives `IsAvailable = false` and the worker reports `ModelUnavailable`, as today.
- Execution provider: setting `Cpu` (default), `Cuda` or `DirectML`. The provider is appended in a try block and falls back
  to CPU with one warning. The GPU natives come from a different NuGet package (`Microsoft.ML.OnnxRuntime.Gpu` 1.32.0,
  `...DirectML` 1.24.4 are today's latest stable), selected by a build property; the default build stays CPU-only.

`IFaceEmbedder` gains a model descriptor (name, version, dimensions) as default interface members, so mocks keep compiling.
The version string includes a preprocessing revision (for example `v1+p1`): changing alignment or normalisation later
is treated exactly like changing the model.

## 3. Selection and thresholds

    "RecognitionSettings": {
      "FaceModel": "SFace",
      "FaceModels": {
        "AuraFace": {
          "Path": "models/auraface-v1/auraface_v1_glintr100.onnx",
          "Sha256": "a7933ea5...",
          "ExecutionProvider": "Cpu",
          "IntraOpThreads": 4,
          "MatchThreshold": null, "MatchMargin": null, "ReviewThreshold": null, "EnrollmentScreeningThreshold": null
        }
      }
    }

- With the key absent the model is SFace and every existing key means what it means today. The shipped config is not edited.
- Thresholds are per model. SFace keeps reading the existing top-level keys. A model without all four thresholds may be
  used by the evaluation harness (which sweeps) but the worker and the Web refuse to match with it. An uncalibrated
  model can never run live by accident.
- Calibration from the evaluation report:
  `MatchThreshold` = lowest threshold whose FPIR meets the target at the planned gallery size (stress curve included);
  `MatchMargin` = from the sweep, lowest FNIR with misidentification under its target;
  `ReviewThreshold` = the threshold at about 10% FPIR (flag only);
  `EnrollmentScreeningThreshold` = from template-to-template pairs: above the impostor 1e-3 quantile and below nearly all
  same-person photo pairs. SFace numbers are never reused for another model: ArcFace-style models sit on a different scale.

## 4. Gallery migration (embeddings are model-specific)

The schema already has what is needed: `AI_Models (Name, Type, Version, Dimension, AcceptThreshold, ReviewThreshold, IsActive)`
and `FaceEmbeddings.ModelId` exist in SQLite and Postgres, and the Mock carries `ModelId`. No new column.

Changes, identical in all three `IFaceDatabase` implementations:

1. `EnsureAiModel(name, type, version, dimension)` returns the row id, inserting when missing (parameterised, `lock (_sync)`).
2. `LoadActiveEmbeddings(int modelId)` filters by model in SQL. The unfiltered overload is removed from the gallery and
   the screening service, so no code path can read another model's templates.
3. Postgres seed row corrected to SFace's real values (128-d), the same idempotent fix SQLite already has at `:913`.

Behaviour:

- At startup the gallery resolves the active embedder's model id, loads only that model's rows, and embeds from the kept
  enrollment photos whatever is missing. That IS the re-embed: the first load after a model change embeds every photo
  (about 15 ms each with SFace, an estimated 0.15 to 0.35 s each with AuraFace on this CPU: 1,000 photos is a few minutes).
  The gallery is not served until the load completes, as today.
- Stale-row pruning becomes model-scoped. Rows of other models are left alone, so switching back is instant.
- A `--reembed` worker mode pre-warms the cache for a model without starting cameras (for a deployment window).
  An admin button on the dashboard is deferred: a model change needs a worker restart anyway.
- The worker marks its model's `AI_Models` row active. The Web's enrollment screening compares its own embedder's model
  to the active row; on a mismatch screening reports "unavailable" and Block mode refuses the enrollment (fail closed).
- Never compare across models: enforced in SQL (filter), in memory (a gallery snapshot holds one model id; a template with
  another id is rejected at load) and by tests that use two different 512-d models, where the dimension check cannot help.

## 5. Latency and capacity

Measured today with the existing perf harness (dev laptop, i7-1065G7, 8 threads): SFace 15.2 to 15.7 ms per face;
detection of a 4 MP frame at cap 1280 is 63 to 99 ms and stays the dominant fixed cost per camera whatever the model.
AuraFace cannot be measured before the model file is fetched (Phase B). Commit 2 adds an `auraface_embed_112` row to
`FramePathPerfTests` and the numbers below are replaced by measurements.

| | SFace (measured) | AuraFace on this CPU (estimate) | AuraFace on a mid-range GPU (estimate) |
|---|---:|---:|---:|
| Per face | 15 ms | 150 to 350 ms | 5 to 10 ms |
| Embeddings per second, whole worker | about 65 | about 3 to 7 | about 100 to 200 |
| Faces continuously in view at 6.7 fps, today's embed-every-frame policy | about 10 | fewer than 1 | about 15 to 30 |
| Tracks served with a budget of 2 embeddings per second per unconfirmed track | about 30 | about 2 to 3 | about 50 to 100 |

The AuraFace estimate comes from model size (ResNet100, about 24 GFLOPs against under 1 for SFace's MobileFaceNet), not from a run.

What this means:

- SFace: a gate with people in single file is comfortable on CPU; a crowd of ten or more faces in view saturates the one
  locked embedder and frames start to drop.
- AuraFace on CPU is not viable with today's per-frame policy on any camera with people in view. It needs the per-track
  embedding budget (improvement 3 in the report), and even then only for low-traffic doors.
- For plazas, malls and hospital entrances with AuraFace, a GPU is required from the first camera. One mid-range NVIDIA
  card should serve several cameras for embedding; detection then becomes the limit, which the PERF backlog already lists
  (GPU batching, several worker machines).
- The offline comparison run does not need real time, so the evaluation is not blocked by any of this.
