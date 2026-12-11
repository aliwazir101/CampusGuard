# UI-6 report: People list and panel (UI-PLAN P2)

2026-12-11. Branch `ui/ui-pages`, fast-forwarded to `ops/trial-4`
(`2a1eb2e`) first, main checkout. Nothing pushed, nothing merged; master and
the trial kit untouched. No schema change and no new package. Approved
mockup: `PeopleTB`. The owner approved Step 0 with four changes (section
4).

## 1. Commits

| Commit | What |
|---|---|
| `d5b1c71` | ui(P2): People paging query (three databases) |
| `fe5f83c` | ui(P2): People list and panel |
| this commit | docs: UI-PLAN entries, owner's notes, Handoff line, this report |

New in `d5b1c71`: `GetPersonsPageQuery`, `GetPersonCountsQuery` and
`GetPersonActivityQuery` (read-only, through the mediator, with the
account's scope), and the `IFaceDatabase` methods `GetPersonsPage`,
`GetPersonTallies` and `GetRecentAccessLogsForPerson` in SQLite,
PostgreSQL and the mock, sharing their SQL (`PersonPageStore`). The photo
count is a grouped count; no face vector is read for the list.

New in `fe5f83c`: the shared `Pager` component (documented in
`docs/ui/COMPONENTS.md`); `SummaryLine` groups thousands ("1,000 people").

## 2. Where every old action went

| Old | Now |
|---|---|
| Sub-tabs Directory / Face Compare / Identity Review | Gone. The list is the page; "Compare a face" and "Records to fix" are header buttons that open their old screens with "Back to people" (P3 redesigns them). `?tab=gallery|compare|review|duplicates` still work. |
| + Add Person, Add First Person | "+ Add person" in the header; "Add the first person" in the empty state (Operator and Administrator only, as before). |
| Refresh | Header "Refresh". |
| Search | Search box "Search name or ID number" (waits 250 ms after typing). `?q=` fills it and opens the first match. |
| Type, category and status lists | Two chip groups with counts: Type (All and the types that exist) and Show (Everyone, Need photos, Watchlist, VIP, Inactive, Expired). The old "Normal" and "Active" choices have no chip: Everyone lists them with the rest. |
| Sort list (Name A-Z, Newest profiles, Most face samples, Expiry date) | Column heads Person, Type, Face photos, and a Sort list: Name, Type, Face photos, Newest, Expiry date. Face photos sorts fewest first; a second click gives most first. |
| Reset, Clear Filters | "Clear filters" (shown while a filter or search is set). |
| Previous / Next, ten cards per page | `Pager`: "1–25 of 1,000", 25 / 50 / 100 rows per page, Previous / Next, "Page n of m". |
| Card click opens the person | "Open" on the row (or a click on the row); ⋯ has Add photos (Operator and Administrator) and View photo. |
| Person details (fact tiles, banners, readiness card) | `DetailPanel`: Profile (one readiness line, facts once, last seen, same name or ID number), Photos (n) (the existing `PersonFaceTemplates`, unchanged), Sightings, Access. |
| "Identity profile is operational", "80%", "Excellent" | One readiness line: "Ready for recognition.", "Add at least one photo. Recognition cannot find this person yet.", or "Works, but 3 or more photos recognise better. This person has N face photos." |
| Expired and watchlist banners | Lines in the panel: "Expired: the record was valid until ...", "On the watchlist: a sighting of this person needs attention at once.", "Marked inactive." |
| Photo reused by another person (panel alert) | Left the panel (owner's change 3); the same check stays in Records to fix ("Same photo twice"). |
| Duplicate name or registration (panel) | "Same name or ID number" links in the panel, found by one search for this person. |
| View photo, Add photos (panel and list) | Panel footer and the row's ⋯. Add photos still reads the category from the enrolment folder (SEC-1 D14). |

## 3. Wording changes

| Old | New |
|---|---|
| IDENTITY & ACCESS DIRECTORY, People Directory | People |
| Registered identity records, Current identity profiles, At least one face sample, High-attention identities (number cards) | One line: "1,000 people · 987 ready for recognition · 13 need photos · 3 on the watchlist" |
| Blacklist - Alarm, Blacklist | Watchlist |
| VIP - High Priority | VIP |
| Face samples | Face photos |
| No people enrolled (scoped account with nobody assigned) | No people are assigned to your account. Ask an administrator. |
| Exception text when the list fails | The people could not be read. Try again in a moment. |
| Screening refusal for an Operator: "SECURITY - face screening: ... (PersonId N, category) at 0.62" | Face screening stopped this enrolment: a photo looks like a person who is already enrolled. Use other photos, or ask an administrator to check it. (The Administrator still sees the name and score; the audit keeps both.) |
| (none) | Viewer note: "You can look people up. Adding people and photos needs an operator or administrator account." |
| (none) | "No one matches" with "Clear filters"; "Not seen by a camera yet."; "No entries or exits recorded." |

## 4. The owner's Step 0 changes, and improvements within the rules

The owner's four changes:

1. No `BulkBar` and no tick boxes until decision D2. The component moved to
   the first package with a bulk action (UI-PLAN section 3).
2. "Records to fix" shows no count in P2; P3 adds it.
3. The "photo reused by another person" alert left the panel and stays in
   Records to fix. "Same name or ID number" stays in the panel.
4. The `ppl-` styles are in `Persons.razor.css`; the old inline `<style>`
   blocks (Compare, Records to fix, the form) come out in P3.

Improvements within the rules:

- Load time of `/persons` with 1,000 generated people, scratch database,
  signed in as Administrator: 4.5 to 5.8 s before (5779, 5101, 4606, 5836,
  4544, 4588 ms), 145 ms for the first request after start and 19 to 42 ms
  after that. A scoped Operator with 30 people: about 200 ms before, 22 to
  31 ms after.
- After an enrolment the account's scope is read again. Before, an
  Operator did not see the person they had just added until a reload.
- Errors on the list and on marking an unknown face are plain sentences,
  never exception text.
- Each chip counts what a click on it lists, crossed with the other chip
  group and the search; a choice nobody has is left out.

## 5. Tests changed

- New `UiPlanP2PeopleQueryTests` (`d5b1c71`): the paged query, counts and
  activity on SQLite and the mock (paging, sort, every filter, scope,
  past-the-end pages, the empty scope), and the PostgreSQL SQL built from
  the same code with parameters only.
- New `UiPlanP2PeoplePageTests` (`fe5f83c`): the list for each role, a
  scoped account and one with nobody assigned, the empty states, a search
  with no match, the panel from `?q=`, the readiness lines, the chip
  counts, the screening refusal, the kept deep links and guards, and the
  `ppl-` markup and sheet (tokens only, no repainted class words).
- `Ui4OverviewPageTests`: the pin on `ToolTabClass("gallery")` now pins
  `ViewList = "gallery"` (the same deep link, now the list).
- `Ui2ComponentsTests`: `Pager` joins the component checks; `Persons.razor`
  joins the rebuilt pages.
- `Ui4PageHost`: answers the three new queries and registers a screening
  service that refuses to run (no render test enrols anyone).

No test changed its meaning. The render tests show the list only:
"Compare a face", "Records to fix" and the enrolment form read the
enrolment folders, which a test never points at.

## 6. Full suite

`dotnet test CampusGuard.Tests --blame-hang-timeout 10m`: 2887 passed, 2
skipped (the opt-in perf harness), 0 failed. Build: 0 warnings, 0 errors.

## 7. Screenshots

`D:\CGTmp\ui-audit\after\people\`, from a scratch run on port 5317 (mock
hardware, 1,000 generated people with no face images, 200 vehicles, 4,000
generated access logs): light 1366 x 768 (list, panel, Sightings tab, Need
photos, no match, Operator, Viewer, nobody assigned, Records to fix), light
1920 (panel), dark 1366 (panel), 390 px (list and panel, full page).

## 8. Standing points

- The list's category and photo count come from the rows the Worker writes
  when it loads the gallery; a person enrolled while the Worker is stopped
  shows the new count after the Worker's next load (the old page's photo
  count had the same lag).
- "Normal" and "Active" are no longer choices of their own (Everyone lists
  them). The query supports both; two chips can come back if the owner
  wants them.
- "Compare a face" and "Records to fix" still read the whole gallery (about
  4 s with 1,000 people) when they open: P3.
- The panel's Sightings tab shows the last ten. Camera sightings has no
  person filter yet, so there is no "all sightings" link (a candidate for
  P5).
- `Persons.razor.css` is not under the component sheet check yet: its old
  part still has `!important`. The new block has its own check; the whole
  sheet joins once P3 removes the old part.

## 9. Needs owner

Nothing.
