# CLAUDE.md — CampusGuard AI (FaceRecognitionSystem)

Campus security platform: live face recognition + license-plate recognition
(ANPR). Currently in a real pilot at KUST university (VC office + main gate).
Solution: `CampusGuard.slnx`, .NET 10, six projects. Two runnable apps that
work together: `CampusGuard.VisionWorker` (cameras + AI pipeline) and
`CampusGuard.Web` (Blazor Server dashboard, port 5142). Run each with
`dotnet run --project <name>` in separate terminals; both are usually needed.

## Architecture decisions — and WHY (do not undo these)

- **Custom CQRS dispatcher** in `CampusGuard.Core/Application/Common/`
  (IRequest/IRequestHandler/IMediator). MediatR was deliberately REMOVED
  (license change). Never add the MediatR NuGet package. Handlers
  auto-register via assembly scanning — just add files.
- **No Entity Framework anywhere.** Raw ADO (Microsoft.Data.Sqlite /
  Npgsql), schema via `CREATE TABLE IF NOT EXISTS` in each implementation's
  SchemaSql. Deliberate.
- **THREE `IFaceDatabase` implementations must stay in sync**: 
  `SqliteFaceDatabase` (default), `PostgreSqlFaceDatabase`,
  `MockFaceDatabase`. Any new table or interface method goes into ALL THREE,
  following the exact existing patterns (`lock (_sync)`, parameterized
  commands). Known gap: Postgres `AccessLogs` is missing the `Category`
  column (Sqlite/Mock have it). `UsePostgres` is false today, so harmless,
  but fix it if you touch that table.
- **Main/Sub Control Rooms (role-scoped dashboards).** Roles: Admin = Main
  Control Room (unscoped), Operator = Sub Control Room (scoped, can enroll/
  manage own data), Viewer = scoped read-only. Scope = UNION of assigned
  cameras (by camera NAME string — events store names, not FKs) and assigned
  persons (by Id); plate events scope by camera only. Tables `UserCameras`/
  `UserPersons` (+5 `IFaceDatabase` methods, in all THREE implementations);
  `UserScope` + `GetUserScopeQuery` in `Core/Application/Users/`; per-circuit
  `CurrentUserScopeService` in Web; queries take a trailing optional
  `UserScope? Scope` (null = unscoped — the worker never passes it). Fail
  closed. Gotchas: renaming a camera orphans its scope assignments (re-assign
  on /users); /eventHub is anonymous, so SignalR scope filtering is
  circuit-side UX, not a security boundary.
- **Worker's `Program.cs` pins `ContentRootPath = AppContext.BaseDirectory`.**
  Reason: `Host.CreateApplicationBuilder` otherwise defaults ContentRootPath
  to the launching shell's CWD, so `dotnet run --project X` from the solution
  root silently loads ZERO json config (the provider is optional — no error).
  This cost a full day to diagnose. Never remove it.

## Cameras: the database is the source of truth

- Cameras live in the **`Cameras` DB table**, managed from the dashboard's
  `/cameras` page. `appsettings.json` only SEEDS an empty table.
- Consequence: **editing appsettings does NOTHING while the table has rows.**
  If camera config seems "stuck", check the DB first. To force a re-seed:
  stop the worker, delete `Data\facerec.db` (only if gallery is disposable),
  restart.
- The worker reads cameras and all config **once at startup** — every config
  or camera change requires a worker restart.

## Performance facts (measured, not guessed)

- All AI runs on **CPU only** — no GPU anywhere in this codebase.
- `FrameIntervalMs: 150` (in CameraSettings) is deliberate tuning: at 30 the
  worker eats ~90% CPU on one camera; at 150 it drops to ~40% with identical
  recognition quality. Do not "optimize" it back to 30.
- `ShowPreview: false` is deliberate: the preview window hangs/goes stale
  under load (the dashboard is the viewer). Purpose "Both" runs face + plate
  pipelines per frame — set it only on cameras that actually see vehicles.
- Scaling ceiling: one tuned Face-only camera ≈ 40% CPU on the dev laptop.
  Tens of cameras require GPU batching + multiple worker machines (the
  Postgres implementation exists precisely so several workers can share one
  DB later). Don't promise otherwise.

## RTSP capture facts (measured 2026-10-31, reviews RTSP-DRAIN / F1)

- RTSP/RTSPS/RTMP retain `LatestFrameReader` live-camera behavior. HTTP/HTTPS
  recordings are sequential by default. Only exact source URLs listed in
  `CameraSettings:LiveHttpSources` opt in to newest-frame HTTP capture; no
  extension, URL path, query or MIME-type guessing is used. The list is read
  at startup and applies to registry cameras and camera enrollment capture.
  Leave recordings out of it. Example: `"LiveHttpSources": ["https://camera.example/feed"]`.
  Frame time is LOCAL DECODE time, never sensor exposure time. Retained pilot
  OSD comparisons are not calibrated glass-to-decode latency measurements.
- Half-open RTSP socket (open, silent): OpenCV's FFMPEG `VideoCapture.Read`
  was observed blocking ~30 s (OpenCV's interrupt callback), then returning TRUE with an
  OLD buffered picture. `timeout;5000000` does NOT bound it (bundled FFmpeg is
  4.4.6, where the socket option is `stimeout`) and `stimeout` did not either.
  Open-handshake option tests and established Read stalls are different
  experiments; neither proves guaranteed native cancellation. Recovery is
  clock-based: `CaptureStallTimeoutSeconds` (5) retires the reader, discards
  buffered frames, reconnects; `MaxOutstandingStalledReaders` (2) caps total
  opening/active/retired native captures per stable device identity, including
  replacement adapters. Capacity remains occupied until source cleanup completes,
  even if a read or release never returns. `MaxFrameAgeSeconds` (10) and the capture-epoch fence drop
  late/retired work (`StaleCapture` / `RetiredCapture`). Pixel content is never
  used to judge staleness - stationary scenes repeat legitimately.
- Camera/PC clock offset, whole-second OSD uncertainty and exposure/OSD
  alignment must be calibrated before quoting absolute frame latency. Summed
  stage timings are estimates, not continuous camera-to-browser measurements.

## Data layout (moved out of bin 2026-07-14 — bin cleans are now safe)

All runtime data lives at **`D:\CampusGuardData\`** (outside the repo):
`Data\` (facerec.db, clips, unknown snapshots, plates crops,
`PlateWatchlist.json`) and `Enroll\` (face photos). Set via ABSOLUTE
`DatabasePath`/`EnrollPath` in the worker's appsettings and both
`DatabasePath` keys in the Web's appsettings — every other path (clips,
unknown, plates, watchlist, Web's enroll resolution) derives from the
DB file's folder, so the two apps must always point at the SAME file.
The old bin copy (`CampusGuard.VisionWorker\bin\Debug\net10.0\Data\`)
is a stale pre-migration backup — nothing reads it. If the settings are
ever blanked, code falls back to relative paths under bin again (the
old gotcha), so keep them absolute. `PlateWatchlist.json` is
hot-reloaded (no restart needed). Worker logs still go to bin `logs\`
(disposable).

## Attendance rules

- Attendance queries ALWAYS use IFaceDatabase.GetAccessLogsInRange
  (from-inclusive / to-EXCLUSIVE; local day boundaries converted to UTC
  via DateTime.SpecifyKind(.., Local).ToUniversalTime()). Never compute
  attendance from GetRecentAccessLogs - the recent-N window silently
  loses historical days once traffic outgrows it (this was a real bug,
  fixed 2026-07-18).
- Late cutoff is 09:15 local, defined ONCE in
  GetAttendanceRangeQueryHandler.LateCutoff - the daily badge, the
  matrix, analytics and the CSV all read the same constant's semantics.
- Range queries clamp to GetAttendanceRangeQueryHandler.MaxRangeDays
  (92). Pseudo/fake data on the Attendance page is banned - the old
  hash-based weekly/monthly filler was removed 2026-07-18.

## Login hardening (dashboard)

- Per-ACCOUNT lockout: MaxFailedLogins (5) failures inside a sliding
  FailedLoginWindowMinutes (15) window block that username until the
  oldest failure ages out; success clears the counter. IN-MEMORY by
  design (single-box deployment; counters reset on app restart - the
  audit trail records every attempt permanently, incl. the new
  `LoginBlocked` action). Widening IFaceDatabase for a counter was
  deliberately rejected.
- Per-IP budget: `LoginRequestsPerMinutePerIp` (10) via the built-in
  rate limiter, policy "login" on /login-endpoint only. Rejections
  redirect back to /login with a friendly message.
- Anti-enumeration: unknown username burns a dummy hash verification
  (LoginSecurity.DummyPasswordHash) and inactive accounts return the
  SAME public "Invalid credentials" as a wrong password - do not
  reintroduce distinct messages or early returns that skip hashing.
- Login endpoint logs go through ILogger (structured, Serilog-bound);
  Console.WriteLine in auth paths is banned.

## Liveness / anti-spoofing (passive PAD)

- MiniFASNet dual-model PAD (Apache-2.0, ONNX under `VisionWorker\AI\`,
  converted from the official Silent-Face-Anti-Spoofing weights and
  numerically verified). Runs once per stabilizer-approved face EVENT,
  never per frame. `OpenCvLivenessDetector` is fail-safe: missing models
  log one error, `IsAvailable` stays false, events record liveness as
  not-checked - the pipeline never dies over anti-spoofing.
- Input quirk that must not be "fixed": the models expect RAW 0-255
  float BGR (the original ToTensor has div(255) commented out) and
  SCALE-EXPANDED crops (2.7x / 4.0x around the box) - they read
  recapture context around the face, so tight crops break them.
- Semantics everywhere (worker, decision handler, dashboard):
  `LivenessVerified` = check RAN and PASSED. `LivenessScore == null` =
  not checked (off/missing/too small). Score present + Verified=false =
  FAILED check (spoof suspect) -> SpoofAttempt alert rule fires; in
  `LivenessMode: Enforce` a failed KNOWN-person match is Rejected
  (Log, the default, never touches decisions). Config keys in
  RecognitionSettings: LivenessEnabled / LivenessMode /
  LivenessThreshold (0.55) / LivenessMinFacePx (80).

## ANPR pipeline rules (deliberate integrity decisions)

- Fuzzy plate matching (Levenshtein ≤1) only applies to reads of length ≥ 6
  (`PlateFuzzyMatchMinLength`) — short garbage reads must match exactly.
- ALL plate reads (including ordinary traffic) are persisted to `PlateEvents`
  and pushed live — changed 2026-07-14 by owner decision: the campus wants a
  full vehicle entry/exit record, not just watchlist hits. The per-camera
  15-second cooldown (`PlateEventCooldownSeconds`) is what keeps this from
  flooding. `PlateEvents.Direction` (Entry/Exit, from the camera's configured
  direction) completes the entry/exit ledger — added via `EnsureColumn` /
  `ADD COLUMN IF NOT EXISTS` migrations, so existing databases upgrade on
  next worker/web start.
- Known-weak case: **two-line Pakistani plates** (e.g. LEB-5700 style)
  produce garbage OCR every time. A splitter is planned but blocked on real
  gate-camera photos. Single-line plates read reliably (field-proven with
  fuzzy matching on AB1234 ↔ ABA1234/ABO1234).

## Known-broken / backlog (don't rediscover these)

- Enrollment capture (`--enroll` mode) still reads cameras from appsettings,
  not the DB (minor; dashboard enroll-from-unknown is the main path).
- IP camera (Dahua, rtsp, subtype=1 substream recommended) is currently in
  neither DB nor appsettings — re-add via `/cameras` when needed. Dahua
  locks out after repeated bad auth for a few minutes (401 loop) — wait,
  don't hammer.

## Conventions

- Preserve line endings exactly (mixed CRLF/LF exists; `.gitattributes`
  preserves bytes). New files: CRLF.
- Dark slate UI theme — copy patterns from `Vehicles.razor` / `Cameras.razor`
  for new pages. `@rendermode InteractiveServer` on every interactive page.
- Commit after each working milestone. The camera RTSP password currently
  sits in git-tracked appsettings — flagged, accepted for the local repo.
- **A second AI assistant ("Antigravity") also works on this repo**, on
  Web-side modules only (Reports exists; Users/Login is its current task).
  Its domain: new pages under `Components/Pages/` + new
  `Core/Application/<Module>/` folders. Avoid rewriting its in-progress work;
  the pipeline (VisionWorker, persistence, AI) is yours.

## Hard NOs (each of these has already burned us once)

- This project does **NOT** use MudBlazor - plain Blazor Server with the
  custom dark theme. Never introduce MudBlazor (it belongs to a different
  product, CheckKar AI - do not mix them up).
- **Never invent data.** No hardcoded statistics, fake dashboards, mock
  numbers, or placeholder values presented as real. Every figure on any
  page must come from the database through a real query. If data does not
  exist, show an honest empty state. (Four fabricated pages - AIAnalytics,
  Incidents, Settings, LiveMonitoring - were deleted for violating this.)

## Machine-portable paths (M22)

- Configured paths (RecognitionSettings.DatabasePath/EnrollPath, Web
  Dashboard.DatabasePath) go through `PortablePath.Resolve`: environment
  variables are expanded, and if the configured DRIVE does not exist on
  the machine (server without D:), the path falls back automatically to
  `%ProgramData%\CampusGuard\<tail>` with one warning log. ONE
  appsettings works on every deployment - never hand-edit paths per
  machine again.
- A dead database now REFUSES saves loudly (SaveCamera throws) instead
  of silently discarding them.
