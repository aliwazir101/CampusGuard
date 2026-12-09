# UI-3 Part A handoff (2026-12-09)

The session stopped at the usage limit, in the middle of Step 2. Read
`UI-3a-plan.md` first: it has the Step 0 findings and the owner's decisions.

## State

- Branch `ui/ui-3a`. Step 1 is committed (`5bacbe4`).
- Step 2 is half done and committed as work in progress with this note. It
  builds (Core: 0 warnings, 0 errors) but has **no tests yet**.

## Step 2: done

In `CampusGuard.Core/Application/Alerts/`:

- `AlertReading.cs`: `AlertSeverities.Of` (every stored level mapped;
  Warning is Medium, Info is Low, unknown is Medium), `AlertKind`,
  `AlertGroup`, and `AlertReader.Read`, which turns a stored message into a
  title, a plain sentence, facts and Admin-only details. One pattern per
  message the writers produce today; `Scrub` is the fallback.
- `AlertGuidance.cs`: "What to do now" per kind, with a default.
- `AlertBoard.cs`: open count, order, filters, summary line, waiting text,
  timeline, kind labels.

## Step 2: still to do

1. `GetAlertEvidenceQuery(int AlertId, UserScope? Scope)` in a new file
   (decision c). Handler: `GetAlertById`; for a scoped account
   `new RequestScope(database, scope).Alert(id)`; refused or missing returns
   null. Then the linked access log (`GetAccessLogById`, `GetPersonById`,
   `AccessAuthorityProjection.IsRevoked`,
   `ActivityRecordMapper.From(log, person, revoked, cameras)`) or plate event
   (`GetPlateEventById`, `ActivityRecordMapper.From(plate, cameras)`), an
   expired flag (`EvidenceExpiredUtc`), and the incident from
   `GetIncidentByLink(IncidentLinkTypes.Alert, id, "")`.
2. `CampusGuard.Web/Components/Pages/AlertsView.cs` (like `ActivityView.cs`):
   tone per severity (Critical Danger, High Warning, Medium Info, Low
   Device), icon per group, the chip lists (status with counts, severity,
   kind, date), and the actions a role may take (Acknowledge and Create
   incident for Admin and Operator, rule editing and the score for Admin).
3. The source fix for new alerts: the message text uses
   `ActivityDevices.DisplayName(name)`; `AlertSource` keeps the full name.
   Places: `CameraWorker.cs` (camera offline, camera restored, Blacklist
   plate hit; the file has mixed line endings, patch it byte for byte) and
   `RecordAccessEvent.cs` (watchlist, restricted area, both "degraded"
   messages, card/face mismatch).
4. Tests, in a new `Ui3AlertsHelpersTests.cs`: a real stored message of each
   kind (the formats are in the writers named above), every level, order,
   filters, summary, waiting text, timeline, guidance per kind and the
   default, actions by role, the evidence query (in scope, out of scope,
   missing), and that the open number equals `OpenAlertCounter.CountOpen`.
5. Build the solution (0 warnings), run the targeted tests, commit Step 2.

## Steps 3 to 6

Not started. They are described in the brief and in `UI-3a-plan.md`.

## Standing points

- No background task failed. One background test run finished: 181 passed.
- No sign-in helper exists yet, and none is committed.
- No scratch folder was created.
