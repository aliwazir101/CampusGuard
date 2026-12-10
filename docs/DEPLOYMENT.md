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
| `secrets\production.hubkey.dpapi` | EventHub shared key for console mode, DPAPI CurrentUser; folder ACL = this user + SYSTEM (see Windows services for the ACL once the services are installed) |
| `secrets\hubkey\production.hubkey.dp` | EventHub shared key for the Windows services: `enc:v1:` + Data Protection (the `keys\` ring), created by the Web at its first start, read by the Worker (OPS-2) |
| `secrets\initial-admin\` | First-administrator password file, only for a database without accounts (SEC-1 D18) |
| `secrets\admin-reset\` | One-time administrator passwords written by `Reset-AdminPassword.ps1` (OPS-2b2). Folder ACL = Administrators + SYSTEM; each file = the Windows account that ran the script + SYSTEM. Delete a file after its first sign-in |
| `secrets\smtp\smtp-password.dp` | The alert mailbox password (`enc:v1:` + Data Protection with the `keys\` ring), written by `Set-SmtpPassword.ps1` (OPS-2c), read by both apps at each send. Folder ACL = Administrators + SYSTEM + read for the two service accounts (console mode: the Windows account that ran the script) |
| `services.json` | Exists only while the Windows services are installed: service names, Event Log source, config name, release at install. Its presence switches Start and Stop to service mode |
| `keys\` | Data Protection key ring shared by Web and Worker (SEC-1): protects the camera credentials in the database and the sign-in cookies. Key files are DPAPI LocalMachine encrypted; folder ACL = the app account + SYSTEM (`New-KeyRing.ps1`). Both configs name it in `DataProtection:KeyRingPath` |
| `certs\` | Public certificate files `<name>-<thumbprint>.cer` (no private key) written by `New-CampusGuardCertificate.ps1` for the control-room PCs (OPS-2e) |
| `launcher.log` | One JSON line per publish / key / start / stop / backup (no secrets) |

App logs stay where they always were: the `Logs` folder next to the database's `Data` folder.

## Scripts

| Script | Does |
|---|---|
| `Publish-Release.ps1 -Ref <commit\|tag>` | Clean clone of the ref into `build-tmp`, refuses a dirty tree, publishes both apps, writes and verifies `RELEASE.json` with the release's capabilities (see Release capabilities). Does not touch `current.txt`. |
| `Test-Release.ps1 [-Release <name>]` | Re-verifies every file hash of a release and prints its capabilities. |
| `New-HubKey.ps1` | 32 random bytes (hex) to the DPAPI file. Prints only `written <path>`. Refuses to overwrite without `-Force`. |
| `New-KeyRing.ps1 [-Account <user>[,<user>]]` | Creates `keys\` with inheritance removed and full control for the app account(s) (default: current user) + SYSTEM. Re-running re-applies the ACL; never touches key files. |
| `Backup-LiveData.ps1 -LiveRoot <run> -Label <x>` | Refuses while any CampusGuard process runs; copies `Data` + `Enroll` + the `keys\` ring to `D:\CampusGuardData\Backups\<x>-<UTC>` (the `keys` copy gets the restricted ACL before files land in it); verifies every file by SHA-256; writes `BACKUP.json`. Exit code (`$LASTEXITCODE` in the console): 0 only when every copy matches its source; 1 when robocopy returns 8 or more, a copy is missing or differs, or it refuses (with the error). Robocopy's 1 to 7 (files copied, extra files) are not failures: the hash check decides. |
| `Start-CampusGuard.ps1 [-WebOnly\|-WorkerOnly]` | Verifies the release, applies the rollback guard, then starts Web (waits for `/login` = 200; in HTTPS mode for `/healthz` on the loopback port), then Worker. In service mode it starts the services instead (Web, waits for `/healthz` = 200, then Worker). |
| `Stop-CampusGuard.ps1 [-Role All\|Web\|Worker]` | Worker first, then Web, by Ctrl+C on each app's private console; waits 60 s each. In service mode it stops the services through the service manager, in the same order. |
| `Install-Services.ps1 [-OperatorAccount <user>] [-NameSuffix <x>]` | Elevated. Creates the `CampusGuardWeb` and `CampusGuardWorker` services (not started), the Event Log source `CampusGuard`, `services.json` and the folder ACLs (see Windows services). Refuses a release without `service-host`, existing services, or any running CampusGuard process. `-WhatIf` prints the whole plan. |
| `Uninstall-Services.ps1` | Elevated. Stops both services gracefully, deletes them, the Event Log source it created and `services.json`. Leaves data, key ring, secrets and ACLs. |
| `Reset-AdminPassword.ps1 [-UserName <admin>]` | Elevated, with CampusGuard stopped. Gives an Admin account a random one-time password in a new file under `secrets\admin-reset\` (see Administrator password reset). Refuses a release without `admin-reset` and any running CampusGuard process or service. `-WhatIf` prints the plan. |
| `Set-SmtpPassword.ps1 [-Replace]` | Elevated. Asks twice for the alert mailbox password at a hidden prompt and writes it, protected with the key ring, to `secrets\smtp\smtp-password.dp` (see Health alerts). Refuses a release without `health-alerts`, a missing key ring and an existing file without `-Replace`. The apps may keep running. `-WhatIf` prints the plan. |
| `New-CampusGuardCertificate.ps1 -DnsName <name> -IpAddress <address> [-Account <user>]` | Elevated. Creates the dashboard's self-signed HTTPS certificate in `LocalMachine\My` (non-exportable key), grants the Web service (and `-Account`) Read on its key, exports the public `.cer` to `certs\` and prints the thumbprint (see HTTPS on the LAN). Never edits a config file, the firewall or the network profile. `-WhatIf` prints the plan. |
| `Set-CampusGuardCertificate.ps1 -Thumbprint <thumbprint> [-Account <user>]` | Elevated. Checks a certificate already in `LocalMachine\My` (for example one from KUST IT) and grants the same Read on its key. Refuses a missing or unusable certificate. `-WhatIf` prints the check. |
| `Set-CampusGuardFirewall.ps1 [-RemoteAddress <addresses>] [-Remove]` | Elevated. One inbound rule for the HTTPS port: profiles Domain and Private only, never Public; the Web service only, once the services are installed. Never opens the loopback port, never changes the network profile. `-WhatIf` prints the rule. |

Start guarantees: environment is child-only (`ASPNETCORE_ENVIRONMENT` / `DOTNET_ENVIRONMENT = Production`; machine/user variables are never set); config JSON is flattened into the child environment (`Section__Key`); the hub key is decrypted straight into the child environment (`EventHub__SharedKey`, `BroadcastSettings__EventHubKey`) and never printed or written; inherited `ASPNETCORE_*`, `OPENCV_FFMPEG_CAPTURE_OPTIONS` and `__` variables are dropped; the child inherits only `NUL` as stdin/stdout/stderr and gets its own hidden console. Start refuses when an unmanaged CampusGuard process runs, the role is already running, a port is taken (both ports in HTTPS mode), `web.json` would put the dashboard beyond this PC over plain HTTP (see HTTPS on the LAN), the release fails verification, the configured database file / Enroll folder is missing (so a path typo can never create an empty database), or `DataProtection:KeyRingPath` is missing, differs between the two configs, or names a folder that does not exist (checked for a release with the `credential-protection` capability and always in service mode; see Release capabilities), or the rollback guard refuses the release (see Release capabilities). In Production the apps themselves also refuse to start without an existing key-ring folder.

Stop guarantees: only `CampusGuard.Web.exe` / `CampusGuard.VisionWorker.exe` under `releases\` are touched, re-identified by executable path right before acting. It never force-kills by itself: `-Force` asks per process, interactively only.

## Configuration rules

* Thresholds, cooldowns, PAD mode, `FrameIntervalMs` (150) and FFmpeg options come from the release's own `appsettings.json` and are not repeated in the runtime config. Two Worker settings are the exception, set in the runtime `worker.json` since OPS-2: `RecognitionSettings:MinDetectionScore` (0.8) and `CameraSettings:MaxCvThreads` (2; the release's own default stays 8). See Face detection score and OpenCV threads.
* The runtime config must never contain a key, password or token (Start refuses). It may name a file that holds one: `EventHub:SharedKeyFile`, `BroadcastSettings:EventHubKeyFile`, `AlertSettings:Email:PasswordFile`.
* Per-camera settings are keyed by camera Id, the `Camera #` on the Cameras page: `RecognitionSettings:CameraFaceDetectionMaxSidePxById` (for example `"CameraFaceDetectionMaxSidePxById": { "1": 1280 }`) and `RecognitionSettings:AnprCameraRoiById` (see ANPR camera below). An Id entry wins over a name entry and survives a rename on the dashboard. The older name-keyed forms (`CameraFaceDetectionMaxSidePx`, `AnprCameraRoi`) still apply after the Id form, with one startup warning per key; they cannot address a name that contains `:` (the .NET configuration section separator), and the pilot's names (`Main Gate [Group: ...]`) all contain one. A key that is not a whole number above 0, or an Id no camera has, logs a startup warning and applies to nothing. The Worker log lists each camera as `Camera #<Id>: <name>` at start.
* No camera has a plate-search area unless the runtime `worker.json` gives it one. The code default for a camera named `Office` was removed in OPS-2; its calibration is kept under ANPR camera below.
* Changing the hub key: `New-HubKey.ps1 -Force`, then stop and start both apps.
* `Urls` is a single `http://localhost:<port>`: the dashboard serves this PC only. It reaches the LAN only over HTTPS (the `Https` section, see HTTPS on the LAN); Start and, in Production, the Web refuse any other address.

## Routine operations

```powershell
.\deploy\Publish-Release.ps1 -Ref <commit>
Set-Content D:\CampusGuardRuntime\current.txt <release-name>
.\deploy\Stop-CampusGuard.ps1
.\deploy\Start-CampusGuard.ps1
```

Rollback to an earlier release: stop, write the earlier release name into `current.txt`, start. Do not restore a database backup over newer data unless the database itself is damaged.

Rollback past SEC-1 (camera credentials at rest): a release older than SEC-1 does not read `Cameras.SourceCredential`, so its cameras would connect WITHOUT credentials and get 401 (Dahua locks the account out after repeated failures). Disable the cameras on `/cameras` before such a rollback, or restore the pre-SEC-1 backup only if the database itself must go back. Start does not require the key ring for such a release (see Key ring requirement below).

## Release capabilities and the rollback guard (OPS-2)

`Publish-Release.ps1` records in `RELEASE.json` what the published commit can do: a `capabilities` list computed by Git ancestry in the clean clone, plus the names the commit declares itself in `deploy\release-capabilities.txt` (a commit cannot name its own hash, so the commit that introduces a capability declares it there). The ancestry table and the list of known names are in `deploy\CampusGuard.Common.ps1`; an unknown declared name stops the publish, and a capability is never guessed (a commit Git cannot place stops the publish). `Test-Release.ps1` prints the list. A release published before OPS-2 has no list and therefore no capabilities, even when its commit is new enough: publish it again to get them. The same holds for a capability added later: a release published before it was added lacks it.

| Capability | Introduced by | Used by |
|---|---|---|
| `credential-protection` | 0c1431c (SEC-1 credentials) | Start: requires `DataProtection:KeyRingPath` and its folder |
| `retention-dry-run` | 40423fd (SEC-1 retention) | the retention rollback guard |
| `service-host` | OPS-2b, declared in `deploy\release-capabilities.txt` | `Install-Services.ps1`, and `Start-CampusGuard.ps1` in service mode |
| `admin-reset` | OPS-2b2, declared in `deploy\release-capabilities.txt` | `Reset-AdminPassword.ps1` (the Web's `--reset-admin` console tool) |
| `health-alerts` | OPS-2c, declared in `deploy\release-capabilities.txt` | `Set-SmtpPassword.ps1` (the Web's `--set-smtp-password-file` console tool); the release raises health alerts (see Health alerts) |
| `https-lan` | OPS-2e, declared in `deploy\release-capabilities.txt` | `Start-CampusGuard.ps1` and `Install-Services.ps1` in HTTPS mode (`Https:Enabled` true): an older Web ignores the section |
| `path-guard` | TRIAL-1, declared in `deploy\release-capabilities.txt` | `deploy\trial\Install-Trial.ps1` and `Start-Trial.ps1`: both apps refuse to start when a path resolves outside `PathGuard:Root` |
| `camera-seed-switch` | TRIAL-1, declared in `deploy\release-capabilities.txt` | `deploy\trial\Install-Trial.ps1` and `Start-Trial.ps1`: `CameraSettings:SeedCameraTable` false leaves an empty Cameras table empty |

Retention rollback guard: a Worker older than 40423fd ignores `Retention:DryRun` and deletes evidence with its old rules, and those releases ship `"Retention": { "Enabled": true }` in their own `appsettings.json`. `Start-CampusGuard.ps1` therefore refuses every start (also `-WebOnly` and `-WorkerOnly`) while the effective `Retention:Enabled` is true and the release lacks `retention-dry-run`.

* The effective value is the runtime `worker.json` when it sets the key, else the release's own `Worker\appsettings.Production.json` / `appsettings.json`.
* Anything but an explicit `false` counts as enabled, including a value that is missing everywhere or a release `appsettings.json` that cannot be read.
* Only `Retention:Enabled` is checked. The 90-day log cleanup is always on and is not part of the guard.

Every start prints `Rollback guard passed: Retention:Enabled = <value> (<source>); capabilities: <list>.` To start an older release, keep `"Retention": { "Enabled": false }` in the runtime `worker.json` (the shipped file has it).

Key ring requirement: from 0c1431c the apps protect camera credentials and sign-in cookies with the shared key ring and, in Production, refuse to start without its folder. Start therefore requires `DataProtection:KeyRingPath` (the same in both configs, folder present) for a release with `credential-protection`, and always in service mode (`Install-Services.ps1` too). A console start of a release without it, such as the pre-SEC-1 rollback target 17b0ae9, does not check the setting, because those apps never read it; Start prints `Key ring: not required: release <name> does not declare the 'credential-protection' capability ...`. A release published from 0c1431c or later by an older `Publish-Release.ps1` also lacks the capability: its apps still refuse to start without the key ring folder, but publish it again so that Start checks both configs before anything runs.

## Windows services (OPS-2)

A release with the `service-host` capability can run as two Windows services: they start at boot without anybody signed in, and the service manager restarts them after a crash or a fatal error. Without `services.json` everything stays in console mode, exactly as above.

| | Web | Worker |
|---|---|---|
| Service | `CampusGuardWeb` | `CampusGuardWorker` |
| Account | `NT SERVICE\CampusGuardWeb` (virtual account, no password) | `NT SERVICE\CampusGuardWorker` |
| Command line | `"<release>\Web\CampusGuard.Web.exe" --environment Production --runtime-config "<root>\config\production\web.json"` | `"<release>\Worker\CampusGuard.VisionWorker.exe" --environment Production --runtime-config "<root>\config\production\worker.json"` |

* Start type Automatic (not delayed). Recovery: restart after 10 s, 30 s, then every 60 s; the failure count resets after one day; a non-zero exit code counts as a failure (failure flag 1), so a fatal error restarts the app as a crash does. A stop through the service manager (`Stop-CampusGuard.ps1`, Windows shutdown) exits with 0 and is not restarted.
* Exit codes: both apps exit with 1 after a fatal error, including a background service that fails and stops the host (for example the Web's port in use), and when `--runtime-config` names a missing or refused file. A requested stop exits with 0.
* `--runtime-config`: the app reads the runtime JSON itself. It is added last, so it wins over `appsettings.json`, environment variables and command-line settings. It refuses what Start refuses (a name that looks like a key, password, secret or token, or a name containing `:`) with a `Refusing to start: ...` line and exit code 1. No setting or secret is stored with the service. The service's content root is its release folder (`Web\` or `Worker\`).
* Hub key: `EventHub:SharedKeyFile` (web.json) and `BroadcastSettings:EventHubKeyFile` (worker.json) both name `secrets\hubkey\production.hubkey.dp`. The Web creates the file at its first start (32 random bytes, `enc:v1:` + Data Protection with the shared key ring, never logged) and never overwrites it; the Worker only reads it and retries every 30 s until it exists. If the file cannot be read the hub stays closed (an error line in the Web log), never open. The DPAPI file `secrets\production.hubkey.dpapi` is not used by the services; it stays for console mode and a rollback.
* `/healthz` (anonymous, body `ok`, nothing else) is Start's readiness probe in service mode.
* Logs stay in `Logs\web-<date>.log` and `worker-<date>.log`. The apps write only their health events to the Event Log, under the `CampusGuard` source this script registers (see Health alerts). Service starts, stops and restarts are in the System log (source Service Control Manager; 7031 = terminated unexpectedly, followed by the restart action).

Folder permissions (D6), set by `Install-Services.ps1`. Each folder below gets a protected ACL (inheritance off, so the inherited Users and Authenticated Users entries are gone): Administrators and SYSTEM full control, plus

| Folder | Web | Worker | Note |
|---|---|---|---|
| runtime root (`releases`, `config`, `current.txt`) | RX | RX | the services can never change binaries or config |
| `secrets\` | - | - | console-mode hub key |
| `secrets\hubkey\` | M | RX | the Web creates the hub key file |
| `secrets\initial-admin\` | M | - | first administrator (SEC-1 D18) |
| `secrets\admin-reset\` | - | - | one-time administrator passwords; set by `Reset-AdminPassword.ps1`, not by the install |
| `secrets\smtp\` | RX | RX | the alert mailbox password file (`Set-SmtpPassword.ps1` writes it and sets the same ACL) |
| `keys\` (`DataProtection:KeyRingPath`) | M | M | either app may roll a key; key files stay DPAPI LocalMachine |
| data root (the folder holding `Data`, `Enroll`, `Logs`) | RX | RX | |
| `Data\` | M | M | database, WAL, evidence, `PlateWatchlist.json` |
| `Enroll\` | M | RX | the Worker only reads and watches it |
| `Logs\` | M | M | the `-OperatorAccount` user gets RX |

Consequences:

* Operators run the scripts, and open the data folders, from an elevated PowerShell (the protected ACLs name Administrators, not the operator's own account). Pass `-OperatorAccount` so that account can read the logs without elevation. A console start after the services were installed (a rollback) also needs an elevated shell.
* `Uninstall-Services.ps1` leaves the ACLs as they are.
* Initial administrator: under the services the Web writes `initial-admin-password.txt` readable only by its own account and SYSTEM, so an administrator must take ownership to open it. For a new site with an EMPTY Users table, start once in console mode before `Install-Services.ps1`, sign in and change the password, then install the services. The KUST database has accounts, so no file is written there.

Installing (deployment window, elevated Windows PowerShell 5.1):

1. A release with `service-host` is in `current.txt` (`Test-Release.ps1` prints the capabilities). `.\deploy\Stop-CampusGuard.ps1` (console mode), then `.\deploy\Backup-LiveData.ps1 -LiveRoot <run> -Label pre-OPS2-services`.
2. Copy the `EventHub` section of `deploy\config\production\web.json` and the `BroadcastSettings:EventHubKeyFile` line of `worker.json` into `D:\CampusGuardRuntime\config\production\` (the shipped files carry them; keep the site's own paths and port).
3. `.\deploy\Install-Services.ps1 -OperatorAccount '<PC>\<operator>' -WhatIf`. Read the plan: release, both command lines, recovery, Event Log source, hub key file, one line per ACL. Nothing changes.
4. The same without `-WhatIf`. It creates the folders, both services (stopped), the event source, `services.json` and the ACLs, and logs `install-services` to `launcher.log`.
5. `.\deploy\Start-CampusGuard.ps1`. It prints `Mode: Windows services (CampusGuardWeb, CampusGuardWorker)`, starts the Web, waits for `/healthz`, then starts the Worker.

First-start checks:

* Start output: `Web ready: http://localhost:<port>/healthz answered 200.` and `Worker service started (PID n) and is still running after 10 s.`
* Web log: `Runtime config: ...\web.json`, and on the first start only `EventHub key file created: ...\secrets\hubkey\production.hubkey.dp`.
* Worker log: `Runtime config: ...\worker.json`, `EventHub key: read from ...`, `Connected to EventHub.`, the `Camera credential check` line with `0 failed`, and both cameras connecting. Then live events on Camera Matches and Entry/Exit.
* `sc.exe qc CampusGuardWeb`, `sc.exe qfailure CampusGuardWeb`, `sc.exe qfailureflag CampusGuardWeb` (and the same for `CampusGuardWorker`): AUTO_START, the command line above, RESTART 10000/30000/60000 with RESET_PERIOD 86400, failure flag TRUE.
* Reboot check: restart the PC and do not sign in for two minutes. Then `Get-Service CampusGuard*` shows both Running, and the Worker log has `Connected to EventHub.` after the boot time.

Routine operations in service mode use the same commands: `Publish-Release.ps1`, `current.txt`, `Stop-CampusGuard.ps1`, `Start-CampusGuard.ps1`. Start points the services at the new release when `current.txt` changed (`<Role> service now runs release <name>.`). Stop waits 60 s per service and never kills; `-Force` is ignored with a warning.

Rollback: to an earlier release with `service-host`, as usual (Stop, `current.txt`, Start). Start refuses a release without it while the services are installed. For a pre-OPS-2 release: `.\deploy\Uninstall-Services.ps1`, then console mode as before, from an elevated shell (the console apps get the hub key from `secrets\production.hubkey.dpapi`, which must have been written by the same Windows user).

## Administrator password reset (OPS-2b2)

For a lost administrator password, or a database whose administrator password nobody knows (for example a database restored in the deployment window). Elevated Windows PowerShell 5.1:

1. `.\deploy\Stop-CampusGuard.ps1` (console apps or services).
2. `.\deploy\Reset-AdminPassword.ps1 -WhatIf`: prints the release, the database, the account, the file and the command. Then `.\deploy\Reset-AdminPassword.ps1` (`-UserName` defaults to `admin`).
3. `.\deploy\Start-CampusGuard.ps1`. Sign in with the username and the password from the file it named, set a new password (12 to 128 characters), then delete the file.

What it does: the release in `current.txt` (or `-Release`) must declare `admin-reset`. Its Web runs once as a console tool (`CampusGuard.Web.exe --reset-admin <user> --reset-admin-file <file> --environment Production --runtime-config config\production\web.json`), opens the database the way the Web does and exits. The web host never starts; no key ring or hub key is read.

* The account must be an existing Admin. When no active Admin exists, `admin` is created (only under that name) or a deactivated Admin is reactivated. Any other role, an unknown name while an active Admin exists, or a deactivated Admin while another Admin is active is refused: the tool never changes a role (another Admin does that on `/users`).
* A random 20-character one-time password, and `MustChangePassword` is set. The new password hash changes the session stamp, so every open session of the account ends at its next request. The sign-in lockout lives only in a running Web's memory, so a stopped Web holds none.
* The password goes only into a new file `secrets\admin-reset\admin-reset-<user>-<UTC>.txt` (folder: Administrators + SYSTEM; file: the Windows account that ran the script + SYSTEM). It is never printed, logged or audited, and an existing file is never overwritten. The audit row `AdminPasswordReset` (user `system`) and `launcher.log` name the account, the operator and the file.
* Refuses while any CampusGuard process runs or a service from `services.json` is not stopped, and when the database file does not exist (it never creates one). Exit codes of the console tool: 0 done, 2 refused, 1 failed; after 2 or 1 nothing was changed.
* Works on a pre-SEC-1 database: it gets the same additive schema changes as at the first start of this release. The camera credential migration does not run here; it runs at the next normal start.

## Health alerts (OPS-2c)

A release with `health-alerts` raises an alert when a part of CampusGuard stops working, and another when it works again. Each goes to the Alerts page (type System Health, Admins), the Windows Application log and email.

| Rule on `/alerts` | Judged by | Opens when | Default | Event ID opened / restored |
|---|---|---|---|---|
| `WorkerStale` (Vision Worker not responding) | the Web | no Worker heartbeat (written every 15 s) for the threshold, or the Worker reported a stop and has not come back | 3 min | 1001 Error / 1101 Information |
| `CameraOffline` | the Worker | an enabled camera delivered no frame for the threshold (a reconnect without frames does not end it) | 5 min | 1002 Error / 1102 Information |
| `DashboardUnreachable` | the Worker | no live hub connection AND no answer from the dashboard's `/healthz` for the threshold | 5 min | 1003 Error / 1103 Information |

* Thresholds: 1 to 1440 minutes, set per rule on `/alerts`; both apps apply a change within 30 s. The first start of this release's Worker adds `WorkerStale` and `DashboardUnreachable` to an existing database (enabled; recipients = `AlertSettings:DefaultRecipients`, which fills only rules created at that moment: set the recipients of the existing rules on `/alerts`).
* One alert per problem: the alert text ends with the episode reference `[health:<kind>:<subject>:<start UTC>]`, and the email carries it too. A restart of either app does not raise the same episode again, and a restored alert follows only an opened one.
* No false alarm from a planned restart: a condition alerts only after the running app has itself seen it for one minute (or the threshold, if shorter). A camera's outage is counted from its last frame, which the database keeps (`DeviceHealth.LastFrameUtc`), so a Worker restart does not restart the clock.
* While the Worker is down, camera alerts cannot be raised (the Worker judges cameras); the Worker alert says so.
* Banner: on every signed-in page, red while the Worker is down (camera states are then unknown and not shown), amber for each enabled camera without frames beyond its threshold. Admins see every camera; Operators and Viewers see the Worker line and the cameras in their scope. It cannot be dismissed and goes when the problem goes. A chime plays when a new problem opens; its button turns it off for the browser session. The Web checks every 15 s.
* Event Log: source `AlertSettings:EventLogSource` (default `CampusGuard`, registered by `Install-Services.ps1`; empty turns Event Log writes off). The apps never create the source: without it (console mode before the services were ever installed) they log one warning and the alerts still reach the Alerts page, the banner and email. Site IT can attach a Task Scheduler action to the event IDs.
* Email: the Web sends the `WorkerStale` mails and the Worker the camera and dashboard mails, so a mail goes out while the other app is down. Both apps also retry the outbox; every queued mail is sent once.

Email setup (deployment window, elevated Windows PowerShell 5.1):

1. A release with `health-alerts` in `current.txt`.
2. `.\deploy\Set-SmtpPassword.ps1 -WhatIf`: prints the release, the key ring, the file, its ACL, the command and whether `web.json` / `worker.json` already name the file. Then `.\deploy\Set-SmtpPassword.ps1` (asks twice). The password reaches the Web's console tool (`CampusGuard.Web.exe --set-smtp-password-file <file> --environment Production --runtime-config ...\web.json`) on its standard input; it is never printed, logged or written anywhere else, and the tool reads the file back before it reports success. An existing file is refused; `-Replace` replaces it in one move. Exit codes of the tool: 0 written, 2 refused, 1 failed. A new password applies at the next send, without a restart.
3. In BOTH `config\production\web.json` and `worker.json`, set the mail settings (the values below are placeholders):

```json
"AlertSettings": {
  "Email": {
    "Enabled": true,
    "SmtpHost": "smtp.example.org",
    "SmtpPort": 587,
    "UseSsl": true,
    "Username": "campusguard-alerts@example.org",
    "From": "campusguard-alerts@example.org",
    "PasswordFile": "D:\\CampusGuardRuntime\\secrets\\smtp\\smtp-password.dp"
  },
  "DefaultRecipients": "security-office@example.org"
}
```

4. `.\deploy\Stop-CampusGuard.ps1`, `.\deploy\Start-CampusGuard.ps1` (configuration is read at start).

A send that fails stays in the outbox and is retried; `/alerts` lists recent notifications with their error, never the password. An unreadable password file is a retried failure (`SMTP password file (AlertSettings:Email:PasswordFile) could not be read: <exception type>.`), so fixing the file lets queued mails go out. `AlertSettings:Email:Password` is refused in the runtime config; in a developer's `appsettings.json` it still works and logs a warning.

## HTTPS on the LAN (OPS-2e)

Until the window the dashboard serves this PC only (`Urls` = `http://localhost:5194`). The control-room PCs reach it only over HTTPS: a release with the `https-lan` capability reads the `Https` section of `web.json` and, when `Enabled` is true, sets its listeners itself (`Urls` is then ignored):

| Listener | Address | Serves |
|---|---|---|
| HTTPS | `BindAddress:Port` (5194), the certificate `CertificateThumbprint` from `LocalMachine\My` | the dashboard |
| plain HTTP | `127.0.0.1:LoopbackHttpPort` (5193), this PC only | `/eventHub` (the Worker) and `/healthz` (Start, the Worker's dashboard check). Everything else gets a 308 to `https://<HostName>:<Port>/...` |

* There is no LAN HTTP listener: `http://<name>:5194` does not answer. `/eventHub` over HTTPS answers 404: the hub stays loopback-only (and publisher-only).
* HSTS `max-age` = `HstsMaxAgeDays` (30), no includeSubDomains, no preload, never for localhost.
* Host names other than `HostName`, `BindAddress`, `localhost` and `127.0.0.1` get 400. Redirects always use `HostName`, never the request's Host.
* The sign-in cookie becomes `__Host-CampusGuard.Auth` (Secure, HttpOnly, SameSite Lax), so everyone signs in once after the switch. The antiforgery cookie is Secure too.

Fail closed:

* Production refuses to start when the dashboard would listen beyond this PC over plain HTTP: `Urls`, `ASPNETCORE_URLS`, `HTTP_PORTS`, `HTTPS_PORTS` or `Kestrel:Endpoints` naming any address but localhost, 127.0.0.1 or ::1. Start refuses the same in `web.json`.
* With `Https:Enabled` the Web refuses to start (`Refusing to start: ...` on the console and in `Logs\web-<date>.log`, exit code 1) when a setting is malformed, the certificate is not in the store, its private key cannot be used by the app's account, it lacks the Server Authentication purpose, or it is outside its validity. Under 30 days to expiry, or a `HostName` / `BindAddress` missing from its Subject Alternative Name, is a warning in the log; the expiry also shows on the health banner for Admins.
* Start in HTTPS mode refuses a release without `https-lan`, a Worker `BroadcastSettings:EventHubUrl` other than `http://localhost:<LoopbackHttpPort>/eventHub`, and a certificate that is missing or unusable in the store. It checks that both ports are free and waits for `http://127.0.0.1:<LoopbackHttpPort>/healthz`.

Settings (`web.json`; the shipped file carries the section with `Enabled` false):

| Key | Value |
|---|---|
| `Enabled` | `true` turns HTTPS mode on |
| `HostName` | the name operators type (from KUST IT), or the address |
| `BindAddress` | the PC's LAN address (the DHCP reservation); `0.0.0.0` = every IPv4 address |
| `Port` | 5194 |
| `LoopbackHttpPort` | 5193 |
| `CertificateThumbprint` | 40 hex digits, printed by `New-CampusGuardCertificate.ps1` |
| `CertificateStoreLocation`, `CertificateStoreName` | `LocalMachine`, `My` (the defaults) |
| `HstsMaxAgeDays` | 30 |

Certificate: `New-CampusGuardCertificate.ps1` makes a self-signed certificate for this dashboard only. It is not a certificate authority (CA=false), so trusting it on a control-room PC vouches for nothing else. RSA 2048 with a non-exportable key, Server Authentication only, valid 2 years (`-Years`), Subject Alternative Name = every `-DnsName` and `-IpAddress`. The script grants Read on the key to `NT SERVICE\CampusGuardWeb` (by SID, so the service need not exist yet) and to each `-Account`, and exports only the public certificate to `certs\<name>-<thumbprint>.cer`. A certificate from KUST IT works too: import it with its private key into `LocalMachine\My`, then `Set-CampusGuardCertificate.ps1 -Thumbprint <thumbprint>` checks it and grants the same Read.

Window steps (elevated Windows PowerShell 5.1; the name and/or the DHCP reservation come from KUST IT):

1. A release with `https-lan` in `current.txt` (`Test-Release.ps1` prints the capabilities). `.\deploy\Stop-CampusGuard.ps1`, then `.\deploy\Backup-LiveData.ps1 -LiveRoot <run> -Label pre-OPS2-https`.
2. `.\deploy\New-CampusGuardCertificate.ps1 -DnsName <name> -IpAddress <address> -WhatIf`. Read the plan, then run it without `-WhatIf`. In console mode add `-Account '<PC>\<operator>'` (the console Web runs as that account; not needed when Start runs elevated). Note the thumbprint and the `.cer` path.
3. In `D:\CampusGuardRuntime\config\production\web.json` set the `Https` section: `Enabled` true, `HostName` = `<name>`, `BindAddress` = `<address>`, `CertificateThumbprint` = `<thumbprint>`. Leave `Urls` as it is: ignored in HTTPS mode, used again after a rollback.
4. In `worker.json` set `BroadcastSettings:EventHubUrl` to `http://localhost:5193/eventHub`.
5. Network profile: `Get-NetConnectionProfile`. If the LAN adapter shows `Public`, switch it by hand: `Set-NetConnectionProfile -InterfaceAlias '<alias>' -NetworkCategory Private`. No script changes the profile. A domain network shows `DomainAuthenticated` and needs nothing.
6. `.\deploy\Set-CampusGuardFirewall.ps1 -RemoteAddress <control-room PCs, or LocalSubnet> -WhatIf`, then without `-WhatIf`. One inbound rule `CampusGuard-Dashboard-HTTPS`: TCP 5194, profiles Domain and Private only (never Public), from those addresses, and only for the `CampusGuardWeb` service once the services are installed (in console mode it covers the port; run the script again after `Install-Services.ps1`). Port 5193 is never opened. `-Remove` deletes the rule.
7. `.\deploy\Start-CampusGuard.ps1`. It prints `HTTPS: https://<name>:5194/ on <address>:5194; loopback http://127.0.0.1:5193 for the Worker hub and /healthz only.`, the certificate with its expiry, and `Web ready: http://127.0.0.1:5193/healthz answered 200.`
8. Client trust, on each control-room PC (elevated): copy the `.cer` file there, then `Import-Certificate -FilePath <file>.cer -CertStoreLocation Cert:\LocalMachine\Root`. Edge and Chrome use that store. Firefox: set `security.enterprise_roots.enabled` to true in `about:config`, or import the file in Firefox's own certificate settings. The file holds no private key.

Checks: from a control-room PC `https://<name>:5194/` opens with no certificate warning, sign-in works (once per browser), and Camera Matches and Entry/Exit show live events (Worker log: `Connected to EventHub.`). `Test-NetConnection <name> -Port 5193` from that PC fails. On the dashboard PC `http://localhost:5193/login` redirects to `https://<name>:5194/login`. The Web log has the `HTTPS: ...` line with the certificate's expiry and no `HTTPS certificate:` warning.

Renewal (the Admin banner warns 30 days ahead): step 2 again with the same names, the new thumbprint into `web.json`, Stop and Start, step 8 with the new `.cer`. Then delete the old certificate from `LocalMachine\My` (`certlm.msc`) and its old file from `certs\`.

Rollback: set `Https:Enabled` to false and the Worker `EventHubUrl` back to `http://localhost:5194/eventHub`, then Stop and Start: the dashboard serves this PC only again, under the old cookie name (sign in again). Start refuses a release without `https-lan` while `Https:Enabled` is true. The certificate and the firewall rule may stay; `Set-CampusGuardFirewall.ps1 -Remove` closes the port. Browsers remember HSTS for `<name>` for up to 30 days, which only affects `http://<name>`, served by nothing anyway.

## Face detection score and OpenCV threads (OPS-2)

`RecognitionSettings:MinDetectionScore` is the one face-detection score: YuNet keeps only faces it scores at or above it, and the Worker's quality gate and enrollment capture use the same value. Before OPS-2 YuNet had 0.8 hard-coded and the setting (0.60 in the pilot) changed nothing. It is 0.8 in the code, the release's `appsettings.json` and the shipped `worker.json`, so detection is unchanged. A value outside 0.5 to 0.99, or not a number, logs a startup warning and 0.8 is used. At start the Worker log shows `Face detection score threshold: 0.8 (RecognitionSettings:MinDetectionScore), used by the detector and the quality gate.` A lower value makes YuNet return weaker faces as well: change it only after an evaluation run (`docs/rec/EVALUATION.md`).

`CameraSettings:MaxCvThreads` sizes OpenCV's thread pool; the Worker reads it at start. LIVE-1 (2026-12-05, `D:\CampusGuardData\LiveChecks\LIVE-1-20261205T080010Z.md`) tried 8, 4 and 2 on the 4-core pilot laptop with both cameras: 2 gave the lowest CPU (machine 87 %, Worker 69 %) and the highest analysed frame rate. That was one PC, so the deployment PC is measured again.

Window steps:

1. Before the first start on the new release, in `D:\CampusGuardRuntime\config\production\worker.json`: set `"MinDetectionScore": 0.8` in the `RecognitionSettings` section and add `"CameraSettings": { "MaxCvThreads": 2 }` (the shipped `deploy\config\production\worker.json` has both; merge them and keep the site's own paths). After the start, check the threshold line above in `Logs\worker-<date>.log`, with no `MinDetectionScore` warning.
2. Threads on this PC: note its logical processor count (`(Get-CimInstance Win32_ComputerSystem).NumberOfLogicalProcessors`). With both cameras on their current purposes (the `ANPR` camera still `Face`), do one 10-minute run (below) each with `MaxCvThreads` 1, 2 and 4: set the value in `worker.json` before each run.
3. Owner's rule (2026-12-07): among the counts whose machine CPU average is at most 80 %, keep the one with the lowest dropped-frame share. If none is at most 80 %, keep the one with the lowest machine CPU average and write in the window record that this PC is too small for this camera load. Leave the kept count in `worker.json`, start the Worker (`.\deploy\Start-CampusGuard.ps1 -WorkerOnly`), and write the three runs and the choice in the window record (a note next to the LIVE-1 report in `D:\CampusGuardData\LiveChecks`). The run with the kept count may serve as the `Face` baseline of the ANPR camera check 2 if the traffic was normal.

**A 10-minute run.** Both cameras enabled, normal traffic at the gate. The Worker counts dropped frames from its start and writes them only when it stops, so each run is one Worker start and stop.

1. `.\deploy\Stop-CampusGuard.ps1 -Role Worker` (if it runs), make the change for this run, then `.\deploy\Start-CampusGuard.ps1 -WorkerOnly`. Wait until both cameras show frames on the dashboard (about a minute).
2. In a second PowerShell window, sample the CPU for 10 minutes. The machine figure is the one the pass rules use; the Worker figure is its share of all logical CPUs, as in LIVE-1:

   ```powershell
   $n = (Get-CimInstance Win32_ComputerSystem).NumberOfLogicalProcessors
   $s = Get-Counter '\Processor(_Total)\% Processor Time', '\Process(CampusGuard.VisionWorker)\% Processor Time' -SampleInterval 5 -MaxSamples 120
   $all = $s.CounterSamples
   $machine = ($all | Where-Object InstanceName -eq '_total' | Measure-Object CookedValue -Average).Average
   $worker = ($all | Where-Object InstanceName -eq 'campusguard.visionworker' | Measure-Object CookedValue -Average).Average / $n
   'Machine {0:N1} %, Worker {1:N1} % of {2} logical CPUs' -f $machine, $worker, $n
   ```

   (The counter names are those of an English Windows.)
3. `.\deploy\Stop-CampusGuard.ps1 -Role Worker`. The Worker's last lines in `Logs\worker-<date>.log` include one per camera: `Frame ordering camera:<Id>: applied=..., stale=..., retiredEpoch=..., cancelled=..., queueDropped=..., staleCapture=..., retiredCapture=...`. Every analysed or discarded frame is in exactly one of the seven counts. The Worker's dropped-frame share = the `queueDropped` of both lines added together, divided by all seven counts of both lines added together. (LIVE-1, one camera at 8 threads: 437 of 7857 = 5.6 %.)
4. Write down the machine CPU, the Worker CPU, the dropped-frame share and both `Frame ordering` lines.

## ANPR camera: Plate purpose and plate-search area (OPS-2)

The camera named `ANPR` runs with Purpose `Face`. Owner decision (2026-12-07): switch it to `Plate` in the deployment window, only if two checks pass first; if either fails it stays `Face` and the result is written down. Purpose lives in the database: it is changed on `/cameras` (the Worker picks it up within 3 seconds, no restart). No release changes it, and no session changes it on the live system.

Window steps (both apps running on the new release, normal traffic at the gate):

1. On `/cameras`, note the camera's `Camera #` (its Id) and watch its live view while vehicles pass. Check 1 passes when the vehicle lane is in view and plates are close enough to read on that view.
2. The `Face` baseline: one 10-minute run (Face detection score and OpenCV threads, A 10-minute run) with both cameras running and the kept `MaxCvThreads`. The thread trial's run with that count may serve.
3. With the Worker stopped, set the camera's Purpose to `Plate` on `/cameras`, then do one more 10-minute run with similar traffic, and confirm plate reads appear on the entry/exit pages. Check 2 passes (owner's rule, 2026-12-07) when, with both cameras running, the whole PC's CPU averages at most 80 % over the 10 minutes, and the Worker's dropped-frame share is no higher than in the `Face` baseline. `Plate` runs only the plate pipeline on that camera; `Both` is not used on this PC (both pipelines on every analysed frame).
4. Both checks pass: keep `Plate`; the plate-search area below is optional. Either check fails: set the Purpose back to `Face` on `/cameras` and write down which check failed, with the figures, in the window record (a note next to the LIVE-1 report in `D:\CampusGuardData\LiveChecks`). Either way, start the Worker again (`.\deploy\Start-CampusGuard.ps1 -WorkerOnly`).

Face recognition stops on that camera while it is `Plate`. Every plate read becomes a plate event (at most one per camera every 15 seconds); two-line plates still read poorly.

**Plate-search area (optional).** By default the plate detector searches the whole frame. If plates only ever appear in one part of the view, give the camera a search area in the runtime `worker.json` (merge it into the existing `RecognitionSettings` section), keyed by the camera's Id. Start from the U20.7 calibration: it was made in July 2026 on the 2688x1520 main stream of a camera then named `Office` (the centre lane from Y 0.28 to 0.58, the CZP275 plate centre at X 0.435, Y 0.412), so check it on this camera's view before relying on it.

```json
{
  "RecognitionSettings": {
    "AnprCameraRoiById": {
      "<camera Id>": { "Enabled": true, "X": 0.30, "Y": 0.28, "W": 0.27, "H": 0.30, "Zoom": 3.0, "DetectorConfidenceThreshold": 0.35 }
    }
  }
}
```

* X, Y, W and H are fractions of the frame (0 to 1); Zoom enlarges the area for the detector; `DetectorConfidenceThreshold` replaces the global plate threshold inside the area.
* The Worker reads it at start: restart the Worker. Its log then shows `ANPR ROI ACTIVE: camera=...; key=Id <n>; ...; overlayFile=...`, and the image in `<Data>\anpr-shadow\roi\` shows the area in green on a full frame. Adjust the four fractions until the band covers the lane where plates are readable, restart and check again. The overlay is a full camera frame (it can show people): delete it once the area is set.
* `"Enabled": false`, or removing the entry, returns the camera to the whole frame. A name-keyed entry in `AnprCameraRoi` is not needed and is deprecated.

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

Key-ring rules: back it up with the data (`Backup-LiveData.ps1` does); never delete or edit its files (lost keys = every stored camera password unreadable, re-enter them); keys roll over automatically every 90 days and old keys stay so old values remain readable; DPAPI LocalMachine binds the key files to this machine, so a restore on another machine needs the camera passwords entered again. With the Windows services (OPS-2), `Install-Services.ps1` gives both service accounts access to the ring; re-running `New-KeyRing.ps1` is not needed (if it is re-run, pass `-Account 'NT SERVICE\CampusGuardWeb','NT SERVICE\CampusGuardWorker'`).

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

## Deployment window checklist (OPS-2)

The owner's KUST deployment window, in order; the details are in each section. The window also takes the pilot to SEC-1: every OPS-2 release includes it, and its first start protects the camera passwords (the SEC-1 upgrade sections above). Nothing here depends on the decisions still open (camera password rotation, retention, alert email): those follow their own sections, in this window or a later one.

Open item, decide first:

* [ ] **Deployment PC: not decided yet.** This checklist assumes the pilot laptop (`D:\CampusGuardRuntime`, data on D:). If the deployment PC is another PC, a move-to-new-PC runbook (a separate batch of work) must exist before the window.

Before the window:

* [ ] KUST IT: the dashboard's DNS name and/or the PC's DHCP reservation (HTTPS on the LAN takes both as parameters).
* [ ] A release published from the OPS-2 commit: `Test-Release.ps1` lists `service-host`, `admin-reset`, `health-alerts` and `https-lan`, and from earlier commits `credential-protection` and `retention-dry-run`.
* [ ] Operators know the new address `https://<name>:5194/`, that each browser signs in once more, and that a password under 12 characters must be changed at the first sign-in (SEC-1 upgrade: roles, sessions and accounts).

In the window:

1. [ ] `Stop-CampusGuard.ps1`. SEC-1 key ring: `New-KeyRing.ps1` (SEC-1 upgrade: camera credentials at rest, step 2). Then bring the SEC-1 sections of the shipped `deploy\config\production` files into the runtime configs, keeping the site's own values: `DataProtection:KeyRingPath` in both `web.json` and `worker.json` (the same path; Start and the services refuse to run without it), `AuthSecurity` in `web.json`, and `"DryRun": true` in the `Retention` section of `worker.json`. Then `Backup-LiveData.ps1 -LiveRoot <run> -Label pre-OPS2` and `current.txt` = the new release. This backup is also the pre-SEC-1 one: it still holds the plain-text camera passwords, so keep it only until they are changed (SEC-1 D5).
2. [ ] Windows services: Installing, steps 2 to 4.
3. [ ] HTTPS on the LAN: window steps 2 to 6 (certificate, `web.json`, `worker.json`, network profile by hand, firewall).
4. [ ] `worker.json`: `MinDetectionScore` 0.8 and `MaxCvThreads` 2 (Face detection score and OpenCV threads, step 1).
5. [ ] `Start-CampusGuard.ps1 -WebOnly` first. The Web log's `Camera credential check` line shows `0 still plain text, 0 failed` and the scrub done; anything else: stop and investigate before the Worker starts (camera credentials at rest, step 6). Then `Start-CampusGuard.ps1 -WorkerOnly`: the Worker log shows the same check with `0 migrated now`, and both cameras connect (step 7). Then the first-start checks of the Windows services and HTTPS sections, the detection-score line, and the reboot check.
6. [ ] Client trust on each control-room PC (HTTPS on the LAN, step 8).
7. [ ] OpenCV threads: 10-minute runs with 1, 2 and 4; keep the count the owner's rule picks (CPU average at most 80 %, then the fewest dropped frames; if none, the lowest CPU and a note that this PC is too small) and write it down (Face detection score and OpenCV threads, steps 2 and 3).
8. [ ] ANPR camera: the two checks (live view; CPU at most 80 % and dropped-frame share not above `Face` with `Plate`); keep `Plate` or return to `Face` and write it down (ANPR camera, steps 1 to 4).

After the live camera check (CLEAN-1 leftovers; each is the owner's call):

* [ ] Remove the two rollback folders in `D:\CGTmp` (`PeopleDirectory-LiveRollout-20261107T095658Z`, `SQLiteRelease-20261104`) by the CLEAN-1 archive route (`D:\CampusGuardData\Archive\CGTmp-20261204\RESTORE.md`).
* [ ] Drive D: has no BitLocker: decide whether to turn it on (biometric data and the key ring live there).
* [ ] The database copies in `D:\CampusGuardData\Archive\patch-backups-sensitive` still hold unredacted `Cameras.Source`: redact or delete them.
* [ ] Dormant biometric copies in `D:\CampusGuardData\Data`, `Enroll`, `Quarantine` and `D:\CampusGuardDevelopment\CameraTest`: keep, archive or delete.
