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

Expected: all tests pass, 1 skipped (the opt-in perf harness; it runs only with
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
  --UseMockHardware=true --UseMockDatabase=false --UsePostgres=false --UseMockSimulator=false --AlertSettings:Email:Enabled=false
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
  --AlertSettings:Email:Enabled=false --Retention:Enabled=false `
  --MultiCamera:Cameras:0:Enabled=false --MultiCamera:Cameras:0:Source=verify-no-camera `
  --CameraSettings:Enabled=false --CameraSettings:Source=verify-no-camera
```

Before doing anything else, confirm in `<scratch>\Logs\worker-<date>.log` that every
`Camera:` line shows `Source: verify-no-camera | Enabled: false` and that the log says
`No enabled cameras in the registry`. If any camera is enabled, stop the Worker at once.
Never enable a camera on the scratch `/cameras` page.

Logs: `<scratch>\Logs\web-<date>.log` and `worker-<date>.log` (derived from the database path).

## 4. Driving the surfaces

- Web up: `GET http://localhost:5291/login` -> 200; `POST /eventHub/negotiate?negotiateVersion=1`
  -> 200 JSON (anonymous - must NOT redirect to /login).
- SignalR relay without cameras: raw WebSocket client - negotiate, connect
  `ws://localhost:5291/eventHub?id=<connectionToken>` with header `X-CampusGuard-EventKey`,
  send handshake `{"protocol":"json","version":1}\x1e`, then an invocation
  `{"type":1,"target":"SendPlateEvent","arguments":[{...PlateEventDto...}]}\x1e`;
  `Clients.All` echoes `ReceivePlateEvent` back to the sender. Same pattern for
  `SendAccessEvent` / `ReceiveAccessEvent`.
- Worker <-> hub: with both apps up the Worker logs `Connected to EventHub.` Stopping the Web
  should produce exactly ONE "EventHub connection lost" warning; restarting it ONE
  "EventHub connection restored" within ~10 s.
- Face and plate events cannot be produced here (no camera, empty gallery). Use the relay test.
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
