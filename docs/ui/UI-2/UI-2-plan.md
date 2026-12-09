# UI-2: All activity, live in two panels (plan)

Branch `ui/ui-2`, from `master` at `dae2e9f`. Date: 2026-12-09.

This file holds what Step 0 found and what the owner agreed. A later session
that takes over needs only this file and a note saying which step is done.

## What the batch builds

One new page, `/activity`: Observations on the left (what cameras and ANPR
saw), Access records on the right (entries, exits and denials), newest on
top, Top 10 / 20 / 50 / 100 per panel, live. Plus the Core query behind it,
its place in the menu, and a first set of shared components under
`Components/UI/` for the page redesigns that follow.

No schema change. No new or changed `IFaceDatabase` method. No new NuGet
package. No existing page's markup, route or `[Authorize]` attribute changes.

## Step 0 findings

### Branch
`ui/ui-1`, `master` and `origin/master` were all `dae2e9f`, tree clean.

### Evidence routes (existing, reused, no new route)
- Face snapshots: `GET /snapshots/{name}` (`Services/FaceSnapshotEndpoint.cs`).
  Names accepted by `FaceSnapshotFiles.IsSupported` (`match_`, `unknown_`,
  review names, `.jpg`).
- Plate crops: `GET /plate-snapshots/{name}` (`Services/PlateSnapshotEndpoint.cs`).
  Names accepted by `PlateCropFiles.IsSupported` (`plate_*.jpg`).
- Both need a signed-in account only, then ask `EvidenceAccess.CanReadFile`:
  Admin gets every file; a Viewer or scoped Operator gets 200 when a record
  that owns the file is in scope (access log by camera OR person, plate event
  by camera) and 404 otherwise. Both answer `no-store`.

### Refresh interval
- `/entry-exit` and `/vehicles` read `DashboardSettings.RefreshSeconds`
  (default 3, minimum 2). Home, Alerts and System health use a fixed 10 s.
- Agreed for `/activity`: `max(RefreshSeconds, 10)` seconds, and the label
  shows the real number ("Updates every 10 s").

### localStorage
- UI-1 has no general helper: only the theme, inline in `App.razor`, with
  try/catch.
- Pattern to follow: a collocated module (`HealthBanner.razor.js`), imported
  with `JS.InvokeAsync<IJSObjectReference>("import", "./" + Assets["..."])`,
  storage calls inside try/catch. `/activity` gets `Activity.razor.js`;
  `App.razor` is not touched.

### Tests
- No bUnit (xunit only). `Ui1SectionTabsTests` renders a component with the
  framework's `HtmlRenderer`; the shared components get render tests the same
  way.
- Test database: a throwaway `SqliteFaceDatabase` on
  `TestTempRoot.NewPath(...)` (the `TempDb` pattern of
  `SimulatedDataIsolationTests`). `MockFaceDatabase` seeds demo rows, so exact
  lists cannot be asserted against it.

### Data
- `AccessLog.EventClassification` is `Access` or `Observation`
  (`Domain/Common/EventTaxonomy.cs`); `PlateEvent` rows are always
  observations.
- The Worker's live `AccessLogDto` differs from what the queries build for
  the same row: unknowns are `Unknown` / `Unknown` / `""` in a push and
  `Unknown #12` / `Visitor` / `-` from `GetRecentAccessLogsQuery`. A push
  carries no `AccessAuthorityRevoked`, `IsSimulated` or `EvidenceExpiredUtc`.
- Plate events have no simulated flag.
- Records the Web writes itself (card scans from the testing tools, the mock
  simulator) do not pass through `LiveEventFeed`; only the Worker publishes.
- `Application/Activity/Queries/GetRecentActivity.cs` (`GetRecentActivityQuery`,
  `ActivityEventDto`) already exists and no page uses it. It is left alone.

### Guard tests that shape the steps
- `Ui1NavigationModelTests.EveryRoutablePage_IsInTheMenuOrOnTheNamedExclusionList`
  fails when a page exists without a menu entry, and `EveryTabRoute_IsARealPage`
  fails the other way round: the page and its menu tab land in one commit.
- `g a` is Attendance (`Shortcuts_KeepTheirEightLetters_ForAnAdmin`).
- `Ui1ShellContractTests.ShellRules_AreScopedToShellClasses` allows only the
  two token blocks (`:root`, `html[data-theme="dark"]`) without a `ui1-`
  class; new tokens go inside those blocks.
- Older global sheets repaint class names by substring (`card`, `panel`,
  `title`, `top`, `stat`, `filter`, `-badge`, `-chip`, `-drawer` ...). The
  word list is in `Ui1ShellContractTests`.

## Agreed decisions

Proposals 1 to 6 and 8 agreed as proposed; 7 changed by the owner.

1. **Menu tab lands with the page (Step 3).** Step 5 keeps the palette focus
   fix.
2. **No `g a` shortcut** for `/activity`. The palette line comes from the tab.
3. **Query gets a device filter and per-device counts.**
   `GetActivityFeedQuery(ObservationCount, AccessCount, Scope,
   IncludeSimulated = false, Device = null)`. Top N is taken after the device
   filter; `ObservationsToday` / `AccessToday` follow the filter;
   `TodayByDevice` (unfiltered) feeds the chips.
4. **A chip is enabled** when the (in-scope, enabled) camera list has a device
   of that kind OR today has a record of that kind. Otherwise it is disabled
   with "none connected yet".
5. **Unknowns are always named "Unknown person"** by the mapper, with no
   registration no and no person type, so a pushed record equals a loaded one.
6. **`MatchScore`** is a field of `ActivityRecordDto`; only the Admin drawer
   renders it.
7. **Colours are shared, not page-local (owner's change).** Add to the UI-1
   shell tokens stylesheet, under new names: the missing tones (indigo for
   plate reads, sky blue for exits) and a set of header-fill variables that
   pass 4.5:1 with white text in BOTH themes. No existing token's value
   changes. `StatusBadge`'s `Tone` enum maps to these. The report gives the
   contrast of each fill in both themes.
8. **Reload every `max(RefreshSeconds, 10)` seconds.**

"Will do unless you object" list: all agreed.

- **Device kind** (`ActivityDevices.Kind`): "rfid" in the id gives CardReader
  (checked first, as today); a registered camera with operational purpose
  `FaceAccess` gives FaceTerminal, with `Anpr` gives Anpr, any other
  registered camera gives Camera; anything else gives AccessDevice. Plate
  events are always Anpr. `GetAccessEventsQuery` maps the kinds back to its
  three labels (`RFID Card`, `Face Access`, `Access Device`): same output.
- **Watchlist** = the stored category `Blacklist`. (Camera Matches also asks
  whether the person is blacklisted now; a pure mapper cannot.)
- **Outcome words**: face observations through `CameraMatchOutcome.Classify`:
  Matched/Verified = "Recognised"; NoMatch = "Unknown person"; Watchlist =
  "Watchlist"; CoverageReview = "Identity unverified"; Rejected, ManualReview,
  LivenessFailed, Unclassified = "Needs review"; Historical = "Authority
  revoked" (slate, with the alert box). Access rows: Grant + Exit = "Exit",
  any other Grant = "Entry granted", Reject = "Denied", anything else =
  "Needs review". Plate rows: "Plate read", or "Watchlist plate" when the
  category is `Blacklist`.
- **Simulated rule** applies to access logs only.
- **Access panel fill**: the candidates are the recent window plus today's
  rows, so a panel is never empty while its today count is above zero.
- **Revoked flag on pushes**: the page applies
  `AccessAuthorityProjection.Apply` before mapping, as Camera Matches does.
- **"Create incident"** has its own Admin/Operator check
  (`NavigationModel.CanOpen("/incidents")` is true for a Viewer).
- **Web-written records** appear at the next reload.
- **Class names**: page classes start with `act-`, shared component classes
  with `uic-`; neither uses a repainted word; a test guards both.
- **`GetRecentActivityQuery`** is left alone.

### Owner's additions with the "go"

- **Plan file first** (this file), committed as the first commit of Step 1.
- **Shared components** under `Components/UI/`, not markup inside
  `Activity.razor`: `PageHeader` (title, one-line purpose, actions), `Panel`
  (container with header and footer), `StatusBadge` (one `Tone` enum mapped to
  the UI-1 tokens), `FilterChips`, `TopNSelect`, `EmptyState` (icon, title,
  one line, optional action), `SideDrawer` (Esc, focus kept inside, focus
  returned on close). Each has its own `.razor.css` on the UI-1 tokens and a
  short example in `docs/ui/COMPONENTS.md`. Existing pages are not changed to
  use them. Render tests with `HtmlRenderer`, as `Ui1SectionTabsTests` does.
  Class prefix avoids the repainted words; the class-name guard test covers
  `Components/UI/`.
- **One extra check**: measure one `GetActivityFeedQuery` call on a throwaway
  SQLite database seeded with 20,000 access logs and 2,000 plate events for
  today; the time goes into the report. Over 300 ms: tell the owner before
  Step 4. No database method is added to fix it.

### Two points the session adds (to confirm in the report)

- **`Tone` has an eighth value, `Exit`** (sky blue). The owner's list has
  seven (Info, Success, Warning, Danger, Device, Plate, Neutral) and also asks
  for a sky blue tone for exits; a badge cannot show it without a value.
- **`FocusTrap`** is an eighth small component under `Components/UI/`: it
  keeps Tab inside its content and returns focus to the opener when it goes
  away. `SideDrawer` uses it, and so does the Ctrl K palette (the UI-1
  leftover of Step 5), so the rule exists once.

## Design

### Core (`CampusGuard.Core/Application/Activity/`)
- `ActivityDevices`: `Kind(sourceId, cameras)`, `DisplayName(sourceId)`,
  `AccessSourceLabel(kind)`, `KindsOf(camera, cameras)` (what a camera can
  produce: its face kind when the face pipeline runs, Anpr when the plate
  pipeline runs).
- `ActivityRecordDto`: key (`F{id}` / `V{id}`), row id, local time, panel,
  device kind, device display name, raw source id, subject kind, display name
  or plate text, person id, registration no, person type, direction, stored
  decision, category, outcome, evidence file name (null when expired or not a
  servable name), related event id, simulated flag, authority-revoked flag,
  watchlist flag, match score. No CNIC, date of birth or address.
- `ActivityRecordMapper` (pure, static): `From(AccessLogDto, cameras)`,
  `From(PlateEventDto, cameras)`, and the same for database rows. Every
  overload ends in one private function per stream, so a pushed record and a
  loaded record are equal.
- `GetActivityFeedQuery` / `ActivityFeedDto(Observations, ObservationsToday,
  Access, AccessToday, TodayByDevice, ConnectedDevices)`. Counts are clamped
  to 10, 20, 50, 100 (anything else = 10). Scope as the existing queries
  apply it (access logs by camera OR person, plate events by camera),
  over-fetch then trim.

### Web
- `Components/UI/`: the shared components, class prefix `uic-`, tones by
  `data-tone` attribute (attribute values are not repainted).
- `wwwroot/css/campusguard-ui1-shell.css`: new tokens only, inside the two
  token blocks.
- `Components/Pages/Activity.razor` (+ `.razor.css`, `.razor.js`):
  `@rendermode InteractiveServer`, `[Authorize]`, scope from
  `CurrentUserScopeService`.
- Live: `LiveEventFeed.SubscribeAccessEvents` / `SubscribePlateEvents` with
  `ReadLiveScopeAsync`; pushed records go to a queue that a one-second loop
  drains (one render a second at most); reload every
  `max(RefreshSeconds, 10)` s; Pause stops both and counts what is new.
- Remembered per browser (localStorage, try/catch): Top N per panel, card or
  compact view, device chip. "Show test records" (Admin) is never remembered.
- `NavigationModel`: "All activity" gets a first tab "Live view" =
  `/activity`, every role.

## Steps and commits

| Step | Content |
| --- | --- |
| 1a | This plan file |
| 1b | Characterization test of `GetAccessEventsQuery`, then `ActivityDevices`, with the query switched to it |
| 2 | `ActivityRecordDto`, mapper, query, tests; the 20,000 + 2,000 row timing |
| 2b | Shared components, the new tokens, `docs/ui/COMPONENTS.md`, render and guard tests |
| 3 | The page (layout, panels, cards, compact view, chips, Top N, empty state) with its menu tab and the navigation tests |
| 4 | Live updates, pause, remember-per-browser, drawer |
| 5 | Palette: Tab stays inside, focus returns to the opener |
| 6 | `docs/ui/UI-2/UI-2-report.md`, `docs/ui/NAVIGATION.md`, full suite |

Hand check after Step 5, by the `/verify` scratch procedure (empty scratch
SQLite folder under `%TEMP%`, mock hardware, port 5291, one scratch account
per role, nothing copied from live data, no image opened, scratch folder
deleted afterwards, sign-in helper outside every commit).

Rules that hold for every step: stage by explicit path, never push, never
rewrite history, one commit per step, `git branch --show-current` before
every commit, line endings preserved (new files CRLF).
