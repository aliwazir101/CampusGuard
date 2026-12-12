# UI-PLAN: every page in the TyreBook look

Written 2026-12-11 on `ui/ui-pages` (from `master` at `b3d47a3`). The audit
behind it is `docs/ui/PLAN/AUDIT.md`; the pictures are in
`D:\CGTmp\ui-audit\before\<page>\` (outside the repo).

The owner wants every page professional, easy for a guard or an office
admin, and in the TyreBook look (`docs/ui/DESIGN-GUIDE.md`,
`docs/ui/COMPONENTS.md`). This file says which pages need work, what the
work is, and in what order. Each later session takes the first package that
is not done, carries it out, ticks its boxes and adds one line to the
Handoff section at the end.

Contents: 1 the standard, 2 how a package is carried out, 3 shared parts to
add, 4 words, 5 the pages, 6 the work packages, 7 decisions for the owner,
8 handoff.

## 1. The standard

Every page is checked against these nine rules before its box is ticked.
The design guide gives the exact sizes, colours and components; where the
two differ, the design guide wins.

| # | Rule | A page passes when |
|---|---|---|
| 1 | **Look** | It starts with `PageHeader`, is built from the shared components and the `--ui-*` tokens, uses Outfit for text and JetBrains Mono for numbers, has no text under 12 px, no inline `<style>` block, no hex colour and no `!important` in its own sheet, status words are pills, lists are dense tables (36 px rows), empty states are small. |
| 2 | **Words** | A guard or an office admin understands every word. No developer words ("worker heartbeat", "pipeline", "default-deny", "identity records", "ledger", "NEVER"), no stored codes (`FaceMonitoring`, `AccessLog`), no file names, no exception text. The page title is the menu's name for the page. Every problem state says what to do next. |
| 3 | **Noise** | Each fact is on the screen once. No row of number cards unless the numbers are the point of the page (Overview, Trends): one summary line in the header instead, and filter chips that carry the counts. |
| 4 | **Actions** | At most 2 or 3 visible actions per item, one of them the main one. The rest are under ⋯. Advanced settings are under a closed "More settings". A destructive action asks first and offers Undo where the command allows it. |
| 5 | **Structure** | No tabs inside tabs: the tab row under the top bar is the only row of page tabs. A second view of the same page is a chip, a header button or a link (as "Rules and delivery" on Alerts). A detail panel may have its own small tabs. A form is one screen, not a wizard, unless the steps are truly separate. |
| 6 | **Scale** | Lists are tables with paging ("1–25 of 1,000", 25 / 50 / 100 rows), sortable columns, search, and chips with counts. Paging, search and counts are done by the query, not in the page. The page opens in under a second with 1,000 people and 200 vehicles. A list that shows only a window of the data says so and lets the user reach the rest. |
| 7 | **Consistency** | The same thing has the same name, colour and place on every page (section 4). A status comes from one helper, not from a rule of the page's own. |
| 8 | **Screens and access** | Fits 1366 x 768 with no sideways page scroll; works at 390 px wide and in the dark theme; text contrast 4.5:1 or better; a visible keyboard focus; real buttons and links; every field has a label; a dialog has `role="dialog"`, closes on Esc, keeps Tab inside and asks before it throws typed text away. |
| 9 | **Data honesty** | The page shows only facts the app has. A count comes from a count query, or says which window it covers. No fixed status text, no sample values in fields, nothing shown as known when it is not ("Not known" is a valid answer). |

## 2. How a package is carried out

1. Read the package's entries here, the design guide, the components file
   and the page's pictures in `D:\CGTmp\ui-audit\before\<page>\`.
2. **Step 0.** List the page's functions from the code: every button,
   filter, dialog, deep link, role check and message. Compare with the
   entry's "Keep" list. Anything the entry missed is kept too. If a "Keep"
   item cannot be kept, stop and report before changing code.
3. Build with the shared components. Put rules (order, counts, labels, what
   a role may do) in pure helpers with tests. Commands are sent exactly as
   before, with the same actor. Routes, `[Authorize]` attributes,
   query-string links, role checks and control-room scope do not change.
4. A test that pins the old words or the old markup is updated in the same
   commit. The rule it protects must still be tested; the report says which
   assertion replaced which.
5. Add the page to `Ui2ComponentsTests.OnlyTheRebuiltPages_UseTheComponents`
   and its sheet to `UiTLookTests`. Add a render test for the empty state.
   A new field class goes into the `:where(:not(...))` list of
   `campusguard-security-template-v1.css` (design guide, "Fields").
6. Check on a scratch folder (`/verify`): 1366 x 768, 1920, dark, 390 px;
   Admin, Operator, Viewer and a scoped Operator; for a list, with 1,000
   generated people and 200 vehicles, and with an empty database. Save
   pictures to `D:\CGTmp\ui-audit\after\<page>\`.
7. `dotnet build CampusGuard.slnx` with 0 warnings; the full test suite once
   (`--blame-hang-timeout 10m`).
8. Commit by explicit path. In the same commit set the entry's status box
   here and add the Handoff line. Report "ready to push" with the hash.

Rules that hold for every package:

- No schema change, no new table or column, without the owner. A new
  `IFaceDatabase` method goes into all three implementations (SQLite,
  PostgreSQL, Mock) with the existing patterns.
- No MudBlazor, no MediatR, no Entity Framework. Never invent data.
- Never touch live data or the runtime; scratch folders only; never open a
  real face image; never print a password, key or camera address.
- Never push, merge or rewrite history. Stage by explicit path.
- A package that is not finished in one session stops at a working commit;
  the Handoff line says what is left.

Sizes: **S** = under half a session, **M** = most of a session, **L** = a
full session (two or three commits).

Priorities: **1** = used at a site install and every day; **2** = daily
pages not yet redesigned; **3** = the rest.

Status: `[ ] todo`, `[~] in progress`, `[x] done (commit)`.

## 3. Shared parts to add

The shared set (`Components/UI`) has no table, pager, menu, dialog or form
field yet. The first package that needs a part builds it as a shared
component with its own tests, and adds it to `docs/ui/COMPONENTS.md`.

| Part | What it is | Built in |
|---|---|---|
| `DataTable` | The dense ARIA table of the design guide (no `<table>` element): column heads that sort, a tinted row for a watchlist or offline record, a chosen row, a row checkbox when bulk actions exist, a wide table that scrolls in its own box. | P1 |
| `MoreMenu` | The ⋯ button and its menu (real buttons, Esc closes, focus returns). | P1 |
| `Dialog` | A centred form dialog on `FocusTrap`: title, body, footer buttons, Esc, asks before it discards typed text. Replaces the hand-made modals. | P1 |
| `MoreSettings` | A closed "More settings" section inside a form or a panel. It opens by itself when a field inside it has an error. | P1 |
| `Field` | A label tied to its input, a hint, and an error line shown after the user leaves the field or saves. | P1 |
| `SummaryLine` | The header's one line of counts ("6 cameras · 3 online · 1 offline"). | P1 |
| `DetailPanel` | The right-hand panel for the chosen row (360 px; below the table on a narrow screen), with optional small tabs. | P1 |
| `ConfirmDialog` | "Ask first" for a destructive action, with the words of what will happen; Undo where the command allows it. | P1 |
| `Pager` | "1–25 of 1,000", rows per page 25 / 50 / 100, Previous / Next. | P2 (fe5f83c) |
| `BulkBar` | The bar that appears when rows are ticked ("3 chosen · Add to watchlist · Clear"). | The first package with a bulk action, after decision D2 (moved from P2 by the owner, 2026-12-11): P5a (Unknown faces, owner's rehearsal notes); People gets it in P5c (D2 answered yes, 2026-12-12 evening) |
| `PersonPicker` | Find one person by name or ID number on the server (`SearchPersonsQuery`), in place of a list of every person. | P7 (first need), reused in P6, P9, P13, P14 |
| `Toast` restyle | `ToastContainer` on the tokens, with `role="status"`. | P0 |

## 4. Words

One name for one thing, on every page. A package changes the words of its
own pages to these.

| Today (examples) | Say |
|---|---|
| People Directory, identity record, identity profile, enrolled identity | People, person |
| face sample, face template, embedding | face photo |
| Recognition Ready / Needs Face Photos | Ready for recognition / Needs photos |
| Blacklist | Watchlist (red). VIP stays VIP. |
| Camera Matches, Camera Observation Review, observation, detection | Camera sightings, sighting |
| Live Access Operations, formal access transaction, subject | Entry and exit, entry, exit, person |
| Vehicle Operations, ANPR, ANPR event, plate detection, OCR confidence | Vehicles, number-plate camera, plate read |
| Credential Registry, credential, token | Cards & tags, card or tag |
| AI pipeline: Face only / ANPR only / Face + ANPR | Watches for: Faces / Number plates / Both |
| worker heartbeat, telemetry, stream | last picture, camera |
| NEVER, No heartbeat | Waiting for first picture |
| Stale, Heartbeat lost | Not responding |
| OFFLINE | Offline since 15:32 |
| Disabled, Deactivated (camera) | Turned off |
| Deactivated (account, person, vehicle) | Inactive |
| default-deny, fail closed, policy evaluation | Only listed people are allowed |
| ledger, registry, directory, queue, workspace | (the plain name of the list) |
| Database-backed ..., server-side ..., scoped ... | (leave out) |
| Sub Control Room Scope, visibility constraints | What this account can see |
| Create Access Handle, Modify Credentials, Commit Changes, Discard | Add account, Edit account, Save, Cancel |
| "X" as a close button | a close icon with the name "Close" |
| an exception's text | what failed and what to try, with Retry |

One camera status, from one helper (the one Live and Overview already use,
`CameraTiles.StateOf` in `Core/Application/Dashboard`): **Online**, **Not
responding**, **Offline since HH:mm**, **Status not known**. P1 adds two
states to that helper, with tests, so every page gets them: **Waiting for
first picture** (the camera is on, the Vision Worker reports, the camera
has sent no picture yet) and **Turned off**. The Cameras page, System
health, Camera sightings and the top-bar pill stop using rules of their
own.

Camera names are shown through `ActivityDevices.DisplayName`, never with
the `[Group: ... | Bldg: ...]` part. Capitals are for the 12 px label of a
number card and for table heads only (design guide); badges, buttons and
section labels are written normally.

## 5. The pages

30 routes, 24 of them in the menu. Already in the new look: Overview, Live,
All activity, Alerts, Unknown faces, sign-in, change password, no access.
The other 22 are in the older look.

### 5.1 Cameras & devices: list and panel

- **Routes:** `/cameras` (Admin). Deep links `?q=`, `?cameraId=`,
  `?incidentId=`. Pictures: `cameras\`.
- **Package:** P1. **Size:** L (with 5.2 and 5.3). **Priority:** 1.
- **Status:** [x] done (`8bb9db2`; the phone columns in `57c968e`)
- **Done, with these changes:** the words of the fix below; a camera the
  Worker cannot report on reads "Status not known" (its chip "Not known",
  shown only when there is one); the toasts became page notices that clear
  after 12 seconds ("Main Gate is turned off." with Undo, "... was removed.
  Its past records stay."); the Offline chip includes Not responding; beside
  the panel at 1200-1599 px and on a phone the table leaves out "Watches
  for" and "Today" (the panel shows both); the sightings moved to
  Investigation, so the P9 test runs on the drawer. Report:
  `docs/ui/UI-5/UI-5-report.md`.

Problems found:

- Six number cards in technical words ("Database-backed stream records",
  "Fresh worker heartbeats", "Face pipelines", "Default-deny zone
  assignments").
- Status in capitals: NEVER, STALE, OFFLINE, ONLINE. Under it "no worker
  heartbeat recorded" or "stream offline; worker heartbeat 0s ago" (offline
  and "0s ago" at once). The help text for a new camera is "Start the
  VisionWorker and confirm that this exact camera name is loaded from the
  database."
- The place is repeated: "Office / Office / Office / Office" under the name,
  "Office / Office" and "Office" on the card, then four tiles Group,
  Building, Floor, Department. The connection state is on the screen up to
  six times.
- Seven actions are visible for the chosen camera: Camera Matches,
  Investigation, Disable, Edit Setup, Remove Camera, View all, Open alerts.
- The list is a column of cards: six cameras already need a scroll, no
  sorting. The filter "Face only" leaves out cameras that watch for both.
- The "Investigation" drawer repeats the detail and shows stored codes
  ("FaceMonitoring", "Database ID 3", "Observation / Unverified / Grant").
- Light theme: "Online" is 1.6:1, the detail line 1.5:1, the OFFLINE badge
  2.0:1 (needs 4.5:1). 74 texts are under 12 px.
- With no camera at all the list says "No cameras match these filters".
- **Defect:** `/cameras?cameraId=4` (an incident's "Open Camera") puts the
  stored name with its `[Group: ...]` part into the search box and the list
  then shows no camera. The top-bar search has the same effect
  (`/cameras?q=<stored name>`).
- Toast titles "VMS Directory", "VMS Registry Error", "VMS Action Failed";
  "Camera state toggled to Deactivated."
- The page has its own status rule (a fourth one in the app) and reads the
  database directly on every selection (1,000 access records and 500
  alerts), plus one person per row on every render.
- A 2,217-line inline `<style>` block; no shared component.

The fix:

- `PageHeader` "Cameras & devices" with one summary line ("6 cameras · 3
  online · 1 offline · 1 waiting for first picture · 1 turned off"),
  Refresh and "+ Add camera".
- Chips with counts: All, Online, Offline, Waiting, Turned off (only when
  there is one), Faces, Number plates. A search box on name and place. The
  role filter moves under "More filters".
- One `DataTable`: status pill ("Online", "Offline since 15:32", "Waiting
  for first picture", "Turned off"); camera name with its place under it;
  watches for; last picture (relative time, mono); sightings today (mono);
  Open and ⋯. Offline rows tinted. Sort by status, name, last picture.
- `DetailPanel` for the chosen camera: the latest picture
  (`EvidencePicture`) or "No picture yet"; one plain help line for the state
  (for example "This camera has not sent a picture yet. Check that it is
  switched on and that the Vision Worker is running (System › Health).");
  facts: watches for, address (masked with `CameraSourceUrl.Redact`),
  account (the password is never shown), picture size and frames per second
  when known. Actions: Test connection, Edit, Sightings. Under ⋯:
  Investigation, Turn off / Turn on, Remove. Role, direction, restricted
  area, card reader, door controller and preview window under a closed
  "More settings".
- The place line shows only the parts that are filled and differ, each
  once.
- "Investigation" becomes a `SideDrawer` with what the panel does not show:
  the linked incident with "Back to incident", the last six sightings (plate
  reads too), the last six alerts, and the links. No stored codes.
- First run: "No cameras yet" with "Add your first camera". No match:
  "No camera matches" with "Clear filters".
- The deep links open the camera by its Id and leave the search box empty.
- Enable / disable asks first ("Turn off Main Entrance? It stops watching
  until you turn it on again.").

Data needs: no schema change. Status from the shared helper. Sightings
today and the newest picture from the query the Live board already uses
(`GetLiveBoardQuery` camera facts). The drawer's sightings and alerts
through queries limited to that camera, read once when the camera is
chosen, not from the page's own database calls. "Added by / added on" from
the mockup has no source (there is no such column): leave it out. The
codec ("H.265") is never known: leave it out.

Keep:

- Search; filters by status, by what the camera watches for and by role;
  Reset; the count.
- The deep links `?q=`, `?cameraId=` (opens Investigation), `?incidentId=`
  (shows "Back to incident").
- Refresh. Add camera. Edit. Remove with a confirmation. Turn off / on.
- "Camera Matches" as "Sightings" (`/camera-matches?cameraId=[&incidentId=]`).
- Investigation: linked incident, configuration, recent sightings, related
  alerts, "Open alerts", "Back to incident", "Edit camera".
- Every fact shown today: source type, address (masked), group, building,
  floor, department, role, direction, restricted area, card reader, door
  controller, entry/exit source, preview window, last report, frames per
  second, picture size, reconnects, empty reads (the last four in a closed
  "Details" part of the panel).
- Admin only; SEC-1 credential rules (the address never carries the account).

### 5.2 Cameras: add and edit form, Scan network, Remove

- **Routes:** dialogs of `/cameras`. Pictures: `cameras\add-*`, `edit-*`,
  `remove-confirm`.
- **Package:** P1. **Priority:** 1. **Status:** [x] done (`8bb9db2`, with
  the page: the old wizard lived in the page file)
- **Owner's rehearsal notes (below):** package P4b. **Status:** [~] in progress (code done: `2d1e952`, `5b05b82`, `6392d6d`, `af31b9d`; TRIAL-8 ran the full suite at `ecebbbf`, 2,954 passed, 0 failed, and rehearsed the form, the dialog, Live and the alert; `README-TRIAL.md` sections 5 to 7 in `bbceaea`; left: screenshots, build, full suite)
- **Done, with these changes:** the words of the fix below; "Floor / Zone"
  became "Floor or zone"; a new camera's account starts empty (it said
  "admin"); a camera stored without a place gets none forced on an edit;
  Remove says "Its past records stay."

Problems found:

- "Register Camera" is a three-step wizard ("1. Connection", "2. Location",
  "3. Role & Pipeline") for one short form. In the light theme the dialog
  hides the whole page behind a white sheet, and the "CAMERA CONFIGURATION"
  label has a white bar through it.
- The connection type opens on "Local USB camera" (the PC's webcam); a site
  install adds network cameras.
- Words: "AI analysis pipeline", "Operational security role", "Configured
  direction", "ONVIF username", "Show preview window on host PC (Debug
  only)", "Formal Entry/Exit source (creates Access events)", "Restricted
  Area (default-deny zone)".
- Required fields are red as soon as the dialog opens. The close button is
  the letter "X". A click beside the dialog closes it and loses the typing.
- "Scan Network" messages are technical ("No ONVIF devices found via subnet
  probe. Type camera IP in Source field to scan directly.", "Scanning subnet
  for ONVIF profiles..."); its results are clickable `div`s.
- Save always tests the camera again, so a camera that is offline cannot be
  edited at all (not even its place).
- Editing rewrites the stored name `{name} [Group: .. | Bldg: .. | Floor: ..
  | Dept: ..]`. Records, health and control-room assignments are keyed by
  that name, so a rename orphans them. A camera stored without the bracket
  part gets invented values ("Unassigned", "Main Campus", "Ground",
  "General") on its first edit.
- Nothing stops `[`, `]`, `|` and `:` in a place field, although the name is
  parsed on them.
- Edit opens on step 1 and cannot move on until the camera is tested again.
- Remove: a confirmation box without a dialog role and without Undo.

The fix:

- One form in `Dialog`, "Add camera" / "Edit camera": Name; Connection
  (Network camera, the default, or USB camera); Address (or USB number);
  Account and Password ("The saved password is kept" on edit); Watches for
  (Faces / Number plates / Both); Building and Floor (required today, so
  they stay on the form); "Test connection" with a plain result. Closed
  "More settings": Group, Department, Role, Direction, Restricted area,
  Card reader, Door controller, "Counts as entry and exit", Turned on,
  Preview window on the server PC.
- Plain results for the test: "Connected. Picture 2688 x 1520.", "The
  camera did not answer. Check the address and that the PC can reach it.",
  "The camera refused the account or password.", "The camera answered but
  sent no picture. Try the other stream, or close other viewers.", "The
  address was not found on the camera (404).".
- Scan network stays: "Looking for cameras on this network…", "No camera
  answered. Type the camera's address instead.", "2 cameras found" with a
  real "Use this camera" button on each.
- Save tests the connection only when the connection fields changed (name,
  place, role and the rest save without a test). See decision D6.
- When the name or place changes, say so before saving: "New records will
  carry the new name. Give this camera to its control rooms again on Users
  & roles." No invented place values: empty parts are asked for.
- Refuse `[ ] | :` in name and place fields with a plain message.
- Errors appear at the field after the user leaves it or saves.
- Remove asks in `ConfirmDialog` and says what stays (past records).

Data needs: none. No schema change. (Keying records and assignments by
camera Id is the real cure for renames; it is on the backlog and needs the
owner: D7.)

Keep:

- Every field and rule: name; connection type; USB number; account and
  password with the saved password kept on edit; address (rtsp, http,
  https) or a plain IP address that is discovered first; the test (USB,
  network, discover); Scan network (ONVIF) and choosing a found camera;
  group, building, floor, department; watches for; direction; the seven
  roles with their extra fields (restricted area, card reader id, door
  controller id, entry/exit source); turned on; preview window; the role
  that switches "watches for" by itself; the server's validation.
- A new camera's address must pass the test before it is saved.
- Add, edit and remove stay audited as today.

Owner's notes (2026-12-12, rehearsal), package P4b. Nobody remembers an
`rtsp://` address:

- For a network camera the form asks **Brand** (Dahua · CP Plus · Hikvision
  · Not sure), **IP address**, **Channel** (1 by default; through a
  recorder, the camera's channel number on the recorder) and **Stream**
  (Main, best for faces · Sub). The app builds the address:
  - Dahua and CP Plus: `rtsp://<ip>:554/cam/realmonitor?channel=<c>&subtype=0`
    (Sub: `subtype=1`);
  - Hikvision: `rtsp://<ip>:554/Streaming/Channels/<c>01` (Sub: `<c>02`).
- The RTSP port (554) is under More settings. A link "Type the full address
  instead" opens the present Address field. USB cameras stay as they are.
- **Find on network** with a typed IP keeps today's ONVIF check. If ONVIF
  does not answer and a brand is chosen, the form fills the brand's address
  and says so. With "Not sure" it tries the Dahua path, then the Hikvision
  path, through the existing stream test with the typed account; it stops
  at the first that opens and names the brand that worked.
- Editing a camera whose stored address matches one of these patterns shows
  Brand, IP, Channel and Stream; any other address shows the full Address
  field.
- Only the built address is saved; the brand is not stored. The password
  never goes into the address (as today).
- The builder and the parser are pure helpers with tests (192.0.2.x
  addresses only).
- "Find on network" on an empty form leaves no red error under Address.

Built in P4b (`af31b9d`, tests `UiP4bTests`, `UiP1CamerasPageTests`): `CameraBrandAddress`
(Core) builds and parses; it reads an address as parts only when building
them gives the same text, so an edit never changes a stored address. A new
camera opens on "Not sure"; Test connection (and Save) with "Not sure" runs
the same Dahua-then-Hikvision search as Find on network (improvement: no
dead end without Find). The search stops at a refused account, not only at
the first that opens (Dahua locks an account after a few wrong tries). A
link leads back from the full address ("Choose the brand and IP instead").
The form shows the built address under the fields. On edit a Dahua-pattern
address shows "Dahua" (the brand is not stored; the hint says Dahua and CP
Plus share the address).

### 5.3 Top-bar status pill

- **Routes:** shell (`MainLayout`, `MonitoringStatusPolicy`). Every page.
- **Package:** P1. **Priority:** 1. **Status:** [x] done (`57c968e`)
- **Done, with these changes:** besides the words below: "N cameras not
  responding", "Camera reports are late", "No cameras assigned to you" (Live's
  badge only; the top bar reads unscoped, the same for every role), "All
  cameras turned off", "Recognition state not known", "Face recognition
  turned off", "Some face photos not loaded", "Recognition needs a restart",
  "Recognition not ready", "Records not available". "Offline" comes from the
  health banner's own check, so the pill, the banner, Cameras and Live
  agree; a camera that never sent a picture reads "1 camera waiting". The
  re-read after a change is a per-circuit `MonitoringStatusSignal`.

Problems found:

- The owner saw "No cameras configured" while a camera was registered. The
  rule says it only with zero cameras, but the pill is read every 30
  seconds, so it stays wrong for up to half a minute after the first camera
  is added (to confirm in Step 0).
- The words are technical: "Camera monitoring unavailable", "Monitoring
  worker unavailable", "Recognition gallery empty", "Identity review
  required", "Monitoring partly disabled".
- The pill has a policy of its own (`MonitoringStatusPolicy`). A test
  checks that it agrees with the shared UI-4b helper (`RecognitionState`,
  used by Overview's card and Live's footer) in three states only, and its
  camera part looks at the first camera that is not healthy with a rule of
  its own, not at the shared camera status.

The fix: the UI-4b helper stays the single source for "is recognition
working"; the camera part comes from the shared camera status (section 4);
the pill is read again at once after a camera is added, changed or
removed. Words that say how many and what: "All 5 cameras online", "1 camera
offline", "1 camera waiting", "No cameras yet", "Cameras are not being
watched" (the Vision Worker is not running), "No people enrolled yet",
"Some cameras turned off", "Status not known". The tooltip and the link to
System health stay.

Data needs: none.

Keep: the link to `system-health`; the 30-second refresh; the same label for
every role; the precedence of the states. `MonitoringStatusUiTests` pins
every wording and must be rewritten with the new words; the Entry and exit
page uses the same policy for its own empty state ("No access points
configured"), which stays correct.

### 5.4 People: list and panel

- **Routes:** `/persons` (everyone; a Viewer cannot add). Deep links `?q=`,
  `?tab=`, `?prefill=`, `?enroll=`, `?unknownId=`. Pictures: `people\`.
- **Package:** P2. **Size:** L. **Priority:** 1.
- **Status:** [x] done (d5b1c71, fe5f83c)

Problems found:

- **Slow:** with 1,000 enrolled people the page takes 5.2 seconds to open
  (0.45 s before the photo folders existed). It loads every person, reads
  every stored face vector to count them, asks the database once per
  person, lists the enrolment folder once per person and hashes one photo
  per person. Every filter and count is worked out again on each render.
- One tall card per person, ten per page, Previous / Next only, no columns,
  no sorting by column.
- The chosen person fills half the screen: four fact tiles, banners
  ("Identity profile is operational", "Active face samples are available to
  the recognition worker."), cards "IDENTITY RECORD / Profile Details" and
  "FACE PROFILE / Recognition Readiness" where four photos read "80%" and
  "Excellent" (the percentage is just photos x 20).
- Five number cards on every tab; at 390 px they fill the whole first
  screen.
- Tabs inside tabs: "Directory / Face Compare / Identity Review" under
  "People / Vehicles / Cards & tags".
- Words: "IDENTITY & ACCESS DIRECTORY", "People Directory", "Registered
  identity records", "Current identity profiles", "At least one face
  sample", "High-attention identities".
- A missing photo shows the site icon (the picture's fallback), not
  initials.
- No bulk actions. A person cannot be edited, made inactive or removed
  anywhere in the app (decision D2).
- A scoped Operator with nobody assigned reads "No people enrolled".
- Errors show exception text, for an Operator too ("SECURITY - face
  screening: ... (PersonId N, category) at 0.62").
- Five inline `<style>` blocks and a 3,667-line sheet, about a third of it
  unused.

The fix (the approved mockup is `PeopleTB`):

- `PageHeader` "People" with one summary line ("1,000 people · 988 ready
  for recognition · 12 need photos") and "+ Add person". Secondary header
  buttons "Compare a face" and "Records to fix (n)" (5.6).
- Chips with counts: All, Staff, Students, Visitors (the person types that
  exist), Need photos, Watchlist, Inactive. Search on name or ID number.
- `DataTable`: tick box (only when a bulk action exists); person (initials
  circle, name, ID number in mono; no face picture in the list); type;
  category pill (Watchlist red, VIP); face photos (count; amber "add more"
  under 3; "No photo" pill at 0); status; Open and ⋯. Watchlist rows
  tinted. Sort by name, type, photos. `Pager` "1–25 of 1,000", 25 / 50 /
  100.
- `DetailPanel` with small tabs Profile, Photos (n), Sightings, Access. One
  plain readiness line ("Ready for recognition", "Add at least one photo",
  "Works, but 3 or more photos recognise better"). Facts once. Actions:
  Add photos, and the ones decision D2 allows (Edit, Make inactive).
- "Last seen" in the panel (one read for one person). As a table column
  only if decision D8 gives it an index.
- `BulkBar` only with actions that exist for one person. Today there is
  none, so the tick boxes are left out until D2 is answered.
- Scoped account with nobody assigned: "No people are assigned to your
  account. Ask an administrator."
- Plain errors; the match score and the other person's name only for an
  Admin.

Data needs: paging in the query. New `GetPersonsPageQuery` (search, type,
category, status, needs-photos, sort, skip, take, scope) with the total,
and `GetPersonCountsQuery` for the chips; new `IFaceDatabase` methods in
all three implementations, following `SearchPersons` / `CountPersons`. The
photo count comes from a grouped count, not from loading the vectors. The
category comes from the watchlist tables (the Worker mirrors the folder
mark there); for the 25 rows of a page the folder mark may be read as a
check. No schema change. Report the load time with 1,000 people before and
after.

Keep:

- Deep links: `?q=`, `?tab=compare|review|duplicates|gallery`, `?prefill=`,
  `?enroll=` with `?unknownId=` (pinned by the tests of Unknown faces, All
  activity, Alerts, Overview and the top-bar search).
- Search; filters by type, category and status; sort by name, newest,
  number of photos, expiry date; Reset; the count.
- The panel's facts: type, status, photo count, valid until, ID number,
  category, the readiness banners' meaning (not ready, expired, watchlist),
  the face photos (`PersonFaceTemplates`, with "Remove" on a camera
  template for an Admin; `Rec1CameraTemplateUiTests` pins the exact tag).
- "View photo", "Add photos".
- Refresh. Add person disabled or absent for a Viewer.
- Scope: a scoped account sees only its people. `Sec1ScopeTests` and
  `Sec1AuthorizationTests` guards stay.

Built (2026-12-11, report `docs/ui/UI-6/UI-6-report.md`). The owner
approved four changes to this entry at Step 0:

1. No `BulkBar` and no tick boxes until D2 (section 3).
2. The header button reads "Records to fix" without a count; P3 adds it
   (5.6).
3. The old panel's "photo reused by another person" alert left the panel;
   the same check stays in Records to fix. "Same name or ID number" stays
   in the panel, found by one search for this person.
4. The new `ppl-` styles are in `Persons.razor.css`; the old inline
   `<style>` blocks that Compare, Records to fix and the enrolment form
   still use come out in P3.

What was built:

- The list reads one page (`GetPersonsPageQuery`) and the chip counts
  (`GetPersonCountsQuery`); the panel reads one person's last sightings
  and entries (`GetPersonActivityQuery`). New `IFaceDatabase` methods
  `GetPersonsPage`, `GetPersonTallies`, `GetRecentAccessLogsForPerson`
  in all three databases. No schema change.
- Load time of `/persons` with 1,000 people (scratch, Administrator):
  4.5 to 5.8 s before, 20 to 45 ms after (the first request 145 ms).
  "Compare a face" and "Records to fix" still read the whole gallery
  (about 4 s) when they open; P3 changes them.
- Chips: Type (All and the types that exist) and Show (Everyone, Need
  photos, Watchlist, VIP, Inactive, Expired; a choice nobody has is left
  out). Each chip counts what a click lists, crossed with the other group
  and the search. The old "Normal" category and "Active" status choices
  have no chip: Everyone lists them with the rest.
- Sort: column heads (Person, Type, Face photos) and a Sort list (Name,
  Type, Face photos, Newest, Expiry date). "Most face samples" became Face
  photos, fewest first (click again for most).
- The category and photo count come from the database rows the Worker
  writes when it loads the gallery (the old photo count had the same lag).
  Add photos still reads the category from the enrolment folder (SEC-1
  D14).
- "Inactive" covers any stored status other than Active.
- After an enrolment the account's scope is read again: an Operator saw
  the person just added only after a reload.
- An Operator's screening refusal reads "Face screening stopped this
  enrolment: a photo looks like a person who is already enrolled. Use other
  photos, or ask an administrator to check it."; the Administrator still
  sees the name and the score, and the audit keeps both.

### 5.4a People: edit, photos, inactive, remove

- **Routes:** `/persons` (the panel and the bulk bar). Pictures:
  `people-edit\`.
- **Package:** P5c (after P5a, before P5). **Size:** L. **Priority:** 1.
  Uses `BulkBar` (built in P5a).
- **Status:** [ ] todo

Owner's evening notes (2026-12-12, after TRIAL-8). The owner answered
decision D2: yes.

- **Edit:** name, ID number, type, valid until. **Category** (Normal, VIP,
  Watchlist) by an Admin only.
- **Photos:** an Admin removes any photo after a confirm. The person's
  templates are rebuilt by the existing pipeline. A person left with no
  photo reads "No photo".
- **Make inactive / active:** an inactive person is no longer named by the
  Worker (shown as Unknown). The record and history stay, and the person
  can be made active again.
- **Remove person:** Admin only, confirmed by typing the name. It deletes
  the photos, the templates, the enrolment folder and the person's
  sighting pictures, because the consent form promises deletion at once
  when consent is withdrawn. Old records keep the time and camera and read
  "Removed person".
- **BulkBar:** Make inactive / active (Admin). The tick boxes come back.
- **Audit:** every change is audited and scoped, through commands, with no
  schema change where the existing columns allow it.

**Step 0 is a stop.** This touches recognition, enrolment storage and
deletion. Before any code the session reads how the category is stored
today (it is read from the enrolment folder), whether the Worker already
skips an inactive person, how the templates are rebuilt and what deleting
must cover. Then it posts a one-screen design (commands, files moved or
deleted, what the Worker reloads, tests) and waits for the owner. Fable if
it is available.

### 5.5 People: Add person, Add photos, enrol from Unknown faces

- **Routes:** the dialog of `/persons`; `?enroll=<file>&unknownId=<id>`.
  Pictures: `people\add-person`, `add-photos`, `enrol-from-unknown`.
- **Package:** P3. **Size:** M (with 5.6). **Priority:** 1.
- **Status:** [x] done (`88b0f39`; the Photos tab `77158b3`)

Problems found:

- The form opens on Person Type **Student** (the owner wants Staff).
- A strip "1 Identity / 2 Classification / 3 Face Photos" looks like a
  wizard but is one form.
- The type list is Student, Faculty, Visitor, Staff. The visitor form
  accepts a host only when the type is Faculty or Employee, so nobody
  added here as Staff can host a visitor (decision D3).
- Words: "Display Name", "Registration / ID Number", "Security Category",
  "VIP - High Priority", "Blacklist - Alarm", "Save & Enroll",
  "Administrator override: enroll even if the face matches another enrolled
  person (audited)", "Source forensic snapshot" with a file name.
- No preview of the chosen photos, no success message after saving.
- An Operator cannot add photos to a VIP or watchlist person and is not
  told why.
- The enrol link opens the dialog for a Viewer too; Save then refuses.
- No Esc, no focus trap; a click beside the dialog loses the typing.

The fix: one form in `Dialog`. Name; ID number; Type (default **Staff**);
Category (Normal; VIP and Watchlist for an Admin); Photos (1 to 5, with
small previews of the chosen files and the rules in one line: "JPG, PNG or
BMP, up to 10 MB each, one face per photo"). The Admin's override box under
"More settings". Buttons Cancel and "Save". After saving: "Added.
Recognition uses the photos within a minute." "Add photos" is the same
dialog with the person's name as its title. From Unknown faces: the
snapshot through `EvidencePicture`, the suggested name and number kept, no
file name. A Viewer following the link sees the no-permission line, not the
form.

Data needs: none.

Keep: every field and rule (name and ID number required; 1 to 5 photos;
10 MB; jpg, png, bmp; the screening against enrolled faces; the Admin
override with its audit; VIP and watchlist for an Admin only); what the
handler sets (Active, valid 4 years); the prefill from Unknown faces
("Unidentified_MMdd_HHmm", "TEMP-...", type Visitor) and
`MarkUnknownEnrolledCommand` afterwards; the placeholder "e.g. STAFF-0042"
(`Trial1bSiteNameTests`).

Owner's notes for P3 (2026-12-11): the target is the mockup
`D:\CGTmp\ui-mockups\AddPersonTB.dc.html` with the rules above; the type is
**Staff** everywhere, also from Unknown faces (this replaces "type Visitor"
in the prefill above; no test pinned Visitor); D3 stays open, so the type
list and the visitor rules are unchanged. The owner added the person's
**Photos tab** to this package.

What was built (P3, 2026-12-12):

- One form in `Dialog` for Add person, Add photos (the person's name as its
  title) and enrol from Unknown faces: the five photo slots first (the
  camera photo first, through `EvidencePicture`), a preview and a plain
  check under each photo ("Face found", "No clear face", "More than one
  face", "Already enrolled?", "Not checked"), from the same screening the
  command runs again on Save; then Full name, ID number, Type, Valid until,
  Category, More settings (the Admin override). Cancel and Esc ask "Close
  without saving?" once something was typed or chosen. After saving, the
  line "Added. Recognition uses the photos within a minute." and the
  person opens in the panel (Add photos: the Photos tab).
- An Operator adding photos to a VIP or watchlist person is told why
  before Save. A Viewer following the enrol link sees: "That link adds a
  person from Unknown faces. Adding people needs an operator or
  administrator account."
- Photos tab (`PersonFaceTemplates`): "Face photos (n)", light square tiles
  of about 112 px with "Photo" or "Camera", the date and "Added by ...";
  Remove (Admin, camera photos) under the tile's ... menu with
  `ConfirmDialog`; "View photo" opens the larger photo in `Dialog` with
  Previous and Next; under 3 photos, "3 or more photos recognise better."
  with "Add photos" (only for an account that may add photos). The quality
  score is no longer shown on the tiles.

Where the mockup and the plan differ (the plan's rule was followed):

- Valid until is shown read-only with "4 years from today." (the handler
  sets it); the mockup has a date field.
- The button reads "Save" (mockup "Save & enrol").
- The placeholder stays "e.g. STAFF-0042" (mockup "e.g. STF-0042").
- Category: Normal, VIP, Watchlist for an Admin, with the red warning on
  Watchlist; an Operator sees Normal and "Only an administrator adds VIP or
  watchlist people."
- The checks under each photo are the real screening results, not three
  fixed pills.

Wording changes: "Display Name" -> "Full name"; "Registration / ID Number"
-> "ID number" ("Staff card, student or visitor number."); "Security
Category" -> "Category"; "VIP - High Priority" -> "VIP"; "Blacklist -
Alarm" -> "Watchlist" (still stored as Blacklist); "Save & Enroll" ->
"Save"; the override box -> "Save even if a photo looks like someone already
enrolled, for example a twin. Check the photos by eye first. Recorded in the
audit log."; "Source forensic snapshot" and the file name -> "From Unknown
faces: the photo from <camera> is already added."; the subtitle "Photos
first, then who the person is."; refusals in plain words ("No clear face
found. Use a front-facing photo taken from about 1 to 1.5 m, with the whole
head in the picture.", "That photo comes from a camera your account cannot
see.", "Your account may not save this. Ask an administrator."). The
command's own validation text is shown as it comes.

### 5.6 People: Compare a face, Records to fix

- **Routes:** `/persons?tab=compare`, `/persons?tab=review`. Pictures:
  `people\face-compare`, `identity-review`.
- **Package:** P3. **Priority:** 1. **Status:** [x] done (`88b0f39`)

Problems found:

- They are tabs inside tabs.
- Face Compare: "ONE-TO-GALLERY SCREENING", "Cosine similarity", "Strict
  screening threshold"; the raw score is shown to an Operator (the design
  guide shows it to an Admin only).
- Identity Review: "RECORD HYGIENE", "Duplicate Registration Groups",
  "Duplicate Exact-Name Groups", "Biometric conflicts remain blocked by
  R2.1 enrollment screening."; two of its lists show the first ten only;
  the only action is a click on a person.

The fix: both leave the tab row and open from the People header as views of
the same route (the deep links stay). "Compare a face": "Upload a photo to
see who it looks like among enrolled people." Result in words ("Looks like
Ayesha Khan", "No one enrolled looks like this"), the score for an Admin
only. "Records to fix": five plain lists with counts and paging (Need
photos, Expired, Same ID number twice, Same name twice, Same photo twice),
each row opens the person.

Data needs: "Need photos" and "Expired" come from the new paged query
(5.4). The duplicate lists keep their present source.

From P2 (2026-12-11): both views already open from the People header and
come back with "Back to people"; their old markup and inline `<style>`
blocks wait for this package. The header button gets its count here
("Records to fix (n)"). "Same photo twice" is the only place that now
shows a photo reused by another person (the panel's alert left in P2).

Keep: who may use Compare (`CanUseFaceCompare`: Admin and Operator; the
three guards `Sec1AuthorizationTests` checks); the screening service call;
`?prefill=` with `?unknownId=`; every list of the review; the deep link
`/persons?tab=gallery`, now the list view (`ViewList = "gallery"`, pinned by
`Ui4OverviewPageTests` in place of `ToolTabClass("gallery")`).

What was built (P3, 2026-12-12):

- Compare a face: "The photo" and "Who it looks like" side by side; the
  answer "Looks like <name>" (at the screening threshold), "Might be
  <name>" (near), or "No one enrolled looks like this."; the score line
  ("Match score ... Only administrators see this score.") for an Admin
  only. A camera photo from Unknown faces (`?prefill=` with `?unknownId=`)
  is compared at once.
- Records to fix: five boxes with counts and `Pager` (Need photos,
  Expired, Same ID number twice, Same name twice, Same photo twice); each
  name opens the person. The header button reads "Records to fix (n)"
  (people needing photos, expired, and ID numbers and names used twice;
  photos used twice are counted when the view opens).
- Data: the duplicate lists come from a new `GetPersonDuplicatesQuery`
  (scoped, over `GetPersons`; no `IFaceDatabase` change). The whole gallery
  (`GetPersonsQuery`) is no longer read; the stored-photo fingerprints are
  read only when Records to fix opens.
- The old inline `<style>` blocks and the UI-T enrolment sheet are gone:
  `Persons.razor.css` is the P2 block plus a P3 block, tokens only.

Wording changes: "ONE-TO-GALLERY SCREENING", "Cosine similarity" and
"Strict screening threshold" -> the words above; "RECORD HYGIENE",
"Duplicate Registration Groups" and "Duplicate Exact-Name Groups" -> "Records
to fix", "Same ID number twice", "Same name twice"; "Biometric conflicts
remain blocked by R2.1 enrollment screening." -> "Records that may need a
look. Nothing here changes a record: open a person to check."

### 5.7 Sign-in, change password, first run

- **Routes:** `/login`, `/change-password`. Pictures: `sign-in\`.
- **Package:** P0. **Size:** S. **Priority:** 1.
- **Status:** [x] done (`408217a`). Words now: browser titles "Sign in -
  CampusGuard" and "Change password - CampusGuard"; under "CampusGuard AI"
  the site's name when `Dashboard:SiteName` is set, otherwise nothing
  (`DashboardSettings.SignInSiteLine`; the sidebar keeps its default name);
  every refusal says "The username or password is not right." (still the
  one constant, `AccountSignIn.InvalidCredentials`). The lockout, rate
  limit and throttle messages are unchanged. Pictures: `after\sign-in\`,
  `after\change-password\`.

Already in the new look (UI-T), and its words were set for the trial in
UI-T-B2 (`UiTLookTests` holds "Console Gateway", "Enter your login ID." and
the security notice). Left:

- The browser titles are "CampusGuard AI - Secure Gateway" and "CampusGuard
  AI - Reset Credentials". Say "Sign in" and "Change password".
- "Console Gateway" under the name and "Invalid credentials" after a failed
  sign-in are not a guard's words (decision D17; unchanged until answered).

Data needs: none.

Keep every rule of "Login hardening" in `CLAUDE.md`: one public message for
every refusal (`AccountPasswords.InvalidCredentials`), the lockout and the
rate limit, the forced change of a weak or temporary password, the
antiforgery token.

### 5.8 Small pages and shared boxes

- **Routes:** `/not-found`, `/Error`, `/coming-soon/{ModuleName}`,
  `/no-access`; the reconnect box, the toasts, the page error card.
  Pictures: `small-pages\`.
- **Package:** P0. **Size:** S. **Priority:** 3 (done early because it is
  small and every user can meet these pages).
- **Status:** [x] done (`68c863d` Not found, Error, Coming soon removed;
  `6fb8e6d` reconnect box; `c35bc97` toasts; `b9f5476` the title's focus
  box). Pictures: `after\small-pages\`, `after\reconnect\`, `after\toasts\`,
  `after\title-focus\`. What changed from the entry, and why:
  - Reconnect box: the older sheets switch every animation off with
    `!important`, and the stock box started at opacity 0 and waited for a
    fade-in that never ran, so it was never seen at all (the page only went
    dark). It is now drawn without any animation, and a still mark (device
    tone) replaces the spinning rings. Words: "Connection lost. Trying
    again…", "Connection lost. Next try in N s…" (Blazor keeps the first
    state's class while it retries: only this line shows then), "Could not
    reconnect. Reload the page." with Retry and "Reload the page", "This page
    was paused by the server. Resume to carry on." with Resume, "Could not
    resume. Reload the page." The box takes no focus ring when the browser
    focuses it on opening; its buttons keep theirs.
  - Error: the request number is in the page the server draws first. The
    routes are interactive for the whole app, so once the page goes live it
    has no request to number and the line is not shown (as before). Making
    it stay needs persisted component state; left out as not worth it.
  - Toasts: no page raises a toast that a scratch run can trigger safely
    (they follow an ANPR tool, a card or a password change), so the
    pictures show the four kinds drawn with the component's own markup;
    a render test covers the component itself.
  - The page error card inside the layout ("Something went wrong on this
    page") was not in "The fix" and is unchanged; it goes with P4 (5.9).

Problems found:

- Not found: a bare "Not Found" heading, no way back.
- Error: the stock template with "Development Mode" and
  `ASPNETCORE_ENVIRONMENT`.
- Coming soon: nothing links to it; it echoes any text from the address as
  a "module" name and speaks of an "enterprise VMS roadmap".
- Reconnect box: stock white box (white in the dark theme too), "Rejoining
  the server...".
- Toasts: dark colours written inline, text characters as icons, a "×"
  without a name, no `role="status"`.
- On every page the title gets a blue focus box after the user moves to the
  page (`FocusOnNavigate` focuses the `h1`; nothing hides the outline of
  that programmatic focus). Seen on Overview, People, Vehicles, Cards &
  tags, Incidents, Attendance, Daily reports and Trends.

The fix: the title keeps the focus (screen readers need it) but shows no
box when the focus was set by the app (one rule in the shell sheet). Not
found and Error get `PageHeader`, one plain line and "Go to
Live" (Error keeps the request number in small print for support, and no
development text). Coming soon is deleted (decision D11). The reconnect box
uses the tokens and says "Connection lost. Trying again…" / "Could not
reconnect. Reload the page." with a Reload button. Toasts on the tokens.

Data needs: none.

Keep: the routes `/not-found` and `/Error` and how they are reached
(`UseStatusCodePagesWithReExecute`, `UseExceptionHandler`); the no-access
page as it is (pinned by `Ui4SmallFixesTests`); the four toast kinds; the
reconnect box's Retry and Resume. `Ui1NavigationModelTests` lists the
route `/coming-soon/{ModuleName}` twice: update it when the page goes.

### 5.9 Shell leftovers

- **Routes:** every page (`MainLayout`, `HealthBanner`, the alert drawer).
  Pictures: `shell\`.
- **Package:** P4. **Size:** S. **Priority:** 2.
- **Status:** [x] done (`cc3cb4e`)

Problems found:

- The search box says "Search people, vehicles, alerts or devices" but does
  not search alerts; "vehicles" means watchlist plates only; a vehicle
  result opens Vehicles with no filter; a camera result sends an Operator
  or a Viewer to a page they may not open; a failed search looks empty.
- The alert drawer is headed "Alerts" but lists recent activity; its rows
  cannot be clicked.
- The clock shows a fixed "PKT".
- The health banner's certificate line shows a certificate thumbprint and
  "docs/DEPLOYMENT.md".
- The version is on the screen twice (under the menu and in the footer).
- The page error card in the layout ("Something went wrong on this page",
  `MainLayout`'s `ErrorBoundary`) has the older look and a text character
  as its icon (moved here from P0, 2026-12-11). Give it the tokens and the
  words of 5.8's Error page; keep "Retry page" (`RecoverError`).

The fix: the placeholder says what is searched ("Search people, plates,
cameras or cards"); each result goes to a page the role can open, with the
record chosen (Vehicles reads `?plate=` after P6; a camera result opens
Live for a non-Admin); a failed search says so. The drawer is headed
"Recent activity" and each row opens its record. The certificate line says
"The HTTPS certificate runs out on 14 Jan 2027 (20 days). Ask the
administrator to renew it." One version line.

Data needs: none.

Keep: everything `Ui1ShellContractTests` and `DemoDashboardUiContractTests`
hold (the search with its results, the status link, the bell and its count,
the drawer's order, the account menu with Change password and Sign out, the
greetings, the "Go to page" key); those two tests pin the placeholder and
"PKT" and are updated with the words. The banner's rules and chime
(`Ops2HealthWatchTests`, `Ui4bPolishTests`).

Done (P4, `cc3cb4e`; tests `UiP4ShellTests`): signed out, no status pill and
no bell (the owner's note in 5.10). Search: the hint as above; the result
kinds read Person, Plate, Camera, Card; a result the role may not open goes
to Live (camera) or the account's first page; a plate result carries
`?plate=` (Vehicles reads it from P6); a failed search says "The search did
not work. Try again in a moment." and is logged. The drawer is headed
"Recent activity", its list "Latest records", and each row links to
`/activity?record=F12` (or `V7`), where All activity opens that record's
details while its list holds it (improvement: the record's own tab takes
over in P5/P10). The row colours use `is-threat` / `is-check` / `is-ok`
(the older sheets repainted "critical", "success" and "-card-header": a
filled card with a white strip). The clock shows the server's zone: "PKT"
in Pakistan, otherwise "UTC+n" (title: the zone's full name). The footer
drops "Version" (the menu keeps "v1.0.0 · NextGenZ"). The page error card
uses the Error page's title and "This page could not be shown. Retry it or
go on from the menu. If it keeps happening, tell the administrator.", an
outline icon, and keeps "Retry page". Not seen in a browser: the error card
(no page fails on demand) and the certificate line (HTTPS is off on scratch
runs); both are tested in code. Pictures: `shell\`, `signed-out\`.

Wording changes: "Search people, vehicles, alerts or devices" -> "Search
people, plates, cameras or cards"; drawer "Alerts" -> "Recent activity" (its
list "Recent activity" -> "Latest records"); "Vehicle" / "Credential" ->
"Plate" / "Card" on results; "The HTTPS certificate <thumbprint> expires on
... Renew it before then (docs/DEPLOYMENT.md, HTTPS)." -> "The HTTPS
certificate runs out on 14 Jan 2027 (20 days). Ask the administrator to
renew it." ("ran out on" once expired); "Something went wrong on this page"
-> "Something went wrong".

### 5.10 Redesigned pages: follow-ups

- **Routes:** `/`, `/live`, `/activity`, `/alerts` (+ `?view=delivery`),
  `/unknowns`; the owner's notes add the camera form on `/cameras` and the
  signed-out pages (`/login`). Pictures: `overview\`, `live\`, `activity\`,
  `alerts\`, `unknowns\`.
- **Package:** P4. **Size:** M (was S; the owner's All activity notes). **Priority:** 2.
- **Status:** [x] done (`468b43e` All activity, `1413c20` camera
  form, `cc3cb4e` signed out, `7c1c08c` People, `8b12777` and `866510e` Alerts
  sightings; the camera template dialog moved to P4b)
- **Owner's rehearsal notes (below):** package P4b. **Status:** [~] in progress (code done: `2d1e952`, `5b05b82`, `6392d6d`, `af31b9d`; TRIAL-8 ran the full suite at `ecebbbf`, 2,954 passed, 0 failed, and rehearsed the form, the dialog, Live and the alert; `README-TRIAL.md` sections 5 to 7 in `bbceaea`; left: screenshots, build, full suite)

These pass the standard. What is left is in the audit under each page; the
known items:

- Alerts: the older shared list of grouped sightings
  (`AlertObservationList`) shows "Observation #12 · 10:42:07.123 · Unknown
  · Review", "Evidence reference: <file>" and "Review/enrollment record
  #5". Plain words and `EvidencePicture`; its two render tests
  (`UnknownAlertGroupingLifecycleTests`, `ReviewEvidenceRetrievalTests`) are
  updated.
- Unknown faces links to `/incidents?cameraId=<name>`, which Incidents
  ignores; fixed in P8.
- Overview's "Open daily report" must land on a real report (P0, then P11).
- The camera template dialog ("Add face as template", used by Unknown faces
  and Camera sightings) has fixed dark colours and no light variant; moved
  to `Dialog` and the tokens (`Rec1CameraTemplateUiTests` pins its words).
- Owner's note (2026-12-11), the camera form (P1): on a new camera the
  error "Type the camera's name." shows in red as soon as the form opens.
  An error shows only after Save, Test or leaving the field (the rule of
  `Field` in section 3).
- Owner's note (2026-12-11), signed out: the sign-in page shows the top bar
  with the camera status pill. A signed-out page shows no status at all
  (no pill, no camera or Worker state).

**All activity (`/activity`): the owner's notes of 2026-12-11.** Plan text
only; built in P4. P4 already comes right after P3 in the package table and
stays there, ahead of Camera sightings (P5), because a guard opens this page
every day; with these notes P4 grows from S to M.

- **Rows, not cards.** One sighting takes one big card today, so a 1366 x
  768 screen shows only three. The default view becomes a `DataTable` (36 px
  rows, newest first): time · name or "Unknown person" · camera · result
  (a pill) · one action, with the snapshot as a small `EvidencePicture`
  thumbnail in the name cell. The cards may stay as a second view (a header
  button "Cards"), not as the default. Paging and the "Show" count stay as
  they work today (the page shows a window and says so); the live push and
  Pause keep adding rows on top.
- **No empty "Access records" box.** It takes half the page while it is
  empty. When no door terminal, barrier or card reader exists, the page
  shows one quiet line instead ("Entry and exit records appear here when a
  door terminal, barrier or card reader is connected."), not the box. The
  box comes back when such a device exists.
- **Only device kinds that exist.** The chips "Face terminals / ANPR / Card
  readers: none connected yet" are noise where those devices do not exist.
  Show a device chip only for a kind the site has (cameras always; the
  others when at least one is configured), with its count. This replaces
  the disabled chips with "none connected yet" (`ActivityView.NotConnectedNote`);
  the test that pins that note is updated.
- **Direction and actions.** Every card repeats "Direction: Entry" and a
  "Create incident" button. Direction is shown only where it means
  something: an entry/exit record or a camera whose role sets a direction
  (a gate camera), never as a default "Entry" on an observation. "Create
  incident" (and the other less used actions) go under ⋯ (`MoreMenu`); the
  one visible action is "Open" (the record, in its own page).
- **The three tabs.** "Latest records" (`/activity`), "Entry and exit"
  (`/entry-exit`) and "Camera sightings" (`/camera-matches`) overlap today:
  the first repeats the other two. They stay three routes (deep links, roles
  and the palette's former names depend on them) but each gets one job:
  - **Latest records** = what just happened, everywhere: one table of every
    kind (sightings, entries and exits, plate reads), with chips that carry
    the counts and only the kinds the site has. It shows no details of its
    own: a row's "Open" goes to the record's own tab with the record chosen
    (a query-string link those pages read; Camera sightings gets it in P5,
    Entry and exit in P10).
  - **Camera sightings** = check a sighting: search and review over a date
    range, the detail panel with the snapshot, enrol, the template dialog
    and the incident link. Its tab name stays.
  - **Entry and exit** = who came in and went out through a door, barrier
    or card reader, with direction and "inside now". At a site with cameras
    only it says what hardware it needs (D13) and the Latest records chips
    leave the kind out.
  If the owner prefers fewer tabs, the first to go is "Entry and exit" at a
  camera-only site (hidden in the tab row while no such device exists); this
  needs the owner's yes (D13 keeps it today).

Keep: everything; these pages change only where listed.

Owner's notes (2026-12-12, the P4 brief), built in P4:

- People, right after a save: photo files exist but no face template yet
  -> "Photo saved · getting ready (about a minute)", neutral, not amber;
  "No photo" stays for a person with no photo file. No schema change.
- Photos tab: a tile's date wraps to two lines ("11 Dec / 2026"); use
  "11 Dec" when the year is the current one.

Done in P4:

- All activity (`468b43e`, tests `Ui2ActivityPageTests`,
  `Ui2ActivityLiveTests`): one `DataTable` "Latest records" (both lists
  merged, newest first, one Show count), 36 px rows: time · name or plate
  with a small `EvidencePicture` (new `Small` size) · device · outcome pill ·
  "Open" and ⋯ (`MoreMenu`: Open person, Review unknown faces, Create
  incident ... as the role allows). Cards stay as a second view (Rows /
  Cards). Device chips only for kinds the site has (cameras always); a kind
  only outside the account's area is a disabled chip "none in your area".
  Without a door terminal, barrier or card reader the page shows the quiet
  line instead of the Access records box. Direction only on an entry/exit
  record, a plate read or a camera whose role sets a direction. "Open"
  opens the record's details drawer on this page until Camera sightings
  (P5) and Entry and exit (P10) read a chosen record from a link
  (improvement: keeps the Admin's decision and score and every link
  meanwhile). The browser key is `campusguard.activity.v2` (the old
  "compact" view reads as rows). Pictures: `activity\`.
- Camera form (`1413c20`, test in `UiP1CamerasPageTests`): an error shows
  only after the person typed, saved, tested or left a field they changed.
  Pictures: `camera-form\`.
- Signed out (`cc3cb4e`): no pill and no bell. Pictures: `signed-out\`.
- People (`7c1c08c`, `UiP4PeopleTests`): the panel reads the chosen
  person's photo files with the Photos tab's own query (same scope rule)
  only when the person has no template; the note is the line above, the
  chosen row's cell says "Getting ready" (neutral) and the Photos tab counts
  the files. Other rows keep "No photo" until chosen (the list query knows
  templates only). Tile dates "11 Dec" this year, "03 Jun 2025" before.
  Pictures: `people-getting-ready\`, `photos-tab\`.
- Alerts (`8b12777`, `866510e`, `UiP4AlertsTests`; the two render tests
  updated, their render services get a no-script stub): the
  grouped sightings read "3 sightings · Unknown person", "First 12 Dec,
  12:17:12 · latest ...", each row a small `EvidencePicture`, the time,
  "Unknown person" or "Identity not confirmed" (a decision only when it is
  not the usual review), "Open photo", "Open clip", "No photo kept", "Kept
  in Unknown faces"; pager "Previous sightings / Next sightings". Pictures:
  `alerts\`.
- Left: the camera template dialog (`Dialog` and the tokens,
  `Rec1CameraTemplateUiTests` pins its words), moved to P4b; the Unknown
  faces and Overview items stay with P8 and P11 as listed.

Wording changes: All activity "Observations" / "Access records" -> one
"Latest records"; "Compact" / "Cards" -> "Rows" / "Cards"; chip "ANPR" ->
"Plate cameras"; device kind "ANPR camera" -> "Number-plate camera";
"Record" "Observation" / "Access record" -> "Camera sighting", "Plate read",
"Entry or exit record";
"Face terminals / ANPR / Card readers: none connected yet" -> no chip (or
"none in your area"); empty table "No records yet." + "They appear here as
soon as a camera sees someone or reads a number plate."; Alerts "Observation
#12 · 10:42:07.123 · Unknown · Review" -> "10:42:07 Unknown person",
"Observations" -> "sightings", "Identity unverified" -> "Identity not
confirmed", "Open face evidence" -> "Open photo", "Open evidence clip" ->
"Open clip", "Evidence unavailable" -> "No photo kept", "Evidence reference:
<file> · Preview unavailable for this category" -> "No preview for this
photo", "Review/enrollment record #5" -> "Kept in Unknown faces".

Owner's notes (2026-12-12, rehearsal), package P4b:

- **The camera template dialog** ("Add face as template", the P4 leftover)
  moves to `Dialog` and the tokens, light and dark. Owner's decision: when
  the quality check lists a problem (for example "The face is turned too
  far to the side"), **Add is off**; the reason shows with one line:
  "Choose a picture where the face looks at the camera." Admin only, exactly
  once, as today; `Rec1CameraTemplateUiTests` keeps its rule.
- **Live, "Needs attention":** a camera that was not answering showed "All
  clear. Nothing needs attention right now." while the pill said "1 camera
  not responding". Each camera that is not answering gets a line ("Test
  Gate is not answering since 13:53") with "Open camera". "All clear" only
  when nothing at all needs attention. Same camera status as the pill; how
  it is worked out does not change.
- **"Enrolment check" alert:** a photo refused because no face was found
  raised an alert whose "What to do now" steps talk about a duplicate face.
  The steps follow the refusal's reason: no face or no clear face -> "The
  photo was not saved. Take a new photo from 1 to 1.5 m, head and
  shoulders."; a possible duplicate -> the present steps. Wording only:
  when and whether the alert is raised does not change.

Built in P4b: template dialog `6392d6d` (Cancel added beside Add); Live
`5b05b82` (improvements: a camera waiting for its first picture also gets a
line, as the pill counts it; an offline camera's line opens that camera too;
the count's colour follows the most serious line); enrolment steps
`2d1e952` (improvement: a face check that could not run gets its own steps,
"The face check could not run, so the photo was not compared with the people
on record.", instead of the duplicate steps; each list ends with an
Acknowledge step like the others).

### 5.10a Unknown faces: review

- **Routes:** `/unknowns` (deep links `?prefill=`, `?unknownId=` on the
  enrol form). Pictures: `unknowns\`.
- **Package:** P5a. **Size:** M. **Priority:** 1. Builds `BulkBar`
  (section 3).
- **Status:** [ ] todo (the watchlist part of the evening notes is done:
  WATCH-1, 2026-12-12; the items below are marked)

Owner's notes (2026-12-12, rehearsal): the owner could not find the
buttons.

- **Pictures:** the face and the whole camera frame side by side and large.
  A click opens either full size in `Dialog`, with previous and next. The
  small "Face / Whole frame" toggle goes.
- **One action bar** at the top of the panel, always in view (sticky):
  **Enrol** (the main action), **Same as someone on record**, **Dismiss**;
  under ⋯: Flag for security, Compare face, Camera sightings (today's
  "Camera matches" link), Add as template (Admin). The four big option
  cards and the three loose buttons at the bottom go. The note becomes a
  closed "+ Add a note".
- **Cards:** picture, camera and time only. No "TO REVIEW" on every card
  (the chip above already says it). No "Record No. 103" in the panel;
  "Today 14:16" is enough.
- **Repeats:** one person sitting in view filled 103 cards in 20 minutes.
  Captures from the same camera less than 10 seconds apart are one card
  ("24 pictures · 14:13–14:16"); the card opens to show each picture. This
  groups by time, not by face: the words never say "same person", and no
  face matching is added.
- **Selecting:** when a card is ticked, a bar appears ("12 selected ·
  Dismiss · Flag · Clear"). Ticking a group card ticks all its pictures.
- **Keyboard:** the arrow keys move to the next or previous card, E opens
  Enrol, D dismisses; not while the focus is in a text field. A short
  "Keys" hint sits in the page header.

Owner's evening notes (2026-12-12, after TRIAL-8): a watchlist sighting
must stand out at once. On All activity a watchlist card differed from an
unknown one only by a pink header next to a peach one.

- **Colours by meaning, the same on every page** (All activity rows and
  cards, Live, Camera sightings, Alerts): Watchlist strong red, with a
  solid red left bar, a red outline and a red "WATCHLIST" pill; Recognised
  green; VIP purple; **Unknown person neutral grey** (unknown is normal at
  a mall, so amber goes; amber stays only for "Needs a look"). One rule in
  `DESIGN-GUIDE.md`, with one helper.
  - [x] All activity (rows and cards), Live, Alerts list and detail, light
    and dark; the rule in `DESIGN-GUIDE.md` ("Colours by meaning"), the
    helper `Meanings` (WATCH-1).
  - [ ] Camera sightings (old page): with its redesign in P5.
- **A watchlist alert not yet acknowledged:** its record stays pinned at
  the top of All activity and Live in a red "Needs action" strip until it
  is acknowledged, and a red strip under the top bar on every page reads
  "Watchlist: Attique at Test Gate, 16:18 · Open alert".
  - [x] The red strip under the top bar on every signed-in page, from the
    bell's count and scope; more than one: "2 watchlist alerts not
    acknowledged · Open alerts"; it goes after the acknowledgement
    (WATCH-1).
  - [x] Live "Needs attention": an open watchlist alert is the first line,
    red (WATCH-1).
  - [ ] The pinned "Needs action" block at the top of All activity and Live.
- [ ] **Sound:** a short sound on Live and All activity when a watchlist
  sighting arrives, with a speaker button to switch it off (remembered in
  this browser). Browsers play sound only after a click on the page, so the
  button also turns it on.
- [x] Rows view: the watchlist row is tinted red with the red bar (WATCH-1).

Keep: every status chip and count, the camera filter, every decision and
its audit, enrol with `?prefill=` and `?unknownId=`, the scopes, the links
to Camera sightings and Compare face.

### 5.11 Camera sightings

- **Routes:** `/camera-matches` (everyone). Deep links `?cameraId=`,
  `?incidentId=`. Pictures: `camera-matches\`.
- **Package:** P5. **Size:** L. **Priority:** 2.
- **Status:** [ ] todo (with the owner's rehearsal notes below)

Problems found:

- Three names: the menu says "Camera sightings", the page "Camera
  Observation Review", other pages' buttons "Camera Matches".
- Five number cards; four of them are counted inside the newest 250 rows,
  not the day ("Known Candidates / Enrolled identity proposed", "Average
  Confidence / Today observations").
- **History cannot be reached:** the list is the newest 250 sightings. An
  earlier date shows only what is left of that day inside the window.
- Tall cards, ten per page; the detail has three tabs of its own ("Access
  Context", "Snapshots & Clips", "Technical") with file names, the stored
  camera name and an "Event ID".
- Words: "Decision reason", "Credential Verification", "Liveness",
  "Gallery coverage incomplete", "UNKNOWN IDENTITY", "No enrolled identity
  reached the configured match threshold."
- The raw match percentage is shown to every role.
- Up to five actions at once.
- Light theme: the chosen card is dark navy with dark text on it (the name
  cannot be read). At 1366 px the filter boxes are cut off ("All
  Identitie", "All Statuse", "All Confide") and the camera filter is half
  hidden behind the time box.
- Direction reads "ENTRY" for a camera with no direction. For an old row
  with no stored picture the page takes the nearest file in time (a guess).
- Every 10 seconds (5 if chosen) it reads the whole day, every person and
  checks a file per row.
- The picture and clip viewers have no dialog role.
- The incident strip reads the incident without the scope check.
- A 2,357-line sheet plus a 1,698-line global sheet only for this page.

The fix: `PageHeader` "Camera sightings" with the summary line for the
chosen day (from a count query: "212 sightings today · 31 unknown · 2
watchlist") and the Live / paused mark. Chips with counts: All, Known,
Unknown, Watchlist, Needs a look; a date, a camera select and search.
`DataTable` (time, camera, person with a small `EvidencePicture`, result
pill, match for an Admin) with `Pager` over the chosen day. `DetailPanel`:
the capture and the enrolled photo side by side, who, where, when, one
plain reason line; actions "Create incident", "Open person"; under ⋯ "Play
clip" and "Add as template" (Admin). A closed "Details" for an Admin holds
the event number, file names, the stored camera name and the liveness
value. The "Camera Health" block goes (Cameras and System health have it).
New sightings still arrive live. An empty direction shows no direction; a
row with no stored picture says "No picture stored".

Data needs: a paged query for one day (camera, result, search, skip, take,
scope) with the counts for the chips; a paged variant of
`GetAccessLogsInRange` in all three implementations. No schema change. The
incident is read through the scoped query.

Keep:

- `?cameraId=`, `?incidentId=` with "Back to incident"; "Create incident"
  (`/incidents?accessLogId=..&personId=..&cameraId=..`).
- Filters: date, from and to time, camera, identity (known, unknown, VIP,
  watchlist), status, minimum match (for an Admin), search; the four sort
  orders; Reset.
- Live updates through `LiveEventFeed` and the auto-refresh switch with its
  interval (at least 10 seconds).
- View capture, view profile photo, play clip, "Add as template" (Admin,
  exactly once, `Rec1CameraTemplateUiTests`).
- The outcome rule (`CameraMatchOutcome.Classify`) and its badges; a
  revoked grant is never shown as verified; an expired picture says
  "removed by the retention rule" and is never guessed.
- This is the page most tests pin (`CameraObservationDemoPolishUiContractTests`,
  `CameraObservationReviewUiContractTests`, `CameraMatchOutcomeTests`,
  `GalleryCoverageDecisionTests`, `HistoricalAuthorityProjectionTests`,
  `Sec1RetentionTests`): they hold old words and private member names.
  Rewrite them against the new helpers and keep each rule they protect.

Owner's notes (2026-12-12, rehearsal), built in P5 with the fix above:

- The detail shows the capture, **the whole frame** and the enrolled photo
  side by side.
- **Visits:** the sightings of one known person at one camera less than 2
  minutes apart read as one row ("Atique · 14:02–14:04 · 3 sightings") that
  opens to its sightings. Unknown sightings follow the 10-second rule of
  5.10a. The pager counts sightings.
- "Play clip" is under ⋯ only when a clip exists. Buttons that cannot work
  are hidden, not greyed.
- **Match in plain words, Admin only:** "Not close enough (40%; needs 55%)"
  or "Match 78%".
- A known person's row and detail get "Person history" (5.11a).

### 5.11a Person history

- **Route:** under People, for example `/persons/{id}/history`. Opened from
  the People panel's Sightings tab ("Open full history") and from Camera
  sightings. Mockup: `D:\CGTmp\ui-mockups\PersonHistoryTB.dc.html`.
  Pictures: `person-history\`.
- **Package:** P5b (right after P5). **Size:** M. **Priority:** 2.
- **Status:** [ ] todo

Owner's notes (2026-12-12, rehearsal): where one enrolled person was seen,
with filters.

- **Who may open it:** the same roles and scope that may see the person's
  sightings today. Enrolled people only; no history for unknown faces. If
  the audit log can record a view with the existing command, record
  "Viewed the history of <person>"; if it cannot without a schema change,
  leave it out and mark it "needs owner".
- **Filters:** Today · Yesterday · Last 7 days, From and To, building,
  camera, "Entry and exit only" (cameras with a direction), and chips All /
  Recognised / Needs a look.
- **Summary:** first seen, last seen, the time between them ("between first
  and last sighting", never "time inside") and the number of places.
- **The day as a timeline:** repeats at one camera grouped ("Room 3
  corridor ×5, 09:31–10:22"); a gap line when nothing was seen for over 30
  minutes ("1 h 48 min with no sighting"); earlier days closed.
- **The detail:** the picture and the enrolled photo, the match for an
  Admin, "Open in Camera sightings" and "Create incident".

Data needs: a paged query by person and date range, in all three
`IFaceDatabase` implementations with the existing patterns. No schema
change. Never invent data: a camera with no building says "No building
set". The rules (grouping, gaps, who may open) are pure helpers with tests.

### 5.12 Vehicles

- **Routes:** `/vehicles` (everyone; an Admin manages). Pictures:
  `vehicles\`.
- **Package:** P6. **Size:** L. **Priority:** 2.
- **Status:** [ ] todo

Problems found:

- "Vehicle Operations"; six number cards whose second lines are cut off at
  1366 px ("Latest scoped AN…", "University-mana…"). Four of them are
  counted inside the newest 50 plate reads, so "Detected today" is wrong
  after 50 reads.
- Four tabs inside the tab row ("Live Detections", "Recent Search",
  "Registered Vehicles", "Plate Watchlist"). "Recent Search" searches the
  same 50 reads, not the history.
- Every card carries "Stored decision: Observed · Passive plate observation
  — no access authority". The read percentage is shown to every role; the
  camera shows as "Group: ... | Bldg: ...".
- The page reloads every 3 seconds (a scoped account reads 500 rows each
  time).
- `/vehicles?plate=` from an incident and the top-bar search are ignored.
- Registered vehicles: all vehicles and all people are loaded; the owner is
  chosen from a select of every person; a vehicle cannot be deleted;
  "Deactivate" acts at once; an Operator sees every vehicle with its
  owner's name but may not open one; "Security category" is stored and
  used by nothing.
- Words from a campus ("University-managed vehicle identities") at a mall.
- Errors: "Vehicle workspace error" with exception text; "Access denied:
  SaveRegisteredVehicleCommand (requires Admin; role Operator)."
- A 1,808-line inline `<style>` block; text of 9 to 11 px.

The fix: `PageHeader` "Vehicles" with the day's line from a count query
("38 plates read today · 2 on the watchlist") and header buttons
"Registered vehicles (200)" and "Watchlist (6)", each a view of the same
route (`?view=registered`, `?view=watchlist`) with a way back, as "Rules
and delivery" on Alerts. The main list is the plate reads: chips (All,
Watchlist, VIP, Registered, Not registered; In, Out), a date, a camera and
a search by plate over the history; `DataTable` (time, plate in mono with
the crop through `EvidencePicture`, camera, direction, owner or "Not
registered", pill) with `Pager`; `DetailPanel` with the crop, the clip, the
facts and for an Admin "Add to watchlist" / "Register this vehicle".
`?plate=` and `?q=` choose the plate. Registered vehicles and the
watchlist are tables with search and paging; the vehicle form is one
screen in `Dialog` with `PersonPicker` and a closed "More settings" (make
and model, colour, registration reference, gates note, notes). Deactivate
asks first. Reload at most every 10 seconds; new reads arrive live.

Data needs: plate reads of a day, paged, with counts; search by plate text
in a date range; registered vehicles paged; all in the three
implementations. No schema change (an index on the plate text would make
the search faster: D8).

Keep:

- Plate reads with category, direction and decision filters; the crop, the
  clip; the authority line's meaning (a plate read gives no right to enter:
  `AnprAuthorityBoundaryTests` pins the sentence and renders the page by
  reflection); the crop states "Plate crop unavailable", "Plate crop
  association not recorded", "Plate crop expired by retention"
  (`AnprCropLifecycleTests`, `Sec1RetentionTests`).
- Registered vehicles: add, edit, deactivate / reactivate; every field
  (plate, ownership type, linked person, department, vehicle type, valid
  from and until, status, security category, make and model, colour,
  registration reference, gates note, notes); Admin only
  (`CanManageRegistry`).
- Watchlist: add (plate, category, note), remove with a confirmation.
- Scope: plate reads by camera.

### 5.13 Users & roles

- **Routes:** `/users` (Admin). Pictures: `users\`.
- **Package:** P7. **Size:** M. **Priority:** 2 (used at a site install).
- **Status:** [ ] todo

Problems found:

- Words: "User Directory", "Identity Accounts", "Create Access Handle",
  "Modify Credentials", "Security Role", "Operator (Standard Configs)",
  "Commit Changes", "Discard", "Sub Control Room Scope", "Configure
  visibility constraints for", "Never Logged In".
- The temporary password of a new account is shown once in a card with no
  Copy button and is lost on any reload.
- "Deactivate" acts at once (the person is signed out) with no question.
- The "what this account can see" dialog draws a tick box for every person
  (1,000) and loads every stored face to do so; cameras show with their
  `[Group: ...]` part; a camera that was renamed is counted but cannot be
  seen or unticked.
- An account with nothing assigned reads "0 cameras · 0 persons" in a
  normal colour (it sees nothing).
- The table (`EnterpriseGrid`) shows broken characters for the sort arrows
  and the pager ("â†“", "Â«"), ten rows per page, a subtitle "Search, filter
  and review operational records." The heading and number cards are nearly
  invisible in the light theme.
- Owner's note (2026-12-11): the three numbers at the top are almost
  invisible (light grey on white). Checked in P2: here the cause is not the
  switched-off animation of the P0 reconnect box. The page's inline style
  gives `.stat-value` a fixed dark-theme colour (`#f1f5f9`, near white);
  its `fadeIn` animation is switched off by
  `campusguard-security-template-v1.css` (`body * { animation: none
  !important }`), which leaves the cards at full opacity. A scan of every
  sheet for the reconnect-box pattern (a rule that starts an element at
  opacity 0 and lets an animation show it) found two decorations on Entry
  and exit only: the new-arrival halo (`.ee-record-card.is-new-arrival::after`)
  and the background particles (`.nb-particle`), which simply never show
  (P10). Fixed light ink on a light card is the wider pattern: the older
  pages with fixed dark colours in an inline `<style>` (each named in its
  own entry) carry the same risk. The fix here is the tokens
  (`PageHeader` and `SummaryLine` replace the cards).
- A 317-line inline `<style>` block; dialogs with no dialog role.

The fix: `PageHeader` "Users & roles" with "5 accounts · 1 administrator ·
3 operators · 1 viewer · 1 inactive" and "+ Add account". `DataTable`:
name with username, role pill, "Can see" ("Everything", "2 cameras · 1
person", amber "Nothing yet"), status, last sign-in, Edit and ⋯ (What this
account can see, Make inactive / active). The account form is one screen:
username, name, role with one plain line each ("Viewer: can look, cannot
change", "Operator: works alerts and enrols people for the cameras given",
"Administrator: everything"). The temporary password card has Copy and
stays until "I have noted it". "What this account can see": cameras by
display name with tick boxes; people through `PersonPicker` and a list of
the chosen; a renamed or removed camera is listed as "No longer exists"
with Remove. Make inactive asks first ("They are signed out at once.").

Data needs: none (few accounts). The people list uses `SearchPersonsQuery`.

Keep: add account with a generated temporary password shown once
(`PasswordPolicy.GenerateTemporary()`, `Sec1AuthorizationTests`); edit name
and role; "must change password at next sign-in"; make inactive / active;
nobody changes their own role or active flag; the scope of cameras and
people with its audit; every server message. `CLAUDE.md` names Users as the
other assistant's work: decision D12.

### 5.14 Incidents

- **Routes:** `/incidents` (everyone; Admin and Operator change). Deep
  links `?incidentId=`, `?alertId=`, `?accessLogId=` (+ `personId`,
  `cameraId`). Pictures: `incidents\`.
- **Package:** P8. **Size:** L. **Priority:** 2.
- **Status:** [ ] todo

Problems found:

- **Light theme defect:** the chosen incident's title is white on white
  (contrast 1.0:1), the incident number 2.0:1; the chosen card in the list
  is dark navy. 24 texts fail contrast in the light theme, 110 are under
  12 px.
- "Incident Management", "OPERATIONAL CASE QUEUE", "Immediate command
  attention", "Owned by an officer or desk".
- A notice "Evidence Hold is active." is always shown, whatever the
  retention setting.
- Four number cards counted inside the newest 500 incidents; "Assigned"
  includes resolved ones. "Case age" keeps growing after an incident is
  closed.
- Tall cards, no paging; the search covers only the newest 500.
- The detail has four tabs and up to twelve buttons; icons are letters
  ("!", "<->", "P", "?", "V", "C", "#", "O", ">"); linked records show
  stored type names ("AccessLog", "UnknownPerson", "PlateEvent") and file
  names.
- Three dialogs with no Esc and no focus trap; a click beside them loses
  the typing.
- About 1,000 database statements per load at 500 incidents; every
  evidence file is hashed again each time an incident is opened.
- `/incidents?cameraId=` alone is ignored. Links to an alert, a sighting,
  an unknown face, a visitor or a plate read open the page but not the
  record.

The fix: `PageHeader` "Incidents" with "7 open · 1 critical · 2 not
assigned" and "+ New incident". Chips with counts: Open, Mine, Critical,
Resolved, Closed, All; severity; search on the server. `DataTable`
(severity pill, title with number, status, assigned to, updated) with
`Pager`. `DetailPanel` with the next step as its one main button (Assign,
Start, Resolve, Close) and the rest under ⋯ (Edit, Change camera, Reopen,
Add note); small tabs Summary, Linked records, Pictures and clips, Notes.
Linked records in plain words with an icon, each opening its record. The
three dialogs in `Dialog` (New incident, Edit incident, Change camera).
The hold notice becomes one line in "Pictures and clips" ("3 files are
kept for this incident and will not be removed.").

Data needs: a paged incidents query with search, status, severity and the
counts, in the three implementations; links and notes read for the chosen
incident only; the file check on "Verify files", not on every open. No
schema change.

Keep:

- Every deep link above, and that closing the New incident dialog returns
  to `/incidents`. `?cameraId=` alone now filters by that camera.
- Create (title, description, category, severity, assign to, camera,
  vehicle plate; from an alert or a sighting with the fields filled; linked
  evidence kept automatically); Edit; Assign / Reassign; Start; Resolve
  with a resolution summary; Close and Reopen (Admin); Change camera; Add
  note; "Preserve linked evidence"; "Verify files"; Release a hold (Admin,
  with a reason and a second click).
- The workflow (`IncidentWorkflow`) and who may do what; the tooltips that
  say why a button is off become plain lines.
- Linked records and their links out; the read-only notice for a Viewer.
- Scope: by creator or any in-scope link.

### 5.15 Visitors

- **Routes:** `/visitors` (everyone; Admin and Operator act). Pictures:
  `visitors\`.
- **Package:** P9. **Size:** L. **Priority:** 2.
- **Status:** [ ] todo

Problems found:

- **A visitor cannot be registered at a site without a door controller.**
  The form's gate list holds only cameras with a door controller; with none
  it reads "No mapped gate configured" and step 2 refuses with "No
  visitor-compatible mapped gate is configured." (decision D4).
- "Visitors Management", a "Database ledger" chip, "RECEPTION WORKFLOW",
  "Pass operations fail closed for invalid, expired, revoked or wrong-gate
  credentials.", "Visitor Audit History".
- Five number cards; tall cards, six per page (4,600 px of page at 390 px).
- The detail has three tabs of its own and up to five buttons.
- The register form is a three-step wizard. Step 2 arrives filled with
  sample values: "Academic Block 1", "Ground Floor, Room 12", "Reception
  and approved destination".
- The ID number is masked in the list and shown in full in the detail, to
  a Viewer too (decision D9).
- "Gate Pass Scanner" is on the page for every site and role; without a
  door controller every scan is refused.
- All visitors ever recorded are loaded; the history table draws every
  closed visit.
- Two sets of status words (list pills and the details dialog); two of the
  three sort choices give the same order; no loading state; errors show
  exception text.
- "Print Badge" prints the whole page.
- A 2,610-line sheet with 294 `!important`.

The fix: `PageHeader` "Visitors" with "8 inside now · 1 expected · 3 need
attention" and "+ Register visitor". Chips with counts: Inside now,
Expected, Needs attention, Left today, All; a date; search. `DataTable`
(visitor, host, destination, pass, status pill, time) with `Pager`; past
visits are the same table on another date, not a second table.
`DetailPanel`: the next step as the main button (Approve, Check in, Check
out), "Pass" second, the rest under ⋯ (Reject, Revoke pass, Full details).
Register is one form in `Dialog`: name, ID number, phone, organisation;
who they visit (`PersonPicker`), purpose, destination (empty, with an
example as a hint only), valid for, arriving now or later; closed "More
settings": gate, pass type and card number, department, floor or room,
allowed area. The pass scanner shows only when a gate with a door
controller exists; otherwise one line says so. One set of status words:
Waiting for approval, Expected, Inside, Overdue, Pass revoked, Left,
Refused. The badge prints alone (print sheet).

Data needs: visitors by date and status, paged, with counts, in the three
implementations. No schema change.

Keep:

- Register with every field and rule (name and ID number required; host
  must be an active staff member; validity 1 to 12 hours; one active
  request per ID number; pass type barcode, QR or card with its number;
  "check in now" or "expected later"); the server's messages.
- Approve, Reject (asks first), Check in, Check out, Revoke pass (asks
  first); the pass badge and its print; full details; the visit timeline;
  pass and access facts.
- The pass scanner (code, direction, gate, "Process pass") where a gate
  exists.
- Filters by date, status, host, purpose; search; sort; the history of
  closed visits with its search.
- The read-only notice for a Viewer; scope by host and by gate.

### 5.16 Entry and exit

- **Routes:** `/entry-exit` (everyone). Pictures: `entry-exit\`.
- **Package:** P10. **Size:** M. **Priority:** 2.
- **Status:** [ ] todo

Problems found:

- "Live Access Operations"; a "POLLING" pill and a second clock beside the
  top bar's; four number cards. "Needs Attention" counts rows of a 100-row
  buffer, not the day. "Currently Inside" is a guess (last granted entry
  in 7 days without an exit) or "N/A / Occupancy tracking unavailable".
- Words: "formal transactions", "controlled access points", "Subject",
  "Verification: Correlated / Inferred / Unverified", "Technical
  reference", "Event key".
- The list is the newest 100 entries taken from the newest 1,000 records of
  any kind, so camera sightings push entries out. A past day shows its
  newest 100 with no date on the rows.
- It reloads every 3 seconds. A failed load shows nothing.
- At 1366 px the table's last columns are cut off (the result column shows
  "RESU…"); a person without a photo shows an empty grey box.
- An Admin sees "Testing Tools" on the working page (writes TEST records
  for a hard-coded gate).
- At a site with no door terminal or card reader the page is always empty:
  "No access points configured / Configure an access point in Cameras.
  Camera observations do not establish formal access."
- Two inline `<style>` blocks and a 4,496-line sheet (148 KB) with 21
  animations; a stale `.bak` file beside it; dead helper code.

The fix: `PageHeader` "Entry and exit" with the day's line from a count
query ("42 in · 38 out today · 3 need a look") and the Live mark. "Inside
now" is shown only with its rule in words ("About 4 inside: entered in the
last 7 days and not seen leaving"). Chips: All, In, Out, Needs a look; a
date, a gate, search; the further filters under "More filters". The list
is already a table of `div`s: move it to `DataTable` with `Pager` over the
chosen day; details in `SideDrawer`. With no terminal or reader: "This
page fills when a door terminal or card reader is connected." (the
Overview's sentence). Testing Tools show only with `Ui:ShowSupportTools`.
Reload at most every 10 seconds; an error line with Retry.

Data needs: entries and exits of a day, paged, filtered in the query (not
from the newest 1,000 of everything), with the counts. Three
implementations. No schema change.

Keep: live updates (`SubscribeAccessEvents` only, "Access" records only:
`AnprAuthorityBoundaryTests`); filters by gate, source, direction, result,
verification; the date with "Return to live view"; the details drawer with
photo and clip; the gate status block; the TEST records switch and the two
simulate buttons for an Admin (behind the support setting); the empty
state's meaning (`MonitoringStatusUiTests`: never "All clear", says that
nothing is configured); a revoked grant is not shown as allowed
(`HistoricalAuthorityProjectionTests`).

### 5.17 Daily reports

- **Routes:** `/reports` (everyone). Pictures: `reports\`.
- **Package:** P0 (the invented numbers), P11 (the rest). **Size:** S + M.
  **Priority:** 2.
- **Status:** [x] done (P0 part, the UI-PLAN P0a commit) · [ ] todo (P11 part)

Problems found:

- **Invented numbers.** The page opens on "Executive BI Analytics": cards
  with fixed text "SECURE", "RISK INDEX: LOW", 87.5%, 98.4%, 92.4%, 84.1%,
  "98.2% Approved", "95.0%", "100% Cleared" (twice), "6 / 8 Resolved",
  "8.2 Minutes", about fence intrusion, fight alarms, CNIC barcode scans
  and closure times that nothing in the app measures. This breaks the
  project's "never invent data" rule. The Overview's "Open daily report"
  button lands here.
- There is no daily report: no day summary, no print.
- "Operational Analytics & Reports", "Forensic Search Logs", "Forensic
  Event Ledger", "CCTV Source", "Alert Priority" (it filters the
  category), "Feed Type", "Camera ID" (the stored camera name), emoji in
  the tab names.
- "Export Excel / CSV" gives a CSV only, and its values are not quoted (a
  comma in a name breaks the row).
- The whole date range is loaded into memory with no limit; a failed load
  looks like an empty result; From after To gives nothing and says nothing.
- The table shows broken characters (see 5.13).
- A 285-line inline `<style>` block; text down to 10 px.

The fix, P0: remove the invented cards and the tab row; the page opens on
the records. The one card with real counts ("Plate Observations": recorded
and watchlist plate reads for the range) stays as one line above the
table. Keep the private field `_activeTab` with the value "ledger"
(`HistoricalAuthorityProjectionTests` sets it by reflection). Fix the
broken characters in `Components/Common/EnterpriseGrid.razor` (its arrows,
dash and quotes were saved in the wrong encoding). Done in `9fc908a` (rest
of P0): the ten characters restored, so Users, Audit log and Daily reports
show "1–10 of 31", ↑ ↓ ↕ and « ‹ › »; a test fails on any such character
in the Web's `.razor` and `.cs` files. Pictures: `after\table-characters\`.

The fix, P11: `PageHeader` "Daily reports". The page is a real report of
one day (today by default; Previous / Next day): the day's numbers from
queries the app already has (known people seen, unknown faces, watchlist
sightings, plate reads, alerts raised and acknowledged, visitors,
incidents opened and closed) and a table per camera; "Print" (a print
sheet) and "Download PDF". Under it "Records": the list with a date range
(limit 92 days, said on the page), camera, category and type filters, in
`DataTable` with `Pager` on the server; "Download CSV" (quoted). The PDF
names the site, the filters and who made it. See decision D14.

Data needs: counts for one day (most exist for the Overview); the records
query paged. Three implementations. No schema change.

Keep: the records list with its columns (time, person or plate, type,
category, camera, stored decision and authority line); the filters; the
Admin's "Include test data" switch with its TEST marks; PDF and CSV
exports for every role, scoped; the rule that a revoked grant reads
"Historical observation — access authority revoked" and a plate read
gives no right to enter (`HistoricalAuthorityProjectionTests`,
`AnprAuthorityBoundaryTests`: they call the private `ExportCsvAsync` and
`ExportPdfAsync`, the JS name `downloadFileFromBytes`, and the CSV header
`StoredDecision,AuthorityStatus`).

### 5.18 Trends

- **Routes:** `/analytics` (everyone). Pictures: `trends\`.
- **Package:** P11. **Size:** S. **Priority:** 2.
- **Status:** [ ] todo

Problems found: the page is titled "Analytics" (the menu says "Trends");
seven number cards in a six-column grid; "Granted" counts camera
sightings, which reads like entries; "Historical — authority revoked" as a
card; stored camera names; an error throws the loaded charts away and has
no Retry; text of 10 to 12 px; an inline `<style>` block.

The fix: `PageHeader` "Trends" with the range chips (7, 14, 30 days). Four
number cards at most, in plain words (Sightings, Known people, Unknown
faces, Watchlist); the decision counts stay in the "Decision mix" chart.
Camera display names. Charts on the tokens, each with its numbers readable
as text. Error with Retry, the charts stay.

Data needs: none.

Keep: the three ranges; the five charts (per day, decision mix, by
category, busiest cameras, by hour); the scope note; test rows left out.

### 5.19 Attendance

- **Routes:** `/attendance` (everyone); `/attendance-range.csv` (Admin).
  Pictures: `attendance\`.
- **Package:** P12. **Size:** L. **Priority:** 2.
- **Status:** [ ] todo

Problems found:

- **Honesty.** 25 minutes after midnight the page showed 914 of 940 people
  "Absent". A future weekday shows everyone absent. Inactive people and
  people added later count as absent on past days. Working days are Monday
  to Friday and "late" is 09:15 for everyone, in code. Presence needs an
  entry at a door terminal or card reader: at a site with cameras only,
  nobody is ever present (decision D5).
- **Scale.** The day view draws every person: 940 rows, a page 55,000 px
  tall, 714 KB of HTML, redrawn every 3 seconds. The matrix draws people x
  days (up to 92,000 cells). No paging, no sorting.
- At 1366 x 768 the first screen has no row of the table: a header, a
  green "ATTENDANCE SOURCE OF TRUTH" banner, four tab boxes, six number
  cards and the filters come first.
- Four tabs inside the tab row ("Daily register", "Range matrix", "Range
  summary", "Attendance insights").
- Words: "Attendance Operations", "Only granted formal access events count
  as presence.", "Observation only / CCTV context, never presence",
  "Formal person-days present", "Scoped attendance population".
- A range over 92 days is cut without a word. The person history opens
  above the table, out of view for a row far down. The "Absent" tile's
  second line is wrong. No loading state on the day view; errors show
  exception text.
- `/attendance.csv` is linked from nowhere and disagrees with the page
  (decision D11).
- 940 rows are clickable but are not buttons; 940 texts are under 12 px.

The fix: `PageHeader` "Attendance" with the date control and one summary
line ("Fri 11 Dec · 26 present · 0 late · 914 not seen yet"). One control
for the view: Day / Several days; in "Several days" a second choice Day by
day / Totals. The role charts move under Totals. `DataTable` with `Pager`
(the result is worked out once per load and kept; the page draws 25 rows);
sort by name, status, first in. The chosen person opens in `DetailPanel`.
Chips with counts: Present, Late, Absent, Still inside, Not a working day,
Seen on camera only. One plain line under the header says what counts
("A person is present when a door terminal or card reader let them in.
Camera sightings are shown, but do not count."). Today, before the day is
over, a person with no entry is "Not seen yet", not "Absent". With no
terminal or reader at the site, the page says so first. A range over 92
days says "Showing the first 92 days". Reload at most every 10 seconds.

Data needs: none new for the day view. No schema change. The rules
themselves (who counts, working days, the late time) change only with the
owner (D5).

Keep: the rules of `CLAUDE.md` "Attendance rules" (`GetAccessLogsInRange`,
the one late cutoff, the 92-day limit, no filler data) and the tests
`AttendanceRulesTests`, `AttendanceFilterRulesTests`,
`AttendanceScopeIntegrityTests`; day view with previous / next / today;
range with 7 days, 30 days, this month; every filter of both views (state,
role, schedule, arrival, visit record, evidence; rate, presence pattern,
punctuality, record quality); the matrix with its legend; the totals
table; the person's history; the Admin's "Export CSV" with the same
filters; visitors left out; scope.

### 5.20 Cards & tags

- **Routes:** `/credentials` (everyone; hidden in the menu for a Viewer).
  Deep link `?q=`. Pictures: `credentials\`.
- **Package:** P13. **Size:** M. **Priority:** 3.
- **Status:** [ ] todo

Problems found: three names (menu "Cards & tags", page "Credential
Registry", browser title "Credentials"); five number cards ("Assigned
identities" counts cards, and a revoked card with no owner is counted
twice); words "Policy state", "May continue to access policy", "Rejected
before person resolution", "Server-side lookup", "Only the best 20
database matches will be returned."; "Revoke" acts at once; the editor has
no Esc and loses typing on a click beside it, its close button is "X"; all
cards and all people are loaded, no paging; a QR value is shown in full to
every role; a 1,376-line inline `<style>` block.

The fix: `PageHeader` "Cards & tags" with "150 cards · 131 working · 12
need attention · 7 blocked" and "+ Add card". Chips with counts (Working,
Needs attention, Blocked, Not given to anyone; card, fob, QR). `DataTable`
with `Pager`; `DetailPanel` with Edit, Block / Unblock (asks first) and ⋯
Delete (asks first). The form in `Dialog` with `PersonPicker`. One line
when the site has no card reader: "Cards are checked when a card reader is
connected."

Data needs: cards paged with search and counts, three implementations. No
schema change.

Keep: add, edit, block / unblock, delete; every field (card number, type,
status, person, valid from and until, note); `?q=` from the top-bar
search; the four checks a reader makes, in plain words; scope by person.

### 5.21 Restricted areas

- **Routes:** `/restricted-areas` (Admin). Pictures: `restricted-areas\`.
- **Package:** P14. **Size:** M. **Priority:** 3.
- **Status:** [ ] todo

Problems found:

- A fixed badge "POLICY ACTIVE" is shown even with no area. Each camera row
  says "ENFORCING" when the area or the camera is off; each person row
  says "ALLOWED" for an inactive person, who is in fact refused.
- "Restricted Area Control", "CAMERA-BASED ACCESS CONTROL", "Default-deny
  protection", "Complete views protected", "EXPLICIT ALLOW LIST"; five
  number cards with letter icons (#, !, C, ?, P).
- Six buttons on the chosen area; three of them open the same editor.
- The editor draws a tick box for every person (1,000). "Select all shown"
  with an empty search allows everybody in one click. It has no dialog
  role and no Esc; a click beside it loses the edits.
- Saving changes camera roles: a camera taken off an area becomes
  "Observation" whatever it was before (decision D15).
- A failed load shows the first-run text; a failed delete shows nothing.
- Example texts "VC Office" (a mall has none). Text down to 8 px.

The fix: `PageHeader` "Restricted areas" with "3 areas · 2 working · 1
needs a camera" and "+ Add area". A short `DataTable` (area, status pill:
Working / Needs a camera / Turned off / Camera offline, cameras, people
allowed) and `DetailPanel` with Edit, "See sightings" and ⋯ Delete. One
plain rule line: "Only the people listed here may be seen by these
cameras. Anyone else raises an alert." The editor in `Dialog`: name,
description, turned on; cameras (tick boxes, display names, "now in
<other area>" where true); people through `PersonPicker` with the list of
the chosen. No "select all" over everybody. Loading and error states.

Data needs: none new; the people list uses `SearchPersonsQuery` instead of
loading every person and every stored face.

Keep: create, edit, delete (asks first, says what is cleared and what
stays); cameras and people per area; turned on / off; moving a camera from
another area; the links to Camera sightings and Cameras; Admin only.

### 5.22 Access profiles

- **Routes:** `/access-profiles` (Admin). Pictures: `access-profiles\`.
- **Package:** P15. **Size:** L. **Priority:** 3.
- **Status:** [ ] todo

Problems found: "IDENTITY & ACCESS CONTROL", "CAMPUS ENFORCEMENT /
Default-deny is active", "MIGRATION-COMPATIBLE MODE / Legacy credential
behavior is still preserved", five number cards ("Database-backed policy
records", "Participating in policy evaluation"), "Evaluation order:
Subject → Validity → Target → Blackout → Weekly schedule", "HIGH-RISK
POLICY ACTIVATION"; "Department #N" (there are no department names); the
editor holds one time window for all days and loads only the first window
of a profile that has several; the delete box is not a dialog; the
"Blackout today" badge compares UTC dates while the rule uses local dates
(they differ between midnight and 05:00 here); every reload reads all
people twice and all visitors twice.

The fix: `PageHeader` "Access profiles" with one state line ("Doors open
only for people with a profile" or "No profile is on: doors follow cards
alone") and the cover counts ("940 of 940 people covered"). `DataTable`
(profile, who, where, when, status pill) and `DetailPanel` with Edit and ⋯
Delete. The editor in `Dialog` keeps its five parts with plain headings
(Name, Who, Where, When, Dates). The first-profile review keeps its
safety (the typed word, the counts) with plain words: "Turning this on
closes every door to people without a profile." The badge uses the rule's
date. With no door terminal at the site, one line says the profiles have
nothing to open.

Data needs: none new; read people and visitors once per load.

Keep: create, edit, delete; every field (name, priority, description, on /
off; who: person, department, person type, visitor pass or all approved
visitors; where: doors and restricted areas, or every door with its
acknowledgement; when: always or days with one time window; valid from /
until; blackout dates with reasons); the first-profile review with "type
ACTIVATE"; the search and filters; every server message's meaning.
`OperatorDialogSemanticsTests` pins `role="dialog"`,
`aria-label="Access profile editor"`, `aria-label="Search access profiles"`
and the Reset button's markup.

### 5.23 System: Health

- **Routes:** `/system-health` (everyone). Pictures: `system-health\`.
- **Package:** P16. **Size:** M (with 5.24 and 5.25: L). **Priority:** 3.
- **Status:** [ ] todo

Problems found: service names "VisionWorker", "EventHub / Live SignalR
push", "Notification Outbox"; states "Heartbeat lost", "Polling fallback",
"Healthy empty", "Incomplete / review"; the raw detail text the services
write; a third camera status rule and a real `<table>`; the four camera
chips can add up to fewer than the rows (a camera with no report is in
none); a footer note about a "P5b task" that is long done; "Open Alerts"
is offered to a Viewer who may not open it; a scoped account sees every
camera (decision D9); 26 text sizes under 12 px, the smallest 7.5 px.

The fix: `PageHeader` "Health" with the overall line. A short list of the
parts in plain names (Dashboard, Camera service (Vision Worker), Live
updates, Database, Face recognition, Alert emails), each with a pill and
one line that says what to do. Cameras in `DataTable` with the shared
status. Delivery problems as a short list. No stale notes.

Data needs: none.

Keep: every figure shown (frames per second, picture size, reconnects,
empty reads, last report; sent, waiting, due, failed emails; uptime of the
dashboard); the 10-second refresh; the search and status filter; the
labels `GalleryRecoveryTests` pins ("Incomplete / review", "Restart
required", "Healthy empty") are replaced with that test.

Owner's note (2026-12-12, rehearsal): the page is full of technical words
("VisionWorker", "EventHub", "SQLite database", "fresh evidence required").
Plain words come in P16; the owner wants P16 soon after P5b.

### 5.24 System: Logs

- **Routes:** `/system-logs` (Admin, Operator). Pictures: `system-logs\`.
- **Package:** P16. **Priority:** 3. **Status:** [ ] todo

Problems found: on every refresh (every 15 seconds by default) the page
reads up to 42 files of 4 MB again, always for 7 days; it keeps the newest
6,000 lines and counts only those, without saying so; text down to 10 px;
50 fixed colours. The content is for a technician and may stay technical.

The fix: the tokens and `PageHeader` "Logs"; refresh on the button, or
every 60 seconds when switched on; read only the chosen range; "Showing
the newest 6,000 lines" when the cap is reached.

Data needs: none.

Keep: search; range, level, service, source and device filters; the detail
with "Copy"; "Export report"; redaction of secrets; paging.

### 5.25 System: Audit log

- **Routes:** `/audit` (Admin). Pictures: `audit\`.
- **Package:** P16. **Priority:** 3. **Status:** [ ] todo

Problems found: only the newest 200 entries can be reached, with no sign
that older ones exist; automatic entries share that window with people's
actions; actions are stored codes ("UserRoleChanged",
"DoorCommandDuplicateBlocked") and details are raw
("role=Admin, active=True, mustChangePassword=True"); "System Audit
Trail", "System Audit Ledger", "Transaction Details"; the Refresh button
does not read the database again; broken characters in the table.

The fix: `PageHeader` "Audit log"; a date range, an action filter, a
person filter and search, all in the query; `DataTable` with `Pager`;
actions in plain words ("Role changed", "Signed in", "Sign-in refused")
with the stored code in the row's detail.

Data needs: audit entries by date range, paged, with search, in the three
implementations. No schema change.

Keep: the five columns; the action filter; Admin only; the table stays
append-only.

### 5.26 Support tools: ANPR dataset, ANPR readiness

- **Routes:** `/anpr-dataset`, `/anpr-readiness` (Admin; shown in the menu
  only with `Ui:ShowSupportTools`). Pictures: `anpr-dataset\`,
  `anpr-readiness\`.
- **Package:** P17. **Size:** S. **Priority:** 3.
- **Status:** [ ] todo

These are tools for the people who tune plate reading, not for a guard,
and are hidden by default. Their words stay. The fix is the look only:
tokens instead of 253 and 61 fixed colours, nothing under 12 px (today
down to 9 px), contrast, `PageHeader`, the dialogs' and toasts' shared
parts. ANPR readiness shows fixed plate texts and a patch name ("CZP275",
"U20.8") from a developer's replay; that card is hidden when the replay
report is not found.

Data needs: none. Keep: everything.

### 5.27 Clean-up

- **Package:** P18. **Size:** M. **Priority:** 3. **Status:** [ ] todo

When every page is done: remove `EnterpriseGrid`, the older global sheets
no page uses any more (`campusguard-u23-camera-observations.css`, the
"known operational page roots" blocks and the field rules of
`campusguard-security-template-v1.css`, unused parts of `app.css`), the
`:where(:not(...))` list, `EntryExit.razor.before-media-fix-*.bak`, dead
helpers; then update the design guide and `CLAUDE.md` ("Do not copy the
styles of the older pages" no longer has any).

## 6. Work packages

In this order. One package per session.

| # | Package | Pages (section 5) | Size | Priority | Status |
|---|---|---|---|---|---|
| P0 | Quick fixes: invented numbers off Daily reports, the broken table characters (`EnterpriseGrid`: Users, Audit log, Daily reports), sign-in page titles, small pages, toasts, the title's focus box | 5.17 (first part), 5.7, 5.8 | S | 1 | [x] done (P0a `b9196ca`; `9fc908a`, `68c863d`, `6fb8e6d`, `c35bc97`, `b9f5476`, `408217a`) |
| P1 | Cameras: list and panel, then the add / edit form and the top-bar pill (two commits). Builds `DataTable`, `MoreMenu`, `Dialog`, `MoreSettings`, `Field`, `SummaryLine`, `DetailPanel`, `ConfirmDialog` | 5.1, 5.2, 5.3 | L | 1 | [x] done (`8bb9db2`, `57c968e`) |
| P2 | People: paging in the query (three databases), then the list and panel (two commits). Builds `Pager` (`BulkBar` moved: D2) | 5.4 | L | 1 | [x] done (d5b1c71, fe5f83c) |
| P3 | People: Add person form, Add photos, enrol from Unknown faces, Compare a face, Records to fix | 5.5, 5.6 | M | 1 | [x] done (`77158b3`, `88b0f39`) |
| P4 | Shell leftovers and follow-ups on the redesigned pages, with All activity as rows (owner's notes in 5.10; stays right after P3) | 5.9, 5.10 | M | 2 | [x] done (`468b43e`, `1413c20`, `cc3cb4e`, `7c1c08c`, `8b12777`, `866510e`; the camera template dialog moved to P4b) |
| P4b | Camera form by brand and IP; template dialog; Live "Needs attention"; enrolment check wording (owner's rehearsal notes) | 5.2, 5.10 | M | 1 | [~] in progress (`2d1e952`, `5b05b82`, `6392d6d`, `af31b9d`; full suite in TRIAL-8; README `bbceaea`; left: screenshots, build, full suite) |
| P5a | Unknown faces: review (owner's rehearsal notes), with the watchlist colours, strips and sound (evening notes). Builds `BulkBar` | 5.10a | M | 1 | [ ] todo |
| P5c | People: edit, photos, inactive, remove (owner's evening notes, D2 answered yes). Step 0 stops for the owner | 5.4a | L | 1 | [ ] todo |
| P5 | Camera sightings (with the owner's rehearsal notes) | 5.11 | L | 2 | [ ] todo |
| P5b | Person history (owner's rehearsal notes; right after P5) | 5.11a | M | 2 | [ ] todo |
| P6 | Vehicles | 5.12 | L | 2 | [ ] todo |
| P7 | Users & roles. Builds `PersonPicker` | 5.13 | M | 2 | [ ] todo |
| P8 | Incidents | 5.14 | L | 2 | [ ] todo |
| P9 | Visitors | 5.15 | L | 2 | [ ] todo |
| P10 | Entry and exit | 5.16 | M | 2 | [ ] todo |
| P11 | Daily reports (a real one-day report) and Trends | 5.17 (second part), 5.18 | M | 2 | [ ] todo |
| P12 | Attendance | 5.19 | L | 2 | [ ] todo |
| P13 | Cards & tags | 5.20 | M | 3 | [ ] todo |
| P14 | Restricted areas | 5.21 | M | 3 | [ ] todo |
| P15 | Access profiles | 5.22 | L | 3 | [ ] todo |
| P16 | System: Health, Logs, Audit log | 5.23, 5.24, 5.25 | L | 3 | [ ] todo |
| P17 | Support tools: ANPR dataset, ANPR readiness (look only) | 5.26 | S | 3 | [ ] todo |
| P18 | Clean-up of the older sheets and parts | 5.27 | M | 3 | [ ] todo |

P1 and P2 are the owner's UI-5 and UI-6 briefs
(`D:\CGTmp\ui-mockups\UI-5-Cameras-brief.md`, `UI-6-People-brief.md`, with
the mockups `CamerasTB` and `PeopleTB`); their content is in 5.1 to 5.6 and
they are not run on their own. Each of those sessions also writes its
report (`docs/ui/UI-5/UI-5-report.md`, `docs/ui/UI-6/UI-6-report.md`) as the
briefs ask. P2 keeps the UI-6 "Step 0: stop and report" before code.

Owner's notes (2026-12-12, rehearsal): the owner tested the TRIAL-7 kit
(`74896c0`) with a real camera. The notes are in 5.2, 5.10, 5.10a, 5.11,
5.11a, 5.23 and D18; they add P4b and P5a before P5 and P5b right after
it. P16 is wanted soon after P5b.

Owner's evening notes (2026-12-12, after TRIAL-8): TRIAL-8 (`a8771de`,
`docs/ops/TRIAL-1/TRIAL-8-report.md`) ran the full suite at `ecebbbf`
(2,954 passed, 0 failed) and rehearsed the P4b camera form, the dialog,
Live and the enrolment alert, so P4b needs only its screenshots and
`README-TRIAL.md` sections 5 to 7 (the camera and person forms of P4b and
P3; choose the brand, not "Not sure", when the IP may not answer, because
each try takes about 30 s). The watchlist colours go into 5.10a (P5a).
Decision D2 is answered yes: new entry 5.4a, package P5c. Order: P4b, P5a,
P5c, P5, P5b.

P0 comes first because it is small and removes invented figures from a
page the Overview links to. If the owner wants Cameras first, P0 and P1
swap; nothing else depends on the order of the two.

## 7. Decisions for the owner

No package needs a schema change. Each decision has a default the sessions
follow until the owner says otherwise.

Owner's answers, 2026-12-11: D1 yes (done in P0a; the P0 package goes into
the mall trial kit, so the full test suite must pass). D17 yes, in the rest
of P0: no "Console Gateway" line (the site name there if one is set,
otherwise nothing) and "The username or password is not right." as the one
message for every refusal. Every other decision: the default below.

Owner's answer, 2026-12-12 evening: D2 yes (entry 5.4a, package P5c).

| # | Question | Default until answered |
|---|---|---|
| D1 | Daily reports opens on invented figures (5.17). They are in the trial kit (`1915f54`) too. Remove them in P0? Rebuild the kit, or keep away from that page in the trial? | Answered yes: removed in P0a. The kit is the owner's call. |
| D2 | A person cannot be edited, made inactive or removed anywhere today; there is no command for it. The People mockup shows Edit, Deactivate and bulk actions. Add "Edit" (name, ID number, type, valid until) and "Make inactive / active" as new commands (audited, scoped, no schema change)? Should the Worker stop recognising an inactive person? | Answered yes (2026-12-12 evening): 5.4a, package P5c. Until P5c, People shows only what exists (Add photos). |
| D3 | Person types. The Add person form offers Student, Faculty, Visitor, Staff; registering a visitor accepts a host only of type Faculty or Employee (`RegisterVisitor`), and the form cannot make an "Employee". So a person added as Staff can never host a visitor. Which list does a mall need, and may "Staff" host? | The form keeps its four types and opens on Staff. The host rule is unchanged; P9's host picker lists only people who may host and says so. |
| D4 | A visitor cannot be registered at a site without a door controller (5.15). Allow registering with "No gate (reception desk)" and check in by hand? | Not changed. P9 says plainly on the page why registering is off and what to add. |
| D5 | Attendance rules (5.19): leave out inactive people and the days before a person was added? Working days and the late time as settings? At a site with cameras only, should a camera sighting count as present? | Rules unchanged. P12 changes words only ("Not seen yet" today before the day is over is a wording of the same data) and says first when the site has no terminal or reader. |
| D6 | Camera form: save without testing again when the connection did not change, so an offline camera's place and role can be edited? | Yes (the test still guards every new or changed address). |
| D7 | Records, health rows and control-room assignments are keyed by the camera's name, so a rename orphans them. The cure is to key by camera Id (a schema change, already on the backlog). | Not in this plan. P1 warns before a rename. |
| D8 | Two optional indexes (a schema change, no new table or column): `AccessLogs(PersonId, TimestampUtc)` for a "Last seen" column on People; `PlateEvents(PlateText)` for the plate search. | None. "Last seen" is in the panel only; the plate search works in a date range. |
| D9 | Who sees what: System health and Logs show every camera to a scoped account; registered vehicles show every vehicle and owner to a scoped Operator; a visitor's ID number is shown in full to a Viewer; a QR card value is shown in full to every role; the Incidents page loads the list of all accounts for every role. | Unchanged by the UI packages. Listed for a security follow-up. |
| D10 | The name "Vision Worker" on pages a guard reads. | Kept on Health, in the banner and in alerts (the person who restarts it needs the name). Elsewhere the page says what it means ("cameras are not being watched"). |
| D11 | Delete the unused "Coming soon" page? Put the Entry and exit "Testing Tools" behind `Ui:ShowSupportTools`? `/attendance.csv` is linked from nowhere and disagrees with the page: remove or repair? | Coming soon deleted (P0). Testing Tools behind the setting (P10). `/attendance.csv` left alone and listed again in P12's report. |
| D12 | `CLAUDE.md` names Users as the other assistant's current task. Is the page free to redesign? | P7 goes ahead. |
| D13 | Entry and exit, Cards & tags, Access profiles and the visitor pass scanner do nothing at a site with cameras only. Hide them in the menu there? | Kept in the menu. Each page says what hardware it needs. |
| D14 | "Daily reports" has no daily report. Build a one-day report from the counts the app already has, with Print and PDF (P11)? | Yes. |
| D15 | Restricted areas: taking a camera off an area sets its role to "Observation" whatever it was before. | Unchanged. P14 says so in the form. |
| D16 | The raw match percentage is shown to every role on Camera sightings, Vehicles (read percentage) and Compare a face. The design guide shows it to an Admin only. | The guide is followed: Admin only. |
| D17 | Sign-in words set for the trial: "Console Gateway" under the name, and "Invalid credentials" after a failed sign-in. Plainer: no line under the name (or the site's name), and "The username or password is not right." (still one message for every refusal). | Answered yes: done in the rest of P0, with the two browser titles. `UiTLookTests` pins "Console Gateway"; `AccountPasswords.InvalidCredentials` holds the message. |
| D18 | The Cameras panel's "Newest picture" shows the last face that passed, which at a mall is a visitor, to everyone who opens Cameras (owner's rehearsal note, 2026-12-12). Show the whole camera frame, small, instead? | Unchanged; not built until the owner decides. |

## 8. Handoff

Each session adds one line: date, package, commits, what is left.

- 2026-12-11 · UI-PLAN (audit and plan) · bbc3487 · nothing built yet; start with P0.
- 2026-12-11 · P0a (Daily reports part of P0, D1) · the "ui(UI-PLAN P0a)" commit · invented-figures tab and tab row removed, the page opens on the records, the plate-read line kept from real rows; `UiPlanP0ReportsTests` guards it; full suite green. Left in P0: broken `EnterpriseGrid` characters, sign-in titles and D17 words, small pages, reconnect box, toasts, the title's focus box.
- 2026-12-11 · P1 (Cameras & devices, the camera form, the top-bar pill) · 8bb9db2, 57c968e and this docs commit · full suite 2815 passed, 2 skipped (perf), 0 failed; report `docs/ui/UI-5/UI-5-report.md`, screenshots `D:\CGTmp\ui-audit\after\{cameras,camera-form,top-bar-pill}\`. Left: the rest of P0; next package P2. Needs owner: D7 (a rename still drops control-room assignments; the form warns first).
- 2026-12-11 · P0 rest (table characters, small pages, reconnect box, toasts, title focus box, sign-in words D17) · 9fc908a, 68c863d, 6fb8e6d, c35bc97, b9f5476, 408217a and this docs commit · full suite 2840 passed, 2 skipped (perf), 0 failed (`--blame-hang-timeout 10m`); screenshots `D:\CGTmp\ui-audit\after\{sign-in,change-password,small-pages,reconnect,toasts,title-focus,table-characters}\`. P0 is done. The reconnect box had never been visible (older sheets switch animations off); fixed. The layout's page error card moved to P4 (5.9). The owner's All activity notes are in 5.10; P4 is now size M and stays right after P3. Nothing needs the owner. Next package P2.
- 2026-12-11 · P2 (People list and panel) · d5b1c71, fe5f83c and this docs commit · full suite 2887 passed, 2 skipped (perf), 0 failed (`--blame-hang-timeout 10m`); report `docs/ui/UI-6/UI-6-report.md`, screenshots `D:\CGTmp\ui-audit\after\people\`. `/persons` with 1,000 people: 4.5 to 5.8 s before, 20 to 45 ms after. The owner's four Step 0 changes are in 5.4 (`BulkBar` waits for D2, the Records to fix count and the old inline styles go to P3). The owner's notes are in 5.10 (camera form errors, no status when signed out) and 5.13 (the Users numbers: a fixed near-white colour, not the animation). Left: Compare a face and Records to fix keep their old screens until P3. Nothing needs the owner. Next package P3.
- 2026-12-12 · P3 (Add person, Add photos, enrol from Unknown faces, Compare a face, Records to fix, and the owner's Photos tab) · 77158b3, 88b0f39 and this docs commit · full suite 2900 passed, 2 skipped (perf), 0 failed (`--blame-hang-timeout 10m`); screenshots `D:\CGTmp\ui-audit\after\{add-person,photos-tab,face-compare,records-to-fix}\`. Type is Staff everywhere (owner); no test pinned Visitor. Hand check on a scratch run with 1,000 generated people, 200 vehicles and pattern pictures only: a non-face picture gets "No clear face found" and nothing is saved; a Viewer's enrol link shows the no-permission line; Esc and Cancel ask before typed work is lost and save nothing. Needs owner: the save with a real face photo, on the rehearsal (steps in the session report). Next package P4.
- 2026-12-12 · P4 partly done (shell leftovers 5.9, All activity as rows, the owner's notes: camera form errors, signed-out pages, People "getting ready" and the Photos tab date; Alerts grouped sightings) · 468b43e, 1413c20, cc3cb4e, 7c1c08c, 8b12777, 866510e and this docs commit · full suite 2925 passed, 2 skipped (perf), 0 failed (`--blame-hang-timeout 10m`; the first run failed 3 tests in my pages, fixed in 866510e); screenshots `D:\CGTmp\ui-audit\after\{activity,camera-form,signed-out,shell,people-getting-ready,photos-tab,alerts}\`. Hand check on a scratch run (1,000 generated people, 200 vehicles, pattern pictures only, mock hardware and simulator, port 5317). Left in P4: the camera template dialog (5.10). Nothing needs the owner; worth a look on the rehearsal: All activity at the mall (rows, chips, the quiet line) and "getting ready" right after a real save. Next package P5 (Camera sightings, which should read a chosen record from a link).
- 2026-12-12 · P4b partly done (camera form by brand and IP, template dialog, Live "Needs attention", enrolment check steps; the owner's rehearsal notes are in the plan, 9c021af) · 2d1e952, 5b05b82, 6392d6d, af31b9d and this docs commit · build 0 warnings; the P4b test classes 404 passed, 0 failed (the full suite was not run: the owner asked for a lean session). Left in P4b: the hand check on a scratch run (port 5317, Admin, Operator, Viewer, scoped Operator), the screenshots to `D:\CGTmp\ui-audit\after\{camera-form,template-dialog,live,alerts}\`, and the full suite once with `--blame-hang-timeout 10m`. Needs owner: the Dahua added by Brand and IP with the real camera. Next: finish P4b, then P5a.
- 2026-12-12 · P4b partly done (the owner's evening notes in the plan, `82860bf`; `README-TRIAL.md` sections 5 to 7 for the P4b camera form and the P3 person form, with "choose the brand, not Not sure, when the IP may not answer" and two old-form lines outside them, `bbceaea`) · 82860bf, bbceaea and this docs commit · no build or test run this session: the trial install was running on this PC (port 5210) and the owner kept it on for the mall. Left in P4b: the screenshots on a scratch run (port 5317; Admin, Operator, Viewer, scoped Operator) to `D:\CGTmp\ui-audit\after\{camera-form,template-dialog,live,alerts}\`, `dotnet build CampusGuard.slnx` with 0 warnings, and the full suite once with `--blame-hang-timeout 10m` (TRIAL-8 ran it at `ecebbbf`: 2,954 passed, 0 failed; only docs changed since). Check first that no trial program runs. Note for P5a: README section 7 names the Unknown faces options ("Enrol as a new person", "Dismiss selected"); update it with the new action bar. `ops/trial-8` (`a8771de`, the TRIAL-8 report) is one commit ahead of `ecebbbf` and not in `ui/ui-pages`. Needs owner: the Dahua added by Brand and IP with the real camera. Next: finish P4b, then P5a.
- 2026-12-12 · P5a partly done: WATCH-1, a watchlist sighting stands out (colours by meaning with one helper, `Meanings`, on All activity rows and cards, Live and Alerts list and detail; VIP purple, Recognised green, Unknown person grey, amber only for needs a look; the red strip under the top bar on every signed-in page, from the bell's count and scope; Live's first "Needs attention" line red; `/alerts?alertId=` opens one alert) · this commit · build 0 warnings; full suite once with `--blame-hang-timeout 10m`: 2,976 passed, 0 failed, 2 skipped (the opt-in perf harness). No screenshots: the scratch simulator (`MockVisionSimulator`) records only Normal and Unknown sightings, never a watchlist one, so the render and source tests stand in. Needs owner: with the real camera after TRIAL-9, a watchlist person walks: red card, red row, the strip on every page, Live's first line; Acknowledge and the strip goes (within about 30 s on other open pages, the bell's refresh). Left in P5a: the rest of 5.10a (Unknown faces review, `BulkBar`, keys), the sound, the pinned "Needs action" block, Camera sightings colours (P5). Next: TRIAL-9 from this commit, then the rest of P5a.
