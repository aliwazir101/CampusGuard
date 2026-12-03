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
| `launcher.log` | One JSON line per publish / key / start / stop / backup (no secrets) |

App logs stay where they always were: the `Logs` folder next to the database's `Data` folder.

## Scripts

| Script | Does |
|---|---|
| `Publish-Release.ps1 -Ref <commit\|tag>` | Clean clone of the ref into `build-tmp`, refuses a dirty tree, publishes both apps, writes and verifies `RELEASE.json`. Does not touch `current.txt`. |
| `Test-Release.ps1 [-Release <name>]` | Re-verifies every file hash of a release. |
| `New-HubKey.ps1` | 32 random bytes (hex) to the DPAPI file. Prints only `written <path>`. Refuses to overwrite without `-Force`. |
| `Backup-LiveData.ps1 -LiveRoot <run> -Label <x>` | Refuses while any CampusGuard process runs; copies `Data` + `Enroll` to `D:\CampusGuardData\Backups\<x>-<UTC>`; verifies every file by SHA-256; writes `BACKUP.json`. |
| `Start-CampusGuard.ps1 [-WebOnly\|-WorkerOnly]` | Verifies the release, then starts Web (waits for `/login` = 200), then Worker. |
| `Stop-CampusGuard.ps1 [-Role All\|Web\|Worker]` | Worker first, then Web, by Ctrl+C on each app's private console; waits 60 s each. |

Start guarantees: environment is child-only (`ASPNETCORE_ENVIRONMENT` / `DOTNET_ENVIRONMENT = Production`; machine/user variables are never set); config JSON is flattened into the child environment (`Section__Key`); the hub key is decrypted straight into the child environment (`EventHub__SharedKey`, `BroadcastSettings__EventHubKey`) and never printed or written; inherited `ASPNETCORE_*`, `OPENCV_FFMPEG_CAPTURE_OPTIONS` and `__` variables are dropped; the child inherits only `NUL` as stdin/stdout/stderr and gets its own hidden console. Start refuses when an unmanaged CampusGuard process runs, the role is already running, the port is taken, the release fails verification, or the configured database file / Enroll folder is missing (so a path typo can never create an empty database).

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
