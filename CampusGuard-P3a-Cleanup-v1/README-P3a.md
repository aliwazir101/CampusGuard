# CampusGuard P3a - Remove Dead Template Scaffolding (p3a-cleanup-v1)

## What this removes and why

When the solution was first scaffolded in Visual Studio it came with the
standard .NET sample junk that was never part of CampusGuard. It has sat
in the repo (and in every build) ever since:

- **`/counter` page** (`Counter.razor`) - the template "click me"
  counter. A live route in a security product.
- **`/weather` page** (`Weather.razor`) - the template "demonstrates
  showing data" forecast page. Also a live route.
- **`CampusGuard.API` project** - an entire unused Web API whose only
  endpoint is the sample `GET /weatherforecast` returning random
  numbers. Nothing in the Web app or VisionWorker references it, yet it
  compiles on every build. (Its folder still carries stray
  `FaceRecognition.API.*` files from an old rename, too.)

Leaving `/counter` and `/weather` reachable in a system you are
demoing to KUST is the kind of detail reviewers notice. This package
removes all three cleanly.

## This is a REMOVAL package

Unlike every prior package, this one deletes files rather than adding
them, so the apply script is doubly careful:

- **Hash-guarded.** It verifies the SHA-256 of `Counter.razor`,
  `Weather.razor` and the API's `Program.cs` against the known
  .NET-template content BEFORE deleting anything. If any file was edited
  into something real, it REFUSEs (override with `-Force` only if you
  are certain).
- **Backed up.** Everything removed is copied to
  `_p3a-removed-backup\` first, so rollback is a copy-back.
- **Solution updated.** The `CampusGuard.API` line is removed from
  `CampusGuard.slnx` (idempotent - a second run just SKIPs).

## Verification (already run in the sandbox)

- `dotnet build CampusGuard.slnx` - **0 errors / 0 warnings** after removal
- `dotnet test` - **119/119** (nothing depended on any of it)

## No database changes

None. This is pure scaffolding removal.

## Rollback

Copy the items back out of `_p3a-removed-backup\`, restore the
`<Project Path="CampusGuard.API/CampusGuard.API.csproj" />` line in
`CampusGuard.slnx`, and delete `p3a-cleanup-v1.applied.json`.

## Note on the 12 backup folders

The `_Backups`, `_UIBackups`, `_patch_backups`, etc. folders in the repo
root are a separate cleanup - this package intentionally leaves them
alone, because deleting your own manual backups is a decision only you
should make (and they may be git-ignored already). If you want a
follow-up package that clears them, say so and I will make a guarded one.
