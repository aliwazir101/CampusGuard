# UI-4 plan: Overview and Live, the first screen

Branch `ui/ui-4`, from `master` at `befec33` (UI-1, UI-2 and UI-3a included).
This file holds the Step 0 findings and the owner's answers of 2026-12-09, so
that a later session can continue without reading the old home page again.

## Steps

| Step | What | State |
|---|---|---|
| 0 | Read, report, wait for "go" | done |
| - | `docs: restore the UI-3a report` (answer k) | `40fe1af` |
| 1 | This plan, pure helpers and new Core queries, with tests | `7a3e2e9` |
| 2 | The Live page, its live updates, the menu changes | `15bab9a` |
| 3 | The Overview page | `2c539c2` |
| 4 | The three small fixes (notification panel, no-access view, whole-frame files) | `bdc1a06` |
| 5 | Hand check, fixes, `UI-4-report.md`, full suite | done, see the report |

One commit per step. Never push. If the context passes 80 %, commit what is
done and write `UI-4-handoff.md`.

## What is built

- **Overview** at `/`, `[Authorize(Roles = "Admin")]`: system health (four
  cards), To do, Today in numbers, Recent changes by staff.
- **Live** at `/live`, every role: Needs attention (up to 4), camera tiles,
  Today (five numbers), a live feed of 8 records, a footer health line.
- `/` for an Operator or Viewer goes to `/live`: on the server for a full
  request (this also covers the redirect after sign-in), and in `Routes.razor`
  for a move inside the app. Overview is never created for them.
- Menu: Overview (`/`, Admin) and Live (`/live`, everyone) are two items.
  Admin sees 11 items, Operator and Viewer 6 with Live first. `g l` is Live.

## Owner's answers (2026-12-09)

a. **Recent changes by staff.** `AuditText` only clips and formats rows when
   they are written; it is not a reader. A new pure helper (`StaffChanges`)
   turns the known action names into sentences and falls back to the action's
   words plus the target. Sign-in events, refusals and rows written by the
   system or a device are not "changes by staff" and are left out.

b. **A Viewer and alerts.** On Live a Viewer still sees the in-scope open
   alerts and their number (the query and the rule of `OpenAlertCounter`),
   with "Tell your supervisor" instead of a link. The equality test compares
   Live with `OpenAlertCounter` for Admin and Operator.

c. **One camera rule everywhere**, so a tile and "Needs attention" never
   disagree:
   - frames stopped, the banner does not list the camera yet: the tile says
     "Not responding" (warning tone);
   - the banner lists it (past the CameraOffline threshold): the tile says
     "Offline since ..." (danger tone) and the camera is in Needs attention;
   - a disabled camera has no tile; Overview says "1 turned off".
   While the Vision Worker is down, camera states are not known (as the
   banner says), and the Worker is the item in Needs attention.

d. **Four health cards**: cameras, recognition, database, alert delivery. A
   card whose source cannot be read is left out.

e. **"N people have no camera photo yet. Adding one makes recognition
   faster."**, linked to `/persons`. The accuracy run showed a gate-camera
   photo makes recognition instant. Counted from `FaceTemplateSources` (one
   read per person, no new database method), on open and on Refresh only,
   never on the timer. It is the last, quiet item of To do.

f. **`g l`** is Live. **`g h`** stays "first page": Overview for an Admin,
   Live for the others.

g. **The layout's first-page special case is removed.** The bell opens the
   notification panel on Overview and Live as on every other page.

h. **"Vehicles seen"** shows today's plate reads, with the small line "plate
   reads": the count `/activity` shows.

i. **Whole-frame files (6.3).** A whole-frame file is listed in "Snapshot
   files with no record" only when its face crop has no record. It is marked
   "Whole frame" and has Enrol and Compare face.

j. **Notification panel (6.1).** Camera names go through
   `ActivityDevices.DisplayName`. An unmatched face is "Unknown person" in the
   warning tone, not a red "Security Alert": red is only for threats (design
   guide, rule 2).

k. **`UI-3a-report.md`** was committed empty in `befec33`. Restored from the
   text rebuilt from the UI-3a session's chat report, unchanged (`40fe1af`).

Two more:

1. **"Visitors inside now"** is the fifth number on Live, linked to
   `/visitors` (the old "Visitors On Campus": visitors whose status is
   Checked In). "Total Persons" is not carried over.
2. **`DemoDashboardUiContractTests`.** The tests that read old Home markup are
   rewritten for the two new pages. The "no outside hosts" and "minimum font
   size" checks are carried over to both pages. Not dropped.

For the report only, not fixed here: the top-bar status pill is read without
a scope, so a scoped Operator's pill counts all cameras. It goes under "for a
later batch".

## Every function of `Home.razor` today, and where it goes

| Today | New design |
|---|---|
| Route `/`, `[Authorize]`, any role | Overview at `/` (Admin); Live at `/live` (every role) |
| Header, eyebrow, "Last synchronized ... PKT" | `PageHeader` on both; time and monitoring status on the right of Live |
| "Open Live Operations" (to `/entry-exit`) | Removed: Live is that page. "See all activity" goes to `/activity` |
| Refresh button | Live updates itself; Overview keeps Refresh |
| Error bar with the raw exception text | An error line with Retry; loaded data stays; no exception text |
| Tile: Total Persons | Removed (answer 1) |
| Tile: Cameras Online N / M | Overview health card; Live camera tiles |
| Tile: Active Alerts (newest 50) | "Open alerts" on both, by the `OpenAlertCounter` rule (newest 100) |
| Tiles: Entry Today, Exit Today | Both: only when access records exist today, else the line from the brief |
| Tile: Visitors On Campus | Live: "Visitors inside now" (answer 1) |
| Tile: Vehicles Today | "Vehicles seen" on both (answer h) |
| Operational Zone Overview | Removed (brief): no camera has a location. Camera tiles replace it |
| Priority Alerts (top 3) | Live "Needs attention"; Overview "To do". The title cut at the first `:` and the "Evidence preserved" claim go |
| Recent Security Activity (8 rows) | Live feed (8 from `GetActivityFeedQuery`). Alerts are not feed rows |
| "Export / Reports" link | Overview "Open daily report" |
| Operational Status strip (8 items) | Live footer line; Overview health cards. Real sources only |
| 10 s timer, dispose | Live: `LiveEventFeed`, one render a second, reload every max(RefreshSeconds, 10) s. Overview: timer reload. Both dispose |
| Role checks | None beyond `[Authorize]` today. The new pages show an action only to a role that can use it |
| Scope | Kept: every query takes the account's scope; cameras by `Scope.AllowsCamera` |
| Test records hidden | Kept |

Three of the eight old status items were not checks of their own: "Evidence
Storage" repeated database availability, "ANPR Engine" and "Facial
Recognition" repeated the Worker heartbeat. They are not carried over.

## Mockup elements with no source (left out, never faked)

- "Slow: 7% of frames skipped": the skipped-frame counters stay inside the
  Worker. `DeviceHealth` has Fps, ReconnectCount, EmptyReads and Details only.
- "Storage 62% used": nothing reads disk space.
- "Old records delete after 90 days": `Retention:*` is Worker configuration;
  the Web sees only the Worker's audit rows.
- "Last backup ... verified": the backup script records nothing the app reads.
- "1 photo could not be used": a refused photo is not kept. A refusal is an
  audit row, not an open task.
- "Control Room 1": no control-room name is stored.
- "Unknown visitor, seen 3 times in the last minute": one unknown record is
  one sighting (`SeenCount` is always 1).
- Live video and the face box (brief). "closes itself when fixed": alerts do
  not close themselves. "Register visitor", "Call supervisor": no such action.
- Feed filter chips and inline Acknowledge / Enrol / Dismiss: the brief asks
  for compact rows; the actions stay on `/alerts` and `/unknowns`.
- A camera filter in the `/activity` address: the page takes none, so a tile
  links to plain `/activity`.

## The health sources

- **Top-bar pill**: `MonitoringStatusPolicy.Read`, every 30 s, one verdict.
- **Health banner**: `HealthWatchService.Current`, one per Web process, every
  15 s: a Worker item, and one item per enabled camera that is offline past
  the CameraOffline threshold, each with its "since" time.
  `VisibleTo(scope)` filters the cameras.
- **`DeviceHealth` rows**: Worker, Web, event hub, recognition gallery,
  per-camera recognition, each camera (`LastFrameUtc`, `LastSeenUtc`).

The new pages use the banner snapshot for "offline" and "since", and the
rows for "not responding", "online" and the service lines.

## How a signed-in user without permission reached sign-in

- A full page request: the cookie option `AccessDeniedPath = "/login"`.
- Inside the app: `Routes.razor` showed `RedirectToLogin` to everyone.

Fix (Step 4): a `/no-access` page for any signed-in role (PageHeader, one
line, "Go to Live"); `AccessDeniedPath = "/no-access"`; in `Routes.razor` a
signed-in user gets the same view in place, a user who is not signed in still
goes to sign-in.

## New Core code (no schema change, no `IFaceDatabase` change)

All in `CampusGuard.Core/Application/Dashboard/`, except the audit reader.

| File | What |
|---|---|
| `LiveBoard.cs` | `GetLiveBoardQuery`: today's numbers and the facts of each in-scope camera, from one read of today's access logs and plate reads. `TodayNumbers.From` is the pure rule (each known person once) |
| `CameraTiles.cs` | The tile state (answer c), the order (offline first), the words |
| `NeedsAttention.cs` | Open alerts and offline devices merged, most serious first, cap 4 |
| `OverviewBoard.cs` | To do from counts; the four health cards; `GetServiceHealthQuery`; `GetPeopleWithoutCameraPhotoQuery` |
| `Audit/StaffChanges.cs` | Audit rows in plain words (answer a) |

## Tests that pin the old page, the shell or the menu

- `DemoDashboardUiContractTests`: four tests read old `Home.razor` markup; two
  read it and its stylesheet for font sizes and outside hosts (answer 2); one
  pins 23 routes.
- `Ui1NavigationModelTests`: 10 Admin items, "Live -> /", 23 routes, `/` open
  to all roles, 22 and 24 palette lines, the eight shortcuts, the home label.
- `Ui1ShellContractTests`: the bell on the first page going to Alerts
  (answer g); the drawer's `_recentAlerts` loop; four
  `OpenAlerts.RefreshAsync()` calls in the layout.
- `Sec1AuthorizationTests`: `Routes.razor` keeps `MustChangePasswordGate`.
- Not expected to change: `MonitoringStatusUiTests`, `Ops2HealthWatchTests`,
  `Ui1SectionTabsTests`, `DemoThemeFidelityUiContractTests`.

## Working notes

- New files are CRLF. Check `git ls-files --eol` after every edit;
  `MainLayout.razor` and `Program.cs` may be mixed.
- Component rules are in `docs/ui/COMPONENTS.md`: `uic-` classes for shared
  parts, no colour in a stylesheet outside the tokens, and class names avoid
  the words the old global sheets repaint ("card", "panel", "title", "top",
  "active", "danger", "status" ...).
- Hand check: the `/verify` scratch procedure, a port other than 5193, 5194
  and 5300, one scratch account per role, no image opened, the scratch folder
  deleted, no sign-in helper committed.
