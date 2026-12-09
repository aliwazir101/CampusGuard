# UI-1: new shell and menu (report)

Branch `ui/ui-1`, from `master` at `4d2275b`. Date: 2026-12-09.

UI-1 replaces the 22-item menu named after features with a menu grouped by
the user's job, and changes the shell only: sidebar, top bar, a new tab
strip, the "Go to page" palette and one stylesheet of shared tokens. No
page's inside, route or `[Authorize]` attribute changed. No schema change, no
new NuGet package, no new database method.

The menu itself, the old-to-new table and the styling rules are in
[`docs/ui/NAVIGATION.md`](../NAVIGATION.md).

## Commits

| Step | Commit | What |
| --- | --- | --- |
| 1 | `cc3a9d0` | `NavigationModel` (the menu in one class) with tests; the six mockups as reference under `docs/ui/mockups/` |
| 2 | `ba3a9ca` | Shell tokens stylesheet, loaded last; Inter, Space Grotesk and Outfit served from `wwwroot/fonts/`; the Google Fonts `@import` removed from `app.css` |
| 3 | `806a3ce` | Sidebar drawn from the model; `OpenAlertCounter`, the one open-alert number |
| 4 | `ad0c178` | Tab strip (`SectionTabs.razor`); top bar restyled, every function kept; bell and drawer use the shared number |
| 5 | `11bbe90` | "Go to page" palette built from the model, by role |
| 6 | this commit | `docs/ui/NAVIGATION.md` and this report |

## What changes for each role

| | Before | After |
| --- | --- | --- |
| **Admin** | 22 items in 6 groups | 10 items in 3 groups (Daily work, Records, Setup); all 22 pages still in the menu as tabs, the two ANPR support pages only with `Ui:ShowSupportTools` (default off; by address they still open) |
| **Operator** | 18 items. Three of them (Cameras & Devices, Access Profiles, Restricted Areas) led to pages only an Admin may open | 6 items, 13 pages: Live, All activity (2), Alerts (3), Visitors, People & vehicles (3), Reports (3). The Admin-only pages are no longer offered. System Health and System Logs left the menu (Setup is Admin-only in the menu); both still open for an Operator, from the system state link in the top bar, and show their two tabs there |
| **Viewer** | 13 items. Two of them (Alerts, Restricted Areas) led to pages a Viewer may not open | 6 items, 11 pages: Live, All activity (2), Alerts (Unknown faces, Incidents), Visitors, People & vehicles (People, Vehicles), Reports (3). "Alerts" leads to Unknown faces. Cards & tags is hidden in menu and tab strip (the page itself is unchanged) |
| **Everyone** | The bell showed how many recent activity lines the drawer held (at most 6) | Sidebar badge, bell and drawer show one number: open alerts as the Alerts page counts them. A Viewer gets no number. The drawer says "N open alerts" with a link, then "Recent activity" over the list it always had |
| **Everyone** | Breadcrumb in the top bar | Tab strip under the top bar with the section name and its pages. Account name and role moved to the sidebar foot and the account menu |
| **Everyone** | Palette: 9 fixed lines for every role, some with broken icon characters | Palette lists the account's own menu with the new names; the old name is on the second line and is searchable; `g` shortcuts only for pages in the account's menu |

## Tests

- New: `Ui1NavigationModelTests` (the exact menu for each role, the support
  flag off and on, every tab route is a real `@page`, every routable page is
  in the model or on a named exclusion list, model roles equal the pages'
  `[Authorize]` roles, path matching, tab strip, commands, the palette filter,
  shortcuts), `Ui1OpenAlertCounterTests` (the number equals the Alerts page's
  count, scope, window, no number for a Viewer, a failed read, a late older
  read), `Ui1SectionTabsTests` (the tab strip rendered to HTML for each role),
  `Ui1ShellContractTests` (stylesheet last, tokens, every rule scoped to
  `ui1-` classes, class names clear of the words older sheets repaint, fonts
  local with licences, nothing loaded from another host, sidebar, top bar,
  drawer and palette contracts).
- Changed: `DemoDashboardUiContractTests.Navigation_UsesApprovedOperationalGroupsAndRoutes`
  asserted the old group names and hrefs inside `NavMenu.razor`. It now checks
  the three groups, the routes it always guarded and the count of 22 in the
  model, and that the sidebar has no list of its own. Route-and-role coverage
  moved to `Ui1NavigationModelTests` and is wider than before (all 22 routes,
  all three roles, against the pages' attributes).
- Targeted run (UI-1 tests plus the older tests that read the shell:
  `~Ui1`, `~UiContract`, `~MonitoringStatusUi`, `~Ops2HealthWatch`,
  `~Sec1Authorization`): **306 passed, 0 failed** at the end, green after
  every step. 141 of them are the new UI-1 tests.
- Full suite, once, at the end: **2159 passed, 0 failed, 2 skipped** of 2161
  (2 m 40 s). The two skipped tests are the opt-in perf harness, as always.
  No unrelated failure appeared.
- `dotnet build CampusGuard.slnx`: 0 warnings, 0 errors.

## Hand check

Scratch run by the `/verify` procedure: the Web only, on
`http://localhost:5291`, SQLite in an empty folder under `%TEMP%`
(`cg-verify-20261209T120129`), mock hardware, no Worker, no camera. Nothing
was copied into the folder. A script added three scratch accounts (Admin,
Operator, Viewer; random passwords that were never printed), a camera
assignment for the two scoped accounts and four synthetic alert rows (text
only). The scratch folder was deleted after the checks and no CampusGuard
process or listener was left.

How the browser was signed in, and what was left behind:

- A throwaway helper script served, on `127.0.0.1:5299` only, a form that
  posted a scratch account's user name and its real scratch password to the
  normal `/login-endpoint`. It did not skip or weaken the password check: the
  Web verified the password as for any sign-in. The script lived in the
  session's temp folder outside the repository, was stopped after the checks
  and deleted. No part of it is in any commit, and no sign-in code changed in
  this branch (`Program.cs` gained one service registration, nothing else).
- The three scratch accounts and their passwords existed only inside the
  scratch folder (its SQLite file and one JSON file). Deleting the folder
  deleted them; no account was created anywhere else.

Checked in the built-in browser, light theme unless noted:

- **Admin**: 3 groups, 10 items; `/incidents?alertId=5` marks Alerts in the
  sidebar and Incidents in the tab strip; sidebar badge 3 = bell 3 = Alerts
  page "Active Alerts" 3; drawer "3 open alerts" with its link, then "Recent
  activity"; account menu with Change password and Sign out; search box and
  its result card; with `--Ui:ShowSupportTools=true` on the command line the
  System section shows the two ANPR tabs.
- **Operator** (scoped to one camera): 2 groups, 6 items, "Live"; badge 2 =
  bell 2 = Alerts page 2 (the third open alert has no camera or person, so it
  is Main Control Room only); acknowledging one alert on the Alerts page
  turned badge and bell to 1 at once; palette has 14 lines and no Setup page;
  `g c` does nothing, `g p` opens People.
- **Viewer**: 6 items, "Alerts" leads to `/unknowns`, tabs Unknown faces and
  Incidents, no number on sidebar or bell, no number line in the drawer, the
  bell on the first page leads to `/unknowns`.
- **Dark theme**: sidebar and top bar stay navy; tab strip, palette and the
  account menu switch with the page; the switch works both ways.
- **Collapsed sidebar** (72 px, icons, names kept for screen readers) and
  **phone width** (375 px: slide-over sidebar opened by the top-bar button,
  closed sidebar out of the tab order, top bar wraps to two rows as before,
  tab strip scrolls sideways).
- **Offline**: the network list shows only `localhost:5291` requests; both
  shell fonts load from `/fonts/`.
- **Older `!important` rules**: computed styles of sidebar, top bar, tab
  strip and palette elements match the shell sheet (colours, sizes, radius).
- **Contrast** (computed from the token values): lowest pair is the search
  placeholder on its field, 5.7:1; group labels 7.0:1; tab text 7.6:1 light
  and 10.9:1 dark. Click targets in the shell are 40 px high or more.

Not checked by hand: Postgres and Mock database modes (the open-alert count
is one `GetRecentAlertsQuery`, unchanged, through the same handler in all
three); a real screen reader; browsers other than the built-in Chromium;
Urdu text in the shell (the fonts are the Latin subset; other scripts fall
back to the system font); the pilot's real data and cameras (by the brief).

## Other loads from another host

Asked for in the approval: after removing the Google Fonts `@import` from
`app.css`, nothing in `CampusGuard.Web` loads a font, script, stylesheet or
image from another host. What is left that looks like a web address:

- `wwwroot/lib/bootstrap/**`: licence and documentation links in comments,
  and the `http://www.w3.org/2000/svg` namespace inside embedded icons. No
  request is made.
- `Properties/launchSettings.json`: the JSON schema address and
  `http://localhost:5142`.
- `Program.cs`, `Services/LanHttps.cs`, `Configuration/HttpsSettings.cs`:
  localhost and example addresses in code and comments.
- `docs/ui/mockups/*.dc.html` (not served): they link Google Fonts and a
  local `support.js`; kept byte-identical as reference.

A test (`WebSources_LoadNoFontStyleScriptOrImageFromAnotherHost`) keeps this
true.

## Decisions to confirm

1. **Fonts are variable files.** One `.woff2` per family (Inter 100-900, Space
   Grotesk 300-700, Outfit 100-900) instead of one file per weight: three
   files, about 100 KB, and the pages' existing heavy weights (720 to 800)
   keep rendering. Source and SHA-256 in `wwwroot/fonts/SOURCES.txt`.
2. **Page text on offline PCs changes face.** Pages asked for Outfit and Inter
   from Google Fonts; a gate PC without internet has been showing the fallback
   font. Now they get the real fonts, so text looks slightly different there.
3. **Cards & tags is hidden for a Viewer in the tab strip too**, although the
   page lets a Viewer in. The approved rule says the tab strip follows page
   permission; the brief's menu limit says a Viewer should not be offered it.
   One line in the model (`HiddenFor`) decides; removing it shows the tab.
4. **Sign out is not red.** Red means critical only.
5. **The account's name and role are no longer in the top bar** (avatar and
   arrow only); they are at the sidebar foot and at the top of the account
   menu.
6. **`--ui-ground` (page ground `#F4F6F8`) is defined but not applied**: the
   page area keeps its current background, because page content is not
   restyled in this batch.
7. **Group labels are 12 px** (approved), the smallest text in the shell.

## Not done, or left as it was

- The first page still counts "Active Alerts" from its own query (newest 50).
  It showed the same number as the shell in the checks, but it is a second
  source until UI-4 rebuilds that page.
- The palette does not trap the Tab key: Tab from its text box moves to the
  page behind it. Arrows, Enter and Esc work; closing does not return the
  focus to the button that opened it.
- `NavMenu.razor.css` and the sidebar and top-bar parts of
  `MainLayout.razor.css` are now unused rules. They were left in place
  (older tests read those files; nothing was deleted from older sheets).
- The dimmer behind the slide-over sidebar and the alert drawer keep their
  old classes and styles.
- The sidebar's collapsed state is still not remembered across page reloads
  (as before).
- Renaming the two remaining old words in the drawer's list ("Security
  Alert", "Access Authorized") belongs to the Alerts work, not the shell.

## Manual checks for the owner

1. Sign in as an Admin: three groups, ten items. Open Alerts > Incidents from
   an alert ("Create incident"): the sidebar keeps Alerts marked, the tab
   strip marks Incidents.
2. Compare three numbers: the red number on Alerts in the sidebar, the number
   on the bell, and "Active Alerts" on the Alerts page. Acknowledge one alert:
   all three drop by one without a reload.
3. Sign in as an Operator of a Sub Control Room: no Setup group; the number
   counts only that room's alerts. Click the system state pill in the top
   bar: System Health opens with the tabs Health and Logs.
4. Sign in as a Viewer: "Alerts" opens Unknown faces; no number anywhere; no
   Cards & tags.
5. Press `Ctrl K`, type "matches": the line "Go to All activity > Camera
   sightings" appears with "was Camera Matches". Enter opens it.
6. Switch the theme with the moon/sun button, then reload: the choice is
   kept; sidebar and top bar stay navy, the tab strip follows the theme.
7. On a gate PC with the network cable to the internet unplugged (LAN only):
   the page and the fonts load; the browser's network list shows no request
   to another host.
8. Narrow the window below 900 px (or use a phone): the three-line button
   opens the sidebar over the page; choosing a page closes it.
