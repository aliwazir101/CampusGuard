# SEC-1 Phase A: camera credential inventory (master e937a1b)

No secret values were read. The code was traced only; no DB, runtime or data folder was opened.

## Where the credential lives today
| # | Location | file:line | Kind | Notes |
|---|---|---|---|---|
| 1 | `Cameras.Source` (SQLite) | Infrastructure/Persistence/SqliteFaceDatabase.cs:305 | storage | `Source TEXT NOT NULL`, full URL incl. `user:pass@` |
| 2 | `Cameras.Source` (Postgres) | PostgreSqlFaceDatabase.cs:360 | storage | `VARCHAR(255)`: too short for a protected whole URL |
| 3 | Mock store | MockFaceDatabase.cs:144-145, 1257 | storage | seeds have no userinfo |
| 4 | `CameraDevice.Source` | Core/Domain/Entities/Entities.cs:467 | model | carried through every `GetCameras()` caller (about 30 in Core/Web) |
| 5 | `CameraDto.Source` | Core/Application/Cameras/Queries/GetCameras.cs:9,37 | UI model | full URL handed to 9 Web pages: Cameras, Home, Incidents, Reports, RestrictedAreas, Users, AnprReadiness, CameraMatches; plus direct `Database.GetCameras()` in CameraMatches, SystemHealth, Visitors |
| 6 | `CameraSettings.Source`, `CameraSettings.Cameras[].Source` | VisionWorker/Configuration/CameraSettings.cs:8, CameraConfig.cs:19 | config | appsettings seed (repo: `0`), plain text if anyone puts a URL there |
| 7 | `CameraSettings:LiveHttpSources` | CLAUDE.md, CameraWorker.cs:1077, EnrollmentCapture.cs:88 | config | exact-URL match: an HTTP camera with userinfo forces the credential into config |
| 8 | Backups / archive copies of facerec.db | deploy/Backup-LiveData.ps1, D:\CampusGuardData\Backups, Archive\patch-backups-sensitive | copies | CLAUDE.md: the sensitive archive copies still hold unredacted `Source` |

## Write paths
| Path | file:line | Note |
|---|---|---|
| SaveCameraCommandHandler | Core/Application/Cameras/Commands/SaveCamera.cs:57-72 | `Source = dto.Source.Trim()`; audit `CameraCreated`/`CameraUpdated` (Details: purpose, direction, enabled only) |
| Sqlite SaveCamera | SqliteFaceDatabase.cs:3212-3225 | parameterized UPDATE/INSERT |
| Postgres SaveCamera | PostgreSqlFaceDatabase.cs:3166-3180 | same |
| Mock SaveCamera | MockFaceDatabase.cs:1257 | same |
| Worker seed from appsettings | VisionWorker/HostedServices/CameraWorker.cs:~958-963 | calls `_database.SaveCamera` directly, bypassing the command |
| Cameras wizard save | Web/Components/Pages/Cameras.razor:5486-5489 | `BuildEffectiveSource()` (5055) re-inserts the user:pass, escaped (5001-5048) |
| Cameras enable toggle | Cameras.razor:5515 | re-saves the whole DTO (`cam with { Enabled = ... }`): round-trips the full Source |
| ONVIF discovery | Cameras.razor:5739-5763 | stream URI + typed ONVIF password combined into the source |

## Read / connect paths (where plaintext must exist in memory)
| Path | file:line |
|---|---|
| Worker registry -> CameraConfig | CameraWorker.cs:1053-1057 (`ToConfig`) |
| Worker connect | CameraWorker.cs:1138 `adapter.ConnectAsync(cam.Source)` |
| Restart detection | CameraRuntimeConfiguration.cs:36-39 (Source compare: a password change restarts the pipeline) |
| Seed runtime key | CameraRuntimeConfiguration.cs:20 `seed:{Name}|{Source}` (in memory; ObservationAlertPolicy.cs:15-19 refuses to persist seed keys) |
| Enroll mode connect | VisionWorker/Enrollment/EnrollmentCapture.cs:99 |
| Web stream test | Cameras.razor:5457 `RtspValidator.ValidateStreamAsync(_fSource)`; Infrastructure/Hardware/RtspValidator.cs:29 |
| Web edit wizard | Cameras.razor:4736-4745, 5095-5128: stored password kept server-side in `_storedNetworkPassword`; the password `<input>` is never pre-filled (906, 4781 "Saved password unchanged") |

## Display / search / logs / broadcasts
| Finding | file:line | Status |
|---|---|---|
| Cameras list shows `MaskSource(camera.Source)` | Cameras.razor:454, 691, 5792 | OK (masked) |
| Camera SEARCH matches the raw Source | Cameras.razor:3489 `camera.Source.Contains(term)` | LEAK (oracle): typing a password fragment shows whether a camera matches |
| Enroll-mode connect error logs the RAW source | EnrollmentCapture.cs:103-105 `{Source}` = `cam.Source` | LEAK to worker log |
| Worker startup / pipeline start logs | CameraWorker.cs:426-428, 1095 `MaskSource` | OK, but keeps the username and cuts at the FIRST '@' (CameraWorker.cs:3838-3849): an unescaped '@' in a password leaks its tail |
| Adapter exception text | Infrastructure/Hardware/OpenCvCameraAdapter.cs:424, 649 `MaskUrl` | OK; same first-'@' weakness |
| Stream-test result text | Cameras.razor:5223-5251 `SanitizeSensitiveText` | OK |
| System Logs page / export | Core/Application/Diagnostics/SystemLogModels.cs:104, 341-345 `Redact` | OK (defence in depth over log files) |
| SignalR broadcasts | Web/Services/EventHub.cs:87-94, VisionWorker/Pipeline/LiveEventBroadcaster.cs:149-169 | OK: AccessLogDto / PlateEventDto carry camera NAME only |
| Device health details | CameraWorker.cs:3403-3425 (`SaveDeviceHealth`) | OK: fixed strings ("Connected", "Connection failed", "Capture stalled") |
| Global search | Core/Application/Search/GlobalSearch.cs:119-126 | OK: name only |
| Six separate maskers | CameraWorker.MaskSource, OpenCvCameraAdapter.MaskUrl, Cameras.razor MaskSource/RemoveNetworkUserInfo/SanitizeSensitiveText, SystemLogParser.Redact | consolidate |

## Other credentials (out of scope; noted)
- SMTP `Alerts:Email:Password` (VisionWorker/Notifications/AlertSettings.cs:69): plain config, blank in repo.
- EventHub key: DPAPI file + child env (already handled by DEP-1).
- Postgres connection string: config, `UsePostgres=false`.
- Data Protection is not configured anywhere: the Web's cookie keys today default to the operator's profile (`%LOCALAPPDATA%\ASP.NET\DataProtection-Keys`, DPAPI CurrentUser).
- No `Microsoft.AspNetCore.DataProtection` reference in Infrastructure/Worker (the Web gets it from the shared framework).
