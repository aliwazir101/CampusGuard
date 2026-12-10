# CLAUDE.md — CampusGuard AI (FaceRecognitionSystem)

Campus security platform: live face recognition + license-plate recognition
(ANPR). Currently in a real pilot at KUST university (VC office + main gate).
Solution: `CampusGuard.slnx`, .NET 10, six projects. Two runnable apps that
work together: `CampusGuard.VisionWorker` (cameras + AI pipeline) and
`CampusGuard.Web` (Blazor Server dashboard; port 5142 in development, 5194
in the pilot). Both are usually needed. Development runs never touch live
data or cameras (use the `/verify` skill's scratch procedure); the pilot
runs only from published releases (see Deploying).

## Locations

- Repo: `D:\My Projects\KUST Projects\FaceRecognitionSystem`
- Live data: `D:\CampusGuardDevelopment\LiveRun-20261031-125427` (`Data\`,
  `Enroll\`, `Logs\`). Never read, copy or move it unless a brief says so;
  never point tests or `/verify` at it.
- Runtime: `D:\CampusGuardRuntime` - `releases\<stamp>-<sha>\{Web,Worker}`,
  `current.txt`, `config\production\` (non-secret), `secrets\` (DPAPI hub
  key), `keys\` (SEC-1 Data Protection key ring, `New-KeyRing.ps1`),
  `launcher.log`. Pilot dashboard: http://localhost:5194.
- Backups: `D:\CampusGuardData\Backups` (e.g. `pre-DEP1-20261203T101041Z`).
- Archive: `D:\CampusGuardData\Archive`. `CGTmp-20261204\` is the CLEAN-1
  archive of the old `D:\CGTmp` experiments: restore only through its
  `MANIFEST.tsv` / `RESTORE.md`. Its DB copies have `Cameras.Source` blanked.
- Rollback: `D:\CGTmp` now holds only the two folders the old LiveRun
  launchers use (`PeopleDirectory-LiveRollout-20261107T095658Z` = Web,
  `SQLiteRelease-20261104` = Worker). Never a source of truth; leave them
  untouched until the live camera check on the DEP-1 runtime, then remove
  them by the same archive route.

## Deploying

Only through `deploy\` and `docs/DEPLOYMENT.md`: `Publish-Release.ps1 -Ref
<commit>` (clean clone, Release, RELEASE.json hashes), `Backup-LiveData.ps1`,
`New-HubKey.ps1`, `Start-CampusGuard.ps1` / `Stop-CampusGuard.ps1`
(Production, child-only environment, graceful Ctrl+C stop). Never start the
apps against live data from a session unless the brief says so, and never
stop or kill the pilot's processes on your own. `Install-Services.ps1` /
`Uninstall-Services.ps1` (OPS-2b) run the apps as Windows services; a
`services.json` in the runtime root switches Start/Stop to the services.
Sessions install only `-NameSuffix -OPS2S` services on a scratch root
(`/verify` 4b), never the real ones. `Reset-AdminPassword.ps1` (OPS-2b2,
Web `--reset-admin`) gives an Admin a one-time password while the apps are
stopped; sessions run it only with `-RuntimeRoot` on a scratch root.
`Set-SmtpPassword.ps1` (OPS-2c, Web `--set-smtp-password-file`, password on
stdin) writes the protected alert mailbox password; the same rule applies.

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
  commands). (Postgres `AccessLogs.Category` exists since 79215f9; a test
  guards it.)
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
  on /users); live events are scope-filtered on the server too (see the
  /eventHub decision below).
- **Scope is enforced on the SERVER too (SEC-1 3b, D13/D15).** All rules
  live in `ScopeRules` (`Core/Application/Users/ScopeRules.cs`), read from
  the database per request: unknowns and enroll-from-unknown by camera;
  alerts by their access log (camera OR person) or observation-group
  camera, and an alert with neither is Main Control Room only; incidents by
  creator or any in-scope link (plate links never count); credentials by
  person; visitors by host; pass scans by gate (camera name or access
  point); evidence files by the record that owns them (`FindEvidenceOwners`,
  `unknown_full_X` via `unknown_X`); enrollment photos by assigned person or
  `PersonSeenOnCameras`. Commands implement `IScopedRequest.IsInScope`
  (checked by `AuthorizationBehavior` after the role; Admin and the worker
  skip it; a throwing check refuses); a new Operator-level command must be
  scoped or listed in `Sec1ScopeTests`. Lists filter with the same rules;
  the evidence routes ask `EvidenceAccess` and answer 404 out of scope.
- **/eventHub is publisher-only (OPS-2d, D17).** Only the Worker connects,
  with the hub key in the `X-CampusGuard-EventKey` header (`EventPublisher`
  scheme and policy, `Web/Services/EventPublisherAuthentication.cs`; never a
  query parameter). Anyone else gets a plain 401 before a connection exists;
  the challenge switches status-code pages off, or `/not-found` would turn
  it into a sign-in redirect. The hub never calls `Clients.*`: it hands each
  event to the in-process `LiveEventFeed`, and pages subscribe there
  (`SubscribeAccessEvents`/`SubscribePlateEvents` with
  `CurrentUserScopeService.ReadLiveScopeAsync`), never with a
  `HubConnection` (the Web has no SignalR client package; a test fails on
  one). The feed reads the circuit's database scope for EVERY event (null or
  a failure delivers nothing, Admin is unscoped), one bounded queue per
  subscriber (200, oldest dropped), its reader without the caller's
  ExecutionContext. Live/Polling on the pages = Worker connected or not.
- **Worker's `Program.cs` pins `ContentRootPath = AppContext.BaseDirectory`.**
  Reason: `Host.CreateApplicationBuilder` otherwise defaults ContentRootPath
  to the launching shell's CWD, so `dotnet run --project X` from the solution
  root silently loads ZERO json config (the provider is optional — no error).
  This cost a full day to diagnose. Never remove it.

## Cameras: the database is the source of truth

- Cameras live in the **`Cameras` DB table**, managed from the dashboard's
  `/cameras` page. `appsettings.json` only SEEDS an empty table, and the seed
  is `USB Camera`, source `0` = the webcam (scratch runs must override it).
- Consequence: **editing appsettings does NOTHING while the table has rows.**
  If camera config seems "stuck", check the DB first. Never delete the live
  database to force a re-seed.
- The worker reads appsettings **once at startup** (config changes need a
  restart), but re-reads the camera registry every 3 seconds: enabling,
  disabling or editing a camera on `/cameras` takes effect without a restart.
- Camera names contain ':' (e.g. `ANPR [Group: Hostels | ...]`), the .NET
  configuration section separator, so no setting can be keyed by camera name:
  per-camera settings are keyed by camera Id (`...ById`, OPS-2 D20; Id first,
  then the deprecated name keys). `CameraFrameTask.CameraId` carries it.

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
- PERF-1 (2026-12-03): `RecognitionSettings:FaceDetectionMaxSidePx` caps the
  face detector's input long side (0 = full resolution, never upscales);
  boxes map back, so alignment, liveness and evidence stay full-resolution.
  YuNet on a 2688x1520 frame: 281 ms full vs 63 ms at 1280 (i7-1065G7,
  8 threads). The pilot runs global 1280 (both cameras are 4 MP; practical
  face floor ~42 px, below the 50 px quality gate). Each face frame is
  JPEG-decoded once (`DecodedFrame`).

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

## Data layout

A data folder holds `Data\` (facerec.db + -wal/-shm, clips, unknown
snapshots, plate crops, `PlateWatchlist.json`), `Enroll\` (face photos) and
`Logs\` (worker-/web-<date>.log, next to `Data\`, kept 90 days by the
loggers themselves). Only `DatabasePath` and
`EnrollPath` are configured (`RecognitionSettings:*` in both apps, plus
`Dashboard:DatabasePath` in the Web); every other path derives from the DB
file's folder, so the two apps must always point at the SAME file. The repo
appsettings default to `D:\CampusGuardData\Data\facerec.db`, which is NOT
the live data: the pilot's paths come from the runtime config (see
Locations). If the paths are ever blanked, code falls back to relative paths
under bin, so keep them absolute. `PlateWatchlist.json` is hot-reloaded.

Retention (SEC-1 commit 4, D8-D12): `RetentionSweeper` in the Worker
deletes evidence FILES per category after its own age (`Retention:*Days`,
0 = never; `match_`, `unknown_`/`unknown_full_`, `review_`, `plate_`,
clips, ANPR shadow diagnostics, dataset exports, crash-orphaned staging
files), never an active incident hold (reloaded before each category).
Rows are kept: `MarkEvidenceExpired` (all THREE databases) clears the
pointer and stamps `EvidenceExpiredUtc`; plate crops become `Expired`. A
null pointer with `EvidenceExpiredUtc` set is expired, not legacy: never
guess a neighbouring file for it (Camera Matches). Plate alerts carry
`Alerts.PlateEventId`, so an incident on the alert holds crop and clip.
Shipped `Enabled=false, DryRun=true`; enabling is the owner's call
(`docs/DEPLOYMENT.md`). OPS-2 rollback guard: `Start-CampusGuard.ps1`
refuses a release whose `RELEASE.json` lacks the `retention-dry-run`
capability while the effective `Retention:Enabled` is true (pre-SEC-1
releases ship `true` and ignore DryRun). Never swept: Enroll, the ANPR review ledger,
`anpr-benchmarks`, backups, logs. File names are never logged by the sweep
(match crops carry person names).

## Health alerts (OPS-2c)

- Rules in `HealthAlertRules` (`Core/Application/SystemHealth/HealthWatch.cs`):
  `WorkerStale` (3 min) judged by the Web's `HealthWatchService`;
  `CameraOffline` (5 min) judged by `CameraWorker` from the camera's LAST
  FRAME (`CameraOutageClock`, persisted `DeviceHealth.LastFrameUtc` in all
  THREE databases, kept by COALESCE when a save carries none; a reconnect
  without frames never ends an outage); `DashboardUnreachable` (5 min)
  judged by the Worker's `DashboardWatchService` (hub disconnected AND
  `/healthz` failing). Thresholds 1..1440 on /alerts.
- One alert per episode: key `health:<kind>:<subject>:<start UTC second>`,
  appended to `Alerts.Message` as ` [key]` (restarts find it in recent
  alerts) and used as the outbox idempotency key (`NotifyEpisode`, dedupe
  since the episode start). Restored only after an opened one. A condition
  alerts only after THIS process saw it for min(threshold, 60 s): no false
  alarm after a planned restart. `HealthAlertPublisher` writes row, Event
  Log and email.
- Notifications live in `Infrastructure/Notifications` (moved from the
  Worker) and both hosts register them (`AddCampusGuardNotifications`).
  ONLY the Worker seeds `AlertRules` (`AlertRuleSeeding.Seed`; RuleKey is
  not unique, so two seeders would duplicate); the Web is `ReadOnly` and uses
  defaults for a missing health rule. Both hosts sweep the outbox (atomic
  claims: a row is sent once).
- Event Log: source `AlertSettings:EventLogSource` (default `CampusGuard`,
  created only by `Install-Services.ps1`; the apps never create one). IDs
  1001/1002/1003 opened (WorkerStale/CameraOffline/DashboardUnreachable),
  +100 restored. Scratch runs set the source empty or to `CampusGuard-OPS2S`
  (`/verify`), never the real one.
- Banner: `Components/Layout/HealthBanner.razor` in MainLayout (signed-in
  only); camera lines are filtered by `UserScope`
  (`HealthBannerSnapshot.VisibleTo`), the Worker line is for everyone.
- SMTP password: `AlertSettings:Email:PasswordFile`
  (`secrets\smtp\smtp-password.dp`, `enc:v1:`, purpose
  `ProtectedSecretFile.SmtpPasswordPurpose`), read at each send; capability
  `health-alerts`.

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
- Roles are enforced on the SERVER (SEC-1 3a, D14/D15): every request the
  Web sends to change data or read secrets implements `IAuthorizedRequest`
  with `[RequiresRole(AccessControl.Operator|Admin)]` (no attribute =
  Admin). `AuthorizationBehavior` (innermost) checks `ICurrentActor`, the
  account AS THE DATABASE HOLDS IT NOW, and throws `AccessDeniedException`
  (audited `AccessDenied`). Web = `WebCurrentActor`, Worker = `SystemActor`;
  with neither (`NoCurrentActor`) every authorized request is refused. A new
  Web command must be annotated (a test fails otherwise). Hidden buttons
  are UX only. VIP/Blacklist enrollment, alert rules, ANPR tools, the
  vehicle registry and camera tests are Admin-only; nobody changes their own
  role or active flag.
- Sessions follow the database (D16): the cookie is re-checked every
  `AuthSecurity:CookieRevalidationMinutes` (5) in `OnValidatePrincipal`,
  circuits every `CircuitRevalidationMinutes` (1), and at once after
  `UserSecurityEvents.Touch` (account/password change). A password-stamp
  claim ends other sessions after a password change; a rejected session is
  signed out and audited `SessionRevoked`. `CurrentUserScopeService` takes
  the role from the database, never from the cookie.
- Passwords (D17/D18): `PasswordPolicy` = 12..128, not the username, not the
  old default (matched by SHA-256 only; the literal must never appear in the
  repo, a test hashes every 12-character token). A password that fails it
  at sign-in sets MustChangePassword, enforced on the server by
  `UsePasswordChangeGate` (HTTP: GET -> /change-password, else 403) and
  `MustChangePasswordGate` (in-circuit). No default admin: only an EMPTY
  Users table seeds `admin` with a random one-time password in
  `<AuthSecurity:InitialAdminPasswordFolder>\initial-admin-password.txt`
  (owner+SYSTEM ACL, never logged, deleted after the first change). New
  accounts get a generated temporary password shown once. `/logout`
  requires the antiforgery token (the form lives in the profile menu).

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
- Dahua cameras lock out after repeated bad auth for a few minutes (401
  loop) - wait, don't hammer. Both pilot cameras (`Main Gate` .108 and
  `ANPR` .208) stream the 2688x1520 main stream (subtype=0).
- Open backlog (2026-12-03):
  - OPS-2 per-camera settings by camera Id (commit 7, done in code):
    `CameraFaceDetectionMaxSidePxById`, `AnprCameraRoiById` (Id, then name
    keys with a startup warning, then the global value / whole frame). The
    `Office` plate-search default is gone; its calibration is in
    `docs/DEPLOYMENT.md` (a test binds it from there).
  - Control-room camera assignments (`UserCameras`) are keyed by camera
    NAME, so a rename on /cameras drops them: key them by camera Id (owner
    request 2026-12-07; events still store names).
  - OPS-2 commit 8 (done in code): `MinDetectionScore` is YuNet's threshold
    and the quality gate's (`FaceDetectionThreshold`, 0.8, 0.5..0.99 else a
    warning and 0.8); the production `worker.json` sets it and
    `MaxCvThreads` 2 (LIVE-1), measured again with 1, 2 and 4 on the
    deployment PC, and the ANPR check 2 rule (PC CPU at most 80 %, dropped
    frames not above `Face`): `docs/DEPLOYMENT.md`. `FrameIntervalMs` only if
    the CPU stays above about 80 % (LIVE-1 report).
  - The `ANPR` camera's `Purpose` is `Face`; owner decision: `Plate` in the
    deployment window after two checks (live view sees the lane at plate
    distance; CPU with `Plate` not above `Face`), else it stays `Face`,
    written down (`docs/DEPLOYMENT.md`, ANPR camera).
  - SEC-1 (in progress on `sec/sec-1`; decisions and inventories in
    `docs/security/SEC-1/`). Retention and 90-day logs (commit 4, done in
    code, shipped off/dry run): see Data layout; the pilot still deletes
    nothing until the owner enables it. Control-room scope on commands, lists and
    evidence (commit 3b, done): see Architecture decisions.
    Roles, sessions and accounts (commit 3a, done): see Login hardening.
    Credentials (commit 2, done in code): the
    first start of a SEC-1 release moves URL userinfo into
    `Cameras.SourceCredential` (`enc:v1:`, Data Protection, key ring at
    `DataProtection:KeyRingPath`); the LIVE database keeps plain text until
    the owner's deployment window (runbook in `docs/DEPLOYMENT.md`).
    Audit (commit 1, done): camera
    create/edit/delete was already audited; alert-rule edits, alert
    acknowledgements, role/activation changes, scope diffs, hold refreshes,
    incident links, failed password changes, logout and seeding now are.
    `AuditLogs` is append-only (triggers) and rows are clipped by
    `AuditText.Bounded` identically in all three databases.
  - OPS-2 health alerts (commit 3, done in code): see Health alerts; the
    owner sets up email (`Set-SmtpPassword.ps1`) in the deployment window.
  - OPS-2 /eventHub (commit 4, done in code): publisher-only, scoped
    in-process feed for the pages; see Architecture decisions.
  - OPS-2 HTTPS on the LAN (commit 5, done in code, off until the window):
    `Https` section of web.json, `LanHttps` in the Web. HTTPS on
    BindAddress:5194 with a LocalMachine\My certificate, plain HTTP only on
    127.0.0.1:5193 for the Worker hub and /healthz (no UseHttpsRedirection),
    `__Host-CampusGuard.Auth`, HSTS 30 days; Production refuses any LAN
    binding over plain HTTP. Capability `https-lan`; certificate and
    firewall scripts and the window checklist in `docs/DEPLOYMENT.md`.
  - OPS-2 services under a dedicated account: done (commit 2, virtual
    accounts `NT SERVICE\CampusGuardWeb` and `NT SERVICE\CampusGuardWorker`).
  - CLEAN-1 follow-ups (CLEAN-1 done 2026-12-04; `refs/codex/*` dropped and
    pruned): remove the two `D:\CGTmp` rollback folders after the live
    camera check; drive D: has no BitLocker; the DB copies in
    `Archive\patch-backups-sensitive` still hold unredacted `Cameras.Source`;
    dormant biometric copies in `D:\CampusGuardData\{Data,Enroll,Quarantine}`
    and `D:\CampusGuardDevelopment\CameraTest` await an owner decision.
  - Live check of PERF-1 once the cameras are back ("Face detection runs at
    1280x724" per camera, fps, CPU, queue drops, gate distances, evidence,
    clips).

## Conventions

- Preserve line endings exactly (see Line endings). New files: CRLF.
- UI look: compact and light, "the TyreBook look" (UI-T, 2026-12-10; a dark
  theme with the same structure stays). Follow `docs/ui/DESIGN-GUIDE.md`,
  build pages from the shared components (`docs/ui/COMPONENTS.md`) and use
  the tokens in `wwwroot/css/campusguard-ui1-shell.css` (Outfit for text,
  JetBrains Mono for numbers); the approved mockup is
  `docs/ui/mockups/OverviewTB.dc.html`. Do not copy the styles of the older
  pages (`Vehicles.razor`, `Cameras.razor` ...): they keep the old look
  until they are redesigned. `@rendermode InteractiveServer` on every
  interactive page.
- Commit after each working milestone (see Git workflow). Camera credentials
  live only in the database (`Cameras.Source`), never in tracked files.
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

## Git workflow

- One branch per milestone (`perf/perf-1`, `ops/dep-1`, `house/house-1`), one
  agent per branch.
- Stage by explicit path; never `git add -A` / `git add .`.
- Never commit biometric data, databases, evidence, logs or secrets
  (`.gitignore` blocks the usual suspects; do not rely on it alone).
- `master` moves only by fast-forward, done by the owner. Never merge.
- Remote: `origin` = the private GitHub repository `aliwazir101/CampusGuard`
  (since 2026-12-07).
- Push routine: sessions never push (no `git push`, no force push, no history
  rewrite). After each commit a session reports "ready to push" with the
  hash; the owner scans with gitleaks (`gitleaks git --redact` in the repo
  root picks up `.gitleaks.toml`: gitleaks' default rules plus ours for RTSP
  `user:password@`, hub keys, `Password=` in connection strings and JSON
  passwords) and pushes that commit. An allowlist entry in `.gitleaks.toml`
  names a file and the shape of the line, a placeholder or a commit, never
  a secret value.

## Build and test

- `dotnet build CampusGuard.slnx`: 0 warnings, 0 errors.
- `dotnet test CampusGuard.Tests`: full suite green. The perf harness is
  opt-in (`CAMPUSGUARD_PERF=1`, `--filter Category=Perf`) and shows as 2
  skipped otherwise (frame path, and REC-1 R4 track fusion cost).
- Tests create temp files only through `TestTempRoot`
  (`%TEMP%\CampusGuardTests\<run>`, removed on dispose and at process exit,
  stale runs removed after a day). A guard test fails on direct
  `Path.GetTempPath()` / `GetTempFileName()` use in tests.
- UI-contract tests find sources by walking up to `CampusGuard.slnx`: run the
  tests inside the repo, not from a copied bin folder.
- `/verify` only ever runs the apps against a scratch folder under `%TEMP%`.

## Line endings

The repo is mixed: most files LF, about 235 CRLF and about 20 mixed
(including `CameraWorker.cs`, `IFaceDatabase.cs` and the three DB
implementations). `.gitattributes` is `* -text`, so bytes are committed as
they are. Run `git ls-files --eol <file>` before editing; the Edit tool can
strip CR on mixed or CRLF files, so verify the bytes afterwards (`w/` must
equal `i/`). In Git Bash, grep/sed/awk hide CR: never judge line endings
with them.

## PowerShell 5.1 gotchas (met in DEP-1)

- `$PSScriptRoot` is empty inside `param()` defaults: resolve it in the body.
- Variable names are case-insensitive: `$release` silently overwrites a
  `[string]$Release` parameter.
- `Get-FileHash` (and module auto-import) honour `-WhatIf` and then return
  nothing: hash with .NET `SHA256` in scripts that support `-WhatIf`.
- `Process.Start` hands every inheritable handle to the child, so a
  long-running child keeps the caller's pipes open and a piped launcher never
  returns. Start children with an explicit handle list (see
  `deploy\CampusGuard.Common.ps1`).
- Never name helpers after built-in aliases (`h` is `Get-History`; its error
  message once echoed a secret).
- Without a BOM, 5.1 reads scripts as ANSI: keep `.ps1` files ASCII.

## Secrets

- Never print or store hub keys, passwords, RTSP credentials or `LOGIN.txt`
  contents; mask them in every output, log excerpt and report.
- Never `SELECT` the `Cameras.Source` or `Cameras.SourceCredential` columns
  (the live database still has RTSP credentials in plain text until the
  SEC-1 migration and password rotation); read `Id, Name, Purpose, Enabled`
  only.
- SEC-1 camera credentials: `Source` never carries userinfo (all three
  databases refuse it in `SaveCamera`); the protected userinfo is composed
  in only at connect/test time (`CameraConnectSource`,
  `TestCameraStreamCommand`) and fails closed when unreadable. Mask URLs in
  logs and UI with `CameraSourceUrl.Redact`. Never delete the key ring:
  lost keys make every stored camera password unreadable.
- The EventHub key lives only in
  `D:\CampusGuardRuntime\secrets\production.hubkey.dpapi` (console mode:
  DPAPI, the operator's Windows user; `Start-CampusGuard.ps1` puts it into the
  child process environment) and, under the services, in
  `secrets\hubkey\production.hubkey.dp` (`enc:v1:`, the key ring; created by
  the Web). The keys in the repo appsettings stay blank.
- The alert mailbox password exists only in
  `secrets\smtp\smtp-password.dp` (key ring). Never print it; scratch checks
  compare it by hash.
- One-time administrator passwords (`Reset-AdminPassword.ps1`) exist only in
  `secrets\admin-reset\*.txt` (the operator + SYSTEM). Never read, print or
  copy a live one; in a scratch check read it inside the script only.
