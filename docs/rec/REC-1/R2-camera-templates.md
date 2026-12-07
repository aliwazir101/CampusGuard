# REC-1 R2: templates from the deployment camera

Status 2026-12-07: R2a (server, 3c4635d), R2a.1 (fail-closed screening data,
10d6431) and R2b (dashboard) are on `rec/rec-1`.

## What an administrator sees (R2b)

- **Camera Matches** and **Unknown Persons**: an "Add as template" button,
  shown to Admins only (`AccessControl.CanManageCameraTemplates`). The
  server checks the role again on every request; hiding the button is UX.
  Camera Matches offers it for a real (not simulated) event that still has
  its face capture; Unknown Persons for a record that is not enrolled and
  whose snapshot exists.
- **The dialog**: the face, the person (pre-filled from a match, or a
  search), the quality score out of 100, and one message: green (can be
  added), amber (a warning to confirm, or "still updating", which is only
  a wait; R2c) or red (a refusal the admin must fix). A quality refusal lists its
  reasons in plain words. A warning (the face does not look like the
  person's own templates) needs the tick "I confirm this face is ..."
  before Add is enabled. One main button: Add, then Done.
- **Person page**: a "Face templates" card with every template file, an
  origin badge (Photo, Camera, or "Not recorded" for a file added before
  origins were kept or changed outside the dashboard; never guessed), the
  camera, date, quality and who added it. Admins get Remove on a camera
  template, with a confirmation dialog (one main button, Remove). Photo
  templates are not removed here.
- Thumbnails come from `/enrollment-photo/{personId}/{file}`: bare file
  names with an image extension, the person's PersonId folder only, and
  the same scope rule as the first photo (`EvidenceAccess.CanReadPersonPhoto`,
  404 otherwise).
- R2c: before R2c no evidence route sent a cache header. Now all five
  scope-checked routes (`/snapshots`, `/plate-snapshots`, `/clips`, both
  `/enrollment-photo` routes) send `Cache-Control: no-store, no-cache,
  private, max-age=0`, `Pragma: no-cache` and `Expires: 0`, on 404 too
  (`EvidenceEndpoints.WithNoStore`). The Admin-only ANPR tool downloads
  in `Program.cs` are unchanged.

## Refusals name their real cause (owner, R2b item 3)

R2a.1 refuses an add while the screening data is not current. The dialog
now says why, because only an Admin sees it:

| Reason | Message |
|---|---|
| Worker has not finished a load, or the Enroll folder / cached templates changed since | "The gallery is still updating. Try again in a minute. If this stays, check that the VisionWorker is running." |
| A folder is not in the PersonId format and the Worker has not converted it | names the folder; "Check the VisionWorker log for this folder, then rename, merge or remove it." |
| Two folders belong to the same person | names both folders; "Keep one folder and move the photos into it." |
| A photo cannot be read | names `folder/file`; "Close any program that has it open, then try again." |
| The Enroll folder cannot be opened | "Check the Enroll path in the dashboard configuration." |
| The database cannot be read | "Try again." |

Only the first case is a wait: the Worker catches up by itself
(`GalleryScreeningData.IsWaitingForWorker`). The others need someone to act,
so "still updating" would be wrong there. Folder and file names appear in
the dialog only; the audit row keeps the reason code and numbers, never a
name.

## Scaling item: per-check hashing cost (owner, R2b item 4; NOT fixed)

Every Preview and every Add calls `GalleryScreeningData.Read`, which reads
and SHA-256-hashes **every** Enroll file of every person
(`GalleryScanFingerprint.ReadEnrollFiles`) to prove that the Worker's cached
templates match the folder. The person page's template list also hashes the
person's own files. The cost grows with the whole gallery, not with the one
person being changed:

- Pilot today: a few people with a few photos each, so a check is a few
  megabytes read: unnoticeable.
- Campus rollout: for example 5,000 people x 5 templates x ~150 KB is
  about 3.7 GB read and hashed per check: seconds to minutes, on the same
  disk the Worker writes evidence to.

Fix before a large rollout (not now): cache each file's hash by full path,
size and last-write time (UTC), and re-hash only a file whose size or time
changed or that is new; drop entries for files that are gone. The Worker
can keep the same cache for its own fingerprint. Keep the fail-closed rule:
a file that cannot be read is still "unreadable", never "unchanged". A
test should prove that a changed file with the same size and time-stamp
granularity is still caught (or document the accepted risk), and that the
cache never lets an add through on data the load did not see.

## Known limits (unchanged from R2a.1)

- Right after an add, the next add is refused as "still updating" until
  the Worker reloads (about 2 s settle plus the load).
- With the Worker stopped, any change to the Enroll folder keeps adds
  refused until it runs again.
- Pose limits and the quality weights are uncalibrated starting values;
  R3 (evaluation harness) measures them.
