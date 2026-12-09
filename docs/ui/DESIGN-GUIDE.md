# CampusGuard design guide

The rules every redesigned page follows. Written in UI-3, for every later
batch. The parts a page is built from are in `docs/ui/COMPONENTS.md`; the
menu and the shell are in `docs/ui/NAVIGATION.md`.

## 1. One look

- Every page starts with `PageHeader`: its title, one line that says what the
  page is for, and the page's own actions on the right.
- Build from the shared components (`Components/UI/`) and the UI-1 tokens
  (`wwwroot/css/campusguard-ui1-shell.css`).
- No page-local colour for a meaning that already has a tone. A page's own
  stylesheet uses the tokens, and `tone.Style()` for anything coloured by
  meaning.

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

Red and amber are never decoration. Colour is never the only signal: a badge
always carries words.

Severity uses the same tones everywhere: Critical is `Danger`, High is
`Warning`, Medium is `Info`, Low is `Device`.

## 3. Plain words

- No raw scores, internal codes or jargon on screen.
- Say what happened and what to do next.
- Keep every useful fact (who, which plate, which camera, which area). Hide
  only what an operator cannot use: scores, distances, internal ids.
- The raw match score is shown only to an Admin, in a details area, with one
  line that explains it.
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
- Click targets at least 40 px high.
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
