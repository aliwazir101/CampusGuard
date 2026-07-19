# CampusGuard P2c - Unknown-Person Review Lifecycle (p2c-unknowns-v1)

## What was dead before this package

The `UnknownPersons` table has been in both database schemas since day
one - with a foreign key from `AccessLogs.UnknownPersonId` - but nothing
ever wrote to it:

- The camera worker always passed `UnknownPersonId: null`, so the table
  stayed empty and the FK was meaningless.
- `IFaceDatabase` had **no** unknown-person methods at all.
- The `/unknowns` page was a folder gallery of `unknown_*.jpg` files:
  no dismiss, no flag, no memory of any decision. A dismissed face
  reappeared forever until the 30-day retention policy deleted the jpg -
  and with the jpg, the entire trace of the sighting.
- Enrolling from an unknown snapshot defaulted the new person's
  category to **Blacklist** - a stranger you enroll became blacklisted
  unless you noticed and changed the dropdown.

## What this package does

**One reviewable record per saved unknown sighting.** When the camera
worker saves an unknown-face snapshot it now creates an `UnknownPersons`
row (camera, timestamps, snapshot file) and stamps its Id onto the
access log - lighting up the FK that was always in the schema. Record
creation is best-effort: a database hiccup never drops the sighting
itself.

**A real lifecycle** (pure rules in `UnknownLifecycle`, fully tested):

```
New ──Flag──> Flagged            (suspicious - keep prominent)
New/Flagged ──Dismiss──> Dismissed  (glare, false positive, one-off)
Flagged ──Unflag──> New
Dismissed ──Reopen──> New
any non-Enrolled ──Enroll──> Enrolled
```

Every transition is a command with a policy guard and an audit entry
(`UnknownDismissed`, `UnknownFlagged`, `UnknownUnflagged`,
`UnknownReopened`, `UnknownEnrolled`, target `unknown#<id>`).

**The `/unknowns` page is rebuilt DB-first**: filter pills (New /
Flagged / Dismissed / Enrolled / All) with counts, status badges on
each card, per-status actions, and a **Legacy files** tab for
pre-package snapshots that have no database record. Decisions persist
across restarts, and the review record deliberately **outlives the
jpg**: when retention purges an old snapshot the card shows a
"Snapshot purged" placeholder instead of losing the history. Viewer
role is read-only (banner + hidden actions, and the server re-checks
regardless).

**The enroll loop is closed.** Enrolling from a queue card carries the
record id to the People page; after a successful enrollment the record
is marked **Enrolled** and linked to the new person, whose name then
shows on the card. The dangerous default is fixed: enroll-from-unknown
now pre-selects category **Normal**, not Blacklist.

## Files (8 modified + 4 new)

| File | Change |
| --- | --- |
| Core/Domain/Entities/Entities.cs | UnknownPerson + CameraId, Status, Note, ReviewedBy, ReviewedUtc, EnrolledPersonId; honest doc comment |
| Core/Domain/Persistence/IFaceDatabase.cs | GetUnknownPersons / GetUnknownPersonById / SaveUnknownPerson |
| Infrastructure/Persistence/SqliteFaceDatabase.cs | CREATE + EnsureColumn x6 + the three methods |
| Infrastructure/Persistence/PostgreSqlFaceDatabase.cs | CREATE + ADD COLUMN IF NOT EXISTS x6 + the three methods |
| Infrastructure/Persistence/MockFaceDatabase.cs | In-memory mirror |
| VisionWorker/HostedServices/CameraWorker.cs | Creates the review record per saved snapshot; stamps UnknownPersonId |
| Web/Components/Pages/Unknowns.razor | Full rewrite - review queue + legacy tab |
| Web/Components/Pages/Persons.razor | unknownId param, enrolled-marking hook, Blacklist-default fix |
| Core/Application/Unknowns/UnknownLifecycle.cs | NEW - pure transition rules |
| Core/Application/Unknowns/Queries/GetUnknownReviewQueue.cs | NEW - queue DTO + query |
| Core/Application/Unknowns/Commands/ReviewUnknown.cs | NEW - Dismiss / Flag / Unflag / Reopen / MarkEnrolled |
| CampusGuard.Tests/UnknownLifecycleTests.cs | NEW - 21 transition cases |

## Verification

- `dotnet build CampusGuard.slnx` - **0 errors / 0 warnings**
- `dotnet test` - **87/87** (66 existing + 21 new)
- Edit-script replay against pristine baselines - **8/8 byte-identical**

## Database

No EF migrations - ever. New columns are added automatically on first
run (`EnsureColumn` on SQLite, `ADD COLUMN IF NOT EXISTS` on
PostgreSQL). Existing rows and data are untouched.

## Demo flow (KUST)

1. Walk past the camera as a stranger - a record appears in the review
   queue with status **New** within seconds.
2. Flag it, or dismiss it - restart the app: the decision is still
   there.
3. Enroll one - the People page opens pre-filled with the snapshot;
   after saving, the queue card turns **Enrolled** with the person's
   name.

## Honest limitations

- **One record = one sighting.** The same stranger walking past five
  times creates five records. Automatic re-identification (grouping by
  face embedding) is future work and is not claimed - `SeenCount`
  stays 1.
- No note-input UI yet - the commands accept notes, the page sends
  empty ones.
- The queue is a working set capped at the newest 1000 records
  (AccessLogs remain the full history).
- Legacy-tab files (pre-package snapshots) have no lifecycle - only
  Compare and Enroll.
- Compare/Enroll need the jpg to still exist; purged records can only
  be dismissed/flagged/reopened.

## Rollback

Every replaced file was backed up as `<name>.bak-p2c`. Restore those
and delete `p2c-unknowns-v1.applied.json` from the repo root.
