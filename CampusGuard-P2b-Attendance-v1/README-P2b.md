# CampusGuard P2b - Attendance from FORMAL Access Events Only (p2b-attendance-v1)

## The rule (single source of truth: AttendanceRules.cs)

**Presence = a GRANTED formal ACCESS transaction tied to a person**
(card scan / access terminal: `EventClassification = "Access"`,
`Decision = "Grant"`). Camera face sightings are Observations - since P0
they never unlock doors, and since this package they **never count as
attendance** either. Legacy rows default to Observation, so
pre-taxonomy history cannot inflate attendance.

**FirstIn / LastOut are now DIRECTION-aware**: FirstIn is the earliest
granted ENTRY, LastOut the latest granted EXIT. A person who badged in
but never out shows FirstIn with a blank LastOut ("no exit recorded")
and contributes **zero presence-hours** for that day - hours are only
claimed when both ends of the visit were actually recorded. Previously
FirstIn/LastOut were just min/max of ALL camera sightings, so walking
past a camera at 8am and 5pm counted as a 9-hour attended day.

## What changed

1. **GetAttendanceProjection** (daily page): formal-only presence;
   direction-aware FirstIn/LastOut; new `ObservationsCount` on each row
   so the page can honestly show "seen on camera - not counted".
2. **GetAttendanceRange** (matrix / analytics / range CSV): same formal
   filter and direction semantics; open days claim zero hours; the late
   cutoff now aliases `AttendanceRules.LateCutoff`.
3. **GetEntryExitStats** (Entry/Exit KPIs): the recent-1000 buffer is
   replaced with a true 7-day range query - on a busy site the buffer
   could silently drop part of today. "Currently inside" is computed
   over the same bounded window and honestly ages out anyone whose last
   granted entry is older than 7 days with no exit.
4. **Daily CSV** (`/attendance.csv`, raw-SQL path): the SQL now filters
   `EventClassification='Access' AND Decision='Grant'`, splits
   FirstIn (Entry) / LastOut (Exit) by direction, and the header renames
   `FirstSeen,LastSeen,Events` to `FirstIn,LastOut,FormalEvents` so the
   export can never disagree with the Attendance page.
   The range CSV already routed through GetAttendanceRange and is fixed
   automatically.
5. **Attendance page honesty**: a one-line presence definition above the
   daily grid; the misleading "Confidence / N scans" column becomes
   "Events" ("N formal events", or an amber "N camera sightings - not
   counted" note for people seen on camera but never badged in); the
   matrix legend states the rule; "Scans" header in the person history
   panel renamed "Events"; day-cell tooltips handle "no exit recorded".

## Files (8)

Modified (6): GetAttendanceProjection.cs, GetAttendanceRange.cs,
GetEntryExitStats.cs, Attendance.razor, EventsRepository.cs, Program.cs.
New (2): CampusGuard.Core/Application/Attendance/AttendanceRules.cs,
CampusGuard.Tests/AttendanceRulesTests.cs.

## Verification

- `dotnet build CampusGuard.slnx` - 0 errors / 0 warnings
- `dotnet test` - **66/66** (51 existing + 15 new AttendanceRules cases:
  taxonomy filter, direction-aware first/last, entry-only / exit-only /
  empty days, zero-hours rule, 09:15 late boundary)
- End-to-end replay of the edit scripts against pristine baselines:
  6/6 modified files byte-identical to this package.

## No database changes

This package changes how attendance is COMPUTED and LABELED - no schema
changes, no migrations. The daily-CSV SQL references the
EventClassification/Decision columns added by P0, which the apply-order
chain guarantees are present.

## What to expect in the demo

Until real readers/terminals arrive (P1 hardware), formal events come
from the Home page's admin-only RFID simulate. That means: walking past
a camera will show a person as "N camera sightings - not counted", and
only a simulated (or future real) granted card scan marks them Present.
This is the intended, defensible behavior for an official attendance
record - attendance your registrar can stand behind.

## Limitations

- Late cutoff is fixed at 09:15 (AttendanceRules.LateCutoff) - making it
  configurable per institution is future work.
- "Currently inside" ages out after 7 days without an exit (stated in
  the code); a proper presence projection table is P3 territory.
- ObservationsCount is surfaced on the daily view only, not in the
  range matrix.

## Rollback

Restore the `.bak-p2b` files and delete `p2b-attendance-v1.applied.json`
from the repo root.
