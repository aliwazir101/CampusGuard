# TRIAL-4 report: the trial kit with the new UI (P0 + P1) and REC-2 (2026-12-11)

Branch `ops/trial-4`, from `ui/ui-pages` `5195142`. Two commits: the kit commit `bddc75e` (the
REC-2 cherry-pick) and this report. Nothing pushed, nothing merged. The owner scans with gitleaks,
moves `master` and pushes.

## 0. Start conditions

All four were met at the start.
- **REC-2:** finished. The owner had confirmed its hand check, its scratch apps were stopped, its
  scratch folder was deleted, and the checkout was back on `ui/ui-pages` at `5195142`.
- **Other sessions:** the REC-2 session and the P0 session still existed in the app. Both were
  idle; neither was working in this checkout.
- **Tree:** clean.
- **Programs and port:** no CampusGuard program was running, and nothing listened on 5210.

`master` was already `5195142` (the owner had fast-forwarded it).

One thing was different from TRIAL-2 and TRIAL-3: this session's shell was **not** running as
administrator. Install, Start and Remove refuse without it. On the owner's choice, the elevated
steps ran in two short scripts started with the Windows "Run as administrator" prompt, and the
owner clicked Yes on each (section 5).

## 1. The kit commit

- I created `ops/trial-4` from `ui/ui-pages` (`5195142`) and ran `git cherry-pick 0d160d2`. It
  applied without a conflict.
- **Kit commit:** `bddc75e0d4def74ad66ab55f43016afda15d17f6`, "rec(REC-2): enrolment photos with
  a large face". The author and the message are REC-2's own.
- **Checked:**
  - the same patch-id as `0d160d2` (`bc924b94...`);
  - the 6 files it changes have the same blobs as in `0d160d2`;
  - none of the 6 files was changed by the 10 commits `13529ea..5195142` (P0 and P1).
- Files: `EnrollPersonWithPhotos.cs`, `EnrollmentScreener.cs`, `EnrollmentScreeningService.cs`,
  `EnrollmentScreeningTests.cs`, `Rec2LargeFaceEnrollmentTests.cs`, `Persons.razor`.

## 2. Full suite

`dotnet test CampusGuard.Tests --blame-hang-timeout 10m` at `bddc75e`:

**Passed 2,861, failed 0, skipped 2, total 2,863 (2 m 24 s).**

- The 2 skipped are the opt-in perf harness (`FramePathPerfTests`), as always.
- The build inside the run printed no warning.
- Nothing else ran while the suite ran (file reads only).

## 3. The kit

`D:\CGTmp\CampusGuardTrial-kit`, built by `deploy\trial\Build-TrialKit.ps1 -Ref bddc75e0d4de...`:

| | |
|---|---|
| Commit | `bddc75e0d4def74ad66ab55f43016afda15d17f6` (`ops/trial-4`) |
| Release | `20261211-1541-bddc75e`, self-contained |
| Files | 882 |
| Size | 683,551,898 bytes (651.9 MB) |
| Build time | 148 s |
| Capabilities | `credential-protection, retention-dry-run, service-host, admin-reset, health-alerts, https-lan, path-guard, camera-seed-switch` (unchanged) |

I ran the builder plainly, without `*>&1`.

Checked afterwards:
- **KIT.json** (3,874 bytes):
  - product `CampusGuardTrialKit`, the commit above, the release above, `selfContained` true;
  - 15 listed files. For every one, the size and SHA-256 match KIT.json.
- **RELEASE.json** names the same commit.
- **Scripts match the commit.** 14 files are byte-identical to their blobs in `bddc75e`
  (`git hash-object` against `git rev-parse bddc75e:<path>`):
  - the 6 trial scripts and `README-TRIAL.md`;
  - the 7 deploy scripts they reuse.

  `deploy\` did not change between `b9196ca` and `bddc75e`, so these are also the fallback kit's
  scripts, byte for byte.
- **Release verification:** `Test-CgTrialKit` reports OK with 0 problems.
- **Content:** the builder's own check passed. My own name scan was wider than the builder's. It
  also matched "secret", "credential", `.png`, `.ico`, `.cer`, `.crt`, `.onnx`, `.txt`, `.log`,
  `.csv` and `.json`. It found no database, key, key ring, hub key, certificate, password or
  sign-in file, no picture of a person and no video.
  - The only images are the dashboard's own `wwwroot\favicon.png` (1,148 bytes) and
    `wwwroot\images\entry-exit-campus-map.png` (160,223 bytes), the same as before. I did not
    open them.
  - The other names that matched are not data:
    - `deploy\New-HubKey.ps1` is a script;
    - `Microsoft.Extensions.Configuration.UserSecrets.dll` (Web and Worker) is a .NET library;
    - the ONNX models and their dictionary and README text files in `Web\AI` and `Worker\AI`;
    - the font licence texts;
    - the release's own `.json` files (appsettings, deps, runtimeconfig, static-asset endpoints).

    All of these are in every release.
- **Compared with the fallback kit `b9196ca`** (paths inside the release):
  - **Added: 3 files.** `Web\wwwroot\Components\UI\MoreMenu.razor.js` and its `.br` and `.gz`.
    They come from P1's shared "more" menu.
  - **Removed:** none.
  - **Changed: 33 files.** KIT.json and RELEASE.json. The CampusGuard `.dll`, `.pdb` and `.exe`
    files of the Web and the Worker. The static-asset endpoint list. `CampusGuard.Web.styles.css`,
    `ReconnectModal.razor.js`, `campusguard-security-template-v1.css` and
    `campusguard-ui1-shell.css`, each with its `.br` and `.gz`.
    - The biggest change in size is `CampusGuard.Core.dll`: 1,123,328 to 1,202,688 bytes.
    - `CampusGuard.Web.dll` went from 2,469,376 to 2,420,736 bytes.
    - The Worker's own `CampusGuard.VisionWorker.dll` keeps its size; it differs only by the
      build's commit stamp.
  - The kit is 226,706 bytes larger.
- **KUST byte scan** of all 882 files (any case; ASCII and UTF-16 at both byte alignments) found
  5 files. They are the same 5, with the same counts, as in TRIAL-2 and TRIAL-3:
  - `CampusGuard.Trial.ps1` (18), `Install-Trial.ps1` (3), `README-TRIAL.md` (1),
    `Remove-Trial.ps1` (1): the operator-facing text and refusals listed in the TRIAL-1b report;
  - `Web\CampusGuard.Web.dll` (2): the default "KUST Security Operations". It shows only when
    `Dashboard:SiteName` is missing, and the trial always writes it.

## 4. The old kits

All three are kept. None was deleted.

| Folder | KIT.json | Files | Bytes | `Test-CgTrialKit` |
|---|---|---|---|---|
| `D:\CGTmp\CampusGuardTrial-kit-b9196ca` (**fallback**) | `b9196ca...`, `20261211-0709-b9196ca` | 879 | 683,325,192 | OK, 0 problems |
| `D:\CGTmp\CampusGuardTrial-kit-1915f54` | (TRIAL-2) | 879 | 683,340,092 | OK, 0 problems |
| `D:\CGTmp\CampusGuardTrial-kit-2bd6855` | (TRIAL-1b) | 883 | 683,362,189 | OK, 0 problems |

- I renamed `D:\CGTmp\CampusGuardTrial-kit` (TRIAL-3's kit, `b9196ca`) to `-kit-b9196ca` before
  the build. Its count and size are the same before and after the rename.
- `-1915f54` and `-2bd6855` were left as they were.
- `D:\CGTmp\trial-test`, the owner's rehearsal install, was not opened, listed, started,
  stopped, removed or copied. Its name appeared only in listings of `D:\CGTmp` itself.

## 5. Rehearsal on this PC

The rehearsal used no camera and no face image. It made no firewall, service, scheduled-task or
power-setting change. The KUST pilot was not running.
- Root: `D:\CGTmp\trial-dryrun\CampusGuardTrial`, port 5210, `-SiteName "Test Mall"`.
- Sleep was answered No in advance with `-TurnOffSleep No`, the same answer as N. The elevated
  window could not be answered by hand.
- **Elevation:** two scripts in the session scratch folder, each started with the "Run as
  administrator" prompt. The owner clicked Yes. Each script wrote a transcript, which I read
  afterwards.
  1. Install (from the new kit), then Start and Check (from the installed folder).
  2. Stop, the log counts (counts only), then Remove with `-ReceiptFolder D:\CGTmp\trial-dryrun`
     and `-TypedConfirmation DELETE`.

  Everything between the two scripts ran from this session without elevation: the browser, the
  helper and the HTTP checks.

| Step | Result |
|---|---|
| Install | All 9 checks OK in 75 s: Windows 10 Pro build 19045, 64-bit; administrator; 4 cores, 11.8 GB (3 recognition threads); port 5210 free; site name "Test Mall"; new trial folder; kit release `20261211-1541-bddc75e` (commit `bddc75e`) with every file verified; Media Foundation, OpenCV and SQLite load; no CampusGuard program. Then 8 steps: "Power settings left as they are."; the dashboard started once and stopped gracefully (866 release files verified against RELEASE.json). |
| Start-Trial | "CampusGuard is running." in 15 s. |
| Check-Trial | Dashboard answering; both programs running; heartbeat 10 s (OK); cameras online 0 of 0 enabled; 0 people registered, 0 with face photos; today 0 recognised, 0 unknown; disk D: 827.2 GB free. Two attention lines: "No camera is enabled yet", expected; and "Less than 1 GB of memory is free" (0.7 GB of 11.8 GB, CPU 67 %). This PC was busy: the session app, the browser and two other idle sessions. This is not a kit fault. |
| Sign-in | A Node helper in the session scratch folder, listening on 127.0.0.1:5266 only (5.1). |
| Pages | Every page answered without an error page, with sidebar "Test Mall" and no "KUST" or "Kohat" (5.2). |
| Cameras | One-screen form, Cancel, empty state and pill as asked (5.3). |
| REC-2 message | Shown word for word for a plain grey JPG (5.4). |
| Tables | « ‹ › » ↑ ↓ ↕ on Users, Audit log and Daily reports; no `Â` or `â€` (5.5). |
| Daily reports | None of the six words and no percentage (5.6). |
| Fonts | Outfit and JetBrains Mono, served from this PC only (5.7). |
| Logs (counts only) | Web: 1 ERR, the refused grey photo; Worker: 0 ERR (5.9). |
| Stop-Trial | Worker and Web "stopped gracefully" in 4 s. |
| Remove-Trial | Deleted 893 files, 652.4 MB (684,136,510 bytes). TRIAL-3 deleted 890; the 3 more are the MoreMenu files. Folder still exists: no. Programs running: none. Port 5210 free. Power not changed. |
| Receipt | `CampusGuard-trial-removal-20261211-160241.txt`: 987 bytes, 21 lines, all CRLF, pure ASCII. All 18 non-empty lines are word for word in the printed confirmation, which named the folder, 893 files, the size, "Video clips were not recorded in this trial", the three checks and the power line. Then deleted. |
| Afterwards | `D:\CGTmp\trial-dryrun` deleted; browser tab closed; helper stopped. No CampusGuard process; nothing listening on 5193, 5194, 5210, 5266, 5291 or 5300; no `%ProgramData%\CampusGuard`. |

Both transcripts show the line `PS>TerminatingError(Get-Process): ... Cannot find a process with
the process identifier <PID>`. It comes just before "stopped gracefully" for the Web, once in
Install's own start-and-stop and once in Stop. The stop script's wait loop handles that error
when the process has gone, and the transcript records it anyway. It is not a failure.

### 5.1 Sign-in

The helper printed only "listening", the lengths and its request paths. No password was printed,
stored in a file or typed into a tool call. It read the one-time file itself and kept the new
password in memory.

1. **Wrong password, signed out (browser).** The helper's form posted `admin` with a random
   wrong value. The page `/login?error=...` showed:
   - "Test Mall" under "CampusGuard AI";
   - **"The username or password is not right."**;
   - no "Console Gateway".

   The browser title is "Sign in - CampusGuard". Over HTTP, the helper saw the same thing:
   - a 302 to `/login?error=The username or password is not right.`;
   - the sentence once on the page;
   - "Invalid credentials" 0 times, "Console Gateway" 0 times.
2. **First sign-in with the one-time password.** The first try failed. The helper sent the whole
   one-time file (291 characters: a heading, the time, the user name and the password line)
   instead of the password itself. The product refused it correctly. I changed the helper to
   send only the value on the "Password: " line, and the second try landed on
   `/change-password`. The sidebar already read "Test Mall".
3. **Forced password change.** The page fetched the two values from the helper and filled the
   form itself. Only the lengths (20, 24, 24) came back. It then signed out to `/login` with
   "Password changed. Sign in with your new password.".
4. **Second sign-in** in the browser with the new password, through the helper's second form. It
   landed on Overview.
5. **The helper's own sign-in** over HTTP: `POST /login-endpoint` 302 to `/`. Before that, signed
   out:
   - `/` answered 302 to `/login?ReturnUrl=%2F`;
   - `/login` answered 200 with "Test Mall" and no "KUST" or "Console Gateway".

`admin` therefore had 3 failed sign-ins: the deliberate wrong password in the browser, the
helper's mistake in step 2, and the helper's HTTP wrong-password check. The lockout needs 5, and
the next success clears the count. The helper's request log:
- `/wrong`, `/values`, `/signin2`, `/grey.jpg` and `/check` once each;
- `/signin1` twice (step 2);
- `/quit` twice (once for each helper run).

### 5.2 Pages

- **HTTP:** the server-rendered page from the helper's signed-in session.
- **Browser:** the page in the built-in browser, signed in, about 3 s after load (4 s for Daily
  reports):
  - the heading was present and Blazor's error bar (`#blazor-error-ui`) stayed hidden;
  - `document.fonts` listed Outfit and JetBrains Mono as loaded;
  - every resource came from `localhost:5210`;
  - the page held no "KUST", "Kohat", `Â` or `â€`;
  - the page's own menu entry was marked current.

For every page in the table, over HTTP:
- the page holds "Test Mall";
- it holds no "KUST", "Kohat", `Â` or `â€`;
- it holds none of the error page's sentences, except `/Error` itself.

| Page | Address | HTTP | Browser |
|---|---|---|---|
| Sign-in (signed out) | `/login` | 200 | OK; seen 3 times (5.1) |
| Overview | `/` | 200 | OK |
| Live | `/live` | 200 | OK |
| All activity, tab "Latest records" | `/activity` | 200 | OK; "All activity" and "Latest records" current |
| All activity, tab "Entry and exit" | `/entry-exit` | 200 | OK; "Entry and exit" current (heading "Live Access Operations") |
| All activity, tab "Camera sightings" (Camera Matches) | `/camera-matches` | 200 | OK; "Camera sightings" current (heading "Camera Observation Review") |
| Alerts | `/alerts` | 200 | OK; "Alerts" and "Open alerts" current |
| Unknown faces | `/unknowns` | 200 | OK |
| Incidents | `/incidents` | 200 | OK (heading "Incident Management") |
| People | `/persons` | 200 | OK; "People & vehicles" and "People" current; 5.4 |
| Cameras & devices | `/cameras` | 200 | OK; 5.3 |
| Daily reports | `/reports` | 200 | OK; 5.5 and 5.6 |
| Users | `/users` | 200 | OK; 5.5 |
| Audit log | `/audit` | 200 | OK; 5.5 |
| Change password | `/change-password` | 200 | OK; its 3 fields present |
| Sign-in (signed in) | `/login` | 200 | not opened |
| Not found (unknown address) | `/trial-4-no-such-page` | 404 | not opened |
| Not found page | `/not-found` | 200 | not opened |
| Error page | `/Error` | 200 | not opened (it is the error page itself) |
| No access page | `/no-access` | 200 | not opened |

The menu now has the P1 groups: Daily work (Overview, Live, All activity, Alerts, Visitors),
Records (People & vehicles, Reports) and Setup (Cameras & devices, Access rules, Users & roles,
System).

### 5.3 The new Cameras page

- **Empty state:** "No cameras yet", "Add a camera to start watching. You need its address and a
  view-only account." and the button "Add your first camera".
- **Top-bar pill:** "No cameras yet". It links to System Health with the line "Add a camera on
  Cameras & devices before relying on monitoring.".
- **"+ Add camera"** opened the dialog "Add camera", "One form. Test the connection, then save.",
  with:
  - **Name**;
  - **Connection** (Network camera / USB camera);
  - **Address**, with "Find on network";
  - **Account** ("Use a view-only account.");
  - **Password** ("Saved encrypted. Never shown again.");
  - **Watches for** (Faces / Number plates / Both);
  - **Building**;
  - **Floor or zone**;
  - **Test connection** ("Takes a few seconds. Saving needs a passed test when the address
    changes.");
  - **More settings**, closed, with the note "Group · department · role · direction · restricted
    area";
  - Cancel and "Save camera".
- I typed nothing into the form. **Cancel** closed the dialog. The empty state and the pill
  stayed, and after a reload the page still showed the empty state, with 0 rows.

### 5.4 REC-2 message on People

- **The image:** `grey.jpg`, a plain 640 x 480 grey (128, 128, 128) JPEG of 5,425 bytes. I made
  it with `System.Drawing` in the session scratch folder. The helper served it, and the page
  attached it to the upload field itself (`DataTransfer`), because the browser tool cannot use a
  file dialog. No real face image was used.
- **The person:** Add Person, name "Trial4 Grey Test", ID "TEST-0004", Student, Normal. The
  dialog listed "grey.jpg, 5 KB".
- **"Save & Enroll"** showed: "Enrollment photo validation: photo 'grey.jpg' failed enrollment
  validation: **No clear face found. Use a front-facing photo taken from about 1 to 1.5 m, with
  the whole head in the picture.**" The sentence the brief asks for is there word for word.
- Then Cancel. After a reload, Total People was 0, and the test name and ID were nowhere on the
  page.

### 5.5 Tables

| | Users | Audit log | Daily reports |
|---|---|---|---|
| Pager (HTTP and browser) | « ‹ › » | « ‹ › » | « ‹ › » |
| ↕ on the sortable columns | 5 | 5 | 6 |
| First click on the first sortable column | ↑ (USERNAME) | ↑ (TIME) | ↑ (TIME) |
| Second click | ↓ | ↓ | ↓ |
| Range | "1–1 of 1" | "1–10 of 12" (HTTP), "1–10 of 13" (browser) | "0 records" |
| `Â` / `â€` in the page source, HTTP and browser, before and after sorting | 0 / 0 | 0 / 0 | 0 / 0 |

- **Daily reports shows "0 records", not "1–N of M".** `EnterpriseGrid` writes "1–N of M" only
  when the table has rows (`EnterpriseGrid.razor`, the `eg-range` block). A trial without a
  camera has no records, and I created none.
- **Audit log** got one more row between the HTTP read and the browser read. The refused
  enrolment in 5.4 is audited.

### 5.6 Daily reports

| Check | HTTP | Browser |
|---|---|---|
| "SECURE" | 0 | 0 |
| "RISK INDEX" | 0 | 0 |
| "Resolved" | 0 | 0 |
| "Minutes" | 0 | 0 |
| "Cleared" | 0 | 0 |
| "Approved" | 0 | 0 |
| Any percentage (a number followed by `%`) | none | none |
| Chart, canvas or SVG text in the page body | - | none |

- The word counts ignore case and cover the whole page, sidebar and top bar included.
- The HTTP percentage search left out style blocks and `style` attributes (CSS widths are not
  figures).
- In the browser, "Daily reports" is the current menu entry.

### 5.7 Other checks

- **Sidebar:** "Test Mall" on every page, signed in and signed out.
- **No "KUST" or "Kohat":** not on any page (HTTP and browser), and not in any of the 12
  stylesheets and scripts. All 12 answered 200:
  - Bootstrap, `app.css`, the scoped `CampusGuard.Web.styles.css`;
  - `campusguard-dashboard-v3.css`, `campusguard-security-template-v1.css`,
    `campusguard-u22-1-theme-fidelity.css`, `campusguard-u23-camera-observations.css`,
    `campusguard-ui1-shell.css`;
  - `favicon.png`;
  - `ReconnectModal.razor.js`, `blazor.web.js` and `operator-dialogs.js`.
- **Fonts, served locally:**
  - The `@font-face` rules in `campusguard-ui1-shell.css` point at
    `/fonts/outfit-latin-wght-normal.woff2` and `/fonts/jetbrains-mono-latin-wght-normal.woff2`.
    Both answered 200 with `font/woff2` (32,292 and 40,404 bytes).
  - The "Inter" and "Space Grotesk" faces of the older sheets point at the same Outfit file. On
    People, Audit log and Daily reports, `document.fonts` also lists "Inter": it is that Outfit
    file, as in TRIAL-2 and TRIAL-3.
  - No page asks for a resource from another host: no `fonts.googleapis` or `fonts.gstatic`, and
    no remote `@import`. The only outside addresses in the 12 files are text, not requests:
    - Bootstrap's licence comment and SVG namespace;
    - `blazor.web.js`'s namespace and help links.
  - In the browser, every page's resource list held `localhost:5210` only.

### 5.8 The console error, now explained

During the whole rehearsal the console showed 3 errors and nothing else. All 3 read `Uncaught (in
promise) SyntaxError: Unexpected token '<', "<!DOCTYPE "... is not valid JSON`. Each came with a
load of the **signed-out sign-in page**:
- the wrong password;
- the failed first try;
- the sign-out after the password change.

- **Cause:** while signed out, `blazor.web.js` asks for `/_blazor/initializers`. Because the
  components require a signed-in user, that request answers 302 to
  `/login?ReturnUrl=%2F_blazor%2Finitializers` (checked with curl), so the script gets the
  sign-in page's HTML where it expects JSON.
- **Correction:** TRIAL-3 guessed that the error came from the password change. It comes from
  any signed-out load of the sign-in page.
- **Effect:** the user sees nothing. The sign-in form is a plain post, and it worked every time.
- Not changed in this batch.

### 5.9 Logs (counts only)

I counted the levels after Stop and before Remove, inside the elevated script. No log line was
printed.

| Log | Lines | INF | WRN | ERR | FTL | Lines without a level |
|---|---|---|---|---|---|---|
| `web-20261211.log` | 617 | 607 | 4 | 1 | 0 | 5 |
| `worker-20261211.log` | 57 | 56 | 1 | 0 | 0 | 0 |

The script also checked a few fixed phrases (yes or no only):
- **Web log:** "No dashboard accounts existed" yes; "failed enrollment validation" yes;
  "password changed" yes.
- **Worker log:** "No enabled cameras in the registry", "Camera seeding is off" and "Connected to
  EventHub" yes.

What the warning and error lines are. Remove deleted the logs, so this comes from the counts,
those yes/no checks and the code:
- **Web WRN 4:**
  - 1 is "No dashboard accounts existed: created administrator";
  - 3 are "Login failed for admin: wrong password.", one for each failure in 5.1.
- **Web ERR 1: the refused grey photo.** The pipeline's `ExceptionBehavior`
  (`Core/Application/Common/Behaviors/Behaviors.cs`) logs every exception a handler throws at
  Error level, with the exception. The enrolment refusal is thrown that way. The Web log holds
  its text ("failed enrollment validation"), and no other step of this rehearsal reaches an
  Error log. The 5 lines without a level fit the exception's text and stack. So at the mall,
  every refused photo adds one ERR with a stack trace to the Web log, though nothing is broken.
- **Worker WRN 1:** "No enabled cameras in the registry", expected without a camera.

## 6. KUST folders, before and after

Metadata only: file count, total bytes and newest write time from the directory listing. No
file was opened.
- **Before:** taken at 10:41:27 UTC. That was after the suite and the old kit's rename, and
  before the build, so the comparison covers the build too. The brief puts it after the build;
  taking it earlier covers more.
- **After:** taken at 11:03:27 UTC, after the rehearsal's clean-up.

| Folder | Before | After |
|---|---|---|
| `D:\CampusGuardData` | 33,168 files, 7,882,127,158 bytes, newest 2026-12-08T11:40:40Z | **unchanged** |
| `D:\CampusGuardRuntime` | 634 files, 979,912,129 bytes, newest 2026-12-08T14:02:32Z | **unchanged** |

- This session's shell is not elevated, so it may not list
  `D:\CampusGuardRuntime\secrets\admin-reset`. That folder was skipped in both counts, without
  being entered.
- The totals are the same as in TRIAL-1 to TRIAL-3, whose elevated counts included it.

## 7. Standing points

- **The fallback kit does not have REC-2.** `-kit-b9196ca` has neither P1 nor the rest of P0
  (garbled pager marks, the old sign-in words), and it does not have REC-2 either. An install
  from it brings back the gap REC-2 closes: a photo that screening accepts only through a
  rotated or resized copy is saved as uploaded, the Worker finds no face in it, and while that
  person has no template, nobody is named. Use it only if the new kit cannot be installed.
- **A refused photo writes an ERR.** Each refused enrolment photo adds one ERR line with a stack
  trace to the Web log (5.9). It is harmless, but someone reading the log at the mall may take
  it for a fault.
- **The console error** has a known cause now (5.8). It is harmless to the user.
- **The signed-out sign-in page shows the top bar**, including the monitoring pill ("No cameras
  yet"), as the browser showed in 5.1. That means anyone at the sign-in screen can see whether
  cameras are online. This is an observation only; nothing was changed.
- **Daily reports' range** reads "0 records" until there are records (5.5).
- **Elevation:** at the mall the README's single administrator window is unchanged. Only this
  session's shell lacked it.
- **Not covered here, as in TRIAL-2 and TRIAL-3:**
  - no camera, no real enrolment and no recognition, because this rehearsal has no camera;
  - "Test connection" on a real camera.

  The owner's own steps cover them (below).
- **Background tasks:** none left. The suite, the kit build, both elevated scripts and the
  helper all ended. No CampusGuard process is running.
- **Sign-in helper:**
  - It lived only in the session scratch folder and listened only on 127.0.0.1:5266.
  - Its page report held statuses, sizes, titles, counts and yes/no answers (an empty trial: no
    names, no secrets).
  - It was never committed. I delete it with the scratch folder after this commit.
- **Scratch folder:** it holds the helper and `grey.jpg`, the metadata, kit-check and KUST-scan
  scripts, the two elevated scripts and their transcripts, and the suite log. I delete it after
  this commit.
- **Built-in browser:** its profile may still hold a cookie and cached pages for
  `localhost:5210`. They are worthless: the key ring that signed the cookie is deleted, and the
  cached pages show an empty trial with no names.
- **Git:** `ops/trial-4` = `bddc75e` (the kit commit) + this report, on top of `5195142`. Ready
  to push after the owner's gitleaks scan.

## 8. The owner's next steps

0. Scan and move `master`: `gitleaks git -v --log-opts="master..ops/trial-4"`, then
   `git fetch . ops/trial-4:master`, then
   `git push origin master ui/ui-pages rec/rec-2-large-face ops/trial-4`.
1. Remove the old rehearsal: `cd D:\CGTmp\trial-test`, then `.\Stop-Trial.ps1`, then `cd D:\`,
   then `& 'D:\CGTmp\trial-test\Remove-Trial.ps1'`.
2. Install from the new kit with `-TrialRoot 'D:\CGTmp\trial-test' -SiteName "NextGenZ Test"`,
   then start it.
3. Add the real camera with the new form. "Test connection" must pass before saving.
4. Enrol, then walk.
