# CampusGuard P3b - Wire the Global Search Box (p3b-globalsearch-v1)

## The problem this fixes

The top bar has a prominent search box - magnifying-glass icon, a
`Ctrl K` hint, and the placeholder *"Search persons, cameras, vehicles,
cards..."*. It looks fully functional. But the `<input>` behind it had
**no code at all** - no binding, no handler. Typing in it did nothing.

In a KUST demo the reviewer's first instinct is to type into that box.
Nothing happening is exactly the kind of fake-UI gap the project's own
rules forbid. This package makes the box real.

## What this package does

- **A real query** (`GlobalSearchQuery`, Core/CQRS) searches across
  **people** (name or registration number), **vehicles** (watchlisted
  plate), **cameras** (name), and **credentials** (card id) in one pass.
  Each hit carries its kind, a title, a subtitle, and the URL to open.
- **Case- and separator-insensitive matching** (`SearchMatch`, pure +
  unit-tested): "leb 5700" finds the "LEB-5700" plate, "ali" finds
  "Dr. Ali Khan".
- **The box is wired up** in `MainLayout`: two-way bound, **debounced**
  (220 ms, so a fast typist fires one query, not one per keystroke),
  with a results dropdown grouped by colour-coded kind badges. Clicking
  a result routes to that entity's page (`/persons`, `/vehicles`,
  `/cameras`, `/credentials`). Escape or the clear button resets it;
  the dropdown closes on blur.
- Results cap at 8, exact matches sort first. A term under two
  characters (after folding) never runs - the dropdown just says so.

Because the search reads the same small admin tables the pages already
load, it is light enough to run from the layout on every page without a
new index or service.

## Files (2 modified + 2 new)

| File | Change |
| --- | --- |
| Web/Components/Layout/MainLayout.razor | Wires the dead search input: bind, debounce, dropdown, navigation |
| Web/Components/Layout/MainLayout.razor.css | Dropdown + result + kind-badge styles (uses existing theme vars) |
| Core/Application/Search/GlobalSearch.cs | NEW - GlobalSearchQuery + SearchHit + SearchMatch |
| CampusGuard.Tests/SearchMatchTests.cs | NEW - 14 folding/match cases |

## Verification

- `dotnet build CampusGuard.slnx` - **0 errors / 0 warnings**
- `dotnet test` - **133/133** (119 existing + 14 new)
- Edit-script replay of MainLayout.razor against its pristine baseline - **byte-identical**

## No database changes, no worker restart

Web-only. Reload the dashboard and the box works.

## Demo flow (KUST)

1. Type a student's name or reg-no in the top search - matching people
   appear instantly; click one to jump to the People page.
2. Type a watchlisted plate ("CAP 8497", any spacing) - it appears
   under a Vehicle badge; click to open Vehicles.
3. Type a camera name or a card id - same one-box experience.

## Honest limitations

- The four target pages don't yet deep-link to a specific row - a
  result opens the right page, not a pre-filtered/selected record.
  (Wiring each page to accept a `?highlight=` param is a small
  follow-up.)
- Scope is people, plates, cameras, credentials - not raw access-log
  history or visitors yet. Those can be added to the same query when
  wanted.
- Matching is substring, not fuzzy/typo-tolerant (the plate matcher
  elsewhere handles OCR fuzz; this is human-typed search).

## Rollback

Restore `MainLayout.razor` and `MainLayout.razor.css` from
`<name>.bak-p3b`, and delete `p3b-globalsearch-v1.applied.json`. The two
new files can be left in place harmlessly or deleted.
