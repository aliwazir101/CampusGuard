# CampusGuard P3d - Analytics Dashboard (p3d-analytics-v1)

## What this adds

A new **Analytics** page at `/analytics` (linked in the sidebar, right
after Reports) with a visual dashboard of detection activity:

- **KPI strip** - detections, granted, review, rejected, blacklist,
  unknown for the window.
- **Detections per day** - a bar chart over the last 7 / 14 / 30 days
  (switchable).
- **Decision mix** - a proportional Granted / Review / Rejected bar with
  a legend.
- **By category** - Normal / VIP / Blacklist / Unknown bars.
- **Busiest cameras** - the top cameras by detection count.
- **Activity by hour** - a 24-bar profile showing peak hours.

Reports stays as the tabular / exportable console; Analytics is the
at-a-glance visual view. They share the same data but serve different
jobs, so this is additive - the Reports page is untouched.

## Honest about the numbers

Every chart is **detection counts** - every row the cameras logged in the
window. This is deliberately not presented as "formal entries": the
Entry / Exit board remains the single source of truth for attendance
(that page counts only verified ACCESS-stream events). The Analytics
subtitle says this in plain language on screen, so a reviewer is never
misled. Using all detections (rather than only formal access) is also
what makes the charts meaningful on real camera data.

## Built the house way - no chart library

The charts are hand-rolled SVG and CSS bars using the existing theme
variables (they adapt to light/dark automatically). **No charting
dependency was added** - consistent with the project's no-bloat stance.
The page carries its own scoped `an-*` styles inline, so nothing global
or shared is touched.

The number-crunching lives in a **pure `AnalyticsAggregator`** (no
database, no clock - you pass the rows and the "today" anchor), which is
covered by 10 unit tests. The page just renders what it returns.

Scope-aware: a sub-control-room user sees only their assigned cameras
and people (same rule the Entry/Exit stats use).

## Files (3 new + 1 modified)

| File | Change |
| --- | --- |
| Core/Application/Analytics/Queries/GetAnalytics.cs | NEW - query + AnalyticsDto + pure AnalyticsAggregator |
| CampusGuard.Tests/AnalyticsAggregatorTests.cs | NEW - 10 aggregator tests |
| Web/Components/Pages/Analytics.razor | NEW - the dashboard page (SVG/CSS charts, self-contained styles) |
| Web/Components/Layout/NavMenu.razor | Adds the Analytics sidebar link after Reports |

## Verification

- `dotnet build CampusGuard.slnx` - **0 errors / 0 warnings**
- `dotnet test` - **147/147** (137 + 10 new)
- SVG geometry sanity-checked (bars stay inside the viewBox for 7/14/30-day and 24-hour charts)

## No database changes, no worker restart

Web + Core only. Reload the app and open **Analytics** from the sidebar.
Try the 7 / 14 / 30-day buttons.

## Follow-ups (not in this package)

- Deep-link the remaining pages (Cameras / Credentials need a list
  filter first; Vehicles needs the watchlist-tab switch).
- Optional: click a chart segment to jump into a filtered Reports view.

## Rollback

Restore `NavMenu.razor` from `NavMenu.razor.bak-p3d`, delete the three
new files, and delete `p3d-analytics-v1.applied.json`.
