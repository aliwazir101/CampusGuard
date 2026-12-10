# CampusGuard dashboard: the menu

The menu is kept in one place: `CampusGuard.Web/Navigation/NavigationModel.cs`.
The sidebar (`NavMenu.razor`), the tab strip (`SectionTabs.razor`), the
"Go to page" palette (`CommandPalette.razor`) and the top bar's alert links
all read it. To add, move or rename a page in the menu, change the model and
its tests (`CampusGuard.Tests/Ui1NavigationModelTests.cs`); nothing else.

No page route and no page permission changed in UI-1. A page that is not in
someone's menu still answers by its address exactly as before: the menu only
decides what is offered, the page's own `[Authorize]` attribute decides who
may open it.

UI-2 added one page and its tab: **All activity > Latest records** (`/activity`),
for every role. It is the first tab, so "All activity" in the sidebar now
opens it. `/entry-exit` and `/camera-matches` are unchanged and stay as the
second and third tab. The tab was called "Live view" until UI-4b, which
renamed it so it is not confused with the Live page; the route is unchanged,
and the palette still finds it by "live view" (shown as "was Live view").

UI-4 split the old first page in two. **Overview** (`/`) is the
Administrator's page: what needs fixing today and how the system is doing.
**Live** (`/live`) is for every role, and it is the first item and the first
page of an Operator and a Viewer. A signed-in Operator or Viewer who asks for
`/` gets `/live`: the server redirects a full request before the page is
authorized (`Program.cs`, `NavigationModel.RedirectFor`), `Routes.razor` does
the same for a move inside the app, and sign-in lands on
`NavigationModel.LandingRoute(role)`.

## The menu

| Group | Item | Tab | Route | Page may be opened by | In the menu of |
| --- | --- | --- | --- | --- | --- |
| Daily work | Overview | Overview | `/` | Admin | Admin |
| Daily work | Live | Live | `/live` | everyone | everyone |
| Daily work | All activity | Latest records | `/activity` | everyone | everyone |
| Daily work | All activity | Entry and exit | `/entry-exit` | everyone | everyone |
| Daily work | All activity | Camera sightings | `/camera-matches` | everyone | everyone |
| Daily work | Alerts | Open alerts | `/alerts` | Admin, Operator | Admin, Operator |
| Daily work | Alerts | Unknown faces | `/unknowns` | everyone | everyone |
| Daily work | Alerts | Incidents | `/incidents` | everyone | everyone |
| Daily work | Visitors | Visitors | `/visitors` | everyone | everyone |
| Records | People & vehicles | People | `/persons` | everyone | everyone |
| Records | People & vehicles | Vehicles | `/vehicles` | everyone | everyone |
| Records | People & vehicles | Cards & tags | `/credentials` | everyone | Admin, Operator |
| Records | Reports | Attendance | `/attendance` | everyone | everyone |
| Records | Reports | Daily reports | `/reports` | everyone | everyone |
| Records | Reports | Trends | `/analytics` | everyone | everyone |
| Setup | Cameras & devices | Cameras & devices | `/cameras` | Admin | Admin |
| Setup | Access rules | Access profiles | `/access-profiles` | Admin | Admin |
| Setup | Access rules | Restricted areas | `/restricted-areas` | Admin | Admin |
| Setup | Users & roles | Users & roles | `/users` | Admin | Admin |
| Setup | System | Health | `/system-health` | everyone | Admin |
| Setup | System | Logs | `/system-logs` | Admin, Operator | Admin |
| Setup | System | Audit log | `/audit` | Admin | Admin |
| Setup | System | ANPR dataset | `/anpr-dataset` | Admin | Admin, only with `Ui:ShowSupportTools` |
| Setup | System | ANPR readiness | `/anpr-readiness` | Admin | Admin, only with `Ui:ShowSupportTools` |

24 pages. "Page may be opened by" is the page's own `[Authorize]` attribute; a
test fails if the model and a page ever disagree.

Rules:

- **Sidebar and palette** follow the last column. An item links to its first
  tab the account sees and is left out when it has none. For a Viewer,
  "Alerts" therefore leads to Unknown faces.
- **Tab strip** follows the page permission, so an Operator who opens System
  Health (from the system state link in the top bar, or by address) sees the
  tabs Health and Logs there, although Setup is not in the Operator's menu.
  Two per-tab limits also hold in the tab strip: Cards & tags is not shown to
  a Viewer, and the two ANPR tabs are shown only with `Ui:ShowSupportTools`.
  A section with one visible page has no tab strip.
- **Current page**: by path, without the query string and with sub-paths, so
  `/incidents?alertId=5` is Alerts > Incidents.
- **Change password** is in the account menu (top bar, right) and is the last
  line of the palette.
- An account whose role is neither Admin nor Operator gets the Viewer's menu.
- **A page the role does not include** (UI-4): a signed-in account gets the
  view "You do not have access to this page" (`/no-access`, not in the menu)
  with one button, "Go to Live". Inside the app `Routes.razor` shows it in
  place; a full page request is sent there by the cookie's `AccessDeniedPath`.
  Sign-in is only for someone who is not signed in. The one exception is
  Overview, where an Operator or a Viewer is taken to Live
  (`NavigationModel.AnswerWhenRefused`).

## Settings

`Ui:ShowSupportTools` (Web, default `false`): shows the two ANPR support pages
to an Admin, in the System section. With `false` they stay reachable by
address for an Admin. Nothing else is configurable.

## Open alerts: one number

The red number on "Alerts" in the sidebar, the number on the bell and
"N open alerts" in the alert drawer are one value (`OpenAlertCounter`): the
Alerts page's own query (the newest 100 alerts in the account's control-room
scope) counted for "not acknowledged". It is read again on every page change,
every 30 seconds, and at once after an alert is acknowledged on the Alerts
page. No number is shown at zero, or to an account that may not open the
Alerts page (a Viewer).

## Where the old menu items went

| Old group | Old item | Now |
| --- | --- | --- |
| Overview | Dashboard | Daily work > Overview (Admin) and Daily work > Live (everyone), since UI-4 |
| Live Operations | Live Entry / Exit | Daily work > All activity > Entry and exit |
| Live Operations | Camera Matches | Daily work > All activity > Camera sightings |
| Live Operations | Visitors | Daily work > Visitors |
| Live Operations | Vehicles / ANPR | Records > People & vehicles > Vehicles |
| Security Response | Alerts | Daily work > Alerts > Open alerts |
| Security Response | Incidents | Daily work > Alerts > Incidents |
| Security Response | Restricted Areas | Setup > Access rules > Restricted areas |
| Security Response | Unknown Persons | Daily work > Alerts > Unknown faces |
| Management | People Directory | Records > People & vehicles > People |
| Management | Cameras & Devices | Setup > Cameras & devices |
| Management | Credentials | Records > People & vehicles > Cards & tags |
| Management | Access Profiles | Setup > Access rules > Access profiles |
| Insights | Attendance | Records > Reports > Attendance |
| Insights | Reports | Records > Reports > Daily reports |
| Insights | Analytics | Records > Reports > Trends |
| Insights | ANPR Dataset Review | Setup > System > ANPR dataset (with `Ui:ShowSupportTools`) |
| Insights | ANPR Readiness | Setup > System > ANPR readiness (with `Ui:ShowSupportTools`) |
| System | System Health | Setup > System > Health |
| System | System Logs | Setup > System > Logs |
| System | Audit Logs | Setup > System > Audit log |
| System | Users & Roles | Setup > Users & roles |

The palette shows the old name on a line's second row ("was Camera Matches")
and finds a page by it.

## Keyboard

- `Ctrl+K`: "Go to page" (the button with that hint is in the top bar). Type
  part of a name, arrows to choose, Enter to open, Esc to close.
- `g` then a letter, outside a text box: `h` first page (Overview for an
  Administrator, Live for the others), `l` Live, `p` People, `v` Vehicles,
  `a` Attendance, `r` Daily reports, `c` Cameras & devices, `u` Users & roles,
  `s` Change password. A shortcut to a page that is not in
  the account's menu does nothing.

## Styling rules for the shell

- Shell styles live in `wwwroot/css/campusguard-ui1-shell.css`, loaded last.
  Every rule there names a `ui1-` class; a test fails on any other selector.
- The older global stylesheets repaint elements by class-name fragments with
  `!important` (`active`, `nav`, `sidebar`, `top`, `search`, `status`, `title`,
  `panel`, `critical`, `warning` and more). Shell class names avoid those
  words (the state class is `is-current`); a test keeps the list.
- Colours are the tokens at the top of that file, one meaning each: action
  blue, critical red (open alerts only), needs-review amber, device slate, OK
  green. Since UI-T the sidebar and the top bar are white in the light theme
  and follow the theme like everything else; sizes, corners and click
  heights are tokens in the same place (`docs/ui/DESIGN-GUIDE.md`).
- Fonts are served from `wwwroot/fonts/`: Outfit for text and JetBrains Mono
  for numbers, with their OFL licences and `SOURCES.txt`. The older sheets
  ask for "Inter" and "Space Grotesk" by name; both names load the Outfit
  file. Nothing is loaded from another host; a test scans the Web sources
  for it.

## The shell since UI-T

- **Sidebar** (236 px, white): the shield and "CampusGuard", the site name
  under it (`Dashboard:SiteName`), the menu, and "v<version> · NextGenZ" at
  the foot. Each menu line is a bordered box; the open one has the blue
  tint. The red number on "Alerts" is a JetBrains Mono pill. The sidebar has
  no button of its own.
- **Top bar** (56 px, white), left to right: the menu button (it folds the
  sidebar to icons on a wide screen, and shows or hides the menu on a narrow
  one; `aria-expanded` says which), the search box, the date and time (the
  time in JetBrains Mono), the system state link, the account button with
  the name and the role (its menu holds the greeting, Change password and
  Sign out), the theme button, the bell, and "Go to page" with its `Ctrl+K`
  hint.
- **Health banner** (`HealthBanner.razor`): the tone's tint with its ink for
  the title; its states are `is-fault` and `is-check`.
- **At 900 px and under** the menu is not a drawer over the page: it stacks
  above the top bar as a wrapping block of the same boxes, closed until the
  menu button opens it. At 640 px and under the top bar is two rows: the
  menu button, the search box and "Go to page", then the clock, the system
  state, the account, the theme and the bell.
