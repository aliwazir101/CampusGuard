# TRIAL-3 report: the trial kit rebuilt after P0a, no invented numbers (2026-12-11)

Branch `ops/trial-3`, from `master` `b9196ca`. One commit: this report. Nothing pushed, nothing
merged. The owner scans with gitleaks, pushes and fast-forwards `master`.

## 0. Start conditions

All three were met at the start.
- **`master`:** `master` and `ui/ui-pages` were both at `b9196ca`. `master` contains TRIAL-2
  `b3d47a3`, UI-PLAN `bbc3487` and UI-PLAN P0a `b9196ca`.
- **P0 on `master` is one commit, P0a (the Daily reports part).** The brief speaks of "the P0
  commits". The UI plan (section 6 and its Handoff line) marks P0 as in progress. These parts are
  not on `master` yet, so they are not in this kit:
  - the broken `EnterpriseGrid` characters;
  - the sign-in titles and the D17 words;
  - the small pages, the reconnect box and the toasts;
  - the title's focus box.

  The owner's message during the batch confirmed `b9196ca` as the tip for it. Section 7 lists what
  the mall will still see because of this.
- **The rest:** the tree was clean, no CampusGuard program was running, and nothing listened on
  5210.

## 1. The kit

`D:\CGTmp\CampusGuardTrial-kit`, built by `deploy\trial\Build-TrialKit.ps1 -Ref b9196ca11ff0...`:

| | |
|---|---|
| Commit | `b9196ca11ff00aacd4f09c60984c805967ca0c5c` (`master`) |
| Release | `20261211-0709-b9196ca`, self-contained |
| Files | 879 |
| Size | 683,325,192 bytes (651.7 MB) |
| Build time | 160 s |
| Capabilities | `credential-protection, retention-dry-run, service-host, admin-reset, health-alerts, https-lan, path-guard, camera-seed-switch` (unchanged) |

I ran the builder plainly, without `*>&1`. Its "MSBuild server unavailable" notice appeared and
did no harm.

Checked afterwards:
- **KIT.json** (3,874 bytes):
  - product `CampusGuardTrialKit`, the commit above, the release above, `selfContained` true;
  - 15 listed files. For every one, the size and SHA-256 match KIT.json.
- **Scripts match the commit.** 14 files are byte-identical to their blobs in `b9196ca`
  (`git hash-object` against `git rev-parse b9196ca:<path>`):
  - the 6 trial scripts and `README-TRIAL.md`;
  - the 7 deploy scripts they reuse.

  `deploy\` did not change between `1915f54` and `b9196ca`, so they are also the TRIAL-2 kit's
  scripts byte for byte.
- **Release verification:** `Test-CgTrialKit` reports OK with 0 problems.
- **Content:** the builder's own check passed. My own name scan, wider than the builder's (it also
  matched "secret", "credential", `.png`, `.onnx` and `.txt`), found no database, key, key ring,
  hub key, certificate, password or sign-in file, picture of a person or video.
  - The only images are the dashboard's own `wwwroot\favicon.png` (1,148 bytes) and
    `wwwroot\images\entry-exit-campus-map.png` (160,223 bytes). They are the same as in TRIAL-2. I
    did not open them.
  - Other file names that matched are not data:
    - `deploy\New-HubKey.ps1` is a script;
    - `Microsoft.Extensions.Configuration.UserSecrets.dll` (Web and Worker) is a .NET library;
    - the ONNX models in `Web\AI` and `Worker\AI` and their dictionary and README text files are
      model files, as in every release.
- **Compared with the TRIAL-2 kit** (paths inside the release):
  - The same 879 file names, none added or removed.
  - 21 files differ in content: KIT.json, RELEASE.json, and the CampusGuard `.dll`, `.exe` and
    `.pdb` files of the Web and the Worker. Only `Web\CampusGuard.Web.dll` (2,482,688 to 2,469,376
    bytes) and `Web\CampusGuard.Web.pdb` (951,480 to 949,892) changed size. The others keep their
    size and differ only by the build's commit stamp.
  - The kit is 14,900 bytes smaller. That fits P0a, which changed only `Reports.razor` among the
    app files.
- **KUST byte scan** of all 879 files (any case; ASCII and UTF-16 at both byte alignments) found
  5 files. They are the same 5, with the same counts, as in TRIAL-2:
  - `CampusGuard.Trial.ps1` (18), `Install-Trial.ps1` (3), `README-TRIAL.md` (1) and
    `Remove-Trial.ps1` (1): the operator-facing text and refusals listed in the TRIAL-1b report.
  - `Web\CampusGuard.Web.dll` (2): the default "KUST Security Operations". It shows only when
    `Dashboard:SiteName` is missing, and the trial always writes it.

## 2. The old kits

Both are kept. Neither was deleted.
- **`D:\CGTmp\CampusGuardTrial-kit-1915f54`** (TRIAL-2's kit). I renamed
  `D:\CGTmp\CampusGuardTrial-kit` to this name before the build.
  - KIT.json: commit `1915f540...`, release `20261210-1853-1915f54`.
  - 879 files and 683,340,092 bytes, both before and after the rename.
  - `Test-CgTrialKit` on the renamed folder: OK, 0 problems.
- **`D:\CGTmp\CampusGuardTrial-kit-2bd6855`**, left as it was.
  - 883 files and 683,362,189 bytes.
  - `Test-CgTrialKit`: OK, 0 problems.

Both are built from commits before P0a, so both still open Daily reports on the invented
figures (section 7).

## 3. The Daily reports check

I checked `/reports` two ways:
- **HTTP:** the server-rendered page, fetched by the helper's signed-in session.
- **Browser:** the page in the built-in browser, signed in, 4 s after load.

| Check | HTTP | Browser |
|---|---|---|
| "SECURE" | 0 | 0 |
| "RISK INDEX" | 0 | 0 |
| "Resolved" | 0 | 0 |
| "Minutes" | 0 | 0 |
| "Cleared" | 0 | 0 |
| "Approved" | 0 | 0 |
| Any percentage (a number followed by `%`) | none | none |
| Tab row with the invented-figures tab | gone | gone |
| Chart, canvas, SVG text or image in the page body | - | none |

The word counts ignore case and cover the whole page, sidebar and top bar included. The page
opens on the filters and the record ledger. In the browser, Daily reports is the current entry of
the Reports menu (Attendance, Daily reports, Trends).

Every figure on the page:

| Figure | Source |
|---|---|
| Matching logs **0**, Blacklist events **0**, Unknown detections **0** | counts of the loaded records (none in a fresh trial) |
| "Showing **0** records", the ledger's count **0**, "**0** records" under the table | the same records |
| Camera distribution: "No breakdown" | no figure |
| Plate-read line | not shown: P0a shows it only when there are plate reads |
| The two date fields (12/10/2026 to 12/11/2026), the top bar's date and clock | the chosen range and the time, not counts |
| "Rows per page 10 25 50 100", "Page 1 of 1" | table controls |
| "© 2026", "Version 1.0.0" | page footer |

I also looked at one screenshot (not saved). It showed the three count cards at 0 and nothing
else with a number.

**Seen on the same page: garbled characters.** The table's pager shows `Â«`, `â€¹`, `â€º` and
`Â»` in place of the arrows « ‹ › » (4 marks on the page).
- Cause: these are UTF-8 bytes shown as Windows-1252 text.
- The column sort marks have the same fault in the page source (`â†•` for ↕). In the browser they
  were not part of the visible text.
- **Users** and **Audit log** show the same 4 pager marks.
- This is the `EnterpriseGrid` fault the UI audit found, and it belongs to the unfinished part of
  P0. It is not a number, but the mall will see it on those three pages.

## 4. Rehearsal on this PC

The rehearsal used no camera, opened no face image, and made no firewall, service,
scheduled-task or power-setting change. The KUST pilot was not running.
- Root: `D:\CGTmp\trial-dryrun\CampusGuardTrial`, port 5210, `-SiteName "Test Mall"`.
- Sleep was answered No in advance with `-TurnOffSleep No`, the same answer as N. This tool's
  shell cannot answer a prompt.
- Install, Start, Check, Stop and Remove ran from the new kit (Install) and the installed trial
  folder (the rest), in an elevated shell.

| Step | Result |
|---|---|
| Install | All 9 checks OK in 76 s: Windows 10 Pro build 19045, 64-bit; administrator; 4 cores, 11.8 GB (3 recognition threads); port 5210 free; site name "Test Mall"; new trial folder; kit release `20261211-0709-b9196ca` (commit `b9196ca`) with every file verified; Media Foundation, OpenCV and SQLite load; no CampusGuard program. Then 8 steps: "Power settings left as they are."; the dashboard started once and stopped gracefully. The installed `config\trial\web.json` has `Dashboard.SiteName` = `Test Mall`. This tool's shell also printed PowerShell's own "Preparing modules for first use" progress record. That is not script output. |
| Start-Trial | "CampusGuard is running." in 15 s. |
| Check-Trial | Dashboard answering; both programs running; heartbeat 9 s (OK); cameras online 0 of 0 enabled; 0 people; today 0 recognised, 0 unknown; CPU 2 %; free memory 1.5 GB of 11.8 GB; disk D: 828.6 GB free; the expected "No camera is enabled yet" attention line. |
| Sign-in | A Node helper in the session scratch folder, listening on 127.0.0.1:5266 only. Details below. |
| Pages | Every page answered without an error page, with sidebar "Test Mall" and no "KUST" or "Kohat"; table below. |
| Fonts | Outfit and JetBrains Mono loaded on every page, from this PC only; details below. |
| Logs (counts only) | `web-20261211.log`: 543 lines, 542 INF, 1 WRN, 0 ERR, 0 FTL. `worker-20261211.log`: 33 lines, 32 INF, 1 WRN, 0 ERR, 0 FTL. The two WRN are the expected ones: "No dashboard accounts existed: created administrator", and "No enabled cameras in the registry". The worker log has "Camera seeding is off" and "Connected to EventHub" once each. |
| Stop-Trial | Worker and Web "stopped gracefully" in 3 s. Afterwards: no CampusGuard process, ports 5210 and 5266 free, no `%ProgramData%\CampusGuard`. |
| Remove-Trial (`-ReceiptFolder D:\CGTmp\trial-dryrun`, `-TypedConfirmation DELETE`) | Deleted 890 files, 652.2 MB (683,894,348 bytes), the same file count as TRIAL-2. Folder still exists: no. Programs running: none. Port 5210 free. Power not changed. |
| Receipt | `CampusGuard-trial-removal-20261211-072255.txt`: 987 bytes, 21 lines, all CRLF, pure ASCII. I checked 11 lines word for word against the printed ones: title, date and time, computer, folder, 890 files, size, "Video clips were not recorded", the three checks and the power line. Then deleted. |
| Afterwards | `D:\CGTmp\trial-dryrun` deleted; browser tab closed; helper stopped. No CampusGuard process; nothing listening on 5193, 5194, 5210, 5266, 5291 or 5300. |

### Sign-in

The helper's request log shows each of `/signin1`, `/values`, `/signin2`, `/check` and `/quit`
exactly once. Its console printed only "listening" and the lengths. No password was printed,
stored in a file or typed into a tool call.

1. **First sign-in:** the built-in browser opened the helper's one-shot form, which posts the
   one-time password to `/login-endpoint`. It landed on `/change-password`, and the sidebar
   already read "Test Mall".
2. **Forced password change:** the page fetched the two values from the helper and filled the
   form itself. Only the lengths (20, 24, 24) came back. The page answered "Your password has
   been successfully updated. Signing out...". It then reloaded to `/login` with "Password
   changed. Sign in with your new password.". The one-time file was gone.
3. **Second sign-in:** in the browser with the new password, through the helper's second form.
   It landed on Overview.
4. **The helper's own sign-in:** over HTTP, `POST /login-endpoint` 302 to `/`. Before that,
   signed out, `/` answered 302 to `/login?ReturnUrl=%2F`, and `/login` answered 200 with
   "Test Mall" and no "KUST".

The Web log agrees:
- "Login succeeded for admin." three times;
- the one-time password change;
- "Session of admin ended: password changed." once.

### Pages

- **HTTP:** the server-rendered page from the helper's signed-in session. The status, sidebar,
  KUST and error-page columns come from this. The error-page check looked for the error page's
  own sentences; only `/Error` (the error page itself) has them.
- **Browser:** the page in the built-in browser, signed in, about 3 s after load (4 s for Daily
  reports):
  - the page heading was present and Blazor's error bar (`#blazor-error-ui`) stayed hidden;
  - `document.fonts` listed Outfit and JetBrains Mono as loaded;
  - every resource came from `localhost:5210`;
  - the rendered page held no "KUST" or "Kohat";
  - the page's own menu entry was marked current.

| Page | Address | HTTP | Sidebar | KUST | Browser |
|---|---|---|---|---|---|
| Sign-in (signed out) | `/login` | 200 | Test Mall | no | seen after the password change |
| Overview | `/` | 200 | Test Mall | no | OK |
| Live | `/live` | 200 | Test Mall | no | OK |
| All activity, tab "Latest records" | `/activity` | 200 | Test Mall | no | OK; "All activity" and "Latest records" current |
| All activity, tab "Entry and exit" | `/entry-exit` | 200 | Test Mall | no | OK; "Entry and exit" current |
| All activity, tab "Camera sightings" (Camera Matches) | `/camera-matches` | 200 | Test Mall | no | OK; "Camera sightings" current |
| Alerts | `/alerts` | 200 | Test Mall | no | OK |
| Unknown faces | `/unknowns` | 200 | Test Mall | no | OK |
| Incidents | `/incidents` | 200 | Test Mall | no | OK |
| People | `/persons` | 200 | Test Mall | no | OK |
| Cameras | `/cameras` | 200 | Test Mall | no | OK |
| Daily reports | `/reports` | 200 | Test Mall | no | OK; section 3 |
| Users | `/users` | 200 | Test Mall | no | OK; pager marks garbled (section 3) |
| Audit log | `/audit` | 200 | Test Mall | no | OK; pager marks garbled (section 3) |
| Change password | `/change-password` | 200 | Test Mall | no | OK |
| Sign-in (signed in) | `/login` | 200 | Test Mall | no | not opened |
| Not found (unknown address) | `/trial-3-no-such-page` | 404 | Test Mall | no | not opened |
| Not found page | `/not-found` | 200 | Test Mall | no | not opened |
| Error page | `/Error` | 200 | Test Mall | no | not opened (it is the error page itself) |
| No access page | `/no-access` | 200 | Test Mall | no | not opened |

The pages load 12 stylesheets and scripts. All 12 answered 200 and none contains "KUST" or
"Kohat":
- Bootstrap, `app.css`, the scoped `CampusGuard.Web.styles.css`;
- `campusguard-dashboard-v3.css`, `campusguard-security-template-v1.css`,
  `campusguard-u22-1-theme-fidelity.css`, `campusguard-u23-camera-observations.css`,
  `campusguard-ui1-shell.css`;
- `favicon.png`;
- `ReconnectModal.razor.js`, `blazor.web.js` and `operator-dialogs.js`.

### Fonts

- The `@font-face` rules in `campusguard-ui1-shell.css` point at
  `/fonts/outfit-latin-wght-normal.woff2` and `/fonts/jetbrains-mono-latin-wght-normal.woff2`.
  Both answered 200 with `font/woff2` (32,292 and 40,404 bytes).
- No page asks for a resource from another host. That means no `fonts.googleapis` or
  `fonts.gstatic`, and no `@import` of a remote sheet. The only outside addresses in the 12 files
  are text, not requests:
  - Bootstrap's licence comment and SVG namespace (`getbootstrap.com`, `github.com`, `w3.org`);
  - `blazor.web.js`'s namespace and help links (`w3.org`, `aka.ms`, `learn.microsoft.com`).
- In the browser, every page's resource list held `localhost:5210` only.
- On People, `document.fonts` also lists an "Inter" face as loaded. As in TRIAL-2, that is the
  Outfit file under the older sheets' name (UI-T maps "Inter" to it).

### One console error, as in TRIAL-2

During the whole rehearsal, the browser console showed one error: `Uncaught (in promise)
SyntaxError: Unexpected token '<', "<!DOCTYPE "... is not valid JSON`. The browser marked it
"from an earlier page load".
- It is the same text as TRIAL-2's error, which came with the password change (the session ends
  on purpose, D16). I did not time it this run, so here that is an inference.
- The user sees nothing of it.
- There was no other console error on any page.

## 5. KUST folders, before and after

Metadata only: file count, total bytes and newest write time from the directory listing. No
file was opened.
- **Before:** taken at 02:09:29 UTC, before the old kit was renamed and before the build, so it
  covers the build too.
- **After:** taken at 02:23:15 UTC, after the rehearsal's clean-up.

| Folder | Before | After |
|---|---|---|
| `D:\CampusGuardData` | 33,168 files, 7,882,127,158 bytes, newest 2026-12-08T11:40:40Z | **unchanged** |
| `D:\CampusGuardRuntime` | 634 files, 979,912,129 bytes, newest 2026-12-08T14:02:32Z | **unchanged** |

Both match the TRIAL-1, TRIAL-1b and TRIAL-2 reports. `D:\CGTmp` now holds:
- the new kit;
- the two old kits (section 2);
- untouched: the two rollback folders and the owner's other files (`ui-audit`, `ui-mockups`,
  `ui-t-shots`, `Record-Easy.ps1`, `UI-3a-report.md`).

## 6. Full suite

**Not run in this batch, on the owner's instruction.** P0 ran the full suite at `b9196ca` and
got 2,775 passed, 0 failed. `master`'s tip is `b9196ca`, and the kit is built from exactly that
commit (KIT.json), so step 6 was skipped.

## 7. Standing points

- **Not in this kit: the rest of P0.** The mall will see these, all known from the UI audit:
  - the garbled pager marks on Daily reports, Users and Audit log (section 3);
  - on sign-in, the line "Console Gateway" under the name, and "Invalid credentials" after a
    failed sign-in (D17);
  - the two sign-in browser titles, "CampusGuard AI - Secure Gateway" and "CampusGuard AI - Reset
    Credentials".

  None of them is an invented number. If the owner wants them fixed for the trial, the rest of P0
  must land on `master`, and then the kit must be rebuilt and rehearsed again.
- **The fallback stick.** Copying the kits to the USB sticks is the owner's step. The new kit
  goes on the first stick.
  - Both old kits (`-1915f54` and `-2bd6855`) still open Daily reports on the invented figures.
    A fallback install from either should stay away from that page. The other choice is a second
    copy of the new kit.
  - Install verifies every kit file against KIT.json and RELEASE.json before it changes
    anything, so a bad copy is caught on the mall PC.
  - The old kits do not depend on their folder names (checked above).
- **What the mall sees that is not KUST** (unchanged since TRIAL-2):
  - the sidebar foot "v1.0.0 - NextGenZ" (with a middle dot), from the approved mockup;
  - the Cameras placeholder "e.g. Main Gate ANPR or VC Office" (`Cameras.razor:818`);
  - the "PAKISTAN" strip on plate drawings in All activity (`Activity.razor:608`). It shows only
    with a plate record.
- **Not covered here, as in TRIAL-2:**
  - no camera, enrolment or recognition, because this rehearsal has no camera;
  - the device chips other than "All" stay disabled until a camera is added;
  - the long-name check with the real mall name is still open.
- **The console error** in section 4 is harmless to the user, as in TRIAL-2.
- **Background tasks:** none left. The kit build and the helper both ended. No CampusGuard process
  is running.
- **Sign-in helper:**
  - It lived only in the session scratch folder and listened only on 127.0.0.1:5266.
  - It printed only lengths and request paths. Its page report held statuses, sizes, titles,
    yes/no answers and the Daily reports page's text (an empty trial: no names, no secrets).
  - It was never committed. I delete it with the scratch folder after this commit.
- **Scratch folder:** it holds the helper, its report and request log, and the kit and metadata
  check scripts. I delete it after this commit.
- **Built-in browser:** its profile may still hold a cookie and cached pages for
  `localhost:5210`. They are worthless: the key ring that signed the cookie is deleted, and the
  cached pages show an empty trial with no names.
- **Git:** `ops/trial-3` has one commit, this report, on top of `master` `b9196ca`. Ready to push
  after the owner's gitleaks scan.
