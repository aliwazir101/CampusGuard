# UI audit: every page before the redesign

Done 2026-12-11 on `ui/ui-pages` (`b3d47a3`). The fixes are in
`docs/ui/PLAN/UI-PLAN.md`; the section numbers below (5.x) point there.
Pictures: `D:\CGTmp\ui-audit\before\<page>\` (458 pictures, 29 folders,
outside the repo).

## Method

- A scratch run of the Web under `%TEMP%`, port 5377, mock hardware and the
  mock simulator, never the live paths. Generated data only: 1,000 people
  (988 with generated enrolment folders, no real face image), 200 vehicles,
  150 cards, 6 cameras, 5 accounts, visitors, incidents, alerts, areas and
  profiles. A second scratch run (port 5378) with an empty database for the
  first-run states (`empty-*` pictures).
- 119 screenshot jobs, none failed: every page and state in light at
  1366 x 768, plus dark and 390 px wide for the pages not yet redesigned;
  dialogs, tabs, panels, and the Admin, Operator and Viewer views.
- Each picture has a text file and a `.metrics.json` measured in the
  browser: sideways scroll, text under 12 px, contrast under 4.5:1, click
  targets under 28 px, clickable things that are not buttons, fields
  without a label, number of buttons and number blocks, page height.
- The code of every page was read for functions, role checks, deep links,
  refresh timers, what a list loads, and the tests that pin it.

## Pages

30 routes. In the menu (24): `/`, `/live`, `/activity`, `/entry-exit`,
`/camera-matches`, `/alerts`, `/unknowns`, `/incidents`, `/visitors`,
`/persons`, `/vehicles`, `/credentials`, `/attendance`, `/reports`,
`/analytics`, `/cameras`, `/access-profiles`, `/restricted-areas`, `/users`,
`/system-health`, `/system-logs`, `/audit`, `/anpr-dataset`,
`/anpr-readiness`. Outside the menu (6): `/login`, `/change-password`,
`/no-access`, `/not-found`, `/Error`, `/coming-soon/{ModuleName}`.

## Scores

✓ passes, ~ partly, ✗ fails, – does not apply. Rules as in UI-PLAN section 1.

| Page (folder) | Look | Words | Noise | Actions | Structure | Scale | Consistency | Screens | Honesty |
|---|---|---|---|---|---|---|---|---|---|
| Cameras list (`cameras`) | ✗ | ✗ | ✗ | ✗ | ~ | ~ | ✗ | ✗ | ~ |
| Camera form (`cameras`) | ✗ | ✗ | ~ | ~ | ✗ | – | ~ | ✗ | ~ |
| Top-bar pill (`shell`) | ✓ | ✗ | ✓ | ✓ | ✓ | – | ✗ | ✓ | ✗ |
| People list (`people`) | ✗ | ✗ | ✗ | ~ | ✗ | ✗ | ✗ | ✗ | ~ |
| People forms (`people`) | ✗ | ✗ | ~ | ✓ | ~ | – | ~ | ✗ | ✓ |
| Compare, Records to fix (`people`) | ✗ | ✗ | ~ | ✓ | ✗ | ~ | ~ | ~ | ✓ |
| Sign-in, change password (`sign-in`) | ✓ | ~ | ✓ | ✓ | ✓ | – | ✓ | ✓ | ✓ |
| Small pages (`small-pages`) | ✗ | ✗ | ✓ | ~ | ✓ | – | ✗ | ~ | ✓ |
| Shell (`shell`) | ✓ | ~ | ✓ | ✓ | ✓ | – | ~ | ~ | ~ |
| Overview (`overview`) | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ |
| Live (`live`) | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ |
| All activity (`activity`) | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ |
| Alerts (`alerts`) | ✓ | ~ | ✓ | ✓ | ✓ | ✓ | ✓ | ~ | ✓ |
| Unknown faces (`unknowns`) | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ |
| Camera sightings (`camera-matches`) | ✗ | ✗ | ✗ | ✗ | ~ | ✗ | ✗ | ✗ | ✗ |
| Vehicles (`vehicles`) | ✗ | ✗ | ✗ | ~ | ✗ | ✗ | ✗ | ✗ | ✗ |
| Users & roles (`users`) | ✗ | ✗ | ~ | ~ | ✓ | ~ | ✗ | ✗ | ✓ |
| Incidents (`incidents`) | ✗ | ✗ | ✗ | ✗ | ~ | ✗ | ~ | ✗ | ✗ |
| Visitors (`visitors`) | ✗ | ✗ | ✗ | ✗ | ✗ | ✗ | ~ | ~ | ✗ |
| Entry and exit (`entry-exit`) | ✗ | ✗ | ✗ | ~ | ✓ | ✗ | ✗ | ~ | ✗ |
| Daily reports (`reports`) | ✗ | ✗ | ✗ | ✓ | ~ | ✗ | ✗ | ✗ | ✗ |
| Trends (`trends`) | ✗ | ~ | ✗ | ✓ | ✓ | ✓ | ✗ | ~ | ~ |
| Attendance (`attendance`) | ✗ | ✗ | ✗ | ✓ | ✗ | ✗ | ~ | ✗ | ✗ |
| Cards & tags (`credentials`) | ✗ | ✗ | ✗ | ~ | ✓ | ✗ | ✗ | ~ | ~ |
| Restricted areas (`restricted-areas`) | ✗ | ✗ | ✗ | ✗ | ✓ | ✗ | ~ | ✗ | ✗ |
| Access profiles (`access-profiles`) | ✗ | ✗ | ✗ | ✓ | ✓ | ~ | ~ | ~ | ~ |
| System health (`system-health`) | ✗ | ✗ | ~ | ✓ | ✓ | ✓ | ✗ | ✗ | ~ |
| System logs (`system-logs`) | ✗ | ~ | ✓ | ✓ | ✓ | ✗ | ~ | ✗ | ~ |
| Audit log (`audit`) | ✗ | ✗ | ✓ | ✓ | ✓ | ✗ | ✗ | ✗ | ~ |
| ANPR tools (`anpr-dataset`, `anpr-readiness`) | ✗ | ~ | ~ | ✓ | ✓ | ~ | ~ | ✗ | ✗ |

## Measured (light theme, 1366 x 768, the page's main state)

No page scrolls sideways at 1366 px or at 390 px, in either theme. Every
older page shows a keyboard focus outline, except one filter field on
Camera sightings.

| Page | Page height px | At 390 px | Buttons | Texts under 12 px | Smallest px | Contrast failures light / dark | Inline style blocks |
|---|---|---|---|---|---|---|---|
| Cameras | 1,055 | 4,238 | 16 | 74 | 11 | 7 / 0 | 1 (2,217 lines) |
| People | 1,508 | 3,398 | 33 | 33 | 9 | 7 / 8 | 5 |
| Vehicles (plate reads) | 1,550 | 2,937 | 57 | 433 | 10.5 | 100 / 0 | 1 (1,808 lines) |
| Vehicles (registered) | 1,233 | 28,285 | 212 | 1,257 | 10.5 | 9 / 0 | 1 |
| Cards & tags | 1,409 | 3,458 | 156 | 2 | 11 | 1 / 0 | 1 (1,376 lines) |
| Camera sightings | 1,402 | 3,119 | 31 | 0 | – | 2 / 2 | 0 |
| Entry and exit | 1,280 | 2,670 | 26 | 27 | 11 | 1 / 0 | 2 |
| Incidents | 1,251 | 2,943 | 23 | 110 | 10 | 24 / 8 | 0 |
| Visitors | 1,746 | 4,619 | 49 | 6 | 11 | 0 / 0 | 0 |
| Attendance (day) | 55,009 | 56,544 | 9 | 940 | 11 | 0 / 0 | 0 |
| Daily reports (records) | 1,517 | 2,627 | 11 | 38 | 10.5 | 25 / 3 | 1 |
| Trends | 1,353 | 1,711 | 3 | 57 | 11 | 0 / 0 | 1 |
| Access profiles | 1,793 | 3,832 | 11 | 7 | 11 | 2 / 0 | 0 |
| Restricted areas | 1,344 | 3,006 | 12 | 34 | 11 | 2 / 0 | 0 |
| Restricted areas (editor open) | 1,344 | 3,006 | 20 | 4,066 | – | 4 / 0 | 0 |
| Users & roles | 1,096 | 1,605 | 20 | 25 | 10.4 | 0 / 5 | 1 |
| Users (what the account can see) | 1,096 | 1,605 | 23 | 25 | – | 2,008 / 0 | 1 |
| System health | 1,760 | 3,639 | 2 | 28 | 8 | 12 / 0 | 0 |
| System logs | 3,798 | 6,445 | 54 | 317 | 9.8 | 0 / 0 | 0 |
| Audit log | 1,010 | 1,312 | 7 | 40 | 9.4 | 0 / 7 | 0 |
| ANPR readiness | 1,689 | 3,519 | 3 | 32 | 11 | 12 / 35 | 0 |
| Overview, Live, All activity, Alerts, Unknown faces | 1,039 to 1,896 | – | 13 to 64 | 0 | – | 0 / – | 0 |

Speed with 1,000 people and 200 vehicles (one render on the server):
People 5.2 s (0.45 s before the enrolment folders existed); Attendance
about 50 ms but 714 KB of HTML with 940 rows; Vehicles 129 KB; Cards & tags
133 KB; the other pages 9 to 150 ms.

## Findings by page

Short form; the full lists and the fixes are in UI-PLAN.

- **Cameras & devices** (`cameras`, 5.1 to 5.3). Six number cards in
  technical words; NEVER / OFFLINE / ONLINE badges; "no worker heartbeat
  recorded"; "stream offline; worker heartbeat 0s ago"; "Office" four times;
  seven actions; a card list; light-theme status text at 1.5:1 to 2:1.
  Three-step wizard hides the page behind a white sheet; opens on USB
  camera; an offline camera cannot be edited; a rename orphans its records
  and assignments. Defect: `?cameraId=` and the top-bar search fill the
  search box with the stored name and the list then shows no camera. Empty
  database: "No cameras match these filters".
- **People** (`people`, 5.4 to 5.6). 5.2 s to open; everything loaded; tall
  cards, ten per page, no columns; half-screen detail with "80% Excellent";
  five number cards; tabs inside tabs; no edit, deactivate or bulk action
  exists; form opens on Student; exception text in errors; contrast 1.35:1
  ("OK"), 1.89:1, 2.45:1 ("Reset").
- **Sign-in, change password** (`sign-in`, 5.7). New look. Browser titles
  "Secure Gateway" / "Reset Credentials"; "Console Gateway"; "Invalid
  credentials".
- **Small pages** (`small-pages`, 5.8). Not found: two bare lines. Error:
  stock "Development Mode" text. Coming soon: unused, echoes the address.
  Reconnect box and toasts in fixed colours. A focus box on the title of
  every page after navigation.
- **Shell** (`shell`, 5.9). Search promises alerts it does not search;
  results can lead to a page the role cannot open; drawer headed "Alerts"
  over activity rows; fixed "PKT"; certificate thumbprint in the banner;
  site line "KUST Security Operations" is the development default.
- **Overview, Live, All activity, Alerts, Unknown faces** (`overview`,
  `live`, `activity`, `alerts`, `unknowns`, 5.10). Pass every measure (no
  small text, no contrast failure). Left: the older grouped-sightings list
  inside Alerts shows record numbers and file names; "Details for
  administrators" is a 24 px target; the camera template dialog is
  dark-only; Overview's "Open daily report" lands on invented figures.
- **Camera sightings** (`camera-matches`, 5.11). Three names; five cards,
  four counted in a 250-row window; history not reachable; chosen card dark
  navy with unreadable text in the light theme; filter boxes cut off at
  1366 px; raw scores for every role; whole-day read every 10 s.
- **Vehicles** (`vehicles`, 5.12). Six cards with cut-off lines, four of
  them counted in the newest 50 reads; four inner tabs; "Stored decision:
  Observed · Legacy/unidentified plate record — access authority
  unverified" on every card; 433 small texts, 100 contrast failures
  (ENTRY / EXIT at 1.3:1); registered list draws all 200 (28,000 px at
  390 px); reload every 3 s; `?plate=` ignored; no delete.
- **Users & roles** (`users`, 5.13). Heading and card numbers nearly
  invisible in the light theme; broken characters in the table heads and
  pager; three stacked buttons per row; "Create Access Handle"; temporary
  password lost on reload; Deactivate without a question; the scope dialog
  draws 1,000 tick boxes (2,008 contrast failures).
- **Incidents** (`incidents`, 5.14). Chosen incident title white on white
  (1.0:1); always-on "Evidence Hold is active."; four cards from a 500-row
  window; four inner tabs, up to twelve buttons; letter icons; stored type
  names; dialogs without Esc; about 1,000 statements per load.
- **Visitors** (`visitors`, 5.15). Cannot register a visitor without a door
  controller; five cards; tall cards, six per page; three-step wizard with
  sample values filled in; ID number unmasked in the detail; everything
  loaded; pager buttons 27 px.
- **Entry and exit** (`entry-exit`, 5.16). "Live Access Operations",
  "POLLING", a second clock; "Needs Attention" from a 100-row buffer;
  "Currently Inside" is a guess; newest-100 window; reload every 3 s; last
  table columns cut off at 1366 px; Testing Tools on the working page;
  "View All" links 18 px high.
- **Daily reports** (`reports`, 5.17). Opens on invented figures ("SECURE",
  87.5%, 98.4%, 92.4%, 84.1% ...); no daily report exists; gradient title
  with a focus box; emoji tabs; 25 contrast failures in the table; broken
  characters; whole range in memory; CSV not quoted.
- **Trends** (`trends`, 5.18). Title "Analytics"; seven cards; "Granted"
  means sightings; no Retry.
- **Attendance** (`attendance`, 5.19). 914 of 940 "Absent" at 00:25; page
  55,000 px tall, 940 rows that are not buttons, redrawn every 3 s; no row
  visible on the first screen; four inner tabs; nobody is ever present at a
  camera-only site.
- **Cards & tags** (`credentials`, 5.20). Three names; five cards; all 150
  cards drawn (156 buttons); "Rejected before person resolution"; Revoke
  without a question.
- **Restricted areas** (`restricted-areas`, 5.21). Fixed "POLICY ACTIVE";
  "ENFORCING" and "ALLOWED" shown when not true; five cards with letter
  icons; six buttons; the editor draws every person (4,066 small texts);
  saving changes camera roles.
- **Access profiles** (`access-profiles`, 5.22). Eight number blocks before
  the list; "Default-deny is active", "Participating in policy evaluation";
  one time window for all days; date badge compares UTC with local.
- **System health** (`system-health`, 5.23). "VisionWorker", "EventHub",
  "Live SignalR push", "Polling fallback"; text down to 8 px; 12 contrast
  failures; shows every camera to a scoped account; "Open Alerts" 12 px
  high and offered to a Viewer.
- **System logs** (`system-logs`, 5.24). Re-reads up to 42 files of 4 MB
  every 15 s; silent 6,000-line cap; 317 small texts.
- **Audit log** (`audit`, 5.25). Title invisible in the light theme; only
  the newest 200 entries; "LOGINSUCCEEDED", raw detail strings, ISO times;
  broken characters; Refresh does not reload.
- **ANPR dataset, ANPR readiness** (`anpr-dataset`, `anpr-readiness`,
  5.26). Developer tools, hidden by default; fixed colours, 35 contrast
  failures in dark; readiness shows fixed plate texts and "U20.8".
- **Role views** (`_roles`, and `as-operator` / `as-viewer` pictures in
  each folder). A Viewer or Operator who opens an Admin page gets the
  no-access page (correct). Read-only pages show a notice; a scoped
  Operator with nobody assigned reads "No people enrolled".

## Not checked

- Screen readers and a full keyboard walk of each dialog (only focus
  outlines and dialog roles were checked).
- The live Worker, real cameras and real pictures: the run used mock
  hardware and generated data.
- PostgreSQL: the run used SQLite.
- Printing, and the PDF and CSV files' content (read in code only).
- 1920 px wide.
