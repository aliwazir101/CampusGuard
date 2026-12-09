# UI-4 report: Overview and Live, the first screen

2026-12-09. Branch `ui/ui-4`, main checkout. Nothing pushed, nothing merged.

## 1. Commits

| Commit | What |
|---|---|
| `40fe1af` | docs: restore the UI-3a report (answer k) |
| `7a3e2e9` | UI-4-1: the plan, and the rules behind Overview and Live |
| `15bab9a` | UI-4-2: the Live page, its live updates, and the menu |
| `2c539c2` | UI-4-3: the Overview page replaces the old first page |
| `bdc1a06` | UI-4-4: three small fixes |
| this commit | UI-4-5: hand check, three fixes, this report (branch tip) |

No schema change, no new or changed `IFaceDatabase` method, no new package.

## 2. The old first page, function by function

| Old `Home.razor` | State | Where it is now |
|---|---|---|
| Route `/`, any signed-in role | moved | Overview at `/` (Admin only); Live at `/live` (every role). An Operator or Viewer asking for `/` is sent to `/live` by the server, before any page is drawn |
| Header, "Last synchronized" | kept | `PageHeader` on both; Live shows the time and the monitoring status |
| "Open Live Operations" | removed | Live is that page. "See all activity" goes to `/activity` |
| Refresh button | kept | Overview. Live updates itself |
| Error bar with the raw exception text | changed | A plain line with Retry; loaded data stays on screen; no exception text |
| Tile: Total Persons | removed | Answer 1 |
| Tile: Cameras Online | moved | Overview health card; Live camera tiles |
| Tile: Active Alerts | kept | "Open alerts" on both, by the `OpenAlertCounter` rule |
| Tiles: Entry Today, Exit Today | kept | Shown only when access records exist today; else the line "Entries and exits appear here when a door terminal or card reader is connected." |
| Tile: Visitors On Campus | moved | Live: "Visitors inside now", linked to `/visitors` (answer 1) |
| Tile: Vehicles Today | kept | "Vehicles seen", "plate reads" (answer h) |
| Operational Zone Overview | removed | No camera has a location. The camera tiles replace it |
| Priority Alerts (top 3) | moved | Live "Needs attention" (cap 4); Overview "To do" |
| Recent Security Activity (8 rows) | moved | Live feed: 8 rows from `GetActivityFeedQuery` |
| "Export / Reports" link | moved | Overview "Open daily report" |
| Operational Status strip (8 items) | moved | Live footer line; Overview health cards. Three of the eight repeated another item and are gone (plan) |
| 10 s timer, dispose | kept | Live: live events plus a reload every max(RefreshSeconds, 10) s. Overview: the reload. Both dispose |
| Scope, test records hidden | kept | Every read takes the account's scope |

## 3. The mockup, element by element

Shown, from real records:

- Live: "Needs attention" (open alerts and offline cameras, most serious
  first), one tile per enabled in-scope camera (state, newest picture,
  sightings today), five numbers, the feed, the footer line.
- Overview: health cards (cameras, recognition, database, alert delivery),
  "To do", six numbers, "Recent changes by staff", "Open daily report".
- A Viewer sees the same alerts with "Tell your supervisor" and no action.

Left out, because nothing in the system can tell it:

- "7% of frames skipped", "Storage 62% used", "Old records delete after 90
  days", "Last backup verified", "1 photo could not be used", the control-room
  name, "seen 3 times in the last minute".
- Live video and the face box; "closes itself when fixed"; "Register visitor";
  "Call supervisor".
- Feed filter chips and Acknowledge / Enrol / Dismiss inside the feed: those
  actions stay on `/alerts` and `/unknowns`.
- A camera filter behind a tile's "See records": `/activity` takes none.
- The alert delivery card when no alert email was ever recorded (the card has
  no source then; it appears with the first delivery).

The reasons are in `UI-4-plan.md`, "Mockup elements with no source".

## 4. Tests

Before UI-4: 2472 passed, 2 skipped. Now: 2627 passed, 2 skipped (the opt-in perf harness). Build: 0 warnings,
0 errors. New files: `Ui4BoardTests`, `Ui4LivePageTests`,
`Ui4OverviewPageTests`, `Ui4SmallFixesTests`, and the host `Ui4PageHost`.

Existing tests changed (none deleted, none weakened):

| Test | Change | Why |
|---|---|---|
| `DemoDashboardUiContractTests`: four `Dashboard_...` tests | Now `FirstPages_PreserveAccessObservationAndAlertSeparation`, `FirstPages_UseRuntimeNumbersInsteadOfHardCodedDemoCounts`, `Live_ShowsEightRecentMixedRows`, `Overview_ShowsOnlyHealthCardsThatHaveASource_AndNoSchematicZone` | They read `Home.razor` markup; the same rules are now checked on the two new pages |
| `ApprovedUiFiles_DoNotUseMiniatureOperationalText`, `ApprovedUiFiles_AreStaticAndDoNotCopyStitchRuntimeDependencies` | Read Overview and Live and their sheets | Answer 2: minimum font size and "no outside hosts" carried to both pages, with `@import` and `url(` added for the sheets |
| The route list in the same file | `/live` added | New page |
| `AnprAuthorityBoundaryTests`: the "home" case | Now `ANPRA2_TheLivePageShowsAPlateReadAsAnObservation` | `Home` is gone; the rule is checked on Live |
| `HistoricalAuthorityProjectionTests`: the "home" case | Now `P9_TheLivePageIdentifiesHistoricalGrant` | Same |
| `Ui1NavigationModelTests.Admin_SeesTenItemsInThreeGroups` | Now `...ElevenItems...` | The Live item |
| `Home_IsOverviewForAnAdmin_AndLiveForTheOthers` | Now `TheFirstItem_...`; Live is `/live` | The split |
| `Shortcuts_KeepTheirEightLetters_ForAnAdmin` | Now `Shortcuts_KeepTheirLetters_AndLiveIsL_ForAnAdmin` | Answer f: `g l`, `g h` |
| Route, palette and "pages outside the menu" counts | One more route (`/live`), `/no-access` outside the menu | New pages |
| The router test | Expects `AnswerWhenRefused` and the Live redirect | The no-access fix; someone not signed in still goes to sign-in (new test) |
| `Ui1ShellContractTests` | The bell opens the panel on every page (it went to Alerts on the first page); nine shortcut letters, not eight | Answers g and f |
| `Ui2ComponentsTests.OnlyTheRebuiltPages_UseTheComponents` | List gains Live, Overview, NoAccess | New pages use the shared parts |
| `Ui3UnknownsHelpersTests`: files with no record | Renamed; a whole frame whose face crop has no record is now expected in the list | Answer i |

## 5. Hand check

Scratch folder under `%TEMP%`, empty database filled by a script, mock
hardware, port 5291, no Worker, no camera, no image opened.

| Check | Admin | Operator (Gate A only) | Viewer (Gate A only) |
|---|---|---|---|
| Lands after sign-in | Overview | Live | Live |
| Asking for `/` | Overview | Sent to Live, full request and in-app | Same |
| Open alerts: page, sidebar badge, bell, `/alerts` | 2, 2, 2, 2 | 1, 1, 1, 1 | 1 on Live; no badge, by design |
| Cameras shown | Gate A, Gate B; "1 turned off" | Gate A only | Gate A only |
| Alert action | "Open alert" | "Open alert" | "Tell your supervisor" |
| A forbidden page | n/a | No-access view with "Go to Live", in the shell, no sign-in form | Same |

Also checked:

- Every Overview link: cameras, alerts, unknown faces, incidents, people,
  daily report, system health, add person, audit log. All open their page.
- Not signed in: `/`, `/live`, `/cameras`, `/no-access` go to sign-in.
- Live updates: a sighting written to the database appeared at the next
  reload; one event published to the scratch `/eventHub` the way the Worker
  does appeared in under a second, marked new.
- Camera rule (answer c): Gate B showed "Not responding" first; once the
  banner listed it, the tile said "Offline since 22:44", it appeared in
  "Needs attention" and in Overview's "To do", without a reload.
- Notification panel: "Unknown person" in the warning tone, watchlist rows in
  red, display names ("Gate B", no brackets).
- 375 px wide, light and dark, on Live, Overview and the no-access view: no
  sideways scroll, no text under 12 px, no click target under 40 px.
- `g l` and `g h`.

Found in the hand check and fixed in this commit:

1. Overview's recognition card said "Running, OK" beside the top bar's
   "Recognition unavailable" when the Worker reports but recognition has not.
   It now says "State not known" in the warning tone.
2. A camera tile without a picture said "No picture yet today" twice.
3. The tile's picture kept the shared 220 px width instead of filling the tile.

Could not be checked by hand:

- Real pictures on the tiles and in the feed (no images in the scratch run).
  The page tests cover the picture address and the expired case.
- The whole-frame files on Unknown faces (answer i): no files in the scratch
  run. Covered by the helper and page tests.
- The alert delivery card and the entry/exit numbers: the scratch database had
  no delivery and no access record. Covered by tests.
- A real Worker and real cameras: the pilot was not touched.

## 6. Three standing points

- Background tasks that failed: one `dotnet test` run in Step 2 hung in its
  build step. It was stopped, the solution was rebuilt, and the tests were run
  again with `--no-build`. Nothing else failed. The scratch Web was stopped
  and started again once on purpose, to load the Step 5 fixes.
- No sign-in helper is committed. The helper scripts were in the session's
  scratch folder, outside the repository, and are deleted.
- The scratch folder is deleted, no scratch process is left, and the hub key
  variable is removed.

## 7. Not done, or not sure

- Live's footer says "Recognition service: running" from the Worker's
  heartbeat. In the one state fixed on Overview (Worker reporting, recognition
  silent) it still reads "running" while the status pill beside the clock says
  "Recognition unavailable". A real Worker reports both, so I left it.
- "Watchlist matches" counts sightings, not people: one person at two cameras
  is 2.
- A scoped Operator sees 0 "Visitors inside now" unless they host the
  visitor: visitors are scoped by host, as on `/visitors`.
- A tile's "See records" opens all of `/activity`, not that camera.

For a later batch:

- The top-bar status pill is unscoped: a scoped Operator's pill counts all
  cameras.
- The health banner (OPS-2c) prints the stored camera name with its
  `[Group: ...]` part; the new pages show the display name.
- The menu has "Live" and, under All activity, a "Live view" tab.
- `/alerts` asks for an enrolment photo of a person who has none (a 404 in
  the browser console, then the placeholder).

## 8. Manual checks for the owner

1. Sign in as an Admin: the first page is Overview, with health cards, "To
   do" and today's numbers. Click each "To do" button.
2. Compare three numbers: "Open alerts" on Overview, the red badge beside
   Alerts in the menu, and the count on `/alerts`. They must be equal.
3. Open Live. Walk past a camera: your row appears at the top of the feed
   within a second or two, and the camera's sightings go up.
4. Sign in as a Sub Control Room Operator: the first page is Live, with only
   that room's cameras. Type `/` in the address bar: Live again. Type
   `/cameras`: "You do not have access to this page", with "Go to Live".
5. Sign in as a Viewer: alerts show "Tell your supervisor", no button.
6. Click the bell on any page: the panel opens; an unmatched face reads
   "Unknown person" in amber, not red.
7. Unplug one camera for a few minutes: its tile says "Not responding", then
   "Offline since ..." when the banner lists it, and it joins "Needs
   attention" and Overview's "To do". Plug it back in.
8. Open Live on a phone, and switch the theme once.
