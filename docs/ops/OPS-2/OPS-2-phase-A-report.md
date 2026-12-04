# OPS-2 Phase A: run unattended, safely, on the LAN

Branch `ops/ops-2`, cut from `master` 40423fd (SEC-1 tip) on 2026-12-04. Start checks passed:
master = 40423fd, `git status --porcelain` empty, no CampusGuard process, `dotnet build` 0 warnings / 0 errors.
Phase A changed no code. Health inventory detail: `health-inventory.md` (same folder).

**Approved by the owner as recommended (D1-D22), 2026-12-04.** Phase B follows the commit order in section 4.

## 1. Summary

**Why the pilot died silently.** Web and Worker are console children of `Start-CampusGuard.ps1`. Nothing restarts them when they end. A Windows Update restart, a log-off or a crash ends them for good. Nothing turns a stale heartbeat into an alert: the 15 s heartbeats exist (`DeviceHealth`), but staleness is judged only when somebody opens `/system-health`. Two defects make it worse:

* The Worker exits with code 0 even after a fatal exception (`VisionWorker/Program.cs:393-396`). A service manager would treat that as a clean stop and would not restart it.
* The camera-offline alert ignores two of the three outage paths ("Frame stream stopped", "Capture stalled"). Any bare reconnect resets its clock (`CameraWorker.cs:1183`, `1206-1223`).

**Why the dashboard cannot go on the LAN yet.**

* **HTTP only.** Start accepts only a single `http://host:port` (`Start-CampusGuard.ps1:87-91`). `UseHttpsRedirection` runs without an HTTPS port and does nothing (`Web/Program.cs:189`). The auth cookie has no `SecurePolicy` (`Web/Program.cs:41-51`).
* **`/eventHub` is anonymous at the endpoint** (`Program.cs:417`). The key is checked only after negotiate (`EventHub.cs:41-73`), and every key holder gets every event (`Clients.All`, `EventHub.cs:87-95`).
* **The subscribers hold the publisher key.** They are two Blazor pages that connect back to the Web through the browser-facing URL (`CameraMatches.razor:911-919`, `EntryExit.razor:1020-1028`), and they filter scope only after receipt. Under HTTPS with a self-signed certificate those server-to-self connections would fail TLS, and live push would silently stop.
* **Anyone can modify the runtime.** `D:\` and `D:\CampusGuardRuntime` inherit `Authenticated Users:(M)` and `Users:(RX)`, so any local account can replace release binaries or config. Under a service identity that becomes privilege escalation.

**Plan in one line each:**

* **Services.** Both apps run as Windows services under virtual accounts. They read their runtime config and a key-ring-protected hub key themselves. SCM restarts them (10 s / 30 s / 60 s). Install hardens the ACLs.
* **Health watching.** The Web watches the Worker and the Worker watches the Web. A persistent banner shows every open condition, with email when SMTP exists and Event Log entries when it does not.
* **HTTPS.** Kestrel serves HTTPS with a store certificate selected by thumbprint. The cookie becomes `__Host-` and `Secure`. A loopback-only HTTP listener stays for the Worker and the health probe.
* **`/eventHub`.** It becomes publisher-only with endpoint authentication, so anonymous negotiate gets 401. Delivery to the dashboards moves to an in-process feed filtered by each circuit's current scope.
* **Rollback guard.** `RELEASE.json` carries capabilities, and Start refuses `Retention.Enabled=true` on a release that lacks `retention-dry-run`.

Facts about this PC (the pilot box) that shape the design:

* 443 is held by VMware (`vmware-hostd`) and 80 by HTTP.sys (PID 4).
* The active network profile is **Public**.
* The session shell is elevated, so the Phase B service and certificate scratch checks can run here.
* The runtime has no `keys\` folder yet, because the SEC-1 deployment window is still pending. OPS-2's window comes after it, or combined with it.

## 2. Areas

### 2.1 Windows services, identity, secrets

| # | Finding | Where |
|---|---|---|
| S1 | The Worker already calls `AddWindowsService` (`CampusGuardWorker`) and pins its content root | `VisionWorker/Program.cs:21-25,141-144`; csproj:29 |
| S2 | The Web has no WindowsServices package and no service lifetime. Its content root comes from `--contentRoot` set by Start | `CampusGuard.Web.csproj:10-25`; `Web/Program.cs:21`; `Start:133` |
| S3 | A fatal exception leaves exit code 0, so no SCM recovery would run | `VisionWorker/Program.cs:393-396` |
| S4 | Config reaches the apps only as child environment variables built by Start. The hub key is DPAPI **CurrentUser**, decrypted by Start | `Start:65-66,95-96,129-134`; `Common.ps1:105-147,153-176` |
| S5 | Readiness probe = `GET http://localhost:<port>/login`. No health endpoint | `Start:139-150` |
| S6 | Inherited `Authenticated Users:(M)`, `Users:(RX)` on `D:\` and on the runtime root | `icacls` |
| S7 | `New-KeyRing.ps1` grants one account (the current user). Stop works by Ctrl+C on a private console, which does not apply to services | `New-KeyRing.ps1:31,39`; `Common.ps1:315-320` |

**Hosting changes**

* Web: add `Microsoft.Extensions.Hosting.WindowsServices` 10.0.13, the same version as the Worker, and `AddWindowsService`. Content root = `AppContext.BaseDirectory` only when `WindowsServiceHelpers.IsWindowsService()`. Console and scratch runs are unchanged.
* Both apps: any abnormal end sets exit code 1. That covers a fatal exception and a `BackgroundService` fault that stops the host.
* The auto-added EventLog logger is set to `None`, so camera-reconnect warnings never flood the Event Log. Health events are written explicitly (2.2).

**Runtime config, D3.** Both apps accept `--runtime-config <file>`. Infrastructure `RuntimeConfigFile` adds the JSON after the default sources, ignores `_` keys, and refuses keys that look like secrets or contain `:`, with the same rules as `Read-CgConfig`. Start passes it in console mode too, so both modes read config identically.

**Secrets, D2.**

* The apps read a key-ring-protected file themselves: `EventHub:SharedKeyFile` (Web) and `BroadcastSettings:EventHubKeyFile` (Worker), pointing at `secrets\hubkey\<config>.hubkey.dp`.
* Data Protection purpose: `CampusGuard.EventHub.SharedKey.v1`.
* The Web creates the file on first start when it is missing (32 random bytes, never logged). The Worker only reads it, retrying every 30 s.
* Plain `SharedKey` stays available for dev and scratch runs.
* The same mechanism later serves the SMTP password (`AlertSettings:Email:PasswordFile`).
* The old `production.hubkey.dpapi` stays only for a console rollback to a pre-OPS-2 release.

**Health endpoint.** `/healthz` on the Web: anonymous, body `ok`, no details.

**`Install-Services.ps1`** (`-RuntimeRoot`, `-ConfigName`, `-NameSuffix`, `-WhatIf`)

* Creates `CampusGuardWeb` and `CampusGuardWorker` (own process) under `NT SERVICE\<name>`.
* binPath = `"<release>\Web\CampusGuard.Web.exe" --contentRoot "<release>\Web" --environment Production --runtime-config "<root>\config\<name>\web.json"`. The Worker's binPath follows the same pattern.
* Start type Automatic. Recovery: restart after 10 s, 30 s, then 60 s; the counter resets after 1 day; `failureflag 1`.
* Registers the Event Log source `CampusGuard` and applies the ACLs below.
* Refuses when the release lacks the `service-host` capability, when a console CampusGuard process is running, or when any Start config check fails.

**`Uninstall-Services.ps1`**: graceful stop, delete both services, report what was left. It never deletes data, keys or secrets.

**Start/Stop.** With the services installed, they drive the services:

1. Verify the release and its capabilities.
2. Re-point binPath when `current.txt` changed.
3. `Start-Service` Web, wait for `/healthz`, then start the Worker.
4. Stop = Worker then Web through SCM.

Without the services: console mode as today (dev).

ACLs (D6, inheritance removed on the runtime root and on the data root):

| Path | Web svc | Worker svc | Admins + SYSTEM | Note |
|---|---|---|---|---|
| runtime root, `releases\`, `config\<name>\` | RX | RX | F | services can never write binaries or config |
| `secrets\hubkey\` | M | R | F | the Web creates the hub key file |
| `secrets\initial-admin\` | M | - | F | SEC-1 D18 |
| `keys\` | M | M | F | `New-KeyRing.ps1 -Account` accepts both SIDs; either app may roll a key |
| `<run>\Data` (db, wal, evidence, `PlateWatchlist.json`) | M | M | F | removes the inherited Users / Authenticated Users entries |
| `<run>\Enroll` | M | RX (confirm in scratch) | F | |
| `<run>\Logs` | M | M | F | operator account RX for troubleshooting |
| certificate private key | R | - | - | 2.3 |
| `launcher.log`, backups | - | - | F | Start, Stop and Backup run elevated |

**Proof**

* **Tests:**
  * `RuntimeConfigFile` overrides appsettings, refuses secret-like and `:` keys, and ignores `_` keys.
  * Protected secret round trip with a `TestTempRoot` key ring: created once, never overwritten, readable by a second provider on the same ring.
  * Exit-code mapping.
  * xUnit runs `powershell.exe Install-Services.ps1 -WhatIf` against a `TestTempRoot` fixture: exact `sc` settings, no secret in the output, ASCII + CRLF.
* **Scratch (elevated, Phase B):**
  1. Scratch runtime root and data under `%TEMP%\cg-verify-*`, mock hardware, cameras disabled, port 5291.
  2. Install `CampusGuardWeb-OPS2S` and `CampusGuardWorker-OPS2S`, then Start.
  3. Check both are Running, `/healthz` answers 200, and the Worker logs `Connected to EventHub`.
  4. `Stop-Process -Force` the Worker: a new PID within about 10 s, plus System-log event 7031.
  5. `sc qc` shows AUTO_START and `sc qfailure` shows the actions.
  6. Stop: the shutdown lines are logged and the WAL is checkpointed.
  7. Uninstall, then confirm both services are gone.

### 2.2 Health alerts nobody can miss

Inventory (detail in `health-inventory.md`):

* `DeviceHealth`: one row per device, overwritten. The Web and Worker heartbeats every 15 s, cameras about every 30 s (`ServiceHealthHeartbeatService.cs:17`, `WebHealthHeartbeatService.cs:15`).
* `SystemHealthPolicy` thresholds: service 45/120 s, camera 90/180 s (`SystemHealthPolicy.cs:47-50`). They are evaluated only when `/system-health`, Home or the header pill render.
* `AlertRules` holds `CameraOffline`, with `ThresholdMinutes` defaulting to 5 (`AlertNotificationService.cs:135-139`).
* The email outbox (`NotificationLog`, leases, retries) exists **in the Worker only**.
* Health alerts have no access log or group, so scoped users never see them (`ScopeRules.cs:100-109`).
* There is no layout banner (insertion point `MainLayout.razor:205-207`, existing 30 s timer `:346-355`) and no non-email notifier.

**Who evaluates what (D7).** Thresholds come from `AlertRules`, editable by Admins on `/alerts`; defaults are seeded and used when a row is missing.

* **Camera offline**, evaluated by the Worker (existing rule, 5 min):
  * The outage clock starts at the last delivered frame, on all three offline paths.
  * A bare reconnect does not clear it; only a frame does.
  * The clock is persisted as the additive column `DeviceHealth.LastFrameUtc` (all three databases), so a Worker restart keeps it.
  * "Camera restored after N min" is raised for an outage that was alerted.
* **Worker stale**, evaluated by the Web's new `HealthWatchService` every 30 s (new rule `WorkerStale`, 3 min):
  * Triggers when the `__service:vision-worker__` heartbeat is older than the threshold or the Worker reported a stop.
  * While it is open, camera conditions show as "unknown", so there is no per-camera storm.
* **Dashboard unreachable**, evaluated by the Worker (new rule `DashboardUnreachable`, 5 min): hub disconnected **and** `http://127.0.0.1:<loopback>/healthz` failing.
* **One alert per episode.** Each episode produces one `Alerts` row and one email, deduplicated by `health:<kind>:<subject>:<startUtc>` through the existing `NotificationLog` idempotency. Restarts do not duplicate.

**Banner.** New `HealthBanner.razor` in `MainLayout` (between the header and the workspace), not dismissible:

* Red for Worker down, amber for cameras offline longer than N.
* Each item shows its since-time and links to `/system-health`.
* Admins see everything. Operators and Viewers see Worker down plus the cameras in their scope.
* An optional chime plays when a new condition opens (mutable per session).

**Email (D8).** Move `EmailNotificationChannel`, `AlertSettings` and the outbox sweep into Infrastructure and run the sweeper in **both** hosts (the existing delivery lease prevents double sends). The Worker-down email can only come from the Web. The SMTP password comes from a protected file, never from config.

**Without SMTP (D9).**

* Banner plus chime on the control-room PC.
* Windows Application Event Log entries: source `CampusGuard`, ID 1001 Worker stale, 1002 camera offline, 1003 dashboard unreachable, 1101-1103 restored. Site IT can attach a Task Scheduler action to these.
* With internet access, a dedicated Gmail or Outlook mailbox with an app password is the cheapest email path.
* SMS and WhatsApp are out of scope.

**Web unreachable: what can realistically catch it (D10).**

| Cause | Caught by |
|---|---|
| Crash | SCM restart |
| Alive but not answering | The Worker's `DashboardUnreachable` alert (email + Event Log) |
| Whole machine down (power) | Nothing on the box. The control-room browser's reconnect dialog is the only signal; an off-box check would be the real fix, and it is out of scope. |

A scheduled-task watchdog adds little on top of this. Not recommended now.

**Proof**

* **Unit tests on a pure `HealthWatchPolicy`:**
  * A stale Worker opens one condition; cameras show unknown while it is open.
  * Camera offline is judged by `LastFrameUtc`, and restored is raised.
  * Banner scope filtering.
  * The episode key is stable across restarts.
* **`CameraOutageClock`:** a bare reconnect does not reset it, all three paths start it, and a frame clears it.
* **`LastFrameUtc`:** SQLite and Mock round trip, plus a Postgres schema-text guard.
* **Email:** the sweeper in two hosts with a fake channel sends exactly once.
* **Scratch:** rule thresholds set to 1 min.
  * Stop the Worker: the banner, the `Alerts` row and an Event Log 1001 entry appear. Start it: restored.
  * Stop the Web: the Worker raises 1003.
  * Camera banner: synthetic `DeviceHealth` rows in the scratch database. No camera is ever enabled.

### 2.3 HTTPS on the LAN

| # | Finding | Where |
|---|---|---|
| H1 | Start accepts only a single `http://` URL | `Start:87-91` |
| H2 | `UseHttpsRedirection` runs with no HTTPS port: no effect | `Program.cs:189` |
| H3 | `UseHsts` runs outside Development, but the header is only ever sent over HTTPS and never for localhost | `Program.cs:182-187` |
| H4 | Cookie: `SecurePolicy` unset (SameAsRequest), HttpOnly, SameSite Lax by default; name `.AspNetCore.Cookies` | `Program.cs:41-51` |
| H5 | `AllowedHosts` is `*` | `Web/appsettings.json:8` |
| H6 | The Worker hub URL and the Start probe use plain localhost | `worker.json:14`; `Start:144` |

**`Https` section in `web.json`**

| Key | Meaning |
|---|---|
| `Enabled` | turns HTTPS mode on |
| `HostName` | the name operators use |
| `BindAddress` | a LAN IP or `0.0.0.0` |
| `Port` | HTTPS port |
| `RedirectHttpPort` | 0 = no LAN HTTP listener |
| `LoopbackHttpPort` | loopback-only HTTP port |
| `CertificateThumbprint` | certificate to load |
| `CertificateStoreLocation` / `CertificateStoreName` | default `LocalMachine` / `My` |
| `HstsMaxAgeDays` | HSTS max-age |

**Listeners**

* With `Https:Enabled`, the listeners are set in code and `Urls` is ignored.
* HTTPS listens on BindAddress:Port.
* Optional HTTP redirect: 308 to `https://HostName[:Port]/path?query`, always built from the configured name and never from the request `Host`.
* Loopback `127.0.0.1:LoopbackHttpPort` answers only `/eventHub` (publisher) and `/healthz`; everything else redirects to HTTPS.

**Certificate checks at start (Production refuses on failure)**

* Found by thumbprint, with a readable private key, the serverAuth EKU, and not expired.
* Warns under 30 days to expiry (log plus an Admin banner item) and when HostName or BindAddress is not in the SAN.

**Fail closed.** In Production, an HTTP binding on a non-loopback address without HTTPS refuses to start. Localhost-only mode (http://localhost, HTTPS off) stays supported for dev and for the current pilot.

**Cookies and headers (D13, D12)**

* In HTTPS mode the auth cookie is `__Host-CampusGuard.Auth` with `SecurePolicy=Always`, HttpOnly, SameSite Lax. Antiforgery gets `SecurePolicy=Always` (SameSite Strict is its default).
* HSTS is sent only in HTTPS mode: max-age 30 days, no includeSubDomains or preload.
* `AllowedHosts` = HostName, BindAddress, localhost, 127.0.0.1.

**Start.** Accepts either localhost HTTP or an `Https` block. Readiness = `http://127.0.0.1:<loopback>/healthz`. The `worker.json` `EventHubUrl` must be `http://localhost:<loopback>/eventHub`.

**Scripts**

* `New-CampusGuardCertificate.ps1 -DnsName <name[,...]> -IpAddress <ip> [-Years 2]`:
  * Creates the certificate in LocalMachine\My: RSA 2048, non-exportable key, CA=false, serverAuth EKU.
  * Exports only the public `.cer` to `<root>\certs\`.
  * Grants the Web service Read on the private key and prints the thumbprint.
* `Set-CampusGuardCertificate.ps1 -Thumbprint` (customer certificate imported by the owner): validates it and grants Read to the Web service.
* `Set-CampusGuardFirewall.ps1 -Port <p> [-RedirectPort <p>] -RemoteAddress <LocalSubnet|list> [-Remove]`:
  * Inbound TCP rules scoped to the service `CampusGuardWeb`, profiles Domain and Private.
  * Warns when the active profile is Public, which it is on this PC (D16).
  * Never opens the loopback port.

**Client trust (runbook)**

1. Copy the `.cer` to each control-room PC.
2. `Import-Certificate -CertStoreLocation Cert:\LocalMachine\Root` (elevated), or double-click it and install for Local Machine into Trusted Root.
3. Firefox: `security.enterprise_roots.enabled`.
4. Check the padlock.
5. Renew before expiry (the banner warns).

**Proof**

* **Unit tests:** option validation (LAN HTTP refused in Production); certificate checks on in-memory `CertificateRequest` certificates; the redirect ignores a forged `Host`; the loopback allowlist; cookie options per mode.
* **Real Kestrel test** on ephemeral loopback ports with an in-memory certificate: HTTPS `/healthz` 200, HTTP 308, `Set-Cookie` has `__Host-`, `Secure`, `HttpOnly`, `SameSite=Lax`.
* **Scratch:**
  1. Create a scratch certificate with the script (CN `cg-verify-<stamp>`).
  2. HTTPS on 127.0.0.1:5443, loopback on 5291.
  3. Sign in and check the cookie flags and the redirect.
  4. Delete the certificate from the store and delete its `.cer`.
  5. Firewall script with `-WhatIf` only.

### 2.4 `/eventHub`

| Party | Connects | Presents key | Receives | Can publish |
|---|---|---|---|---|
| Worker `LiveEventBroadcaster` | `http://localhost:5194/eventHub`, header `X-CampusGuard-EventKey` (`LiveEventBroadcaster.cs:68-72`) | yes | its own echo | yes |
| Camera Matches circuit | server-side `HubConnection` to the browser-facing `/eventHub` (`CameraMatches.razor:911-919`) | yes (`EventHub:SharedKey`) | every access event, scope filtered after receipt (`:922-928`) | yes |
| Entry/Exit circuit | same (`EntryExit.razor:1020-1028`) | yes | same (`:1031-1043`) | yes |
| Browser JS | none: no SignalR client in `wwwroot` | - | - | - |
| Anonymous LAN client | `POST /eventHub/negotiate` gets 200 and a connection id (verify SKILL section 4); the connection is aborted in `OnConnectedAsync` | no | nothing | no |
| `/_blazor` | anonymous negotiate already gets 401 (verify SKILL gotchas) | - | - | - |

Also: the hub still accepts the key as an `eventKey` query parameter (`EventHub.cs:57-60`), and a key in a URL ends up in logs.

**Endpoint authentication (D17).** A small `CampusGuardEventPublisher` authentication scheme: header only, constant-time compare, no query parameter. `MapHub<EventHub>("/eventHub").RequireAuthorization(<publisher policy>)` makes negotiate without the key answer 401 before any connection id exists. In HTTPS mode the hub is reachable only on the loopback listener.

**Publisher-only hub.** `SendAccessEvent` and `SendPlateEvent` hand the event to an in-process `LiveEventFeed` singleton. The hub never calls `Clients.*`, so no SignalR subscriber exists.

**Subscribers.** Authenticated Blazor circuits, in process:

* `LiveEventFeed.Subscribe(Func<UserScope?> currentScope, handler)`.
* The feed evaluates the circuit's **current** database scope (`CurrentUserScopeService`, revalidated every minute) **before** calling the handler: `AllowsAccessEvent(camera, person)` for access events, `AllowsPlateEvent(camera)` for plate events.
* A null scope delivers nothing. Admin is unscoped.
* Out-of-scope events never reach that circuit's code, so they cannot reach its browser.

**Page changes.** Camera Matches and Entry/Exit replace `HubConnectionBuilder` with the feed subscription. Web code no longer reads `EventHub:SharedKey` except in the publisher handler.

**Later, not built now.** A browser-side client would get its own cookie-authenticated hub with server-side groups per camera name and person id.

**Proof**

* **Before** (scratch at the Phase B base): anonymous negotiate gets 200. A raw WebSocket with the key receives every event.
* **After:**
  * Anonymous negotiate gets 401; with the key it gets 200.
  * `SendPlateEvent` is accepted and nothing is echoed back.
* **`LiveEventFeed` unit tests:**
  * In-scope events are delivered and out-of-scope handlers are never invoked.
  * A scope change applies at the next event.
  * A null scope delivers nothing.
  * A throwing handler does not affect the others.
* **Contract tests:** a real-Kestrel test for 401/200. A UI-contract test that no page builds a `HubConnection`.
* **Verify SKILL section 4** updated to the new expectations.

### 2.5 Rollback guard

**Findings**

* `RELEASE.json` holds `commit` and no capabilities (`Publish-Release.ps1:76-88`).
* Start verifies hashes, not features (`Start:55-57`).
* The risk is documented, but only by hand (`DEPLOYMENT.md:133`).
* The runtime's current release `20261203-1433-17b0ae9` predates 40423fd.

**Design (D18)**

* Publish computes `capabilities` in the clean clone with `git merge-base --is-ancestor <introducing commit> <commit>`. The table lives in `Common.ps1`: `retention-dry-run` = 40423fd61252e8ecbc6618cfeba965f1d77c6a35, later `service-host` and `hub-key-file`.
* `RELEASE.json` is not in its own hash list, so `Test-CgRelease` is unaffected.
* Start, in every mode including `-WorkerOnly` and service mode, refuses when `worker.json` has `Retention.Enabled=true` and the release lacks `retention-dry-run`. A release without the field has no capabilities (fail closed).
* The guard checks only `Retention.Enabled`; the always-on 90-day log cleanup is not part of it (owner addendum).

**Proof.** xUnit runs `Start-CampusGuard.ps1 -RuntimeRoot <TestTempRoot fixture> -WhatIf` against a fixture release with hashed dummy files and dummy DB, Enroll and key folders:

* Enabled + no capability: refused.
* Enabled + capability: passes.
* Disabled + no capability: passes.

The ancestry helper is tested on this repo: 40423fd is an ancestor of HEAD; for 17b0ae9 the capability is false.

### 2.6 Detection items (own commits, last)

**Per-camera cap by Id (D20)**

* Today the dictionary is keyed by camera name (`RecognitionSettings.cs:498`) and resolved by name (`FaceDetectionSizePolicy.cs:74-75`, `CameraWorker.cs:268,437-444`). Names contain `:`, so no setting can address them (`DEPLOYMENT.md:40`).
* New `CameraFaceDetectionMaxSidePxById` (key = `Cameras.Id` as text; a non-numeric key gets a warning and is ignored).
* Lookup order: Id, then name (deprecated, one warning per key at start naming the Id form), then global. An unmatched Id gets a warning.
* Example: `"CameraFaceDetectionMaxSidePxById": { "1": 1280 }` flattens to `RecognitionSettings__CameraFaceDetectionMaxSidePxById__1`, which passes `Read-CgConfig`.
* Tests: extend `FaceDetectionSizePolicyTests` and `DecodeOncePipelineTests`, plus a flattening test.

**`MinDetectionScore` (D19)**

| Source | Value today |
|---|---|
| YuNet `scoreThreshold` in `OpenCvFaceDetector` | hard-coded 0.8 (`OpenCvFaceDetector.cs:13,179`) |
| Code default | 0.90 (`RecognitionSettings.cs:73`) |
| Worker appsettings | 0.60 (`appsettings.json:16`) |
| `deploy/config/production/worker.json` | absent |

The setting is a **post-detection quality gate** (`CameraWorker.cs:1549`, `EnrollmentCapture.cs:153`). With 0.60 it never bites under the 0.8 floor, so today's effective behaviour is 0.8. The Web's detector (Face Compare, enrollment screening) uses the same hard-coded 0.8 (`DependencyInjection.cs:88`).

* **Design:**
  * `OpenCvFaceDetector` takes the threshold, and Infrastructure DI reads `RecognitionSettings:MinDetectionScore` (default 0.8) in both hosts.
  * Set 0.8 in the code default, the Worker `appsettings.json` and the production `worker.json`, plus a runbook step for the live runtime `worker.json`.
  * Values outside [0.5, 0.99]: warning, then 0.8.
  * The gate keeps the same value, so behaviour is identical.
* **Tests:**
  * Guard test: the code default and both shipped Worker configs equal 0.8, and no Web config sets another value.
  * Detector threshold test on the real model with an existing fixture.
  * Out-of-range fallback.

### 2.7 Test flake watch

`Worker_ReconfigurationDuringInference_FencesOldEpochAfterInference` (`CameraFrameOrderingTests.cs:221-246`) does **not** have the RTSP-DRAIN pattern:

* RTSP-DRAIN slept a fixed 100 ms and then asserted completion, which is a race.
* This test synchronises on events: `Entered` is a TCS and `Release` is an MRE (`:339-351`). Its `WaitAsync(5 s)` calls are only liveness bounds.
* `ControlledDetector` blocks a pool thread (`Release.Wait(10 s)`). In the abnormal 53-minute run the pool was starved, so `Task.Run` (`:226`) could itself wait more than 5 s.

There is no deflake under the brief's condition. Optional, D21: raise the four `ControlledDetector` tests' bounds from 5 s to 30 s (test-only; no cost on green runs).

## 3. Decisions (recommendation first)

| # | Decision | Recommendation |
|---|---|---|
| D1 | Service identity | Virtual accounts `NT SERVICE\CampusGuardWeb` / `NT SERVICE\CampusGuardWorker`: no password to expire, one SID each for ACLs. A dedicated local account only if a site's policy demands it. |
| D2 | Hub key under services | Protected with the SEC-1 key ring, file `secrets\hubkey\<config>.hubkey.dp`, created by the Web on first start. No new package; one secret root already backed up. DPAPI LocalMachine + ACL is the fallback. Keep the old `.dpapi` only for console rollback. |
| D3 | How services get config | Apps read `--runtime-config` themselves in both modes, with Start's refusal rules. No registry Environment block (the service key is readable by local users). |
| D4 | Release switching | Start re-points the service binPath to `current.txt` after verification. Services refuse releases without `service-host`; rolling back past OPS-2 = uninstall the services and use console mode. |
| D5 | Restart policy | Restart after 10 s / 30 s / 60 s, then every 60 s; reset after 1 day; `failureflag 1`; Automatic (not delayed) start; no SCM dependency (the Worker already tolerates the Web being down). |
| D6 | Lock down ACLs | Yes, in the window after the backup: inheritance removed on the runtime root and `<run>` data root, table 2.1. The operator then needs an elevated shell for scripts and gets RX on `Logs`. |
| D7 | Health split and thresholds | Web: Worker stale (3 min) + banner. Worker: camera offline (existing rule, 5 min, gaps fixed) + dashboard unreachable (5 min). All in `AlertRules`, Admin-editable. |
| D8 | Email from the Web | Yes: move the channel and the outbox sweep into Infrastructure and run the sweeper in both hosts. SMTP password from a protected file. |
| D9 | No-SMTP sites | Banner + chime + Windows Event Log (IDs above). Suggest a dedicated mailbox with an app password where internet exists. |
| D10 | Web-unreachable watchdog | No scheduled task now. SCM handles crashes, the Worker alerts on hangs, a power loss is uncatchable on-box (documented). |
| D11 | Ports | On this PC 443 = VMware, 80 = HTTP.sys: HTTPS on **5194** on the LAN address, no LAN HTTP listener, loopback HTTP on **5193** for the Worker hub and `/healthz`. On a box with 443/80 free: 443 + 80 redirect. Alternative: stop VMware's shared-VM service and use 443. |
| D12 | HSTS | HTTPS mode only, 30 days, no includeSubDomains or preload. |
| D13 | Cookie | `__Host-CampusGuard.Auth`, Secure always, HttpOnly, SameSite Lax in HTTPS mode. Everyone signs in once. |
| D14 | Pilot certificate | Self-signed leaf, CA=false, non-exportable RSA 2048, 2 years, SAN = host name + IP, public `.cer` into clients' Trusted Root. No local CA: a CA key on the server could impersonate any site to those clients. |
| D15 | Name operators use | A DNS name from KUST IT if possible; otherwise a DHCP reservation and the IP in the SAN. Today the box is on Wi-Fi with a DHCP address. |
| D16 | Firewall and network profile | Switch the campus network on this PC from Public to Private in the window. Rule: Domain+Private, service-scoped, RemoteAddress = the control-room PCs (else LocalSubnet). |
| D17 | `/eventHub` | Publisher-only hub with endpoint key auth (401 on anonymous negotiate) and an in-process, scope-filtered feed for circuits. Not a SignalR subscriber hub with groups. |
| D18 | Capabilities | Computed at publish by git ancestry and written to `RELEASE.json`; missing = none. |
| D19 | `MinDetectionScore` | 0.8 in code, the Worker appsettings, the production `worker.json` and the live `worker.json`; detector and gate both use it; out of [0.5, 0.99]: warning, then 0.8; guard test. |
| D20 | Per-camera caps | `...ById`, Id wins, name keys still work with a deprecation warning. |
| D21 | Flaky test | No deflake (different pattern). Optional test-only bounds 5 s to 30 s. |
| D22 | Commit order | Section 4. |

## 4. Commit plan (each 0/0 and full suite green; stop after each)

| # | Commit | Main files | Tests | Scratch | Risk | Runbook adds |
|---|---|---|---|---|---|---|
| 1 | `ops(OPS-2a)` release capabilities + retention rollback guard | `Common.ps1`, `Publish-Release.ps1`, `Start-CampusGuard.ps1`, `DEPLOYMENT.md`, new `DeployScriptTests.cs` | guard matrix, ancestry | `-WhatIf` on a `%TEMP%` runtime | low | republish to get capabilities; what the refusal means |
| 2 | `ops(OPS-2b)` Windows services | Web csproj + `Program.cs`, Worker `Program.cs`, Infrastructure `RuntimeConfigFile` / `ProtectedSecretFile`, `EventHub.cs` / `LiveEventBroadcaster.cs` key files, `/healthz`, `Install-` / `Uninstall-Services.ps1`, Start/Stop service mode, `New-KeyRing.ps1`, `DEPLOYMENT.md`, verify SKILL | 2.1 | scratch services: install, kill/restart, boot config, uninstall | medium-high (ACL or identity mistakes stop the pilot); mitigated by `-WhatIf`, scratch, console fallback | install, ACLs, hub key, first start, reboot check |
| 3 | `ops(OPS-2c)` health alerts + banner | Core health policy, `DeviceHealth.LastFrameUtc` (3 DBs), `CameraWorker` outage clock, Worker dashboard check, notifications to Infrastructure, Web `HealthWatchService`, `HealthBanner.razor`, `MainLayout`, Event Log writer, rule seeds | 2.2 | 2.2 | medium (mixed-EOL `CameraWorker.cs`, notification move) | thresholds on `/alerts`, SMTP password file, Event Log IDs |
| 4 | `ops(OPS-2d)` `/eventHub` publisher-only + scoped feed | `EventHub.cs`, auth handler, `LiveEventFeed`, `CameraMatches.razor`, `EntryExit.razor`, `Program.cs`, SKILL | 2.4 | before/after negotiate, publisher send | medium (live push on two pages) | none (internal) |
| 5 | `ops(OPS-2e)` HTTPS on the LAN | `Program.cs` + HTTPS setup, `appsettings`, `web.json` / `worker.json`, Start rules, certificate and firewall scripts, `DEPLOYMENT.md` | 2.3 | scratch certificate, then removed | high (can lock operators out); mitigated: off by default, loopback always up, localhost mode unchanged | certificate, client trust, firewall, profile, URL |
| 6 | `perf(OPS-2f)` per-camera caps by Id | `RecognitionSettings`, `FaceDetectionSizePolicy`, `CameraWorker`, `DEPLOYMENT.md` | 2.6 | none | low | optional `...ById` entry |
| 7 | `perf(OPS-2g)` `MinDetectionScore` drives the detector | `OpenCvFaceDetector`, Infrastructure DI, `RecognitionSettings`, Worker appsettings, `worker.json`, `DEPLOYMENT.md` | 2.6 + guard | none | low (identical by design) | set 0.8 in the live `worker.json` |
| (8) | `test(OPS-2)` widen bounds, only if D21 approved | `CameraFrameOrderingTests.cs` | - | - | none | - |

Order rationale: the guard (1) protects at once. Services (2) and health (3) fix the silent death. `/eventHub` (4) must precede HTTPS (5) because the circuits' self-connections would break under TLS. The detection items come last, as the brief asks.

## 5. Deployment window outline (finalised in Phase B)

Prerequisite: the SEC-1 window (key ring, credential migration) is done, or is done first in the same window.

1. Stop the console apps.
2. `Backup-LiveData.ps1 -Label pre-OPS2`.
3. Publish the OPS-2 release and write `current.txt`.
4. Copy the configs: `MinDetectionScore` 0.8, the loopback `EventHubUrl`, the `Https` block.
5. Switch the campus network profile to Private.
6. Set a power plan that never sleeps on AC.
7. `Install-Services.ps1`: services, ACLs, Event Log source; services not started.
8. Certificate: `New-CampusGuardCertificate.ps1`, or a customer certificate plus `Set-CampusGuardCertificate.ps1`. Put the thumbprint and host name into `web.json`.
9. `Set-CampusGuardFirewall.ps1`.
10. `Start-CampusGuard.ps1` (service mode). Checks:
    * `/healthz` answers.
    * The Web log has the HTTPS endpoint line and "hub key file created".
    * The Worker logs `Connected to EventHub`.
    * No banner.
    * `/system-health` is green.
11. Client PCs: import the `.cer`, open `https://<host>:5194/`, sign in once.
12. Reboot the box: both services return by themselves.
13. Later, by owner decision: remove `production.hubkey.dpapi` once no console rollback to a pre-OPS-2 release is needed.
