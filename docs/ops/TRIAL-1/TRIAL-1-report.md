# TRIAL-1 report: the mall trial kit (2026-12-10)

Branch `ops/trial-1`, from `master` `fc64ee4`. Nothing pushed, nothing merged. The owner
scans with gitleaks, pushes and fast-forwards `master`.

## 1. Commits

| SHA | Step | What |
|---|---|---|
| `1a1715f` | 1 | `PathGuard:Root` in both apps and `CameraSettings:SeedCameraTable`, with tests; capabilities `path-guard`, `camera-seed-switch`. |
| `a6d1979` | 2 | `Install-Trial`, `Start-Trial`, `Stop-Trial`, `Check-Trial`, the shared `CampusGuard.Trial.ps1`, `Build-TrialKit.ps1`; `Publish-Release.ps1 -SelfContained`. |
| `9eaee2e` | 3 | `Remove-Trial.ps1` and the deletion confirmation; every trial script refuses a KUST path from the string alone. |
| `9ebb900` | 4a | `deploy/trial/README-TRIAL.md`; Check-Trial warns when not run as administrator. |
| `8b61e18` | 4a2 | Three display fixes found in the first rehearsal (step counter, disk label, alignment in the confirmation). The kit is built from this commit. |
| this commit | 4b | This report. It is the branch tip. |

Build: `dotnet build CampusGuard.slnx` 0 warnings, 0 errors. Full suite, run once at `8b61e18`
with `--blame-hang-timeout 10m`: 2,704 passed, 2 skipped (the opt-in perf harness), 0 failed, 2 min 7 s (`P44` passed).

### Changes to the apps' behaviour (only what section 4 needs)

- `CameraSettings:SeedCameraTable` (default `true` = unchanged). `false` leaves an empty
  `Cameras` table empty: neither the `MultiCamera` list nor the legacy single-camera fallback is
  seeded. The Worker then idles with "No enabled cameras in the registry" and picks up a camera
  added later on `/cameras`.
- `PathGuard:Root` (off unless set = unchanged). When set, the Web and the Worker refuse to start
  (stderr line, exit code 1) if any configured path, or a folder derived from one (Logs, Enroll),
  resolves outside the root. The comparison uses full resolved paths plus a trailing `\`,
  case-insensitively, so `<root>2` does not pass. The apps also refuse a junction or
  symbolic link between the root and a path, and `UsePostgres = true`.
- `deploy/Publish-Release.ps1 -SelfContained` (default unchanged: the pilot keeps
  framework-dependent releases); `RELEASE.json` records `selfContained`.
- No schema change. No other change to the apps.

### The owner's decisions

- **A (no video):** the existing key `RecognitionSettings:ClipsEnabled` turns event clips off. The
  trial `worker.json` sets it to `false`; no code change. Still snapshots stay on, as decided:
  face crops of recognised people (`SaveMatchSnapshots`) and, for unknown faces, the face crop and
  the **whole camera frame** (`SaveUnknownSnapshots`). The paperwork can say "no video"; it should
  also say that still pictures of faces, and whole frames for unknown faces, are kept until
  Remove-Trial deletes them.
- **B (today's counts):** done with plain `COUNT(*)` queries that follow the Overview rules
  (recognised = a match with a person; unknown = no match, without "coverage incomplete"
  reviews; simulated rows excluded; the local day converted to UTC).
- **Camera pick-up:** a camera added, changed or disabled on `/cameras` takes effect **without a
  restart**: the Worker re-reads the camera table every 3 seconds. A test (`Trial1SeedSwitchTests`)
  proves it on a running Worker with seeding off. README-TRIAL says so.
- **One elevated window, and a correction:** each app runs in its own hidden console
  (`CREATE_NO_WINDOW` in `Start-CgChild`), so closing the PowerShell window does **not** stop
  the trial. Both rehearsals show it: the apps kept running after the PowerShell that ran
  Start-Trial had exited. README-TRIAL says to keep the window open for Check and Stop, and that
  closing it does not stop CampusGuard. It does not say "closing it stops the trial".

## 2. The kit

`D:\CGTmp\CampusGuardTrial-kit` (outside the repository), built by
`deploy\trial\Build-TrialKit.ps1 -Ref 8b61e18`. The release is published from a clean clone of
`8b61e18`; the scripts come from the same commit (`git archive`), never from the working tree.
**883 files, 683,358,561 bytes (651.7 MB).**

| Path | Bytes |
|---|---|
| `Install-Trial.ps1` | 16,338 |
| `Start-Trial.ps1` | 5,843 |
| `Stop-Trial.ps1` | 2,568 |
| `Check-Trial.ps1` | 6,906 |
| `Remove-Trial.ps1` | 12,669 |
| `CampusGuard.Trial.ps1` (shared helpers) | 37,037 |
| `README-TRIAL.md` | 10,578 |
| `KIT.json` (commit, release, SHA-256 of every file above and below) | 3,874 |
| `deploy\CampusGuard.Common.ps1`, `Start-CampusGuard.ps1`, `Stop-CampusGuard.ps1`, `Send-CtrlC.ps1`, `New-KeyRing.ps1`, `New-HubKey.ps1`, `Test-Release.ps1` (unchanged, reused) | 99,381 |
| `releases\20261210-1235-8b61e18\RELEASE.json` (SHA-256 of 867 files, capabilities) | 228,051 |
| `releases\20261210-1235-8b61e18\Web\` (594 files, .NET runtime included) | 375,308,617 |
| `releases\20261210-1235-8b61e18\Worker\` (273 files, .NET runtime included) | 307,626,699 |

Release capabilities: `credential-protection, retention-dry-run, service-host, admin-reset,
health-alerts, https-lan, path-guard, camera-seed-switch`; `selfContained: true`.

Content check (Build-TrialKit refuses otherwise, and I checked again): no database, key ring,
hub key, certificate, password or LOGIN file, video, or picture of a person. The only images are
the dashboard's `wwwroot\favicon.png` and the unused `wwwroot\images\entry-exit-campus-map.png`,
both accepted at Step 0. Every secret is generated on the trial PC at install time.

## 3. Rehearsal on this PC

Two full rehearsals, no camera, no face image opened, no firewall rule, service or scheduled
task, the KUST pilot not running. Both used the root `D:\CGTmp\trial-dryrun\CampusGuardTrial`,
port 5210, and answered N to the sleep question. Rehearsal 1 used a kit built from `9ebb900`; it
passed and found the three display bugs fixed in `8b61e18`. Rehearsal 2 used the final kit
(`8b61e18`). Its results:

| Step | Result |
|---|---|
| Install (from the kit) | All 8 checks OK (Windows 10 Pro 19045 64-bit, administrator, 4 cores / 11.8 GB, threads 3, port 5210, folder, kit hashes, Media Foundation + OpenCV + SQLite load, no CampusGuard running). 8 setup steps; the Web started once and stopped gracefully. 76 s. Folder ACL: SYSTEM, Administrators, this user; inheritance off. |
| Start-Trial | "CampusGuard is running." in 16 s (`/healthz` and both programs). The apps kept running after the launching PowerShell exited. |
| Check-Trial | Dashboard answering; both programs running; heartbeat 0 s (OK); **cameras online 0 of 0 enabled**; 0 people; today 0 recognised, 0 unknown; CPU 11 %; 1.7 GB free memory; 830 GB free on D:. |
| Sign-in once | A scratchpad-only helper read the one-time password inside itself (never printed): `POST /login-endpoint` 302 to `/change-password` with the session cookie; `GET /change-password` 200; `GET /` 302 to `/change-password` (password gate). |
| Logs | web: 1 WRN (administrator created, one-time file path), 0 ERR. worker: 1 WRN ("No enabled cameras in the registry"), 0 ERR; "Camera seeding is off"; "Connected to EventHub." |
| Stop-Trial | Worker and Web "stopped gracefully"; no trial process left; port 5210 free. |
| Outside the folder | No `%ProgramData%\CampusGuard`; the profile's Data Protection key folder unchanged (newest 2026-12-03); no new QuestPDF entry in `%TEMP%`; no Event Log entry. |
| Remove-Trial | Started with the working folder inside the trial folder (it moved out by itself). 895 files, 652.2 MB deleted; folder gone; no process; port free; confirmation saved in the dry-run folder, checked (same text as printed, CRLF), then deleted. |
| Afterwards | `D:\CGTmp\trial-dryrun` deleted. No CampusGuard process; nothing listening on 5193, 5194, 5210, 5291 or 5300. |
| KUST folders | Metadata only (file count, total bytes, newest write time), before the first kit build and after the second rehearsal: `D:\CampusGuardData` 33,168 files / 7,882,127,158 bytes / newest 2026-12-08T11:40:40Z, **unchanged**; `D:\CampusGuardRuntime` 634 files / 979,912,129 bytes / newest 2026-12-08T14:02:32Z, **unchanged**. No file was opened. |

The deletion confirmation of rehearsal 2, as printed and saved:

```
CampusGuard trial - deletion confirmation
=========================================
Date and time:   Thursday 10 December 2026, 12:40:00 (local time; 2026-12-10 07:40:00 UTC)
Computer:        DESKTOP-1TKSHJ4
Folder deleted:  D:\CGTmp\trial-dryrun\CampusGuardTrial
Files deleted:   895
Total size:      652.2 MB (683,845,573 bytes)

The folder held the CampusGuard programs and settings, the encryption keys, the
database (people registered, sightings), the enrolment photos, the camera
snapshots and the logs. Video clips were not recorded in this trial.

Checks after deletion:
  Folder still exists:                 no
  CampusGuard trial programs running:  none
  Dashboard port 5210:                 free
Power settings:  Not changed by the trial.

Not covered by this removal: anything saved outside the trial folder, such as
files downloaded or exported with the browser, and the browser's own history
(the dashboard was to be used in an InPrivate window only).
```

## 4. What the owner does on Friday (rehearsal with a real camera)

1. Copy `D:\CGTmp\CampusGuardTrial-kit` to the USB drive (651.7 MB; any file system), ideally to
   two sticks.
2. Rehearse on a PC that does not run the KUST pilot, ideally one like the mall's. On the pilot
   laptop, Install and Start refuse while any CampusGuard program runs. You would have to stop
   the pilot yourself (`Stop-CampusGuard.ps1`) and start it again afterwards.
3. Follow README-TRIAL from the USB stick, word for word: administrator PowerShell,
   `Set-ExecutionPolicy -Scope Process Bypass`, `.\Install-Trial.ps1` (answer the sleep question
   as you will at the mall), `.\Start-Trial.ps1`, Edge InPrivate, sign in as `admin`, change the
   password.
4. Add one real camera with a **read-only** account (Cameras > Register Camera > Network / IP
   camera; the IP address or the RTSP address without credentials; Face recognition only). For
   Dahua the main stream is `rtsp://<ip>:554/cam/realmonitor?channel=1&subtype=0`. Within a
   minute `.\Check-Trial.ps1` should show "Cameras online: 1 of 1 enabled".
5. Enrol one consenting team member from photos on a USB stick, walk past the camera, and
   watch Live / Camera Matches. Check-Trial's "Today" counts should rise. Also enrol one from
   Unknown faces ("Enrol as a new person").
6. Let it run 10 to 15 minutes and read Check-Trial's CPU line. If it stays above about 85 %, plan
   one camera only at the mall.
7. `.\Stop-Trial.ps1`, then `.\Start-Trial.ps1` again (the morning-after path), then
   `.\Stop-Trial.ps1`.
8. Remove with the confirmation on the USB stick
   (`.\Remove-Trial.ps1 -TrialRoot <folder> -ReceiptFolder E:\`) and read it.
9. Before Saturday, find out from the mall: the PC's Windows edition (an "N" edition needs the
   Media Feature Pack and a restart), an administrator account, the cameras' IP addresses and a
   read-only account for each, and whether IT policy (AppLocker, antivirus) blocks programs
   started from a local folder.
10. Correct the paperwork about still pictures (decision A above).

## 5. Risks on an unseen PC, and what the scripts do

| Risk | What happens |
|---|---|
| No .NET on the PC | The release is self-contained (the .NET runtime is in the kit); it needs only the Universal C runtime that Windows 10/11 has. |
| Windows "N" edition (no Media Foundation) | Install checks `mf.dll`, `mfplat.dll`, `mfreadwrite.dll`, then loads OpenCV, its FFmpeg library and SQLite from the kit in a child process; it refuses with the Media Feature Pack instruction. |
| No Visual C++ runtime | Only `onnxruntime.dll` needs it, and only the ANPR shadow loads it; the trial turns that off (`AnprPaddleShadowEnabled = false`). |
| 32-bit Windows or 32-bit PowerShell; Windows older than 1607 | Refused with what to open instead; builds before 19045 only warn. |
| Scripts blocked by execution policy | README: `Set-ExecutionPolicy -Scope Process Bypass`, this window only. |
| Not administrator | Install, Start and Remove refuse with how to open an administrator window; Stop and Check warn. |
| Too little disk space, USB or FAT drive, drive root | Refused (20 GB free on a fixed NTFS drive, a folder, not the kit). The default root is the fixed NTFS drive with the most free space. |
| Weak CPU or little memory | Warnings at install (under 4 cores or 8 GB); `MaxCvThreads` = min(cores - 1, 4); face detection capped at 1280 px; Check-Trial flags CPU above 85 % and memory under 1 GB; README "If recognition is slow". |
| Port 5210 taken; a KUST port | Refused before anything changes; `-Port` chooses another; 5193, 5194, 5300 and 5291 are never used. |
| Another CampusGuard running (the KUST pilot) | Install and Start refuse and never stop it; Stop and Remove touch only programs running from the trial folder. |
| A path outside the trial folder (the repo's default points at the live KUST database) | Every path is written inside the root; Install and Start check it in PowerShell; both apps refuse to start on their own (PathGuard), tested with the repo appsettings. |
| A junction or link inside or above the folder | Install refuses one above the folder; Install and Start refuse one inside; Remove deletes links without following them (tested with a junction to an outside folder). |
| A KUST folder given as the trial folder | Every script refuses it from the path string, before any file system call. |
| Another local user reading face data | The trial folder is restricted to the installing user, Administrators and SYSTEM. |
| Browser cache, downloads, exports | README: InPrivate only, no downloads or exports; the confirmation says what Remove cannot cover. |
| A different Windows user starts or stops the trial | The hub key is protected for the installing user, so Start fails with a reason in Check-Trial. README: the same Windows user throughout. |
| Stop from a non-administrator window | Ctrl+C cannot cross elevation levels; Stop-Trial warns; README: one administrator window. |
| PC sleeps | Install asks to turn sleep off on AC power; Remove restores the recorded values. |
| Restart, Windows Update, power cut, Remote Desktop sign-out | The apps stop; data stays; `.\Start-Trial.ps1` again (README). Pausing Windows Update for the weekend is the team's call. |
| Start fails silently (console mode) | Start-Trial waits up to 60 s for `/healthz` and both programs, prints one plain line, records the reason in `launcher.log`; Check-Trial shows it. |
| Antivirus or IT policy blocks the unsigned programs | Not handled by the scripts: the kit's hashes catch removed or changed files, and Start-Trial reports the failure. Ask the mall's IT on Friday (item 9). |
| Camera offline, Dahua lockout after wrong passwords | Check-Trial counts cameras online; README: `Test-NetConnection`, wait 5 minutes after a lockout, fix on `/cameras` (no restart). |
| Firewall prompt | None expected (the dashboard listens on localhost only); README: do not allow it. |
| Partial install | The marker is written first, so Remove-Trial can remove a half-installed folder. |
| Remove cannot delete a file (a window open in the folder) | It keeps `trial.json` until the end, retries once after `takeown`/`icacls` inside the folder only, and reports "Removal is NOT complete" with what to close; a second run continues. |
| Traces Windows keeps outside the folder | Not removable by the scripts and containing no personal data: Prefetch entries with the two program names, the PowerShell command history (commands and folder paths only). |
| PC clock or time zone wrong | Records and Check-Trial's "Today" use the PC's clock: check it on arrival. |

## 6. Standing points

- **Background tasks.** Three ran in this batch, and none failed: kit build 1 (`9ebb900`, exit 0),
  kit build 2 (`8b61e18`, exit 0, after the first kit was removed), and the full suite
  (exit 0: 2,704 passed, 2 skipped). Foreground failures, all resolved:
  - The two capability-list tests failed after `path-guard` / `camera-seed-switch` were added; their
    expected lists were updated in `1a1715f`.
  - `RecognitionFailureTests.P44_UncommittedMemoryIsBoundedAcrossEpochChurnAndCanDrain` failed once
    under load in a targeted Step 1 run and passed alone (a known load flake; see the suite line
    above).
  - In the Step 1 `/verify` run, a log read hit its 60 s deadline because the Worker held the log
    open. It was re-read with shared access; there was no product impact.
  - The first run of the sign-in helper in rehearsal 1 failed before it sent any request (a
    PowerShell argument-spreading mistake), so no failed sign-in was recorded.
- **No sign-in helper is committed.** The helper lived only in the session's scratchpad; it is
  deleted, and `git ls-files` / `git log --all` hold no such file.
- **Scratch folders deleted.** The Step 1 `/verify` folder
  (`%TEMP%\cg-verify-20261210T115541`), `D:\CGTmp\trial-dryrun` (both rehearsals, with the two
  confirmations) and the test runs' `%TEMP%\CampusGuardTests` folders are gone. What remains on
  purpose: the kit at `D:\CGTmp\CampusGuardTrial-kit`. `D:\CGTmp`'s other entries were not touched.
