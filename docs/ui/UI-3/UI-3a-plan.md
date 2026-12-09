# UI-3 Part A plan: Alerts and Unknown faces

Branch `ui/ui-3a`, from `master` at `5257ab3` (UI-2 included). This file holds
the Step 0 findings and the owner's decisions of 2026-12-09, so that a later
session can continue without reading the two old pages again.

## Steps

| Step | What | State |
|---|---|---|
| 1 | This plan, the two mockups, `DESIGN-GUIDE.md`, the two UI-2 wording fixes | `5bacbe4` |
| 2 | Alerts: pure helpers and tests | `36e9e09`, `e668eb7` |
| 3 | Alerts page and the Rules and delivery view | `d2c400e` |
| 4 | Unknown faces: DTO fields, pure helpers and tests | `c8c56c0` |
| 5 | Unknown faces page, bulk dismiss, Undo, the no-record view | `5c13857` |
| 6 | Hand check, fixes, `UI-3a-report.md`, full suite | done: see `UI-3a-report.md` |

One commit per step. Never push. If the context passes 80 %, stop at the next
commit and write `UI-3a-handoff.md`.

## Decisions (owner, 2026-12-09)

a. Summary line: "3 open · 1 critical · oldest has waited 41 min". Open means
   not acknowledged, the same rule as `OpenAlertCounter.CountOpen`.

b. The timeline says "Acknowledged" only. Who and when is not stored on the
   alert; storing it goes into the later-batch proposal in the report.

c. One new read-only query, run once when an alert is selected, built from
   existing database methods. Its scope check is the rule
   `AcknowledgeAlertCommand` uses (`RequestScope.Alert(id)`). A refused or
   missing record shows a calm "not available" state, never an error.

d. `SeenCount` and `LastSeenLocal` go into `UnknownReviewDto`. The count, the
   time range and the "Seen most often" order are shown only when some record
   has a count above 1. The report carries a recognition backlog item: repeat
   sightings of one unknown face are not grouped today, and what grouping
   would need.

e. Keep every function. Flagged: Enrol stays as a secondary action.
   Dismissed: Reopen, plus Enrol as a secondary action.

f. Everyone sees a plain sentence built from the alert kind. It keeps every
   useful fact of the stored message (person name, plate text, camera display
   name, zone). Raw scores, distances and internal ids go to the Admin
   details block only. A test uses a real stored message of each kind.

g. "In incident INC-..." from `GetAlertIncidentContextQuery`. The page makes
   no "evidence preserved" claim.

h. Every stored level is mapped explicitly (Critical, High, Medium, Low, and
   Warning to Medium, Info to Low), with a test and a safe default.

i. `ActivityFeedDto.OutsideScopeDevices` (trailing, optional) carries the
   device kinds that exist only outside the account's scope.

j. Flagged: "Create incident" goes to `/incidents?cameraId=<camera>` with the
   help text "Opens a new case for this camera". Linking the record itself
   (`?unknownId=`) is a Part B item; `CreateIncidentCommand` already takes
   `UnknownPersonId`.

## Every function of `/alerts` today, and where it goes

The page is for Admin and Operator only (`[Authorize(Roles = "Admin,Operator")]`).
A Viewer cannot open it.

| Today | New design |
|---|---|
| Header: connection status, last updated, Refresh | PageHeader; Refresh stays; last updated is one quiet line |
| 6 KPI tiles | The summary line; the failed-delivery count sits on the "Rules and delivery" button |
| Inner tabs Live Alerts / Notification Rules / Delivery History | Main view, and `/alerts?view=delivery` |
| Search (message, source, type, title) | Search box, same fields |
| Severity, Status, Alert Type selects | FilterChips: status (default Open), severity, kind |
| Source select | Folded into search |
| Date: Today, Last 24 hours, 7 days, All loaded | Chips Today, 7 days, All loaded (Last 24 hours dropped) |
| Reset | Kept |
| Newest first, 7 per page, Previous/Next | Not acknowledged, then severity, then longest waiting; "Show more" |
| Detail with 3 inner tabs | One panel: evidence, how sure, facts, what happened, what to do |
| Observation group list (`AlertObservationList`) | Kept, inside "What happened" |
| Acknowledge, then `OpenAlerts.RefreshAsync()` | Kept: same command, same actor |
| Create Incident (`/incidents?alertId=`) | Kept; "Open incident INC-..." when one exists |
| Related Event (`/camera-matches`) | Kept as "Open the related record" |
| Full Details modal | Removed: the panel shows all of it |
| Rules: Edit (recipients, cooldown, threshold), Enable/Disable, Admin only | Delivery view, same permissions |
| Delivery history: search, 4 filters, paging, View Details | Delivery view. No retry exists today; none is added |
| 10 s polling, toasts, load error with Retry | Kept |

## Every function of `/unknowns` today, and where it goes

No page-level role attribute: any signed-in role opens it. A Viewer reads only.

| Today | New design |
|---|---|
| Viewer banner, error bar, Refresh Queue | No-permission line, error state, Refresh |
| Tabs Review Queue / Legacy Files | Main view; a quiet Admin-only header button opens the no-record view |
| 5 KPI buttons (with Total) | 4 chips with counts |
| Search (record no., camera, status, reviewer, enrolled person) | One search box, same fields |
| List, 10 per page | Gallery tiles |
| Flag, Remove Flag, Dismiss, Reopen (no note sent today) | Same commands, with the note box |
| Enroll Person (any status but Enrolled, snapshot present) | Kept on New, Flagged and Dismissed (decision e) |
| Compare Face (`/persons?tab=compare&prefill=`) | Kept for Admin and Operator; hidden from a Viewer, whom Persons refuses anyway |
| Add as template (Admin, `CameraTemplateDialog`) | Kept, Admin only |
| Face Crop / Full Frame | Kept in the panel |
| Open Person (Enrolled), Camera Matches | Kept as links |
| Legacy view: search, paging, Enroll, Compare | Second view, Admin only |
| Reload every 5 s | Every 10 s |

## Findings

**Alert sources.** Watchlist face (Blacklist High, VIP Medium); restricted
area violation, identity review (grouped observations) and enforcement
degraded; access configuration degraded; card/face mismatch; invalid
credential (the source is the reader); Blacklist plate hit (carries
`PlateEventId`); enrolment screening (photo matches another person, gallery
conflicts, levels "Critical" or "Warning"); camera offline and restored;
Vision Worker not responding and restored; dashboard unreachable and
restored; recognition health notice. `SpoofAttempt` is a notification rule
with no alert row.

**The cut camera name** is made at display time. `AlertTitle` in the old page
cut the message at its first `:`; camera names contain `:` inside
`[Group: ...]`, and messages such as `Camera '<name>' offline: ...` put the
name first. Fix: new alerts write `ActivityDevices.DisplayName(name)` in the
message (`AlertSource` keeps the full name, so scope, grouping and health
episode keys are unchanged); stored alerts are cleaned by a pure helper.

**Enrolled photo.** `/enrollment-photo/{personId}` serves it and checks
scope, but `AlertDto` has no person id; the new query (decision c) supplies it.

**Person picker.** `MarkUnknownEnrolledCommand` has none; only
`Persons.razor` sends it, after a new enrolment. The new picker uses
`SearchPersonsQuery` (as `CameraTemplateDialog` does), then a confirm, then
the command. It links the record to the person and changes no photo.

**Incident link.** `/incidents` accepts `alertId`, `accessLogId`,
`personId`, `cameraId`, `incidentId`. No unknown-face link (decision j).

**Not stored today.** Who acknowledged an alert and when (audit log only);
a closing note, "false alarm", "closed today" (section 6 of the brief).
`UnknownPerson.SeenCount` is always 1 and `LastSeenUtc` equals `FirstSeenUtc`.

## Tests that pin these pages

- `Sec1AuditTests`: `new AcknowledgeAlertCommand(alert.Id, actor.Username)`
  and `new SaveAlertRuleCommand(rule, actor.Username)` in `Alerts.razor`.
  Keep these lines.
- `Sec1AuthorizationTests`:
  `_canEditRules = (await ScopeService.GetAsync()).IsAdmin;`. Keep.
- `Ui1ShellContractTests`: one `await OpenAlerts.RefreshAsync();` after the
  acknowledge command, and two `new GetRecentAlertsQuery(100, ` in the page.
  The new page loads in one place: the count becomes one.
- `Rec1CameraTemplateUiTests`: "Add as template" once in `Unknowns.razor`,
  within 600 characters after
  `@if (AccessControl.CanManageCameraTemplates(_ctx.Role) &&`, with
  `<CameraTemplateDialog`, `FaceTemplateSourceKinds.Unknown` and
  `Username="@_ctx.Username"`. Keep.
- `ReviewEvidenceRetrievalTests`, `UnknownAlertGroupingLifecycleTests`:
  render `AlertObservationList`. The component stays.
- `Ui2ActivityPageTests`, `Ui2ActivityFeedTests`: changed in Step 1 for the
  two wording fixes.

## Working notes

- New files are CRLF. `Alerts.razor` is mixed today and is rewritten whole.
  Check `git ls-files --eol` after every edit.
- Component rules are in `docs/ui/COMPONENTS.md`: `uic-` classes, no colour
  in a component stylesheet, and the words the old global sheets repaint
  ("card", "panel", "title", "top", "active", "danger" ...) are avoided in
  class names.
- Hand check: `/verify` scratch procedure, a port other than 5193 and 5194,
  one scratch account per role, no image opened, scratch folder deleted.
