# CampusGuard P2e - Alert Outbox Retry + Live Rule Refresh (p2e-alertoutbox-v1)

## The two problems this fixes

**1. A failed alert was lost forever.** When SMTP hiccupped, the
notification was written to `NotificationLog` as `Failed` and that was
the end of it - no retry, no second attempt. For a blacklist-face or
spoof alert, a transient network blip meant the guard was simply never
told.

**2. Rule edits needed a worker restart.** `AlertNotificationService`
loaded rules ONCE and cached them for the life of the process. Change a
recipient, disable a rule, or adjust a cooldown on the `/alerts` page,
and the running worker kept using the old values until someone
restarted it.

## What this package does

**The database is now an outbox.** Every alert is written as a
`Pending` `NotificationLog` row FIRST (recipients + body included), then
delivery is attempted immediately. On success the row flips to `Sent`;
on a transient failure it stays `Pending` with a backoff
`NextAttemptUtc`. A new background loop (`AlertRetryService`) sweeps due
`Pending` rows and re-attempts them until they succeed or exhaust
`MaxDeliveryAttempts` (default 5), after which they become `Failed`.
Because the outbox lives in the database, a send that was mid-flight
when the process died is picked up on the next start - the alert
survives a crash.

- Exponential backoff: attempt N waits `RetryBaseBackoffMinutes * 2^(N-1)`
  (2, 4, 8, 16, ...) capped at `RetryMaxBackoffMinutes` (60). Pure,
  static, unit-tested (`BackoffFor`).
- If even the outbox INSERT fails, a best-effort direct send still
  fires so the alert is not silently dropped (just not retryable).

**Rules refresh live.** The cache now carries a timestamp and re-reads
from the database once it goes stale (`RuleRefreshSeconds`, default 30,
min 5). Edits on the `/alerts` page take effect within ~30 seconds, no
restart. An empty read is treated as a transient blip - the existing
rules are kept rather than wiped.

**Dedup is unchanged** - the existing in-memory throttle
(`_lastSentUtc`, one send per rule+subject per cooldown) already covered
this. It is per-process (resets on restart), which is fine at pilot
volume; see limitations.

## Files (9 modified + 2 new)

| File | Change |
| --- | --- |
| Core/Domain/Entities/Entities.cs | NotificationRecord + Recipients, Body, AttemptCount, NextAttemptUtc; status doc Pending/Sent/Failed |
| Core/Domain/Persistence/IFaceDatabase.cs | + GetPendingNotifications / UpdateNotificationStatus |
| Infrastructure/Persistence/SqliteFaceDatabase.cs | outbox columns + full-column read + the two methods |
| Infrastructure/Persistence/PostgreSqlFaceDatabase.cs | outbox columns + full-column read + the two methods |
| Infrastructure/Persistence/MockFaceDatabase.cs | in-memory mirror |
| VisionWorker/Notifications/AlertNotificationService.cs | outbox delivery, TryDeliverAsync, ProcessRetryQueueAsync, BackoffFor, live rule refresh |
| VisionWorker/Notifications/AlertSettings.cs | + RuleRefresh / retry / backoff knobs |
| VisionWorker/Program.cs | registers AlertRetryService |
| CampusGuard.Tests/CampusGuard.Tests.csproj | references VisionWorker (for the backoff tests) |
| VisionWorker/HostedServices/AlertRetryService.cs | NEW - the retry sweep loop |
| CampusGuard.Tests/AlertRetryBackoffTests.cs | NEW - 9 backoff cases |

## Verification

- `dotnet build CampusGuard.slnx` - **0 errors / 0 warnings**
- `dotnet test` - **119/119** (110 existing + 9 new)
- Edit-script replay against pristine baselines - **9/9 byte-identical**

## Chain

The 5 DB/entity files chain on **p2d-platewatch-v1** (which itself
chains on p2c-unknowns-v1). Apply P2c then P2d first - if drift shows on
those five files, that is the cause.

## Demo flow (KUST)

1. On `/alerts`, point the blacklist-face rule at a real inbox and
   drive a blacklisted face past a camera - the email arrives; the row
   in the notifications view reads `Sent`, `AttemptCount` 1.
2. **Retry proof:** put a bad SMTP host in `AlertSettings:Email`, fire
   an alert - the row shows `Pending` with a `NextAttemptUtc`. Fix the
   host; within a minute the retry loop flips it to `Sent`. (Kill and
   restart the worker before fixing it, and the Pending row is STILL
   there and STILL retried - the crash-survival proof.)
3. **Live rules:** disable a rule on `/alerts`; within ~30 s the worker
   stops sending for it - no restart. The log prints the reloaded rule
   count.

## Honest limitations

- Email only - WhatsApp/SMS still slot in behind `INotificationChannel`
  when a provider is chosen (unchanged from before).
- Dedup throttle is in-memory: a worker restart can allow one duplicate
  of an alert that was inside its cooldown window. Persisting the
  throttle is future work; at pilot volume the window is small.
- Retry cadence is `RetrySweepSeconds` (60) + backoff - an alert whose
  SMTP is down recovers on the order of minutes, not seconds (by
  design; the first attempt is immediate).
- No max-age purge on the outbox yet - permanently `Failed`/`Sent` rows
  accumulate in `NotificationLog` like any other history (a retention
  pass is a later item).

## Rollback

Every replaced file was backed up as `<name>.bak-p2e`. Restore those
and delete `p2e-alertoutbox-v1.applied.json` from the repo root. The
added NotificationLog columns are harmless if left in place.
