# CampusGuard audit-trail inventory (SEC-1, read-only, branch sec/sec-1, 2026-12-04)

Paths are relative to `D:\My Projects\KUST Projects\FaceRecognitionSystem`.
Nothing was built, run or changed. No secrets were read or printed.

## 1. Storage

### 1.1 Entity, interface, query, page

| Item | Location | Notes |
|---|---|---|
| Entity `AuditEntry` | `CampusGuard.Core/Domain/Entities/Entities.cs:594-602` | Id, TimestampUtc (default `DateTime.UtcNow`), Username, Action, Target, Details. Doc comment: recognition events are NOT audited here (AccessLogs/PlateEvents). |
| Write | `CampusGuard.Core/Domain/Persistence/IFaceDatabase.cs:258` `int SaveAuditEntry(AuditEntry)` | Return value is ignored by every caller. |
| Read | `IFaceDatabase.cs:259` `IEnumerable<AuditEntry> GetRecentAuditEntries(int limit)` | Newest first by Id. No date range, no paging, no filter. |
| Update/Delete | none | No interface method, no `UPDATE`/`DELETE ... AuditLogs` SQL anywhere in the repo. |
| Central audit service | none | No `IAuditService`; each handler/page builds `new AuditEntry` itself. Local helpers: `UnknownReviewHelper.Audit` (`Core/Application/Unknowns/Commands/ReviewUnknown.cs:26`), `WriteAudit` (`Core/Application/Visitors/Commands/UpdateVisitorStatus.cs:409`), `RecordScreeningEvent` (`Core/Application/Persons/Commands/EnrollPersonWithPhotos.cs:375`, try/catch best-effort). |
| Query | `CampusGuard.Core/Application/Audit/Queries/GetAuditEntries.cs:20-45` `GetAuditEntriesQuery(int Count = 200)` | Unscoped by design; converts to local time. |
| UI | `CampusGuard.Web/Components/Pages/Audit.razor` (`/audit`, `[Authorize(Roles = "Admin")]` line 4) | Loads only the newest 200 rows (line 65); only filter is Action type (lines 69-72). Older rows are invisible in the UI; no export. Blazor encodes Details (no XSS). |
| Functional reader (non-UI) | `CampusGuard.Infrastructure/AI/OpenCvFaceGallery.cs:474-511` `LoadApprovedEnrollmentOverrideKeys` | Reads `GetRecentAuditEntries(int.MaxValue)` (whole table) and treats `EnrollmentScreeningOverrideFile` rows (Target `PersonId N`, Details `sourceKey=..;sha256=..`) as the approval store for admin screening overrides. **The audit table is load-bearing**: any future audit retention/pruning must keep these rows, or override-approved photos stop loading. Also a full-table scan at every gallery load. |

### 1.2 Schema per implementation (three-way comparison)

| Column | SQLite `SqliteFaceDatabase.cs:441-448` | Postgres `PostgreSqlFaceDatabase.cs:453-460` | Mock `MockFaceDatabase.cs:39` (List) |
|---|---|---|---|
| Id | `INTEGER PRIMARY KEY AUTOINCREMENT` | `SERIAL PRIMARY KEY` | `max(Id)+1` (line 1854) |
| TimestampUtc | `TEXT NOT NULL` (no default; written as `ToString("o")`, read with `DateTime.Parse`) | `TIMESTAMPTZ NOT NULL DEFAULT CURRENT_TIMESTAMP` | as given |
| Username | `TEXT NOT NULL` (unbounded) | `VARCHAR(100) NOT NULL` | unbounded |
| Action | `TEXT NOT NULL` | `VARCHAR(50) NOT NULL` | unbounded |
| Target | `TEXT NOT NULL DEFAULT ''` | `VARCHAR(255) NOT NULL DEFAULT ''` | unbounded |
| Details | `TEXT NOT NULL DEFAULT ''` | `VARCHAR(1000) NOT NULL DEFAULT ''` | unbounded |
| Write method | `SaveAuditEntry` 4637-4656, `lock (_sync)`, parameterized, returns -1 if no connection | 4682-4703, `lock (_sync)`, parameterized, `RETURNING Id`, returns -1 if unavailable | 1852-1857, **no lock** (Mock uses no locks anywhere) |
| Read method | `GetRecentAuditEntries` 4658-4686 (`ORDER BY Id DESC LIMIT $limit`) | 4705-4735 (same) | 1859-1860 |

Schema mismatch: Postgres has length limits; SQLite/Mock do not. Postgres raises an error on overflow (no silent truncation), so with `UsePostgres=true` an over-long value would throw AFTER the mutation was already committed. Longest action name today is 37 chars (`EnrollmentScreeningUnavailableBlocked`), so Action fits. At risk: Username on `/login-endpoint` (attacker-typed, unbounded, `Program.cs:403`) > 100; Target with long camera names (wizard builds `Name [Group: .. | Bldg: .. | Floor: .. | Dept: ..]`, `Cameras.razor:5475`) > 255 (UNSURE whether names get that long); Details with free text (unknown review `note=` unbounded, `ReviewUnknown.cs:60,87`; plate watch `notes=`, `ManagePlateWatch.cs:60`; visitor decision notes; screening summaries containing user file names) > 1000. Harmless today (`UsePostgres` false).

### 1.3 Integrity properties

| Property | Status |
|---|---|
| Append-only in code | Yes: no update/delete method or SQL. |
| Append-only enforced in DB | No: no trigger/permission; anyone with write access to `facerec.db` can edit or delete rows. No hash chain or other tamper evidence. |
| Retention / pruning of audit rows | None. Table grows without bound (`RetentionService` touches files only; `RetentionSettings.cs:3-10` says DB rows are deliberately not touched). |
| Atomic with the audited mutation | No: every audit write is a separate statement after the mutation; no caller checks the return value (-1 when DB unavailable). If the audit write throws, the mutation stays committed and the UI shows an error. |
| Audited-but-no-op | `DeleteCamera.cs:21-28`, `DeleteUserCommandHandler` (`UserCommandsAndQueries.cs:97-105`), `DeleteRestrictedArea` (`RestrictedAreaFeature.cs:139-148`) write a "deleted" row even when the id did not exist; `SaveUserCommandHandler` (`UserCommandsAndQueries.cs:70-78`) audits even if `SaveUser` returned -1. |
| Actor fields | Username string only. No user Id, role, client IP, session/circuit id. Before/after values are not recorded (after-state only). |
| Fallback actor | A null/blank `PerformedBy` becomes `"system"` (most handlers) or `"unknown"` (`SaveRegisteredVehicle.cs:114-116, 220-222`), so a caller that forgets to pass the actor is indistinguishable from a real system action. |

## 2. Every audit write call site

Actor column: `PerformedBy`/`CreatedBy` = username from `CurrentUserScopeService` (`_ctx.Username`) or `AuthenticationStateProvider` in the page; `system` = background/pipeline. No call site records IP or user id.

### 2.1 Web (login, password)

| File:line | Action | Actor | Target / Details | Secret/biometric flag |
|---|---|---|---|---|
| `CampusGuard.Web/Program.cs:418` | `LoginBlocked` | username **as typed** (untrusted form field) | Details `account throttled` | **YES (possible)**: if a user types their password into the username box, it is stored in clear text (also logged via `logger.LogWarning` at 415). |
| `Program.cs:435` | `LoginFailed` | username as typed | `unknown username` | **YES (possible)**, same as above - this is exactly the row a password-in-username mistake produces. |
| `Program.cs:451` | `LoginFailed` | username | `account inactive` | no |
| `Program.cs:460` | `LoginFailed` | username | `wrong password` | no |
| `Program.cs:469` | `LoginSucceeded` | username | - | no |
| `CampusGuard.Web/Components/Pages/ChangePassword.razor:303` | `PasswordChanged` | username from `AuthStateProvider` (line 276) | Target = same username | no (hash not logged) |

### 2.2 Users / scope

| File:line | Action | Actor | Target / Details | Flag |
|---|---|---|---|---|
| `Core/Application/Users/UserCommandsAndQueries.cs:72` | `UserCreated` / `UserUpdated` | `PerformedBy` (`Users.razor:709,720` pass `_ctx?.Username`) | Target username; Details `role=, active=` (after-state only; no MustChangePassword/DisplayName, no before-value) | no (PasswordHash not logged) |
| `UserCommandsAndQueries.cs:100` | `UserDeleted` | `PerformedBy` | Target username | no; **handler has no caller** in Web/Worker/Tests |
| `Core/Application/Users/UserScopeQueriesAndCommands.cs:84` | `ScopeChanged` | `PerformedBy` (`Users.razor:617-619`) | Details only counts: `N camera(s), M person(s)` - not which cameras/persons, no before/after | no |

### 2.3 Cameras / restricted areas / access profiles / credentials

| File:line | Action | Actor | Target / Details | Flag |
|---|---|---|---|---|
| `Core/Application/Cameras/Commands/SaveCamera.cs:81` | `CameraCreated` / `CameraUpdated` (also covers enable/disable toggle, `Cameras.razor:5515`) | `PerformedBy` (`Cameras.razor:5489,5516`) | Target camera name; Details `purpose=, direction=, enabled=` | no - `Source` (RTSP URL/credentials) is NOT logged. But a Source change is not distinguishable either. |
| `Core/Application/Cameras/Commands/DeleteCamera.cs:23` | `CameraDeleted` | `PerformedBy` (`Cameras.razor:5538`) | Target name or `camera #id` | no |
| `Core/Application/RestrictedAreas/RestrictedAreaFeature.cs:118` | `RestrictedAreaCreated` / `RestrictedAreaUpdated` | `PerformedBy` (`RestrictedAreas.razor:942`) | Details counts of members/cameras, enabled. Camera role rewrites at lines 108/114 are only reflected as a count. | no |
| `RestrictedAreaFeature.cs:142` | `RestrictedAreaDeleted` | `PerformedBy` (`RestrictedAreas.razor:962`) | static text | no |
| `Core/Application/AccessProfiles/AccessProfileFeature.cs:554` | `AccessProfileActivationBlocked` | `PerformedBy` (`AccessProfiles.razor` `_actor` from `AuthStateProvider`, line 1127) | coverage counts | no |
| `AccessProfileFeature.cs:576` | `AccessProfileDefaultDenyActivated` | same | coverage counts (~500 chars) | no |
| `AccessProfileFeature.cs:585` | `AccessProfileCreated` / `AccessProfileUpdated` | same | subject, counts, enabled, wildcard ack | no |
| `AccessProfileFeature.cs:617` | `AccessProfileDeleted` | same (`AccessProfiles.razor:1695`) | static text | no |
| `Core/Application/Credentials/Commands/SaveCredential.cs:64` | `CredentialCreated` / `CredentialUpdated` | `PerformedBy` (`Credentials.razor:2693,2731`) | **Target = raw `CredentialId`** (the value the card reader transmits); Details type/person/status/validTo | **POSSIBLE SECRET**: for `QrCode` credentials the id is a bearer value; for RFID it is the clonable card UID. UNSURE whether the owner treats it as secret. |
| `Credentials/Commands/DeleteCredential.cs:26` | `CredentialDeleted` | `PerformedBy` (`Credentials.razor:2774`) | Target = raw `CredentialId` | same as above |

### 2.4 Persons / enrollment / unknowns

| File:line | Action | Actor | Target / Details | Flag |
|---|---|---|---|---|
| `Core/Application/Persons/Commands/EnrollPersonWithPhotos.cs:163,178,201,231,240,249,258` via `RecordScreeningEvent` (:385) | `EnrollmentScreeningUnavailableBlocked`, `EnrollmentScreeningSkipped`, `EnrollmentPhotoValidationBlocked`, `EnrollmentScreeningWarned`, `EnrollmentScreeningBlocked` (also non-admin override attempt), `EnrollmentScreeningOverridden` | `CreatedByUsername` (`Persons.razor:3306` `_ctx.Username`) | Target `'name' (registration X)`; Details include uploaded file name, matched person name/Id/category and face **similarity score** | Biometric-derived: face-match similarity between persons (PII, not a secret). |
| `EnrollPersonWithPhotos.cs:349` | `EnrollmentScreeningOverrideFile` | same | Details `sourceKey=..;sha256=..;approvedBy=..` | SHA-256 of a face photo (a stable fingerprint of a biometric file, not the image). Row is functionally read by the gallery (see 1.1). |
| `EnrollPersonWithPhotos.cs:361` | `PersonEnrolled` / `PhotosAdded` | same | Target `PersonId N: name`; Details registration, category, photo count | PII only |
| `Core/Application/Persons/Commands/EnrollPerson.cs:113` | `PersonEnrolled` / `PhotosAdded` | `CreatedByUsername` | from unknown snapshot | PII only; **handler has no caller** in Web/Worker (tests only) |
| `Core/Application/Unknowns/Commands/ReviewUnknown.cs:59,86,112,138,164` (helper :29) | `UnknownDismissed`, `UnknownFlagged`, `UnknownUnflagged`, `UnknownReopened`, `UnknownEnrolled` | `PerformedBy` (`Unknowns.razor:2555-2585`, `Persons.razor:3328`) | Target `unknown#id`; Details camera, snapshot file name, free-text note, personId | Snapshot file name references a face image (pointer, not biometric data). |

### 2.5 Vehicles / plate watchlist

| File:line | Action | Actor | Target / Details | Flag |
|---|---|---|---|---|
| `Core/Application/Vehicles/Commands/ManagePlateWatch.cs:56` | `PlateWatchAdded` | `PerformedBy` (`Vehicles.razor:3830`) | plate, category, notes | no |
| `ManagePlateWatch.cs:88` | `PlateWatchRemoved` | `PerformedBy` (`Vehicles.razor:3882`) | plate, category | no |
| `CampusGuard.VisionWorker/Plates/PlateWatchlistService.cs:203` | `PlateWatchImported` | `system` | `count=, from=<local file path>` | path disclosure only |
| `Core/Application/Vehicles/Commands/SaveRegisteredVehicle.cs:158` | `RegisteredVehicleCreated` / `RegisteredVehicleUpdated` | `Username` (`Vehicles.razor:3731`), fallback `unknown` | plateKey, ownership, status, security, ownerPersonId | no |
| `SaveRegisteredVehicle.cs:235` | `RegisteredVehicleStatusChanged` | `Username` (`Vehicles.razor:3783`), fallback `unknown` | plateKey, from, to (has before-value) | no |

### 2.6 Visitors

| File:line | Action | Actor | Target / Details | Flag |
|---|---|---|---|---|
| `Core/Application/Visitors/Commands/RegisterVisitor.cs:126` | `VisitorRequestCreated` / `VisitorApprovedAndCheckedIn` | `PerformedBy` (`Visitors.razor:1248`) | Target PassId; visitor name, host, gate, statuses | PII (name). CNIC and PassCode are NOT logged. |
| `UpdateVisitorStatus.cs:61` (helper :409) | `VisitorApproved` | `PerformedBy` (`Visitors.razor:1270`) | validity window | no |
| `UpdateVisitorStatus.cs:86` | `VisitorRejected` | `PerformedBy` | decision note | no |
| `UpdateVisitorStatus.cs:110` | `VisitorPassRevoked` | `PerformedBy` | decision note | no |
| `UpdateVisitorStatus.cs:142` | `VisitorCheckedIn` | `PerformedBy` | gate, passType | no |
| `UpdateVisitorStatus.cs:169` | `VisitorCheckedOut` | `PerformedBy` | passStatus | no |
| `UpdateVisitorStatus.cs:351` | `VisitorPassAccessGranted` / `VisitorPassAccessDoorFailed` | scan operator (`Visitors.razor:1316`) or `system` | visitorId, accessEventId, gate, door state | no |
| `UpdateVisitorStatus.cs:379` | `VisitorPassScanDenied` | same | **Target = PassId, or when no visitor matched the LAST 6 CHARS of the scanned code (the WHOLE code if length <= 6)** (line 383) | **PARTIAL BEARER VALUE**: low risk (unmatched code), but a short code is stored whole. |
| `Core/Application/Visitors/VisitorGateBridge.cs:147` | `VisitorDoorOpened` / `VisitorDoorOpenFailed` | `system` | visitorId, accessEventId, gate, controller id | no |
| `CampusGuard.Web/Services/VisitorPassExpiryService.cs:49` | `VisitorPassExpired` | `system` | visitorId, status, validUntil | no |

### 2.7 Incidents / evidence

| File:line | Action | Actor | Target / Details | Flag |
|---|---|---|---|---|
| `Core/Application/Incidents/IncidentFeature.cs:323` | `IncidentCreated` | `CreatedBy` (`Incidents.razor:1048`) | IncidentNumber; severity, category, status, assignedTo | no |
| `IncidentFeature.cs:615` | `IncidentUpdated` | `PerformedBy` (`Incidents.razor:993,1131,1215`) | status, severity, assignedTo, cameraId (after-state) | no |
| `IncidentFeature.cs:668` | `IncidentNoteAdded` | `PerformedBy` (`Incidents.razor:1238`) | `noteId=` only (note text in IncidentNotes) | no |
| `Core/Application/Incidents/IncidentEvidenceFeature.cs:248` | `IncidentEvidenceHeld` | `PerformedBy` (`Incidents.razor:1063,1261`) | count, reason (<= 500 chars, line 170) | no |
| `IncidentEvidenceFeature.cs:342` | `IncidentEvidenceReleased` | `PerformedBy` (`Incidents.razor:1305`) | evidenceId, reason | no |

### 2.8 Access pipeline (system, worker/Core)

All in `Core/Application/AccessLogs/Commands/RecordAccessEvent.cs`, actor `system`:

| Line | Action | Details | Flag |
|---|---|---|---|
| 371 | `AccessCorrelationRetryFailedClosed` | event id | no |
| 429 | `AccessConfigurationFailedClosed` | message with camera id (name) | no |
| 442 | `AccessProfileDenied` | Target camera; eventId, personId, reason | no |
| 465 | `AccessCorrelationFailedClosed` | event id, camera | no |
| 763 | `DoorCommandInactivePersonBlocked` | event id | no |
| 782 | `DoorCommandAccessProfileBlocked` | eventId, personId, reason | no |
| 846 | `DoorCommandDuplicateBlocked` | event id | no |
| 864 | `DoorOpened` / `DoorOpenFailed` | controller id, event id | no |
| 881 | `DoorOpenFailed` | exception type name only | no |
| 989 | `RestrictedAreaEnforcementDegraded` | message | no |

Secrets never seen in any audit call: hub key, camera `Source`/RTSP URL, user password or hash, connection strings, LOGIN.txt.

## 3. Mutations and their audit status

| Mutation | Mutation file:line | Status |
|---|---|---|
| Camera create / edit | `Core/Application/Cameras/Commands/SaveCamera.cs:57` (UI `Cameras.razor:5486`) | AUDITED `CameraCreated`/`CameraUpdated` (after-state, no Source-changed flag). CLAUDE.md SEC-1 note "no audit for camera edits" is stale: present since 8ecac62 (2026-07-15). |
| Camera enable/disable | `Cameras.razor:5515` -> `SaveCamera.cs:57` | AUDITED as `CameraUpdated` (`enabled=` in Details) |
| Camera delete | `DeleteCamera.cs:21` (UI `Cameras.razor:5538`) | AUDITED `CameraDeleted` |
| Camera role/area rewrite by restricted-area save | `RestrictedAreaFeature.cs:108,114` | PARTIAL: only a camera count inside `RestrictedAreaUpdated` |
| Camera seed from appsettings (worker) | `VisionWorker/HostedServices/CameraWorker.cs:958` | NOT AUDITED (system seed) |
| Alert-rule edit / enable-disable | `Core/Application/Alerts/AlertsQueries.cs:176` (UI `Alerts.razor:1207` toggle, `:1258` edit; recipients, cooldown, threshold) | **NOT AUDITED**; command has no actor field |
| Alert-rule create/delete | dashboard refuses create (`AlertsQueries.cs:167-168`); no delete method; worker seeds at `VisionWorker/Notifications/AlertNotificationService.cs:513,539` | NOT AUDITED (seed only) |
| Alert acknowledge | `AlertsQueries.cs:101` (UI `Alerts.razor:1175`) | **NOT AUDITED**; no actor stored anywhere |
| User create | `UserCommandsAndQueries.cs:70` (UI `Users.razor:709`) | AUDITED `UserCreated` |
| User edit / role change / MustChangePassword | same (UI `Users.razor:709`) | AUDITED `UserUpdated` (only `role=`,`active=` after-state; MustChangePassword/DisplayName changes invisible) |
| User activate/deactivate | `Users.razor:714-720` -> `UserCommandsAndQueries.cs:70` | AUDITED `UserUpdated` (`active=`) |
| User delete | `UserCommandsAndQueries.cs:98` | AUDITED `UserDeleted`, but no UI/caller exists |
| Admin password reset | no code path (edit keeps the hash, `Users.razor:700-706`) | n/a |
| Self password change | `ChangePassword.razor:302` | AUDITED `PasswordChanged` |
| Self password change - wrong current password | `ChangePassword.razor:292-296` | **NOT AUDITED** (and not throttled) |
| Default admin seed | `CampusGuard.Web/Program.cs:145` | NOT AUDITED |
| Logout | `Program.cs:499-506` | NOT AUDITED (ILogger only) |
| Per-IP login rate-limit rejection | `Program.cs:73-78` | NOT AUDITED |
| User scope (UserCameras/UserPersons) | `UserScopeQueriesAndCommands.cs:80-81` (UI `Users.razor:617`) | AUDITED `ScopeChanged` (counts only) |
| Implicit Operator scope grant on enrollment | `EnrollPersonWithPhotos.cs:317`, `EnrollPerson.cs:99` (`AddUserPerson`) | NOT AUDITED separately (only implied by `PersonEnrolled`) |
| Retention setting changes | worker `Retention` config, read at startup (`VisionWorker/Configuration/RetentionSettings.cs`); no runtime UI | n/a in app (config files; outside app audit) |
| Evidence hold create | `IncidentEvidenceFeature.cs:233` | AUDITED `IncidentEvidenceHeld` |
| Evidence hold release | `IncidentEvidenceFeature.cs:329` | AUDITED `IncidentEvidenceReleased` |
| Evidence hold refresh (Pending->Held, sets SHA-256) | `IncidentEvidenceFeature.cs:291` (UI `Incidents.razor:1278`) | NOT AUDITED |
| Evidence deletion by retention sweep | `VisionWorker/Retention/RetentionService.cs:175` (`info.Delete()`) | **NOT AUDITED** (file log counts only, line 122) |
| Incident create | `IncidentFeature.cs:298` | AUDITED `IncidentCreated` |
| Incident re-link from alert to existing incident | `IncidentFeature.cs:276` | NOT AUDITED |
| Incident update/status/assign/camera | `IncidentFeature.cs:552` | AUDITED `IncidentUpdated` |
| Incident note | `IncidentFeature.cs:653` | AUDITED `IncidentNoteAdded` |
| Incident link add | `IncidentFeature.cs:714` | NOT AUDITED (IncidentNote only) |
| Incident delete | only rollback inside create, `IncidentFeature.cs:319` | n/a |
| Person enroll / add photos (dashboard) | `EnrollPersonWithPhotos.cs:300` (UI `Persons.razor:3299`) | AUDITED `PersonEnrolled`/`PhotosAdded` + screening actions |
| Person edit / delete / category change in UI | no code path (`IFaceDatabase.DeletePerson`, line 38, has no caller) | n/a |
| Person auto-created from legacy Enroll folder (worker gallery) | `Infrastructure/AI/OpenCvFaceGallery.cs:766` | NOT AUDITED |
| VIP/Blacklist watchlist sync from Enroll folder suffix | `OpenCvFaceGallery.cs:904,908,918` | **NOT AUDITED** (moving a folder on disk blacklists/unblacklists a person silently) |
| Face embedding cache prune | `OpenCvFaceGallery.cs:864` | NOT AUDITED (cache; low) |
| `--enroll` capture person create | `VisionWorker/Enrollment/EnrollmentCapture.cs:276` | NOT AUDITED |
| Unknown review (dismiss/flag/unflag/reopen/enrolled) | `ReviewUnknown.cs:22` | AUDITED (`Unknown*`) |
| Plate watchlist add/remove | `ManagePlateWatch.cs:52,84` | AUDITED `PlateWatchAdded`/`PlateWatchRemoved` |
| Plate watchlist legacy JSON import | `PlateWatchlistService.cs:181` | AUDITED `PlateWatchImported` (CLAUDE.md "PlateWatchlist.json is hot-reloaded" is stale: list is DB-backed, JSON imported once) |
| Registered vehicle create/edit/status | `SaveRegisteredVehicle.cs:152,231` | AUDITED |
| Visitor register/approve/reject/revoke/check-in/check-out/scan/expiry | `RegisterVisitor.cs:120`, `UpdateVisitorStatus.cs:404`, `VisitorPassExpiryService.cs:46` | AUDITED |
| Visitor door controller exception | `VisitorGateBridge.cs:158-167` | NOT AUDITED at the bridge (only CompleteDoorCommand error + ILogger); first-scan path is covered upstream by `VisitorPassAccessDoorFailed` (`UpdateVisitorStatus.cs:354`), replay path (`:224`) is not |
| Credential create/edit/revoke/delete | `SaveCredential.cs:47`, `DeleteCredential.cs:24` | AUDITED |
| Access profile create/edit/delete | `AccessProfileFeature.cs:569,614` | AUDITED |
| Restricted area create/edit/delete/members | `RestrictedAreaFeature.cs:78,89,140` | AUDITED (counts only) |
| Simulated RFID scan (admin test tool) | `EntryExit.razor:1294` -> `Hardware/Commands/SimulateRfidScan.cs:28` | NOT AUDITED; no actor passed (writes a simulated AccessLog) |
| Manual door control | `Hardware/Commands/ControlDoor.cs` (Open refused; Close allowed) | NOT AUDITED; no caller outside tests |
| ANPR dataset review labels | `Web/Services/AnprDatasetReviewService.cs:800-823` | Own JSONL ledger with reviewer name; not in AuditLogs |
| ANPR dataset / range exports | `AnprDatasetReviewService.cs:835`, `AnprRangeBenchmarkService.cs:595` | NOT AUDITED |
| Settings page / runtime settings | none exists (fabricated Settings page deleted) | n/a |
| Reads of sensitive data (attendance CSV `Program.cs:296,339`, enrollment photo `:228`, clips `:273`, snapshot endpoints) | - | NOT AUDITED (reads; out of scope but noted) |

## 4. Actor identity at the un-audited points

| Mutation | Actor available? | Natural place for the audit call |
|---|---|---|
| Alert-rule edit | Page `Alerts.razor` injects neither `CurrentUserScopeService` nor `AuthenticationStateProvider` today; both are registered and usable. `SaveAlertRuleCommand` has no actor field. | Add `string? PerformedBy` to `SaveAlertRuleCommand`, audit in `SaveAlertRuleCommandHandler` (`AlertsQueries.cs:176`) with old vs new enabled/recipients/cooldown/threshold (handler can load the old rule). Recipients may hold email addresses/phone numbers: PII, decide whether to log them. |
| Alert acknowledge | Same page, same gap; no acknowledger column in Alerts either. | Handler (`AlertsQueries.cs:96-102`) with `PerformedBy`. |
| Incident link add / alert re-link / evidence refresh | `PerformedBy` already in the command (`IncidentFeature.cs:686`, `IncidentEvidenceFeature.cs:263`); re-link path has `request.CreatedBy`. | Handlers. |
| Change-password failure | `ChangePassword.razor:276` already has the username. | Page (the logic lives in the page). |
| Logout / rate-limit rejection | `httpContext.User.Identity.Name` (logout); only IP for rate-limit rejection. | `Program.cs` endpoints. |
| Simulated RFID scan | `EntryExit.razor` has `_ctx` (admin check at :1290). | Add actor to `SimulateRfidScanCommand`, audit in its handler. |
| Operator implicit scope grant | `creator` (User) in the handler. | `EnrollPersonWithPhotos.cs:317` handler. |
| Retention sweep deletions | No user (background `system`). | `RetentionService.RunSweep` (one summary row per sweep with counts per area). |
| Gallery person auto-create / watchlist sync / --enroll | No user (worker, filesystem-driven). | `OpenCvFaceGallery` sync methods as `system` rows with person id + old/new category. |
| Default admin seed | No user. | `Program.cs:145` as `system`. |

Where actor identity comes from:
- Blazor pages: `CurrentUserScopeService.GetAsync()` (`CampusGuard.Web/Services/CurrentUserScopeService.cs:38-55`) reads `AuthenticationStateProvider` -> cookie `ClaimsPrincipal` (`Identity.Name`, `ClaimTypes.Role`), cached once per circuit. `AccessProfiles.razor:1126-1127` and `ChangePassword.razor:275-276` read `AuthenticationStateProvider` directly.
- Claims are set once at login (`Program.cs:472-489`, 8 h persistent cookie). There is no revalidating auth-state provider or security stamp (no `Revalidat*`/`SecurityStamp` in Web), so a deactivated or demoted user keeps the old identity/role on open circuits and cookies until expiry; their actions are still audited under their name.
- Core handlers never resolve the user themselves: they trust the `PerformedBy` string the page passes (server-side Blazor state, so not client-forgeable), falling back to `system`/`unknown`.
