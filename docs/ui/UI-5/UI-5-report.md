# UI-5 report: Cameras & devices, the camera form and the top-bar pill (UI-PLAN P1)

2026-12-11. Branch `ui/ui-pages`, fast-forwarded to `master` (`13529ea`)
first, main checkout. Nothing pushed, nothing merged; master and the trial
kit untouched. No schema change, no new or changed `IFaceDatabase` method,
no new package. Approved mockups: `CamerasTB.dc.html` and
`CameraFormTB.dc.html` (`D:\CGTmp\ui-mockups\`).

## 1. Commits

| Commit | What |
|---|---|
| `8bb9db2` | ui(P1): Cameras & devices - list, panel and the add/edit form (UI-PLAN 5.1, 5.2) |
| `57c968e` | ui(P1): top-bar status pill (UI-PLAN 5.3), and the phone width of the camera table |
| this commit | docs: UI-PLAN entries, Handoff line, this report |

The form went into the first commit with the page: the old three-step
wizard lived inside the page file, so the page could not be committed
without its replacement. The brief's "page, then the form" became "page and
form, then the pill".

New shared components (in `Components/UI/`, documented in
`docs/ui/COMPONENTS.md`): `DataTable`, `MoreMenu`, `Dialog`,
`ConfirmDialog`, `MoreSettings`, `Field`, `SummaryLine`, `DetailPanel`.
New queries: `GetCameraInvestigationQuery` and `GetCameraHealthQuery`
(read-only, through the mediator, limited to one camera).

## 2. Where every old action went

| Old | Now |
|---|---|
| Six number cards | One summary line under the title: "12 cameras · 8 online · 1 offline · 1 not responding · 1 waiting for first picture · 1 turned off" |
| Search | Search box "Search name, place or address" |
| Filters by status and by what the camera watches | Chips with counts: All, Online, Offline (includes Not responding), Waiting, Turned off and Not known (only when there is one), Faces, Number plates |
| Filter by role | Under "More filters" ("Every role" and the seven roles) |
| Reset | "Clear filters" (under More filters, and in the "No camera matches" state) |
| The count | "Showing 2 of 12 cameras." under the table |
| Column of cards | One table: status, camera with its place, watches for, last picture, today, Open and ⋯. Sort by status, name, last picture |
| Refresh | Refresh (page header) |
| Register Camera | "+ Add camera" (page header); "Add your first camera" when there is none |
| Camera Matches | "Sightings" in the panel and in Investigation (same link, `?cameraId=[&incidentId=]`) |
| Investigation | ⋯ › Investigation (a side drawer) |
| Disable / Enable | ⋯ › Turn off / Turn on, asked first, with Undo in the notice |
| Edit Setup | "Edit" in the panel, "Edit camera" in Investigation |
| Remove Camera | ⋯ › Remove, in a confirm dialog that says what stays ("Its past records stay.") |
| View all (sightings) | "Sightings" in Investigation |
| Open alerts | "Open alerts" in Investigation |
| Back to incident | Investigation, when the page was opened from an incident |
| Test (in the wizard) | "Test connection" in the panel and in the form |
| Scan Network | "Scan network" in the form; each found camera has a real "Use this camera" button |
| Deep links `?q=`, `?cameraId=`, `?incidentId=` | Kept; `?cameraId=` opens the camera and its Investigation with an empty search box (the old defect is gone) |
| Every fact (source type, masked address, group, building, floor, department, role, direction, restricted area, card reader, door controller, entry/exit source, preview window) | Panel facts and its closed "More settings" |
| Last report, frames per second, picture size, reconnects, empty reads | The panel's closed "Details" part |
| Top-bar pill, its tooltip, its link to System health, the 30-second refresh | Kept; the words changed (section 3) and the pill also reads again at once after a camera change |

Nothing was removed. Admin only, as before; every change still goes
through `SaveCameraCommand`, `DeleteCameraCommand` and
`TestCameraStreamCommand` (audited, role-checked); the SEC-1 credential
rules are unchanged (the address never carries the account; the password
is never shown; addresses are masked with `CameraSourceUrl.Redact`).

## 3. Wording changes

Cameras page:

- Status NEVER / STALE / OFFLINE / ONLINE → "Waiting for first picture",
  "Not responding", "Offline since 15:32", "Online", "Turned off", "Status
  not known" (the Vision Worker is not reporting, so nothing is called
  offline; its chip is "Not known").
- Each state has one help line in the panel that says what to do, in place
  of "Start the VisionWorker and confirm that this exact camera name is
  loaded from the database."
- "No cameras match these filters" with no camera at all → "No cameras
  yet" with "Add your first camera"; with filters → "No camera matches"
  with "Clear filters".
- Toasts "VMS Directory", "VMS Registry Error", "VMS Action Failed",
  "Camera state toggled to Deactivated." → notices on the page: "Main Gate
  is turned off." (with Undo), "Main Gate was saved.", "Main Gate was
  added. Its first picture usually comes within a minute.", "Main Gate was
  removed. Its past records stay." They clear after 12 seconds.
- Investigation: no stored codes ("FaceMonitoring", "Database ID 3",
  "Observation / Unverified / Grant").

Camera form:

- "Register Camera" (three steps) → one dialog, "Add camera" / "Edit camera".
- "AI analysis pipeline" → "Watches for"; "Operational security role" →
  "Role"; "Configured direction" → "Direction"; "ONVIF username" →
  "Account"; "Show preview window on host PC (Debug only)" → "Preview
  window on the server PC"; "Formal Entry/Exit source (creates Access
  events)" → "Counts as entry and exit"; "Restricted Area (default-deny
  zone)" → "Restricted area"; "Floor / Zone" → "Floor or zone".
- The connection opens on "Network camera" (was "Local USB camera").
- Scan network: "Looking for cameras on this network...", "No camera
  answered. Type the camera's address instead.", "2 cameras found".
- Test results in plain words ("Connected. Picture 2688 x 1520.", "The
  camera refused the account or password." ...), never the validator's text.
- Before a rename: "New records will carry the new name. Give this camera to
  its control rooms again on Users & roles."

Top-bar pill (old → new):

| Old | New |
|---|---|
| No cameras configured | No cameras yet |
| Monitoring disabled | All cameras turned off |
| Monitoring status unknown | Status not known |
| Monitoring worker unavailable | Cameras are not being watched (Worker not running) / Camera reports are late (Worker late) |
| Recognition unavailable (gallery silent) | Recognition state not known |
| Recognition unavailable (gallery or camera inference down) | Recognition not ready |
| Recognition unavailable — restart required | Recognition needs a restart |
| Identity review required | Some face photos not loaded |
| Recognition disabled | Face recognition turned off |
| Recognition gallery empty | No people enrolled yet |
| Camera monitoring unavailable | 1 camera offline / N cameras not responding / 1 camera waiting |
| Monitoring partly disabled | Some cameras turned off |
| Monitoring active | All 5 cameras online / 1 camera online |
| No cameras in your scope | No cameras assigned to you |
| Monitoring data unavailable | Records not available |
| Monitoring status unavailable | Status not known |

Entry & exit's access-point words ("No access points configured", "No
access points in your scope") are unchanged.

## 4. Improvements within the rules (noted in the plan entries)

- A place is not forced on edits of cameras stored without one (no invented
  "Unassigned / Main Campus / Ground / General").
- A new camera's account field starts empty, not "admin".
- The P9 panel case (`HistoricalAuthorityProjectionTests`) now runs the
  Investigation query and drawer: sightings moved there from the panel.
- The Offline chip includes Not responding (both need someone to look).
- Beside the panel at 1200-1599 px, and on a phone, the table leaves out
  "Watches for" and "Today" (the panel shows both), so the camera's name
  keeps its room.
- Page notices clear themselves after 12 seconds.
- The pill takes "offline" from the health banner's own check (the same
  5-minute rule and episode as the banner), so the pill, the banner, the
  Cameras page and Live never disagree.

## 5. Tests changed

- `UiP1CamerasPageTests` (new, 18 tests): the page's frame and commands,
  every state's words and the header counts, no-Worker = not known, the
  empty state, the deep links, the panel's facts without the stored name or
  a password, help lines, plain test results, place parsing, required
  fields, account-in-address, test-only-when-the-connection-changed, rename
  rules, role fields, the phone columns.
- `UiP1StatusPillTests` (new, 6 tests): counts, offline from the banner,
  a new camera seen at once as waiting, turned-off cameras, no technical
  words, the immediate re-read wiring and the kept tooltip and link.
- `Ui2ComponentsTests`: the eight new components and sheets, the `cam`
  class prefix, eight render tests.
- `UiTLookTests`: the camera sheets in the token, `!important` and mono
  theories.
- `HistoricalAuthorityProjectionTests`: the P9 theory became
  `P9_CameraInvestigationDoesNotShowRevokedGrantAsOk` (same meaning: a
  revoked grant is never shown as OK), on the drawer.
- `MonitoringStatusUiTests`, `Ui4bPolishTests`, `Ui4LivePageTests`: the
  new pill words; every case keeps its meaning (same state, same tone,
  sentinel text never shown). In `P8_StatusUses...` the three camera cases
  (missing, offline, stale camera row while the Worker reports) now read
  "1 camera waiting": the shared camera state calls a camera that never
  sent a frame "waiting", and only the banner's 5-minute check makes one
  "offline".
- `Ui4PageHost`: stubs and mediator cases for the new queries, the signal
  service, the deep-link address.

## 6. Full suite

Full suite green (`dotnet test CampusGuard.Tests --blame-hang-timeout 10m`): 2815 passed, 2 skipped (the opt-in perf harness), 0 failed, 2 m 16 s. Build: 0 warnings, 0 errors.

## 7. Screenshots

`D:\CGTmp\ui-audit\after\cameras\`, `D:\CGTmp\ui-audit\after\camera-form\`
and `D:\CGTmp\ui-audit\after\top-bar-pill\` (light 1366 x 768, light 1920,
dark 1366, 390 px). Scratch data only: 1,000 generated people, 12 cameras
in every state at documentation addresses (192.0.2.x), synthetic gradient
pictures, no face images. Vehicles were not generated: no page in P1 lists
them.

## 8. Standing points

- Background tasks: the scratch Web (port 5317, mocks on, no Worker) and a
  heartbeat loop (Worker, recognition and camera rows in the scratch
  database) ran during the hand check; both were stopped, and no
  CampusGuard process from the repo is left. No pilot process was running
  or touched.
- Sign-in helper: a scratchpad script generated the scratch admin password
  in-process, signed in and drove headless Chrome; it never printed the
  password and was never committed. Deleted with the other helpers.
- Scratch folders: `%TEMP%\cg-verify-20261211T124703` deleted; the
  scratchpad helpers deleted.

## 9. Needs owner

- D7: control-room camera assignments (`UserCameras`), records and health
  rows are keyed by the camera's name, so a rename still drops them. The
  form warns before a rename; the cure (key by camera Id) is a schema change.
- The rest of P0 is still open (sign-in words and titles per D17, the
  broken `EnterpriseGrid` characters, small pages, toasts, the title's
  focus box). Next package by the plan's order: P2 (People), which starts
  with its UI-6 "Step 0: stop and report".
