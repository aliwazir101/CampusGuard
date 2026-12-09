# UI-3 Part A handoff (2026-12-09)

A note for whoever continues Part A. Read `UI-3a-plan.md` first: it has the
Step 0 findings and the owner's decisions (a to j). This file says what is
done and what is left.

## State

Branch `ui/ui-3a`, never pushed. Build: 0 warnings, 0 errors.

| Step | Commit | What |
|---|---|---|
| 1 | `5bacbe4` | Plan, design guide, two mockups, two `/activity` wording fixes |
| 2 | `36e9e09` (work in progress) and `e668eb7` | Alerts: reading, guidance, list rules, the evidence query, `AlertsView`, the camera-name fix in both writers, tests |
| 3 | `d2c400e` | The Alerts page, `/alerts?view=delivery`, the shared `EvidencePicture`, tests |
| 4 | this commit | Unknown faces: three DTO fields, `UnknownBoard`, `UnknownsView`, tests |
| 5 | not started | The Unknown faces page |
| 6 | not started | Hand check, fixes, `UI-3a-report.md`, full suite |

The full suite was green after Step 3 (2432 passed, 2 skipped). After Step 4
the Unknown, scope and camera-template tests were run (298 passed), not the
whole suite: run it before the next commit, with nothing else running.

## Step 4: what exists

- `UnknownReviewDto` has three trailing optional fields: `SeenCount`,
  `LastSeenLocal`, `SnapshotExpired` (true only when the retention sweep
  stamped the record and cleared the file name).
- `CampusGuard.Core/Application/Unknowns/UnknownBoard.cs`: `UnknownFilter`
  (status, camera, search, order), counts, `Apply`, `HasRepeatSightings`
  (decision d), `DayTime`, `WhenLine`, `DecisionLine`, `Actions(record,
  canDecide, hasSnapshot)` (decisions e and j), `Dismissable`, `UndoOf`,
  `DoneLine`.
- `CampusGuard.Web/Components/Pages/UnknownsView.cs`: wording, tones, chips,
  role rules, links (`EnrolHref`, `CompareHref`, `IncidentHref`,
  `PersonHref`), `Facts`, and `NoRecordFiles` for the second view
  (`/unknowns?view=files`, administrators only).
- `CampusGuard.Tests/Ui3UnknownsHelpersTests.cs`: 27 tests.

## Step 5: to do

Rebuild `CampusGuard.Web/Components/Pages/Unknowns.razor` (2667 lines today,
LF, with a large `<style>` block) the way `Alerts.razor` was rebuilt:

- Class prefix `unk-`, styles in a new `Unknowns.razor.css`, UI-1 tokens only.
  Add the sheet and the prefix to `Ui2ComponentsTests` (the stylesheet guard
  and `OnlyTheRebuiltPages_UseTheComponents`).
- Gallery tiles with `EvidencePicture Fill="true"`, four status chips with
  counts, the camera choice, the order chips only when
  `UnknownBoard.HasRepeatSightings`, one search box, "Show more".
- The chosen face beside the gallery: picture (face crop or the whole frame),
  facts, the decision line, the note box, the actions from
  `UnknownBoard.Actions`, the quiet links from `UnknownsView.Links`.
- Tick boxes, "Dismiss selected", and Undo for about 10 seconds
  (`UnknownBoard.UndoOf`, then the same commands).
- "Same as someone on record": `SearchPersonsQuery`, then a confirm, then
  `MarkUnknownEnrolledCommand`. No Undo for it.
- The second view for an administrator: files from
  `EventsRepository.GetUnknownSnapshots`, through `UnknownsView.NoRecordFiles`.
  List the folder on the first load, on Refresh and when the view opens, not
  at every 10-second reload.
- A Viewer reads only: `UnknownsView.ReadOnlyLine`, no tick boxes, no actions.
- Reload every 10 seconds, in one place; a failed reload keeps the list.
- Keep the lines `Rec1CameraTemplateUiTests` pins: "Add as template" once,
  within 600 characters after
  `@if (AccessControl.CanManageCameraTemplates(_ctx.Role) &&`, with
  `<CameraTemplateDialog`, `FaceTemplateSourceKinds.Unknown` and
  `Username="@_ctx.Username"`.
- Tests like `Ui3AlertsPageTests`: source contracts, and the page rendered per
  role with its `PageRenderer` (the stock `HtmlRenderer` refuses a page with a
  render mode).

## Step 6: to do

- Hand check with the `/verify` scratch procedure only (port 5291, one scratch
  account per role, a scoped Operator, 375 px, dark theme, no image opened,
  scratch folder deleted). Read computed styles for text and buttons in both
  themes: the older global sheets repaint `p`, `label`, `button` and `select`.
- `docs/ui/UI-3/UI-3a-report.md`, with the later-batch items: who acknowledged
  an alert and when is not stored; a closing note, "false alarm" and "closed
  today" are not stored; repeat sightings of one unknown face are not grouped
  (what grouping would need); the incident link for an unknown face
  (`?unknownId=`) is Part B; the no-record view lists at most the newest 300
  files, whole frames included in that 300.
- Update the step table in `UI-3a-plan.md`, run the full suite, commit.

## Things learned on the way

- The "brief below" that the session message named was not in the message:
  Steps 3 to 6 follow the plan, the design guide and the two mockups.
- Git Bash refuses a very long command: write long files with the Write tool,
  then turn them to CRLF with a short Python command.
- A Razor `foreach` variable must not share its name with a pattern variable
  of an enclosing block (`_selected is { } item`).
- `Alerts.razor.css` was LF and stays LF; `Alerts.razor` was mixed and is
  CRLF now (rewritten whole).
