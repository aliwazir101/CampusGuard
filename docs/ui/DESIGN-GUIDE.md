# CampusGuard design guide

The rules every redesigned page follows. Written in UI-3, for every later
batch. The parts a page is built from are in `docs/ui/COMPONENTS.md`; the
menu and the shell are in `docs/ui/NAVIGATION.md`.

UI-T (December 2026) set the look: compact and light, as the owner's TyreBook
has it. The approved mockup is `docs/ui/mockups/OverviewTB.dc.html`. It shows
the look, not the data.

## 1. One look

- Every page starts with `PageHeader`: its title, one line that says what the
  page is for, and the page's own actions on the right.
- Build from the shared components (`Components/UI/`) and the UI-1 tokens
  (`wwwroot/css/campusguard-ui1-shell.css`).
- No page-local colour for a meaning that already has a tone. A page's own
  stylesheet uses the tokens, and `tone.Style()` for anything coloured by
  meaning.

### The look (UI-T)

Every value below is a CSS variable at the top of
`wwwroot/css/campusguard-ui1-shell.css`, once for the light theme and once
for the dark one. A page or a component uses the variable, never the value.

| What | Rule | Token |
|---|---|---|
| Text | Outfit | `--ui-font` |
| Numbers, times, dates with a time, IDs, codes, counts in a pill, key hints | JetBrains Mono | `--ui-font-mono` |
| Theme | light for a new browser; the dark theme has the same structure | `html[data-theme="dark"]` |
| Ground, cards | grey ground, white cards, sidebar and top bar | `--ui-ground`, `--ui-card`, `--ui-bar` |
| Lines | a thin line, a stronger one for controls and table heads | `--ui-border`, `--ui-border-strong`, `--ui-border-row` |
| Text colours | headings, body, second and third line | `--ui-text`, `--ui-text-body`, `--ui-text-2`, `--ui-text-3` |
| Body text | 14 px | `--ui-size-body` |
| Most UI text | 13 to 13.5 px | `--ui-size-ui`, `--ui-size-sub` |
| Small text | 12.5 px, and 12 px for labels. Nothing is under 12 px | `--ui-size-note`, `--ui-size-label` |
| Page title | 21 px, weight 800, with a 13 px line under it | `--ui-size-title` |
| Card title | 15 px, weight 700 | `--ui-size-card-title` |
| Title of a detail panel | 18 px, weight 700 | `--ui-size-lead` |
| Corners | 10 px for controls, 14 px for cards, 8 px inside a row | `--ui-radius`, `--ui-radius-card`, `--ui-radius-small` |
| Card shadow | one soft shadow | `--ui-shadow` |
| Gap between cards | 14 px | `--ui-gap` |

- **A number card** has an uppercase 12 px label (letter-spacing .1em), the
  value in JetBrains Mono at 23 px weight 700 (`--ui-size-value`), and one
  12.5 px line under it.
- **A table** is dense: rows 36 px high (`--ui-row`), the head in JetBrains
  Mono, uppercase, 12 px, letter-spacing .06em, every second row a shade
  darker (`--ui-row-alt`), a watchlist row tinted (`--ui-row-flag`). A
  redesigned page writes no `<table>` element, because the older sheets
  repaint every `th` and `td`: it gives plain elements the ARIA table roles
  (`table`, `rowgroup`, `row`, `columnheader`, `cell`) and lays them out with
  `display: table`. A wide table scrolls sideways in its own box
  (`overflow-x: auto`, focusable with `tabindex="0"`); the page never does.
- **An empty state is small**: an icon and one or two lines.
- **A page fits 1366 x 768** with no sideways scroll, and works at 390 px:
  the menu stacks above the page and toolbars wrap.
- **A status strip or block** (the head of a record card, an alert's
  severity block, a "needs attention" mark) is the tone's ink on its tint
  with a line of the same tone (`--uic-ink`, `--uic-tint`, `--uic-line`),
  like a pill. A solid fill is for the page's one main action.
- **A flush list** (compact rows, a feed, a delivery history) follows the
  table: rows of 36 to 42 px with a row line, every second row shaded, times
  in JetBrains Mono. A new or chosen row gets the hover ground
  (`--ui-card-hover`) and a blue line, never a shadow: the older sheets take
  every button's shadow away. Each row is its own grid, so give the last
  column one width or the names will not line up.
- **Fields.** The older sheets paint every `input`, `select` and `textarea`
  with `!important` (colour, ground, border colour, a 7 px corner). A page
  sheet does not answer with `!important` and the shell sheet styles shell
  classes only (tests hold both). So the older rule itself leaves the
  redesigned pages' fields out: `.alr-input`, `.unk-input` and the shared
  `.uic-count-box` are named in its `:where(:not(...))`
  (`campusguard-security-template-v1.css`, "Inputs and filters"), and their
  own sheets paint them from the tokens (card ground, strong line,
  `--ui-radius`, text ink). A new field class of a redesigned page is added
  there, always inside `:where()`: it adds no weight. A plain `:not(.class)`
  makes the older rule heavier and it then repaints other pages' fields (it
  did so to the sign-in fields once; a test holds the form). The sign-in and
  change-password sheets answer on their fields' own rules instead. A hint
  that does not fit its box ends with "..." (`text-overflow: ellipsis` on
  `::placeholder` and `:placeholder-shown`).
- **Sign-in and change password** have scoped sheets like any page (`si-`,
  `cpw-`); a redesigned page carries no inline `<style>` block.

## 2. One meaning per colour

| Tone | Colour | Meaning |
|---|---|---|
| `Danger` | red | a threat or a denial |
| `Warning` | amber | needs a person to check |
| `Info` | blue | actions and selection |
| `Success` | green | done, allowed |
| `Device` | slate | hardware and service problems |
| `Plate` | indigo | vehicles |
| `Exit` | sky blue | exits |
| `Vip` | purple | a VIP (WATCH-1) |
| `Neutral` | grey | nothing to do (WATCH-1: an unknown face) |

### Colours by meaning (WATCH-1, UI-PLAN 5.10a)

A sighting's colour says what it means, the same on All activity (rows and
cards), Live and Alerts (list and detail). One rule, one helper:
`Meanings` in `Components/UI/Meaning.cs` (`Meanings.Of(record)`,
`Meanings.Of(alertKind)`, `Meanings.ToneOf(...)`). Pages never pick a
sighting's colour themselves.

| Meaning | Tone | How it looks |
|---|---|---|
| Watchlist (face or plate) | `Danger`, strong | a solid red bar on the left, a red outline, a solid red "WATCHLIST" pill with white words; a card has a solid red header with white words; a row is tinted light red (`--ui-row-watch`) with the bar (`DataTable` `RowAlarm`) |
| VIP (recognised, category VIP) | `Vip` | purple header and pill |
| Recognised | `Success` | green |
| Unknown person | `Neutral` | grey header and pill: an unknown face is normal at a mall |
| Needs a look (needs review, identity unverified) | `Warning` | amber: the only amber on a sighting |
| anything else (plate read, entry, exit, denied, revoked) | its own tone | as before |

An alert that is not a watchlist or VIP alert keeps its severity's tone (below).
While a watchlist alert is not acknowledged, a solid red strip sits under the
top bar on every signed-in page ("Watchlist: Attique at Test Gate, 16:18 ·
Open alert"; more than one: "2 watchlist alerts not acknowledged · Open
alerts"), and it is Live's first "Needs attention" line, red. The strip reads
the bell's own count (`OpenAlertCounter`): same window, same scope, nothing for
an account that may not open Alerts.

All of it comes from the tokens, in light and dark. Camera sightings (an older
page) follows when it is redesigned (P5).

Red and amber are never decoration. Colour is never the only signal: a badge
always carries words.

A status word is a pill: the tone's ink on its own tint, with a thin line of
the same colour (`--ui-tone-<tone>-tint`, `--ui-tone-<tone>-line`). The ink on
its tint, and every text colour on every surface, is 4.5:1 or better in both
themes; tests compute it.

Severity uses the same tones everywhere: Critical is `Danger`, High is
`Warning`, Medium is `Info`, Low is `Device`.

## 3. Plain words

- No raw scores, internal codes or jargon on screen.
- Say what happened and what to do next.
- Keep every useful fact (who, which plate, which camera, which area). Hide
  only what an operator cannot use: scores, distances, internal ids.
- The raw match score is shown only to an Admin: in a details area with one
  line that explains it, or in the "Match" column of the Overview's table (a
  page only an Admin opens), where the column heading carries that line.
- Camera names are shown through `ActivityDevices.DisplayName`, without the
  `[Group: ... | Bldg: ...]` part.

## 4. Every state is designed

Each list and each detail area has all five:

| State | What it shows |
|---|---|
| Loading | a quiet line, no spinner wall |
| Empty | `EmptyState` with a one-line reason |
| Error | what failed and what to try, with a Retry; data already loaded stays |
| No permission | what this role can do here instead |
| Data expired | the record stays; the picture says it was removed by the retention rule |

A missing or out-of-scope record is "not available", shown calmly. It is not
an error.

## 5. List and detail

- On a work page, choosing an item shows its detail beside the list on a wide
  screen.
- On a narrow screen the detail goes below the list, or into `SideDrawer`.
- The page does not navigate away to show details.

## 6. Destructive actions

- Ask first, and say what will happen.
- Offer Undo where the command allows it (about 10 seconds).
- When a command refuses, say so plainly, and name the records that failed.

## 7. Accessible

- Real buttons and links, and a visible focus (an outline, never a shadow).
- Click heights are tokens (UI-T, in place of "at least 40 px"): a button
  is 36 px (`--ui-control`), a filter chip 30 px (`--ui-control-chip`), an
  action inside a table row or at a card's edge 28 px (`--ui-control-small`).
  Nothing a person clicks is lower than 28 px.
- Text contrast at least 4.5:1.
- Works at 375 px and in the dark theme.
- A status change is announced (`role="status"`), an error with `role="alert"`.

## 8. Fast

- No query on every render: load on a timer or on an action, keep the result
  in a field.
- A work page reloads at most every 10 seconds.
- Re-render at most once a second.
- A detail that needs its own read asks once, when the item is chosen.

## How to redesign a page

1. List the page's functions first: every button, filter, dialog, deep link
   and role check. Put the table in the batch plan.
2. Map each one to the new design. A function is kept, moved or changed;
   it is dropped only when the batch brief says so.
3. Keep the route, the `[Authorize]` attribute, the query-string links and
   the role checks. A Viewer never sees a button for something a Viewer
   cannot do.
4. Use the shared components. Add a shared component only when two pages
   need it.
5. Put the rules in pure helpers (order, counts, labels, what a role may do)
   and test them. Commands are sent exactly as before, with the same actor.
6. Add a render test for the empty state.
7. Hand check every role, a scoped Operator, 375 px and the dark theme, on a
   scratch folder.
