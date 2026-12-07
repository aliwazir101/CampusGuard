---
name: verify
description: How to verify CampusGuard changes safely - build, run the tests, and only when a runtime check is really needed, run the Web and/or VisionWorker against a throwaway scratch folder under %TEMP%. Never touches live data, never opens a camera.
---

# Verifying CampusGuard changes (scratch only)

**NEVER use `D:\CampusGuardDevelopment`, `D:\CampusGuardData`, `D:\CampusGuardRuntime`, `D:\CGTmp` or any other live or legacy data path. NEVER open a camera or webcam. NEVER use port 5194 (the live dashboard) or stop a process running from `D:\CampusGuardRuntime` (that is the pilot). If a check seems to need live data or a camera, stop and ask the owner.**

The repo's own `appsettings.json` files point at `D:\CampusGuardData\...`, so an app started
without the overrides below would use a live-looking path. Every app run passes them explicitly.

## 1. Build and test (always - most changes are verified here)

```powershell
dotnet build CampusGuard.slnx --nologo        # must be 0 warnings, 0 errors
dotnet test CampusGuard.Tests --no-build --nologo
```

Expected: all tests pass, 2 skipped (the opt-in perf harness; it runs only with
`$env:CAMPUSGUARD_PERF='1'` and `--filter Category=Perf`). Tests write only under
`%TEMP%\CampusGuardTests\<run>` and clean up after themselves.

Run an app only when the change is visible at runtime (pages, hub, startup, logging).

## 2. Make sure you will not collide with the pilot

```powershell
Get-CimInstance Win32_Process | Where-Object { $_.Name -in 'CampusGuard.Web.exe','CampusGuard.VisionWorker.exe' -or $_.CommandLine -match 'CampusGuard\.(Web|VisionWorker)\.dll' } |
  Select-Object ProcessId, Name, ExecutablePath
```

A process under `D:\CampusGuardRuntime\releases` is the live pilot: leave it alone and use the
scratch port below (5291), never 5194.

## 3. Scratch run (only when needed)

Create a fresh scratch folder. Nothing is copied into it: the apps create and seed an empty
SQLite database themselves. On the empty Users table the Web creates `admin` with a RANDOM
one-time password in `<scratch>\Secrets\initial-admin-password.txt` (line `Password: ...`);
the first sign-in forces a password change of at least 12 characters, which deletes the file.
Never print that password or type it into a tool call: read it inside a script, and fill
browser fields from a 127.0.0.1-only helper that the page fetches, returning only lengths.
Never copy a live database, `Enroll` photos or evidence into it.

```powershell
$scratch = Join-Path $env:TEMP ("cg-verify-" + (Get-Date -Format 'yyyyMMddTHHmmss'))
New-Item -ItemType Directory -Force "$scratch\Data", "$scratch\Enroll", "$scratch\Keys" | Out-Null
# Throwaway hub key for this run only (deleted with the folder). Never print it.
-join ((1..32) | ForEach-Object { '{0:x2}' -f (Get-Random -Maximum 256) }) | Set-Content "$scratch\hubkey.txt"
$scratch
```

Start each app as a background task (`run_in_background`), from the repo root, after
`dotnet build`. Replace `<scratch>` with the folder printed above.

Web (dashboard on http://localhost:5291). The content root must be ABSOLUTE: a relative
`--contentRoot` is resolved against the app's bin folder and the Web exits at once with
`DirectoryNotFoundException`.

```powershell
$env:EventHub__SharedKey = Get-Content '<scratch>\hubkey.txt'
dotnet CampusGuard.Web\bin\Debug\net10.0\CampusGuard.Web.dll --contentRoot "$((Get-Location).Path)\CampusGuard.Web" --environment Development --urls http://localhost:5291 `
  '--RecognitionSettings:DatabasePath=<scratch>\Data\facerec.db' '--RecognitionSettings:EnrollPath=<scratch>\Enroll' `
  '--Dashboard:DatabasePath=<scratch>\Data\facerec.db' --Dashboard:ShowDemoPanels=false `
  '--DataProtection:KeyRingPath=<scratch>\Keys' '--AuthSecurity:InitialAdminPasswordFolder=<scratch>\Secrets' `
  --UseMockHardware=true --UseMockDatabase=false --UsePostgres=false --UseMockSimulator=false --AlertSettings:Email:Enabled=false `
  --AlertSettings:EventLogSource=
```

Both apps must name the SAME scratch key ring (SEC-1: it protects camera credentials and
sign-in cookies). The Worker runs as Production when no environment is set, and Production
refuses to start without `DataProtection:KeyRingPath`.

VisionWorker - only when the Worker side is under test. On an empty database it would seed the
appsettings `USB Camera` (source `0` = the webcam), so the seed is overridden to DISABLED and to a
source that is not a device. Mock AI and mock hardware; retention and email off.

```powershell
$env:BroadcastSettings__EventHubKey = Get-Content '<scratch>\hubkey.txt'
& .\CampusGuard.VisionWorker\bin\Debug\net10.0\CampusGuard.VisionWorker.exe `
  '--RecognitionSettings:DatabasePath=<scratch>\Data\facerec.db' '--RecognitionSettings:EnrollPath=<scratch>\Enroll' `
  --BroadcastSettings:EventHubUrl=http://localhost:5291/eventHub `
  '--DataProtection:KeyRingPath=<scratch>\Keys' `
  --UseMockAI=true --UseMockHardware=true --UseMockDatabase=false --UsePostgres=false `
  --AlertSettings:Email:Enabled=false --AlertSettings:EventLogSource= --Retention:Enabled=false `
  --MultiCamera:Cameras:0:Enabled=false --MultiCamera:Cameras:0:Source=verify-no-camera `
  --CameraSettings:Enabled=false --CameraSettings:Source=verify-no-camera
```

Before doing anything else, confirm in `<scratch>\Logs\worker-<date>.log` that every
`Camera #<Id>: <name>` line shows `Source: verify-no-camera | Enabled: false` and that the log says
`No enabled cameras in the registry`. If any camera is enabled, stop the Worker at once.
Never enable a camera on the scratch `/cameras` page.

Logs: `<scratch>\Logs\web-<date>.log` and `worker-<date>.log` (derived from the database path).

## 4. Driving the surfaces

- Web up: `GET http://localhost:5291/login` -> 200. `/eventHub` is publisher-only (OPS-2d):
  an anonymous `POST /eventHub/negotiate?negotiateVersion=1` -> 401 with an empty body and no
  `Location` (a redirect to /login or the not-found page is a bug); the key in an `eventKey`
  query parameter -> 401; header `X-CampusGuard-EventKey: <key>` -> 200 JSON.
- Publishing without cameras: raw WebSocket client with the key header - negotiate, connect
  `ws://localhost:5291/eventHub?id=<connectionToken>` with the same header, send handshake
  `{"protocol":"json","version":1}\x1e`, then invocations
  `{"type":1,"invocationId":"1","target":"SendAccessEvent","arguments":[{...AccessLogDto...}]}\x1e`
  (or `SendPlateEvent` with a PlateEventDto). Each gets a completion (type 3) and nothing is
  echoed: the hub never sends to clients. In Windows PowerShell's `ClientWebSocket` a cancelled
  `ReceiveAsync` aborts the socket, so stop reading after the handshake reply.
- Live pages: the events reach the pages in process (`LiveEventFeed`). Start the Web with
  `--Dashboard:RefreshSeconds=600` (polling would replace the live rows), sign in as a scoped
  Operator (see Scoped accounts below), open `/entry-exit` (Access events only) or `/camera-matches`:
  an event for an assigned camera (or person) appears without a reload, any other never does,
  and a camera assigned in the scratch `UserCameras` applies at the next event.
- Worker <-> hub: with both apps up the Worker logs `Connected to EventHub.` Stopping the Web
  should produce exactly ONE "EventHub connection lost" warning; restarting it ONE
  "EventHub connection restored" within ~10 s.
- Face and plate events cannot be produced here (no camera, empty gallery). Publish them as above.
- Retention (SEC-1): to exercise a sweep, create synthetic text files under `<scratch>\Data\...`
  with old `LastWriteTime`, and start the Worker with `--Retention:Enabled=true
  --Retention:DryRun=true` (then `false`) instead of `--Retention:Enabled=false`. The first sweep
  runs 2 minutes after start; read the `Retention ...` log lines and the `Retention*` rows in the
  scratch `AuditLogs`. Never on live data.
- Scoped accounts and records (SEC-1 3b): after the Web created the schema, a script may
  insert Operator/Admin rows straight into the SCRATCH `Users` table with an ASP.NET Identity
  V3 hash (`0x01`, PRF 2 = HMAC-SHA512, 100000 iterations, 16-byte salt, 32-byte subkey,
  base64) and `MustChangePassword=0`, plus `UserCameras`/`UserPersons`, access logs, unknowns
  and synthetic evidence files (text bytes, never images). Generate the password inside the
  script and sign in from the same process (`POST /login-endpoint`); for the browser, serve
  a one-shot auto-submit form from 127.0.0.1. Prerendered pages show the scoped lists over
  plain HTTP.

## 4b. Windows services (OPS-2) - only when the service path itself is under test

Needs an elevated shell. NEVER install the real names (`CampusGuardWeb` / `CampusGuardWorker`)
or anything that points at `D:\CampusGuardRuntime` or a live data folder: always
`-NameSuffix -OPS2S` and a scratch runtime root.

- Layout: `<scratch>\runtime` (releases, config, keys, secrets) and `<scratch>\run` (`Data`,
  `Enroll`, `Logs`). Create `runtime\keys`, `run\Enroll` and an EMPTY `run\Data\facerec.db`
  file first (Start and Install refuse a missing database file; the apps create the schema).
- Release: `dotnet publish <project> -c Release -r win-x64 --self-contained false -o
  <scratch>\runtime\releases\<name>\{Web,Worker}`, then a `RELEASE.json` with a SHA-256 per file
  (`Get-CgSha256`) and `capabilities: ["credential-protection","retention-dry-run","service-host",
  "admin-reset","health-alerts","https-lan"]`, and the name in `current.txt`.
- `runtime\config\production\web.json` / `worker.json`: `Urls` = `http://localhost:5291`, the
  scratch database/Enroll/key ring paths, `EventHub:SharedKeyFile` and
  `BroadcastSettings:EventHubKeyFile` = `<scratch>\runtime\secrets\hubkey\production.hubkey.dp`,
  `AuthSecurity:InitialAdminPasswordFolder` = `<scratch>\runtime\secrets\initial-admin`, mocks
  on, email and retention off, `AlertSettings:EventLogSource` = `CampusGuard-OPS2S` (the source
  `Install-Services.ps1 -NameSuffix -OPS2S` creates), and the camera seed disabled with `Source` =
  `verify-no-camera` (as in section 3). No key, password or token in these files (the apps
  refuse them).
- `deploy\Install-Services.ps1 -RuntimeRoot <scratch>\runtime -NameSuffix -OPS2S
  -OperatorAccount "$env:USERDOMAIN\$env:USERNAME" -WhatIf`, then without `-WhatIf`, then
  `deploy\Start-CampusGuard.ps1 -RuntimeRoot <scratch>\runtime`.
- Checks: `sc.exe qc|qfailure|qfailureflag|qsidtype <name>-OPS2S`, `/healthz` = `ok`, the
  log lines from section 3, `Connected to EventHub.` Crash test: kill only a process whose
  `ExecutablePath` starts with the scratch folder; System log 7031, new PID after ~10 s.
  Fatal-exit test: stop the Web service, hold port 5291 with a `TcpListener`, start it: it
  exits with 1 and is restarted at 10/30/60 s; release the port and `/healthz` answers again.
- Clean up: `deploy\Stop-CampusGuard.ps1 -RuntimeRoot ...` (both `stopped gracefully`, they stay
  stopped, `WIN32_EXIT_CODE 0`), then `deploy\Uninstall-Services.ps1 -RuntimeRoot ...`; confirm
  no `CampusGuard*` service is left. Files created by the services (hub key, initial-admin
  password) belong to the deleted service accounts: run `takeown /F <scratch> /R /A /D Y` and
  `icacls <scratch> /reset /T /C /Q` before deleting the scratch folder (section 5). Never read
  those files.
- Admin password reset (OPS-2b2): `deploy\Reset-AdminPassword.ps1 -RuntimeRoot <scratch>\runtime`
  ALWAYS with `-RuntimeRoot` (the default is the live runtime), elevated, with the scratch apps
  stopped. It needs a release with `admin-reset`. For a pre-SEC-1 database, publish 17b0ae9 into
  the scratch root and start it once (console, `LOCALAPPDATA` pointed into the scratch folder).
  Read the one-time password from `runtime\secrets\admin-reset\*.txt` inside the script and sign
  in with `POST /login-endpoint` (expect a redirect to `/change-password`); never print it.
- Health alerts (OPS-2c), console mode on a scratch runtime, elevated: create the event source
  `CampusGuard-OPS2S` (`[Diagnostics.EventLog]::CreateEventSource('CampusGuard-OPS2S',
  'Application')`, deleted with `DeleteEventSource` at the end; never create or delete
  `CampusGuard`) and name it in `AlertSettings:EventLogSource` in both configs. Put
  `WorkerStaleMinutes`, `CameraOfflineMinutes`, `DashboardUnreachableMinutes` = 1 in the
  configs BEFORE the first Worker start (the Worker seeds the rules from them). Stop and start
  one app with `Stop-CampusGuard.ps1 -Role Worker|Web` and `Start-CampusGuard.ps1
  -WorkerOnly|-WebOnly`; expect the Alerts row (ending `[health:...]`), event 1001/1003 (restored
  1101/1103) and the banner in prerendered pages (`<li class="health-banner-item ...">`) of
  scratch users inserted as above. Camera banner: never enable a camera while a Worker runs;
  with the Worker stopped, insert an enabled `Cameras` row with Source `verify-no-camera` and a
  camera `DeviceHealth` row with an old `LastFrameUtc`, and keep the Worker heartbeat row fresh
  from the script. Email: `Set-SmtpPassword.ps1 -RuntimeRoot <scratch>\runtime -Password
  <SecureString>` and a local SMTP sink on 127.0.0.1 that compares the password by SHA-256.

## 4c. HTTPS on the LAN (OPS-2e) - only when the HTTPS mode itself is under test

Elevated, on a scratch runtime as in 4b: console mode first, the `-OPS2S` services only to prove
the key grant. Never the real certificate, `D:\CampusGuardRuntime` or a real firewall rule.

- Release: as in 4b, with `https-lan` in `capabilities`; the release name must end in a 7-hex
  commit (`20261207-0000-<sha7>`) or Start refuses `current.txt`.
- Certificate: `deploy\New-CampusGuardCertificate.ps1 -DnsName cg-verify-<stamp> -IpAddress
  127.0.0.1 -RuntimeRoot <scratch>\runtime -NameSuffix -OPS2S` (LocalMachine\My; the `.cer` goes
  to the scratch `certs\`). Note the thumbprint.
- `web.json`: `Https` = `Enabled` true, `HostName` `cg-verify-<stamp>`, `BindAddress` `127.0.0.1`,
  `Port` 5443, `LoopbackHttpPort` 5291, the thumbprint (keep `Urls` = `http://localhost:5291`);
  `worker.json` `EventHubUrl` = `http://localhost:5291/eventHub`. For the services add the 4b
  hub key file settings.
- Probe with your own TLS client (PowerShell 5.1: an `Add-Type` C# helper; PowerShell passes
  `$null` to a .NET string as `""`): `SslStream` to 127.0.0.1:5443 with the host name as target
  (only `UntrustedRoot` may remain; `other.test` must add a name mismatch); `GET
  http://127.0.0.1:5291/login` = 308 to `https://cg-verify-<stamp>:5443/login`; `/healthz` = 200 on
  loopback; `/eventHub/negotiate` 401 on loopback, 404 over HTTPS; HSTS for the name only; Host
  `evil.test` = 400. A sign-in shows `__Host-CampusGuard.Auth` (secure, samesite=lax). Never
  print cookie values or the one-time password.
- Firewall: `deploy\Set-CampusGuardFirewall.ps1 -RuntimeRoot <scratch>\runtime -NameSuffix -OPS2S
  -WhatIf` only (console mode: any program; with `services.json`: the Web service).
- Clean up: Stop, `Uninstall-Services.ps1` if installed, then check the subject is
  `CN=cg-verify-*` and `Remove-Item Cert:\LocalMachine\My\<thumbprint> -DeleteKey`; confirm no
  `cg-verify` certificate is left, then the scratch folder as in 4b.

## 5. Clean up (always, even after a failure)

Stop both apps (stop the background tasks; Ctrl+C in their console also works), confirm no
`CampusGuard.Web` / `CampusGuard.VisionWorker` process started from the repo `bin` folders is
left, then delete the scratch folder - and only a folder matching `%TEMP%\cg-verify-*`:

```powershell
if ($scratch -like (Join-Path $env:TEMP 'cg-verify-*')) { Remove-Item -LiteralPath $scratch -Recurse -Force }
Remove-Item Env:\EventHub__SharedKey, Env:\BroadcastSettings__EventHubKey -ErrorAction SilentlyContinue
```

## Gotchas

- The Worker reads appsettings once at startup, but re-reads the camera registry (the
  `Cameras` table) every 3 seconds: a camera enabled in the UI starts immediately.
- Expected noise: the anonymous `/login` page logs a `/_blazor` negotiate 401 in the browser
  console (circuits need a signed-in user; the form posts normally), and the first page load
  of a new scratch run may log one antiforgery "key was not found in the key ring" error (the
  browser kept a cookie from an earlier run's key ring; a new cookie is issued).
- `dotnet run` uses the launch profile (port 5142, Development) and the repo appsettings
  paths; do not use it for verification - use the explicit commands above.
- Deploying or running the pilot is not verification: use `deploy\` and `docs/DEPLOYMENT.md`,
  and only when a brief says so.
