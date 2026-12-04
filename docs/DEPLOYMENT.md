# CampusGuard deployment (pilot runtime)

One repeatable runtime, published from a Git commit, started and stopped by script.
All scripts are in `deploy\` and run in Windows PowerShell 5.1
(`powershell -ExecutionPolicy Bypass -File <script>`). Every state-changing script supports `-WhatIf`.

## Layout (`D:\CampusGuardRuntime`)

| Path | What |
|---|---|
| `releases\<yyyyMMdd-HHmm>-<sha>\{Web,Worker}` | Immutable `dotnet publish -c Release -r win-x64` output + `RELEASE.json` (commit, UTC time, SHA-256 of every file) |
| `current.txt` | Name of the release Start uses |
| `config\production\web.json`, `worker.json` | Non-secret runtime settings (copied from `deploy\config\production`) |
| `secrets\production.hubkey.dpapi` | EventHub shared key, DPAPI CurrentUser; folder ACL = this user + SYSTEM |
| `keys\` | Data Protection key ring shared by Web and Worker (SEC-1): protects the camera credentials in the database and the sign-in cookies. Key files are DPAPI LocalMachine encrypted; folder ACL = the app account + SYSTEM (`New-KeyRing.ps1`). Both configs name it in `DataProtection:KeyRingPath` |
| `launcher.log` | One JSON line per publish / key / start / stop / backup (no secrets) |

App logs stay where they always were: the `Logs` folder next to the database's `Data` folder.

## Scripts

| Script | Does |
|---|---|
| `Publish-Release.ps1 -Ref <commit\|tag>` | Clean clone of the ref into `build-tmp`, refuses a dirty tree, publishes both apps, writes and verifies `RELEASE.json`. Does not touch `current.txt`. |
| `Test-Release.ps1 [-Release <name>]` | Re-verifies every file hash of a release. |
| `New-HubKey.ps1` | 32 random bytes (hex) to the DPAPI file. Prints only `written <path>`. Refuses to overwrite without `-Force`. |
| `New-KeyRing.ps1 [-Account <user>]` | Creates `keys\` with inheritance removed and full control for the app account (default: current user) + SYSTEM. Re-running re-applies the ACL; never touches key files. |
| `Backup-LiveData.ps1 -LiveRoot <run> -Label <x>` | Refuses while any CampusGuard process runs; copies `Data` + `Enroll` + the `keys\` ring to `D:\CampusGuardData\Backups\<x>-<UTC>` (the `keys` copy gets the restricted ACL before files land in it); verifies every file by SHA-256; writes `BACKUP.json`. |
| `Start-CampusGuard.ps1 [-WebOnly\|-WorkerOnly]` | Verifies the release, then starts Web (waits for `/login` = 200), then Worker. |
| `Stop-CampusGuard.ps1 [-Role All\|Web\|Worker]` | Worker first, then Web, by Ctrl+C on each app's private console; waits 60 s each. |

Start guarantees: environment is child-only (`ASPNETCORE_ENVIRONMENT` / `DOTNET_ENVIRONMENT = Production`; machine/user variables are never set); config JSON is flattened into the child environment (`Section__Key`); the hub key is decrypted straight into the child environment (`EventHub__SharedKey`, `BroadcastSettings__EventHubKey`) and never printed or written; inherited `ASPNETCORE_*`, `OPENCV_FFMPEG_CAPTURE_OPTIONS` and `__` variables are dropped; the child inherits only `NUL` as stdin/stdout/stderr and gets its own hidden console. Start refuses when an unmanaged CampusGuard process runs, the role is already running, the port is taken, the release fails verification, the configured database file / Enroll folder is missing (so a path typo can never create an empty database), or `DataProtection:KeyRingPath` is missing, differs between the two configs, or names a folder that does not exist. In Production the apps themselves also refuse to start without an existing key-ring folder.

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
