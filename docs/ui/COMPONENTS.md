# Shared UI components

Reusable parts for every redesigned page. They live in
`CampusGuard.Web/Components/UI/` (namespace `CampusGuard.Web.Components.UI`),
were added in UI-2, and are used first by the All activity page (`/activity`).
The older pages are not changed to use them yet.

A page that uses them adds one line:

```razor
@using CampusGuard.Web.Components.UI
```

## Rules for every component

- **Colours come from the UI-1 tokens** in
  `wwwroot/css/campusguard-ui1-shell.css`. A component's stylesheet has no
  colour of its own (a test fails on a hex or `rgb()` value).
- **Class names start with `uic-`** (states with `is-`) and avoid the words
  the older global stylesheets repaint by substring ("card", "panel",
  "title", "top", "active", "danger" ...). The list is
  `UiClassNameRules.RepaintedWords` in the tests; a test checks every
  component stylesheet against it.
- **Each component has its own `.razor.css`**, so its rules reach only its
  own markup.
- **Focus is an outline**, never a box shadow: the older sheets strip
  `box-shadow` from every button with `!important`.
- **Click heights are tokens** (UI-T): 36 px for a button
  (`--ui-control`), 30 px for a chip (`--ui-control-chip`), 28 px for an
  action inside a row (`--ui-control-small`). Icons are inline stroke SVG
  with `aria-hidden="true"`; no emoji.
- **Sizes, corners and shadows are tokens too** (`--ui-size-*`,
  `--ui-radius*`, `--ui-shadow`): the look is set in one place, the shell
  stylesheet. `docs/ui/DESIGN-GUIDE.md` has the table.

## Tone

One list of meaning colours, `Tone`, shared by the components. One colour,
one meaning: red and amber are never decoration.

| Tone | Meaning | Fill under white text | As text on a page |
|---|---|---|---|
| `Info` | information, recognised, can act | `--ui-tone-info-fill` | `--ui-action` |
| `Success` | it worked (entry granted, online) | `--ui-tone-success-fill` | `--ui-ok` |
| `Warning` | needs a look, not urgent | `--ui-tone-warning-fill` | `--ui-review` |
| `Danger` | needs a person now | `--ui-tone-danger-fill` | `--ui-critical` |
| `Device` | a device or service matter | `--ui-tone-device-fill` | `--ui-device` |
| `Plate` | a plate read (indigo) | `--ui-tone-plate-fill` | `--ui-plate` |
| `Exit` | an exit (sky blue) | `--ui-tone-exit-fill` | `--ui-exit` |
| `Neutral` | no meaning of its own | `--ui-tone-neutral-fill` | `--ui-text-2` |

Every tone also has a tint and a line (`--ui-tone-<tone>-tint`,
`--ui-tone-<tone>-line`, UI-T): the pale ground of a pill or a notice, and
its thin border.

Every fill carries white text (`--ui-on-fill`), and every ink stands on its
own tint, at 4.5:1 or better in both themes; tests compute both.
`tone.Style()` hands the four tokens to an element as `--uic-fill`,
`--uic-ink`, `--uic-tint` and `--uic-line`, so a page can colour its own
markup with the same tone:

```razor
<div class="act-strip" style="@Tone.Plate.Style()">...</div>
<li class="ov-task" style="@Tone.Warning.Style()">...</li>
```

```css
.act-strip { background: var(--uic-fill); color: var(--ui-on-fill); }
.ov-dot { background: var(--uic-ink); }
```

## PageHeader

The top of a page: its name, one line that says what it is for, and the
page's own actions on the right.

```razor
<PageHeader Title="All activity" Purpose="Every device on one page. Newest record on top.">
    <Actions>
        <button type="button" @onclick="TogglePause">Pause live</button>
    </Actions>
</PageHeader>
```

## Panel

A white card with a heading, an optional line under it, tools on the right,
a body and an optional footer. `Scroll` gives the body its own scroll area
(on narrow screens it scrolls with the page instead). `Flush` takes the
body's padding away, for a table or a list of rows that runs to the card's
edge (UI-T).

```razor
<Panel Heading="Observations" Description="What cameras and ANPR saw." Scroll="true">
    <HeadingExtra><StatusBadge Tone="Tone.Success" Soft="true" Text="Live" /></HeadingExtra>
    <Tools><TopNSelect @bind-Value="_count" AriaLabel="Observations to show" /></Tools>
    <ChildContent>
        ... the list ...
    </ChildContent>
    <Footer>Showing 10 of 42 today</Footer>
</Panel>

<Panel Heading="To do" Flush="true">
    <ul class="ov-todo">...</ul>
</Panel>
```

## StatusBadge

A short status word as a pill: the tone's ink on its tint, with a thin line
of the same colour (UI-T; it was a solid fill before). `Soft` is the same
pill without the line, for dense lists. Always words: colour is never the
only signal.

```razor
<StatusBadge Tone="Tone.Danger" Text="Watchlist" />
<StatusBadge Tone="Tone.Plate" Soft="true" Text="Plate read" />
```

## FilterChips

One row of choices, exactly one chosen. Each chip is a real button with
`aria-pressed`. A chip can carry a count, or be disabled with a note that
says why.

```razor
<FilterChips Label="Devices" Options="_chips" @bind-Value="_device" />

@code {
    private string _device = "all";
    private IReadOnlyList<ChipOption> _chips =
    [
        new("all", "All", 42),
        new("camera", "Cameras", 40),
        new("card", "Card readers", Disabled: true, DisabledNote: "none connected yet")
    ];
}
```

## TopNSelect

"Show: Top 10 / 20 / 50 / 100", as a native select.

```razor
<TopNSelect @bind-Value="_count" AriaLabel="Access records to show" />
```

## EmptyState

What a list says when it has nothing to show: a small icon, a short heading,
one line that explains, and an optional action, in a compact dashed box
(UI-T). Calm: an empty list is not an error.

```razor
<EmptyState Title="No vehicles yet" Line="Plate reads appear here as the gate camera sees them.">
    <a href="/vehicles">Open vehicles</a>
</EmptyState>
```

`Icon` takes the `d` of one stroke path on a 24 x 24 grid; without it the
icon is an empty tray.

## SideDrawer

Details of one record in a drawer at the side of the same page. Esc, the
Close button and a click beside the drawer close it; Tab stays inside; the
focus returns to whatever opened it. Render it always and switch `Open`.

```razor
<SideDrawer Open="_selected != null" OnClose="() => _selected = null" Heading="@(_selected?.DisplayName ?? "")">
    <ChildContent>
        ... all fields ...
    </ChildContent>
    <Footer><a href="/alerts">Open alerts</a></Footer>
</SideDrawer>
```

## FocusTrap

Keeps the Tab key inside its content while `Active`, and puts the focus
back on the element that had it before, when `Active` ends. `SideDrawer`
uses it, and so does the "Go to page" palette. Render it always and switch
`Active`: while idle it shows nothing, but it already notes where the focus
is. The element marked `data-uic-first` takes the focus on opening; with
`AutoFocus="false"` the content focuses something itself.

```razor
<FocusTrap Active="_open" AutoFocus="false">
    <div role="dialog" aria-modal="true" aria-label="Go to page">
        ...
    </div>
</FocusTrap>
```

## EvidencePicture

A snapshot, an enrolled photo or a plate crop in a box that never looks
broken. The box shows letters (two initials, "?" or a plate's text) and one
line of words; the picture lies over them. A picture that cannot load (the
file is gone, or the account may not see it) is hidden by a small script,
so the box says why: `Word` when there is no picture to ask for,
`MissingWord` when the picture did not come. Use it for every evidence
picture; a page writes no `<img>` of its own. `Large` is for a detail
area, `Wide` shows a plate crop whole, `Fill` takes the width of a
gallery tile. The `Tone` is the meaning of the record the picture belongs
to.

```razor
<EvidencePicture Large="true" Tone="Tone.Danger" Src="@ActivityView.EvidenceUrl(record)"
                 Letters="@ActivityView.Initials(record)" Word="No snapshot" />

<EvidencePicture Wide="true" Tone="Tone.Plate" Src="@cropUrl" Letters="AB1234" />
```
