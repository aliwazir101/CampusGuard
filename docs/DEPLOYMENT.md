# CampusGuard deployment (pilot runtime)

One repeatable runtime, published from a Git commit, started and stopped by script.
All scripts are in `deploy\` and run in Windows PowerShell 5.1
(`powershell -ExecutionPolicy Bypass -File <script>`). Every state-changing script supports `-WhatIf`.

## Layout (`D:\CampusGuardRuntime`)

| Path | What |
|---|---|
| `releases\<yyyyMMdd-HHmm>-<sha>\{Web,Worker}` | Immutable `dotnet publish -c Release -r win-x64` output + `RELEASE.json` (commit, UTC time, SHA-256 of every file, capabilities) |
| `current.txt` | Name of the release Start uses |
| `config\production\web.json`, `worker.json` | Non-secret runtime settings (copied from `deploy\config\production`) |
| `secrets\production.hubkey.dpapi` | EventHub shared key, DPAPI CurrentUser; folder ACL = this user + SYSTEM |
| `keys\` | Data Protection key ring shared by Web and Worker (SEC-1): protects the camera credentials in the database and the sign-in cookies. Key files are DPAPI LocalMachine encrypted; folder ACL = the app account + SYSTEM (`New-KeyRing.ps1`). Both configs name it in `DataProtection:KeyRingPath` |
| `launcher.log` | One JSON line per publish / key / start / stop / backup (no secrets) |

App logs stay where they always were: the `Logs` folder next to the database's `Data` folder.

## Scripts

| Script | Does |
|---|---|
| `Publish-Release.ps1 -Ref <commit\|tag>` | Clean clone of the ref into `build-tmp`, refuses a dirty tree, publishes both apps, writes and verifies `RELEASE.json` with the release's capabilities (see Release capabilities). Does not touch `current.txt`. |
| `Test-Release.ps1 [-Release <name>]` | Re-verifies every file hash of a release and prints its capabilities. |
| `New-HubKey.ps1` | 32 random bytes (hex) to the DPAPI file. Prints only `written <path>`. Refuses to overwrite without `-Force`. |
| `New-KeyRing.ps1 [-Account <user>]` | Creates `keys\` with inheritance removed and full control for the app account (default: current user) + SYSTEM. Re-running re-applies the ACL; never touches key files. |
| `Backup-LiveData.ps1 -LiveRoot <run> -Label <x>` | Refuses while any CampusGuard process runs; copies `Data` + `Enroll` + the `keys\` ring to `D:\CampusGuardData\Backups\<x>-<UTC>` (the `keys` copy gets the restricted ACL before files land in it); verifies every file by SHA-256; writes `BACKUP.json`. |
| `Start-CampusGuard.ps1 [-WebOnly\|-WorkerOnly]` | Verifies the release, applies the rollback guard, then starts Web (waits for `/login` = 200), then Worker. |
| `Stop-CampusGuard.ps1 [-Role All\|Web\|Worker]` | Worker first, then Web, by Ctrl+C on each app's private console; waits 60 s each. |

Start guarantees: environment is child-only (`ASPNETCORE_ENVIRONMENT` / `DOTNET_ENVIRONMENT = Production`; machine/user variables are never set); config JSON is flattened into the child environment (`Section__Key`); the hub key is decrypted straight into the child environment (`EventHub__SharedKey`, `BroadcastSettings__EventHubKey`) and never printed or written; inherited `ASPNETCORE_*`, `OPENCV_FFMPEG_CAPTURE_OPTIONS` and `__` variables are dropped; the child inherits only `NUL` as stdin/stdout/stderr and gets its own hidden console. Start refuses when an unmanaged CampusGuard process runs, the role is already running, the port is taken, the release fails verification, the configured database file / Enroll folder is missing (so a path typo can never create an empty database), or `DataProtection:KeyRingPath` is missing, differs between the two configs, or names a folder that does not exist, or the rollback guard refuses the release (see Release capabilities). In Production the apps themselves also refuse to start without an existing key-ring folder.

Stop guarantees: only `CampusGuard.Web.exe` / `CampusGuard.VisionWorker.exe` under `releases\` are touched, re-identified by executable path right before acting. It never force-kills by itself: `-Force` asks per process, interactively only.

## Configuration rules

* Thresholds, cooldowns, PAD mode, `FrameIntervalMs` (150), `MaxCvThreads` (8), FFmpeg options come from the release's own `appsettings.json` and are not repeated in the runtime config.
* The runtime config must never contain a key, password or token (Start refuses).
* Camera names come from the database. A per-camera setting keyed by name (for example `CameraFaceDetectionMaxSidePx`) cannot address a name that contains `:` because `:` is the .NET configuration section separator. The pilot's current names (`Main Gate [Group: ...]`) all contain `:`.
* Changing the hub key: `New-HubKey.ps1 -Force`, then stop and start both apps.

## Routine operations

```powershell
.\deploy\Publish-Release.ps1 -Ref <commit>
Set-Content D:\CampusGuardRuntime\current.txt <release-name>
.\deploy\Stop-CampusGuard.ps1
.\deploy\Start-CampusGuard.ps1
```

Rollback to an earlier release: stop, write the earlier release name into `current.txt`, start. Do not restore a database backup over newer data unless the database itself is damaged.

Rollback past SEC-1 (camera credentials at rest): a release older than SEC-1 does not read `Cameras.SourceCredential`, so its cameras would connect WITHOUT credentials and get 401 (Dahua locks the account out after repeated failures). Disable the cameras on `/cameras` before such a rollback, or restore the pre-SEC-1 backup only if the database itself must go back.

## Release capabilities and the rollback guard (OPS-2)

`Publish-Release.ps1` records in `RELEASE.json` what the published commit can do: a `capabilities` list computed by Git ancestry in the clean clone. The table is in `deploy\CampusGuard.Common.ps1`, and a capability is never guessed (a commit Git cannot place stops the publish). `Test-Release.ps1` prints the list. A release published before OPS-2 has no list and therefore no capabilities, even when its commit is new enough: publish it again to get them.

| Capability | Introduced by | Used by |
|---|---|---|
| `retention-dry-run` | 40423fd (SEC-1 retention) | the retention rollback guard |

Retention rollback guard: a Worker older than 40423fd ignores `Retention:DryRun` and deletes evidence with its old rules, and those releases ship `"Retention": { "Enabled": true }` in their own `appsettings.json`. `Start-CampusGuard.ps1` therefore refuses every start (also `-WebOnly` and `-WorkerOnly`) while the effective `Retention:Enabled` is true and the release lacks `retention-dry-run`.

* The effective value is the runtime `worker.json` when it sets the key, else the release's own `Worker\appsettings.Production.json` / `appsettings.json`.
* Anything but an explicit `false` counts as enabled, including a value that is missing everywhere or a release `appsettings.json` that cannot be read.
* Only `Retention:Enabled` is checked. The 90-day log cleanup is always on and is not part of the guard.

Every start prints `Rollback guard passed: Retention:Enabled = <value> (<source>); capabilities: <list>.` To start an older release, keep `"Retention": { "Enabled": false }` in the runtime `worker.json` (the shipped file has it).

## SEC-1 upgrade: camera credentials at rest (first start)

The first start of a SEC-1 release moves the plain-text userinfo out of `Cameras.Source` into the protected `Cameras.SourceCredential` column (`enc:v1:` + Data Protection), then rebuilds the database file (`VACUUM`, `secure_delete`, WAL truncate) so the old values survive neither in free pages nor in the WAL. It is idempotent: both apps run it at every start and leave protected rows alone. The first start can take longer while the database is rebuilt.

1. `.\deploy\Stop-CampusGuard.ps1`
2. `.\deploy\New-KeyRing.ps1` (creates `D:\CampusGuardRuntime\keys`, ACL = you + SYSTEM).
3. Copy `deploy\config\production\web.json` and `worker.json` to `D:\CampusGuardRuntime\config\production\` (both now set `DataProtection:KeyRingPath`).
4. `.\deploy\Backup-LiveData.ps1 -LiveRoot <run> -Label pre-SEC1`. This backup still holds the old plain-text passwords: keep it only until step 9.
5. `.\deploy\Publish-Release.ps1 -Ref <commit>`, write the release name into `current.txt`.
6. `.\deploy\Start-CampusGuard.ps1 -WebOnly`. First-start check, in the Web log (`Logs\web-<date>.log`), one line:
   `Camera credential check: N camera(s), 0 already protected, M migrated now, 0 still plain text, 0 failed, 0 with query-string credentials; free-page scrub done.`
   Anything else (`failed` > 0, `still plain text` > 0, scrub `PENDING`) is an error line: stop and investigate before step 7. A `PENDING` scrub is retried automatically at the next start (marker file `facerec.db.scrub-pending` beside the database).
   Sign-in: the cookie keys moved to the new ring, so every dashboard user signs in again once.
7. `.\deploy\Start-CampusGuard.ps1 -WorkerOnly`. The Worker log shows the same check with `M already protected, 0 migrated now`, and the cameras connect. `/system-health` and `/cameras` show `Credential unreadable` for a camera whose credential this key ring cannot read: do not let it retry against the camera; re-enter its password on `/cameras`.
8. Optional count check (never select the values): `SELECT COUNT(*) FROM Cameras WHERE SourceCredential LIKE 'enc:v1:%';` equals the number of password-protected cameras, and `SELECT COUNT(*) FROM Cameras WHERE instr(Source, '@') > 0;` is 0.
9. D5: change both camera passwords on the cameras themselves, enter the new ones on `/cameras` (Edit, password, Test, Save), confirm both cameras reconnect, then remove every older copy that holds the old plain-text values (the `pre-SEC1` backup, earlier backups and archive database copies), by the owner's decision.

Key-ring rules: back it up with the data (`Backup-LiveData.ps1` does); never delete or edit its files (lost keys = every stored camera password unreadable, re-enter them); keys roll over automatically every 90 days and old keys stay so old values remain readable; DPAPI LocalMachine binds the key files to this machine, so a restore on another machine needs the camera passwords entered again. When the apps move to a dedicated service account (OPS-2), re-run `New-KeyRing.ps1 -Account <that account>`.

## SEC-1 upgrade: roles, sessions and accounts

No schema change. What the operators notice after the first start:

* Everybody signs in again once: sessions from an older release carry no account id, so they end at their first request (audit `SessionRevoked`, reason `account replaced`, at most one row per account per minute).
* Password policy: 12 to 128 characters, not the username, not the old default. A user whose password fails it is sent to `/change-password` at sign-in (audit `PasswordChangeRequired`) and the server allows no other page or action until it is changed. Expect this for every pilot account with a short password; tell the operators before the window.
* Sessions follow the database: the sign-in cookie is re-checked every `AuthSecurity:CookieRevalidationMinutes` (5) and live dashboard pages every `CircuitRevalidationMinutes` (1), and at once after an account or password change on this server. Deactivating, deleting or demoting an account, or changing its password, ends its other sessions; a changed role or name is applied to the open session.
* Roles: alert-rule edits, `/anpr-dataset`, `/anpr-readiness` and their exports, the vehicle registry and plate watchlist, camera tests and VIP/Blacklist enrollment are Admin only; Face Compare and `/system-logs` need Operator or Admin. An administrator cannot change their own role or deactivate themselves (another Admin must). A refused action shows an error and is audited as `AccessDenied`.
* A new account on `/users` gets a generated 16-character temporary password, shown once to the administrator; the user must change it at first sign-in.

Initial administrator (D18), only for a database with NO accounts (the pilot database has accounts, so nothing happens there): the Web creates `admin` with a random one-time password and writes it to `initial-admin-password.txt` in `AuthSecurity:InitialAdminPasswordFolder` (`web.json`: `D:\CampusGuardRuntime\secrets\initial-admin`; folder and file ACL = the app account + SYSTEM; the password is never logged). Sign in with it, set a new password, and the file is deleted (audit `InitialAdminPasswordFileRemoved`). If the file cannot be written, no account is created and the Web log has an error line: fix the folder permissions and start again. Production without the setting creates no account (error line naming the setting); Development without it uses `Secrets` next to the database's `Data` folder.

Steps: copy `deploy\config\production\web.json` to `D:\CampusGuardRuntime\config\production\` (it adds the `AuthSecurity` section), start as usual, then sign in with an Admin account and check `/audit` for `PasswordChangeRequired` / `PasswordChanged` rows as the operators sign in.

## SEC-1 upgrade: control-room scope on actions and evidence

No column change and no configuration change. The first start of either app adds six indexes (`IX_AccessLogs_SnapshotFile`, `IX_AccessLogs_ClipFile`, `IX_AccessLogs_PersonId_CameraId`, `IX_UnknownPersons_BestSnapshotFile`, `IX_PlateEvents_CropFile`, `IX_PlateEvents_ClipFile`; `CREATE INDEX IF NOT EXISTS`, so later starts do nothing). On a large `AccessLogs` table the first start can take a little longer while they are built.

What Operators and Viewers notice (Admins see everything, as before):

* Lists show only their control room: unknowns, alerts, incidents, visitors, credentials, the header alert bell and global search (people, cameras, credentials). The plate watchlist and vehicle registry stay campus-wide.
* Alerts with neither an access event nor an observation-group camera (for example a rule alert without a camera) are shown to the Main Control Room (Admins) only.
* Incidents: an Operator sees the incidents they created and those with any linked record in their scope; vehicle-plate links do not count.
* Actions on records outside the scope are refused on the server and audited as `AccessDenied` (reason `outside the account's control-room scope`).
* Evidence (face snapshots, plate crops, clips, enrollment photos) outside the scope answers 404, exactly like a missing file. A snapshot with no owning record in the database is Admin only. An enrollment photo is shown for an assigned person, or for a person seen on one of the account's cameras.

Check after the start: sign in as an Operator, open `/unknowns` and `/alerts` (only the assigned cameras' records), and look at `/audit` for unexpected `AccessDenied` rows. If a camera was renamed, its scope assignments are orphaned: re-assign them on `/users`.

## SEC-1 upgrade: evidence retention and 90-day logs

Schema (first start of either app, additive, nothing removed): `EvidenceExpiredUtc` on `AccessLogs`, `UnknownPersons` and `PlateEvents`, and `Alerts.PlateEventId`, which the start fills for existing plate alerts from `PlateObservationReceipts` (only rows still empty, so later starts do nothing).

Logs: the Worker and Web logs in `Logs\` are now kept 90 days (14 before). The loggers delete older files themselves, at start and when the day rolls; this does not depend on the `Retention` switch.

Evidence retention ships OFF and in dry run: `deploy\config\production\worker.json` has `"Retention": { "Enabled": false, "DryRun": true }`, so the pilot still deletes nothing. The ages come from the release's `appsettings.json` (0 or less = never delete that category):

| Key | Default | Files (in `Data\`) |
|---|---|---|
| `FaceMatchDays` | 30 | `unknown\match_*.jpg` (known-person crops) |
| `UnknownFaceDays` | 30 | `unknown\unknown_*.jpg`, including the `unknown_full_*` frames |
| `ReviewFaceDays` | 30 | `unknown\review_*.jpg` (coverage review crops) |
| `PlateCropDays` | 30 | `plates\plate_*.jpg` |
| `ClipDays` | 30 | `clips\*.mp4` |
| `AnprDiagnosticsDays` | 14 | `anpr-shadow\crops`, `rejected`, `roi` (`*.jpg`) and `anpr-shadow\shadow-*.jsonl`, `crop-shadow-*.jsonl` |
| `AnprExportDays` | 7 | `anpr-shadow\exports\*.zip` |
| `StagingOrphanHours` | 24 | crash leftovers `.face-*`, `.plate-*`, `.*.source.mp4` |
| `SweepIntervalHours` | 6 | first sweep 2 minutes after the Worker starts |

What a sweep does: a file is deleted only when it is older than its category's age (by last write, and never younger than 10 minutes) and no active incident hold (`Pending` or `Held`) names it; the holds are read again before each category. The database rows stay: the file pointer is cleared and `EvidenceExpiredUtc` set, plate crops show "Plate crop expired by retention", Camera Matches shows "Evidence expired by retention" (it never substitutes a nearby file). Never touched: `Enroll\`, the ANPR review ledger (`anpr-shadow\reviews`), `anpr-benchmarks\`, backups, and any other file name. Audit rows (`/audit`, user `system`): `RetentionSettingsChanged` at a Worker start when the settings differ from the last such row, one `RetentionDryRun` or `RetentionSweep` per sweep (per category: files, MB, held, oldest..newest dates, failures, rows updated; never file names), and `RetentionSweepSkipped` when the database or the holds cannot be read (nothing more is deleted in that sweep). The obsolete keys `SnapshotRetentionDays` / `ClipRetentionDays` are ignored with a warning in the Worker log: remove them from any runtime config.

Enabling (owner's decision, in a window):

1. Link anything an investigation still needs to an incident first: incident links create the holds (a plate alert's incident now also holds its plate crop and clip).
2. `.\deploy\Backup-LiveData.ps1 -LiveRoot <run> -Label pre-retention`. The backup keeps every file the sweep later deletes; decide how long to keep it.
3. In `D:\CampusGuardRuntime\config\production\worker.json` set `"Retention": { "Enabled": true, "DryRun": true }` (add an age key there only to change it). `.\deploy\Stop-CampusGuard.ps1`, then `.\deploy\Start-CampusGuard.ps1`.
4. After about 2 minutes, read the `RetentionDryRun` row in `/audit` (and the `Retention dry run, would delete <Category>` lines in `Logs\worker-<date>.log`). Expect a large first count: retention has been off in the pilot, and `review_*` crops were never deleted before SEC-1 at any age.
5. When the numbers are what you expect, set `"DryRun": false`, stop and start again. The first real sweep writes a `RetentionSweep` row; check its counts, `held`, and `rows`. To pause, set `"Enabled": false` and restart.

Rollback: an older release ignores the new columns, but it also ignores `DryRun`: with `"Enabled": true` it would delete with its old rules (30 days for `match_`/`unknown_`/`plate_` and clips). Set `"Enabled": false` in the runtime `worker.json` before starting a pre-SEC-1 release; `Start-CampusGuard.ps1` refuses such a release while retention is enabled (rollback guard, above). Deleted files exist only in the backup.
