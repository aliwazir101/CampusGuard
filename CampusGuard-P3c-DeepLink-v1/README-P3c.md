# CampusGuard P3c - Deep-Link Person Search Results (p3c-deeplink-v1)

## What this finishes

P3b wired the top-bar search box to a real query. But clicking a person
result opened `/persons` showing **everyone** - you then had to find that
person again. In a demo, that rough edge undercuts the search you just
showed. This closes it: clicking a person result now opens the People
page **pre-filtered to exactly that person**.

## How it works (no JS, no scroll timing)

Rather than scroll-and-highlight a row, this reuses the People page's
own registry search box. The search hit's URL now carries the person's
registration number (unique, or the name as a fallback) as a `?q=`
parameter:

`Dr. Ali Khan  ->  /persons?q=KUST-4972`

The People page already reads query parameters on load (it does the same
for the enroll-from-unknown flow), so it seeds its registry filter from
`?q=` and lands on the gallery tab. The list shows just that person. This
is more robust than a JS scroll - it works with the existing filter and
has no render-timing to get wrong.

The deep-link URL logic (prefer registration number, fall back to name,
escape reserved characters) is extracted into a pure `SearchLinks.PersonUrl`
helper and unit-tested, matching how the rest of the search code
(`SearchMatch`) is structured.

## Files (3 modified)

| File | Change |
| --- | --- |
| Core/Application/Search/GlobalSearch.cs | Person hit URL -> `/persons?q=...`; new pure `SearchLinks.PersonUrl` helper |
| Web/Components/Pages/Persons.razor | Read `?q=` on load, seed registry filter, force gallery tab |
| CampusGuard.Tests/SearchMatchTests.cs | +4 tests for the deep-link URL builder |

## Verification

- `dotnet build CampusGuard.slnx` - **0 errors / 0 warnings**
- `dotnet test` - **137/137** (133 + 4 new)
- Diffs reviewed: only the intended additions

## Scope (honest)

- **This covers people only.** Camera, credential and vehicle results
  still open their page, but not pre-filtered. Cameras and Credentials
  have no list-filter box yet (their inputs are all add/edit form
  fields), so pre-filtering them needs a small filter added first -
  that's the natural follow-up. Vehicles is separate too: a watchlisted
  plate result would need to switch to the watchlist tab.
- People are by far the most-searched thing in a campus system
  (students/faculty), so this is the highest-value target first.

## No database changes, no worker restart

Web + Core only. Reload the dashboard, search a student's name or
reg-no, click the result - the People page opens filtered to them.

## Rollback

Restore the three files from `<name>.bak-p3c` and delete
`p3c-deeplink-v1.applied.json`.
