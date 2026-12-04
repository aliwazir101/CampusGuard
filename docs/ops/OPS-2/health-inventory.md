# OPS-2 health and alerting inventory (master 40423fd)

Read-only sweep for OPS-2 Phase A. Line numbers are at 40423fd. Entries marked (checked) were re-read for the report; the others come from the sweep.

## Heartbeats (`DeviceHealth`)

* One row per `DeviceId`, overwritten on every write (`ON CONFLICT(DeviceId) DO UPDATE`). There is no history.
  * Schema: `SqliteFaceDatabase.cs:171-181`. Upsert: `:2254-2284`. Read: `:2223`.
  * Postgres equivalents: `PostgreSqlFaceDatabase.cs:218`, `:2106`, `:2139`.
  * Entity: `Entities.cs:246` (`IsOnline, Fps, Resolution, ReconnectCount, EmptyReads, Details, LastSeenUtc`).
  * Interface: `IFaceDatabase.cs:128-129` (`GetDeviceHealths`, `SaveDeviceHealth`).
* Reserved IDs (`SystemHealthPolicy.cs:10-16`): `__service:web__`, `__service:vision-worker__`, `__service:event-hub__`, `__recognition:gallery__`. Per-camera recognition rows: `__recognition:camera:{Id}__`.
* Worker heartbeat every 15 s (`ServiceHealthHeartbeatService.cs:17`).
  * Writes the Worker row and the EventHub row (`IsOnline` = broadcaster connected).
  * Writes offline on a graceful stop (`:49`). A crash writes nothing, so the row just goes stale.
* Web heartbeat every 15 s (`WebHealthHeartbeatService.cs:15`, registered `Web/Program.cs:118`, checked).
* Recognition health rows are written at most every 15 s (`CameraWorker.cs:114`, `:3302-3339`).
* Staleness thresholds exist but are display-only:
  * Service 45/120 s, camera 90/180 s (`SystemHealthPolicy.cs:47-50`, checked).
  * Evaluated only when `SystemHealth.razor` (10 s poll), `Home.razor` (10 s) or the header pill (`MainLayout.razor:346-355`, 30 s timer, unscoped) renders.
  * Nothing turns staleness into an alert or an email.

## Camera health

* Per-camera loop: `CameraWorker.cs:1101-1324`. `SaveHealth` upserts `DeviceId = camera name` (`:3411-3439`).

| Status | Online | Where |
|---|---|---|
| "Capture stalled" | no | `:1134` (checked) |
| "Connected" | yes | `:1171` |
| "Connection failed" / "Credential unreadable" | no | `:1197` (checked) |
| "Frame stream stopped" | no | `:1252` (checked) |
| "Streaming" | yes, every ~30 s with FPS | `:1286-1300` |

* Camera-offline alert: `:1206-1223` (checked).
  * After `CameraOfflineThresholdMinutes` the Worker calls `SaveOperationalAlert(..., "High")` and `Notify(CameraOffline)`.
  * Threshold = `AlertRules.ThresholdMinutes`, else `AlertSettings:CameraOfflineMinutes`, default 5 (`AlertNotificationService.cs:135-139`, checked).
* Gaps:
  * Only the connect-failure path starts the clock.
  * Any successful connect clears it (`:1183`, checked), so a camera that connects but delivers no frames never alerts.
  * The clock is in memory, so a Worker restart resets it.
  * There is no restored alert.
  * Nothing evaluates cameras while the Worker is dead.
* Camera health is never sent over SignalR. Pages poll `DeviceHealth`: `SystemHealth.razor:365-386`, `Home.razor:443-482`, `Cameras.razor:3685-3701` / `:5816-5832`, `CameraMatches.razor:1708-1714`, `GetEntryExitStats.cs:100-109`.

## Alerts Center

* `Alert` (`Entities.cs:364-376`): `Id, TimestampUtc, AlertSource, Message, AlertLevel, IsAcknowledged, AccessLogId, PlateEventId`.
  * There is no type column; the UI infers the type from text (`Alerts.razor:1568-1604`, camera health `:1633`).
* `AlertRules`:
  * Keys `BlacklistFace`, `BlacklistPlate`, `CameraOffline`, `SpoofAttempt` (`AlertNotificationService.cs:20-23`).
  * Seeded by the Worker (`:494-509`). `ThresholdMinutes` applies only to `CameraOffline`.
  * The Web edits rules; it never creates them (`AlertsQueries.cs:198-199`).
* Producers call `IFaceDatabase.SaveAlert` directly:
  * Worker: `CameraWorker.cs:3387`, `:3341`.
  * Core: `RecordAccessEvent.cs`, `RecordCredentialScan.cs`, `EnrollPersonWithPhotos.cs`.
  * Gallery: `OpenCvFaceGallery.cs:577/646`.
* Delivery to the dashboard is polling only: `Alerts.razor` every 10 s (`:1159`), Home every 10 s. The header "Recent Alerts" drawer (`MainLayout.razor:511-556`) is built from access/plate events, not from `Alerts`.
* Scope: an alert without an access log or observation group is Main Control Room only (`ScopeRules.cs:100-109`, checked). Health alerts are therefore invisible to Operators and Viewers.

## Email and notifications

* `AlertSettings` (`VisionWorker/Notifications/AlertSettings.cs`):
  * `Email{Enabled, SmtpHost, SmtpPort 587, UseSsl, Username, Password, From}`, `DefaultRecipients`, `DefaultCooldownMinutes 10`, `CameraOfflineMinutes 5`.
  * Retry and lease knobs.
* Channel: SMTP `EmailNotificationChannel.cs:13-84`. Dispatcher: `AlertNotificationService.Notify` (`:61-133`), with cooldown and a DB-deduplicated outbox (`EnqueueNotification`, `IdempotencyKey`).
* Outbox: `NotificationLog` (lease and attempts) and `NotificationDeliveryAttempts`. Retry: `AlertRetryService` (20 s delay, `RetrySweepSeconds`).
* **Worker only.** The Web has no SMTP and binds no `AlertSettings`. `deploy/config/production/web.json` `AlertSettings.Email.Enabled=false` is read by nothing.
* Shipped: Worker `appsettings.json:49-62` `Email.Enabled=false`; production `worker.json` `Email.Enabled=false`.
* No other notifier exists: no webhook, SMS, Event Log or toast. `ToastService` is per-circuit UI feedback only.

## Layout hosts

* `MainLayout.razor` is interactive server (`App.razor:30`).
  * Header pill `shell-system-status` (`:123-126`), fed by `MonitoringStatusPolicy.Read`, 30 s timer.
  * Banner insertion point: between `</header>` and `workspace-wrapper` (`:205-207`, checked).
* `ReconnectModal.razor` (stock circuit-lost dialog) is the only client-side "Web unreachable" signal.

## Deploy scripts

* Startup only: `Start-CampusGuard.ps1:139-150` polls `/login` for 200. For the Worker it checks `HasExited` after 10 s (`:158-160`).
* No watchdog, scheduled task, health endpoint or restart-on-failure.
