# OPS-2: what is left before the deployment window

State on 2026-12-07, after commit 8 (`2fd65a1`). The OPS-2 code work is done (commits 0 to 8). The window itself
follows `docs/DEPLOYMENT.md`, "Deployment window checklist (OPS-2)". Nothing below has been done on the live system.

## Open decisions (owner)

1. **Which PC is the deployment PC.** The runbook assumes the pilot laptop (`D:\CampusGuardRuntime`, data on D:).
   If it is another PC, there is no move procedure yet. That PC needs: the .NET 10 runtime (releases are
   framework-dependent); the runtime folder and the data copied; a new hub key (DPAPI, per user); its own key ring,
   certificate, firewall rule and thread measurement. If the credential migration already ran on the laptop, the
   camera passwords must be entered again, because the key ring is bound to the machine. Still open on
   2026-12-07: it is now the checklist's first item. If it is not this laptop, a move-to-new-PC runbook (a
   separate batch) must exist before the window.
2. **SEC-1 goes live in the same window.** Every release from master carries SEC-1. Service mode always needs the
   key ring, and on 2026-12-05 the runtime had neither the `keys\` folder nor `DataProtection:KeyRingPath`.
   The first start therefore also:
   - moves the camera passwords into the protected column;
   - makes every user sign in again;
   - sends accounts with a password under 12 characters to `/change-password`.

   The checklist does not list the SEC-1 steps this needs: `New-KeyRing.ps1`, `KeyRingPath` in both runtime
   configs, the `pre-SEC1` backup, and the `Camera credential check` line at first start. Done on 2026-12-07
   (owner's yes): checklist items 1 and 5 now hold them. Item 1 also adds `AuthSecurity` and `Retention:DryRun`,
   which the runtime configs have lacked since DEP-1; the `pre-OPS2` backup doubles as the pre-SEC-1 one. The
   CLAUDE.md line "services under a dedicated account" is marked done (virtual accounts since commit 2).
3. **Camera password rotation (SEC-1 D5).** After the migration: change both camera passwords on the cameras,
   enter the new ones on `/cameras`, then delete every copy that still holds plain text (the `pre-OPS2` backup,
   earlier backups, `Archive\patch-backups-sensitive`). Decide whether this happens in the window or later, and
   whether you or KUST IT changes the passwords on the cameras.
4. **Measuring (decided 2026-12-07).**
   - Thread choice: among the counts that keep the PC's CPU average at or below 80 %, the one with the fewest
     dropped frames. If none does, the lowest CPU, and the window record says this PC is too small for this
     camera load.
   - 10-minute runs are fine. Each starts and stops the Worker, because the drop counters are written only at
     stop. Four runs (1, 2 and 4 threads, then `Plate`) mean about an hour of measuring, with a minute without
     recognition between runs.
5. **Open, and not needed for the window:**
   - evidence retention (ships off, dry run first);
   - alert email (needs a mailbox, see KUST IT);
   - BitLocker on D:;
   - the CLEAN-1 leftovers (checklist, "After the live camera check");
   - REC-1 track fusion (off until a comparison on real recordings);
   - control-room camera assignments keyed by camera Id (backlog).

## Needs KUST IT

1. The dashboard's DNS name and/or a DHCP reservation for the PC's LAN address. These give the certificate names,
   `Https:HostName` and `Https:BindAddress`. Without a name, operators type the address.
2. Network paths:
   - the PC reaches both cameras (`Main Gate` 192.168.1.108, `ANPR` 192.168.1.208, RTSP TCP 554);
   - the control-room PCs reach the PC on TCP 5194, with any firewall between them allowing it;
   - whether the LAN is a domain network (profile `DomainAuthenticated`), and whether policy lets you switch a
     `Public` profile to `Private`.
3. On each control-room PC, an administrator (or a group policy) installs the dashboard certificate in
   `LocalMachine\Root`. Firefox also needs one setting.
4. Only if alert email is wanted: the SMTP server, port, TLS mode and a mailbox. You type its password into
   `Set-SmtpPassword.ps1` yourself; it never goes into a file, a mail or the repo.
5. Only if KUST IT manages the cameras: the password change on both cameras (D5). Dahua cameras lock out for a
   few minutes after repeated failed logins.

## Needs you at the PC

Before the window (any day; none of this touches the pilot):

1. Scan and push `2fd65a1` and the commit holding this page, fast-forward master. Then `Publish-Release.ps1 -Ref <commit>` and `Test-Release.ps1`:
   the capabilities include `service-host`, `admin-reset`, `health-alerts` and `https-lan`, as well as
   `credential-protection` and `retention-dry-run`.
2. Tell the operators three things:
   - the new address `https://<name>:5194/`;
   - everyone signs in again once;
   - a password under 12 characters must be changed at sign-in.

In the window (elevated Windows PowerShell 5.1, checklist order):

1. Stop the apps. SEC-1: create the key ring, then add its config sections (`KeyRingPath` in both configs,
   `AuthSecurity`, `Retention:DryRun`). Back up the live data (`-Label pre-OPS2`) and set `current.txt`.
2. Install the services (`-WhatIf` first).
3. HTTPS:
   - the certificate, with the name and address from KUST IT;
   - the `Https` section of `web.json`;
   - the Worker's hub URL in `worker.json`;
   - the network profile, switched by hand;
   - the firewall rule.
4. `worker.json`: `MinDetectionScore` 0.8 and `MaxCvThreads` 2.
5. Start the Web alone and check its credential line, then start the Worker. Then the first-start checks: the
   services, HTTPS and the detection-score line. Then restart the PC (reboot check).
6. Client trust on the control-room PCs, with KUST IT if needed.
7. Threads: 10-minute runs with 1, 2 and 4; keep the count your rule picks and write it down.
8. `ANPR` camera:
   - check that the live view shows the lane at plate distance;
   - take the `Face` baseline;
   - do a 10-minute run with `Plate`.

   Keep `Plate` only if the PC's CPU averages at most 80 % and the dropped-frame share is not above `Face`.
   Otherwise set it back to `Face` and write that down.

After the window: the D5 password rotation if you decide it (decision 3), then the CLEAN-1 leftovers.
