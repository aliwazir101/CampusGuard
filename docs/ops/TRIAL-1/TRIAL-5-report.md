# TRIAL-5 report: the trial kit with the new People page (P2) (2026-12-11)

Branch `ops/trial-5`, from `ui/ui-pages` `333dcf4`. One commit on top: this report. Nothing pushed,
nothing merged. The owner scans with gitleaks, moves `master` and pushes.

## 0. Start conditions

All three were met at the start.
- **Other sessions:** the TRIAL-4 session and the People UI session still existed in the app. Both
  were idle; neither was working in this checkout.
- **Tree:** clean, on `ui/ui-pages` at `333dcf4`.
- **Programs and port:** no CampusGuard program was running, and nothing listened on 5210.

`master` was `2a1eb2e` (TRIAL-4's report), an ancestor of `ops/trial-5`.

As in TRIAL-4, this session's shell was **not** running as administrator. The elevated steps ran
in two short scripts started with the Windows "Run as administrator" prompt (section 5). The first
prompt came back cancelled and nothing ran. On the owner's word I showed it again, and the owner
clicked Yes, then Yes on the second script's prompt.

## 1. The kit commit

- **Kit commit:** `333dcf4c3bcfa3c26bd76c9a9608d6df6da65814`, "docs(P2): UI-PLAN 5.4 done, owner's
  notes, Handoff line, UI-6 report". No cherry-pick: `ops/trial-5` was created at it.
- Since the TRIAL-4 kit (`bddc75e`) it adds the TRIAL-4 report (`2a1eb2e`) and P2:
  - `d5b1c71`, the People paging query (three databases);
  - `fe5f83c`, the People list and panel;
  - `333dcf4`, docs only.
- `deploy\` did not change between `bddc75e` and `333dcf4`.

## 2. Quick tests

`dotnet test CampusGuard.Tests --blame-hang-timeout 10m` at `333dcf4`, filtered to the classes
whose names start with `UiPlanP2`, `UiP1`, `UiPlanP0`, `Rec2`, `EnrollmentScreening`,
`Ui2Components`, `UiTLook` and `Ui4`:

**Passed 379, failed 0, skipped 0, total 379 (4 s).**

- The filter used `FullyQualifiedName~CampusGuard.Tests.<prefix>`. It covered 15 test classes:
  `UiPlanP2PeoplePageTests`, `UiPlanP2PeopleQueryTests`, `UiP1CamerasPageTests`,
  `UiP1StatusPillTests`, `UiPlanP0QuickFixesTests`, `UiPlanP0ReportsTests`,
  `Rec2LargeFaceEnrollmentTests`, `EnrollmentScreeningTests`, `Ui2ComponentsTests`, `UiTLookTests`,
  `Ui4BoardTests`, `Ui4LivePageTests`, `Ui4OverviewPageTests`, `Ui4SmallFixesTests` and
  `Ui4bPolishTests`. `Ui4PageHost` is a test helper, not a test class.
- The build inside the run printed no warning.
- The full suite was not run, as the brief says. P2's full suite ran at `fe5f83c`: 2,887 passed,
  0 failed.

## 3. The kit

`D:\CGTmp\CampusGuardTrial-kit`, built by `deploy\trial\Build-TrialKit.ps1 -Ref 333dcf4c3bcf...`:

| | |
|---|---|
| Commit | `333dcf4c3bcfa3c26bd76c9a9608d6df6da65814` (`ops/trial-5`) |
| Release | `20261211-1821-333dcf4`, self-contained |
| Files | 882 |
| Size | 683,723,314 bytes (652.0 MB) |
| Build time | about 186 s (kit folder created 13:21:56 UTC, KIT.json written 13:25:02 UTC) |
| Capabilities | `credential-protection, retention-dry-run, service-host, admin-reset, health-alerts, https-lan, path-guard, camera-seed-switch` (unchanged) |

I ran the builder plainly, without `*>&1`.

Checked afterwards:
- **KIT.json** (3,874 bytes):
  - product `CampusGuardTrialKit`, the commit above, the release above, `selfContained` true;
  - 15 listed files. For every one, the size and SHA-256 match KIT.json.
- **RELEASE.json** names the same commit.
- **Scripts match the commit.** 14 files are byte-identical to their blobs in `333dcf4`
  (`git hash-object` against `git rev-parse 333dcf4:<path>`):
  - the 6 trial scripts and `README-TRIAL.md`;
  - the 7 deploy scripts they reuse.

  All 14 blobs are the same in `bddc75e`, so these are also the fallback kit's scripts, byte for
  byte.
- **Release verification:** `Test-CgTrialKit` reports OK with 0 problems.
- **Content:** the builder's own check passed, and my own name scan found no database, key, key
  ring, hub key, certificate, password or sign-in file, no picture of a person and no video. My
  scan was wider than the builder's: it also matched "secret", "credential", "key", `.png`, `.ico`,
  `.cer`, `.crt`, `.onnx`, `.txt`, `.log`, `.csv`, `.xml`, `.zip` and `.json`, plus `.svg`, `.mov`
  and `.heic` as forbidden types.
  - The only images are the dashboard's own `wwwroot\favicon.png` (1,148 bytes) and
    `wwwroot\images\entry-exit-campus-map.png` (160,223 bytes), the same as before. I did not
    open them.
  - The other 40 names that matched are not data, and all are in every release:
    - `deploy\New-HubKey.ps1` and `deploy\New-KeyRing.ps1` are scripts;
    - `Microsoft.Extensions.Configuration.UserSecrets.dll` (Web and Worker),
      `Microsoft.Extensions.Configuration.KeyPerFile.dll` and
      `Microsoft.AspNetCore.Cryptography.KeyDerivation.dll` are .NET libraries;
    - the ONNX models and their dictionary and README text files in `Web\AI` and `Worker\AI`;
    - the font licence texts and the fonts' `SOURCES.txt`;
    - the release's own `.json` files (appsettings, deps, runtimeconfig, static-asset endpoints,
      KIT.json and RELEASE.json).
- **Compared with the fallback kit `bddc75e`** (paths inside the release):
  - **Added:** none. **Removed:** none. P2's `Pager` and People styles are compiled into
    `CampusGuard.Web.dll` and the scoped stylesheet bundle, so they bring no new file.
  - **Changed: 24 files.**
    - KIT.json and RELEASE.json.
    - Web and Worker, each: `CampusGuard.Core`, `CampusGuard.Infrastructure` and
      `CampusGuard.Shared` (`.dll` and `.pdb`).
    - Web: `CampusGuard.Web.dll`, `.exe`, `.pdb`, the static-asset endpoint list and
      `CampusGuard.Web.styles.css` with its `.br` and `.gz`.
    - Worker: `CampusGuard.VisionWorker.dll`, `.exe` and `.pdb`.
  - Size changes:
    - `CampusGuard.Core.dll`: 1,202,688 to 1,239,552 bytes (the paging query);
    - `CampusGuard.Infrastructure.dll`: 997,888 to 1,019,904 bytes (the three databases);
    - `CampusGuard.Web.dll`: 2,420,736 to 2,431,488 bytes;
    - `CampusGuard.Web.styles.css`: 881,791 to 894,100 bytes.

    The Worker's own files and `CampusGuard.Shared` keep their sizes; they differ only by the
    build's commit stamp.
  - The kit is 171,416 bytes larger.
- **KUST byte scan** of all 882 files (any case; ASCII and UTF-16 at both byte alignments) found
  5 files. They are the same 5, with the same counts, as in TRIAL-2 to TRIAL-4:
  - `CampusGuard.Trial.ps1` (18), `Install-Trial.ps1` (3), `README-TRIAL.md` (1),
    `Remove-Trial.ps1` (1): the operator-facing text and refusals listed in the TRIAL-1b report;
  - `Web\CampusGuard.Web.dll` (2): the default "KUST Security Operations". It shows only when
    `Dashboard:SiteName` is missing, and the trial always writes it.

## 4. The old kits

All four are kept. None was deleted. All five kits verify (`Test-CgTrialKit` OK, 0 problems).

| Folder | Commit, release | Files | Bytes |
|---|---|---|---|
| `D:\CGTmp\CampusGuardTrial-kit` (**new**) | `333dcf4`, `20261211-1821-333dcf4` | 882 | 683,723,314 |
| `D:\CGTmp\CampusGuardTrial-kit-bddc75e` (**first fallback**, TRIAL-4) | `bddc75e`, `20261211-1541-bddc75e` | 882 | 683,551,898 |
| `D:\CGTmp\CampusGuardTrial-kit-b9196ca` (**second fallback**, TRIAL-3) | `b9196ca`, `20261211-0709-b9196ca` | 879 | 683,325,192 |
| `D:\CGTmp\CampusGuardTrial-kit-1915f54` (TRIAL-2) | `1915f54`, `20261210-1853-1915f54` | 879 | 683,340,092 |
| `D:\CGTmp\CampusGuardTrial-kit-2bd6855` (TRIAL-1b) | `2bd6855`, `20261210-1320-2bd6855` | 883 | 683,362,189 |

- I renamed `D:\CGTmp\CampusGuardTrial-kit` (TRIAL-4's kit, `bddc75e`) to `-kit-bddc75e` before
  the build. Its count and size are the same before and after the rename.
- `-b9196ca`, `-1915f54` and `-2bd6855` were left as they were.
- `D:\CGTmp\trial-test`, the owner's rehearsal install, was not opened, listed, started, stopped,
  removed or copied. Its name appeared only in listings of `D:\CGTmp` itself.

## 5. Rehearsal on this PC

The rehearsal used no camera and no face image. It made no firewall, service, scheduled-task or
power-setting change. The KUST pilot was not running.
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
| Install | All 9 checks OK in 70 s: Windows 10 Pro build 19045, 64-bit; administrator; 4 cores, 11.8 GB (3 recognition threads); port 5210 free; site name "Test Mall"; new trial folder; kit release `20261211-1821-333dcf4` (commit `333dcf4`) with every file verified; Media Foundation, OpenCV and SQLite load; no CampusGuard program. Then 8 steps: "Power settings left as they are."; the dashboard started once and stopped gracefully (866 release files verified against RELEASE.json). |
| Start-Trial | "CampusGuard is running." in 14 s. |
| Check-Trial | Dashboard answering; both programs running; heartbeat 10 s (OK); cameras online 0 of 0 enabled; 0 people registered, 0 with face photos; today 0 recognised, 0 unknown; CPU 1 %; 1.7 GB of 11.8 GB memory free; disk D: 826.7 GB free. One attention line: "No camera is enabled yet", expected. TRIAL-4's low-memory line did not appear this time. |
| Sign-in | A Node helper in the session scratch folder, listening on 127.0.0.1:5266 only (5.1). |
| Pages | Every page answered without an error page, with sidebar "Test Mall" and no "KUST" or "Kohat" (5.2). |
| Cameras | One-screen form, Cancel, empty state and pill as asked (5.3). |
| People | Empty state, "+ Add person", both screens and "Back to people", all three deep links (5.4). |
| REC-2 message | Shown word for word for a plain grey JPG (5.5). |
| Tables | « ‹ › » ↑ ↓ ↕ on Users, Audit log and Daily reports; no `Â` or `â€` (5.6). |
| Daily reports | None of the six words and no percentage (5.7). |
| Fonts | Outfit and JetBrains Mono, served from this PC only (5.8). |
| Logs (counts only) | Web: 2 ERR; Worker: 0 ERR. Both explained in 5.10. |
| Stop-Trial | Worker and Web "stopped gracefully" in 3 s. |
| Remove-Trial | Deleted 893 files, 652.6 MB (684,321,990 bytes), the same file count as TRIAL-4. Folder still exists: no. Programs running: none. Port 5210 free. Power not changed. |
| Receipt | `CampusGuard-trial-removal-20261211-184837.txt`: 987 bytes, 21 lines, all CRLF, pure ASCII. All 18 non-empty lines are word for word in the printed confirmation, which named the folder, 893 files, the size, "Video clips were not recorded in this trial", the three checks and the power line. Then deleted. |
| Afterwards | `D:\CGTmp\trial-dryrun` deleted; browser tab closed; helper stopped. No CampusGuard process; nothing listening on 5193, 5194, 5210, 5266, 5291 or 5300; no `%ProgramData%\CampusGuard`. |

Both transcripts show the line `PS>TerminatingError(Get-Process): ... Cannot find a process with
the process identifier <PID>` just before each "stopped gracefully". It is the stop script's wait
loop meeting a process that has already gone, as in TRIAL-4. It is not a failure.

### 5.1 Sign-in

The helper printed only "listening", the lengths and its request paths. No password was printed,
stored in a file or typed into a tool call. It read the one-time file itself and kept the new
password in memory.

1. **Signed-out sign-in page (browser):** "Test Mall" right under "CampusGuard AI", no "Console
   Gateway". The title is "Sign in - CampusGuard".
2. **Wrong password (browser).** The page filled `admin` and a random wrong value from the helper
   and posted the form. `/login?error=...` showed:
   - **"The username or password is not right."**;
   - "Test Mall" under "CampusGuard AI";
   - no "Console Gateway", no "Invalid credentials", no "KUST" or "Kohat".

   Over HTTP, the helper saw the same thing:
   - a 302 to `/login?error=The username or password is not right.`;
   - the sentence once on the page;
   - "Invalid credentials" 0 times, "Console Gateway" 0 times, "Test Mall" twice (sidebar and
     under the product name).
3. **First sign-in with the one-time password:** it landed on `/change-password` at the first try.
   The helper sent only the value on the "Password: " line (20 characters of a 293-character
   file). The sidebar already read "Test Mall".
4. **Forced password change.** The page fetched the three values from the helper and filled the
   form itself. Only the lengths (20, 24, 24) came back. It then signed out to `/login` with
   "Password changed. Sign in with your new password.".
5. **Second sign-in** in the browser with the new password: it landed on Overview.
6. **The helper's own sign-in** over HTTP: `POST /login-endpoint` 302 to `/`. Before that,
   signed out:
   - `/` answered 302 to `/login?ReturnUrl=%2F`;
   - `/login` answered 200 with "Test Mall", "CampusGuard AI" and no "KUST" or "Console Gateway".

`admin` therefore had 2 failed sign-ins: the deliberate wrong password in the browser and the
helper's HTTP wrong-password check. The lockout needs 5, and the next success clears the count.
The helper's request log: `/wrong`, `/signin1`, `/values`, `/signin2`, `/check`, `/grey.jpg` and
`/quit`, once each.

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
- it holds none of the error page's or the not-found page's sentences, except on `/Error`,
  `/not-found` and the unknown address.

Every page's HTML also carries the hidden Blazor error bar ("An unhandled error has occurred"),
which the layout always includes; it is not an error page, and in the browser it stayed hidden.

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
| People, "Compare a face" | `/persons?tab=compare` | 200 | OK; 5.4 |
| People, "Records to fix" | `/persons?tab=review` | 200 | OK; 5.4 |
| People, search | `/persons?q=x` | 200 | OK; 5.4 |
| Cameras & devices | `/cameras` | 200 | OK; "Cameras & devices" current; 5.3 |
| Daily reports | `/reports` | 200 | OK; "Daily reports" current; 5.6 and 5.7 |
| Users | `/users` | 200 | OK; "Users & roles" current; 5.6 |
| Audit log | `/audit` | 200 | OK; "Audit log" current; 5.6 |
| Change password | `/change-password` | 200 | OK; its 3 fields present (heading "Update Credentials") |
| Sign-in (signed in) | `/login` | 200 | not opened |
| Not found (unknown address) | `/trial-5-no-such-page` | 404 | not opened |
| Not found page | `/not-found` | 200 | not opened |
| Error page | `/Error` | 200 | not opened (it is the error page itself) |
| No access page | `/no-access` | 200 | not opened |

All three "All activity" tabs are covered: the menu model lists exactly these three.

### 5.3 The new Cameras page

- **Empty state:** "No cameras yet", "Add a camera to start watching. You need its address and a
  view-only account." and the button "Add your first camera". 0 rows.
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
  - **More settings**, closed (`aria-expanded` false), with the note "Group · department · role ·
    direction · restricted area";
  - Cancel and "Save camera".
- I typed nothing into the form; its 6 fields were empty. **Cancel** closed the dialog. The empty
  state and the pill stayed, and after a reload the page still showed the empty state, with 0
  rows. (The only dialog left on the page is Blazor's closed reconnect dialog.)
- No camera address was entered anywhere.

### 5.4 The new People page

- **Empty state:** "No people yet", "Add a person with one or more clear face photos. Recognition
  starts with the first photo." and the button "Add the first person".
- **Header buttons:** Refresh, "Compare a face", "Records to fix" and **"+ Add person"**.
- **"Compare a face"** opened its screen: "Face Compare" ("ONE-TO-GALLERY SCREENING", "No
  comparison has run"), with "Back to people" on top. **"Back to people"** returned to the list
  and its empty state.
- **"Records to fix"** opened its screen: "Identity Review" ("RECORD HYGIENE"), every count 0 and
  lines such as "Every visible identity has an active face sample.". **"Back to people"**
  returned to the list and its empty state.
- **Deep links**, in the browser and over HTTP, without an error page:
  - `/persons?tab=compare` opens "Face Compare" with "Back to people";
  - `/persons?tab=review` opens "Identity Review" with "Back to people";
  - `/persons?q=x` shows the list. With nobody registered at all it shows "No people yet" and
    "+ Add person" (the "No one matches" state is for a search over existing people).
- The note "The records could not be read" did not appear. These two screens keep their older
  look until P3, as planned.

### 5.5 REC-2 message on People

- **The image:** `grey.jpg`, a plain 640 x 480 grey (128, 128, 128) JPEG of 5,425 bytes. I made
  it with `System.Drawing` in the session scratch folder. The helper served it, and the page
  attached it to the upload field itself (`DataTransfer`), because the browser tool cannot use a
  file dialog. No real face image was used.
- **The person:** "+ Add person", name "Trial5 Grey Test", ID "TEST-0005", Student, Normal. The
  dialog listed "grey.jpg, 5 KB".
- **"Save & Enroll"** showed: "Enrollment photo validation: photo 'grey.jpg' failed enrollment
  validation: **No clear face found. Use a front-facing photo taken from about 1 to 1.5 m, with
  the whole head in the picture.**" The sentence the brief asks for is there word for word.
- Then Cancel. After a reload, the page showed "No people yet", 0 rows, and the test name and ID
  were nowhere on the page.

### 5.6 Tables

| | Users | Audit log | Daily reports |
|---|---|---|---|
| Pager (HTTP and browser) | « ‹ › » | « ‹ › » | « ‹ › » |
| ↕ on the sortable columns | 5 | 5 | 6 |
| First click on the first sortable column | ↑ (Username) | ↑ (Time) | ↑ (Time) |
| Second click | ↓ | ↓ | ↓ |
| Range | "1–1 of 1" | "1–10 of 11" (HTTP), "1–10 of 12" (browser) | "0 records" |
| `Â` / `â€` in the page source, HTTP and browser, before and after sorting | 0 / 0 | 0 / 0 | 0 / 0 |

- **Daily reports shows "0 records", not "1–N of M",** as in TRIAL-4. `EnterpriseGrid` writes
  "1–N of M" only when the table has rows. A trial without a camera has no records, and I
  created none.
- **Audit log** got one more row between the HTTP read and the browser read: the refused
  enrolment in 5.5 is audited.

### 5.7 Daily reports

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

### 5.8 Other checks

- **Sidebar:** "Test Mall" on every page, signed in and signed out.
- **No "KUST" or "Kohat":** not on any page (HTTP and browser), and not in any of the 12
  stylesheets and scripts the pages load. All 12 answered 200:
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
    Users, Audit log and Daily reports, `document.fonts` also lists "Inter": it is that Outfit
    file. The new People page now lists only Outfit and JetBrains Mono (TRIAL-4 saw "Inter" there
    too).
  - No page asks for a resource from another host: no `fonts.googleapis` or `fonts.gstatic`, and
    no `@import`. The only outside addresses in the 12 files are text, not requests:
    - Bootstrap's licence comment and SVG namespace;
    - `blazor.web.js`'s namespace and help links.
  - In the browser, every page's resource list held `localhost:5210` only.

### 5.9 Console

During the whole rehearsal the console showed 3 errors and nothing else but Blazor's connection
notes. All 3 read `Uncaught (in promise) SyntaxError: Unexpected token '<', "<!DOCTYPE "... is not
valid JSON`. Each came with a load of the **signed-out sign-in page**: the first load, the wrong
password, and the sign-out after the password change. TRIAL-4 (5.8) found the cause:
`/_blazor/initializers` answers the sign-in page while signed out. The user sees nothing.

### 5.10 Logs (counts only)

I counted the levels after Stop and before Remove, inside the elevated script. No log line was
printed.

| Log | Lines | INF | WRN | ERR | FTL | Lines without a level |
|---|---|---|---|---|---|---|
| `web-20261211.log` | 727 | 709 | 3 | 2 | 0 | 13 |
| `worker-20261211.log` | 40 | 39 | 1 | 0 | 0 | 0 |

The script also counted a few fixed phrases (counts and yes/no only):
- **Web WRN 3:** 1 "No dashboard accounts existed" and 2 "Login failed", one for each wrong
  password in 5.1.
- **Web log:** "No dashboard accounts existed" yes; "failed enrollment validation" yes; "password
  changed" yes; "Unhandled exception" yes. That last phrase is the pipeline's own Error line,
  "CampusGuard Exception Behavior: Unhandled Exception for Request {Name}".
- **Worker WRN 1:** "No enabled cameras in the registry", expected without a camera. "Camera
  seeding is off" and "Connected to EventHub" yes.

**Web ERR 2, one more than TRIAL-4.** Remove deleted the logs, so to find the second one I
repeated the whole rehearsal sequence on a scratch run (the `/verify` procedure):
- **Setup:**
  - the repository build of the same commit `333dcf4`, Web and Worker;
  - a scratch folder under `%TEMP%`, port 5317, Development as `/verify` prescribes;
  - no camera: the Worker seeded one disabled camera with a dummy source and logged "No enabled
    cameras in the registry".
- **Method:** the same steps in the same order. After each step, the helper read the scratch Web
  log's Error lines: logger name and first words only. A scratch log holds no people and no
  secrets.
- **Result:** exactly the trial's counts. Web ERR 2 and WRN 3; Worker ERR 0 and WRN 1.
  1. **`Microsoft.AspNetCore.Antiforgery.DefaultAntiforgery`: "An exception was thrown while
     deserializing the token."** This came with the first sign-in steps. The built-in browser
     sent an antiforgery cookie for `localhost` made with an earlier run's key ring, which has
     since been deleted. Cookies belong to the host, not the port, so a cookie from any earlier
     run on `localhost` counts. The Web logs this once and issues a new cookie. `/verify` already
     lists it as expected noise.
  2. **`ExceptionBehavior`, `EnrollPersonWithPhotosCommand`:** the refused grey photo, as in
     TRIAL-4. The enrolment sends one request, so it gives one ERR.
  - Every other step added no ERR: all the pages, the camera form, the People list, "Compare a
    face", "Records to fix", the three deep links and the table sorting.
- **The trial's second ERR** is therefore very likely the same antiforgery line. The built-in
  browser still held a `localhost` cookie from an earlier rehearsal; the TRIAL-4 report noted
  that its profile kept one. A fresh InPrivate window, as the README asks for, has no old cookie.
- **Clean-up:** the scratch apps were stopped, the scratch folder was deleted, and no process was
  left. Port 5291 was not used.

## 6. KUST folders, before and after

Metadata only: file count, total bytes and newest write time from the directory listing. No file
was opened.
- **Before:** taken at 13:21:45 UTC. That was after the quick tests and the old kit's rename, and
  before the build, so the comparison covers the build too, as in TRIAL-4.
- **After:** taken at 13:55:34 UTC, after the rehearsal's clean-up and the scratch reproduction's
  clean-up.

| Folder | Before | After |
|---|---|---|
| `D:\CampusGuardData` | 33,168 files, 7,882,127,158 bytes, newest 2026-12-08T11:40:40Z | **unchanged** |
| `D:\CampusGuardRuntime` | 634 files, 979,912,129 bytes, newest 2026-12-08T14:02:32Z | **unchanged** |

- This session's shell is not elevated, so it may not list
  `D:\CampusGuardRuntime\secrets\admin-reset`. That folder was skipped in both counts, without
  being entered.
- The totals are the same as in TRIAL-1 to TRIAL-4.

## 7. Standing points

- **The first fallback has the older People page.** `-kit-bddc75e` has P0, P1 and REC-2 but not
  P2: People is the older directory page there. Everything else the trial uses is the same. The
  second fallback, `-kit-b9196ca`, lacks P1, the rest of P0 and REC-2 (see the TRIAL-4 report).
  Use a fallback only if the new kit cannot be installed.
- **A refused photo writes an ERR.** Each refused enrolment photo adds one ERR line with a stack
  trace to the Web log (5.10), unchanged since TRIAL-4. It is harmless, but someone reading the
  log at the mall may take it for a fault.
- **An old browser cookie writes an ERR.** A browser that kept a `localhost` cookie from an earlier
  install (another key ring) adds one antiforgery ERR on its first sign-in steps (5.10). It is
  harmless and happens once. When the owner reinstalls `trial-test`, a normal browser window may
  show it once; an InPrivate window will not.
- **The console error** is the known signed-out one (5.9). It is harmless to the user.
- **"Compare a face" and "Records to fix"** keep their older look and read the whole gallery each
  time they open, until P3. With an empty trial they opened at once.
- **Daily reports' range** reads "0 records" until there are records (5.6).
- **The signed-out sign-in page shows the top bar**, including the monitoring pill ("No cameras
  yet"), as TRIAL-4 noted. This is an observation only; nothing was changed.
- **Not covered here, as in TRIAL-2 to TRIAL-4:**
  - no camera, no real enrolment and no recognition, because this rehearsal has no camera;
  - "Test connection" on a real camera;
  - the person panel with real records (the trial had nobody registered).

  The owner's own steps cover them (below).
- **Background tasks:** none left. The quick tests, the kit build, both elevated scripts, the
  helper and the scratch reproduction's apps all ended. No CampusGuard process is running.
- **Sign-in helper:**
  - It lived only in the session scratch folder and listened only on 127.0.0.1:5266.
  - Its reports held statuses, sizes, titles, counts and yes/no answers (an empty trial: no
    names, no secrets). In the scratch reproduction only, it also read the scratch log's Error
    and Warning lines: logger name and first words.
  - It was never committed. I delete it with the scratch folder after this commit.
- **Scratch folder:** it holds the helper and `grey.jpg`, the metadata, kit-check and start
  scripts and their outputs, the two elevated scripts and their transcripts, the page report and
  the quick-test log. I delete it after this commit.
- **Built-in browser:** its profile may still hold cookies and cached pages for `localhost:5210`
  and `localhost:5317`. They are worthless: the key rings that signed the cookies are deleted, and
  the cached pages show empty trials with no names.
- **Git:** `ops/trial-5` = `333dcf4` (the kit commit) + this report. Ready to push after the
  owner's gitleaks scan.

## 8. The owner's next steps

0. Scan and move `master`: `gitleaks git -v --log-opts="master..ops/trial-5"`, then
   `git fetch . ops/trial-5:master`, then `git push origin master ui/ui-pages ops/trial-5`.
1. Remove the old rehearsal (already stopped): `cd D:\`, then
   `& 'D:\CGTmp\trial-test\Remove-Trial.ps1'`.
2. Install from the new kit with `-TrialRoot 'D:\CGTmp\trial-test' -SiteName "NextGenZ Test"`,
   then start it.
3. Add the real camera with the new form. "Test connection" must pass before saving.
4. Enrol from Unknown faces, add the close-up photo, open the new People page and the person's
   panel, then walk.
