# TRIAL-8 report: the trial kit with P4b (camera form by brand and IP) (2026-12-12)

Branch `ops/trial-8`, from `ui/ui-pages` `ecebbbf`. One commit on top: this report. Nothing pushed,
nothing merged. The owner scans with gitleaks, moves `master` and pushes.

## 0. Start conditions

All three were met at the start.
- **Other sessions:** none was working. "CampusGuard UI-LOOP rehearsal packages" (the P4b
  session) was idle, last active 09:56 UTC; the TRIAL-7 and P4 sessions were idle too.
- **Tree:** clean, on `ui/ui-pages` at `ecebbbf`.
- **Programs and port:** no CampusGuard program was running and nothing listened on 5210. The
  port showed 7 closed connections in TIME_WAIT (on `::1`), so something had used it a few
  minutes before; nothing listened.

`master` was `5b0f3fe` (TRIAL-7's report), an ancestor of `ops/trial-8`.

**P4b paths:** `git diff --stat 5b0f3fe ecebbbf -- CampusGuard.Infrastructure/AI
CampusGuard.Infrastructure/Persistence CampusGuard.Core/Application/Persons/Commands
CampusGuard.VisionWorker deploy` printed nothing. P4b changed no file there.

**`D:\CGTmp\trial-test`:** it was in `D:\CGTmp` at the start and at the end, created at 08:43:44
UTC and last written at 10:35:59 UTC. That last write was about 40 s before this session first
looked at it (10:36:40 UTC), and the times were the same at the end. Together with the closed
connections on 5210, this fits the owner's install having been stopped just before the session
began. I did not open, list, start, stop, remove or copy anything in it. I only saw its name and
times in listings of `D:\CGTmp`.

As in TRIAL-4 to TRIAL-7, this session's shell was **not** running as administrator. The elevated
steps ran in two short scripts started with the Windows "Run as administrator" prompt (section 5).
The owner clicked Yes on both, each at the first prompt.

## 1. The kit commit

- **Kit commit:** `ecebbbfb98698d6d836c46101b40222c72c0b1b7`, "docs(P4b): UI-PLAN P4b code done,
  Handoff line". No cherry-pick: `ops/trial-8` was created at it.
- Since the TRIAL-7 kit (`74896c0`), it adds the TRIAL-7 report (`5b0f3fe`) and:
  - `9c021af`, `6180a6f`: plan only;
  - `2d1e952`: enrolment check steps follow the refusal reason (wording only);
  - `5b05b82`: Live "Needs attention" lists a camera that is not answering;
  - `6392d6d`: the camera template dialog on the shared dialog; Add is off when the quality check
    lists a problem;
  - `af31b9d`: the camera form by Brand (Dahua, CP Plus, Hikvision, Not sure), IP, Channel and
    Stream;
  - `ecebbbf`: plan and Handoff line.
- Between the two kit commits only `CampusGuard.Web` (10 files) and three Core files changed
  (`AlertGuidance.cs`, `CameraBrandAddress.cs`, `NeedsAttention.cs`); the rest are tests and docs.
  No Infrastructure, Shared, VisionWorker or `deploy` file changed.

## 2. Full suite

At `ecebbbf`:
- `dotnet build CampusGuard.slnx`: **0 warnings, 0 errors** (60 s).
- `dotnet test CampusGuard.Tests --no-build --blame-hang-timeout 10m`, with a TRX log, 10:38:12 to
  10:40:53 UTC, nothing else running:

  **Passed 2,954, failed 0, skipped 2, total 2,956 (2 min 32 s).**

  The 2 skipped are the opt-in perf pair (`FramePathPerfTests.MeasureFramePathStages` and
  `MeasureTrackFusionCost`). No test needed a rerun.

## 3. The kit

`D:\CGTmp\CampusGuardTrial-kit`, built by `deploy\trial\Build-TrialKit.ps1 -Ref ecebbbfb98698d...`:

| | |
|---|---|
| Commit | `ecebbbfb98698d6d836c46101b40222c72c0b1b7` (`ops/trial-8`) |
| Release | `20261212-1541-ecebbbf`, self-contained |
| Files | 882 |
| Size | 683,644,344 bytes (652.0 MB) |
| Build time | 184 s (started 10:41:13 UTC, KIT.json written 10:44:14 UTC) |
| Capabilities | `credential-protection, retention-dry-run, service-host, admin-reset, health-alerts, https-lan, path-guard, camera-seed-switch` (unchanged) |

I ran the builder plainly, without `*>&1`. Its output held no warning.

Checked afterwards:
- **KIT.json** (3,874 bytes):
  - product `CampusGuardTrialKit`, the commit above, the release above, `selfContained` true;
  - 15 listed files. For every one, the size and SHA-256 match KIT.json.
- **RELEASE.json** names the same commit.
- **Scripts match the commit.** 14 files are byte-identical to their blobs in `ecebbbf`
  (`git hash-object --no-filters` against `git rev-parse ecebbbf:<path>`):
  - the 6 trial scripts and `README-TRIAL.md`;
  - the 7 deploy scripts they reuse.

  All 14 blobs are the same in `74896c0`, so these are also the first fallback kit's scripts,
  byte for byte.
- **Release verification:** `Test-CgTrialKit` reports OK with 0 problems.
- **Content:** the builder's own check passed. My own name scan found no database, key, key ring,
  hub key, certificate, password or sign-in file, no picture of a person and no video. It used the
  builder's list plus `.svg`, `.mov` and `.heic`; its only match was `deploy\New-HubKey.ps1`, a
  script. The wider scan (also "secret", "credential", "key", `.png`, `.ico`, `.cer`, `.crt`,
  `.onnx`, `.txt`, `.log`, `.csv`, `.xml`, `.zip` and `.json`) matched the same 42 names as in
  TRIAL-5 to TRIAL-7. The only images are the dashboard's own `wwwroot\favicon.png` (1,148 bytes)
  and `wwwroot\images\entry-exit-campus-map.png` (160,223 bytes), as before. I did not open them.
- **Compared with the first fallback kit `74896c0`** (paths inside the release):
  - **Added:** none. **Removed:** none.
  - **Changed: 24 files**, the usual 24 of TRIAL-5 and TRIAL-6:
    - KIT.json and RELEASE.json;
    - Web and Worker, each: `CampusGuard.Core`, `CampusGuard.Infrastructure` and
      `CampusGuard.Shared` (`.dll` and `.pdb`);
    - Web: `CampusGuard.Web.dll`, `.exe`, `.pdb`, the static-asset endpoint list and
      `CampusGuard.Web.styles.css` with its `.br` and `.gz`;
    - Worker: `CampusGuard.VisionWorker.dll`, `.exe` and `.pdb`.
  - Size changes:
    - `CampusGuard.Web.dll`: 2,384,384 to 2,407,936 bytes (+23,552);
    - `CampusGuard.Core.dll` (Web and Worker): 1,251,840 to 1,266,176 bytes (+14,336);
    - `CampusGuard.Web.styles.css`: 775,886 to 778,551 bytes (`.br` 85,005 to 85,112; `.gz`
      113,993 to 114,120).

    `CampusGuard.Infrastructure`, `CampusGuard.Shared` and the Worker's own files keep their
    sizes. None of their source files changed; the bytes differ only by the build's commit stamp.
  - The kit is 81,043 bytes larger.
- **KUST byte scan** of all 882 files (any case; ASCII and UTF-16 at both byte alignments, both
  byte orders) found the same 5 files with the same counts as in TRIAL-2 to TRIAL-7. "Kohat" was
  in none:
  - `CampusGuard.Trial.ps1` (18), `Install-Trial.ps1` (3), `README-TRIAL.md` (1),
    `Remove-Trial.ps1` (1): the operator-facing text and refusals listed in the TRIAL-1b report;
  - `Web\CampusGuard.Web.dll` (2, UTF-16): the default "KUST Security Operations". It shows only
    when `Dashboard:SiteName` is missing, and the trial always writes it.

## 4. The old kits

All seven are kept. None was deleted. All eight kits verify (`Test-CgTrialKit` OK, 0 problems),
checked after the rehearsal.

| Folder | Commit, release | Files | Bytes |
|---|---|---|---|
| `D:\CGTmp\CampusGuardTrial-kit` (**new**) | `ecebbbf`, `20261212-1541-ecebbbf` | 882 | 683,644,344 |
| `D:\CGTmp\CampusGuardTrial-kit-74896c0` (**first fallback**, TRIAL-7) | `74896c0`, `20261212-1318-74896c0` | 882 | 683,563,301 |
| `D:\CGTmp\CampusGuardTrial-kit-77ce8d3` (**second fallback**, TRIAL-6) | `77ce8d3`, `20261212-1135-77ce8d3` | 882 | 683,552,899 |
| `D:\CGTmp\CampusGuardTrial-kit-333dcf4` (TRIAL-5) | `333dcf4`, `20261211-1821-333dcf4` | 882 | 683,723,314 |
| `D:\CGTmp\CampusGuardTrial-kit-bddc75e` (TRIAL-4) | `bddc75e`, `20261211-1541-bddc75e` | 882 | 683,551,898 |
| `D:\CGTmp\CampusGuardTrial-kit-b9196ca` (TRIAL-3) | `b9196ca`, `20261211-0709-b9196ca` | 879 | 683,325,192 |
| `D:\CGTmp\CampusGuardTrial-kit-1915f54` (TRIAL-2) | `1915f54`, `20261210-1853-1915f54` | 879 | 683,340,092 |
| `D:\CGTmp\CampusGuardTrial-kit-2bd6855` (TRIAL-1b) | `2bd6855`, `20261210-1320-2bd6855` | 883 | 683,362,189 |

- I renamed `D:\CGTmp\CampusGuardTrial-kit` (TRIAL-7's kit, `74896c0`) to `-kit-74896c0` before
  the build. Its count and size are the same before and after the rename (882 files,
  683,563,301 bytes).
- `-77ce8d3`, `-333dcf4`, `-bddc75e`, `-b9196ca`, `-1915f54` and `-2bd6855` were left as they were.

## 5. Rehearsal on this PC

The rehearsal used no camera and no face image, and only the documentation address `192.0.2.10`
in the camera form. It made no firewall, service, scheduled-task or power-setting change. The KUST
pilot was not running.
- Root: `D:\CGTmp\trial-dryrun\CampusGuardTrial`, port 5210, `-SiteName "Test Mall"`.
- Sleep was answered No in advance with `-TurnOffSleep No`, the same answer as N. The elevated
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
| Install | All 9 checks OK in 84 s: Windows 10 Pro build 19045, 64-bit; administrator; 4 cores, 11.8 GB (3 recognition threads); port 5210 free; site name "Test Mall"; new trial folder on a fixed NTFS drive; kit release `20261212-1541-ecebbbf` (commit `ecebbbf`) with every file verified; Media Foundation, OpenCV and SQLite load; no CampusGuard program. Then 8 steps: "Power settings left as they are."; the dashboard started once and stopped gracefully (866 release files verified against RELEASE.json). |
| Start-Trial | "CampusGuard is running." in 14 s. |
| Check-Trial | Dashboard answering; both programs running; heartbeat 10 s (OK); cameras online 0 of 0 enabled; 0 people registered, 0 with face photos; today 0 recognised, 0 unknown; CPU 8 %; 1 GB of 11.8 GB memory free; disk D: 824.5 GB free. One attention line: "No camera is enabled yet", expected. |
| Sign-in | A Node helper in the session scratch folder, listening on 127.0.0.1:5266 only (5.1). |
| Pages | Every page answered without an error page, with sidebar "Test Mall" and no "KUST" or "Kohat" (5.2). |
| P4b camera form | Every field as asked; Test connection failed with a plain message: Dahua 31.2 s, "Not sure" **60.2 s**; Find on network plain messages; Cancel saved nothing (5.3). |
| People | One-screen form, REC-2 sentence for a grey JPG, nothing saved; the "Enrolment check" alert shows the new steps, acknowledged (5.4). |
| Live | "Needs attention" shows "All clear." and no camera line; no error (5.5). |
| Earlier checks | All activity in Rows with the quiet line; no pill or bell signed out; tables, Daily reports, sidebar, fonts as before (5.6). |
| Logs (counts only) | Web: 2 ERR, 8 WRN; Worker: 0 ERR, 1 WRN. All explained in 5.8. |
| Stop-Trial | Worker and Web "stopped gracefully" in 4 s. |
| Remove-Trial | Deleted 893 files, 652.6 MB (684,297,789 bytes), the same file count as TRIAL-4 to TRIAL-7. Folder still exists: no. Programs running: none. Port 5210 free. Power not changed. |
| Receipt | `CampusGuard-trial-removal-20261212-155934.txt`: 989 bytes, 21 lines, all CRLF, pure ASCII. All 18 non-empty lines are word for word in the printed confirmation, which named the folder, 893 files, the size, "Video clips were not recorded in this trial", the three checks and the power line. Then deleted. |
| Afterwards | `D:\CGTmp\trial-dryrun` deleted; browser tab closed; helper stopped. No CampusGuard process; nothing listening on 5193, 5194, 5210, 5266, 5291 or 5300; no `%ProgramData%\CampusGuard`. |

The transcripts show the line `PS>TerminatingError(Get-Process): ... Cannot find a process with
the process identifier <PID>` just before a "stopped gracefully" (once in Install's own start and
stop, once in Stop). It is the stop script's wait loop meeting a process that has already gone, as
in TRIAL-4 to TRIAL-7. It is not a failure.

### 5.1 Sign-in

The helper printed only "listening", the lengths and its request paths. No password was printed,
stored in a file or typed into a tool call. It read the one-time file itself and kept the new
password in memory. The browser steps filled the fields from page scripts that returned lengths
only.

1. **Signed-out sign-in page (browser):** "Test Mall" right under "CampusGuard AI", no "Console
   Gateway", title "Sign in - CampusGuard", no status pill, no bell, no "Go to page".
2. **Wrong password (browser).** The page filled `admin` and a random 16-character wrong value
   from the helper and posted the form. `/login?error=...` showed **"The username or password is
   not right."** once; no "Invalid credentials", no "Console Gateway", no "KUST" or "Kohat"; the
   password field empty; no pill or bell.

   Over HTTP the helper saw the same: a 302 to `/login?error=` with exactly that sentence, the
   sentence once on the page, "Invalid credentials" and "Console Gateway" 0 times, "Test Mall"
   twice (sidebar and under the product name).
3. **First sign-in with the one-time password:** it landed on `/change-password` at the first
   try, heading "Update Credentials" with its 3 fields. The helper sent only the value on the
   "Password: " line (20 characters of a 293-character file). The sidebar already read
   "Test Mall".
4. **Forced password change.** The page fetched the three values from the helper and filled the
   form itself. Only the lengths (20, 24, 24) came back. It then signed out to `/login` with
   "Password changed. Sign in with your new password.".
5. **Second sign-in** in the browser with the new password: it landed on Overview, with the pill
   ("No cameras yet") and the bell; the error bar hidden.
6. **The helper's own sign-in** over HTTP: `POST /login-endpoint` 302 to `/`. Before that,
   signed out, `/` answered 302 to `/login?ReturnUrl=%2F` and `/login` answered 200 with
   "Test Mall" twice, "CampusGuard AI" once and no "KUST", "Kohat" or "Console Gateway".

`admin` therefore had 2 failed sign-ins (the browser's and the helper's wrong password); the
lockout needs 5, and the next success clears the count. The helper's request log: `/wrong`,
`/signin1`, `/values`, `/signin2`, `/check`, `/grey.jpg` and `/quit`, once each.

### 5.2 Pages

- **HTTP:** the server-rendered page from the helper's signed-in session, read after decoding the
  HTML character references. For every page below: "Test Mall" present; no "KUST", "Kohat", `Â`
  or `â€`; no resource on another host; none of the error page's or the not-found page's own
  sentences, except on `/Error`, `/not-found`, `/no-access` and the unknown address. (Every page
  carries Blazor's hidden error-bar template, "An unhandled error has occurred. Reload"; in the
  browser it stayed hidden, `display: none`, on every page.)
- **Browser:** the page in the built-in browser, signed in, about 3 s after load (4 s for Daily
  reports): the heading present; the error bar hidden; `document.fonts` listing Outfit and
  JetBrains Mono as loaded; every resource from `localhost:5210`; no "KUST", "Kohat", `Â` or
  `â€`; "Test Mall" once (the sidebar); the page's own menu entry marked current
  (`aria-current`).

| Page | Address | HTTP | Browser |
|---|---|---|---|
| Sign-in (signed out) | `/login` | 200 | OK; seen 3 times (5.1) |
| Overview | `/` | 200 | OK; "Overview" current |
| Live | `/live` | 200 | OK; "Live" current; 5.5 |
| All activity, tab "Latest records" | `/activity` | 200 | OK; "All activity" and "Latest records" current; 5.6 |
| All activity, tab "Entry and exit" | `/entry-exit` | 200 | OK; "Entry and exit" current (heading "Live Access Operations") |
| All activity, tab "Camera sightings" (Camera Matches) | `/camera-matches` | 200 | OK; "Camera sightings" current (heading "Camera Observation Review") |
| Alerts | `/alerts` | 200 | OK; "Alerts" and "Open alerts" current; 5.4 |
| Unknown faces | `/unknowns` | 200 | OK; "Unknown faces" current |
| Incidents | `/incidents` | 200 | OK; "Incidents" current (heading "Incident Management") |
| People | `/persons` | 200 | OK; 5.4 |
| People, "Compare a face" | `/persons?tab=compare` | 200 | OK; heading "Compare a face", "Back to people" |
| People, "Records to fix" | `/persons?tab=review` | 200 | OK; heading "Records to fix", "Back to people" |
| People, search | `/persons?q=x` | 200 | OK; "No people yet" and "+ Add person" |
| Cameras & devices | `/cameras` | 200 | OK; 5.3 |
| Daily reports | `/reports` | 200 | OK; "Daily reports" current; 5.6 |
| Users | `/users` | 200 | OK; "Users & roles" current; 5.6 |
| Audit log | `/audit` | 200 | OK; "Audit log" current; 5.6 |
| Change password | `/change-password` | 200 | OK; its 3 fields present (heading "Update Credentials") |
| Sign-in (signed in) | `/login` | 200 | not opened |
| Not found (unknown address) | `/trial-8-no-such-page` | 404 | not opened |
| Not found page | `/not-found` | 200 | not opened |
| Error page | `/Error` | 200 | not opened (it is the error page itself) |
| No access page | `/no-access` | 200 | not opened |

All three "All activity" tabs are covered: the menu model lists exactly these three.

### 5.3 The P4b camera form

Only `192.0.2.10` (a documentation address that no device answers) was typed. No account or
password was typed.

- **Empty state:** "No cameras yet", "Add a camera to start watching. You need its address and a
  view-only account." and "Add your first camera"; the pill "No cameras yet".
- **"+ Add camera"** opened "Add camera", "One form. Test the connection, then save.", with:
  - **Name** ("As people call it: Main Gate, Library entrance.");
  - **Connection:** Network camera (chosen) / USB camera;
  - **Brand:** Dahua, CP Plus, Hikvision, **Not sure** (chosen by default), with "Find on network
    or Test connection finds out which address the camera answers.";
  - **IP address** with **Find on network** ("Four numbers with dots, as set on the camera.");
  - **Channel** **1** ("1 for a camera on its own; through a recorder, its channel there.");
  - **Stream:** **"Main, best for faces"** (chosen) / Sub;
  - the line "Test connection tries the Dahua / CP Plus address, then the Hikvision one." and
    **"Type the full address instead"**;
  - **Account** ("Use a view-only account."), **Password** ("Saved encrypted. Never shown
    again.");
  - **Watches for:** Faces (chosen) / Number plates / Both;
  - **Building**, **Floor or zone**;
  - **Test connection** ("Takes a few seconds. Saving needs a passed test when the address
    changes.");
  - **More settings**, closed (`aria-expanded` false), with the note "RTSP port · group ·
    department · role · direction · restricted area". Opened, its first field is **RTSP port**
    (required, **554**, "554 on almost every camera."), then Group, Department, Role, Turned on
    and "Preview window on the server PC";
  - "Saved to the audit log.", Cancel and "Save camera".

  No field was marked invalid when the dialog opened.
- **"Type the full address instead"** showed the **Address** field (required, empty, placeholder
  `rtsp://camera-address:554/stream`) with Find on network and **"Choose the brand and IP
  instead"**; Brand and IP were gone. **"Choose the brand and IP instead"** brought back Brand
  (still "Not sure"), IP, Channel 1 and Stream, with nothing marked invalid.
- **Test connection, Dahua.** With Dahua chosen and `192.0.2.10` typed, the form showed the
  address `rtsp://192.0.2.10:554/cam/realmonitor?channel=1&subtype=0`. The button read
  "Testing..." and came back after **31.2 s** with, in red: **"The camera did not answer. Check
  the address and that the PC can reach it."** It did not hang and saved nothing.
- **Test connection, "Not sure".** Choosing "Not sure" cleared the earlier result and showed the
  line about both addresses again. The test showed "Trying the Dahua / CP Plus address..." at
  0.0 s and "Trying the Hikvision address..." at 30.1 s, and came back after **60.2 s** with, in
  red: **"The camera did not answer. Check the address and that the PC can reach it. Neither the
  Dahua / CP Plus nor the Hikvision address opened. Choose the brand, or type the full address
  instead."** This is **0.2 s over the brief's 60 seconds** (section 7).
- The times are measured in the page, from the click to the button's return to "Test
  connection", so they include the dashboard's round trip. Each try ends at the camera library's
  own open limit of about 30 s.
- **Find on network:**
  - **Dahua, `192.0.2.10` typed:** "Looking for cameras on this network...", then after
    **32.2 s**: "The camera did not answer the network search. The usual Dahua / CP Plus address
    is filled in. Test the connection, then save." No stream test ran.
  - **IP field empty:** after **3.1 s**: "No camera answered. Type the camera's address
    instead." The IP field showed only its hint: no `aria-invalid`, **no red line**.
  - **"Not sure", `192.0.2.10` typed:** the network search took 32.0 s, then the form tried the
    Dahua address (to 62.1 s) and the Hikvision address, and ended after **92.2 s** with the
    same red message as the "Not sure" test.
- **The Name field** read "Type the camera's name." after the first change to the form (choosing
  Dahua), because its focus had moved on with the field still empty. This is P4's rule: a field
  counts as left only once something in the form has changed. A fresh form showed no error.
- **Cancel** asked "Close without saving? What you typed will be lost." with "Keep editing" and
  "Discard". Discard closed it. After a reload: "No cameras yet", "Add your first camera", 0 rows,
  no dialog, the pill "No cameras yet", and `192.0.2` nowhere in the page. The Audit log still
  read "1–10 of 11", as before the camera checks. The address is in no log line either (5.8).

### 5.4 People and the "Enrolment check" alert

- **Empty state:** "No people yet". **"+ Add person"** opened "Add person", "Photos first, then
  who the person is.":
  - **photo slots first:** "Face photos (0 of 5)" with five "+ Add photo" slots and "JPG, PNG or
    BMP, up to 10 MB each, one face per photo.";
  - then Full name, ID number ("Staff card, student or visitor number.");
  - **Type** defaulting to **Staff** (Staff, Student, Faculty, Visitor);
  - Valid until "12 Dec 2030", "4 years from today."; Category Normal / VIP / Watchlist;
    More settings ("Administrator override"); "Saved to the audit log.", Cancel and Save.
- **The image:** `grey.jpg`, a plain 640 x 480 grey (128, 128, 128) JPEG of 5,425 bytes, made with
  `System.Drawing` in the session scratch folder. The helper served it and the page attached it to
  the photo field itself (`DataTransfer`). No real face image was used.
- **The form:** "Trial8 Grey Test", "TEST-0008", Staff, Normal.
- **The slot's own check:** "Face photos (1 of 5)", "Photo 1", the badge **"No clear face"**,
  "Take out", and "Photo 1: Use a front-facing photo taken from about 1 to 1.5 m, with the whole
  head in the picture." (the preview reads "Picture not available", as in TRIAL-6 and TRIAL-7).
- **Save** showed: "Enrollment photo validation: photo 'grey.jpg' failed enrollment validation:
  **No clear face found. Use a front-facing photo taken from about 1 to 1.5 m, with the whole
  head in the picture.**" The REC-2 sentence is there word for word. The dialog stayed open;
  "Added. Recognition uses the photos within a minute." did not appear.
- Cancel asked "Close without saving?"; Discard. After a reload: "No people yet", 0 rows, the
  test name and ID nowhere in the page source.
- **The alert.** The bell read "1 open alert" and the sidebar's Alerts showed 1. On Alerts:
  MEDIUM, "Enrolment check", "Enrolment · 15:58:11", "Enrollment for 'Trial8 Grey Test'
  (registration TEST-0008) was blocked: photo 'grey.jpg' failed enrollment validation: No clear
  face found. ...". **"What to do now"** now reads:
  1. **"The photo was not saved. Take a new photo from 1 to 1.5 m, head and shoulders."**
  2. "Acknowledge when it is settled."

  None of the old duplicate-face steps ("Open both people in People and compare their photos.",
  "The same person: ...", "Two different people: ...") appeared. Buttons: Acknowledge, Create
  incident, Open people.
- **Acknowledge:** the alert then read "Acknowledged" (0 "Not acknowledged"), the bell showed no
  count and the sidebar's Alerts no number.

### 5.5 Live

With no camera, after the alert was acknowledged: "Needs attention", **"All clear. Nothing needs
attention right now."**; Cameras "No cameras to show. No camera is turned on. ..."; 0 lines with
"is not answering", "has not sent a picture yet", "is offline", "Pictures stopped coming.",
"Waiting for the first picture." or "Open camera". The error bar stayed hidden; the pill read "No
cameras yet". The HTTP read (before the enrolment) showed the same: "All clear." once and no
camera line.

### 5.6 Earlier checks

- **All activity** (browser): **Rows** pressed, Cards not; the browser held no saved view choice
  for this site, so Rows is the default. "Latest records" current; "No records yet." and no
  `table` element; the quiet line **"Entry and exit records appear here when a door terminal,
  barrier or card reader is connected."**; no "Access records" box; device chips only "All 0"
  and "Cameras 0" (no Face terminals, Plate cameras or Card readers chip, no "none connected yet",
  also over HTTP).
- **Signed-out sign-in page:** 0 `ui1-bar-health` and 0 `ui1-bar-bell` elements, at the first
  load, after the wrong password, and over HTTP.
- **Tables:**

  | | Users | Audit log | Daily reports |
  |---|---|---|---|
  | Pager (HTTP and browser) | « ‹ › » | « ‹ › » | « ‹ › » |
  | ↕ on the sortable columns | 5 | 5 | 6 |
  | First click on the first sortable column | ↑ (Username) | ↑ (Time) | ↑ (Time) |
  | Second click | ↓ | ↓ | ↓ |
  | Range | "1–1 of 1" | "1–10 of 11" | "0 records" |
  | `Â` / `â€` in the page source, HTTP and browser, before and after sorting | 0 / 0 | 0 / 0 | 0 / 0 |

  Daily reports shows "0 records", not "1–N of M", as in TRIAL-4 to TRIAL-7: a trial without a
  camera has no records.
- **Daily reports:** "SECURE", "RISK INDEX", "Resolved", "Minutes", "Cleared" and "Approved" 0
  times each (any case, whole page, HTTP and browser); no percentage (the HTTP search left out
  style blocks and `style` attributes); no chart, canvas or SVG text in the page body.
- **Sidebar** "Test Mall" on every page, signed in and signed out. **No "KUST" or "Kohat"** on any
  page (HTTP and browser) or in any of the 12 stylesheets, scripts and images the pages load. All
  12 answered 200: Bootstrap, `app.css`, the scoped `CampusGuard.Web.styles.css` (778,551 bytes,
  as in the kit), `campusguard-dashboard-v3.css`, `campusguard-security-template-v1.css`,
  `campusguard-u22-1-theme-fidelity.css`, `campusguard-u23-camera-observations.css`,
  `campusguard-ui1-shell.css`, `favicon.png`, `ReconnectModal.razor.js`, `blazor.web.js` and
  `operator-dialogs.js`. None holds `@import`, `fonts.googleapis` or `fonts.gstatic`.
- **Fonts, served locally:** the 4 `@font-face` rules in `campusguard-ui1-shell.css` (Outfit,
  JetBrains Mono, and the older names Inter and Space Grotesk) point at two files,
  `/fonts/outfit-latin-wght-normal.woff2` and `/fonts/jetbrains-mono-latin-wght-normal.woff2`,
  which answered 200 with `font/woff2` (32,292 and 40,404 bytes). In the browser every page lists
  Outfit and JetBrains Mono as loaded; Users, Audit log and Daily reports also list "Inter", the
  Outfit file under the older sheets' name. Every page's resources came from `localhost:5210`
  only.

### 5.7 Console

During the whole rehearsal the console showed 3 errors, all `Uncaught (in promise) SyntaxError:
Unexpected token '<', "<!DOCTYPE "... is not valid JSON`, one for each load of the **signed-out
sign-in page** (first load, wrong password, sign-out after the password change). TRIAL-4 found the
cause: `/_blazor/initializers` answers the sign-in page while signed out. The user sees nothing.

### 5.8 Logs (counts only)

I counted the levels after Stop and before Remove, inside the elevated script. No log line was
printed.

| Log | Lines | INF | WRN | ERR | FTL | Lines without a level |
|---|---|---|---|---|---|---|
| `web-20261212.log` | 1,059 | 1,036 | 8 | 2 | 0 | 13 |
| `worker-20261212.log` | 50 | 49 | 1 | 0 | 0 | 0 |

(`launcher.log`: 10 lines of the launcher's own, no level.)

The script also counted fixed phrases on the WRN and ERR lines and over the whole log, and named
the logging class of each WRN and ERR line:
- **Web WRN 8:**
  - "No dashboard accounts existed" 1;
  - "Login failed" 2 (`AccountSignIn`), one for each wrong password in 5.1;
  - **5 slow-request warnings** (`PerformanceBehavior`) on `TestCameraStreamCommand`: one for each
    stream test of 5.3 (Dahua test 1, "Not sure" test 2, "Not sure" Find 2). Each took about
    30 s. New with P4b's form, harmless.
- **Web ERR 2,** the same two as in TRIAL-5 to TRIAL-7:
  1. **The antiforgery line** (`DefaultAntiforgery`, "deserializing the token"): the built-in
     browser still held a `localhost` antiforgery cookie from an earlier run's key ring. The Web
     logs this once and issues a new cookie. An InPrivate window, as the README asks for, has no
     old cookie.
  2. **The refused grey photo** (`ExceptionBehavior`, "Unhandled exception"); "failed enrollment
     validation" is once in the log, in the exception text under it.
- **Web log, other phrases:** "password changed" 2; "acknowledg" 2 (INF lines).
- **Worker WRN 1:** "No enabled cameras in the registry" (`CameraWorker`), expected without a
  camera. "Camera seeding is off" 1 and "Connected to EventHub" 1.
- **The test address `192.0.2.` is in no log line** of either program.

## 6. KUST folders, before and after

Metadata only: file count, total bytes and newest write time from the directory listing. No file
was opened.
- **Before:** taken at 10:46:42 UTC, after the kit build, in the brief's order (build, then
  metadata).
- **After:** taken at 11:00:04 UTC, after the rehearsal's clean-up.

| Folder | Before | After |
|---|---|---|
| `D:\CampusGuardData` | 33,168 files, 7,882,127,158 bytes, newest 2026-12-08T11:40:40Z | **unchanged** |
| `D:\CampusGuardRuntime` | 634 files, 979,912,129 bytes, newest 2026-12-08T14:02:32Z | **unchanged** |

- This session's shell is not elevated, so it may not list
  `D:\CampusGuardRuntime\secrets\admin-reset`. That folder was skipped in both counts, without
  being entered.
- The totals are the same as in TRIAL-1 to TRIAL-7.

## 7. Standing points

- **"Not sure" takes about a minute when the camera does not answer (new with P4b).** Test
  connection with "Not sure" failed after **60.2 s**, 0.2 s over the brief's 60 seconds: it tries
  two addresses and each try ends at the camera library's own limit of about 30 s (Dahua 31.2 s
  alone). **Find on network** with "Not sure" and an IP that does not answer took **92.2 s**
  (network search 32 s plus both tries). The form says what it is doing all along ("Testing...",
  "Trying the Dahua / CP Plus address...", "Trying the Hikvision address..."), so it does not look
  hung, and both ended with a plain message. A camera that answers was not measured here (no
  camera). At the mall: choose **Dahua** when the camera is a Dahua, and check the IP before
  pressing Test. Shortening the tries is a code change, outside this batch.
- **README-TRIAL.md still describes the older forms.** Its sections 5 to 7 name "Register
  Camera", "Camera display name", "ONVIF username", "Camera IP or RTSP stream", "+ Add Person",
  "Display Name", "Save & Enroll" and "Add Face Photos". The kit's dashboard has the new forms
  (Brand, IP, Channel, Stream; "+ Add person" with photo slots first, Save). The kit's README is
  the commit's, byte for byte, so this report does not change it. The owner knows the new forms;
  a README update is a docs change, outside this batch.
- **Find on an empty field says "Type the camera's address instead."** In the brand view the
  Address field appears only after "Type the full address instead". Wording only; observation.
- **The first fallback has no P4b.** `-kit-74896c0` asks a network camera for its full address
  (no Brand, IP, Channel or Stream), its "Enrolment check" alert shows the duplicate-face steps
  for a photo with no face, and Live says "All clear" while a camera is not answering. The second
  fallback, `-kit-77ce8d3`, also lacks P4 (see the TRIAL-7 report). Use a fallback only if the new
  kit cannot be installed.
- **Log lines that look like faults but are not:** each failed stream test adds one WRN (5.8),
  each refused enrolment photo one ERR with a stack trace, and a browser with an old `localhost`
  cookie one antiforgery ERR. All unchanged in kind since TRIAL-4, except the stream-test WRN.
- **The console error** is the known signed-out one (5.7). It is harmless to the user.
- **Not covered here, as in TRIAL-2 to TRIAL-7:**
  - no camera, no real enrolment and no recognition (no camera and no face image);
  - "Test connection" passing on a real camera, "Not sure" finding the brand, and saving a camera;
  - Live's line for a camera that is not answering or waiting (needs a camera);
  - the camera template dialog ("Add face as template" needs a camera sighting);
  - the "Face found" path, "Photo saved · getting ready" and the Photos tab with real tiles.

  The owner's own steps cover the first three (below).
- **`D:\CGTmp\trial-test`** was there before this session and was not touched (section 0). Step 1
  below removes the install in it before the new one.
- **Background tasks:** none left. The suite, the kit build, both elevated scripts and the helper
  all ended. No CampusGuard process is running.
- **Sign-in helper:** it lived only in the session scratch folder and listened only on
  127.0.0.1:5266. Its report held statuses, sizes, titles, counts and yes/no answers (an empty
  trial: no names, no secrets). It was never committed. I delete it with the scratch folder after
  this commit.
- **Scratch folder:** it holds the helper and `grey.jpg`, the kit-check, byte-scan and metadata
  scripts and their outputs, the two elevated scripts and their transcripts, the page report and
  the suite log and TRX. I delete it after this commit.
- **Built-in browser:** its profile may still hold cookies and cached pages for `localhost:5210`.
  They are worthless: the key ring that signed the cookies is deleted, and the cached pages show
  an empty trial with no names.
- **Git:** `ops/trial-8` = `ecebbbf` (the kit commit) + this report. Ready to push after the
  owner's gitleaks scan.

## 8. The owner's next steps

0. Scan and move `master`: `gitleaks git -v --log-opts="master..ops/trial-8"`, then
   `git fetch . ops/trial-8:master`, then `git push origin master ui/ui-pages ops/trial-8`.
1. Remove the current install: `cd D:\CGTmp\trial-test`, then `.\Stop-Trial.ps1`, then `cd D:\`,
   then `& 'D:\CGTmp\trial-test\Remove-Trial.ps1'`.
2. Install from the new kit with `-TrialRoot 'D:\CGTmp\trial-test' -SiteName "NextGenZ Test"`
   (`cd D:\CGTmp\CampusGuardTrial-kit`, then `.\Install-Trial.ps1 ...`), then start it. At the
   mall the owner types the mall's real name himself.
3. Add the real camera with Brand **Dahua**, the camera's IP, Channel **1**, Stream **Main**, and
   the account. "Test connection" must pass before saving.
4. Enrol again (the removal deletes the people): "+ Add person" with 2 to 3 front-facing photos
   of a consenting team member. Then walk past the camera.
