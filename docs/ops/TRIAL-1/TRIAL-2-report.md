# TRIAL-2 report: the trial kit rebuilt with the UI-T look (2026-12-10)

Branch `ops/trial-2`, from `master` `1915f54`. One commit: this report. Nothing pushed, nothing
merged. The owner scans with gitleaks, pushes and fast-forwards `master`.

I checked the start conditions twice.
- **First check: stopped.** `master` was still at `0cd661b`, and `ui/ui-t` held only Part A
  (`a4b04cb`). Part B was uncommitted in the working tree.
- **After the owner's "go": all met.** `master`, `ui/ui-t` and `origin/master` all at `1915f54`.
  That is TRIAL-1b `0cd661b`, then UI-T A `a4b04cb`, B `cc3d496` and B2 `1915f54`. The tree was
  clean, no CampusGuard program was running, and nothing listened on 5210, 5193 or 5194.

## 1. The kit

`D:\CGTmp\CampusGuardTrial-kit`, built by `deploy\trial\Build-TrialKit.ps1 -Ref 1915f54...`:

| | |
|---|---|
| Commit | `1915f5404ee1fc392f9d489e83be157b5d12e36e` (`master`) |
| Release | `20261210-1853-1915f54`, self-contained |
| Files | 879 |
| Size | 683,340,092 bytes (651.7 MB) |
| Build time | 163 s |
| Capabilities | `credential-protection, retention-dry-run, service-host, admin-reset, health-alerts, https-lan, path-guard, camera-seed-switch` (unchanged) |

I ran the builder plainly, without `*>&1` (the TRIAL-1b lesson). Its "MSBuild server
unavailable" notice appeared and did no harm.

Checked afterwards:
- **KIT.json** (3,874 bytes): product `CampusGuardTrialKit`, the commit above, the release above,
  `selfContained` true, 15 listed files. For every listed file, the size and SHA-256 match
  KIT.json.
- **Scripts match the commit.** Each of the 14 scripts and the README is byte-identical to its
  blob in `1915f54` (`git hash-object` against `git rev-parse 1915f54:<path>`). `deploy\` did not
  change between `2bd6855` and `1915f54`, so they are also the old kit's scripts byte for byte.
  Only the release differs.
- **Release verification:** `Test-CgTrialKit` reports OK with 0 problems. That covers KIT.json,
  no unexpected file, and every release file against `RELEASE.json`. Install verified everything
  again (section 3).
- **Content:** the builder's own check passed. My own scan found no database, key, key ring, hub
  key, certificate, password or sign-in file, picture of a person or video.
  - The only images are the dashboard's own `wwwroot\favicon.png` (1,148 bytes) and
    `wwwroot\images\entry-exit-campus-map.png` (160,223 bytes), the same as in TRIAL-1b. I did
    not open them this time.
  - Other file names that matched the scan are not data: `deploy\New-HubKey.ps1` is a script,
    and the seven ONNX models in `Web\AI` and `Worker\AI` are model weights, as in every
    release.
- **Old kit compared with the new one** (paths inside the release): all 4 fewer files are font
  files in `Web\wwwroot\fonts`. Nothing else differs in name.
  - Removed (8): the Inter and Space Grotesk `.woff2` files and their `OFL-*.txt` licences
    (`.txt`, `.br`, `.gz`).
  - Added (4): `jetbrains-mono-latin-wght-normal.woff2` (40,404 bytes) and `JetBrainsMono-OFL.txt`
    (`.txt`, `.br`, `.gz`).
  - In both kits: `outfit-latin-wght-normal.woff2` (32,292 bytes), `OFL-Outfit.txt` and
    `SOURCES.txt`.
- **KUST byte scan** of all 879 files (any case, ASCII and UTF-16) found 5 files, the same 5 as
  in TRIAL-1b.
  - `CampusGuard.Trial.ps1` (18), `Install-Trial.ps1` (3), `README-TRIAL.md` (1) and
    `Remove-Trial.ps1` (1): the operator-facing text and refusals listed in the TRIAL-1b report,
    section 2.
  - `Web\CampusGuard.Web.dll` (2): the default "KUST Security Operations", shown only when
    `Dashboard:SiteName` is missing. The trial always writes it.

## 2. The old kit

I renamed `D:\CGTmp\CampusGuardTrial-kit` to **`D:\CGTmp\CampusGuardTrial-kit-2bd6855`** before
the build, and did not delete it.
- KIT.json: commit `2bd68552...`, release `20261210-1320-2bd6855`.
- 883 files and 683,362,189 bytes, both before and after the rename.
- `Test-CgTrialKit` on the renamed folder: OK, 0 problems. The kit does not depend on its folder
  name, so it still installs as the fallback on the second USB stick.

## 3. Rehearsal on this PC

The rehearsal used no camera, opened no face image, and made no firewall, service,
scheduled-task or power-setting change. The KUST pilot was not running.
- Root: `D:\CGTmp\trial-dryrun\CampusGuardTrial`, port 5210, `-SiteName "Test Mall"`.
- Sleep was answered No in advance with `-TurnOffSleep No`, the same answer as N. This tool's
  shell cannot answer a prompt.
- Install, Stop and Remove ran from the new kit, in an elevated shell.

| Step | Result |
|---|---|
| Install | All 9 checks OK in 66 s: Windows 10 Pro build 19045, 64-bit; administrator; 4 cores, 11.8 GB (3 recognition threads); port 5210 free; site name "Test Mall"; new trial folder; kit release `20261210-1853-1915f54` (commit `1915f54`) with every file verified; Media Foundation, OpenCV and SQLite load; no CampusGuard program. Then 8 steps: "Power settings left as they are."; the Web started once and stopped gracefully. The installed `config\trial\web.json` has `Dashboard.SiteName` = `Test Mall`. |
| Start-Trial | "CampusGuard is running." in 15 s. |
| Check-Trial | Dashboard answering; both programs running; heartbeat 10 s (OK); cameras online 0 of 0 enabled; 0 people; today 0 recognised, 0 unknown; CPU 23 %; the expected "No camera is enabled yet" attention line. |
| Sign-in | A Node helper in the session scratch folder, listening on 127.0.0.1:5266 only. It read the one-time password and made a new random one in its own memory. Details below. |
| Pages | All 200, with sidebar "Test Mall" and no "KUST" or "Kohat"; table below. |
| Fonts | Outfit and JetBrains Mono loaded on every page, from this PC only; details below. |
| Logs (counts only) | `web-20261210.log`: 486 lines, 485 INF, 1 WRN, 0 ERR, 0 FTL. `worker-20261210.log`: 37 lines, 36 INF, 1 WRN, 0 ERR, 0 FTL. The two WRN are the expected ones: administrator created (with the one-time file path), and no enabled camera in the registry. The worker log has "Camera seeding is off" and "Connected to EventHub." once each. |
| Stop-Trial | Worker and Web "stopped gracefully". Afterwards no CampusGuard process, ports 5210 and 5266 free, and no `%ProgramData%\CampusGuard`. |
| Remove-Trial (`-ReceiptFolder D:\CGTmp\trial-dryrun`, `-TypedConfirmation DELETE`) | Deleted 890 files, 652.2 MB (683,900,036 bytes). Folder still exists: no. Programs running: none. Port 5210 free. Power not changed. TRIAL-1b deleted 894 files; the 4 fewer are the font files. |
| Receipt | `CampusGuard-trial-removal-20261210-190517.txt`: 989 bytes, 21 lines, all CRLF, pure ASCII. 11 lines checked word for word against the printed ones: title, date and time, computer, folder, 890 files, size, "Video clips were not recorded", the three checks and the power line. Then deleted. |
| Afterwards | `D:\CGTmp\trial-dryrun` deleted; browser tab closed; helper stopped. No CampusGuard process; nothing listening on 5193, 5194, 5210, 5266, 5291 or 5300. |

### Sign-in

The helper's request log shows each of `/signin1`, `/values`, `/signin2`, `/check` and `/quit`
exactly once. No password was printed, stored in a file or typed into a tool call.

1. **First sign-in:** the built-in browser opened the helper's one-shot form, which posts the
   one-time password to `/login-endpoint`. It landed on `/change-password`, and the sidebar
   already read "Test Mall".
2. **Forced password change:** the page fetched the two values from the helper and filled the
   form itself. Only the lengths (20, 24, 24) came back. The page answered "Password updated
   successfully. Signing you out..." and reloaded to `/login` with "Password changed. Sign in
   with your new password.". The one-time file was gone.
3. **Second sign-in:** in the browser with the new password, through the helper's second form.
   It landed on Overview.
4. **The helper's own sign-in:** over HTTP, `POST /login-endpoint` 302 to `/`. Signed out
   before that, `/` answered 302 to `/login?ReturnUrl=%2F`.

The Web log agrees:
- "Login succeeded for admin." three times;
- the one-time password change;
- "Session of admin ended: password changed."

### Pages

- **HTTP:** the server-rendered page from the helper's signed-in session (the sign-in page also
  signed out). The status, sidebar and KUST columns come from this.
- **Browser:** the page in the built-in browser, signed in, about 3 s after load:
  - the page heading was present and Blazor's error bar (`#blazor-error-ui`) stayed hidden;
  - `document.fonts` listed Outfit and JetBrains Mono as loaded;
  - every resource came from `localhost:5210`;
  - the rendered page held no "KUST" or "Kohat".

| Page | Address | HTTP | Sidebar | KUST | Browser |
|---|---|---|---|---|---|
| Sign-in (signed out) | `/login` | 200 | Test Mall | no | seen after the password change |
| Overview | `/` | 200 | Test Mall | no | OK |
| Live | `/live` | 200 | Test Mall | no | OK |
| All activity, tab "Latest records" | `/activity` | 200 | Test Mall | no | OK; chips below |
| All activity, tab "Entry and exit" | `/entry-exit` | 200 (browser) | Test Mall | no | OK |
| All activity, tab "Camera sightings" (Camera Matches) | `/camera-matches` | 200 | Test Mall | no | OK |
| Alerts | `/alerts` | 200 | Test Mall | no | OK |
| Unknown faces | `/unknowns` | 200 | Test Mall | no | OK |
| Incidents | `/incidents` | 200 | Test Mall | no | OK |
| People | `/persons` | 200 | Test Mall | no | OK |
| Cameras | `/cameras` | 200 | Test Mall | no | OK |
| Change password | `/change-password` | 200 | Test Mall | no | OK |
| Sign-in (signed in) | `/login` | 200 | Test Mall | no | not opened |
| Not found (unknown address) | `/trial-2-no-such-page` | 404 | Test Mall | no | not opened |
| Not found page | `/not-found` | 200 | Test Mall | no | not opened |
| Error page | `/Error` | 200 | Test Mall | no | not opened (it is the error page itself) |
| No access page | `/no-access` | 200 | Test Mall | no | not opened |

All activity has three tabs in its own sub-menu, and each one marks itself as current. On
`/activity` I clicked every enabled chip:
- View "Cards" and "Compact", and Devices "All": each became pressed, and the error bar stayed
  hidden.
- "Cameras", "Face terminals", "ANPR" and "Card readers" were disabled with "none connected yet".
  That is right for a trial with no device.

Afterwards I set the page back to Cards / All. The helper did not fetch `/entry-exit`; the
browser's navigation entry gave 200.

The pages load 12 stylesheets and scripts. All 12 answered 200 and none contains "KUST" or
"Kohat": Bootstrap, `app.css`, the scoped `CampusGuard.Web.styles.css`,
`campusguard-dashboard-v3.css`, `favicon.png`, `campusguard-security-template-v1.css`,
`campusguard-u22-1-theme-fidelity.css`, `campusguard-u23-camera-observations.css`,
`campusguard-ui1-shell.css`, `ReconnectModal.razor.js`, `blazor.web.js` and
`operator-dialogs.js`.

### Fonts

- The `@font-face` rules in `campusguard-ui1-shell.css` point at `/fonts/outfit-latin-wght-normal.woff2`
  and `/fonts/jetbrains-mono-latin-wght-normal.woff2`. Both answered 200 with `font/woff2`
  (32,292 and 40,404 bytes).
- No page and none of the 12 stylesheets and scripts refers to another host: no `http(s)://`
  outside `localhost:5210`, no `fonts.googleapis` or `fonts.gstatic`, no `@import` of a remote
  sheet.
- In the browser, every page's resource list held `localhost:5210` only.
- The older pages' sheets (People, Cameras, Camera Matches, Entry and exit, Change password)
  still ask for "Inter". UI-T maps the names "Inter" and "Space Grotesk" to the Outfit file, so
  that text is drawn in Outfit as well. On People, `document.fonts` lists the "Inter" face as
  loaded; that face is the Outfit file under another name.

### One console error, on the password change

During the whole rehearsal, the browser console showed one error: `Uncaught (in promise)
SyntaxError: Unexpected token '<', "<!DOCTYPE "... is not valid JSON`.
- **When:** on the change-password page load, between the first sign-in (19:01:39 local) and
  the reload to sign-in (19:02:02). The Web log has "Session of admin ended: password changed."
  at 19:01:50, inside that window.
- **Likely cause:** none of our page scripts parses JSON (no `.json()` or `JSON.parse` in
  `wwwroot` or the `.razor` files). So it is most likely Blazor's own reconnect: after the
  session ended on purpose (D16), it asked the server and got the sign-in page back. This is an
  inference, not proven.
- **What the user sees:** nothing. The page showed its success line and then reloaded to sign-in
  as designed.
- **No other errors:** the browser console had no other error on any page.

## 4. KUST folders, before and after

Metadata only: file count, total bytes and newest write time from the directory listing. No
file was opened.
- **Before:** taken at 13:52:50 UTC, before the old kit was moved and before the build, so it
  covers the build too.
- **After:** taken at 14:05:38 UTC, after the rehearsal's clean-up.

| Folder | Before | After |
|---|---|---|
| `D:\CampusGuardData` | 33,168 files, 7,882,127,158 bytes, newest 2026-12-08T11:40:40Z | **unchanged** |
| `D:\CampusGuardRuntime` | 634 files, 979,912,129 bytes, newest 2026-12-08T14:02:32Z | **unchanged** |

Both match the TRIAL-1 and TRIAL-1b reports. `D:\CGTmp` now holds the new kit, the old kit
under its new name and, untouched, the two rollback folders and the owner's other files
(`ui-mockups`, `ui-t-shots`, `Record-Easy.ps1`, `UI-3a-report.md`).

## 5. Full suite

Run once at `1915f54` (`dotnet test CampusGuard.Tests --blame-hang-timeout 10m`), after the
rehearsal, with nothing else running. The tree was clean and identical to `master`:

**2,772 passed, 2 skipped (the opt-in perf harness), 0 failed, 2 min 42 s.** The build inside
the run printed no warning and no error.

## 6. Standing points

- **Background tasks:** none left. The kit build, the helper and the suite all ended. No
  CampusGuard process is running.
- **Sign-in helper:** it lived only in the session scratch folder and listened only on
  127.0.0.1:5266. It printed only lengths and request paths, and its page report held statuses,
  sizes, titles and yes/no answers, no page bodies and no secrets. It was never committed, and I
  delete it with the scratch folder after this commit.
- **Scratch folder:** it holds the helper, its report, the kit and metadata check scripts and
  notes, and the suite log. I delete it after this commit. The tests' own
  `%TEMP%\CampusGuardTests` runs clean up after themselves.
- **Built-in browser:** its profile may still hold a cookie and cached pages for
  `localhost:5210`. They are worthless: the key ring that signed the cookie is deleted, and the
  cached pages show an empty trial with no names.
- **USB sticks:** copying the kits to the sticks is the owner's step. The new kit goes on the
  first stick and `CampusGuardTrial-kit-2bd6855` on the second. Install verifies every kit file
  against KIT.json and RELEASE.json before it changes anything, so a bad copy is caught on the
  mall PC. The old kit can keep its new folder name (checked above).
- **What the mall sees that is not KUST:**
  - The sidebar foot reads "v1.0.0 - NextGenZ" (with a middle dot) on every page, sign-in
    included. It comes from the approved mockup and is described in `docs/ui/NAVIGATION.md` and
    the UI-T report. I mention it only because the mall will read it.
  - The sign-in hint is now "Enter your login ID." (UI-T B2), so TRIAL-1b's "university or
    organization" note is closed.
  - Still as TRIAL-1b noted: the Cameras placeholder "e.g. Main Gate ANPR or VC Office"
    (`Cameras.razor:818`), and the "PAKISTAN" strip on plate drawings in All activity
    (`Activity.razor:608`; it shows only with a plate record, so not in a face-only trial).
- **Not covered here, as in TRIAL-1b:**
  - No camera, enrolment or recognition, because this rehearsal has no camera.
  - The device chips other than "All" stay disabled until a camera is added. With a camera at
    the mall, "Cameras" becomes clickable; that was not seen here.
  - The long-name check for the real mall name is still for Friday's rehearsal.
- **The console error** in section 3 is harmless to the user. Whether the reconnect could stay
  quiet after a password change is a question for a later UI batch, not for the trial.
- **Git:** `ops/trial-2` has one commit, this report, on top of `master` `1915f54`. Ready to push
  after the owner's gitleaks scan.
