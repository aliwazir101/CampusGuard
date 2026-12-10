# TRIAL-1b report: no KUST name on the trial screens (2026-12-10)

Branch `ops/trial-1b`, from `master` `7e19fb4`. Nothing pushed, nothing merged. The owner
scans with gitleaks, pushes and fast-forwards `master`.

Start conditions, checked twice: the first check found the owner's test install still
running from `D:\CGTmp\trial-test` (Web PID 3664, Worker PID 21720, port 5210 listening), so
I stopped and reported. After the owner removed it: `master` at `7e19fb4`, tree clean, no
CampusGuard program, port 5210 free.

## 1. Commits

| SHA | What |
|---|---|
| `2bd6855` | Code, tests, script and README changes. The kit is built from this commit. |
| this commit | This report. It is the branch tip. |

Build: `dotnet build CampusGuard.slnx` 0 warnings, 0 errors.

Full suite, run once with `--blame-hang-timeout 10m` on the tree committed as `2bd6855`. It ran
right before the commit (the `/verify` rule), and nothing changed between the run and the
commit: **2,722 passed, 2 skipped (the opt-in perf harness), 1 failed, 2 min 19 s.** The failure:
`RecognitionFailureTests.P41_SameFrameUnknownRecordsRetainTheirOwnActualCrops(count: 2, sqlite:
True)` expected 2 recorded commands and got 1. It is in the recognition snapshot path
(`FaceSnapshotAssociationTests.cs`), which this batch does not touch. Run alone three times
afterwards: 4 of 4 cases passed each time (12 of 12). I count it as a timing flake under load. I
did not run the full suite again (the brief says once). The 2,725 tests are TRIAL-1's 2,706 plus
the 19 below.

### What changed

- **Web, `Dashboard:SiteName`** (`DashboardSettings.ResolveSiteName`, read by `NavMenu.razor`
  for the one line under "CampusGuard"). Not set, empty or only whitespace: "KUST Security
  Operations", so the pilot is unchanged (neither the repo `appsettings.json` nor
  `deploy/config/production/web.json` sets it; a test checks both). The value is trimmed and cut
  at 40 characters, never between the two halves of a surrogate pair, and Blazor encodes it as
  text. The sidebar is also drawn on the sign-in, not-found, error and no-access pages, so the
  setting covers those too.
- **People form**: the Registration / ID Number placeholder is "e.g. STAFF-0042" for everyone.
- **`Install-Trial.ps1 -SiteName`**, default `Security trial`, written as `Dashboard:SiteName`
  into the trial `web.json`. It is checked with the other installation checks, before anything
  is changed, and shown as a check line ("Site name in the dashboard menu: Test Mall"). Refusals,
  in plain words:
  - empty or only spaces: "The site name is empty. Give the name the dashboard shows under
    CampusGuard, for example -SiteName "Mall name"."
  - longer than 40: "The site name is N characters long; at most 40 fit in the dashboard menu.
    Use a shorter name."
  - control characters: "The site name contains a tab, a line break or another invisible
    control character. Type it on one line."
  - `<`, `>` or `"`: "The site name contains < or > or a double quote ("). Leave those
    characters out."
- **README-TRIAL**, Install section, one line:
  `.\Install-Trial.ps1 -SiteName "Mall name"`.
- **`Write-CgTrialJson`** now writes non-ASCII characters as `\uXXXX`. A test with a name such
  as "Café" showed why: `Read-CgConfig` reads a file without a BOM as ANSI in Windows PowerShell
  5.1. The UTF-8 file therefore reached the dashboard as "CafÃ©". The trial JSON files are now
  pure ASCII, and every JSON reader decodes the same value. This is needed so that `-SiteName`
  works for any mall name.

### Tests (19 new, 2 existing ones updated)

- `Trial1bSiteNameTests` (new, 17):
  - the rule: missing, empty and whitespace give the default, the value is trimmed, the cut at
    40 drops a trailing space and never splits a pair;
  - the pilot's two configs do not set the key;
  - `NavMenu` rendered for real (`HtmlRenderer`) with the setting missing, blank, and set
    (Admin, Viewer and signed out), and drawn as encoded text;
  - no `.razor`, `.js`, `.css` or `.html` file of the Web names KUST or Kohat, and the People
    placeholder is the new one. I proved the guard by putting the word in `app.css` for one run:
    it failed and named the file. Then I restored the file.
- `Trial1ScriptTests`, 2 new:
  - `InstallTrial_WritesTheSiteName_AsTheDashboardReadsIt`: a name with an apostrophe, an
    accent and Urdu letters survives `Write-CgTrialJson`, `Read-CgConfig` and the .NET JSON
    reader; the file is ASCII; Install-Trial checks the value before its `problems` gate and
    passes it to `New-CgTrialConfig`; README has the line.
  - `InstallTrial_RefusesEachBadSiteName_BeforeChangingAnything`: runs Install-Trial once each
    for an empty name, spaces only, 41 characters, a tab, a line break, `<b>Mall</b>`, `>` and
    `"`. Each run prints its own PROBLEM line and "Nothing was changed on this PC.", and no
    trial folder appears.
- Updated: the two existing `New-CgTrialConfig` calls in `Trial1ScriptTests` pass the new
  mandatory `-SiteName`. The configuration test now also asserts `Dashboard:SiteName`. No
  existing test asserted the old sidebar text or the old placeholder. `SearchMatchTests` uses
  "KUST-4972" as search test data, not as page text, and is unchanged.

## 2. Every KUST string found

Searched: every tracked file of Web, VisionWorker, Core, Infrastructure, Shared and `deploy\`
for "KUST" and "Kohat" (any case); the two tracked images opened; the built kit scanned byte by
byte (ASCII and UTF-16).

### Shown to a user on a trial page: fixed

| Where | Text | Done |
|---|---|---|
| `Web/Components/Layout/NavMenu.razor:19` (sidebar on every page, sign-in and error pages included) | "KUST Security Operations" | `Dashboard:SiteName`; the same text stays the default |
| `Web/Components/Pages/Persons.razor:1538` (People, Registration / ID Number) | placeholder "e.g. KUST-4972-2026" | "e.g. STAFF-0042" for everyone |

Nothing else a user can see names KUST or Kohat. That covers pages, sign-in and
change-password, error pages, page titles, JS, CSS `content:`, image alt text, notifications
and toasts. The two items above were the whole list, so there was nothing to stop for.

### Not shown on any page: unchanged

- Code comments: `Web/Program.cs:43`, `VisionWorker/Program.cs:59`,
  `Infrastructure/Hosting/PathGuard.cs:21`, `Infrastructure/Notifications/AlertNotificationService.cs:594`.
- Reports PDF headers, alert e-mails, database seeding (alert rules, cameras, the
  administrator): no KUST text in their source. The only hit in the notifications code is the
  comment above. The trial downloads nothing and sends no e-mail.
- `deploy/config/production/web.json` and `worker.json`: `_comment` values "for the KUST pilot".
  They are not in the kit (the trial writes its own config) and comments never reach the apps.
- Images: `wwwroot/favicon.png` is the stock Blazor icon. `wwwroot/images/entry-exit-campus-map.png`
  is a generic drawing labelled "Main Gate", "Library Gate", "Hostel Gate", "Parking Gate" and
  "Service Gate", with no name. No page links it, but it is published in the release and
  reachable at `/images/entry-exit-campus-map.png`. Its "campus" gates may look odd to a mall
  only if someone opens that address. Unchanged, as the brief says.

### Seen by the person running the trial scripts, not on the dashboard: unchanged

These are in the kit on the mall PC. The scope of item 4 was the Web and the Worker, so I only
list them:

- `README-TRIAL.md:22`: "If the PC runs the KUST pilot, stop the pilot first".
- `Install-Trial.ps1`, in its help text ("not a KUST folder", "not a KUST pilot or test port")
  and in a refusal that only appears for ports 5193/5194/5291/5300 ("Port N belongs to the KUST
  pilot or a test run").
- `CampusGuard.Trial.ps1`: refusals that appear only for a KUST path or a reserved port ("is a
  KUST CampusGuard folder or overlaps one", "port N belongs to the KUST pilot or a test run"),
  plus comments and the internal names `Test-CgTrialKustPath` / `CgTrialKustFolders`.
- `Remove-Trial.ps1`: help text ("KUST folders are refused").
- `Build-TrialKit.ps1`: not in the kit.

### Not names, but noticed on trial pages: unchanged (outside this brief)

- Sign-in page: "Enter your university or organization login ID." (`Login.razor:206`).
- Cameras: placeholder "e.g. Main Gate ANPR or VC Office" (`Cameras.razor:818`).
- All activity: a plate drawing carries the country strip "PAKISTAN" (`Activity.razor:608`).
- Not on trial pages: "VC Office" / "Vice Chancellor office corridor" (Restricted areas), the
  "university vehicle" wording (Vehicles).

### In the built kit (byte scan of all 883 files)

5 files match. Four are the scripts and README listed above. The fifth is
`releases\...\Web\CampusGuard.Web.dll`, with 2 matches: both are the default "KUST Security
Operations" (the constant and its use). It is shown only when `Dashboard:SiteName` is missing,
and the trial always writes it. No path such as "KUST Projects" is in the kit: the release is
published from a clean clone inside the kit's own build folder.

## 3. The kit

`D:\CGTmp\CampusGuardTrial-kit`. It replaces the `8b61e18` kit, which I deleted after checking its
`KIT.json`. Built by `deploy\trial\Build-TrialKit.ps1 -Ref 2bd6855`:
**commit `2bd68552ca65a1cadb61e94d41de890f454b82b2`, release `20261210-1320-2bd6855`
(self-contained), 883 files, 683,362,189 bytes (651.7 MB)**, 128 s. Release capabilities are
unchanged: `credential-protection, retention-dry-run, service-host, admin-reset, health-alerts,
https-lan, path-guard, camera-seed-switch`. The content check passed (no database, key,
password, picture of a person or video).

| Path | Bytes |
|---|---|
| `Install-Trial.ps1` | 17,121 |
| `CampusGuard.Trial.ps1` | 38,897 |
| `README-TRIAL.md` | 10,663 |
| `Start-Trial.ps1`, `Stop-Trial.ps1`, `Check-Trial.ps1`, `Remove-Trial.ps1` | 5,843; 2,568; 6,906; 12,669 (unchanged) |
| `KIT.json` | 3,874 |

Checked afterwards:
- The seven scripts and the README are byte-identical to `2bd6855` (SHA-256).
- The kit's `CampusGuard.Web.dll` contains `Dashboard:SiteName` and "e.g. STAFF-0042", and no
  "KUST-4972".

The first build attempt stopped at once, and the fault was mine, not the builder's. I had piped
the call through `*>&1`. Under Windows PowerShell 5.1 that turned a harmless dotnet notice on
stderr ("MSBuild server unavailable ... Falling back to an in-process build") into a terminating
error. The builder removed its half-built folder as designed. I ran it again without the pipe.

## 4. Rehearsal on this PC

No camera, no face image opened, no firewall rule, service, scheduled task or power-setting
change. The KUST pilot was not running. Root `D:\CGTmp\trial-dryrun\CampusGuardTrial`, port 5210,
`-SiteName "Test Mall"`. Sleep was answered "No" in advance with `-TurnOffSleep No`, the same
answer as N; this tool's shell cannot answer a prompt.

| Step | Result |
|---|---|
| Install (from the kit, elevated) | All 9 checks OK, including "Site name in the dashboard menu: Test Mall"; 8 steps; the Web started once and stopped gracefully; 53 s. Installed `config\trial\web.json`: `Dashboard.SiteName` = `Test Mall`. |
| Start-Trial | "CampusGuard is running." in 15 s. |
| Check-Trial | Dashboard answering; both programs running; heartbeat 10 s (OK); cameras online 0 of 0 enabled; 0 people; today 0 recognised, 0 unknown; CPU 5 %. |
| Sign-in | A helper in the session scratch folder, on 127.0.0.1:5266 only. The trial's first sign-in requires a password change, and that change signs the session out. So the flow was: (1) the browser signed in with the one-time password through a one-shot auto-submit form from the helper, landing on `/change-password` (the sidebar already read "Test Mall"); (2) the change-password form was filled inside the page from the helper (only lengths, 20 and 24, came back) and answered "Password updated successfully. Signing you out..."; (3) the helper's own sign-in with the new password over HTTP: `POST /login-endpoint` 302 to `/`. No password was printed, stored in a file or typed into a tool call. |
| Pages (HTML fetched by the helper, signed in as the administrator) | See the table below: sidebar "Test Mall" on every page, **no page contains "KUST" or "Kohat"**. |
| Stylesheets and scripts those pages load | 11 files, all 200, none contains "KUST" or "Kohat" (`blazor.web.js`, `app.css`, the scoped `CampusGuard.Web.styles.css`, `ReconnectModal.razor.js`, five `css\campusguard-*.css`, `operator-dialogs.js`, Bootstrap). |
| Logs | web: 1 WRN (administrator created, one-time file path), 0 ERR. worker: 1 WRN ("No enabled cameras in the registry"), 0 ERR; "Camera seeding is off"; "Connected to EventHub." |
| Stop-Trial | Worker and Web "stopped gracefully"; no CampusGuard process; port 5210 free; no `%ProgramData%\CampusGuard`. |
| Remove-Trial (`-ReceiptFolder D:\CGTmp\trial-dryrun`) | 894 files, 652.2 MB (683,866,692 bytes) deleted; folder gone; no program; port 5210 free; power settings not changed by the trial. The confirmation `CampusGuard-trial-removal-20261210-132510.txt` (989 bytes, 21 lines, all CRLF, ASCII) held, word for word, every line I checked against the printed one (title, date and time, computer, folder, 894 files, size, the three checks, the power line, "Video clips were not recorded"). Then it was deleted. |
| Afterwards | `D:\CGTmp\trial-dryrun` deleted; the browser tab closed; no CampusGuard process; nothing listening on 5193, 5194, 5210, 5266, 5291 or 5300. |

| Page | Address | Status | Sidebar | KUST |
|---|---|---|---|---|
| Sign-in (signed out) | `/login` | 200 | Test Mall | no |
| Overview | `/` | 200 | Test Mall | no |
| Live | `/live` | 200 | Test Mall | no |
| All activity | `/activity` | 200 | Test Mall | no |
| Alerts | `/alerts` | 200 | Test Mall | no |
| Unknown faces | `/unknowns` | 200 | Test Mall | no |
| People | `/persons` | 200 | Test Mall | no |
| Cameras | `/cameras` | 200 | Test Mall | no |
| Camera Matches | `/camera-matches` | 200 | Test Mall | no |
| Change password | `/change-password` | 200 | Test Mall | no |
| Sign-in (signed in) | `/login` | 200 | Test Mall | no |
| Not found (unknown address) | `/trial-1b-no-such-page` | 404 | Test Mall | no |
| Not found page | `/not-found` | 200 | Test Mall | no |
| Error page | `/Error` | 200 | Test Mall | no |
| No access page | `/no-access` | 200 | Test Mall | no |

### KUST folders, before and after

Metadata only: file count, total bytes and newest write time. No file was opened. Taken before
the kit build (08:19 UTC) and after the rehearsal's clean-up (08:25 UTC):

| Folder | Before | After |
|---|---|---|
| `D:\CampusGuardData` | 33,168 files, 7,882,127,158 bytes, newest 2026-12-08T11:40:40Z | **unchanged** |
| `D:\CampusGuardRuntime` | 634 files, 979,912,129 bytes, newest 2026-12-08T14:02:32Z | **unchanged** |

Both match the TRIAL-1 report. `D:\CGTmp` holds the new kit and, untouched, the two rollback
folders and the owner's other files.

## 5. Standing points

- **Background tasks:** none left. The full suite, the two kit builds and the sign-in helper
  all ended. No CampusGuard process is running.
- **Sign-in helper:** lived only in the session scratch folder and listened on 127.0.0.1:5266.
  It printed only lengths and request paths. It was never committed, and I deleted it after
  the rehearsal.
- **Scratch folders:** `D:\CGTmp\trial-dryrun` is deleted. The session scratch folder held:
  - the suite log;
  - the metadata note;
  - the fetch findings (status, sizes, sidebar text, yes/no; no page bodies, no secrets);
  - the commit messages.

  I delete it after this commit. The tests' own `%TEMP%\CampusGuardTests` runs clean up after
  themselves.
- **Built-in browser:** its profile may still hold a cookie and cached pages for
  `localhost:5210` from this rehearsal. They are worthless now: the key ring that signed them is
  deleted. The cached pages show an empty trial with no names.
- **Long names:** the sidebar line has `text-overflow: ellipsis`. "Test Mall" fits. A name near
  40 characters may end in "..." on a narrow sidebar; I did not measure it. Check the real mall
  name on the rehearsal PC on Friday.
- **The sign-in page shows the site name too.** Before sign-in, the mall sees the name given to
  `-SiteName`. That is what we want; it also means the name should be the mall's, spelled the
  way they spell it.
- **Flaky test:** `P41_SameFrameUnknownRecordsRetainTheirOwnActualCrops(2, sqlite)` failed once
  under the full suite and passes alone. It is worth a look in a later test batch. It is
  unrelated to TRIAL-1b.
- **For Saturday:** `.\Install-Trial.ps1 -SiteName "<mall name>"` (README-TRIAL, Install).
  Install shows the name as a check line before it changes anything. Changing the name after
  installation (editing `config\trial\web.json` and restarting) was not tested; the tested path
  is to install with the right name.
- **Git:** `ops/trial-1b` has two commits, `2bd6855` and this report; `master` is still
  `7e19fb4`. Ready to push after the owner's gitleaks scan.
