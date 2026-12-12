# TRIAL-9 report: the trial kit with WATCH-1 (watchlist stands out) (2026-12-12)

Branch `ops/trial-9`, from `ui/ui-pages` `5a2a674`. One commit on top: this report. Nothing pushed,
nothing merged. The owner scans with gitleaks, moves `master` and pushes.

## 0. Start conditions

All three were met at the start.
- **Other sessions:** none was working. The WATCH-1 session ("Watchlist sighting visual design")
  was idle, last active 11:51 UTC; the P4b, TRIAL-8 and older sessions were idle too.
- **Tree:** clean, on `ui/ui-pages` at `5a2a674`.
- **Programs and port:** no CampusGuard (or `dotnet`) program was running and nothing listened on
  5210.

The two git checks of the brief:
- `git merge-base --is-ancestor a8771de 5a2a674`: exit 0. `master` (`a8771de`, the TRIAL-8 report)
  is an ancestor of `5a2a674` (through the merge `348121c`), so `master` can fast-forward to
  `ops/trial-9`.
- `git diff --stat ecebbbf 5a2a674 -- CampusGuard.Infrastructure CampusGuard.VisionWorker
  CampusGuard.Core/Application/Persons deploy` listed only `deploy/trial/README-TRIAL.md`
  (61 insertions, 28 deletions).

**`D:\CGTmp\trial-test`:** in `D:\CGTmp` at the start and at the end, created at 11:09:06 UTC and
last written at 11:28:36 UTC, the same times at both ends. No CampusGuard program was running, so
the owner's install was stopped. I did not open, list, start, stop, remove or copy anything in it;
I only saw its name and times in listings of `D:\CGTmp`.

As in TRIAL-4 to TRIAL-8, this session's shell was **not** running as administrator. The elevated
steps ran in two short scripts started with the Windows "Run as administrator" prompt (section 5).
The owner clicked Yes on both, each at the first prompt.

## 1. The kit commit

- **Kit commit:** `5a2a674fa3c7b38f512b757c21bb4ac188f6ed7e`, "ui(P5a): watchlist stands out". No
  cherry-pick: `ops/trial-9` was created at it.
- Since the TRIAL-8 kit (`ecebbbf`) it adds:
  - `82860bf`: plan only (the owner's evening notes, package P5c);
  - `bbceaea`: `README-TRIAL.md` sections 5 to 7 for the new camera and person forms;
  - `22dcff1`: Handoff line;
  - `348121c`: the merge of `ops/trial-8` (the TRIAL-8 report `a8771de`);
  - `5a2a674`: WATCH-1: colours by meaning, the red watchlist strip on every signed-in page,
    Live's red first line, `/alerts?alertId=`.
- WATCH-1 changed `CampusGuard.Web` (19 files), two Core files (`AlertReading.cs`,
  `NeedsAttention.cs`), tests and docs. No Infrastructure, VisionWorker, `Persons` or `deploy`
  script changed.

## 2. Build and quick tests

At `5a2a674`:
- `dotnet build CampusGuard.slnx`: **0 warnings, 0 errors** (24 s).
- Quick tests only, as the brief asks: `dotnet test CampusGuard.Tests --no-build` with the filter
  `FullyQualifiedName~CampusGuard.Tests.<prefix>` for `Watch1`, `UiP4b`, `UiP4`, `UiPlanP3`,
  `UiPlanP2`, `UiP1`, `UiPlanP0`, `Rec2`, `Rec1`, `EnrollmentScreening`, `Ui2`, `UiTLook`, `Ui3`
  and `Ui4`, with a TRX log, from 11:55:31 UTC, nothing else running:

  **Passed 877, failed 0, skipped 0, total 877 (15 s).**

  All test classes are in the namespace `CampusGuard.Tests`. The TRX lists 37 test classes, from
  `EnrollmentScreeningTests` to `Watch1WatchlistTests`, the `Rec1*` and `Ui2*` families included
  (the filter's other two matches, `Rec1EvalHarnessCollection` and `Ui4PageHost`, hold no tests).
- **The full suite was not run here.** It ran at `5a2a674` in WATCH-1: 2,976 passed, 0 failed,
  2 skipped.

## 3. The kit

`D:\CGTmp\CampusGuardTrial-kit`, built by `deploy\trial\Build-TrialKit.ps1 -Ref 5a2a674fa3c7...`:

| | |
|---|---|
| Commit | `5a2a674fa3c7b38f512b757c21bb4ac188f6ed7e` (`ops/trial-9`) |
| Release | `20261212-1656-5a2a674`, self-contained |
| Files | 882 |
| Size | 683,670,633 bytes (652.0 MB) |
| Build time | 181 s (started 11:56:07 UTC, KIT.json written 11:59:01 UTC) |
| Capabilities | `credential-protection, retention-dry-run, service-host, admin-reset, health-alerts, https-lan, path-guard, camera-seed-switch` (unchanged) |

I ran the builder plainly, without `*>&1`. Its output held no warning.

Checked afterwards:
- **KIT.json** (3,874 bytes): product `CampusGuardTrialKit`, the commit above, the release above,
  `selfContained` true; 15 listed files, and for every one the size and SHA-256 match KIT.json.
- **RELEASE.json** names the same commit.
- **Scripts match the commit.** 14 files are byte-identical to their blobs in `5a2a674`
  (`git hash-object --no-filters` against `git rev-parse 5a2a674:<path>`): the 6 trial scripts and
  `README-TRIAL.md`, and the 7 deploy scripts they reuse. Against `ecebbbf` only
  `README-TRIAL.md` differs, so the 13 scripts are byte for byte the first fallback kit's.
- **The README is the new one.** Its sections "5. Add a camera", "6. Enrol people from the consent
  forms" and "7. Add camera photos" name **Brand** (Dahua, CP Plus or Hikvision; "Choose the brand,
  not Not sure, whenever you know it"), **IP address** (3 times), **Channel** ("`1` for a camera on
  its own; ...") and **Stream** ("Main, best for faces"), and "+ Add person". The old form words
  ("Register Camera", "Camera display name", "ONVIF username", "+ Add Person", "Display Name",
  "Save & Enroll", "Add Face Photos") are gone from the whole file.
- **Release verification:** `Test-CgTrialKit` reports OK with 0 problems.
- **Content:** the builder's own check passed. My own name scan found no database, key, key ring,
  hub key, certificate, password or sign-in file, no picture of a person and no video. Its only
  matches were two scripts, `deploy\New-HubKey.ps1` and `deploy\New-KeyRing.ps1`. The wider scan
  (also "secret", "credential", "key", `.png`, `.ico`, `.cer`, `.crt`, `.onnx`, `.txt`, `.log`,
  `.csv`, `.xml`, `.zip` and `.json`) matched 42 names, as in TRIAL-5 to TRIAL-8. The only images
  are the dashboard's own `wwwroot\favicon.png` (1,148 bytes) and
  `wwwroot\images\entry-exit-campus-map.png` (160,223 bytes), as before. I did not open them.
- **Compared with the first fallback kit `ecebbbf`** (paths inside the release):
  - **Added:** none. **Removed:** none.
  - **Changed: 28 files** = the usual 24 of TRIAL-5 to TRIAL-8, plus `README-TRIAL.md` and
    `wwwroot\css\campusguard-ui1-shell.css` with its `.br` and `.gz` (WATCH-1's watchlist row
    colour and the VIP tokens):
    - `README-TRIAL.md`: 10,663 to 12,737 bytes (+2,074);
    - `CampusGuard.Web.dll`: 2,407,936 to 2,416,640 bytes (+8,704);
    - `CampusGuard.Core.dll` (Web and Worker): 1,266,176 to 1,267,200 bytes (+1,024);
    - `CampusGuard.Web.styles.css`: 778,551 to 783,830 bytes (`.br` 85,112 to 85,729; `.gz`
      114,120 to 115,154);
    - `campusguard-ui1-shell.css`: 37,356 to 37,749 bytes (`.br` 6,332 to 6,425; `.gz` 7,503 to
      7,642).

    `CampusGuard.Infrastructure`, `CampusGuard.Shared` and the Worker's own files keep their
    sizes; their bytes differ only by the build's commit stamp.
  - The kit is 26,289 bytes larger.
- **KUST byte scan** of all 882 files (any case; ASCII and UTF-16 at both byte alignments, both
  byte orders) found the same 5 files with the same counts as in TRIAL-2 to TRIAL-8. "Kohat" was
  in none:
  - `CampusGuard.Trial.ps1` (18), `Install-Trial.ps1` (3), `README-TRIAL.md` (1),
    `Remove-Trial.ps1` (1): the operator-facing text and refusals listed in the TRIAL-1b report;
  - `Web\CampusGuard.Web.dll` (2, UTF-16): the default "KUST Security Operations". It shows only
    when `Dashboard:SiteName` is missing, and the trial always writes it.

## 4. The old kits

All eight are kept. None was deleted. After the rehearsal the new kit and the first two fallbacks
verify (`Test-CgTrialKit` OK, 0 problems); every kit's count and size is the same as in the
TRIAL-8 report.

| Folder | Commit, release | Files | Bytes |
|---|---|---|---|
| `D:\CGTmp\CampusGuardTrial-kit` (**new**) | `5a2a674`, `20261212-1656-5a2a674` | 882 | 683,670,633 |
| `D:\CGTmp\CampusGuardTrial-kit-ecebbbf` (**first fallback**, TRIAL-8) | `ecebbbf`, `20261212-1541-ecebbbf` | 882 | 683,644,344 |
| `D:\CGTmp\CampusGuardTrial-kit-74896c0` (**second fallback**, TRIAL-7) | `74896c0`, `20261212-1318-74896c0` | 882 | 683,563,301 |
| `D:\CGTmp\CampusGuardTrial-kit-77ce8d3` (TRIAL-6) | `77ce8d3`, `20261212-1135-77ce8d3` | 882 | 683,552,899 |
| `D:\CGTmp\CampusGuardTrial-kit-333dcf4` (TRIAL-5) | `333dcf4`, `20261211-1821-333dcf4` | 882 | 683,723,314 |
| `D:\CGTmp\CampusGuardTrial-kit-bddc75e` (TRIAL-4) | `bddc75e`, `20261211-1541-bddc75e` | 882 | 683,551,898 |
| `D:\CGTmp\CampusGuardTrial-kit-b9196ca` (TRIAL-3) | `b9196ca`, `20261211-0709-b9196ca` | 879 | 683,325,192 |
| `D:\CGTmp\CampusGuardTrial-kit-1915f54` (TRIAL-2) | `1915f54`, `20261210-1853-1915f54` | 879 | 683,340,092 |
| `D:\CGTmp\CampusGuardTrial-kit-2bd6855` (TRIAL-1b) | `2bd6855`, `20261210-1320-2bd6855` | 883 | 683,362,189 |

- I renamed `D:\CGTmp\CampusGuardTrial-kit` (TRIAL-8's kit, `ecebbbf`) to `-kit-ecebbbf` before
  the build. Its count and size are the same before and after the rename (882 files,
  683,644,344 bytes).
- `-74896c0`, `-77ce8d3`, `-333dcf4`, `-bddc75e`, `-b9196ca`, `-1915f54` and `-2bd6855` were left as
  they were.

## 5. Rehearsal on this PC

The rehearsal used no camera and no face image, and only the documentation address `192.0.2.10`
in the camera form. It made no firewall, service, scheduled-task or power-setting change. The KUST
pilot was not running.
- Root: `D:\CGTmp\trial-dryrun\CampusGuardTrial`, port 5210, `-SiteName "Test Mall"`.
- Sleep was answered No in advance with `-TurnOffSleep No`, the same answer as N: the elevated
  window could not be answered by hand.
- **Elevation:** two scripts in the session scratch folder, each started with the "Run as
  administrator" prompt. Each wrote a transcript, which I read afterwards.
  1. Install (from the new kit), then Start and Check (from the installed folder).
  2. Stop, the log counts (counts only), then Remove with `-ReceiptFolder D:\CGTmp\trial-dryrun`
     and `-TypedConfirmation DELETE`.

  Everything between the two scripts ran from this session without elevation: the browser, the
  helper and the HTTP checks.

| Step | Result |
|---|---|
| Install | All 9 checks OK in 81 s: Windows 10 Pro build 19045, 64-bit; administrator; 4 cores, 11.8 GB (3 recognition threads); port 5210 free; site name "Test Mall"; new trial folder on a fixed NTFS drive; kit release `20261212-1656-5a2a674` (commit `5a2a674`) with every file verified; Media Foundation, OpenCV and SQLite load; no CampusGuard program. Then 8 steps: "Power settings left as they are."; the dashboard started once and stopped gracefully (866 release files verified against RELEASE.json). |
| Start-Trial | "CampusGuard is running." in 15 s. |
| Check-Trial | Dashboard answering; both programs running; heartbeat 9 s (OK); cameras online 0 of 0 enabled; 0 people registered, 0 with face photos; today 0 recognised, 0 unknown; CPU 10 %; 1 GB of 11.8 GB memory free; disk D: 824.1 GB free. One attention line: "No camera is enabled yet", expected. |
| Sign-in | A Node helper in the session scratch folder, listening on 127.0.0.1:5266 only (5.1). |
| Pages | Every page answered without an error page, with sidebar "Test Mall" and no "KUST" or "Kohat" (5.2). |
| P4b camera form | Every field as asked; Test connection with Dahua failed with a plain message after **31.2 s**; Cancel saved nothing (5.3). |
| People | One-screen form, photo slots first, Type Staff; REC-2 sentence for a grey JPG, Save refused, nothing saved; the "Enrolment check" alert shows the new steps, acknowledged (5.4). |
| Live | "All clear. Nothing needs attention right now." and no camera line; no error (5.5). |
| WATCH-1 | No red strip on any page; `/alerts?alertId=999` answers normally; the served sheets hold the WATCH-1 rules (5.6). |
| Earlier checks | All activity in Rows with the quiet line; no pill or bell signed out; tables, Daily reports, sidebar, fonts as before (5.7). |
| Logs (counts only) | Web: 2 ERR, 3 WRN; Worker: 0 ERR, 1 WRN. All explained in 5.9. |
| Stop-Trial | Worker and Web "stopped gracefully" in 4 s. |
| Remove-Trial | Deleted 893 files, 652.6 MB (684,296,466 bytes), the same file count as TRIAL-4 to TRIAL-8. Folder still exists: no. Programs running: none. Port 5210 free. Power not changed. |
| Receipt | `CampusGuard-trial-removal-20261212-171124.txt`: 989 bytes, 21 lines, all CRLF, pure ASCII. All 18 non-empty lines are word for word in the printed confirmation, which named the folder, 893 files, the size, "Video clips were not recorded in this trial", the three checks and the power line. Then deleted. |
| Afterwards | `D:\CGTmp\trial-dryrun` deleted; browser tab closed; helper stopped. No CampusGuard process; nothing listening on 5193, 5194, 5210, 5266, 5291 or 5300; no `%ProgramData%\CampusGuard`. |

The install transcript shows the line `PS>TerminatingError(Get-Process): ... Cannot find a process
with the process identifier <PID>` just before a "stopped gracefully" (Install's own start and
stop). It is the stop script's wait loop meeting a process that has already gone, as in TRIAL-4 to
TRIAL-8. It is not a failure.

### 5.1 Sign-in

The helper printed only "listening", the lengths and its request paths. No password was printed,
stored in a file or typed into a tool call. It read the one-time file itself and kept the new
password in memory. The browser steps filled the fields from page scripts that returned lengths
only.

1. **Signed-out sign-in page (browser):** "Test Mall" under "CampusGuard AI", title "Sign in -
   CampusGuard", no status pill, no bell, no watchlist strip, no "Console Gateway".
2. **Wrong password (browser).** The page filled `admin` and a random 16-character wrong value
   and posted the form. `/login?error=...` showed **"The username or password is not right."**
   once; no "Invalid credentials", no "Console Gateway", no "KUST" or "Kohat"; the password field
   empty; no pill or bell.
3. **First sign-in with the one-time password:** it landed on `/change-password` at the first
   try, heading "Update Credentials" with its 3 fields. The helper sent only the value on the
   "Password: " line (20 characters of a 293-character file). The sidebar already read
   "Test Mall".
4. **Forced password change.** The page fetched the three values from the helper and filled the
   form itself. Only the lengths (20, 24, 24) were logged. It then signed out to `/login` with
   **"Password changed. Sign in with your new password."**
5. **Second sign-in** in the browser with the new password: it landed on Overview, with the pill
   ("No cameras yet") and the bell; the error bar hidden; no strip.

`admin` therefore had 1 failed sign-in (the lockout needs 5, and the next success cleared it).
The helper's request log: `/signin1`, `/values`, `/signin2` and `/quit`, once each.

### 5.2 Pages

- **HTTP:** each address fetched by the signed-in page itself (same-origin, redirects not
  followed), parsed as HTML: status, title, first heading, "Test Mall" in the body, "KUST" or
  "Kohat" anywhere, `Â` or `â€` in the raw text, resources on another host, and the strip
  element.
- **Browser:** each page opened in the built-in browser, signed in, about 3 s after load (4 s for
  Daily reports): the heading present; the error bar hidden (`display: none`); `document.fonts`
  listing Outfit and JetBrains Mono as loaded; every resource from `localhost:5210`; no "KUST",
  "Kohat", `Â` or `â€`; "Test Mall" once (the sidebar); the page's own menu entry marked current
  (`aria-current`); no watchlist strip.

| Page | Address | HTTP | Browser |
|---|---|---|---|
| Sign-in (signed out) | `/login` | 200 (before sign-in) | OK; seen 3 times (5.1) |
| Overview | `/` | 200 | OK; "Overview" current |
| Live | `/live` | 200 | OK; "Live" current; 5.5 |
| All activity, "Latest records" | `/activity` | 200 | OK; "All activity" and "Latest records" current; 5.7 |
| All activity, "Entry and exit" | `/entry-exit` | 200 | OK; "Entry and exit" current (heading "Live Access Operations") |
| All activity, "Camera sightings" (Camera Matches) | `/camera-matches` | 200 | OK; "Camera sightings" current (heading "Camera Observation Review") |
| Alerts | `/alerts` | 200 | OK; "Alerts" and "Open alerts" current; 5.4 |
| Alerts, one alert | `/alerts?alertId=999` | 200 | OK; 5.6 |
| Unknown faces | `/unknowns` | 200 | OK; "Unknown faces" current |
| Incidents | `/incidents` | 200 | OK; "Incidents" current (heading "Incident Management") |
| People | `/persons` | 200 | OK; 5.4 |
| People, "Compare a face" | `/persons?tab=compare` | 200 | OK; heading "Compare a face", "Back to people" |
| People, "Records to fix" | `/persons?tab=review` | 200 | OK; heading "Records to fix", "Back to people" |
| People, search | `/persons?q=x` | 200 | OK; "No people yet" and "+ Add person" |
| Cameras & devices | `/cameras` | 200 | OK; "Cameras & devices" current; 5.3 |
| Daily reports | `/reports` | 200 | OK; "Daily reports" current; 5.7 |
| Users | `/users` | 200 | OK; "Users & roles" current; 5.7 |
| Audit log | `/audit` | 200 | OK; "Audit log" current; 5.7 |
| Change password | `/change-password` | 200 | OK; heading "Update Credentials", 3 password fields |
| Sign-in (signed in) | `/login` | 200 | not opened |
| Not found (unknown address) | `/trial-9-no-such-page` | 404 | not opened |
| Not found page | `/not-found` | 200 | not opened |
| Error page | `/Error` | 200 | not opened (it is the error page itself) |
| No access page | `/no-access` | 200 | not opened |

Only the last four carried an error or not-found title ("Page not found", "Something went wrong",
"No access"); none of the trial's pages did. All three "All activity" tabs are covered.

### 5.3 The P4b camera form

Only `192.0.2.10` (a documentation address that no device answers) was typed. No account or
password was typed.

- **Empty state:** "No cameras yet", "Add a camera to start watching. You need its address and a
  view-only account." and "Add your first camera"; the pill "No cameras yet".
- **"+ Add camera"** opened "Add camera", "One form. Test the connection, then save.", with
  **Name**; **Connection** Network camera (chosen) / USB camera; **Brand** Dahua, CP Plus,
  Hikvision, **Not sure** (chosen); **IP address** with Find on network; **Channel** **1**;
  **Stream** "Main, best for faces" (chosen) / Sub; "Type the full address instead"; **Account**
  ("Use a view-only account."); **Password** ("Saved encrypted. Never shown again."); **Watches
  for** Faces (chosen) / Number plates / Both; **Building**; **Floor or zone**; **Test
  connection** ("Takes a few seconds. Saving needs a passed test when the address changes.");
  **More settings**, closed (`aria-expanded` false), noted "RTSP port · group · department · role ·
  direction · restricted area"; "Saved to the audit log.", Cancel and "Save camera". No field was
  marked invalid when the dialog opened.
- **More settings** opened: its first field is **RTSP port** (required, **554**, "554 on almost
  every camera."), then Group, Department, Role, Direction, "Turned on" and "Preview window on
  the server PC".
- **"Type the full address instead"** showed the **Address** field (placeholder
  `rtsp://camera-address:554/stream`) with Find on network and **"Choose the brand and IP
  instead"**; Brand and IP were gone. **"Choose the brand and IP instead"** brought back Brand,
  IP, Channel and Stream (and RTSP port under More settings).
- **Test connection, Dahua.** Choosing Dahua showed "Dahua and CP Plus cameras use the same
  address."; typing `192.0.2.10` showed the address
  `rtsp://192.0.2.10:554/cam/realmonitor?channel=1&subtype=0` (Channel 1, Main). The button read
  "Testing..." from 0.2 s and came back after **31.2 s** (the same as TRIAL-8) with, in red:
  **"The camera did not answer. Check the address and that the PC can reach it."** It did not
  hang, the dialog stayed open and nothing was saved. The time is measured in the page, from the
  click to the button's return to "Test connection".
- "Not sure" and Find on network were not timed tonight, as the brief says (TRIAL-8: 60.2 s and
  92.2 s).
- **Cancel** asked "Close without saving? What you typed will be lost." with "Keep editing" and
  "Discard". Discard closed it. After a reload: "No cameras yet", "Add your first camera", 0 rows,
  no camera dialog, the pill "No cameras yet", and `192.0.2` nowhere in the page. The address is
  in no log line either (5.9).

### 5.4 People and the "Enrolment check" alert

- **Empty state:** "No people yet". **"+ Add person"** opened "Add person", "Photos first, then
  who the person is.":
  - **photo slots first:** "Face photos (0 of 5)" with five "+ Add photo" slots and "JPG, PNG or
    BMP, up to 10 MB each, one face per photo.";
  - then Full name, ID number ("Staff card, student or visitor number.");
  - **Type** defaulting to **Staff** (Staff, Student, Faculty, Visitor);
  - Valid until "12 Dec 2030", "4 years from today."; Category Normal / VIP / Watchlist;
    More settings ("Administrator override"); "Saved to the audit log.", Cancel and Save.
- **The image:** `grey.jpg`, a plain 640 x 480 grey (128, 128, 128) JPEG of 2,555 bytes, drawn on
  a canvas by the page itself and attached to the photo field (`DataTransfer`). No real face image
  was used.
- **The form:** "Trial9 Grey Test", "TEST-0009", Staff, Normal.
- **The slot's own check:** "Face photos (1 of 5)", "Photo 1", the badge **"No clear face"**,
  "Take out", and "Photo 1: Use a front-facing photo taken from about 1 to 1.5 m, with the whole
  head in the picture." (the preview reads "Picture not available", as in TRIAL-6 to TRIAL-8).
- **Save** showed: "Enrollment photo validation: photo 'grey.jpg' failed enrollment validation:
  **No clear face found. Use a front-facing photo taken from about 1 to 1.5 m, with the whole
  head in the picture.**" The REC-2 sentence is there word for word. The dialog stayed open;
  "Added. Recognition uses the photos within a minute." did not appear.
- Cancel asked "Close without saving?"; Discard. After a reload: "No people yet", 0 rows, the
  test name and ID nowhere in the page source.
- **The alert.** The bell read "1 open alert" and the sidebar's Alerts showed 1; there was still
  **no red strip** (the alert is not a watchlist alert). On Alerts: MEDIUM, "Enrolment check",
  "Enrolment · 17:08:55", "Enrollment for 'Trial9 Grey Test' (registration TEST-0009) was
  blocked: photo 'grey.jpg' failed enrollment validation: No clear face found. ...". **"What to do
  now"** reads:
  1. **"The photo was not saved. Take a new photo from 1 to 1.5 m, head and shoulders."**
  2. "Acknowledge when it is settled."

  None of the old duplicate-face steps appeared. Buttons: Acknowledge, Create incident, Open
  people. The list item was not marked as a watchlist item.
- **Acknowledge:** "Alert acknowledged. It is saved."; the alert read "Acknowledged" (0 "Not
  acknowledged"), "No open alerts.", the bell showed no count and the sidebar's Alerts no number.

### 5.5 Live

With no camera, after the alert was acknowledged: "Needs attention", **"All clear. Nothing needs
attention right now."**; Cameras "No cameras to show. No camera is turned on. Add or turn on a
camera under Cameras & devices."; 0 lines with "is not answering", "has not sent a picture yet",
"is offline", "Pictures stopped coming.", "Waiting for the first picture." or "Open camera"; 0
"Needs attention" items and 0 watchlist lines. The error bar stayed hidden; the pill read "No
cameras yet".

### 5.6 WATCH-1

- **No watchlist alert, no strip:** 0 `ui1-watch` elements on every page above, signed in (HTTP
  and browser) and signed out, also while the "Enrolment check" alert was open.
- **`/alerts?alertId=999`** (no such alert): HTTP 200, title "Alerts - CampusGuard"; in the
  browser the normal Alerts page ("No open alerts.", "Open alerts" current), the error bar hidden.
- **The served stylesheets hold the WATCH-1 rules.** The scoped `CampusGuard.Web.styles.css`
  (served as `CampusGuard.Web.2vonrl6kyl.styles.css`, 783,830 bytes, as in the kit) holds the
  strip (`.ui1-watch`, `-icon`, `-line`, `-dot` and `-go`), the All activity watchlist card and row
  (`.act-rec.is-watchlist` 4 times, `.act-watchmark`), the Alerts list and detail
  (`.alr-item.is-watchlist` 2, `.alr-strip.is-watchlist` 2, `.alr-watchmark`), Live
  (`.lv-need.is-watchlist` 2, `.lv-row.is-watchlist` 2) and the table row
  (`.uic-grid-row.is-alarm` 3, `var(--ui-row-watch)` 3). `campusguard-ui1-shell.css` holds the
  tokens `--ui-row-watch` and `--ui-vip` in both themes.
- **A real watchlist sighting was not shown here** (no camera, no face). It is the owner's check
  after the install (section 8, step 5).

### 5.7 Earlier checks

- **All activity** (browser): **Rows** pressed, Cards not; the browser held no saved view choice
  for this site, so Rows is the default. "Latest records" current; "No records yet." and no
  `table` element; the quiet line **"Entry and exit records appear here when a door terminal,
  barrier or card reader is connected."**; no "Access records" box; device chips only "All 0" and
  "Cameras 0"; no "none connected yet".
- **Signed-out sign-in page:** 0 `ui1-bar-health` and 0 `ui1-bar-bell` elements, at the first
  load and after the wrong password.
- **Tables:**

  | | Users | Audit log | Daily reports |
  |---|---|---|---|
  | Pager (browser) | « ‹ › » | « ‹ › » | « ‹ › » |
  | ↕ on the sortable columns | 5 | 5 | 6 |
  | First click on the first sortable column | ↑ (Username) | ↑ (Time) | ↑ (Time) |
  | Second click | ↓ | ↓ | ↓ |
  | Range | "1–1 of 1" | "1–10 of 11" | "0 records" |
  | `Â` / `â€` in the page source, HTTP and browser, before and after sorting | 0 / 0 | 0 / 0 | 0 / 0 |

- **Daily reports:** "SECURE", "RISK INDEX", "Resolved", "Minutes", "Cleared" and "Approved" 0
  times each (any case, whole page); no percentage; no canvas or SVG text in the page body.
- **Sidebar** "Test Mall" on every page, signed in and signed out. **No "KUST" or "Kohat"** on any
  page (HTTP and browser) or in any of the 16 stylesheets, scripts, fonts and images the pages
  load. All 16 answered 200: Bootstrap, `app.css`, the scoped styles, `campusguard-dashboard-v3.css`,
  `campusguard-security-template-v1.css`, `campusguard-u22-1-theme-fidelity.css`,
  `campusguard-u23-camera-observations.css`, `campusguard-ui1-shell.css`, `favicon.png`,
  `ReconnectModal.razor.js`, `HealthBanner.razor.js`, `FocusTrap.razor.js`, `blazor.web.js`,
  `operator-dialogs.js` and the two fonts. None holds `@import`, `fonts.googleapis` or
  `fonts.gstatic`.
- **Fonts, served locally:** the 4 `@font-face` rules in `campusguard-ui1-shell.css` (Outfit,
  JetBrains Mono, and the older names Inter and Space Grotesk) point at two files,
  `/fonts/outfit-latin-wght-normal.woff2` and `/fonts/jetbrains-mono-latin-wght-normal.woff2`,
  which answered 200 with `font/woff2`. In the browser every page lists Outfit and JetBrains Mono
  as loaded; Users, Audit log and Daily reports also list "Inter", the Outfit file under the older
  sheets' name.

### 5.8 Console

The console showed 3 errors `Uncaught (in promise) SyntaxError: Unexpected token '<', "<!DOCTYPE
"... is not valid JSON`, one for each load of the **signed-out sign-in page** (first load, wrong
password, sign-out after the password change): `/_blazor/initializers` answers the sign-in page
while signed out (found in TRIAL-4). And one "Failed to load resource: 404": the page sweep's own
fetch of the unknown address. The user sees nothing of either.

### 5.9 Logs (counts only)

I counted the levels after Stop and before Remove, inside the elevated script. No log line was
printed.

| Log | Lines | INF | WRN | ERR | FTL | Lines without a level |
|---|---|---|---|---|---|---|
| `web-20261212.log` | 891 | 873 | 3 | 2 | 0 | 13 |
| `worker-20261212.log` | 44 | 43 | 1 | 0 | 0 | 0 |

(`launcher.log`: 10 lines of the launcher's own, no level.)

The script also counted fixed phrases on the WRN and ERR lines and over the whole log, and named
the logging class of each WRN and ERR line:
- **Web WRN 3:** "No dashboard accounts existed" 1; "Login failed" 1 (`AccountSignIn`), the one
  wrong password of 5.1; 1 slow-request warning (`PerformanceBehavior`) on
  `TestCameraStreamCommand`, the one stream test of 5.3 (about 31 s). Fewer than TRIAL-8's 8
  because tonight ran one wrong password and one stream test.
- **Web ERR 2,** the same two as in TRIAL-5 to TRIAL-8:
  1. **The antiforgery line** (`DefaultAntiforgery`, "deserializing the token"): the built-in
     browser still held a `localhost` antiforgery cookie from an earlier run's key ring. The Web
     logs this once and issues a new cookie. An InPrivate window, as the README asks for, has no
     old cookie.
  2. **The refused grey photo** (`ExceptionBehavior`, "Unhandled exception"); "failed enrollment
     validation" is once in the log, in the exception text under it.
- **Web log, other phrases:** "password changed" 2; "acknowledg" 2 (INF lines).
- **Worker WRN 1:** "No enabled cameras in the registry" (`CameraWorker`), expected without a
  camera. "Camera seeding is off" 1 and "Connected to EventHub" 1. The word "Watchlist" is on 16
  Worker lines, all INF (none WRN or ERR); only the word was counted, the lines were not read.
- **The test address `192.0.2.` and `alertId` are in no log line** of either program.

## 6. KUST folders, before and after

Metadata only: file count, total bytes and newest write time from the directory listing. No file
was opened.
- **Before:** taken at 12:01:05 UTC, after the kit build, in the brief's order.
- **After:** taken at 12:11:56 UTC, after the rehearsal's clean-up.

| Folder | Before | After |
|---|---|---|
| `D:\CampusGuardData` | 33,168 files, 7,882,127,158 bytes, newest 2026-12-08T11:40:40Z | **unchanged** |
| `D:\CampusGuardRuntime` | 634 files, 979,912,129 bytes, newest 2026-12-08T14:02:32Z | **unchanged** |

- This session's shell is not elevated, so it may not list
  `D:\CampusGuardRuntime\secrets\admin-reset`. That folder was skipped in both counts, without
  being entered.
- The totals are the same as in TRIAL-1 to TRIAL-8.

## 7. Standing points

- **A watchlist sighting was not seen here.** The rehearsal has no camera and no face, so the red
  card and row on All activity, the strip's text, Live's red first line, "Open alert" and the
  strip going away after Acknowledge are the owner's check after the install (section 8, step 5).
  The stylesheet rules and the absence of the strip without a watchlist alert are checked (5.6).
- **"Not sure" still takes about a minute when the camera does not answer** (TRIAL-8: 60.2 s; Find
  92.2 s). Not timed tonight. At the mall: choose **Dahua** when the camera is a Dahua, and check
  the IP before pressing Test (Dahua alone: 31.2 s on a dead address).
- **The first fallback has no WATCH-1.** `-kit-ecebbbf` has P4b (and the new README only in the
  new kit) but no red strip, no watchlist colours and no `/alerts?alertId=`. The second fallback,
  `-kit-74896c0`, also lacks P4b (see the TRIAL-8 report). Use a fallback only if the new kit
  cannot be installed.
- **Log lines that look like faults but are not:** each failed stream test adds one WRN, each
  refused enrolment photo one ERR with a stack trace, and a browser with an old `localhost` cookie
  one antiforgery ERR (5.9). Unchanged in kind since TRIAL-8.
- **The console errors** are the known signed-out ones and the sweep's own 404 (5.8).
- **Not covered here, as in TRIAL-2 to TRIAL-8:**
  - no camera, no real enrolment and no recognition (no camera and no face image);
  - "Test connection" passing on a real camera and saving a camera;
  - Live's line for a camera that is not answering or waiting (needs a camera);
  - the camera template dialog ("Add face as template" needs a camera sighting);
  - the "Face found" path, "Photo saved · getting ready" and the Photos tab with real tiles;
  - a watchlist sighting (above).

  The owner's own steps cover the first three and the last (below).
- **`D:\CGTmp\trial-test`** was there before this session and was not touched (section 0). Step 1
  below removes the install in it before the new one.
- **Background tasks:** none left. The tests, the kit build, both elevated scripts and the helper
  all ended. No CampusGuard process is running. (One `node.exe` started on 2026-12-10 is not this
  session's and was left alone.)
- **Sign-in helper:** it lived only in the session scratch folder and listened only on
  127.0.0.1:5266. It was never committed. I delete it with the scratch folder after this commit.
- **Scratch folder:** it holds the helper, the kit-check, byte-scan, metadata and kit-list
  scripts and their outputs, the two elevated scripts and their transcripts, and the test log and
  TRX. I delete it after this commit.
- **Built-in browser:** its profile may still hold cookies and cached pages for `localhost:5210`.
  They are worthless: the key ring that signed the cookies is deleted, and the cached pages show
  an empty trial with no names.
- **Git:** `ops/trial-9` = `5a2a674` (the kit commit) + this report. Ready to push after the
  owner's gitleaks scan.

## 8. The owner's next steps

0. Scan and move `master`: `gitleaks git -v --log-opts="master..ops/trial-9"`, then
   `git fetch . ops/trial-9:master`, then `git push origin master ui/ui-pages ops/trial-9`.
1. Remove the current install: `cd D:\CGTmp\trial-test`, then `.\Stop-Trial.ps1`, then `cd D:\`,
   then `& 'D:\CGTmp\trial-test\Remove-Trial.ps1'`.
2. Install from the new kit with `-TrialRoot 'D:\CGTmp\trial-test' -SiteName "NextGenZ Test"`
   (`cd D:\CGTmp\CampusGuardTrial-kit`, then `.\Install-Trial.ps1 ...`), then start it. At the
   mall the owner types the mall's real name himself.
3. Add the real camera with Brand **Dahua**, the camera's IP, Channel **1**, Stream **Main**, and
   the account. "Test connection" must pass before saving.
4. Enrol again (the removal deletes the people): "+ Add person" with 2 to 3 front-facing photos
   of a consenting team member, Category **Normal**. Then walk past the camera.
5. Watchlist check: add a second consenting team member, not enrolled otherwise, with Category
   **Watchlist**, and let him walk past. Check the red card and row on All activity, the red strip
   on every page, Live's red first line, "Open alert", and that the strip goes after
   Acknowledge.
