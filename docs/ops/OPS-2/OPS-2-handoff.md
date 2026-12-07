# OPS-2 hand-off (2026-12-05)

Branch `ops/ops-2` = `master` = `1cdbc6a` (the owner fast-forwards master after each review).
This file is not committed. Rules that still hold: check `git branch --show-current` is
`ops/ops-2` before every commit; one commit per area, then stop with a short report (hash,
files, tests added, build/test lines); never merge; never touch the pilot unless the owner says so.

## Commits done (Phase B)

| SHA | Commit | One line |
|---|---|---|
| `2a485f4` | OPS-2a | Release capabilities in `RELEASE.json` (git ancestry) and Start's retention rollback guard; Phase A report committed with it. |
| `34ffa47` | OPS-2b | Windows services (Install/Uninstall-Services, virtual accounts, recovery actions), `--runtime-config` file, hub key file under the key ring, exit code 1 on fatal errors. |
| `96a6f9d` | OPS-2b1 | Key ring required only for `credential-protection` releases (always in service mode), so a 17b0ae9 console rollback starts; capability merge fixed. |
| `b6d17ca` | OPS-2b2 | Offline administrator password reset: `deploy\Reset-AdminPassword.ps1` + Web `--reset-admin`, capability `admin-reset`. |
| `72e1a56` | OPS-2c | Health alerts (WorkerStale, CameraOffline, DashboardUnreachable): Alerts page, Event Log, email from both hosts, `Set-SmtpPassword.ps1`, banner, capability `health-alerts`. |
| `1cdbc6a` | OPS-2d | `/eventHub` publisher-only (header key, plain 401 for anyone else); pages read the in-process `LiveEventFeed`, filtered by each circuit's current database scope. |

At `1cdbc6a`: `dotnet build CampusGuard.slnx` 0 warnings, 0 errors; `dotnet test CampusGuard.Tests`
1754 passed, 1 skipped (the opt-in perf harness).

## Live state after the admin reset (2026-12-05)

- `current.txt` = `20261203-1433-17b0ae9`. The owner runs the pilot on it now; it was not started,
  stopped or touched by a session.
- New release `20261205-1740-1cdbc6a` (master `1cdbc6a`, 317 files, capabilities
  `credential-protection, retention-dry-run, service-host, admin-reset, health-alerts`).
  Published only; `current.txt` was not changed and the release was never started.
- Backup before the reset: `D:\CampusGuardData\Backups\pre-ADMIN-RESET-20261205T122532Z`
  (11,108 files, about 2.9 GB, Data + Enroll, SHA-256 verified, 0 problems). It has no key ring
  because `D:\CampusGuardRuntime\keys` does not exist yet. Older: `pre-DEP1-20261203T101041Z`.
- The owner ran `Reset-AdminPassword.ps1 -Release 20261205-1740-1cdbc6a -UserName admin`
  (exit 0) and signed in as `admin`. Do not run it again. The one-time password file lives
  under `D:\CampusGuardRuntime\secrets\admin-reset\`; deleting it after the password change is
  the owner's step.
- The reset gave the live database the additive schema of that release: six new columns
  (`Cameras.SourceCredential` default '', `EvidenceExpiredUtc` on AccessLogs / UnknownPersons /
  PlateEvents, `Alerts.PlateEventId`, `DeviceHealth.LastFrameUtc`), six plain indexes, the
  `Alerts.PlateEventId` backfill and the AuditLogs append-only triggers. Checked first:
  17b0ae9 never UPDATEs or DELETEs AuditLogs, has no column-less INSERT or `SELECT *`, and
  verifies the same `PasswordHasher<User>` hash. The camera credential migration did NOT run:
  live camera credentials are still plain text until the SEC-1 window.
- Runtime config (`config\production\web.json`, `worker.json`) has no `DataProtection:KeyRingPath`;
  no `services.json`; no CampusGuard services installed.

## Remaining work (in order)

1. **Commit 5 (OPS-2e): HTTPS** (D11-D16). Do not start until the owner says the pilot is stopped.
   Kestrel HTTPS on 5194 on the LAN address with the self-signed leaf (D14), loopback HTTP 5193
   for the Worker hub and `/healthz` (Worker `EventHubUrl` and Start's probe move to loopback),
   no LAN HTTP listener, HSTS 30 days in HTTPS mode only, cookie `__Host-CampusGuard.Auth`
   (Secure, HttpOnly, SameSite Lax), certificate script, firewall rule and network profile as
   window steps, scratch-only verification.
2. **Detection caps keyed by camera Id** (D20): `...ById` settings, Id wins, name keys still work
   with a deprecation warning (camera names contain ':').
3. **MinDetectionScore 0.8** (D19 + addendum): code default, Worker `appsettings.json`,
   `deploy\config\production\worker.json`, the live `worker.json` as a runbook step in
   `docs/DEPLOYMENT.md`, plus a guard test that the values agree. Behaviour-identical (YuNet
   hard-codes 0.8).
4. **Backup-LiveData.ps1 exit code**: robocopy's exit code 1 ("files copied") leaks out as the
   script's exit code, so a verified backup ends with exit 1. Exit 0 on a verified backup,
   non-zero only on failure; add a test.

## Decisions taken

- Phase A decisions D1-D22 approved "as recommended" on 2026-12-04 (table in
  `OPS-2-phase-A-report.md`); D21 = no deflake commit. Addendum: MinDetectionScore 0.8
  everywhere with a test; the rollback guard checks only `Retention:Enabled`.
- 2b: the service binPath has no `--contentRoot` (the Web pins its content root as a service);
  `service-host` is declared in `deploy/release-capabilities.txt`; console-mode Start still
  flattens the config into the child environment (pre-OPS-2 rollback releases need it); the
  initial-admin password file is readable only by the Web service SID + SYSTEM, so a fresh site
  seeds its admin in console mode first.
- 2c: only the Worker seeds `AlertRules`; the apps never create an Event Log source
  (`Install-Services.ps1` does); a condition alerts only after the process saw it for
  min(threshold, 60 s).
- 2d: no runbook step; the Worker is unchanged (it already sent the header); the Web dropped the
  SignalR client packages; rejections logged once a minute per address.
- 2026-12-05: the admin reset ran from the new release via `-Release`, not by changing
  `current.txt`.

## Open questions for the owner

- D15: a DNS name from KUST IT, or a DHCP reservation with the IP in the certificate SAN.
- D16: control-room PC addresses for the firewall rule (else LocalSubnet); switching this PC's
  campus network profile from Public to Private.
- When to hold the SEC-1 window (key ring, credential migration, camera password rotation),
  and when to enable retention and set up email.
- The `ANPR` camera's Purpose is `Face`: intended role? `AnprCameraRoi` key `Office` matches no camera.
- MaxCvThreads 2 (LIVE-1 candidate) vs 8, and FrameIntervalMs, after a busy-hour repeat.
- CLEAN-1 leftovers: remove the two `D:\CGTmp` rollback folders after the live camera check;
  BitLocker on D:; unredacted DB copies in `Archive\patch-backups-sensitive`; dormant biometric
  copies awaiting a decision.

## Deployment-window steps added in OPS-2 (`docs/DEPLOYMENT.md`)

- Release capabilities (2a): nothing to run; Start refuses a release without `retention-dry-run`
  while the effective `Retention:Enabled` is true.
- Key ring (2b1, with the SEC-1 upgrade section): `New-KeyRing.ps1` and `DataProtection:KeyRingPath`
  in both runtime configs before `current.txt` names a `credential-protection` release; then the
  SEC-1 steps (backup, publish, Start -WebOnly, -WorkerOnly, migration check, camera password
  rotation).
- Windows services (2b): copy the `EventHub` section and `BroadcastSettings:EventHubKeyFile`
  into the runtime configs; `Install-Services.ps1 -OperatorAccount ... -WhatIf`, then for real;
  `Start-CampusGuard.ps1` (service mode); log checks; reboot check.
- Administrator password reset (2b2): Stop, `Reset-AdminPassword.ps1 -WhatIf`, run, Start, sign
  in, change the password, delete the file. Done on 2026-12-05 by the owner.
- Health alerts (2c): a `health-alerts` release; `Set-SmtpPassword.ps1 -WhatIf`, then run; mail
  settings in both `web.json` and `worker.json`; Stop and Start; thresholds on `/alerts`.
- /eventHub (2d): none.
- Still to add: HTTPS (certificate, firewall rule, network profile) with commit 5; the live
  `worker.json` MinDetectionScore step with that commit.
