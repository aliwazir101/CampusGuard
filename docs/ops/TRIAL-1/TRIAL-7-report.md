# TRIAL-7 report: the trial kit with All activity as rows (P4) (2026-12-12)

Branch `ops/trial-7`, from `ui/ui-pages` `74896c0`. One commit on top: this report. Nothing pushed,
nothing merged. The owner scans with gitleaks, moves `master` and pushes.

## 0. Start conditions

All three were met at the start.
- **Other sessions:** two other sessions had worked in this checkout today. "CampusGuard P4
  activity rows and shell" (the P4 session) was idle and "CampusGuard TRIAL-6 kit build" was
  stopped. Neither was working.
- **Tree:** clean, on `ui/ui-pages` at `74896c0`.
- **Programs and port:** no CampusGuard program was running and nothing listened on 5210.

`master` was `bf90588` (TRIAL-6's report), an ancestor of `ops/trial-7`.

**P4 paths:** `git diff --stat bf90588 74896c0 -- CampusGuard.Infrastructure/AI
CampusGuard.Infrastructure/Persistence CampusGuard.Core/Application/Persons/Commands
CampusGuard.VisionWorker` printed nothing. P4 changed no file there.

**`D:\CGTmp\trial-test`:** it was in `D:\CGTmp` at the start and at the end. The listing of
`D:\CGTmp` shows it created at 07:06:45 UTC and last written at 07:19:03 UTC, both before this
session began (its first listing was before 08:18 UTC). I did not open, list, start, stop, remove
or copy anything in it. I only saw its name and times in listings of `D:\CGTmp`. The owner's trial
was not running: port 5210 was free.

As in TRIAL-4 to TRIAL-6, this session's shell was **not** running as administrator. The elevated
steps ran in two short scripts started with the Windows "Run as administrator" prompt (section 5).
The owner clicked Yes on both, each at the first prompt.

## 1. The kit commit

- **Kit commit:** `74896c0804159ac5b39bb7c42eff61a8934901cf`, "docs(P4): UI-PLAN 5.9 done, 5.10 in
  progress, wording changes, Handoff line". No cherry-pick: `ops/trial-7` was created at it.
- Since the TRIAL-6 kit (`77ce8d3`), it adds the TRIAL-6 report (`bf90588`) and P4:
  - `468b43e`, All activity as rows;
  - `1413c20`, no early error on the camera form;
  - `cc3cb4e`, the shell (signed-out pages show no status pill and no bell; search, drawer, clock
    zone, one version line);
  - `7c1c08c`, People "Photo saved · getting ready" and the Photos tab date;
  - `8b12777` and `866510e`, alert grouped sightings;
  - `74896c0`, docs only.
- `deploy\` did not change between `77ce8d3` and `74896c0`.
- Between the two kit commits only `CampusGuard.Web` (21 files) and one Core file changed:
  `CampusGuard.Core/Application/Search/GlobalSearch.cs`, the shell's search. No Infrastructure,
  Shared or VisionWorker file changed.

## 2. Quick tests

`dotnet test CampusGuard.Tests --blame-hang-timeout 10m` at `74896c0`, filtered with
`FullyQualifiedName~CampusGuard.Tests.<prefix>`, with a TRX log for the counts per class:

**Passed 843, failed 0, skipped 0, total 843 (15 s; 48 s with the build).** The build inside the
run printed no warning.

- **The brief's 13 prefixes: 690 tests in 31 classes.**
  - `UiP4*` (20): `UiP4AlertsTests` (2), `UiP4PeopleTests` (3), `UiP4ShellTests` (15).
  - `UiPlanP3*` (13): `UiPlanP3PeopleFormsTests`.
  - `UiPlanP2*` (26): `UiPlanP2PeoplePageTests` (12), `UiPlanP2PeopleQueryTests` (14).
  - `UiP1*` (25): `UiP1CamerasPageTests` (19), `UiP1StatusPillTests` (6).
  - `UiPlanP0*` (24): `UiPlanP0QuickFixesTests` (21), `UiPlanP0ReportsTests` (3).
  - `Rec2*` (9): `Rec2LargeFaceEnrollmentTests`.
  - `Rec1*` (126): `Rec1CameraTemplateTests` (57), `Rec1CameraTemplateUiTests` (19),
    `Rec1EvalHarnessTests` (12), `Rec1EvalMetricsTests` (11), `Rec1EvalScratchDeleteTests` (9),
    `Rec1PersonRosterStampTests` (7), `Rec1TrackFusionTests` (11).
  - `EnrollmentScreening*` (46): `EnrollmentScreeningTests`.
  - `MonitoringStatus*` (21): see below.
  - `Ui2Components*` (49): `Ui2ComponentsTests`.
  - `UiTLook*` (47): `UiTLookTests`.
  - `Ui3*` (130): `Ui3AlertsHelpersTests` (74), `Ui3AlertsPageTests` (15),
    `Ui3UnknownsHelpersTests` (28), `Ui3UnknownsPageTests` (13).
  - `Ui4*` (154): `Ui4BoardTests` (66), `Ui4LivePageTests` (30), `Ui4OverviewPageTests` (23),
    `Ui4SmallFixesTests` (22), `Ui4bPolishTests` (13).
- **`MonitoringStatus*`:** no test class has that name. The file `MonitoringStatusUiTests.cs`
  holds one part of the partial class `RecognitionFailureTests`, whose other 29 parts are a large
  share of the suite. I therefore filtered on that file's method prefix,
  `RecognitionFailureTests.P8_`: 5 methods, 21 tests (one theory has 17 cases). No other file
  declares a `P8_` method.
- **Added by me: `Ui2Activity*`, 153 tests in 4 classes:** `Ui2ActivityDevicesTests` (32),
  `Ui2ActivityFeedTests` (46), `Ui2ActivityLiveTests` (33) and `Ui2ActivityPageTests` (42).
  `468b43e` (All activity as rows) changed two of them, and none of the brief's prefixes covers
  them.
- The full suite was not run, as the brief says. P4's full suite ran at `866510e`: 2,925 passed,
  0 failed. It also covers the three other test files `cc3cb4e` changed
  (`DemoDashboardUiContractTests`, `Ops2HttpsTests`, `Ui1ShellContractTests`).

## 3. The kit

`D:\CGTmp\CampusGuardTrial-kit`, built by `deploy\trial\Build-TrialKit.ps1 -Ref 74896c0804159a...`:

| | |
|---|---|
| Commit | `74896c0804159ac5b39bb7c42eff61a8934901cf` (`ops/trial-7`) |
| Release | `20261212-1318-74896c0`, self-contained |
| Files | 882 |
| Size | 683,563,301 bytes (651.9 MB) |
| Build time | 176 s (started 08:18:39 UTC, KIT.json written 08:21:23 UTC) |
| Capabilities | `credential-protection, retention-dry-run, service-host, admin-reset, health-alerts, https-lan, path-guard, camera-seed-switch` (unchanged) |

I ran the builder plainly, without `*>&1`.

Checked afterwards:
- **KIT.json** (3,874 bytes):
  - product `CampusGuardTrialKit`, the commit above, the release above, `selfContained` true;
  - 15 listed files. For every one, the size and SHA-256 match KIT.json.
- **RELEASE.json** names the same commit.
- **Scripts match the commit.** 14 files are byte-identical to their blobs in `74896c0`
  (`git hash-object --no-filters` against `git rev-parse 74896c0:<path>`):
  - the 6 trial scripts and `README-TRIAL.md`;
  - the 7 deploy scripts they reuse.

  All 14 blobs are the same in `77ce8d3`, so these are also the first fallback kit's scripts,
  byte for byte.
- **Release verification:** `Test-CgTrialKit` reports OK with 0 problems.
- **Content:** the builder's own check passed. My own name scan found no database, key, key ring,
  hub key, certificate, password or sign-in file, no picture of a person and no video. It used the
  builder's list plus `.svg`, `.mov` and `.heic`; its only match was `deploy\New-HubKey.ps1`, a
  script. A wider scan (also "secret", "credential", "key", `.png`, `.ico`, `.cer`, `.crt`,
  `.onnx`, `.txt`, `.log`, `.csv`, `.xml`, `.zip` and `.json`) matched the same 42 names as in
  TRIAL-5 and TRIAL-6:
  - the only images are the dashboard's own `wwwroot\favicon.png` (1,148 bytes) and
    `wwwroot\images\entry-exit-campus-map.png` (160,223 bytes), as before. I did not open them;
  - the other 40 are the two key scripts, three .NET libraries, the ONNX models with their
    dictionary and README texts, the font licences and `SOURCES.txt`, and the release's own
    `.json` files (appsettings, deps, runtimeconfig, static-asset endpoints, KIT.json and
    RELEASE.json).
- **Compared with the first fallback kit `77ce8d3`** (paths inside the release):
  - **Added:** none. **Removed:** none.
  - **Changed: 27 files**: the same 24 as in TRIAL-5 and TRIAL-6, plus P4's All activity script
    `wwwroot\Components\Pages\Activity.razor.js` with its `.br` and `.gz`:
    - KIT.json and RELEASE.json;
    - Web and Worker, each: `CampusGuard.Core`, `CampusGuard.Infrastructure` and
      `CampusGuard.Shared` (`.dll` and `.pdb`);
    - Web: `CampusGuard.Web.dll`, `.exe`, `.pdb`, the static-asset endpoint list,
      `CampusGuard.Web.styles.css` with its `.br` and `.gz`, and `Activity.razor.js` with its
      `.br` and `.gz`;
    - Worker: `CampusGuard.VisionWorker.dll`, `.exe` and `.pdb`.
  - Size changes:
    - `CampusGuard.Web.dll`: 2,377,728 to 2,384,384 bytes (+6,656);
    - `CampusGuard.Web.styles.css`: 776,058 to 775,886 bytes (`.br` 84,623 to 85,005; `.gz`
      113,703 to 113,993);
    - `Activity.razor.js`: 1,879 to 747 bytes (`.br` 694 to 321; `.gz` 870 to 415). The page keeps
      no picture script of its own any more (`468b43e`).
    - `CampusGuard.Core.dll` keeps its size (1,251,840 bytes); its `.pdb` grew by 36 bytes (the
      search change).

    `CampusGuard.Infrastructure`, `CampusGuard.Shared` and the Worker's own files keep their
    sizes. None of their source files changed; the bytes differ only by the build's commit stamp.
  - The kit is 10,402 bytes larger.
- **KUST byte scan** of all 882 files (any case; ASCII and UTF-16 at both byte alignments, both
  byte orders) found the same 5 files with the same counts as in TRIAL-2 to TRIAL-6. "Kohat" was in
  none:
  - `CampusGuard.Trial.ps1` (18), `Install-Trial.ps1` (3), `README-TRIAL.md` (1),
    `Remove-Trial.ps1` (1): the operator-facing text and refusals listed in the TRIAL-1b report;
  - `Web\CampusGuard.Web.dll` (2): the default "KUST Security Operations". It shows only when
    `Dashboard:SiteName` is missing, and the trial always writes it.

## 4. The old kits

All six are kept. None was deleted. All seven kits verify (`Test-CgTrialKit` OK, 0 problems).

| Folder | Commit, release | Files | Bytes |
|---|---|---|---|
| `D:\CGTmp\CampusGuardTrial-kit` (**new**) | `74896c0`, `20261212-1318-74896c0` | 882 | 683,563,301 |
| `D:\CGTmp\CampusGuardTrial-kit-77ce8d3` (**first fallback**, TRIAL-6) | `77ce8d3`, `20261212-1135-77ce8d3` | 882 | 683,552,899 |
| `D:\CGTmp\CampusGuardTrial-kit-333dcf4` (**second fallback**, TRIAL-5) | `333dcf4`, `20261211-1821-333dcf4` | 882 | 683,723,314 |
| `D:\CGTmp\CampusGuardTrial-kit-bddc75e` (TRIAL-4) | `bddc75e`, `20261211-1541-bddc75e` | 882 | 683,551,898 |
| `D:\CGTmp\CampusGuardTrial-kit-b9196ca` (TRIAL-3) | `b9196ca`, `20261211-0709-b9196ca` | 879 | 683,325,192 |
| `D:\CGTmp\CampusGuardTrial-kit-1915f54` (TRIAL-2) | `1915f54`, `20261210-1853-1915f54` | 879 | 683,340,092 |
| `D:\CGTmp\CampusGuardTrial-kit-2bd6855` (TRIAL-1b) | `2bd6855`, `20261210-1320-2bd6855` | 883 | 683,362,189 |

- I renamed `D:\CGTmp\CampusGuardTrial-kit` (TRIAL-6's kit, `77ce8d3`) to `-kit-77ce8d3` before
  the build. Its count and size are the same before and after the rename.
- `-333dcf4`, `-bddc75e`, `-b9196ca`, `-1915f54` and `-2bd6855` were left as they were.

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
| Install | All 9 checks OK in 76 s: Windows 10 Pro build 19045, 64-bit; administrator; 4 cores, 11.8 GB (3 recognition threads); port 5210 free; site name "Test Mall"; new trial folder on a fixed NTFS drive; kit release `20261212-1318-74896c0` (commit `74896c0`) with every file verified; Media Foundation, OpenCV and SQLite load; no CampusGuard program. Then 8 steps: "Power settings left as they are."; the dashboard started once and stopped gracefully (866 release files verified against RELEASE.json). |
| Start-Trial | "CampusGuard is running." in 14 s. |
| Check-Trial | Dashboard answering; both programs running; heartbeat 10 s (OK); cameras online 0 of 0 enabled; 0 people registered, 0 with face photos; today 0 recognised, 0 unknown; CPU 7 %; 1.4 GB of 11.8 GB memory free; disk D: 825.4 GB free. One attention line: "No camera is enabled yet", expected. |
| Sign-in | A Node helper in the session scratch folder, listening on 127.0.0.1:5266 only (5.1). |
| Pages | Every page answered without an error page, with sidebar "Test Mall" and no "KUST" or "Kohat" (5.2). |
| Cameras | One-screen form, Cancel, empty state and pill as asked (5.3). |
| People | Empty state, "+ Add person", the new form, Esc, both screens, "Back to people", all three deep links (5.4). |
| REC-2 message | Shown word for word for a plain grey JPG; Save refused; nobody saved (5.5). |
| P4 | All activity in Rows with "Latest records", no device chip for absent kinds, the quiet line and no "Access records" box; no pill or bell signed out; no early error on the camera form (5.6). |
| Tables | « ‹ › » ↑ ↓ ↕ on Users, Audit log and Daily reports; no `Â` or `â€` (5.7). |
| Daily reports | None of the six words and no percentage (5.8). |
| Fonts | Outfit and JetBrains Mono, served from this PC only (5.9). |
| Logs (counts only) | Web: 2 ERR; Worker: 0 ERR. Both explained in 5.11. |
| Stop-Trial | Worker and Web "stopped gracefully" in 4 s. |
| Remove-Trial | Deleted 893 files, 652.5 MB (684,187,852 bytes), the same file count as TRIAL-4 to TRIAL-6. Folder still exists: no. Programs running: none. Port 5210 free. Power not changed. |
| Receipt | `CampusGuard-trial-removal-20261212-133513.txt`: 989 bytes, 21 lines, all CRLF, pure ASCII. All 18 non-empty lines are word for word in the printed confirmation, which named the folder, 893 files, the size, "Video clips were not recorded in this trial", the three checks and the power line. Then deleted. |
| Afterwards | `D:\CGTmp\trial-dryrun` deleted; browser tab closed; helper stopped. No CampusGuard process; nothing listening on 5193, 5194, 5210, 5266, 5291 or 5300; no `%ProgramData%\CampusGuard`. |

The transcripts show the line `PS>TerminatingError(Get-Process): ... Cannot find a process with
the process identifier <PID>` just before each "stopped gracefully" (once in Install's own start
and stop, twice in Stop). It is the stop script's wait loop meeting a process that has already
gone, as in TRIAL-4 to TRIAL-6. It is not a failure.

### 5.1 Sign-in

The helper printed only "listening", the lengths and its request paths. No password was printed,
stored in a file or typed into a tool call. It read the one-time file itself and kept the new
password in memory. The browser steps filled the fields from page scripts that returned lengths
only.

1. **Signed-out sign-in page (browser):** "Test Mall" right under "CampusGuard AI", no "Console
   Gateway" (0 in the page source). The title is "Sign in - CampusGuard". No status pill and no
   bell (5.6).
2. **Wrong password (browser).** The page filled `admin` and a random 16-character wrong value
   from the helper and posted the form. `/login?error=...` showed:
   - **"The username or password is not right."**;
   - "Test Mall" under "CampusGuard AI";
   - no "Console Gateway", no "Invalid credentials", no "KUST" or "Kohat"; the password field
     empty.

   Over HTTP, the helper saw the same thing:
   - a 302 to `/login?error=The username or password is not right.`;
   - the sentence once on the page;
   - "Invalid credentials" 0 times, "Console Gateway" 0 times, "Test Mall" twice (sidebar and
     under the product name).
3. **First sign-in with the one-time password:** it landed on `/change-password` at the first
   try, heading "Update Credentials" with its 3 fields. The helper sent only the value on the
   "Password: " line (20 characters of a 293-character file). The sidebar already read
   "Test Mall".
4. **Forced password change.** The page fetched the three values from the helper and filled the
   form itself. Only the lengths (20, 24, 24) came back. It then signed out to `/login` with
   "Password changed. Sign in with your new password.".
5. **Second sign-in** in the browser with the new password: it landed on Overview, with the pill
   ("No cameras yet") and the bell.
6. **The helper's own sign-in** over HTTP: `POST /login-endpoint` 302 to `/`. Before that,
   signed out:
   - `/` answered 302 to `/login?ReturnUrl=%2F`;
   - `/login` answered 200 with "Test Mall" twice, "CampusGuard AI" once and no "KUST", "Kohat"
     or "Console Gateway".

`admin` therefore had 2 failed sign-ins: the deliberate wrong password in the browser and the
helper's HTTP wrong-password check. The lockout needs 5, and the next success clears the count.
The helper's request log: `/wrong`, `/signin1`, `/values`, `/signin2`, `/check`, `/grey.jpg` and
`/quit`, once each.

### 5.2 Pages

- **HTTP:** the server-rendered page from the helper's signed-in session, read after decoding the
  HTML character references.
- **Browser:** the page in the built-in browser, signed in, about 3 s after load (4 s for Daily
  reports):
  - the heading was present and Blazor's error bar (`#blazor-error-ui`) stayed hidden;
  - `document.fonts` listed Outfit and JetBrains Mono as loaded;
  - every resource came from `localhost:5210`;
  - the page held no "KUST", "Kohat", `Â` or `â€`, and "Test Mall" once (the sidebar);
  - the page's own menu entry was marked current (`aria-current`).

  On People (all four addresses) and Cameras & devices, the browser part was the page's own
  checks in 5.3 and 5.4 (content, dialogs, deep links with the error bar hidden), not the list
  above. The HTTP check covered them like every other page.

For every page in the table, over HTTP:
- the page holds "Test Mall";
- it holds no "KUST", "Kohat", `Â` or `â€`;
- it links no resource on another host;
- it holds none of the error page's or the not-found page's sentences, except on `/Error`,
  `/not-found` and the unknown address.

| Page | Address | HTTP | Browser |
|---|---|---|---|
| Sign-in (signed out) | `/login` | 200 | OK; seen 3 times (5.1) |
| Overview | `/` | 200 | OK; "Overview" current |
| Live | `/live` | 200 | OK; "Live" current |
| All activity, tab "Latest records" | `/activity` | 200 | OK; "All activity" and "Latest records" current; 5.6 |
| All activity, tab "Entry and exit" | `/entry-exit` | 200 | OK; "Entry and exit" current (heading "Live Access Operations") |
| All activity, tab "Camera sightings" (Camera Matches) | `/camera-matches` | 200 | OK; "Camera sightings" current (heading "Camera Observation Review") |
| Alerts | `/alerts` | 200 | OK; "Alerts" and "Open alerts" current |
| Unknown faces | `/unknowns` | 200 | OK; "Unknown faces" current |
| Incidents | `/incidents` | 200 | OK; "Incidents" current (heading "Incident Management") |
| People | `/persons` | 200 | OK; 5.4 |
| People, "Compare a face" | `/persons?tab=compare` | 200 | OK; 5.4 |
| People, "Records to fix" | `/persons?tab=review` | 200 | OK; 5.4 |
| People, search | `/persons?q=x` | 200 | OK; 5.4 |
| Cameras & devices | `/cameras` | 200 | OK; 5.3 |
| Daily reports | `/reports` | 200 | OK; "Daily reports" current; 5.7 and 5.8 |
| Users | `/users` | 200 | OK; "Users & roles" current; 5.7 |
| Audit log | `/audit` | 200 | OK; "Audit log" current; 5.7 |
| Change password | `/change-password` | 200 | OK; its 3 fields present (heading "Update Credentials") |
| Sign-in (signed in) | `/login` | 200 | not opened |
| Not found (unknown address) | `/trial-7-no-such-page` | 404 | not opened |
| Not found page | `/not-found` | 200 | not opened |
| Error page | `/Error` | 200 | not opened (it is the error page itself) |
| No access page | `/no-access` | 200 | not opened |

All three "All activity" tabs are covered: the menu model lists exactly these three.

### 5.3 The new Cameras page

- **Empty state:** "No cameras yet", "Add a camera to start watching. You need its address and a
  view-only account." and the button "Add your first camera". 0 rows.
- **Top-bar pill:** "No cameras yet". It links to System Health with the line "Add a camera on
  Cameras & devices before relying on monitoring. Open System Health.".
- **"+ Add camera"** opened the dialog "Add camera", "One form. Test the connection, then save.",
  with:
  - **Name** ("As people call it: Main Gate, Library entrance.");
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
  - "Saved to the audit log.", Cancel and "Save camera".
- I typed nothing into the form; its 6 fields were empty. **Cancel** closed the dialog without a
  question. The empty state and the pill stayed, and after a reload the page still showed the
  empty state, with 0 rows and no dialog.
- No camera address was entered anywhere.

### 5.4 The new People page and forms

- **Empty state:** "No people yet", "Add a person with one or more clear face photos. Recognition
  starts with the first photo." and the button "Add the first person". 0 rows.
- **Header buttons:** Refresh, "Compare a face", "Records to fix (0)" and **"+ Add person"**.
- **"+ Add person"** opened the new one-screen dialog "Add person", "Photos first, then who the
  person is.":
  - **photo slots first:** "Face photos (0 of 5)" with five "+ Add photo" slots and "JPG, PNG or
    BMP, up to 10 MB each, one face per photo.";
  - then Full name, ID number ("Staff card, student or visitor number.");
  - **Type** defaulting to **Staff** (choices Staff, Student, Faculty, Visitor);
  - **Valid until** shown read-only: "12 Dec 2030", "4 years from today.". The dialog's only
    inputs are the photo picker, Full name, ID number and the Type list;
  - **Category** Normal / VIP / Watchlist, Normal chosen;
  - More settings ("Administrator override"), "Saved to the audit log.", Cancel and Save.
- **Esc:** after typing a test name and ID, the Esc key showed **"Close without saving? What you
  typed will be lost."** with "Keep editing" and "Discard". "Keep editing" kept the form and what
  was typed (used for 5.5). Cancel later asked the same question; "Discard" closed it.
- **"Compare a face"** opened its screen ("Upload a photo to see who it looks like among enrolled
  people.", "Choose a photo", "Who it looks like"), with "Back to people". **"Back to people"**
  returned to the list and its empty state with "+ Add person".
- **"Records to fix"** opened its screen ("Records that may need a look. Nothing here changes a
  record: open a person to check."): Need photos, Expired, Same ID number twice, Same name twice
  and Same photo twice, each 0. **"Back to people"** returned to the list.
- **Deep links**, in the browser and over HTTP, without an error page (in the browser the error
  bar stayed hidden):
  - `/persons?tab=compare` opens "Compare a face" with "Back to people";
  - `/persons?tab=review` opens "Records to fix" with "Back to people";
  - `/persons?q=x` shows the list. With nobody registered at all it shows "No people yet" and
    "+ Add person".

### 5.5 REC-2 message in the new form

- **The image:** `grey.jpg`, a plain 640 x 480 grey (128, 128, 128) JPEG of 5,425 bytes. I made
  it with `System.Drawing` in the session scratch folder. The helper served it, and the page
  attached it to the photo field itself (`DataTransfer`), because the browser tool cannot use a
  file dialog. No real face image was used.
- **The form:** name "Trial7 Grey Test", ID "TEST-0007", Staff, Normal.
- **The slot's own check** (before Save): "Face photos (1 of 5)", the slot "Photo 1" with the
  badge **"No clear face"**, "Take out", and the line "Photo 1: Use a front-facing photo taken
  from about 1 to 1.5 m, with the whole head in the picture.". The text under the preview is the
  picture component's fallback "Picture not available", as in TRIAL-6.
- **Save** showed: "Enrollment photo validation: photo 'grey.jpg' failed enrollment validation:
  **No clear face found. Use a front-facing photo taken from about 1 to 1.5 m, with the whole
  head in the picture.**" The sentence the brief asks for is there word for word. The dialog
  stayed open; "Added. Recognition uses the photos within a minute." did not appear.
- Then Cancel and Discard. After a reload, the page showed "No people yet", 0 rows, and the test
  name and ID were nowhere in the page source.
- **The refused Save opened one alert.** The bell and the sidebar then counted 1 open alert:
  "Enrolment check", Medium, "Enrollment for 'Trial7 Grey Test' (registration TEST-0007) was
  blocked: photo 'grey.jpg' failed enrollment validation: No clear face found. ...". Its "What to
  do now" steps are written for a face that matches another person: "Open both people in People
  and compare their photos.", "The same person: add the photo to the record that already
  exists.", "Two different people: ask an administrator to enrol the photo.". They do not fit a
  photo with no face. The steps are one fixed list for every screening refusal
  (`AlertGuidance`, `AlertKind.EnrolmentScreening`). They came with UI-3a (`36e9e09`) and are
  in the TRIAL-6 kit too, so P4 did not bring them. Section 7 has the point.

### 5.6 P4 checks

- **All activity** (browser and HTTP):
  - It opens in the **Rows** view: "Rows" is pressed and "Cards" is not. The browser held no saved
    view choice for this site, so Rows is the default. The panel is headed **"Latest records"**.
  - With no records, the panel shows its empty state, "No records yet." and "They appear here as
    soon as a camera sees someone or reads a number plate.", not an empty table (no `table`
    element). The table appears with the first record. The footer reads "Nothing today".
  - **Device chips:** only "All 0" and "Cameras 0". There is no "Face terminals", "Plate
    cameras" or "Card readers" chip and no "none connected yet" anywhere (0 in the browser and
    over HTTP).
  - **No "Access records" box** (0 times). In its place, the quiet line: "Entry and exit records
    appear here when a door terminal, barrier or card reader is connected."
- **The signed-out sign-in page** has no status pill and no bell (0 `ui1-bar-health` and 0
  `ui1-bar-bell` elements). That held at the first load, after the wrong password, and over HTTP.
  "Go to page" is not there either. The search box and the clock (zone "PKT") stay; P4 hid only
  the pill and the bell. Signed in, every page has both.
- **Camera form, early error:** on a fresh "+ Add camera" form I clicked into the empty Name field
  (focus confirmed on it) and pressed Tab (focus moved to "Network camera"). "Type the camera's
  name." appeared 0 times, no field was marked `aria-invalid` and no error element showed. The
  only red text in the dialog was the four required-field asterisks.

### 5.7 Tables

| | Users | Audit log | Daily reports |
|---|---|---|---|
| Pager (HTTP and browser) | « ‹ › » | « ‹ › » | « ‹ › » |
| ↕ on the sortable columns | 5 | 5 | 6 |
| First click on the first sortable column | ↑ (Username) | ↑ (Time) | ↑ (Time) |
| Second click | ↓ | ↓ | ↓ |
| Range | "1–1 of 1" | "1–10 of 11" (HTTP and browser) | "0 records" |
| `Â` / `â€` in the page source, HTTP and browser, before and after sorting | 0 / 0 | 0 / 0 | 0 / 0 |

- **Daily reports shows "0 records", not "1–N of M",** as in TRIAL-4 to TRIAL-6.
  `EnterpriseGrid` writes "1–N of M" only when the table has rows. A trial without a camera has
  no records, and I created none.
- Both Audit log reads came before the refused enrolment in 5.5, so both show 11 rows.

### 5.8 Daily reports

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

### 5.9 Other checks

- **Sidebar:** "Test Mall" on every page, signed in and signed out.
- **No "KUST" or "Kohat":** not on any page (HTTP and browser), and not in any of the 12
  stylesheets and scripts the pages load. All 12 answered 200:
  - Bootstrap, `app.css`, the scoped `CampusGuard.Web.styles.css` (775,886 bytes, as in the kit);
  - `campusguard-dashboard-v3.css`, `campusguard-security-template-v1.css`,
    `campusguard-u22-1-theme-fidelity.css`, `campusguard-u23-camera-observations.css`,
    `campusguard-ui1-shell.css`;
  - `favicon.png` (1,148 bytes, as in the kit);
  - `ReconnectModal.razor.js`, `blazor.web.js` and `operator-dialogs.js`.
- **Fonts, served locally:**
  - The 4 `@font-face` rules in `campusguard-ui1-shell.css` point at
    `/fonts/outfit-latin-wght-normal.woff2` and
    `/fonts/jetbrains-mono-latin-wght-normal.woff2`. Both answered 200 with `font/woff2` (32,292
    and 40,404 bytes).
  - On Users, Audit log and Daily reports, `document.fonts` also lists "Inter": it is that Outfit
    file under the older sheets' name. Every other page checked lists only Outfit and JetBrains
    Mono.
  - No page asks for a resource from another host: no `fonts.googleapis` or `fonts.gstatic`, and
    no `@import`. The only outside addresses in the 12 files are text, not requests:
    - Bootstrap's licence comment and SVG namespace;
    - `blazor.web.js`'s namespace and help links.
  - In the browser, every checked page's resource list held `localhost:5210` only.

### 5.10 Console

During the whole rehearsal the console showed 3 errors and nothing else but Blazor's connection
notes. All 3 read `Uncaught (in promise) SyntaxError: Unexpected token '<', "<!DOCTYPE "... is not
valid JSON`. Each came with a load of the **signed-out sign-in page**: the first load, the wrong
password, and the sign-out after the password change. TRIAL-4 (5.8) found the cause:
`/_blazor/initializers` answers the sign-in page while signed out. The user sees nothing.

### 5.11 Logs (counts only)

I counted the levels after Stop and before Remove, inside the elevated script. No log line was
printed.

| Log | Lines | INF | WRN | ERR | FTL | Lines without a level |
|---|---|---|---|---|---|---|
| `web-20261212.log` | 886 | 868 | 3 | 2 | 0 | 13 |
| `worker-20261212.log` | 42 | 41 | 1 | 0 | 0 | 0 |

The script also counted fixed phrases, both on the WRN and ERR lines and over the whole log
(counts only):
- **Web WRN 3:** "No dashboard accounts existed" 1 and "Login failed" 2, one for each wrong
  password in 5.1.
- **Web ERR 2,** the same two as in TRIAL-5 and TRIAL-6:
  1. **The antiforgery line:** one ERR line holds "Antiforgery" and "deserializing the token".
     The built-in browser still held a `localhost` antiforgery cookie from an earlier run's key
     ring, now deleted; the Web logs this once and issues a new cookie. TRIAL-5 (5.10) proved it on
     a scratch run. A fresh InPrivate window, as the README asks for, has no old cookie.
  2. **The refused grey photo:** one ERR line holds "Unhandled exception" (the pipeline's own
     Error line for `EnrollPersonWithPhotosCommand`); "failed enrollment validation" is once in
     the log, in the exception text under it.
- **Web log, other phrases:** "password changed" 2.
- **Worker WRN 1:** "No enabled cameras in the registry", expected without a camera. "Camera
  seeding is off" 1 and "Connected to EventHub" 1.

## 6. KUST folders, before and after

Metadata only: file count, total bytes and newest write time from the directory listing. No file
was opened.
- **Before:** taken at 08:24:23 UTC, after the kit build, in the brief's order (build, then
  metadata).
- **After:** taken at 08:35:38 UTC, after the rehearsal's clean-up.

| Folder | Before | After |
|---|---|---|
| `D:\CampusGuardData` | 33,168 files, 7,882,127,158 bytes, newest 2026-12-08T11:40:40Z | **unchanged** |
| `D:\CampusGuardRuntime` | 634 files, 979,912,129 bytes, newest 2026-12-08T14:02:32Z | **unchanged** |

- This session's shell is not elevated, so it may not list
  `D:\CampusGuardRuntime\secrets\admin-reset`. That folder was skipped in both counts, without
  being entered.
- The totals are the same as in TRIAL-1 to TRIAL-6, so the build changed nothing there either.

## 7. Standing points

- **The first fallback has no P4.** `-kit-77ce8d3` has P3's People forms, but All activity shows
  its older two panels of cards, the signed-out sign-in page shows the pill and the bell, and a
  fresh camera form can show "Type the camera's name." before anything is typed. The second
  fallback, `-kit-333dcf4`, also has the older People forms (see the TRIAL-6 report). Use a
  fallback only if the new kit cannot be installed.
- **A refused photo opens an alert with steps that do not fit (new in this report, not new in the
  code).** Each enrolment refused on Save opens a Medium "Enrolment check" alert. Its "What to do
  now" steps are about two people with the same face, also when the photo has no face at all
  (5.5). At the mall the bell will show it after any refused photo. Acknowledging it clears it.
  Steps that depend on the reason are a code change, outside this batch.
- **A refused photo writes an ERR.** Each refused enrolment photo on Save adds one ERR line with a
  stack trace to the Web log (5.11), unchanged since TRIAL-4. It is harmless, but someone reading
  the log at the mall may take it for a fault.
- **An old browser cookie writes an ERR.** A browser that kept a `localhost` cookie from an
  earlier install (another key ring) adds one antiforgery ERR on its first sign-in steps (5.11).
  It is harmless and happens once. An InPrivate window will not show it.
- **The console error** is the known signed-out one (5.10). It is harmless to the user.
- **Daily reports' range** reads "0 records" until there are records (5.7).
- **All activity with no records** shows its empty state inside "Latest records", not an empty
  table (5.6).
- **The signed-out sign-in page still shows the search box and the clock.** P4 removed the pill
  and the bell, as asked. This is an observation only.
- **Not covered here, as in TRIAL-2 to TRIAL-6:**
  - no camera, no real enrolment and no recognition, because this rehearsal has no camera and
    no face image;
  - "Test connection" on a real camera;
  - the "Face found" path, "Photo saved · getting ready", the "Added. Recognition uses the photos
    within a minute." line and the person's Photos tab with real tiles and dates (the trial had
    nobody registered);
  - All activity's table rows and details drawer, and an alert's grouped sightings, which need
    records.

  The owner's own steps cover the first three (below).
- **`D:\CGTmp\trial-test`** was there before this session and was not touched (section 0). Step 1
  below removes the install in it before the new one.
- **Background tasks:** none left. The quick tests, the kit build, both elevated scripts and the
  helper all ended. No CampusGuard process is running.
- **Sign-in helper:**
  - It lived only in the session scratch folder and listened only on 127.0.0.1:5266.
  - Its report held statuses, sizes, titles, counts and yes/no answers (an empty trial: no
    names, no secrets).
  - It was never committed. I delete it with the scratch folder after this commit.
- **Scratch folder:** it holds the helper and `grey.jpg`, the kit-check and metadata scripts and
  their outputs, the two elevated scripts and their transcripts, the page report and the
  quick-test log and TRX. I delete it after this commit.
- **Built-in browser:** its profile may still hold cookies and cached pages for `localhost:5210`.
  They are worthless: the key ring that signed the cookies is deleted, and the cached pages show
  an empty trial with no names.
- **Git:** `ops/trial-7` = `74896c0` (the kit commit) + this report. Ready to push after the
  owner's gitleaks scan.

## 8. The owner's next steps

0. Scan and move `master`: `gitleaks git -v --log-opts="master..ops/trial-7"`, then
   `git fetch . ops/trial-7:master`, then `git push origin master ui/ui-pages ops/trial-7`.
1. Remove the current install: `cd D:\CGTmp\trial-test`, then `.\Stop-Trial.ps1`, then `cd D:\`,
   then `& 'D:\CGTmp\trial-test\Remove-Trial.ps1'`.
2. Install from the new kit with `-TrialRoot 'D:\CGTmp\trial-test' -SiteName "NextGenZ Test"`
   (`cd D:\CGTmp\CampusGuardTrial-kit`, then `.\Install-Trial.ps1 ...`), then start it. At the
   mall the owner types the mall's real name himself.
3. Add the real camera with the new form. "Test connection" must pass before saving.
4. "+ Add person" with 1 to 3 real front-facing photos of a consenting team member. Each slot
   shows "Face found", then Save shows "Added. Recognition uses the photos within a minute.".
   After a minute the Photos tab shows the new tiles. Then walk past the camera.
