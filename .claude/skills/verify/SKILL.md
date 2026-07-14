---
name: verify
description: How to build, launch, and drive CampusGuard (Web dashboard + VisionWorker) to verify changes at runtime.
---

# Verifying CampusGuard changes at runtime

## Build

```
dotnet build CampusGuard.slnx        # must be 0 errors, 0 warnings
```

## Launch (two apps, separate background processes)

```
dotnet run --project CampusGuard.Web --no-build            # dashboard, port 5142 (launchSettings)
dotnet run --project CampusGuard.VisionWorker --no-build   # cameras + AI pipeline
```

- Port 5142 only applies via `dotnet run` (launchSettings). Running the exe
  directly gives Kestrel defaults.
- Check `netstat -ano | grep :5142` BEFORE starting — the user may already
  have the apps running; don't clobber them.
- The worker opens the real webcam (camera rows come from the DB, not
  appsettings) and records real events to `CampusGuard.VisionWorker\bin\Debug\net10.0\Data\facerec.db`.
- Worker log: task output, plus Serilog file under `...\bin\Debug\net10.0\logs\worker-<date>.log`.
- Web needs login since the Users module (default admin / seeded password,
  forced change on first login). The SignalR hub `/eventHub` is anonymous.

## Driving the surfaces

- Web up: `GET /login` → 200; `POST /eventHub/negotiate?negotiateVersion=1` → 200 JSON (anonymous — must NOT redirect to /login).
- SignalR hub relay without cameras: raw WebSocket client — negotiate, connect
  `ws://localhost:5142/eventHub?id=<connectionToken>`, send handshake
  `{"protocol":"json","version":1}\x1e`, then an invocation
  `{"type":1,"target":"SendPlateEvent","arguments":[{...PlateEventDto...}]}\x1e`;
  `Clients.All` echoes `ReceivePlateEvent` back to the sender, so one client
  suffices. Same pattern for `SendAccessEvent`/`ReceiveAccessEvent`.
- Worker↔hub connection behavior: kill the Web process (simulates outage),
  watch worker log — expect exactly ONE "EventHub connection lost" warning;
  restart Web — expect ONE "EventHub connection restored" info within ~10s
  (background retry loop runs every 5s after the auto-reconnect window).
- Face events fire for real if a face is in front of the webcam (gallery has
  enrolled persons). Plate events need a watchlist hit on a Plate/Both camera —
  usually not drivable at a desk; use the WebSocket relay test instead.

## Gotchas

- Everything under the worker's `bin` folder is live data (DB, clips,
  watchlist, enroll photos) — never clean `bin`/`obj`.
- The worker reads cameras/config once at startup — restart it after changes.
- Force-killing the Web app is the intended outage simulation; the resulting
  "background task failed, exit code 1" notification for the Web task is
  expected, not a failure.
