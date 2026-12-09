# UI-2: All activity, live in two panels (report)

Branch `ui/ui-2`, from `master` at `dae2e9f`. Date: 2026-12-09.

UI-2 adds one page, `/activity`, with its Core query and its place in the
menu. No existing page's markup, route or `[Authorize]` attribute changed.
No schema change, no new or changed `IFaceDatabase` method, no new NuGet
package, no EF, no MudBlazor. `/entry-exit` and `/camera-matches` stay as
they were. What was agreed before the work is in
[`UI-2-plan.md`](UI-2-plan.md); the shared components are described in
[`docs/ui/COMPONENTS.md`](../COMPONENTS.md); the menu in
[`docs/ui/NAVIGATION.md`](../NAVIGATION.md).

## Commits

| Step | Commit | What |
| --- | --- | --- |
| 1a | `fc8735d` | The plan: Step 0 findings and what was agreed |
| 1b | `cd06c5d` | `ActivityDevices`, one classifier for device kinds and names; `GetAccessEventsQuery` switched to it behind a characterization test |
| 2 | `d1d0afb` | `ActivityRecordDto`, one mapper, `GetActivityFeedQuery` |
| 2b | `d4c77c6` | Shared components under `Components/UI/`, the tone tokens, `docs/ui/COMPONENTS.md` |
| 3 | `fb6a71e` | The page `/activity` (panels, cards, compact view, chips, Top N, empty state) and its menu tab "Live view" |
| 4 | `aadbb26` | Live updates, pause, remembered choices, details drawer |
| 5 | `a03457b` | "Go to page" palette: Tab stays inside, focus returns to the opener |
| hand check | `998da0e` | Three fixes from the hand check (below) |
| 6 | this commit | This report and `docs/ui/NAVIGATION.md` |

Nothing is pushed and nothing is merged.

## What the page does

1. It shows today's newest records of every device in two panels: left
   **Observations** (what cameras and ANPR saw), right **Access records**
   (entries, exits and denials from terminals, barriers and card readers),
   newest on top, Top 10, 20, 50 or 100 for each panel on its own.
2. A record the Worker publishes appears at once in its panel with a NEW
   mark for about ten seconds; the header says "Live" while the Worker is
   connected, otherwise "Updates every N s" and the page reloads by itself.
3. "Pause live" freezes both lists and counts what arrives ("Paused · N
   new"); "Resume live" brings the lists up to date.
4. Device chips (All, Cameras, Face terminals, ANPR, Card readers) filter
   both panels and show today's counts; a kind with no device says "none
   connected yet". Cards or Compact; a click on a record opens a details
   drawer. Top N, view and chip are remembered in the browser.
5. Everyone sees only their control room's records (the same scope rules as
   the other pages, checked on the server for each live event). A Viewer
   gets no "Create incident" link; only an Admin sees "Show test records"
   and, in the drawer, the stored decision and the match score.

## Tests

- Build: 0 warnings, 0 errors.
- UI groups (`Ui2`, `Ui1`, `DemoDashboard`, `Palette`): 329 passed, 0 failed.
- Full suite, run once at the end with nothing else running: **2339 passed,
  0 failed, 2 skipped** (the opt-in perf harness), 2 min 53 s.
- New test classes (88 tests): `Ui2AccessEventsCharacterizationTests` 4,
  `Ui2ActivityDevicesTests` 5, `Ui2ActivityFeedTests` 18,
  `Ui2ComponentsTests` 17 (render tests with `HtmlRenderer`, and the guard
  that covers `Components/UI/`), `Ui2ActivityPageTests` 19,
  `Ui2ActivityLiveTests` 25. `UiClassNameRules` holds the repainted words
  once for the UI-1 and UI-2 guards.

## The timing check

One `GetActivityFeedQuery` call on a throwaway SQLite database with 20,000
access logs and 2,000 plate events for today (Release build, warm, median
of 9 calls):

| Call | Median |
| --- | --- |
| Admin, Top 10 | 212 ms (min 186, max 316) |
| Admin, Top 100 | 217 ms |
| ANPR chip | 200 ms |
| Scoped room, Top 50 | 214 ms |

The first, cold call took 372 ms. The median is under the 300 ms bar, so the
work went on. 171 ms of it is `GetAccessLogsInRange(today)` reading the
20,000 rows for the day's counts (plates 24 ms, the two recent windows about
5 ms each): the time grows with the day's records, not with Top N. No
database method was added. The probe test was deleted and never committed.

## The tone tokens and their contrast

New variables in `wwwroot/css/campusguard-ui1-shell.css`; no existing
token's value changed. White text on each fill:

| Fill | Light | Dark |
| --- | --- | --- |
| `--ui-tone-info-fill` | 6.70 | 6.70 |
| `--ui-tone-success-fill` | 5.02 | 5.02 |
| `--ui-tone-warning-fill` | 5.02 | 5.02 |
| `--ui-tone-danger-fill` | 6.47 | 6.47 |
| `--ui-tone-plate-fill` (indigo) | 7.90 | 7.90 |
| `--ui-tone-exit-fill` (sky blue) | 5.93 | 5.93 |
| `--ui-tone-device-fill` | 10.35 | 7.58 |
| `--ui-tone-neutral-fill` | 7.58 | 4.76 |

Ink on a card: `--ui-plate` 7.90 light, 8.45 dark; `--ui-exit` 5.93 light,
10.10 dark. All pass 4.5:1. The computed colours were read again in the
browser in the dark theme: white on the strips 5.02 or better, the notice
text and every label 5.2 or better.

## Hand check

By the `/verify` scratch procedure: an empty scratch SQLite folder under
`%TEMP%`, mock hardware, port 5291, three scratch accounts made by a script
(Admin; an Operator with one camera and one person; a Viewer with one
camera), scratch cameras whose source is not a device, synthetic records,
and evidence files that are text bytes. Nothing was copied from live data,
no image was opened, no camera, no pilot process and no live port was
touched. Live records were sent by a scratch script that speaks the hub
protocol with the key header, as the Worker does.

Checked and passed:

- **Admin.** Both panels with records; the Access panel's empty text while
  no terminal exists, then access records after a scratch terminal was
  added. A published observation and a published plate read appeared in
  Observations, a published entry and exit in Access records, each on top
  with NEW, without a reload; the status line for screen readers said "2
  new observations". Pause: "Paused · 2 new", lists frozen; Resume: both
  lists and all counts up to date. Top N changed per panel. Chips filtered
  both panels; a chip with no device is disabled and says "none connected
  yet". Compact view: one 44 px row per record. Drawer: opens on the
  record, focus on Close, Tab and Shift+Tab stay inside, Esc closes and the
  focus returns to the record; the Admin block shows the stored decision
  and the match score. "Show test records" shows the TEST record with its
  notice and is not remembered; Top N, view and chip were still set after a
  reload. Strip colours per outcome as designed (recognised blue, unknown
  amber, watchlist and denied red, plate indigo, entry green, exit sky
  blue). 1440 px: panels side by side, each scrolling by itself. 375 px:
  panels stacked, nothing wider than the screen, every control 40 px or
  taller, drawer full width. Dark theme: read as computed colours and seen.
- **Pictures.** Each image element points at `/snapshots/<file>` or
  `/plate-snapshots/<file>`; the routes answered 200 for a file that
  exists and 404 for one that does not, with `no-store`.
- **Operator (scoped).** Only the records of the assigned camera and of the
  assigned person (on any device); no plate reads; of five records
  published while the page was open, the two in scope appeared and the
  three out of scope never did; evidence of out-of-scope records answered
  404; no "Show test records", no Admin block.
- **Viewer.** Only the assigned camera's records; no "Create incident" on
  any card or in the drawer; "Open person" and "Review unknown faces" only.
- **Without the Worker.** The header says "Updates every 10 s"; a record
  written to the database only appeared at the next reload with NEW.
- **Palette.** Ctrl K / "Go to page": Tab and Shift+Tab stay inside, Esc
  closes, focus returns to the button that opened it.
- The scratch Web log had no error; the browser console showed only the
  expected 404 of the missing evidence file and the reconnect messages of my
  own restarts.

Found and fixed (`998da0e`), then checked again in the browser:

1. A snapshot whose file is gone drew the browser's broken picture frame
   over the initials. The page's script now marks a picture that cannot
   load and the sheet hides it.
2. The older global sheet paints every paragraph muted with `!important`,
   so the notices ("On the watchlist...") and the empty-state heading lost
   their ink. They are no longer paragraphs.
3. The compact rows had the older sheet's 7 px button corners instead of
   the page's 10 px.

Could not be checked here:

- A real Worker publishing from real cameras, and real snapshots and plate
  crops. In scratch every evidence file is text bytes, so every picture
  "fails": that a picture which loads stays visible after fix 1 is read from
  the code (a `load` event clears the mark), not seen.
- A real phone (375 px was emulated) and a real screen reader (the status
  text, `aria-pressed` and the labels were read from the page, not heard).
- PostgreSQL (the query uses existing interface methods only; the tests run
  on SQLite and the mock).

## The three UI-1 points

1. **Background tasks.** None failed by itself. Five ran: the scratch Web
   three times (first with a 600 s refresh, then with the default to see
   the reload, then with the fixes), the sign-in helper on 127.0.0.1, and
   the scratch publisher. The publisher ended with exit code 0 when asked;
   the other four were stopped by me, which the app may list as stopped or
   failed.
2. **No sign-in helper is committed.** The helper, the seed script and the
   publisher lived only in the scratch folder. The branch's diff holds no
   trace of them (searched for their names, the helper port and the scratch
   account names).
3. **The scratch folder is deleted** (`%TEMP%\cg-verify-20261209T131948`),
   no scratch process is left, nothing listens on 5291 or 5292, and the
   hub-key environment variable is removed. The timing probe was a
   throwaway test; its file was deleted and never committed.

## To confirm, and what is not done

Additions the plan did not name, for your yes or no:

- `Tone.Exit` (an eighth tone, for the sky-blue exit) and `FocusTrap` (an
  eighth component, used by `SideDrawer` and by the palette).
- The page's class lives in its own namespace,
  `CampusGuard.Web.Components.Pages.AllActivity`: a component named
  `Activity` in `Components.Pages` hid `System.Diagnostics.Activity` from
  `Error.razor`, and no existing page may change.
- The menu tab landed with the page (step 3), not in a step of its own: the
  UI-1 guard tests fail on a routable page that is not in the menu.

Behaviour you may want different:

- A card leaves out a field that has no value instead of showing a dash.
- An "Identity unverified" record offers no person link (the system gave no
  name on purpose).
- The footer says "Showing the newest X; Y today" when the list holds
  records from before today.
- `TopNSelect` takes its colours from the older sheet's `select` rule
  (`!important`), not from its own sheet; it is legible in both themes
  (16:1 in dark).
- A record the Web writes itself (not published by the Worker) appears at
  the next reload, not at once.
- Plate events have no test flag, so "Show test records" changes nothing
  for plate reads.
- For a scoped account a device kind outside its rooms reads "none
  connected yet", the same words as for a kind that does not exist.
- A Viewer cannot open Alerts, so a watchlist record tells a Viewer "Check
  the alert now" without a link.
- The remembered choices belong to the browser, not to the account: a
  second account in the same browser starts with the first one's Top N.

Not done: nothing from the brief is left out. The live check on the pilot
(real cameras, real pictures) is yours.

## Checks for the owner

1. Open `/activity` as Admin: both panels fill; Access records shows "No
   entry or exit records yet." until a terminal, reader or barrier exists.
2. Walk past a camera with the Worker running: the record appears on top
   within a second or two with the NEW ring, the header says "Live", and
   the snapshot is the right one.
3. Press "Pause live", walk past again: "Paused · 1 new" and the list does
   not move; "Resume live" brings the record in.
4. Set Observations to Top 50 and Compact, choose the ANPR chip, reload:
   the three choices are still set; "Show test records" is off again.
5. Click a record: the drawer opens; Tab stays inside; Esc closes it and
   the focus is back on the record. As Admin the stored decision and match
   score are at the bottom.
6. Sign in as a Sub Control Room Operator: only that room's cameras and
   persons, on the list and live. Sign in as a Viewer: no "Create
   incident" anywhere.
7. On a phone (or 375 px wide) in the dark theme: panels one under the
   other, nothing cut off, the drawer fills the screen.
8. Open `/entry-exit` and `/camera-matches`: both unchanged. Press Ctrl K:
   Tab stays inside the palette and Esc returns to where you were.
