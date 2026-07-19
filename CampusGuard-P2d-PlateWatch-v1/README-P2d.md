# CampusGuard P2d - Plate Watchlist: JSON -> Database (p2d-platewatch-v1)

## The problem this fixes

The ANPR watchlist lived in a hand-edited `PlateWatchlist.json` next to
the database file, and TWO processes touched it:

- The **VisionWorker** read it (with a FileSystemWatcher hot-reload) to
  classify every plate the cameras read.
- The **Web app's** Vehicles page read AND rewrote the whole file on
  every add/remove - from a different process, with no locking.

A save from the web while the worker was mid-reload could hand the
matcher a half-written list; a crash mid-write could lose the file
entirely; and there was no record of WHO added a plate or when. For a
security product, the list that decides "blacklist alarm vs VIP gate"
deserves better than a shared text file.

## What this package does

**One `PlateWatchlist` table, one writer path, one normalizer.**

- New table in both engines (`CREATE TABLE IF NOT EXISTS` - no
  migrations): Plate as typed, PlateKey (normalized, UNIQUE), Category,
  Notes, CreatedBy, CreatedUtc.
- `PlateWatchRules` (Core) is now the ONE place that defines
  normalization and validity - the web commands and the worker service
  both call it, so "LEB-5700", "leb 5700" and "LEB5700" always collapse
  to the same key on both sides. 23 tests pin this.
- The **Vehicles page** talks to the database through
  `AddPlateWatchEntryCommand` / `DeletePlateWatchEntryCommand` /
  `GetPlateWatchQuery`: server-side validation, duplicate detection by
  normalized key, audit entries (`PlateWatchAdded` / `PlateWatchRemoved`),
  an "Added" column (who + when), and proper Viewer read-only treatment
  (form and Remove buttons hidden, plus the existing server-side
  guards).
- The **worker's `PlateWatchlistService`** keeps its entire matching
  brain - exact match, OCR-tolerant fuzzy match, ambiguity skip - and
  only changes its SOURCE: it polls the database (default every 30 s,
  `PlateWatchlistRefreshSeconds`, clamped to >= 5). `StartWatcher` /
  `StopWatcher` keep their names, so `CameraWorker.cs` is untouched.

**One-time migration, then the file retires.** On first run with an
empty table, an existing `PlateWatchlist.json` is imported (invalid
rows skipped with a warning, one `PlateWatchImported` audit entry) and
the file is renamed to `PlateWatchlist.json.imported-<timestamp>` so a
stale copy can never silently disagree with the database again.

## Files (8 modified + 4 new)

| File | Change |
| --- | --- |
| Core/Domain/Entities/Entities.cs | + `PlateWatchEntry` entity |
| Core/Domain/Persistence/IFaceDatabase.cs | + Get/Save/Delete plate-watch methods |
| Infrastructure/Persistence/SqliteFaceDatabase.cs | + table + three methods |
| Infrastructure/Persistence/PostgreSqlFaceDatabase.cs | + table + three methods |
| Infrastructure/Persistence/MockFaceDatabase.cs | + in-memory mirror |
| VisionWorker/Plates/PlateWatchlistService.cs | DB-backed load + poll + one-time JSON import |
| VisionWorker/Configuration/RecognitionSettings.cs | + `PlateWatchlistRefreshSeconds` (30) |
| Web/Components/Pages/Vehicles.razor | Watchlist tab -> mediator; Added column; Viewer read-only |
| Core/Application/Vehicles/PlateWatchRules.cs | NEW - shared normalize/validate |
| Core/Application/Vehicles/Queries/GetPlateWatch.cs | NEW - admin list query |
| Core/Application/Vehicles/Commands/ManagePlateWatch.cs | NEW - add/delete with audits |
| CampusGuard.Tests/PlateWatchRulesTests.cs | NEW - 23 rule cases |

## Verification

- `dotnet build CampusGuard.slnx` - **0 errors / 0 warnings**
- `dotnet test` - **110/110** (87 existing + 23 new)
- Edit-script replay against pristine baselines - **8/8 byte-identical**

## Chain

Five files chain on **p2c-unknowns-v1** (apply P2c first). The other
three baselines are your post-sync tree.

## Demo flow (KUST)

1. Vehicles -> Watchlist Config: add a plate ("CAP-8497", Blacklist,
   "Suspected vehicle"). The Added column shows your username and date.
2. Within 30 seconds the worker log prints the reloaded counts - drive
   the plate past the ANPR camera (or replay a clip): blacklist alarm
   fires, exactly as before.
3. Check the audit log: `PlateWatchAdded` with the normalized key.
4. If an old `PlateWatchlist.json` existed, the worker log shows the
   one-time import and the file now carries an `.imported-*` suffix.

## Honest limitations

- Add/remove only - no in-place edit (remove + re-add covers it; the
  UI never had an edit either).
- Watchlist changes take up to `PlateWatchlistRefreshSeconds` (30 s
  default) to reach the matcher - the old file watcher was
  near-instant but only from the worker's own box; the trade is
  correctness across two processes.
- The import runs only when the table is EMPTY - a JSON file edited
  AFTER the first import is ignored (by design; the log says so).

## Rollback

Every replaced file was backed up as `<name>.bak-p2d`. Restore those
and delete `p2d-platewatch-v1.applied.json` from the repo root. (A
retired `.imported-*` JSON file can simply be renamed back if you ever
roll the worker back too.)
