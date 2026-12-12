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
gallery tile, `Small` is a 28 px thumbnail inside a table row (48 px wide
with `Wide`; no words in it, the row's name is beside it; UI-PLAN P4). The `Tone` is the meaning of the record the picture belongs
to.

```razor
<EvidencePicture Large="true" Tone="Tone.Danger" Src="@ActivityView.EvidenceUrl(record)"
                 Letters="@ActivityView.Initials(record)" Word="No snapshot" />

<EvidencePicture Wide="true" Tone="Tone.Plate" Src="@cropUrl" Letters="AB1234" />

<EvidencePicture Small="true" Tone="Tone.Info" Src="@url" Letters="AR" />
```

## DataTable

The dense table of the design guide, added in P1 (Cameras). There is no
`<table>` element: plain elements carry the ARIA roles and `display: table`.
Rows are 36 px, the head is JetBrains Mono, uppercase, 12 px; every second
row is shaded, `RowFlag` tints a row (a watchlist record, an offline
camera) and `RowChosen` marks the row whose details are shown beside the
table (blue ground and line, `aria-current`). A sortable head is a button
with `aria-sort`; the page sorts in `OnSort` (the same column again turns
the order round). A click on a row raises `OnRowClick`, but each row still
needs a real button for the keyboard. A wide table scrolls sideways in its
own focusable box. The page writes the cells: one
`<span role="cell">` per column, in order.

```razor
<DataTable TItem="CameraRow" Label="Cameras" Columns="CamerasView.Columns" Items="_visible"
           RowKey="row => row.Id" RowFlag="IsFlagged" RowChosen="IsChosen" OnRowClick="ChooseAsync"
           SortKey="@_sort" SortDescending="_descending" OnSort="SortBy">
    <Row Context="row">
        <span role="cell"><StatusBadge Soft="true" Tone="..." Text="Online" /></span>
        <span role="cell">@row.Name</span>
        <span role="cell"><button type="button" class="cam-open" @onclick="() => ChooseAsync(row)">Open</button></span>
    </Row>
</DataTable>
```

A column is `new DataColumn(key, label, width, Sortable: true)`; a column
of buttons has `Hidden: true` (its head is read out, not shown).

## MoreMenu

The "..." button and its menu, for the actions a row or a panel uses less
often. The entries are real buttons (`role="menuitem"`); Esc and a click
beside the menu close it, the arrow keys move between the entries, and the
focus goes back to the button. A click inside it does not reach the row
under it. A small script places the open menu in the window, so a table's
scroll box does not cut it off. A risky entry (it removes or stops
something) is in the danger tone's ink.

```razor
<MoreMenu Label="@($"More actions for {row.Name}")" Items="@(new MenuAction[]
{
    new("Investigation", EventCallback.Factory.Create(this, () => OpenInvestigationAsync(row))),
    new("Remove", EventCallback.Factory.Create(this, () => AskRemove(row)), Risky: true)
})" />
```

## Dialog

A centred form dialog on `FocusTrap`: the title, one line, the form and the
footer's buttons. Esc and the close button close it; when the form holds
typed text (`Dirty`) it asks first ("Keep editing" or "Discard"). A click
beside it does nothing, so a slip never loses a form. A page's Cancel button
calls `RequestCloseAsync()` (through `@ref`) to ask the same way. It
replaces the hand-made modals.

```razor
<Dialog @ref="_dialog" Open="_open" Heading="Add camera" Line="One form. Test the connection, then save."
        Dirty="_dirty" OnClose="() => _open = false">
    <ChildContent>... fields ...</ChildContent>
    <Footer>
        <button type="button" class="cam-btn" @onclick="() => _dialog.RequestCloseAsync()">Cancel</button>
        <button type="button" class="cam-btn is-key" @onclick="SaveAsync">Save camera</button>
    </Footer>
</Dialog>
```

## ConfirmDialog

"Ask first" for an action that removes or stops something: the question,
the words of what will happen and what stays, Cancel (it takes the focus,
and Esc is Cancel) and the action's own words, never "OK". While the
command runs both buttons wait (`Busy`); a refusal shows in it (`Error`)
and it stays open. Undo, where the command allows it, is the page's own
notice after the dialog closes.

```razor
<ConfirmDialog Open="_removing != null" Heading="@($"Remove {_removing?.Name}?")"
               Words="Its past sightings, alerts and plate reads stay in the records."
               ConfirmLabel="Remove camera" Busy="_busy" Error="@_error"
               OnConfirm="RemoveAsync" OnCancel="() => _removing = null" />
```

## MoreSettings

A closed "More settings" part inside a form or a panel: one button with a
short note of what is inside. It opens by itself when a field inside it has
an error (`HasError`), so an error is never hidden. `Label` changes the
button's words ("Details").

```razor
<MoreSettings Note="Group · role · direction · restricted area" HasError="@MoreHasError">
    ... fields ...
</MoreSettings>
```

## Field

One form field: a label tied to its input (`For` is the input's id), a
hint, and an error line that takes the hint's place. The page decides when
the error shows: after the person leaves the field, or on Save. The input
carries `class="uic-input"` (the older field rule leaves that class out,
and Field's sheet paints it) and `aria-describedby` from
`Field.DescribedBy(id, error, hint)`.

```razor
<Field For="cam-f-name" Label="Name" Required="true" Error="@Err("cam-f-name")" Hint="As people call it.">
    <input id="cam-f-name" class="uic-input" value="@_name" @oninput="..." @onblur="() => Touch("cam-f-name")"
           aria-describedby="@Field.DescribedBy("cam-f-name", Err("cam-f-name"), "As people call it.")" />
</Field>
```

## SummaryLine

The header's one line of counts ("6 cameras · 3 online · 1 offline"), put
in `PageHeader`'s `Line`. Numbers in JetBrains Mono, grouped in thousands
("1,000 people", UI-PLAN P2); a part with a tone
shows its number in the tone's ink, and the words always say what it is.

```razor
<PageHeader Title="Cameras &amp; devices">
    <Line><SummaryLine Parts="@(new TallyPart[] { new(6, "cameras"), new(1, "offline", Tone.Danger) })" /></Line>
</PageHeader>
```

## DetailPanel

The panel beside a table for the chosen row: 360 px on a wide screen, and
the page puts it under the table on a narrow one. The record's name in
18 px, one line under it, a badge on the right (`Aside`), optional small
tabs, the body and a row of actions (`Footer`).

```razor
<DetailPanel Heading="@chosen.Name" Line="@chosen.Place.Line">
    <Aside><StatusBadge Soft="true" Tone="Tone.Success" Text="Online" /></Aside>
    <ChildContent>... picture, facts, MoreSettings ...</ChildContent>
    <Footer><button type="button" class="cam-btn">Edit</button></Footer>
</DetailPanel>
```

## Pager

The line under a table the database pages (UI-PLAN P2): "1–25 of 1,000",
rows per page (25, 50 or 100; the page passes its own `Sizes`) and Previous
/ Next with "Page 1 of 40". The page keeps the page number and the rows per
page, asks the database for that page, and goes back to page 1 when the
filters or the rows per page change. A page past the end (the list
shrank) is the query's to fix: it answers with the last page. Numbers in
JetBrains Mono, grouped in thousands. The select carries `.uic-input`, so
the older field rule leaves it alone.

```razor
<Pager Label="Pages of people" Total="_page.Total" Page="_page.Page" PageSize="_page.PageSize"
       PageChanged="GoToPageAsync" PageSizeChanged="ChangePageSizeAsync" />
```
