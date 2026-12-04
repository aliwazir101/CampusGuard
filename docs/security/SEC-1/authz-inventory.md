# CampusGuard authorization inventory (read-only analysis, branch sec/sec-1, 2026-12-04)

Paths are repo-relative to `D:\My Projects\KUST Projects\FaceRecognitionSystem`.
`W/` = `CampusGuard.Web/`, `P/` = `CampusGuard.Web/Components/Pages/`, `C/` = `CampusGuard.Core/Application/`.
Secrets/password values are never reproduced (`***`).

Verdict legend
- **OK**: role enforced server-side for the action; scope enforced or not applicable.
- **GAP-VIEWER**: a Viewer could trigger it (button hidden/disabled only, no server re-check).
- **GAP-SCOPE**: role is enforced, but the target record has a scope link (camera name / person id) that is never checked, so an Operator can act on another room's record.
- **GAP-GLOBAL**: role is enforced, but an Operator (Sub Control Room) mutates a campus-wide resource that has no scope dimension (global config / registry). Listed separately from GAP-SCOPE; arguably Admin-only.
- **GAP-ANON**: reachable without authentication.

Important Blazor Server nuance used below: a client can only fire event handlers that exist in the current server render tree. A button removed with `@if (...)` has no handler id and cannot be fired; a button rendered with `disabled=` still has one and CAN be fired by a crafted circuit message. Every mutation handler on a Viewer-reachable page re-checks `_ctx.CanManage`/`IsAdmin` itself, so this nuance did not create any GAP-VIEWER today.

Cross-cutting caveat (applies to EVERY "role enforced" cell): the role comes from the cookie claim captured at sign-in (`W/Program.cs:476`) and cached per circuit (`W/Services/CurrentUserScopeService.cs:40-54`); it is never re-validated against the DB. See section 7.

---

## 1. Auth wiring

| Fact | Location |
|---|---|
| `AddRazorComponents().AddInteractiveServerComponents()` | `W/Program.cs:36-37` |
| `AddCascadingAuthenticationState()` | `W/Program.cs:41` |
| Cookie scheme: LoginPath `/login`, AccessDeniedPath `/login`, `ExpireTimeSpan = 8h`, `SlidingExpiration = true`; no Cookie.SecurePolicy/SameSite/HttpOnly overrides (framework defaults: HttpOnly, SameSite=Lax, SecurePolicy=SameAsRequest); no `Events.OnValidatePrincipal` | `W/Program.cs:42-49` |
| `AddAuthorization()` with NO named policies and NO FallbackPolicy | `W/Program.cs:51` |
| Per-IP rate-limit policy "login" (fixed window, `LoginRequestsPerMinutePerIp`=10) | `W/Program.cs:58-79`, `W/Configuration/AuthSecuritySettings.cs:30` |
| Middleware order: `UseAntiforgery` (165) BEFORE `UseAuthentication` (167) / `UseAuthorization` (168); docs require Antiforgery after auth (impact low: no antiforgery-protected form posts are used except via Razor endpoints) | `W/Program.cs:165-171` |
| `MapRazorComponents<App>().AddInteractiveServerRenderMode().RequireAuthorization()` - every page endpoint requires an authenticated user unless `[AllowAnonymous]` (only `/login`). Whether the same convention also covers the `/_blazor` hub endpoints: UNSURE (believed yes in .NET 8+, as render-mode endpoints receive the builder's conventions) - runtime-verify | `W/Program.cs:510-512` |
| `Routes.razor` uses `AuthorizeRouteView`; NotAuthorized -> `RedirectToLogin` (forceLoad to /login) | `W/Components/Routes.razor:6-10`, `P/RedirectToLogin.razor:5-8` |
| `PasswordChangeRedirector` (claim-based soft redirect) inside Router `Found` | `W/Components/Routes.razor:11` |
| Whole Router is interactive: `<Routes @rendermode="InteractiveServer" />` (includes `/login`) | `W/Components/App.razor:30` |
| `_Imports.razor`: NO global `@attribute [Authorize]` | `W/Components/_Imports.razor:1-13` |
| No pipeline authorization behavior: only Logging/Performance/Exception behaviors registered | `CampusGuard.Core/DependencyInjection.cs:31-33`, `C/Common/Behaviors/Behaviors.cs` |
| Role predicates (shared by UI and handlers) | `C/Common/AccessControl.cs:19-28` |

Page-level attributes
| Attribute | Pages |
|---|---|
| `[AllowAnonymous]` | Login (`P/Login.razor:3`) |
| none (authenticated via endpoint convention only; ALL roles incl. Viewer) | Persons, Visitors, Vehicles, Unknowns, CameraMatches, Reports, Analytics, Attendance, ChangePassword, ComingSoon, NotFound, Error |
| `[Authorize]` (any role) | Credentials:15, EntryExit:24, Home:24, Incidents:4, SystemHealth:4 |
| `Roles="Admin,Operator,Viewer"` | SystemLogs:9 |
| `Roles="Admin,Operator"` | Alerts:4, AnprDataset:7, AnprReadiness:9 |
| `Roles="Admin"` | AccessProfiles:13, Audit:4, Cameras:4, RestrictedAreas:13, Users:4 |

---

## 2. Blazor mutation paths (user-triggered)

| file:line (handler) | action | mutates | page attr | handler check | scope check | verdict |
|---|---|---|---|---|---|---|
| `P/Persons.razor:3218` SubmitEnrollAsync -> `EnrollPersonWithPhotosCommand` (send :3298) with uploaded files | enroll new person / add photos to existing | Persons row, `UserPersons` (auto-assign to Operator), files under `Enroll\` (`C/Persons/Commands/EnrollPersonWithPhotos.cs:300-345`) | none | page `_ctx.CanManage` (:3220); handler: admin-only screening override uses DB role (`EnrollPersonWithPhotos.cs:238`) | handler checks existing person in creator's `UserPersons` ONLY when the creator's DB role is exactly "Operator" (`EnrollPersonWithPhotos.cs:286-292`); any other DB role (Viewer, unknown) or null username skips it (fail-open) | OK (see stale-role caveat) |
| `P/Persons.razor:3251-3268` (prepared by `?enroll=<file>` at :2440-2458) | enroll using an on-disk unknown/match snapshot named in the query string | same as above, photo bytes from `Snapshots\` | none | CanManage (:3220) | snapshot file not checked against scope (any room's `unknown_*`/`match_*` snapshot; `Path.GetFileName` prevents traversal) | GAP-SCOPE |
| `P/Persons.razor:3327` `MarkUnknownEnrolledCommand` (id from `?unknownId=`, :2446-2453) | mark unknown record enrolled | UnknownPersons status + audit (`C/Unknowns/Commands/ReviewUnknown.cs:145-165`) | none | CanManage (:3220); handler none | none (any unknown id) | GAP-SCOPE |
| `P/Alerts.razor:1169` AcknowledgeAsync (send :1175); also `:1297` AcknowledgeSelectedAlertAsync | acknowledge alert | Alerts.IsAcknowledged (no audit entry, `C/Alerts/AlertsQueries.cs:96-102`) | Admin,Operator | page attr only | none; alert list itself unscoped (:1064) | GAP-SCOPE |
| `P/Alerts.razor:1202` ToggleRuleAsync (send :1207) | enable/disable alert rule (e.g. spoof/blacklist rules) | AlertRules (no audit, `AlertsQueries.cs:163-190`) | Admin,Operator | page attr only (button visible to Operators, :676) | n/a (campus-wide) | GAP-GLOBAL |
| `P/Alerts.razor:1241` SaveRuleAsync (send :1258) | edit rule recipients/cooldown/threshold | AlertRules (no audit) | Admin,Operator | page attr only (:672) | n/a | GAP-GLOBAL |
| `P/Incidents.razor:974` ChangeStatusAsync (:991) via StartInvestigationAsync:968 / ReopenIncidentAsync:971 / resolve / close | change incident status | Incidents, notes, audit | [Authorize] | page CanManage (:976), Closed->admin (:978); handler `EnsureCanManage(ActorRole)` + close/reopen Admin-only (`C/Incidents/IncidentFeature.cs:471,488`) | none; incident list/details unscoped (:763, :859) | GAP-SCOPE |
| `P/Incidents.razor:1033` CreateAsync (:1042) + auto PreserveIncidentEvidence (:1063) | create incident (optionally from `?alertId=`/`?accessLogId=`/`PersonId` query) | Incidents, links, evidence rows, audit | [Authorize] | page CanManage (:1035); handler EnsureCanManage (`IncidentFeature.cs:252`) | linked alert/access log/person from query string not scope-checked; camera picker is scoped in UI (:1365-1366) | GAP-SCOPE |
| `P/Incidents.razor:1114` SaveCameraReferenceAsync (:1129) | change incident camera | Incidents | [Authorize] | page CanManage (:1116); handler EnsureCanManage | target incident unscoped | GAP-SCOPE |
| `P/Incidents.razor:1192` SaveEditAsync (:1213) | edit incident fields/assignee | Incidents | [Authorize] | page CanManage (:1194); handler EnsureCanManage | none | GAP-SCOPE |
| `P/Incidents.razor:1231` AddNoteAsync (:1238) | add note | IncidentNotes | [Authorize] | page CanManage (:1233); handler EnsureCanManage (`IncidentFeature.cs:641`) | none | GAP-SCOPE |
| `P/Incidents.razor:1253` PreserveEvidenceAsync (:1260) | evidence hold | IncidentEvidence, notes, audit (`C/Incidents/IncidentEvidenceFeature.cs:192-257`) | [Authorize] | page CanManage (:1255); handler EnsureCanManage (:194) | none | GAP-SCOPE |
| `P/Incidents.razor:1271` RefreshEvidenceAsync (:1278) | re-hash held evidence | IncidentEvidence | [Authorize] | page CanManage (:1273); handler EnsureCanManage (:279) | none | GAP-SCOPE |
| `P/Incidents.razor:1297` ReleaseEvidenceAsync (:1304) | release evidence hold | IncidentEvidence, notes, audit | [Authorize] | page IsAdmin (:1299); handler Admin-only (`IncidentEvidenceFeature.cs:312`) | n/a (Admin unscoped) | OK |
| `P/Visitors.razor:1232` CompleteRegistration (:1241) | register visitor / issue pass | Visitors, audit | none | page CanManage (:1234); handler none | host person from client-bindable `<select>` (:768, field :985) not checked in `C/Visitors/Commands/RegisterVisitor.cs` | GAP-SCOPE (minor) |
| `P/Visitors.razor:1265` ApproveVisitor (:1270) | approve request, issue pass | Visitors, audit | none | CanManage (:1267) | none; visitor list unscoped (:1145) | GAP-SCOPE |
| `P/Visitors.razor:1281` RejectVisitor (:1288) | reject request | Visitors, audit | none | CanManage (:1283) | none | GAP-SCOPE |
| `P/Visitors.razor:1295` RevokeVisitor (:1302) | revoke pass | Visitors, audit | none | CanManage (:1297) | none | GAP-SCOPE |
| `P/Visitors.razor:1309` ProcessPassScan (:1315), also HandleScanKey:1333 | gate scan; can ACTUATE a physical door if a real mapped controller exists (`C/Visitors/Commands/UpdateVisitorStatus.cs:247-254,347-361`) | Visitors, AccessLogs, door command, audit | none | CanManage (:1311) | gate list = all enabled cameras (unscoped, :1103) | GAP-SCOPE |
| `P/Visitors.razor:1356` CheckInExpectedVisitor (:1361) | check in | Visitors, audit | none | CanManage (:1358) | none | GAP-SCOPE |
| `P/Visitors.razor:1372` CheckOutVisitor (:1377) | check out | Visitors, audit | none | CanManage (:1374) | none | GAP-SCOPE |
| `P/Credentials.razor:2659` SaveAsync (:2682) | create/edit credential | Credentials, audit | [Authorize] | CanManage (:2661); handler none | new assignee comes from scoped server-side search (:2550-2554, :2597); editing an EXISTING out-of-scope credential is not blocked (list unscoped, :2163) | GAP-SCOPE |
| `P/Credentials.razor:2717` ToggleStatusAsync (:2729) | revoke/re-activate credential | Credentials, audit | [Authorize] | CanManage (:2719) | none | GAP-SCOPE |
| `P/Credentials.razor:2759` ConfirmDeleteAsync (:2774) | delete credential | Credentials, audit (`C/Credentials/Commands/DeleteCredential.cs:18-36`) | [Authorize] | CanManage (:2761; also AskDelete :2750) | none | GAP-SCOPE |
| `P/Vehicles.razor:3699` SaveRegisteredVehicleAsync (:3714) | create/edit registered vehicle | RegisteredVehicles, audit | none | CanManage (:3701) | campus-wide registry; owner person from client-bindable `<select>` (:811) fed by UNSCOPED people list (:3356) | GAP-GLOBAL |
| `P/Vehicles.razor:3762` ToggleSelectedVehicleStatus (:3779) | activate/deactivate vehicle | RegisteredVehicles, audit | none | CanManage (:3764) | none | GAP-GLOBAL |
| `P/Vehicles.razor:3811` AddWatchlistEntry (:3825) | add plate to watchlist (Blacklist/VIP) | PlateWatch, audit | none | CanManage (:3813) | n/a (campus-wide) | GAP-GLOBAL |
| `P/Vehicles.razor:3866` ConfirmDelete (:3879), RequestDelete:3850 | delete watchlist entry (incl. Main Control Room's) | PlateWatch, audit | none | CanManage (:3869) | n/a | GAP-GLOBAL |
| `P/Unknowns.razor:2552` DismissAsync | dismiss unknown | UnknownPersons, audit | none | CanManage in ExecuteReviewActionAsync (:2590); buttons also `@if CanManage` (:290-330) | none; queue unscoped (:2156) | GAP-SCOPE |
| `P/Unknowns.razor:2561` FlagAsync | flag unknown | UnknownPersons, audit | none | CanManage (:2590) | none | GAP-SCOPE |
| `P/Unknowns.razor:2570` UnflagAsync | unflag | UnknownPersons, audit | none | CanManage (:2590) | none | GAP-SCOPE |
| `P/Unknowns.razor:2579` ReopenAsync | reopen | UnknownPersons, audit | none | CanManage (:2590) | none | GAP-SCOPE |
| `P/EntryExit.razor:1288` SimulateRfid (:1294) | simulated RFID scan (IsSimulated, never actuates a door) | AccessLogs/alerts via RecordCredentialScan | [Authorize] | IsAdmin (:1290) | n/a | OK |
| `P/ChangePassword.razor:252` HandleSubmit (SaveUser :302, audit :303) | change own password | Users.PasswordHash, MustChangePassword, audit | none | username from circuit principal (:275-282); current password re-verified (:291-296) | own record only | OK |
| `P/AnprDataset.razor:544` SaveReviewAsync (:575), MarkWrongCropAsync:536 | review ANPR crop | append-only JSONL ledger (`W/Services/AnprDatasetReviewService.cs:821-823`) | Admin,Operator | page attr only | none; crops from all cameras | GAP-SCOPE |
| `P/AnprDataset.razor:598` ExportAsync (:605) | build dataset zip on disk | export zip (`AnprDatasetReviewService.cs:872-904`) | Admin,Operator | page attr only | none (all cameras) | GAP-SCOPE |
| `P/AnprReadiness.razor:301` StartAsync (:308) | start benchmark session | ledger (`W/Services/AnprRangeBenchmarkService.cs:665-667`) | Admin,Operator | page attr only | n/a | GAP-GLOBAL |
| `P/AnprReadiness.razor:334` CompleteAsync (:340) | complete session | ledger | Admin,Operator | page attr only | n/a | GAP-GLOBAL |
| `P/AnprReadiness.razor:357` ExportAsync (:363) | build readiness export | zip/csv/json (`AnprRangeBenchmarkService.cs:598-609`) | Admin,Operator | page attr only | n/a | GAP-GLOBAL |
| `P/Cameras.razor:5396` SaveAsync (:5486) | create/edit camera (incl. Source with RTSP creds) | Cameras, audit (`C/Cameras/Commands/SaveCamera.cs:81-87`) | Admin | page attr + CanManage (:5398) | Admin unscoped | OK |
| `P/Cameras.razor:5510` ToggleEnabledAsync (:5515) | enable/disable camera | Cameras, audit | Admin | page + CanManage (:5512) | - | OK |
| `P/Cameras.razor:5530` ConfirmDeleteAsync (:5538) | delete camera | Cameras, audit (`DeleteCamera.cs:21-28`) | Admin | page + CanManage (:5532) | - | OK |
| `P/Cameras.razor:5552` TestRtspStream (:5612) | server makes outbound RTSP connection to an admin-typed URL | none (network side effect) | Admin | page + CanManage (:5554) | - | OK |
| `P/Cameras.razor:5649` TriggerOnvifScan (:5694) | ONVIF LAN discovery | none (network side effect) | Admin | page + CanManage (:5651) | - | OK |
| `P/RestrictedAreas.razor:935` SaveAsync (:941) | save area + members/cameras | RestrictedAreas, audit | Admin | page + CanManage (:937) | - | OK |
| `P/RestrictedAreas.razor:955` DeleteAsync (:962) | delete area | RestrictedAreas, audit | Admin | page + CanManage (:957) | - | OK |
| `P/AccessProfiles.razor:1561` SaveAsync (:1617) | save access profile | AccessProfiles bundle, audit | Admin | page attr only | - | OK |
| `P/AccessProfiles.razor:1647` ConfirmActivationAsync (:1660) | save with default-deny acknowledgement | same | Admin | page attr only | - | OK |
| `P/AccessProfiles.razor:1685` DeleteAsync (:1695) | delete profile | AccessProfiles, audit | Admin | page attr only | - | OK |
| `P/Users.razor:665` SaveUserAsync (:709) | create user / edit role, active, MustChangePassword | Users, audit | Admin | page attr only | - | OK |
| `P/Users.razor:714` ToggleUserStatus (:720) | activate/deactivate user | Users, audit | Admin | page attr only | - | OK |
| `P/Users.razor:612` SaveScopeAsync (:617) | set a user's camera/person scope | UserCameras, UserPersons, audit | Admin | page attr only | - | OK |

Not reachable from the Web UI (handler exists, no caller): `DeleteUserCommand` (`C/Users/UserCommandsAndQueries.cs:86`), `AddIncidentLinkCommand` (`IncidentFeature.cs:689`), `ControlDoorCommand` (`C/Hardware/Commands/ControlDoor.cs:8`), `EnrollPersonCommand` (`C/Persons/Commands/EnrollPerson.cs:21`). `RecordAccessEventCommand` is sent by the worker and by `W/Services/MockVisionSimulator.cs:53,69` (hosted service, only when `UseMockSimulator=true`, `W/Program.cs:120-121`). Background writers (not user-triggered): `VisitorPassExpiryService`, `WebHealthHeartbeatService`.

Non-mutating UI paths: CameraMatches / Alerts "Create Incident" only navigate (`P/CameraMatches.razor:1715`, `P/Alerts.razor:1291-1295`).

### Counts (55 user-triggered/endpoint write paths: 52 Blazor rows above + 3 HTTP write endpoints in section 4)
| Verdict | Count |
|---|---|
| OK | 20 (17 Blazor + /login-endpoint, /logout, /eventHub) |
| GAP-VIEWER | 0 (but see stale-role caveat, section 7) |
| GAP-SCOPE | 26 |
| GAP-GLOBAL | 9 |
| GAP-ANON | 0 confirmed (HTTP); circuit-level UNSURE, section 4 |

---

## 3. Core command handlers: identity / scope

| Handler | Takes identity | Role check | Scope check |
|---|---|---|---|
| Incidents: Create/Update/AddNote/AddLink (`C/Incidents/IncidentFeature.cs:244,463,633,689`), Preserve/Refresh evidence (`IncidentEvidenceFeature.cs:181,266`) | `PerformedBy` + caller-supplied `ActorRole` | `EnsureCanManage(ActorRole)` (`IncidentFeature.cs:438-441`); close/reopen Admin-only (:488) | none |
| ReleaseIncidentEvidence (`IncidentEvidenceFeature.cs:304`) | ActorRole | Admin-only (:312) | n/a |
| EnrollPersonWithPhotos (`C/Persons/Commands/EnrollPersonWithPhotos.cs:102`) | `CreatedByUsername`, re-read from DB (:139-141) | override Admin-only by DB role (:238); NO Viewer/role gate otherwise | existing person: only if DB role == "Operator" (:286-292); new person auto-assigned (:316-317) |
| All other commands: SaveCamera, DeleteCamera, SaveCredential, DeleteCredential, AcknowledgeAlert, SaveAlertRule, SaveRestrictedArea, DeleteRestrictedArea, SaveAccessProfile, DeleteAccessProfile, SaveUser, DeleteUser, SaveUserScope, Dismiss/Flag/Unflag/Reopen/MarkEnrolled Unknown, Register/Approve/Reject/Revoke/CheckIn/CheckOut/ProcessVisitorPassScan, AddPlateWatchEntry, DeletePlateWatchEntry, SaveRegisteredVehicle, SetRegisteredVehicleStatus, SimulateRfidScan, RecordCredentialScan, RecordAccessEvent, ControlDoor, EnrollPerson | at most `PerformedBy`/`Username` string, used only for audit attribution (caller-asserted) | none | none |
| Pipeline behaviors (`C/Common/Behaviors/Behaviors.cs`) | - | none (logging/perf/exception only) | none |

Net: enforcement lives in the Razor pages (cached cookie role). The Core layer is trusted-caller; only Incidents and the enrollment override defend in depth. No audit: AcknowledgeAlert, SaveAlertRule.

---

## 4. HTTP endpoints, hub, downloads

| file:line | route | auth | serves / changes | role ok? | scope? | path safety | verdict |
|---|---|---|---|---|---|---|---|
| `W/Services/FaceSnapshotEndpoint.cs:11` | GET /snapshots/{name} | RequireAuthorization() (any role) | face crops / full frames (unknown_, match_, review_) | any role | NO | `C/Evidence/FaceSnapshotFiles.cs:11-13` blocks `..`, `%`, `/ \ :`, invalid chars; .jpg + prefix/regex | GAP-SCOPE (read) |
| `W/Services/PlateSnapshotEndpoint.cs:10` | GET /plate-snapshots/{name} | any role | plate crops | any role | NO | `C/Evidence/PlateCropFiles.cs:5-10` safe | GAP-SCOPE (read) |
| `W/Program.cs:180-188` | GET /anpr-dataset/crops/{name} | Roles Admin,Operator | ANPR diagnostic crops | yes | NO | `AnprDatasetReviewService.cs:396-404,977-983`: blocks `/ \ ..` but NOT `:`; `Path.Combine(dir, "X:file.jpg")` returns the drive-relative path, so a `.jpg` in drive X's current directory could be read (UNSURE practical impact; low) | GAP-SCOPE + minor path issue |
| `W/Program.cs:192-204` | GET /anpr-dataset/exports/{name} | Admin,Operator | dataset zip (all cameras) | yes | NO | prefix + .zip + no `/ \ ..` (`AnprDatasetReviewService.cs:986-998`) safe | GAP-SCOPE (read) |
| `W/Program.cs:207-225` | GET /anpr-readiness/exports/{name} | Admin,Operator | readiness zip/csv/json | yes | n/a | `name == Path.GetFileName(name)` + prefix (`AnprRangeBenchmarkService.cs:377-386`) safe | OK |
| `W/Program.cs:228-270` | GET /enrollment-photo/{personId:int} | RequireAuthorization() (any role incl. Viewer) | first enrollment (biometric) photo of ANY person by sequential int id | any role | NO | int route + directory enumeration (`C/Persons/EnrollmentFolderIdentity.cs:66-90`) safe | GAP-SCOPE (biometric read, IDOR) |
| `W/Program.cs:273-293` | GET /clips/{name} | any role | evidence MP4 | any role | NO | whitelist chars `[A-Za-z0-9-_.[]]`, .mp4, no `..` | GAP-SCOPE (read) |
| `W/Program.cs:296-332` | GET /attendance.csv | Roles Admin | day attendance CSV (raw SQL, unscoped) | Admin only | n/a | - | OK |
| `W/Program.cs:339-394` | GET /attendance-range.csv | Roles Admin | range attendance CSV | Admin only | n/a | - | OK |
| `W/Program.cs:396-497` | POST /login-endpoint | anonymous by design; `RequireRateLimiting("login")`; `DisableAntiforgery()` | writes audit rows + `LastLoginUtc`; signs in | - | - | - | OK (login CSRF possible, low) |
| `W/Program.cs:499-506` | POST /logout | no auth requirement; `DisableAntiforgery()` | clears cookie only | - | - | - | OK (CSRF logout, low) |
| `W/Program.cs:509`, `W/Services/EventHub.cs` | /eventHub (SignalR) | no RequireAuthorization; shared-key gate in `OnConnectedAsync` (:41-73) via header `X-CampusGuard-EventKey` or `?eventKey=` query (:57-60), constant-time compare (:75-85), fail-closed if key blank (:43-55); `Context.Abort()` -> pending read cancelled before dispatch | client-invokable `SendAccessEvent` / `SendPlateEvent` (:87-95) rebroadcast to `Clients.All`; no DB write | key holders only (worker, Web circuits: `P/CameraMatches.razor:912-917`, `P/EntryExit.razor:1021-1026`) | no per-user scope (circuit-side filtering only) | - | OK (key in query string is allowed and could be logged) |
| `W/Program.cs:510-512` | Razor page endpoints + `/_blazor` | RequireAuthorization() + page attrs | - | - | - | - | OK for pages; `/_blazor` coverage UNSURE. Even if an anonymous circuit existed, `CurrentUserScopeService` yields Viewer/Empty (`CurrentUserScopeService.cs:46-47`), so no mutation; unscoped READ pages (Visitors, Unknowns, Vehicles) would leak |
| `W/Program.cs:508` | MapStaticAssets | anonymous | `wwwroot` only: css, js/operator-dialogs.js, images/entry-exit-campus-map.png, favicon, lib | - | - | build manifest | OK (no evidence/data folder served; no UseStaticFiles/PhysicalFileProvider anywhere) |

In-circuit downloads (no endpoint): Reports CSV/PDF are scoped (`P/Reports.razor:683-689, 703, 733`). SystemLogs export is available to Viewer, unscoped but redacted (`P/SystemLogs.razor:9,449`; `C/Diagnostics/SystemLogModels.cs:104-116`). Persons Face Compare (`?tab=compare&prefill=<file>`, `P/Persons.razor:2409-2427, 2819-2847, 2954-2961`) loads any snapshot by name and runs 1:N screening against the WHOLE gallery (match name/id/category shown), for every role including Viewer.

Read-scope leaks seen in passing (not mutations): GlobalSearchQuery unscoped (`W/Components/Layout/MainLayout.razor:462`, `C/Search/GlobalSearch.cs:40`); header notification feed from unscoped `GetRecentAccessLogs(10)` / `GetRecentPlateEvents(10)` (`MainLayout.razor:505,516`); Home visitors + alerts unscoped (`P/Home.razor:407-408`); alerts list (`P/Alerts.razor:1064`); incidents (`P/Incidents.razor:763,859`); visitors incl. CNIC/phone (`P/Visitors.razor:1145`); unknown queue + legacy snapshot listing (`P/Unknowns.razor:2156,2181`); credentials (`P/Credentials.razor:2163`); vehicle registry + full people directory (`P/Vehicles.razor:3352-3356`) + watchlist (`:3388`).

---

## 5. Seeded account, password policy, hashing, lockout

| Item | Finding | Location |
|---|---|---|
| Default account | Seeded when the Users table is empty: username `admin`, role Admin, `MustChangePassword=true` | `W/Program.cs:125-153` (username :136) |
| Default password | literal in code (value `***`); the same literal pre-fills the "Default Password" for every new user | `W/Program.cs:144`; `P/Users.razor:531`, `P/Users.razor:633` |
| Config/docs copies | none found in appsettings, .ps1 or .md | - |
| Forced change | claim `MustChangePassword` in cookie (`W/Program.cs:478`); enforced only by a client-side `NavigateTo` in `PasswordChangeRedirector` `OnInitializedAsync` (runs once per circuit, at the first render) and the post-login redirect (`Program.cs:491-494`). Not enforced on HTTP endpoints or command handlers; UNSURE whether later in-circuit navigation re-triggers it (component instance is likely reused, so probably not) | `P/PasswordChangeRedirector.razor:10-27` |
| Password policy | min length 6 on create (`P/Users.razor:691`) and change (`P/ChangePassword.razor:269`); no complexity, no history, no new != current check | - |
| Admin reset of an existing user's password | none in the UI (the edit path keeps the stored hash, `P/Users.razor:699-707`) | - |
| Hashing | `new PasswordHasher<User>()` with default options = Identity V3 (PBKDF2-HMAC-SHA512, 100,000 iterations in .NET 7+ defaults; framework default, not configured in code) | `W/Program.cs:143,424`; `P/Users.razor:544`; `P/ChangePassword.razor:291` |
| Rehash result | login and change-password treat `SuccessRehashNeeded` as failure (`!= Success`), so a future iteration-count bump would reject valid passwords | `W/Program.cs:456`, `P/ChangePassword.razor:293` |
| Lockout | in-memory per-username sliding window, 5 failures / 15 min (`W/Configuration/AuthSecuritySettings.cs:21,24`; `W/Services/LoginThrottleService.cs:45-86`, case-insensitive keys); per-IP 10/min (`Program.cs:58-79`); anti-enumeration dummy hash (`Program.cs:432`, `LoginThrottleService.cs:124-126`). Any client can lock out a known username (by design) | - |

---

## 6. Session lifetime and logout

| Item | Finding | Location |
|---|---|---|
| Cookie lifetime | 8 h, sliding; sign-in sets `IsPersistent=true` + `ExpiresUtc=now+8h` (persistent cookie survives browser restart) | `W/Program.cs:47-48, 484-489` |
| Claims | Name, GivenName, Role, UserId, MustChangePassword baked into the cookie | `W/Program.cs:472-479` |
| Re-validation | none: no `OnValidatePrincipal`, no security stamp, no `RevalidatingServerAuthenticationStateProvider` (grep found none) | - |
| Logout | POST /logout -> `SignOutAsync` only; other open tabs/circuits keep their principal | `W/Program.cs:499-506` |
| Password change | logs the current browser out via a form submit; does not invalidate other cookies or circuits | `P/ChangePassword.razor:300-313` |

## 7. Deactivated / demoted user with a live cookie or circuit
- Role for every page/handler check = cookie claim, cached per circuit (`CurrentUserScopeService.cs:40-54`; `Invalidate()` at :57 is never called). Scope = DB, read once per circuit; a deactivated user gets `UserScope.Empty` (`C/Users/UserScopeQueriesAndCommands.cs:27-28`), but the role still comes from the cookie.
- Effect: a deactivated or demoted user keeps the OLD role until the cookie expires. Sliding refresh on any HTTP request (images, clips) keeps extending it. A live circuit keeps working even after the cookie expires.
- Concrete consequences:
  - A deactivated Admin can still open `/users` and re-activate themselves (`P/Users.razor:714-722`, page-attr-only check).
  - A deactivated or demoted Operator keeps every role-only mutation (alerts, rules, incidents, credentials, watchlist, visitors, unknowns, ANPR). None of these check scope, so the Empty scope does not stop them.
  - An Operator demoted to Viewer in the DB, whose cookie still says Operator, passes the page `CanManage` check. `EnrollPersonWithPhotos` then skips its scope check (DB role is no longer "Operator") and can add photos to ANY existing person (`EnrollPersonWithPhotos.cs:286`).
- The login endpoint only blocks new sign-ins of inactive accounts (`Program.cs:447-454`).

## 8. Other observations
- CLAUDE.md SEC-1 says "no audit for camera edits". That is stale: SaveCamera/DeleteCamera write audit rows (`C/Cameras/Commands/SaveCamera.cs:81-87`, `DeleteCamera.cs:23-28`). Alert-rule edits and alert acknowledgements are indeed not audited.
- ANPR review attribution uses the display name (GivenName), not the username (`P/AnprDataset.razor:551-553`, `P/AnprReadiness.razor:380-382`).
- The Pilot URL is http (localhost:5194). The cookie has no explicit Secure policy (SameAsRequest), so if other rooms browse over the LAN, session cookies travel in cleartext. UNSURE whether remote rooms connect.
- Operators can enroll people with any Category (incl. Blacklist/VIP), which drives campus-wide alerts (`P/Persons.razor:3303`). UNSURE whether that is intended.
