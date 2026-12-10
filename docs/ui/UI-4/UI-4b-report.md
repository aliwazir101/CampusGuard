# UI-4b report: polish before the mall trial

2026-12-10. Branch `ui/ui-4b` from `master` (`5a1e231`), main checkout.
Nothing pushed, nothing merged. No schema change, no new or changed
`IFaceDatabase` method, no new package.

## 1. Commits

| Commit | What |
|---|---|
| `0f1bc43` | UI-4b-1: fixes 1 to 3 (Latest records tab, banner camera names, one recognition state) |
| this commit | UI-4b-2: fixes 4 to 6, and this report (branch tip) |

## 2. The six fixes

1. **Two "Live" names.** All activity's first tab is now "Latest records";
   the route stays `/activity`. The palette keeps "Live view" as the tab's
   former name, so "live view" still finds it ("Daily work · was Live view").
   `NavigationModel`, `docs/ui/NAVIGATION.md` and the navigation tests follow.
2. **Banner camera names.** `HealthBannerTracker` titles a camera with
   `ActivityDevices.DisplayName` ("Camera Gate B offline"). The item's subject
   keeps the stored name, because scope and the episode key use it.
3. **One recognition state.** New `RecognitionState`
   (`Core/Application/Dashboard/RecognitionState.cs`) holds the rules that
   were inside Overview's card. The card and Live's footer both read it. With
   the Worker reporting and recognition silent, the footer now says
   "Recognition service: state not known" (it said "running"). See section 4
   for the top bar.
4. **Enrolment photo on `/alerts`.** The photo endpoint's file lookup is now
   one shared helper, `EvidenceEndpoints.EnrollmentPhotoFile`, and the
   endpoint calls it after its scope check, unchanged. The Alerts page asks
   the same helper once, when an alert is chosen. With no photo on file it
   loads nothing and shows "No photo on record" at once.
5. **Watchlist number.** Chosen: the rename. The label is now "Watchlist
   sightings"; the number still counts sightings (faces and plates today).
   Counting distinct people would have needed no new database method, but it
   changes what the number means and mixes people with plates. The label
   matches the count, which is all this batch is for.
6. **Camera tile link.** Renamed to "See all records" (its accessible name
   too). `/activity` filters by kind of device (cameras, ANPR, card
   readers...), not by one camera, so its existing filter cannot be preselected
   to a camera.

## 3. Tests

Before: 2627 passed, 2 skipped. Now: 2641 passed, 2 skipped (the
opt-in perf harness). Build: 0 warnings, 0 errors.

New (14 cases): `Ui4bPolishTests`
- `ThePalette_StillFindsLatestRecords_ByTheOldNameLiveView` (3 roles)
- `OnlyTheLivePage_IsCalledLive_InTheMenuAndTheTabs`
- `TheBanner_NamesACameraWithoutItsGroup_AndKeepsTheStoredNameForScope`
- `OverviewLiveAndTheTopBar_AgreeOnRecognition` (running, not known, down:
  the rule, Overview's card rendered, Live's footer rendered, the top bar's
  policy and colour)
- `OverviewAndLive_ReadTheOneRecognitionRule`
- `ThePhotoRule_FindsAPhotoOnlyWhenOneIsOnFile_AsTheEndpointServesIt`
- `TheEndpointAndTheAlertsPage_UseTheOnePhotoRule`
- `TheWatchlistNumber_IsCalledSightings_BecauseItCountsSightings`
- `ACameraTile_LinksToAllRecords_AndSaysSo`

and `Ui3AlertsPageTests.APersonWithNoPhotoOnFile_GetsThePlaceholderAtOnce_AndNoPhotoIsRequested`.

Existing tests changed (none deleted, none weakened):

| Test | Change | Why |
|---|---|---|
| `Ui1NavigationModelTests`: the three menu lists, `Commands_UseThePlainNames_AndFollowTheMenu` | "Live view" -> "Latest records" | Fix 1 |
| `Ui2ActivityPageTests.LiveView_IsTheFirstTabOfAllActivity_ForEveryRole` | Renamed `LatestRecords_IsTheFirstTabOfAllActivity_ForEveryRole`; the label | Fix 1 |
| `Ui4LivePageTests.TheFooterLine_HasOnlyFactsTheHealthSourceHas` | Worker reporting, no recognition report: "state not known" instead of "running" | Fix 3: the old line was the bug |
| `Ui3AlertsPageTests.AnAdministrator_SeesTheChosenAlert_ItsPictureAndTheStoredDetails` | The person gets a stand-in photo file first (a few bytes, no picture); assertions unchanged | Fix 4: the photo is asked for only when one is on file |
| `Ui3AlertsPageTests` page host | Registers the database and `DashboardSettings` with a scratch data folder under `TestTempRoot`, deleted on dispose | Fix 4: the page reads the Enroll folder; never a relative or real path |
| `Ui4OverviewPageTests.TheSixNumbers_AreLivesFour_ThenWatchlistMatches_ThenTodaysAlerts` | Renamed `...ThenWatchlistSightings...`; the label | Fix 5 |

## 4. The top bar and the recognition state

The top-bar status (`MonitoringStatusPolicy`) keeps its own policy. In the
three states it agrees with Overview and Live, in words and in colour:

| State | Overview card | Live footer | Top bar |
|---|---|---|---|
| Running | Running (OK) | running | Monitoring active (green) |
| Not known | State not known (warning) | state not known | Recognition unavailable (amber) |
| Down | Not running (problem) | not running | Monitoring worker unavailable (red) |

Where it does not agree (not changed, outside the six fixes):

- With no face camera turned on (plate-only or none), the top bar does not
  look at recognition, so it can read "Monitoring active" (or "No cameras
  configured") while the card says "State not known".
- When the Worker reports but recognition itself reports it is not ready
  (gallery offline or stale), the card says "Running" in the problem or
  warning colour with "Recognition is not ready", and the footer says
  "running". The top bar says "Recognition unavailable". Proposal for a later
  batch: the value "Not ready" for that case in `RecognitionState` (one word,
  both pages at once).
- The top bar is wider on purpose: it also needs fresh camera heartbeats and
  each face camera's own recognition report. In the hand check it read
  "Camera monitoring unavailable" while a camera was offline and the card
  said "Running".

## 5. Hand check

Scratch folder under `%TEMP%`, empty database, mock hardware, port 5291, no
Worker, no camera opened, no image opened. One account: the seeded `admin`,
its password set by a helper script that never printed it. Two scratch
cameras: "Gate A" and "Gate B [Group: Hostels | Side: North]" (source
`verify-no-camera`). The same script kept the health rows in each state.

- Item 1: the tab strip on `/activity` reads Latest records, Entry and exit,
  Camera sightings. The palette, searched for "live view", shows one line: "Go
  to All activity › Latest records", "Daily work · was Live view". At 375 px
  the page does not scroll sideways (the tab strip scrolls in its own box, as
  before); the tabs are 51 px high.
- Item 2: the banner read "Camera Gate B offline since 07:03 (10m)". No
  "[Group" anywhere on the page. Live showed "Gate B is offline" and the
  tile "Offline since 07:03".
- Item 3: the three states of section 4, on Overview, Live and the top bar.
- Item 6: both tiles read "See all records", accessible name "See all
  records. Gate B is one of the devices there.", link `/activity`.
- Also seen: "Watchlist sightings" on Overview.

Not checked by hand: fix 4 (the brief lists items 1, 2, 3 and 6; the page
and helper tests cover it), a real Worker and real cameras.

## 6. Three standing points

- Background tasks: none failed. The scratch Web and the helper script ran
  as background tasks and were stopped on purpose after the hand check. The
  full suite ran once at the end (section 3). One targeted run failed 4
  tests on the way: two mistakes in the new tests' own expectations (a
  scoped-CSS attribute on the footer `<span>`, and a quoted word in a code
  comment), fixed before the first commit.
- No sign-in helper is committed. It lived in the session's scratch folder,
  outside the repository, and is deleted.
- The scratch folder is deleted, no scratch process is left, ports 5291 and
  5297 are free, and the hub key variable is removed.

## 7. Not done, or not sure

- `/verify` ran as build and targeted tests before the first commit; the
  scratch run came after it and covers both commits.
- The sign-in page shows the top bar's system status ("Recognition
  unavailable") before anyone signs in. Seen in the hand check, not changed.
- Live's tile link still opens all of `/activity`: a filter by camera would
  need a new filter on that page.
