# UI-3 Part A report (reconstructed)

> The file committed in `befec33` was empty (0 bytes). This text is rebuilt
> from the session's final message in chat on 2026-12-09. The step-by-step
> detail is in `UI-3a-plan.md` (step table filled in) and `UI-3a-handoff.md`.

UI-3 Part A is finished on `ui/ui-3a`, merged to `master` at `befec33`.

- Build: 0 warnings, 0 errors.
- Full suite: 2472 passed, 2 skipped.

## Commits

| Step | Commit | What |
|---|---|---|
| 1 | `5bacbe4` | Plan, design guide, mockups copied, two `/activity` wording fixes |
| 2 (WIP) | `36e9e09` | Alert helpers, work in progress, committed at the usage limit |
| 2 | `e668eb7` | Alerts helpers, the evidence query, the camera-name fix in both writers, tests |
| 3 | `d2c400e` | The Alerts page and its Rules and delivery view |
| 4 | `c8c56c0` | Unknown faces: record count and last time, page rules, tests |
| 5 | `5c13857` | The Unknown faces page: gallery, bulk dismiss, Undo, files with no record |
| 6 | `befec33` | Hand check, two fixes, the report |

The VisionWorker source fix (camera display names in new alert messages) was
covered by the Worker's own tests in Step 2. The Worker was never started.

The continuation session did not receive the brief text. It did Steps 3 to 6
from `UI-3a-plan.md`, `DESIGN-GUIDE.md`, `COMPONENTS.md` and the two mockups.

## Hand check

**Setup:**
- Web only, on a scratch folder under `%TEMP%`, port 5291.
- No live path, camera or port 5194 was touched.
- The folder is deleted, and no process is left.

**Coverage:** both pages, as Admin, a one-camera Operator and a one-camera
Viewer, in the dark and light themes, at 1440 px and 375 px.

**Results:**
- **Scope.** The Operator saw only its own camera's alerts and faces. The
  evidence route answered 404 for the other camera's files and for files
  with no record.
- **Viewer.** Reads Unknown faces without ticks or actions. On `/alerts` it is
  sent to sign-in, as before (fixed in UI-4).
- **Decisions.** These all worked and left the expected audit rows:
  - acknowledge;
  - bulk dismiss with Undo;
  - flag with a note;
  - "Same as someone on record".
- **Phone width.** No sideways scroll, and every target is 40 px or more.

**Fixed in `befec33`:**
- Text boxes on both pages were 37 px high, because an older input rule won.
  They are now 40 px, and a test pins the rule.
- An enrolled face's heading said "Unknown person". It now shows the person's
  name.

## Left as it is

- Inputs keep the older sheets' 13 px text and 7 px corners. This goes to the
  final clean-up batch.
- The top-bar notification panel printed stored camera names with
  `[Group: ...]`. This is fixed in UI-4.
- The files-with-no-record view checks only the newest 300 files, as the old
  page did. It dropped the whole-frame file listing, which comes back in UI-4.

## For a later batch

- **Who acknowledged an alert, and when.** This is not stored, so the page says
  only "Acknowledged".
- **Closing note and "false alarm".** These are in the mockup, but nothing
  stores them, so they are not on the page. They need an additive schema
  (alert resolution, note, who, when).
- **Repeat sightings of an unknown face.** They are not grouped. The count,
  "last seen" and "Seen most often" appear only when some record has a count
  above 1. Grouping is recognition work in the Worker.
- **"Create incident" from a flagged face.** It opens a new case for the
  camera. Linking the face itself (`?unknownId=`) is UI-3 Part B.
