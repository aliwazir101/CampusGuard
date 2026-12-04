# CampusGuard SEC-1: Phase A report (hand-off for Phase B)

Branch `sec/sec-1` was cut from `master` at e937a1b. No code has changed.
Start checks: the tree was clean, no CampusGuard process was running, and `dotnet build` gave 0 warnings and 0 errors.

Detailed inventories in this folder:
- credentials-inventory.md
- retention-inventory.md
- authz-inventory.md
- audit-inventory.md

No secret value, `Cameras.Source` value, face image or live/runtime path was read.

## Summary

**Credentials.**
- The camera password sits in plain text in `Cameras.Source`. It travels inside the URL through `CameraDevice` and `CameraDto` to 12 Web pages and the Worker.
- Where the URL is displayed, it is masked. Three real leaks remain:
  - `--enroll` mode logs the raw URL (EnrollmentCapture.cs:103-105).
  - The /cameras search box matches against the raw URL, which lets someone test guesses at a password (Cameras.razor:3489).
  - All six masking helpers cut at the first `@`. An unescaped `@` in a password leaks the rest of the password (CameraWorker.cs:3838, OpenCvCameraAdapter.cs:649).
- ASP.NET Data Protection is not configured anywhere. The Web's cookie keys sit in the operator's Windows profile.
- **Recommendation:** Data Protection with one key ring shared by Web and Worker in `D:\CampusGuardRuntime\keys`, keys protected by DPAPI at LocalMachine scope.
  - Move the credential out of the URL into a new protected column, `Cameras.SourceCredential` (`enc:v1:...`).
  - `Source` becomes a URL with no credential, so it is harmless in logs, the UI, search, DTOs and backups.
  - Plain text exists only in memory, at connect time and when testing a stream.

**Retention.**
- Why `review_*` is never deleted: the sweep lists only `unknown_*.jpg` and `match_*.jpg` in `unknown\` (RetentionService.cs:112-113). `review_` files were added to that folder later, and nobody added the pattern.
- Also never deleted:
  - ANPR diagnostics: shadow crops, full-frame rejected and ROI overlays, JSONL files, export zips that contain crop copies.
  - Staging files orphaned by a crash.
- One setting covers faces, full frames and plates. There is no dry-run.
- After a sweep, DB rows keep pointing at the deleted files.
- Plate evidence cannot be put on hold: `Alerts` has no link to the plate event.
- The production template has `Enabled=false` (deploy/config/production/worker.json:20-22). The code default and the repo appsettings both have `true`.

**Authorization.**
- No Viewer or anonymous mutation path was found. Every handler a Viewer can reach re-checks the role.
- The gaps:
  1. **Stale roles.** Role comes from the 8-hour sliding cookie (Program.cs:42-49, 476) and is never re-checked.
     - A deactivated Admin can re-activate themself (Users.razor:714).
     - An Operator demoted to Viewer passes the page's `CanManage` check, then skips the enrollment scope check, because that check runs only when the DB role is exactly Operator (EnrollPersonWithPhotos.cs:286).
  2. **Scope not checked (26 Operator actions).** The role is checked but the target's control room is not. Affected: incidents, visitors (including the pass scan, which can open a mapped gate), RFID/QR credentials, the unknowns queue, alert acknowledge, enroll-from-unknown, ANPR dataset.
  3. **Campus-wide changes open to Operators (9 actions).** Alert rules (an Operator can switch off SpoofAttempt/Blacklist alerts, Alerts.razor:1202, 1241), plate watchlist, registered vehicles, ANPR readiness.
  4. **Evidence endpoints only require sign-in.** Any Viewer can fetch any snapshot, clip, plate crop, or any person's enrollment photo by sequential id (Program.cs:228-270).
- Also:
  - The default admin password is a literal in Program.cs:144, and the same literal pre-fills every new user's password.
  - "Must change password" is enforced only on the client.
  - Passwords need only 6 characters.
  - `SuccessRehashNeeded` is treated as a failed login.
  - Logout is open to CSRF.
  - System Logs (names, plate texts) and Face Compare (1:N against the whole gallery) are open to Viewers.

**Audit.**
- Camera create/edit/delete **is** audited already (SaveCamera.cs:81, DeleteCamera.cs:23), so the CLAUDE.md backlog line is out of date. The entry does not say whether the credential changed.
- Not audited: alert-rule edit/enable/disable, alert acknowledge, retention sweeps, hold refresh, incident links, failed password change, logout, startup seeding.
- Details are thin (counts, no before and after values).
- Three entries can hold secrets:
  - a password typed into the username box (LoginFailed)
  - raw QR credential IDs
  - visitor pass-code tails
- Postgres caps the audit columns at 100/50/255/1000 characters; SQLite and Mock do not.

**Plan.**
- Commits on `sec/sec-1`, in order: audit, then credentials, then authorization (3a + 3b), then retention.
- The credentials commit carries the operational risk. A wrong key-ring setting fails closed (cameras stay offline). After the migration, rolling back to an older release needs the pre-migration DB backup, because old code cannot read `SourceCredential`.

## 1. Camera credentials

Credential storage options (key management is Data Protection in all three):

| Option | For | Against |
|---|---|---|
| A. Protect the whole `Source` in place | No schema change | Every reader (12 pages and the Worker) must unprotect; host/path unreadable for health, search and display; the protected value can exceed Postgres `VARCHAR(255)`; the enable toggle round-trips the blob |
| A'. Token inside the URL (`rtsp://enc:v1:...@host`) | No schema change | `:` in the token collides with `user:pass`; the maskers misfire; parsing hacks |
| **B. New column `SourceCredential` (recommended)** | `Source` stops being secret everywhere; plain text only at connect/test; additive column in the existing `EnsureColumn` / `ADD COLUMN IF NOT EXISTS` style | Schema change in all three implementations; new Keep/Replace/Clear save semantics |
| C. Separate `CameraCredentials` table | Same security as B; per-table grants possible later on Postgres | Joins, delete/rename handling, more `IFaceDatabase` methods, and no gain on SQLite |

Design (B):

**Core**
- `CameraSourceUrl` (Split, Compose, Redact): one masker that knows where the URL authority ends. It replaces the six existing ones.
- `ICameraCredentialProtector` (`Protect`, `TryUnprotect`).
- `CameraDevice.SourceCredential` (entity only).
- `CameraDto` gets `HasCredential` and no credential field.
- `SaveCameraCommand` gets `CredentialChange` (Keep / Replace(user, pass) / Clear). Keep reuses the stored value unchanged, so re-saving does not restart the pipeline.

**Infrastructure**
- `AddCampusGuardDataProtection`, used by both apps:
  - `SetApplicationName("CampusGuard")`
  - `PersistKeysToFileSystem(DataProtection:KeyRingPath)`
  - `ProtectKeysWithDpapi(protectToLocalMachine: true)`
  - Production refuses to start without a key-ring path: no ephemeral keys.
- The purpose string is `CampusGuard.CameraCredentials.v1`.
- The three `SaveCamera` implementations reject a `Source` that contains a username and password (fail closed). No path can write plain text, including the Worker's appsettings seed (CameraWorker.cs:958), which bypasses the command today.

**Worker**
- Composes the URL only at `ConnectAsync` (CameraWorker.cs:1138).
- If unprotecting fails, the camera is not opened: health shows "Credential unreadable: re-enter the password on /cameras", one error is logged without the value, and no connection is attempted without credentials (that would trigger the Dahua 401 lockout loop).
- `RequiresRestart` also compares `SourceCredential`.

**Web**
- The wizard stops holding `_storedNetworkPassword` and uses Keep instead.
- Test-stream unprotects on the server (the page is Admin-only).
- Search runs on the URL without credentials.
- The enroll-mode log line is redacted.

**Migration**
- Runs at startup in both apps and is idempotent. Every row whose `Source` contains a username and password is split, protected and written back with one UPDATE, so each row changes atomically. Rows without credentials are skipped, and two concurrent runs are harmless.
- SQLite keeps the old bytes in free pages and in the WAL. The connection therefore gets `PRAGMA secure_delete=ON`, and the migration ends with `wal_checkpoint(TRUNCATE)` through a new `IFaceDatabase.ScrubFreedPages()` (Postgres: no-op, VACUUM noted; Mock: no-op).

**Key loss (stated plainly)**
- The key files are DPAPI-LocalMachine encrypted and work only on this Windows installation.
- Losing `keys\` (OS reinstall, new machine, deleted folder) means every camera password must be re-entered on /cameras, and every dashboard user must sign in again.
- Backup: `Backup-LiveData.ps1` copies `keys\` with every backup (restore on the same machine only).
- Data Protection never deletes old keys. Keys rotate every 90 days, and the old files must stay.
- LocalMachine DPAPI lets any local process decrypt the key files, so the folder ACL is the local boundary: Administrators, SYSTEM, the operator account, and later the OPS-2 service account.
- A certificate-protected key ring (restorable on a new machine) is deferred to OPS-2.

Tests:
- Round-trip protect and unprotect.
- Migration from plain text to protected; a second run is a no-op and leaves the protected value untouched.
- A different key ring: `TryUnprotect` returns false, the mock adapter sees zero `ConnectAsync` calls, and health reads "Credential unreadable".
- The guard rejects a URL with credentials in Sqlite, Mock and Postgres (source check).
- The raw DB file and WAL contain no plaintext password after migration.
- Reflection: `CameraDto`, AccessLogDto and PlateEventDto have no credential field.
- `GetCamerasQuery` output has no URL credentials.
- Redactor: `@` in the password, IPv6 host, credentials in the query string.
- Captured logs of a connect failure and of enroll mode do not contain the password.
- Keep, Replace and Clear behave as specified.
- A credential change triggers a restart.
- The audit row shows `credential=changed` and not the value.

## 2. Evidence retention

| Artefact | Writer | Location (under Data\) | DB reference | Retention today | Hold-aware |
|---|---|---|---|---|---|
| Known-match face crop | CameraWorker.cs:3696-3736 | `unknown\match_*` (name in file name) | AccessLogs.SnapshotFile | 30 d (RS:113) | yes, via AccessLog |
| Coverage-review crop | CameraWorker.cs:1593-1599 | `unknown\review_*` | AccessLogs.SnapshotFile | **NONE** | n/a |
| Unknown face crop | CameraWorker.cs:3738-3786 | `unknown\unknown_*` | AccessLogs, UnknownPersons.BestSnapshotFile | 30 d | yes |
| Unknown full frame (4 MP) | CameraWorker.cs:3763-3776 | `unknown\unknown_full_*` | none (derived) | 30 d (matches `unknown_*`) | via AccessLog only |
| Clips | ClipService.cs:81-219 | `clips\*.mp4` | AccessLogs/PlateEvents.ClipFile | 30 d | face yes, plate no |
| Plate crops | CameraWorker.PlateCrops.cs:14-62 | `plates\plate_*` | PlateEvents.CropFile | 30 d | no in practice |
| ANPR shadow crops, rejected/ROI full frames, JSONL | CameraWorker.cs:3433-3625, AnprShadowAuditWriter.cs:79-107 | `anpr-shadow\...` | none | **NONE** | no |
| ANPR review ledger, export zips | AnprDatasetReviewService.cs:800-930 | `anpr-shadow\reviews`, `exports\*.zip` | none | **NONE** | no |
| Enrollment photos | EnrollPersonWithPhotos.cs:335, Persons.razor:3254-3299 | `Enroll\person-*` | FaceEmbeddings.SourceFile | none (gallery; no person delete exists) | n/a |
| Staging orphans | each writer | `.face-*.jpg`, `.plate-*.jpg` | none | **NONE** | n/a |
| Liveness crops, quarantine, visitor/card photos | none written (quarantine origin UNSURE) | | | | |

**Proposed settings** (`Retention:*`; `0` means never delete that category):

| Key | Covers | Proposed default |
|---|---|---|
| `Enabled` | master switch | **false** (also in code) |
| `DryRun` | log and audit only, delete nothing | **true** |
| `FaceMatchDays` | `match_*` | 30 |
| `UnknownFaceDays` | `unknown_*`, `unknown_full_*` | 30 |
| `ReviewFaceDays` | `review_*` | 30 |
| `PlateCropDays` | `plate_*` | 30 |
| `ClipDays` | `*.mp4` | 30 |
| `AnprDiagnosticsDays` | anpr-shadow crops, rejected, roi, jsonl | 14 |
| `AnprExportDays` | anpr-shadow exports zips | 7 |
| `StagingOrphanHours` | `.face-*`, `.plate-*` | 24 |

Not swept by age: Enroll photos, the ANPR review ledger (ground-truth labels), benchmark text, logs (they keep their own 14-file rule).

**Behaviour**
- Holds:
  - Holds are reloaded before each category, which closes the gap where a hold created during a sweep was missed.
  - Pending and Held holds stay exempt whatever the incident's status.
  - Incidents created from plate alerts now hold the crop and the clip. This needs a new `Alerts.PlateEventId` column, written by PlateObservationStore.cs:52.
- Dry-run:
  - Logs, per category: files, bytes, oldest and newest, and how many were skipped because of a hold.
  - Never logs file names at Information level, because names contain person names and plate texts.
  - Writes one `RetentionDryRun` audit row per sweep.
- DB rows whose files were deleted:
  - The row is kept (attendance and analytics need AccessLogs history).
  - The pointer is cleared and `EvidenceExpiredUtc` is stamped, on AccessLogs, UnknownPersons and PlateEvents (`CropStatus='Expired'`).
  - Pages show an honest "Evidence expired by retention" state.
  - Deleting rows is deferred.

Tests (with `TestTempRoot` and fake files with set timestamps):
- Each category is deleted after its own age. `review_*` and `unknown_full_*` are covered explicitly.
- A held file survives.
- A hold added between categories is respected.
- Dry-run deletes nothing and writes a summary row.
- Pointers are cleared in all three implementations.
- A plate incident holds both the crop and the clip.
- The shipped configs (repo appsettings and production template) and the code default are all off.

## 3. Authorization

| Gap | Where | Fix |
|---|---|---|
| Stale role (all roles) | Program.cs:42-49, 476; CurrentUserScopeService.cs:38-55 caches per circuit | A Core `ICurrentActor` reads role and IsActive from the DB for every command; the cookie `OnValidatePrincipal` re-checks the DB every 5 minutes; a revalidating auth-state provider ends live circuits within 1 minute; nobody can deactivate or demote themself |
| No server-side role/scope layer | Core DependencyInjection.cs:31-33 (no behavior); only Incidents and the screening override check | `IAuthorizedRequest` (required role + scope target) and an `AuthorizationBehavior` in the custom dispatcher. Worker uses a `SystemActor`. Refusals throw and write an audit row |
| Scope not checked (26) | Persons.razor:3251, 3327; Alerts.razor:1169; Incidents.razor:974, 1033, 1114, 1192, 1231, 1253, 1271; Visitors.razor:1232, 1265, 1281, 1295, 1309 (gate), 1356, 1372; Credentials.razor:2659, 2717, 2759; Unknowns.razor:2552, 2561, 2570, 2579; AnprDataset.razor:536, 544, 598 | Scope rules per decision D13; lists filtered on the server with the same rule |
| Campus-wide changes open to Operators (9) | Alerts.razor:1202, 1241; Vehicles.razor:3699, 3762, 3811, 3866; AnprReadiness.razor:301, 334, 357 | Admin-only (decision D14) |
| Evidence endpoints check sign-in only | FaceSnapshotEndpoint.cs:11, PlateSnapshotEndpoint.cs:10, Program.cs:273 (clips), 228-270 (enrollment photo by id) | Find the record that owns the file, then check its camera or person is in scope. Needs `IFaceDatabase.FindEvidenceOwner` in all three, plus indexes on the file columns |
| Accounts | Program.cs:144 literal; Users.razor:531, 633 reuse it; PasswordChangeRedirector.razor (client-side only); 6-char minimum; `SuccessRehashNeeded` = failure (Program.cs:456, ChangePassword.razor:293) | Decisions D17 and D18; `MustChangePassword` enforced on the server for every page and endpoint |
| Logout CSRF; antiforgery order | Program.cs:499, 165-168 | POST logout with antiforgery; `UseAntiforgery` after authentication |
| Viewer reads | SystemLogs.razor:9; Persons.razor:2819-2961 | Decision D15 |

Tests:
- Viewer is refused for every `IAuthorizedRequest` command (one enumerated test case per command).
- An out-of-scope Operator is refused for each scoped command.
- A demoted or deactivated user is refused even with an old cookie role.
- Endpoints refuse out-of-scope users (through extracted endpoint functions).
- A source-scan guard: every command sent from a `.razor` file implements `IAuthorizedRequest`.
- No password literal appears in the source.
- Password policy is enforced; a password that needs rehashing is accepted.
- The scratch `/verify` run checks that an anonymous `/_blazor/negotiate` is refused. It is UNSURE today whether `RequireAuthorization` covers `/_blazor`.

## 4. Audit

Today:
- `AuditLogs` (Id, TimestampUtc, Username, Action, Target, Details) is append-only by convention only (no trigger), never pruned, and written after the change in a separate statement.
- There are about 75 action names (see audit-inventory.md).
- The table is load-bearing: enrollment overrides are read back from it (OpenCvFaceGallery.cs:474-511).

Proposed entries (none ever contains a password, URL credentials, hub key or file name that carries a person's name):

| Action | Actor | Details |
|---|---|---|
| CameraCreated / CameraUpdated / CameraDeleted (extended) | user | changed fields before and after; `credential=set/changed/unchanged/cleared`; host:port |
| CameraCredentialsMigrated, CameraCredentialUnreadable | system | count / camera name (once per start) |
| AlertRuleUpdated, AlertRuleEnabled, AlertRuleDisabled, AlertRulesSeeded | user / system | rule key, fields changed, recipient count. No UI to create or delete rules exists today |
| AlertAcknowledged | user | alert id |
| UserUpdated (before and after), UserRoleChanged, UserActivated / UserDeactivated, ScopeChanged (names and ids added and removed) | user | |
| PasswordChangeFailed, Logout, SessionRevoked, DefaultAdminSeeded, AccessDenied | user / system | command type and target id for AccessDenied |
| RetentionSettingsChanged | system | effective settings at startup when they differ from the last recorded row |
| RetentionSweep / RetentionDryRun / RetentionSweepSkipped | system | per category: files, bytes, skipped for holds, pointers cleared |
| EvidenceHoldRefreshed, IncidentLinked | user | incident id, area, counts (Held and Released already exist) |

Hardening:
- An unknown username in LoginFailed is stored as `unknown#<SHA-256 prefix>`, in Serilog as well.
- QR credential IDs and visitor pass codes are masked to the last 4 characters.
- SQLite and Postgres triggers block UPDATE and DELETE on AuditLogs.
- Postgres audit columns change to TEXT.
- Details are capped at 1000 characters in all three implementations.

Tests:
- One test per new action, scanning Target and Details for the test password and URL credentials.
- SQLite refuses UPDATE and DELETE.
- The Postgres schema text is checked by a source test.

## 5. Phase B commit plan

| # | Commit | Main files | Schema (all three in sync) | New tests | Risk |
|---|---|---|---|---|---|
| 1 | `sec(SEC-1a)` audit coverage and hardening | Core Audit (new AuditActions/AuditDetails), Alerts/AlertsQueries.cs, Users, Incidents, Credentials, Visitors; Web Alerts.razor, Program.cs, ChangePassword.razor; 3 DBs; CLAUDE.md line fix | SQLite and Postgres append-only triggers; Postgres AuditLogs to TEXT; Mock gets the lock it lacks | coverage with no secret, append-only, schema | Low |
| 2 | `sec(SEC-1b)` camera credentials protected at rest | Core CameraSourceUrl, protector interface, SaveCamera, GetCameras, Entities; Infrastructure DataProtection setup, protector, migration, 3 DBs, OpenCvCameraAdapter, RtspValidator, csproj (+DataProtection); Worker Program.cs, CameraWorker.cs, CameraRuntimeConfiguration.cs, CameraConfig.cs, EnrollmentCapture.cs; Web Program.cs, Cameras.razor; deploy templates, Backup-LiveData.ps1, DEPLOYMENT.md, verify SKILL | `Cameras.SourceCredential TEXT NOT NULL DEFAULT ''`; SQLite `secure_delete`; `ScrubFreedPages()` | the credential tests in section 1 | **High** (operational) |
| 3a | `sec(SEC-1c)` roles, sessions, accounts | Core authorization behavior, `ICurrentActor`; Web CurrentActor, Program.cs (revalidation, MustChangePassword gate, logout POST, seed, rehash), Users.razor, ChangePassword.razor, the 9 Admin-only pages, SystemLogs, Persons (Face Compare) | none | Viewer refused, stale role, policy, no literal | Medium |
| 3b | `sec(SEC-1d)` control-room scope on mutations and evidence | scope rules on 26 commands; filtered lists; snapshot, plate, clip and enrollment-photo endpoints | `FindEvidenceOwner`; indexes on the file columns; Postgres `AccessLogs.Category` gap fixed here (that table is touched) | out-of-scope refused per command and per endpoint | Medium-high (Operators can be locked out if a rule is wrong) |
| 4 | `sec(SEC-1e)` per-category retention with dry-run | Worker Retention settings and service, appsettings, Program.cs; 3 DBs; PlateObservationStore, IncidentEvidenceFeature; evidence-expired state on Unknowns, CameraMatches, Vehicles, Incidents; production template | `EvidenceExpiredUtc` on AccessLogs, UnknownPersons, PlateEvents; `Alerts.PlateEventId`; `MarkEvidenceExpired` | the retention tests in section 2 | Medium (deletion; shipped off with dry-run) |

Each commit builds with 0 warnings and 0 errors, the full suite is green, the scratch `/verify` run passes, and files keep their line endings.

## 6. Steps for the live deployment window

1. Run `Backup-LiveData.ps1` before anything else. This backup is the only way back to a pre-SEC-1 release once credentials are migrated.
2. Audit commit: nothing to do by hand; the triggers are created on first start.
3. Credentials commit:
   1. Create `D:\CampusGuardRuntime\keys` and set its ACL.
   2. Add `DataProtection:KeyRingPath` to both production configs.
   3. Publish the release.
   4. On first start, expect a `CameraCredentialsMigrated count=2` row in the audit log and both cameras connecting.
   5. All dashboard users sign in again.
   6. Take a new backup (it now includes `keys\`).
   7. Per D5: change both camera passwords on the devices, re-enter them on /cameras, then purge or redact the old copies that still hold plain text (the pre-DEP1 backup, Archive\patch-backups-sensitive, the CGTmp rollback DBs).
4. Authorization commits:
   1. Before deploying, check every Operator's and Viewer's camera and person assignments on /users.
   2. After deploying, users sign in again, and anyone still on the default password is forced to change it on the server.
5. Retention commit (it ships disabled; enabling it is your call):
   1. Set `Enabled=true` and keep `DryRun=true`, then restart the Worker. The first sweep runs 2 minutes after start, then every 6 hours.
   2. Read the `RetentionDryRun` audit row and the log.
   3. Set `DryRun=false` and restart. Expect a large first real sweep: months of `review_*` files.

## 7. Decisions (recommended answer in the last column)

| # | Decision | Recommendation |
|---|---|---|
| D1 | Where the protected credential is stored | New column `Cameras.SourceCredential` (option B) |
| D2 | How the key ring itself is protected | DPAPI LocalMachine plus a folder ACL; certificate protection deferred to OPS-2 |
| D3 | Key-ring location and sharing | `D:\CampusGuardRuntime\keys`, shared by Web and Worker (application name `CampusGuard`); Production refuses to start without it |
| D4 | Key-ring backup | `Backup-LiveData.ps1` copies `keys\` with every backup; restore on this machine only; if the keys are lost, re-enter the camera passwords |
| D5 | Old plaintext copies | After migration, change both camera passwords and purge or redact the DB copies that still hold plain text |
| D6 | New NuGet package `Microsoft.AspNetCore.DataProtection` 10.0.x (Microsoft, MIT) in Infrastructure | Yes |
| D7 | `LiveHttpSources` matching | Match against the URL without credentials (the pilot uses only RTSP, so no effect) |
| D8 | Retention categories and default ages | As in the section 2 table; Enroll photos, review ledger, benchmarks and logs not swept by age |
| D9 | Shipped retention config | Code default `Enabled=false`, `DryRun=true`; written out explicitly in the repo appsettings and the production template |
| D10 | DB rows whose files are deleted | Keep the row, clear the pointer, stamp `EvidenceExpiredUtc`; deleting rows deferred |
| D11 | Holds on closed incidents | Keep them until an Admin releases them (today's behaviour) |
| D12 | Plate-evidence holds | Fix in SEC-1 (`Alerts.PlateEventId`) |
| D13 | Scope rules | Unknowns, alert acknowledge, enroll-from-unknown: by camera. Incidents: by linked camera or person, plus incidents the user created. Credentials: by the owning person. Visitors: by host person. Pass scan: the gate must be in scope |
| D14 | Admin-only actions | Alert rules, plate watchlist and import, registered vehicles, ANPR dataset and readiness, Blacklist/VIP enrollment |
| D15 | Viewer access | Remove System Logs and Face Compare; evidence downloads only within scope |
| D16 | Sessions | Keep 8 hours sliding; re-check the DB every 5 minutes (cookie) and every minute (circuit); nobody can change their own role or active flag |
| D17 | Password policy | 12 to 128 characters, no composition rules, refuse the username and the old default; accept passwords that need rehashing |
| D18 | Seed admin and new users | Remove the literal. The first admin gets a random one-time password in `<data root>\initial-admin-password.txt`, deleted after the first change. New users get a random temporary password shown once. "Must change password" enforced on the server |
| D19 | Login username stored on failure | Unknown accounts are recorded as `unknown#<hash prefix>`, never as typed |
| D20 | QR credential IDs and visitor pass codes in audit | Mask to the last 4 characters |
| D21 | Make audit append-only | Yes (triggers); Postgres columns to TEXT; 1000-character cap in all three |
| D22 | Commit order and size | Audit, credentials, authorization, retention; authorization split into 3a and 3b to keep it reviewable |
| D23 | Deferred, with reasons | HTTPS/Secure cookie on the LAN and certificate key protection (OPS-2); DB row retention (needs your attendance-history rule); person delete/offboarding (a feature of its own); BitLocker on D: and backup pruning (ops) |
| D24 | Out-of-date CLAUDE.md line on camera audit | Correct it in commit 1 |
