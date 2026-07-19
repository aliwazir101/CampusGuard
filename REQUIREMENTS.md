# REQUIREMENTS.md - CampusGuard AI Feature Roadmap

Companion to CLAUDE.md (architecture rules live there; this file says WHAT
to build and in what order). For any AI assistant:

- Work on ONE numbered feature per session. Never start another feature
  without being asked, even if it seems related.
- For any multi-file feature: present a plan (files to create/change, tables
  to add) and wait for approval before editing.
- Every feature ends with: dotnet build CampusGuard.slnx = 0 errors AND
  0 warnings, a list of every file changed, and a git commit.
- Never touch the Users/Login/auth work in progress (Login*, Users*,
  ChangePassword*, Audit*, EventsRepository.cs, CurrentUserScopeService) -
  another assistant (Antigravity) owns it. If a feature needs auth, note
  the dependency and build without it.
- New tables always go into ALL THREE IFaceDatabase implementations
  (see CLAUDE.md). New pages copy the Vehicles.razor/Cameras.razor patterns.
- NEVER invent data (see CLAUDE.md "Hard NOs"). Real queries or honest
  empty states - nothing else.

## Already built - field-proven. Do NOT rebuild or redesign.

- Live face recognition: enroll (folder + dashboard), VIP/Blacklist/Normal/
  Unknown, snapshots, evidence clips, cooldowns, quality gating.
- ANPR: plate detect + OCR, watchlist exact + fuzzy match (min length 6),
  ALL plate reads persisted (owner decision - entry/exit ledger),
  per-camera cooldown, blacklist clips.
- Unified live dashboard (/): faces + vehicles merged, SignalR push
  (configurable EventHubUrl, plate events included) + 3s polling fallback.
- /vehicles, /cameras (DB-backed camera management), /reports (date-range
  + filters + PDF/CSV), basic /attendance, /audit (real audit trail),
  Users/Login (in progress - Antigravity).
- /visitors exists PARTIALLY (real face-enroll hook; visitor list is not
  yet DB-backed) - Feature 5 completes it, do not rebuild from scratch.
- Note: four fabricated pages (AIAnalytics, Incidents, Settings,
  LiveMonitoring) were REMOVED in M16 for showing invented data. The
  "Coming Soon" placeholder links in the nav are intentional and honest;
  whether to keep them for the KUST demo is a product decision, not a
  coding task.

## Feature 0 - settle current state (do this FIRST)

- Run git status. Commit any uncommitted working code with descriptive
  messages (SignalR work, auth work, M16 cleanup) - nothing valuable may
  sit uncommitted.
- Field-test SignalR with the user: stop Web -> exactly one "connection
  lost" warning (not a flood); restart Web -> reconnect within ~5s; show a
  watchlist plate -> instant dashboard push (not the 3s poll).
- Do not start Feature 1 in the same session.

## Tier 1 - build next, in this order

### Feature 1 - Alerts Center (notifications)
Status: missing. Today alerts exist only as dashboard cards + log lines.
Build:
- INotificationChannel abstraction + first concrete channel: Email (SMTP),
  settings in appsettings (host/port/from/to, enabled flag).
- Alert rules (config, not hardcoded): Blacklist face match, Blacklist
  plate hit, camera offline > N minutes. Each rule on/off + recipients.
- Notifications table (all 3 impls): timestamp, rule, subject, channel,
  status (Sent/Failed), error. Page /alerts: rule toggles + sent history.
- Throttle: same rule+subject max once per configurable cooldown (default
  10 min) - a parked blacklist car must not send 200 emails.
Acceptance: blacklist plate shown to camera -> exactly one email arrives ->
row in /alerts history. SMTP down -> status Failed logged, worker keeps
running (never crash the pipeline over a notification).
Out of scope: WhatsApp/SMS (needs a paid provider decision - flag to user,
build the channel interface so it slots in later).

### Feature 2 - Attendance (complete it)
Status: DONE (2026-07-18) - daily handler moved onto GetAccessLogsInRange
(the recent-N window silently lost history), range matrix / range summary /
analytics tabs now show REAL data (the pseudo-hash fake data is gone),
per-person history panel added, Admin range CSV at /attendance-range.csv.
Build on GetAccessLogsInRange: per-person daily attendance from access
logs (first-in / last-out per day), date-range view, per-person history,
Present/Absent summary for a selected day, CSV export. Person list comes
from the enrolled gallery.
Acceptance: select a date range -> every enrolled person shows correct
first/last times matching raw access logs; person with no events shows
Absent.
Out of scope: shift schedules, leave management, biometric devices.

### Feature 3 - System Logs page
Status: missing (Serilog writes to console/files only).
/logs: tail the worker + web log files (paths configurable), level filter
(INF/WRN/ERR), search box, auto-refresh toggle, last N lines (default 500).
Read-only - no log writing, no deletion.
Acceptance: a WRN produced by the worker appears on /logs within one
refresh; filtering to ERR hides it.

### Feature 4 - Incident Management (REAL this time)
Status: a mock page existed and was deleted in M16. Build the real thing:
Incidents table (all 3 impls): CreatedUtc, Title, Category, Status
(Open/Investigating/Closed), Notes, linked event id + type (Face/Plate),
linked clip file. "Create incident" button on dashboard/vehicles event
rows; /incidents page: list, filters by status, detail view with clip
playback, status transitions with timestamped notes.
Acceptance: create incident from a blacklist plate row -> appears in
/incidents with working clip -> close it with a note -> audit trail shows
both transitions.
Out of scope: assignments/escalation chains, email on incident.

## Tier 2 - after Tier 1 is accepted

### Feature 5 - Visitor Management (complete the partial page)
Add a Visitors table (all 3 impls) behind the existing page: pre-register
(name, CNIC/phone optional, expected date, host), today's expected list,
arrived/departed transitions, link an Unknown event to a visitor. Keep the
existing face-enroll hook. No badge printing in v1.

### Feature 6 - Smart Analytics (basic, REAL data only)
/analytics: events per day (14-day trend), events per hour-of-day,
per-camera totals, top blacklist plates/persons - all from existing tables
via range queries. CSS-based bars (no new charting library).

### Feature 7 - Global Search
One search box (name or plate fragment) across access logs + plate events
with date range, results in the shared table style, jump to clip.

## Tier 3 - GATED. Do not start, plan, or scaffold without explicit
## human approval in the session.

- Threat detection (weapon/fire/violence/fall) - requires new trained
  models; a business/procurement decision, not a coding task.
- GPU batching / multi-worker scale-out - hardware decision pending.
- NVR integration - vendor decision pending (KUST).
- Multi-tenant SaaS / billing / Organizations - business-model decision
  pending.
- Mobile app.

If the user asks for any of these, explain the gate and stop.
