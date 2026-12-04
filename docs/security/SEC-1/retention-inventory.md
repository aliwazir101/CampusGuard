# CampusGuard evidence / biometric artefact and retention inventory

Read-only analysis of branch `sec/sec-1` (HEAD e937a1b). Nothing was built or run, and no data, runtime or backup folder was read.
Paths are relative to the **data folder** (`Data\`, the folder that holds `facerec.db`), unless marked `<DataRoot>` (the parent of `Data\`) or `<repo>`.
Abbreviations: CW = `CampusGuard.VisionWorker/HostedServices/CameraWorker.cs`, RS = `CampusGuard.VisionWorker/Retention/RetentionService.cs`, SQL = `CampusGuard.Infrastructure/Persistence/SqliteFaceDatabase.cs`, IEF = `CampusGuard.Core/Application/Incidents/IncidentEvidenceFeature.cs`, RecS = `CampusGuard.VisionWorker/Configuration/RecognitionSettings.cs`.

## 1. Retention service and config facts

| Item | Fact | Evidence |
|---|---|---|
| Only retention service | `RetentionService` (BackgroundService), **VisionWorker only**, normal mode only (not `--enroll`) | RS:20; `VisionWorker/Program.cs:311-318` |
| Settings binding | `Retention` section -> `RetentionSettings` | `VisionWorker/Program.cs:168-169`; `RetentionSettings.cs:13` |
| `Retention:Enabled` | code default `true`; false -> logs "Retention is DISABLED ..." and the service returns (no sweep ever) | `RetentionSettings.cs:16`; RS:56-61 |
| `SnapshotRetentionDays` | default 30; applies to `unknown_*`, `match_*` (in `unknown\`) AND `plate_*` (in `plates\`) | `RetentionSettings.cs:21`; RS:112-115 |
| `ClipRetentionDays` | default 30; `clips\*.mp4` | `RetentionSettings.cs:24`; RS:116-117 |
| `SweepIntervalHours` | default 6 | `RetentionSettings.cs:27`; RS:63,79 |
| Clamps | days and hours `Math.Max(1, x)`: 0 or negative means 1 day, not "off" | RS:63,90-91 |
| Fixed guards | startup delay 2 min (RS:22,74); files younger than 10 min are never deleted (RS:23,148,162-166) | |
| Age basis | `FileInfo.LastWriteTimeUtc`, not the timestamp in the name | RS:162 |
| Scope | top-level only (`SearchOption.TopDirectoryOnly`), 3 folders: `unknown\`, `plates\`, `clips\` | RS:49-51,152-153 |
| DB rows | never deleted ("audit-history policy belongs to the institution") | RS:16-17; `RetentionSettings.cs:7-9` |
| Dry-run | **none**: no setting, no report-only mode. The only switch is `Enabled` | `RetentionSettings.cs` (4 properties only) |
| Fail-safe | the sweep is skipped when the DB is unavailable or the holds query throws | RS:96-110 |
| Web app | no Retention binding, no sweep. Web only shows "Snapshot removed by retention" / "PURGED" for missing files | `Web/Program.cs` (no Retention); `Unknowns.razor:188,273,401-408` |
| Worker `appsettings.json` | `Enabled: true, SnapshotRetentionDays: 30, ClipRetentionDays: 30, SweepIntervalHours: 6` | `VisionWorker/appsettings.json:63-68` |
| Web `appsettings*.json` | no Retention section | `Web/appsettings.json`, `appsettings.Development.json` |
| deploy template (pilot) | **`"Retention": { "Enabled": false }`**: the pilot runs with retention OFF, so nothing is ever deleted | `deploy/config/production/worker.json:20-22`; commit b690102 message "retention off" |
| Pilot runtime copy | `D:\CampusGuardRuntime\config\production\worker.json` not read (rules). **UNSURE** whether it still matches the template | `Start-CampusGuard.ps1:63-64` flattens it into the child environment |
| `/verify` scratch runs | `--Retention:Enabled=false` | `.claude/skills/verify/SKILL.md:67,75` |
| Web evidence path resolution | `DashboardSettings.ResolveSnapshotsPath/ClipsPath/PlatesPath` = `Data\unknown`, `Data\clips`, `Data\plates`, same as the worker | `Web/Configuration/DashboardSettings.cs:29-58` |

## 2. Root cause: `review_*` files are never deleted

1. The writer is `CW:1593-1599`. When `face.FireReviewEvent` (gallery coverage incomplete) is set, it calls `SaveMatchSnapshot(..., identity: $"coverage-review-{X}-{Y}", identityVerified: false)`.
2. `SaveMatchSnapshot` names the file `$"{(identityVerified ? "match" : "review")}_{camera}_{utc:yyyyMMdd_HHmmss_fff}_{identity}_{guid:N}.jpg"` (`CW:3721-3722`) and writes it into `_snapshotDir` = `Data\unknown\` (`CW:285-286`, `3716`, `3726` -> `TryWriteFaceSnapshot` `CW:3650-3694`).
3. The sweep of that folder enumerates only two glob patterns: `Prune(_snapshotDir, new[] { "unknown_*.jpg", "match_*.jpg" }, ...)` (**RS:112-113**). `review_*.jpg` matches neither glob, so these files are never even enumerated. No other code deletes files in `unknown\`.
4. This is a category the sweep never wired in, not a folder or hold problem. The docs carry the same omission: RS:12 ("unknown_*, match_*, plate_*"), `RetentionSettings.cs:19`, `Program.cs:315`. The `match_/unknown_` globs date from P3a (d776ea7, 2026-07-19). `review_` arrived in later, unrecorded history (the earliest git commit with it is baseline 14dabdb, 2026-12-03; no patch manifest mentions it).
5. Everything else already treats `review_` as first-class evidence: `FaceSnapshotFiles.IsSupported` accepts it (`Core/Application/Evidence/FaceSnapshotFiles.cs:17-26`), `/snapshots/{name}` serves it, incident holds are created for it (`Tests/GroupedIncidentEvidenceTests.cs:111-126`), and `.gitignore:26` lists it. No test covers the retention globs for `review_`.
6. Content: a face crop with a 25% margin of an unidentified person (`CW:3705-3725`), the same biometric class as `unknown_`. The camera name is in the filename; the identity token is box coordinates, never a name. DB reference: `AccessLogs.SnapshotFile` with `Category = CoverageIncomplete`, `Decision = Review`, `PersonId NULL`, and no `UnknownPersons` row (`CW:1601-1607`). The write is gated by `SaveUnknownSnapshots || SaveMatchSnapshots` (`CW:1597`), both default true (RecS:45,60) and both true in appsettings (lines 13-14).

## 3. Artefact inventory: files

Retention column: "RS:113 (30 d)" means swept by RetentionService with that default. "NONE" means no code ever deletes it.

| # | Artefact | Writer (file:line) | Location / filename pattern | Gate (code default / Worker appsettings) | DB reference | Retention today | DB row on sweep | Hold-aware? |
|---|---|---|---|---|---|---|---|---|
| 1 | Known-match face crop | CW:1616-1625 -> `SaveMatchSnapshot` CW:3696-3736 (name 3721-3722) | `unknown\match_{camera}_{yyyyMMdd_HHmmss_fff}_{PersonDisplayName}_{guid32}.jpg` | `SaveMatchSnapshots` true / true | `AccessLogs.SnapshotFile` | RS:113, `SnapshotRetentionDays` 30 (pilot: OFF) | row kept, dangling name | Yes, if the incident links that AccessLog (`ObservationEvidenceReferences.cs:13-15`). Known matches are not in alert groups, so only a direct AccessLog link holds them |
| 2 | Coverage-review face crop | CW:1593-1599 -> CW:3722 | `unknown\review_{camera}_{ts}_coverage-review-{X}-{Y}_{guid32}.jpg` (legacy: no guid) | `SaveUnknownSnapshots \|\| SaveMatchSnapshots` true / true | `AccessLogs.SnapshotFile` (Category CoverageIncomplete) | **NONE**: glob omission RS:113 | n/a | Holds are created (Review is an alert-group category, `ObservationAlertStore.cs:40`) but never needed |
| 3 | Unknown face crop | CW:1726-1736 -> `SaveSnapshot` CW:3738-3786 (name 3757) | `unknown\unknown_{camera}_{ts}_{guid32}.jpg` | `SaveUnknownSnapshots` true / true | `AccessLogs.SnapshotFile` + `UnknownPersons.BestSnapshotFile` (one row per sighting, CW:1744-1756) | RS:113, 30 d | both rows kept, dangling | Yes via AccessLog/Alert link. UnknownPerson link supported in code (IEF:120-126) but not reachable from the UI |
| 4 | Unknown FULL camera frame | CW:3763-3776; name `UnknownEvidenceFiles.cs:52-68` | `unknown\unknown_full_{camera}_{ts}_{guid32}.jpg` (whole 4 MP frame, all faces in view) | `SaveUnknownFullFrames` true (RecS:52) / not set | none (name derived from crop name) | RS:113 (matches `unknown_*.jpg`), 30 d | n/a | Via AccessLog/Alert only (`ObservationEvidenceReferences.cs:16-18`); UnknownPerson discovery (IEF:120-126) omits it |
| 5 | Face staging temp | CW:3657 (`.face-{guid}.jpg`), deleted in finally CW:3685-3691 | `unknown\.face-{guid32}.jpg` | always | none | NONE (glob does not match); orphans only after a crash | n/a | n/a |
| 6 | Event clips | `ClipService.Trigger` `Clips/ClipService.cs:81-102` (name :97); assembly :104-219 | `clips\{camera}_{yyyyMMdd_HHmmss}_{reason}.mp4`, reason = `unknown` (CW:1729), `coverage-review` (CW:1600), `blacklist` (CW:1629), `plate-blacklist` (CW:3119) | `ClipsEnabled` true, `ClipOnUnknown` **false**, `ClipOnBlacklist` true, `ClipOnPlateBlacklist` true, pre/post 8 s, cooldown 20 s (RecS:107-122,383) / not set | `AccessLogs.ClipFile`, `PlateEvents.ClipFile` | RS:116-117, `ClipRetentionDays` 30 | rows kept, dangling | Face clips: yes via AccessLog. Plate clips: only via a PlateEvent link (no UI path, see section 5) |
| 7 | Clip temp source | ClipService.cs:148-150, deleted :205-218 | `clips\.{name}.{guid}.source.mp4` | as 6 | none | Swept by RS:117 (`*.mp4` also matches dot files) if orphaned | n/a | n/a |
| 8 | ANPR plate crop (consensus event) | CW:3110-3112 -> `CameraWorker.PlateCrops.cs:14-34` (name :24), staged :44, moved :62 | `plates\plate_{yyyyMMdd_HHmmss_fff}_{guid32}.jpg` | `SavePlateCrops` **false in code** (RecS:392) / **true** (`appsettings.json:8`) | `PlateEvents.CropFile` + `CropStatus` ('Available'/'Unavailable'/'Disabled') | RS:114-115, uses `SnapshotRetentionDays` 30 | row kept; `CropStatus` stays 'Available' | Code: yes via PlateEvent link (IEF:128-137). In practice: no UI path creates PlateEvent links |
| 9 | Plate staging temp | PlateCrops.cs:44 | `plates\.plate-{guid32}.jpg` | as 8 | none | NONE (glob) | n/a | n/a |
| 10 | ANPR shadow diagnostic crop (U20.1.1 every-crop shadow / dataset) | CW:2185-2235 -> `SaveShadowDiagnosticCrop` CW:3568-3625 | `anpr-shadow\crops\crop_{camera}_{ts}_crnn-{plate}_paddle-{plate}.jpg` (plate text in name) | `AnprPaddleShadowEveryCropDiagnosticsEnabled` true, `AnprPaddleShadowSaveDiagnosticCrops` true, 1 per 2 s per camera (RecS:336-345) + dataset admission gate / not set | none; referenced (full path) by `crop-shadow-*.jsonl` | **NONE** | n/a | No |
| 11 | ANPR rejected-candidate overlay | CW:2105-2122 -> CW:3503-3566 | `anpr-shadow\rejected\rejected_{camera}_{ts}_{reason}.jpg`: **full camera frame** with a red box | `AnprCandidateSaveRejectedOverlays` true, interval 2.0 s per camera (RecS:210-213) / not set | none (file name only in logs) | **NONE** | n/a | No |
| 12 | ANPR ROI overlay | CW:2063-2074 -> CW:3433-3501 | `anpr-shadow\roi\roi_{camera}_{ts}_{key}.jpg`: **full frame**, once per camera per ROI descriptor per process start | `AnprRoiSaveOverlay` true (RecS:160) / not set | none | **NONE** | n/a | No |
| 13 | Shadow audit JSONL | `Diagnostics/AnprShadowAuditWriter.cs:79-107`; callers CW:3086-3100 (`Write`), CW:2259-2279 (`WriteCrop`) | `anpr-shadow\shadow-YYYYMMDD.jsonl`, `anpr-shadow\crop-shadow-YYYYMMDD.jsonl` (camera, plate texts, crop path) | `AnprPaddleShadowWriteAudit` true (RecS:329) / not set | none | **NONE** | n/a | No |
| 14 | ANPR dataset review ledger (U20 dataset workspace) | `Web/Services/AnprDatasetReviewService.cs:800-833` | `anpr-shadow\reviews\review-ledger.jsonl` (ground-truth plate, reviewer username, notes) | user action on `/anpr-dataset` | none | **NONE** | n/a | No |
| 15 | ANPR dataset export | AnprDatasetReviewService.cs:835-930 (crop copies :896-905) | `anpr-shadow\exports\campusguard-anpr-dataset-{yyyyMMdd-HHmmss-fff}.zip` (`images/crop_*.jpg`, labels.csv, train/validation lists, review ledger) | user action; served at `Web/Program.cs:192` | none | **NONE** | n/a | No |
| 16 | ANPR range benchmark (U20.9) | `Web/Services/AnprRangeBenchmarkService.cs:435-437,598-628,665-667` | `anpr-benchmarks\range-session-ledger.jsonl`, `anpr-benchmarks\exports\*.zip` (readiness.json, distance-summary.csv; text only) | user action | none | **NONE** | n/a | No |
| 17 | Recorded replay harness (U20.8) | `tools/Invoke-AnprRecordedSequenceReplay.ps1:32-38,107` | `<repo>\_anpr_replay_reports\u20-8-recorded-replay-{stamp}.{trx,log,json}`; read by AnprRangeBenchmarkService.cs:746,796-801 | manual script (runs tests) | none | **NONE** (gitignored by `_*/`) | n/a | No |
| 18 | Offline ANPR benchmark CLI | `Diagnostics/AnprBenchmarkRunner.cs:55-58,174-178,287,316` | `<operator folder>\benchmark-output\anpr-benchmark-{stamp}.csv/.summary.json` | `--anpr-benchmark` (manual) | none | **NONE** | n/a | No |
| 19 | Enrollment photos (Web upload) | `Core/Application/Persons/Commands/EnrollPersonWithPhotos.cs:320-345` (`File.WriteAllBytes` :335) | `<DataRoot>\Enroll\person-{id:D8} - {Name}[VIP\|BLACKLIST]\person_{id}_{n}{ext}`; folder from `EnrollmentFolderIdentity.cs:48-55,102-147` | Web path = `DashboardSettings.ResolveEnrollPath` (parent of `Data` + `\Enroll`, `DashboardSettings.cs:38-43`); Worker path = `RecognitionSettings:EnrollPath` | `FaceEmbeddings.SourceFile` (= `person-{id:D8}/{file}`) + `FileSha256` | **NONE** (RS:15 says Enroll is never touched; no person-delete path) | n/a | n/a |
| 20 | Enroll-from-unknown copy | `Web/Components/Pages/Persons.razor:3254-3268` (reads the `unknown_` bytes) -> `EnrollPersonWithPhotosCommand` :3299 -> #19; `MarkUnknownEnrolledCommand` :3328 sets `UnknownPersons.EnrolledPersonId`/Status | same as #19 (`person_{id}_{n}.jpg`) | user action | as #19, plus UnknownPersons status | **NONE** for the copy. The source `unknown_` crop is still swept after 30 d | n/a | n/a |
| 21 | Legacy enroll-from-snapshot | `Core/Application/Persons/Commands/EnrollPerson.cs:103-111` (`File.Copy`) | as #19 | `EnrollPersonCommand` has **no caller in Web** (UNSURE: probably dead code) | AuditLogs | NONE | n/a | n/a |
| 22 | `--enroll` camera capture | `VisionWorker/Enrollment/EnrollmentCapture.cs:165-168` -> `SaveCrop` :338-350 | `Enroll\person-...\person_{id}_{n}_{yyyyMMdd_HHmmss_fff}.jpg` (40% margin crop) | CLI `--enroll` (reads cameras from appsettings) | as #19 | NONE | n/a | n/a |
| 23 | Enrollment "quarantine" | **No code writes one.** Web screening runs BEFORE any write (`EnrollPersonWithPhotos.cs:145-146`) and drops rejected photos in memory. The Worker gallery leaves rejected photos in place and only logs `person-{id}/{file}` (`Infrastructure/AI/OpenCvFaceGallery.cs:87-97`) | `D:\CampusGuardData\Quarantine` (CLAUDE.md) is out-of-band/manual: **UNSURE** origin | n/a | n/a | n/a | n/a | n/a |
| 24 | Liveness / PAD crops | none saved (crops are in-memory; the only `ImEncode` in Infrastructure is enrollment screening, `EnrollmentScreeningService.cs:575`, in-memory) | n/a | n/a | `AccessLogs.LivenessScore/LivenessVerified` | n/a | n/a | n/a |
| 25 | Visitor / card / credential photos, incident attachments | **do not exist**: no photo columns in `Visitors`/`Credentials` (SQL:453-500), no upload in Visitors/Credentials/Incidents. Incidents only reference existing files (`IncidentEvidence`) | n/a | n/a | n/a | n/a | n/a | n/a |
| 26 | Face Compare probe upload | `Persons.razor:2882-2910` (MemoryStream only) | not persisted | n/a | n/a | n/a | n/a | n/a |
| 27 | Worker log | Serilog `VisionWorker/Program.cs:27-37` | `<DataRoot>\Logs\worker-YYYYMMDD.log` (override `CAMPUSGUARD_LOG_DIR`, `Infrastructure/Diagnostics/DiagnosticLogPath.cs:15-50`) | always | none | Serilog `retainedFileCountLimit: 14` (FILE count, `DiagnosticLogPath.DefaultRetentionDays` = 14, `DiagnosticLogPath.cs:7`) | n/a | n/a |
| 28 | Web log | `Infrastructure/Diagnostics/DailyFileLoggerProvider.cs:42-76`; registered `Web/Program.cs:27-33` | `<DataRoot>\Logs\web-YYYYMMDD.log` | always | none | `CleanupOldFiles` > 14 d, **only at provider construction (app start)**, `DailyFileLoggerProvider.cs:28,78-93` | n/a | n/a |
| 29 | Live-data backups | `deploy/Backup-LiveData.ps1:8,18,35` | `D:\CampusGuardData\Backups\<Label>-<stamp>\{Data,Enroll}` (full copy of DB, all evidence and Enroll) | manual | none | **NONE** (no pruning; outside retention; swept files survive here) | n/a | n/a |
| 30 | Legacy plate watchlist import | `VisionWorker/Plates/PlateWatchlistService.cs:220-221` | `Data\PlateWatchlist.json.imported-{yyyyMMdd_HHmmss}` (plates, not biometric) | once | none | NONE | n/a | n/a |

### Logs: biometric paths and names (rows 27-28)
- Person names: CW:1684-1686 (SPOOF SUSPECT), CW:1701-1703 (ALERT [BLACKLIST]), CW:1715-1717 (ALERT [VIP]), CW:1721-1723 (EVENT: {Name}).
- Match snapshot **full path that contains the person's display name**: CW:3728 (`Face evidence snapshot saved: {File}`).
- Unknown crop and full-frame paths: CW:3771-3772, 3778. Clip paths: ClipService.cs:191-199.
- Plate texts: CW:2237-2257 (ANPR CROP SHADOW, which includes crop filenames carrying plate text), CW:3103-3106 (ANPR CONSENSUS). Plate crop name: PlateCrops.cs:26.
- Enroll folder names (contain person names): OpenCvFaceGallery.cs:834-836 (legacy folder migration). Dataset reviewer: AnprDatasetReviewService.cs:826-830.
- Deliberately scrubbed: gallery `RejectInput` logs the person ID plus the file name only (OpenCvFaceGallery.cs:90-96).

## 4. Artefact inventory: DB tables (SQLite schema, SQL:20-513 + stores)

None of these tables has a DELETE anywhere in the code. The complete DELETE list in SQL is: Persons :1133, FaceEmbeddings :1257, WatchlistEntries :2298, Incidents :2539 (create-rollback only, `IncidentFeature.cs:317-320`), IncidentLinks :2614, RestrictedArea* :2910/2937, AccessProfile* :3076-3078/3130-3133, Cameras :3255, Users :3370, UserCameras :3404, UserPersons :3452, Credentials :3968, PlateWatchlist :4135. There is no VACUUM or `auto_vacuum` either.

| Table | Biometric / PII content | File refs | Growth driver | Deletion |
|---|---|---|---|---|
| `FaceEmbeddings` (SQL:53-60) | `Embedding` BLOB, 128-d SFace template (`OpenCvFaceEmbedder.cs:10`); `SourceFile` = `person-{id:D8}/{file}` (OpenCvFaceGallery.cs:214,353); `FileSha256` | Enroll photo | bounded by Enroll photos | `PruneStaleEmbeddings` at gallery load removes rows whose photo vanished or changed (OpenCvFaceGallery.cs:399,849-872). Cascade from FaceProfiles/Persons (FK on, SQL:539), but `DeletePerson` (SQL:1126-1137) **has no caller** |
| `FaceProfiles` (SQL:45-50), `Persons` (SQL:32-42) | name, registration no. | none | per person | never (no delete or deactivate command) |
| `AccessLogs` (SQL:115-133, +EnsureColumn :552-584) | PersonId, Similarity, LivenessScore, camera, time | `SnapshotFile`, `ClipFile` | every face event (30 s cooldown per person per camera) + card scans | **never**; dangling after sweep |
| `RecognitionObservations` (`RecognitionObservationStore.cs:11-15`) | link | none | 1:1 with face AccessLogs | never |
| `UnknownPersons` (SQL:63-74, +:588-598) | review status, notes, `EnrolledPersonId` | `BestSnapshotFile` | **one row per unknown sighting** (CW:1744-1756) | never; dismiss only changes status (`ReviewUnknown.cs:39-60`) |
| `PlateEvents` (SQL:290-299, +:554-558) | plate text, camera, direction | `CropFile`, `CropStatus`, `ClipFile` | ALL plate reads (15 s per-camera cooldown) | never; dangling, `CropStatus` stays 'Available' |
| `PlateObservationReceipts` (`PlateObservationStore.cs:10-15`) | link | none | 1:1 with PlateEvents | never |
| `Alerts` (SQL:196-203) | message text (names/plates) | via AccessLogId | per alert | never |
| `ObservationAlertGroups/Members` (`ObservationAlertStore.cs:17-35`), `ObservationAlertWork` (`ObservationAlertRecoveryStore.cs:12-23`) | links | via AccessLogs | per Unknown/Review observation | never |
| `OutboxMessages` (SQL:281-287) | JSON payloads | none | per outbox message | never (processed rows kept) |
| `NotificationLog` (SQL:384-401), `Notifications` (:271-278), `NotificationDeliveryAttempts` (:403-413) | **`Body`/`Subject` hold person names and plates** (e.g. CW:1705-1711) | none | per notification/attempt | never |
| `AuditLogs` (SQL:442-448) | usernames, `Target` "PersonId X: Name", `Details` with snapshot names (`ReviewUnknown.cs:59-60`, `EnrollPerson.cs:113-119`), every login attempt | snapshot names in text | every admin action/login | never |
| `AccessCorrelations` (SQL:136-158) | card/face correlation | none | per card scan | never (expiry changes state only) |
| `Visitors` (SQL:466-500) | **Name, CNIC, Phone** | none | per visitor | never |
| `IncidentEvidence` / `IncidentLinks` / `IncidentNotes` (SQL:207-269) | hold records | `StorageArea`+`FileName` | per incident | only by Incident cascade (create-rollback) |
| `DeviceHealth` (SQL:169-179) | none | none | upsert `ON CONFLICT(DeviceId)` (SQL:2194-2196), bounded | n/a |

## 5. Evidence holds (`p4b-evidence-hold`, P7 grouped holds)

- Table `IncidentEvidence` (SQL:247-269): `IncidentId` (FK Incidents, ON DELETE CASCADE), `EvidenceType` (Snapshot/Clip/PlateImage), `StorageArea` (`Snapshots`->`unknown\`, `Clips`->`clips\`, `Plates`->`plates\`; IEF:8-17), `FileName`, `SourceType`/`SourceId`, `Status` (`Pending`/`Held`/`Released`, IEF:26-35; "active" = Pending or Held), `Sha256`, `FileSizeBytes`, `HoldReason`, `HeldBy/HeldUtc`, `ReleasedBy/ReleasedUtc/ReleaseReason`, `UNIQUE(IncidentId, StorageArea, FileName)`, index `IX_IncidentEvidence_Active`. Postgres and Mock have parity (`PostgreSqlFaceDatabase.cs:2685`, `MockFaceDatabase.cs:1067`).
- Creation:
  1. `PreserveIncidentEvidenceCommand` (IEF:175-259): discovers files, inspects them through `IIncidentEvidenceFileStore` (Web `Services/IncidentEvidenceFileStore.cs`, Worker `Incidents/WorkerIncidentEvidenceFileStore.cs`), then `Held` with SHA-256 if the file exists, else `Pending`. Called automatically after incident creation (`Incidents.razor:1063-1065`) and from a button (`Incidents.razor:1260`). Writes an IncidentNote and an AuditLog entry.
  2. `IncidentGroupEvidenceStore.Synchronize` (`Infrastructure/Persistence/IncidentGroupEvidenceStore.cs:23-58`): runs inside the alert-admission transaction (`ObservationAlertStore.cs:73,127`) and on link save (SQL:2596). It adds `Pending` holds for every new observation (snapshot, unknown_full_ pair, clip) of an alert group linked to an incident whose status is New/Assigned/Investigating, and never re-activates a Released hold (:55).
  3. `RefreshIncidentEvidenceCommand` (IEF:261-295): Pending -> Held once the file exists.
- Release: `ReleaseIncidentEvidenceCommand` (IEF:297-351). Admin only, reason of 5-500 characters, note and audit. The status becomes Released; the file then becomes eligible for the next sweep.
- Discovery rules (IEF:80-143): AccessLog -> snapshot + `unknown_full_` pair + clip; Alert -> its AccessLog plus every group observation (paged 100); UnknownPerson -> `BestSnapshotFile` only (no full frame); PlateEvent -> crop + clip; Person/Visitor/VehiclePlate/Camera -> nothing. File names are validated by `IncidentEvidencePolicy.IsSafeFile` (IEF:146-164): `unknown_*`, `match_*`, `review_*` (regex), `*.mp4`, `plate_*.jpg`.
- Who checks holds before deleting: **only** `RetentionService`. It loads `GetActiveIncidentEvidenceHolds()` (SQL:2725-2733, `WHERE Status IN ('Pending','Held')`) once per sweep (RS:93-104) and skips any `StorageArea:FileName` match (RS:168-172, key RS:195-196). Nothing else deletes evidence, so there is nothing else to check.
- Gaps:
  - Holds are independent of incident status: Closed/Resolved incidents keep their files forever until an admin releases them.
  - The hold set is a snapshot taken at sweep start, so a hold added mid-sweep is not seen (race, low risk).
  - Holds never cover `anpr-shadow\*`, Enroll, logs or backups (none of those are swept anyway).
  - **Practical reachability:** the only `CreateIncidentCommand` caller (`Incidents.razor:1042-1056`) passes `UnknownPersonId = null` and never a PlateEvent, and `AddIncidentLinkCommand` (`IncidentFeature.cs:680-741`) has no Web caller. Plate alerts are inserted with `AccessLogId NULL` (`PlateObservationStore.cs:52-53`). So **plate crops and plate-blacklist clips cannot be held from the UI today**, and UnknownPerson-only holds (which would also miss `unknown_full_`) cannot happen either.

## 6. Other deletion paths

| Path | What it deletes | Files? |
|---|---|---|
| Unknowns: Dismiss/Flag/Unflag/Reopen/MarkEnrolled (`Core/Application/Unknowns/Commands/ReviewUnknown.cs:7-11,39-60`) | nothing; status, note, reviewer + audit | no |
| Persons page | no delete; "does not merge, delete ..." (`Persons.razor:1487`); no person delete/deactivate command exists | no |
| Clips | no delete endpoint/button (`/clips/{name}` read-only, `Web/Program.cs:273`) | no |
| Cameras delete (`DeleteCamera.cs:21`, `Cameras.razor:5538`) | Cameras row (orphans scope rows and event names) | no |
| Credentials, PlateWatchlist, Users, RestrictedAreas, AccessProfiles | DB rows | no |
| Incident evidence release | status only | no (makes the file sweepable) |
| ANPR dataset page | no delete | no |
| All `File.Delete`/`Delete()` calls in the code: RS:175; ClipService.cs:211 (own temp); PlateCrops.cs:75 and CW:3687 (own staging); DailyFileLoggerProvider.cs:86 (web logs) | | |

## 7. Surprises / risks for retention design

1. **The pilot deletes nothing**: `deploy/config/production/worker.json:20-22` sets `Retention:Enabled=false` (DEP-1, b690102). Every category, including the 30-day snapshot/clip sweep, grows without bound in the pilot. (UNSURE whether the live runtime copy differs.)
2. `review_*` face crops are never deleted, even with retention on (RS:113 glob).
3. Full-frame images that are never swept: `anpr-shadow\rejected\` (a full frame up to every 2 s per camera whenever a candidate is rejected) and `anpr-shadow\roi\`. `unknown_full_` full frames are swept only with retention on. Whether the ANPR pipeline runs on any pilot camera is UNSURE (CLAUDE.md: the `ANPR` camera's Purpose is `Face`).
4. All of `anpr-shadow\` (crops with plate text in names, JSONL audits, review ledger, dataset zip exports with image copies) and `anpr-benchmarks\` have no retention.
5. No retention or delete path at all for Enroll photos, embeddings or Persons (`DeletePerson` is unused). Enroll-from-unknown makes a permanent copy of a 30-day unknown crop.
6. Dangling DB references after a sweep: `AccessLogs.SnapshotFile/ClipFile`, `UnknownPersons.BestSnapshotFile`, `PlateEvents.CropFile` (with `CropStatus` still 'Available'), `PlateEvents.ClipFile`. Clip names are recorded **before** assembly (ClipService.cs:97-101), so a clip skipped for < 5 frames (:125-131) or a failed one dangles from the start.
7. One `SnapshotRetentionDays` key covers face crops, full frames and plate crops, with no per-category days. There is no dry-run. Values of 0 or less are clamped to 1 day.
8. PII in names: `match_` filenames embed the person's display name (CW:3722), and that path is logged (CW:3728). Shadow crop names embed plate text. NotificationLog/Alerts/AuditLogs carry names and grow forever.
9. Logs: the Worker keeps 14 files (count); the Web keeps 14 days but prunes only at startup, so a long-running Web never prunes.
10. Backups (`Backup-LiveData.ps1`) are full biometric copies with no pruning; retention-deleted evidence lives on there.
11. The Web derives the Enroll folder from the DB path (`DashboardSettings.cs:38-43`), while the Worker uses `RecognitionSettings:EnrollPath`; they only agree because the pilot keeps `Enroll` beside `Data`.
12. Doc drift: the `SavePlateCrops` comment says the filename carries the OCR read and score (RecS:384-391); the current name has neither (PlateCrops.cs:24). The code default for `SavePlateCrops` is false, but appsettings sets true.
13. The orphan staging files `.face-*.jpg` and `.plate-*.jpg` are never swept (rare; crash only).
