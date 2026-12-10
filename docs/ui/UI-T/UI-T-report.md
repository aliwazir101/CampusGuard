# UI-T report: the TyreBook look

2026-12-10. Branch `ui/ui-t` from `0cd661b` (the TRIAL-1b tip), main checkout.
Nothing pushed, nothing merged, no pull request. No schema change, no new or
changed `IFaceDatabase` method, no new package.

The owner's decision of 2026-12-10: this look goes to the mall trial on
Saturday, so Part B changes the look only. Live, All activity, Alerts,
Unknown faces and the "no access" view changed in their stylesheets alone (no
`.razor`, no C#). Sign-in and change password moved their styles from an
inline `<style>` block into scoped sheets; their forms, fields and `@code`
are the ones they had.

## 1. Commits

| Commit | What |
|---|---|
| `a4b04cb` | UI-T-A: tokens, fonts, shell (sidebar, top bar, health banner), shared components, Overview, the guide and the mockup |
| `cc3d496` | UI-T-B: Live, All activity, Alerts, Unknown faces, sign-in, change password, the owner's four points, and this report |
| this commit | UI-T follow-up (section 13): the redesigned pages' fields take the tokens, the enrolment dialog has no text under 12 px, two sentences on the sign-in page (branch tip) |

## 2. Tokens and fonts

All in `CampusGuard.Web/wwwroot/css/campusguard-ui1-shell.css`, once in
`:root` (light) and once in `html[data-theme="dark"]`. The guide is
`docs/ui/DESIGN-GUIDE.md`, section "The look (UI-T)".

- **Fonts.** Outfit for text (`--ui-font`, `--ui-font-display`), JetBrains
  Mono for every number, time, ID, code, count and key hint
  (`--ui-font-mono`). Both are served from `wwwroot/fonts/` (one variable
  `woff2` each, with their OFL licence files); no request leaves the PC. The
  Inter and Space Grotesk files are gone; the two old font names now point at
  Outfit, so an older page that asks for them gets Outfit.
- **Ground and lines.** `--ui-ground`, `--ui-card`, `--ui-card-hover`,
  `--ui-row-alt`, `--ui-row-flag`, `--ui-bar`, `--ui-shell`, `--ui-border`,
  `--ui-border-strong`, `--ui-border-row`, `--ui-scroll`, `--ui-shadow`,
  `--ui-shadow-pop`.
- **Text.** `--ui-text`, `--ui-text-body`, `--ui-text-2`, `--ui-text-3`.
- **Meaning.** `--ui-action`, `--ui-critical`, `--ui-review`, `--ui-device`,
  `--ui-ok`, `--ui-plate`, `--ui-exit`, with `--ui-action-tint`,
  `--ui-action-line`, `--ui-action-fill`, `--ui-on-fill`, and per tone
  `--ui-tone-<tone>-fill`, `-tint`, `-line`. `Tones.Style()` hands a page
  `--uic-fill`, `--uic-ink`, `--uic-tint` and `--uic-line`.
- **Sizes.** `--ui-size-body` 14 px, `--ui-size-ui` 13.5 px, `--ui-size-sub`
  13 px, `--ui-size-note` 12.5 px, `--ui-size-label` 12 px, `--ui-size-title`
  21 px, `--ui-size-card-title` 15 px, `--ui-size-lead` 18 px (new in Part B:
  the title of a detail panel), `--ui-size-value` 23 px. Nothing is under
  12 px on a redesigned page.
- **Shape.** `--ui-radius` 10 px, `--ui-radius-card` 14 px,
  `--ui-radius-small` 8 px, `--ui-control` 36 px, `--ui-control-chip` 30 px,
  `--ui-control-small` 28 px, `--ui-row` 36 px, `--ui-gap` 14 px,
  `--ui-focus` for the focus ring.

## 3. The owner's four points (2026-12-10)

1. **Search hint at 1366 px.** The words are the same ("Search people,
   vehicles, alerts or devices") and so is what it searches. The hint needs
   234 px and the box has 177 px at 1366 px, so it now ends with "..."
   ("Search people, vehicles, alerts or de...") and never in the middle of a
   letter; an empty box also gives the hint the room it kept for the "clear"
   button. It shows whole at 1920 px (332 px of room). Not done: a shorter
   sentence. It would have to drop a word at every width; say so if you
   prefer that.
2. **Recent activity at 1920 px.** From 1500 px up the name column is 220 px,
   so time (88 px), name and device start together on the left; match
   (62 px), outcome (150 px) and action (174 px) keep their fixed widths and
   the device column takes what is left. Measured at 1920 px (left + width):
   time 259 + 88, name 347 + 220, device 567 + 580, match 1147 + 62, outcome
   1209 + 150, action 1359 + 174. Picture: `_check-overview-1920.png`.
3. **CLAUDE.md.** The design line now points at `docs/ui/DESIGN-GUIDE.md`,
   `docs/ui/COMPONENTS.md`, the tokens and the approved mockup, names the
   TyreBook look, and says not to copy the older pages.
4. **No CampusGuard program running.** Checked before the scratch run and
   again before each of its two restarts: 0 processes, 0 running services,
   0 listeners on 5142, 5193, 5194, 5210, 5291, 5300 and 5377.

## 4. Part B, page by page

- **Live** (`Live.razor.css`). Number cards as on Overview (uppercase 12 px
  label, the value in JetBrains Mono at 23 px); "needs attention" marks are
  pills (ink on tint); the feed is flush rows with the time in mono; buttons
  36 px, "Open ..." actions 28 px.
- **All activity** (`Activity.razor.css`). A card's strip is the tone's ink
  on its tint; the time and the plate are in mono; the plate's country line
  went from 9 px to 12 px. Compact view is a dense list (36 px rows, every
  second row shaded, a new row marked by a blue line on the left); from
  900 px up the outcome has one width on every row, so the names line up.
- **Alerts** (`Alerts.razor.css`). The list's severity block and the
  detail's strip are ink on tint; ages, times and step numbers in mono; the
  chosen alert has a blue line and the hover ground; the delivery history is
  a dense list.
- **Unknown faces** (`Unknowns.razor.css`). Tiles and the detail panel on
  the tokens; the strip is ink on tint with its times in mono; "Enrol as a
  new person" stays the one filled action; the tick box is a 36 px target.
- **No access** (`NoAccess.razor.css`). Its button is 36 px with a 10 px
  corner.
- **Sign-in** (`Login.razor`, new `Login.razor.css`). A white card on the
  grey ground, the blue shield, Outfit, 36 px fields with a 10 px corner, a
  blue button. Kept exactly: `POST /login-endpoint`, the antiforgery token,
  `name="username"` and `name="password"`, `required`, `autofocus`, both
  placeholders, every sentence and the error line. New: each label is tied
  to its field (`for` / `id`).
- **Change password** (`ChangePassword.razor`, new
  `ChangePassword.razor.css`). The same card. Kept exactly: the three
  bindings, the live "too short" / "fine" / "Passwords do not match yet."
  marks, the button and its handler; the `@code` block is byte-identical.
  The Bootstrap helper classes it used (`mb-3`, `text-muted`, `text-danger`)
  are replaced by its own.

Both sign-in sheets say `!important` on their fields' own rules only: the
older sheets paint every input with `!important`, and a test keeps it to
those rules.

## 5. Every wording change

Part A:
- Key hint "Ctrl K" is now "Ctrl+K".
- The top bar's date and time read "Thu 10/12/2026 · 06:05 PM PKT".
- The greeting ("Good evening, ...") moved from the top bar into the account
  menu; the top bar shows the name and the role.
- The sidebar's foot reads "v1.0.0 · NextGenZ". Its "Go to page" and
  "show or hide the menu" buttons moved to the top bar (same names).
- Overview: the table is headed "Recent activity" with the columns Time,
  Name or plate, Device, Match, Outcome, Action; the cameras list is headed
  "Cameras"; "Open daily report" is in the page header.

Part B:
- No sentence changed.
- The warning emoji in front of "Security Notice:" on the sign-in page is
  gone (the words stay).
- A hint that does not fit its box ends with "..." (the top bar's search,
  "Find an alert", "Find a face", "Find a delivery", "Find a file").

Follow-up (the owner's wording for the mall trial, 2026-12-10), sign-in page:
- "Enter your university or organization login ID." is now "Enter your
  login ID."
- "Security Notice: Authorized personnel only. All access transactions are
  recorded under campus security audit ledger guidelines." is now "Security
  Notice: Authorized staff only. Every sign-in is recorded."

## 6. What the mockup shows that the app does not have

Not built, because the app has no data or function behind them (nothing was
invented): the lock button in the top bar; the processor load and "last
heartbeat" figures; the period chips over the table; the "..." row menu; a
count badge on "Unknown faces" in the sidebar (the app counts open alerts
there); the to-do pills' wording (the app's own to-do lines are kept); the
11.5 px labels (the rule is 12 px or more).

## 7. Checks on a scratch run (Part B)

Empty `%TEMP%\cg-verify-20261210T174919`, port 5377, mock hardware, mock
rows only, no camera, headless Chrome driven by scripts from the session's
scratch folder. Every check below passed in its final run.

- **Sign-in and change password (25 checks).** The served form and its
  token; focus on the username; a wrong password comes back with "Invalid
  credentials"; the one-time password signs in and is sent to
  `/change-password`; every other page sends that account back there; the
  three fields mark "too short", "fine" and "Passwords do not match yet."
  while typing and hide what is typed; a wrong current password is refused
  ("Current password is incorrect."); the change is accepted, signs out and
  shows "Password changed. Sign in with your new password."; the one-time
  password file is deleted and the old password no longer works; the new one
  opens Overview; the account menu has "Change password" and "Sign out";
  "Sign out" ends the session. The audit trail has each step.
- **Shell (15).** Search lists and opens a result; Ctrl+K and its button
  open "Go to page", Enter goes, Esc closes; the theme button; the bell's
  drawer; the menu button folds the sidebar (236 px, 64 px, 236 px); the
  menu's links.
- **Live (3).** Needs attention, four cameras, five numbers, the feed; an
  action and a number card open their pages.
- **All activity (14).** Cards; the details drawer from a card and from a
  row, closed by Esc and by "Close"; Cards and Compact; "Pause live" and
  "Resume live"; the "ANPR" chip shows only the plate reads and "All" brings
  the rest back; "Show test records" brings the simulator's records in,
  marked as test, and takes them out again.
- **Alerts (13).** Choose an alert; "Acknowledge" (the database has one open
  alert fewer, the audit trail has it); "Rules and delivery"; a delivery
  line opens its details; "Edit" opens the rule form, "Save rule" saves (the
  database and the audit trail have it), "Cancel" closes.
- **Unknown faces (16).** Choose a face; the four actions; tick and untick;
  "Flag for security" and "Undo" (checked in the database); "Same as someone
  on record" finds a person by name; "Enrol as a new person" (below).
- **An Operator with one camera (4).** Lands on Live, sees one camera tile,
  has no Overview, Users or System in the menu, and gets the "no access"
  view on `/users`.
- **Pictures (8) and Overview (3).** Each page at 1366 x 768 and at 390 px:
  no sideways scroll, nothing under 12 px, both fonts loaded.

**"Enrol as a new person."** It is offered only when the snapshot file
exists, so the scratch run had a stand-in file (text bytes, not a picture).
The link carries the snapshot and the record number to the People page; the
enrolment dialog opens inside the window at 1366 x 768 (790 x 652 px) with
the name (`Unidentified_MMdd_HHmm`), the temporary ID (`TEMP-yyyyMMdd-HHmm`),
Visitor / Normal and the source snapshot filled in; "Save & Enroll" reaches
the server, which refused the stand-in ("... failed enrollment validation:
the photo could not be processed by face screening ...") and raised its own
"enrolment blocked" alert; nothing was enrolled; "Cancel" closes the dialog.

**Not covered here.** A finished enrolment, and any tile or card with a real
picture in it: both need a real face picture, which a session never opens.
In the scratch run every picture was its placeholder. Look at one real
snapshot and finish one enrolment in the trial kit rehearsal.

## 8. Things to know (flags)

- **Fields on Alerts, Unknown faces and the "Show" select** were still
  painted by the older sheets in Part B (a paler ground, a darker border, a
  7 px corner; navy in the dark theme). Two existing tests fence the fix
  from the new sheets: the shell sheet may only style shell classes
  (`ShellRules_AreScopedToShellClasses`) and a page or component sheet may
  not say `!important` (`ComponentAndPageStyles_UseUi1TokensOnly_...`).
  **Fixed in the follow-up** (section 13): the older rule leaves these
  fields out.
- **The enrolment dialog** belongs to the older People page: it works and
  fits the window, but its small print was 8 to 9 px (its own `.52rem` to
  `.57rem` rules). **Fixed in the follow-up** (section 13): 12 px or more.
- **Status strips and blocks** on All activity, Alerts, Unknown faces and
  Live are now the tone's ink on its tint (they were white text on a solid
  colour). A solid fill is kept for a page's one main action.
- **Click heights** are 36 px (buttons and fields), 30 px (chips) and 28 px
  (an action inside a row); the older rule was "at least 40 px". Four tests
  pinned 40 px and now pin the tokens (section 10).
- From Part A: Overview has a "Match" column (the stored score) and reads
  the same feed query as Live; scrollbars take the theme's colour; the
  health banner is restyled (state classes `is-fault` / `is-check`).

## 9. Older pages that look wrong in the new shell

Not redesigned in this batch; listed so nobody is surprised at the trial.

- `/users` and `/audit`: the pager and sort marks of `EnterpriseGrid.razor`
  show broken characters (already so before UI-T).
- `/users`: the gradient heading and the number cards are almost invisible
  in the light theme.
- The People page and its enrolment dialog, Vehicles, Cameras, Reports and
  the other older pages keep text under 12 px and their own colours; in the
  dark theme their navy cards sit on the new near-black ground.
- The bell's alert drawer: its `critical` / `warning` / `success` cards are
  repainted by the older sheets.

## 10. Tests

Build: 0 warnings, 0 errors. Full suite, once, with
`--blame-hang-timeout 10m`: 2770 passed, 0 failed, 2 skipped (the opt-in perf
harness), 2772 in all, 2 min 9 s. It ran a second time by mistake after the
last edit to the guide (a filter that was meant to pick the UI tests matched
every test): the same numbers, 1 min 58 s.

Changed because a class name, a height or a palette value changed (meaning
kept):

Part A
- `Ui1ShellContractTests`: `Tokens_AreTheApprovedPalette` (the approved
  values), `Sidebar_DrawsTheModel_AndDecidesNothingItself`,
  `Sidebar_IsBuiltFromRealLinksAndButtons_WithNamesForIconOnlyControls`,
  `Fonts_AreServedFromWwwroot_WithSwapAndTheirLicences` (Outfit and JetBrains
  Mono).
- `Ui2ComponentsTests`: `Panel_HasANamedRegion_AHeading_ABody_AndOptionalParts`,
  `StatusBadge_SaysItsWords_InItsTonesTokens`,
  `TheNewTokens_AreAdded_UnderNewNames`.
- `Ui4OverviewPageTests`: `ThePage_ReadsRealCounts_InTheAccountsScope`,
  `ThePage_IsBuiltFromTheSharedComponents_WithItsOwnGuardedClassNames`,
  `TheSheet_UsesTokensOnly_HasARuleForEveryClass_AndNoSmallText`.

Part B (each is one pinned height: 40 px became the token)
- `Ui4LivePageTests.TheSheet_UsesTokensOnly_HasARuleForEveryClass_AndNoSmallText`:
  `.lv-btn` is `var(--ui-control)`, `.lv-go` is `var(--ui-control-small)`.
- `Ui3AlertsPageTests.TheStylesheet_HasARuleForEveryClass_AndStylesButtonsUnderAParent`:
  `.alr-btn` is `var(--ui-control)`.
- `Ui3UnknownsPageTests.TheStylesheet_HasARuleForEveryClass_AndStylesButtonsUnderAParent`:
  `.unk-btn` and the `.unk-tick` target are `var(--ui-control)`.
- `Ui4SmallFixesTests.TheView_IsAPageForSignedInAccountsOnly_ThatReadsNothing`:
  `.na-go` is `var(--ui-control)`.

New
- Part A: `HealthBanner_UsesTheTokens_AndStateNamesTheOlderSheetsDoNotRepaint`,
  `EveryPill_ShowsItsInkOnItsTintAtFourPointFiveToOneOrBetter_InBothThemes`,
  `TextTokens_PassFourPointFiveToOne_OnEverySurface_InBothThemes`,
  `RecentActivity_IsADenseTableOfTheNewestRecords_WithOneActionEach`,
  `ARowsAction_Score_AndMark_AreAllActivitysOwn`.
- Part B: `Ui1ShellContractTests.SearchHint_EndsCleanly_WhenItDoesNotFit`,
  and `UiTLookTests` (32 cases): a page sheet takes colours, sizes and
  corners from the tokens, keeps a focus outline and no 40 px button; no
  `!important` in the five page sheets, and only on the fields' own rules in
  the two sign-in sheets; the shell has every token a page asks for; a
  status strip is ink on tint; numbers and times are in the mono font;
  sign-in is the form it was; change password keeps its fields and code;
  Overview's table keeps time, name and device together on a wide screen.

Follow-up (section 13): targeted UI tests only, by the owner's instruction
(the full suite runs in TRIAL-2 on master). 869 passed, 0 failed (the UI,
sign-in and People page test classes). Changed:
`UiTLookTests.SignIn_IsTheFormItAlwaysWas_InTheNewLook` pins the two new
sentences and that "university" is gone. New:
`UiTLookTests.TheOlderSheet_LeavesTheRedesignedPagesFields_ToTheirOwnSheets`
(the exception is inside `:where()`, and each field's own sheet paints it
from the tokens) and `UiTLookTests.TheEnrolmentDialog_HasNoTextUnderTwelvePixels`.

## 11. Screenshots

Outside the repository, mock data only.

- `D:\CGTmp\ui-t-shots\A\`: Part A (Overview and the shell; light and dark,
  1366 x 768 and 390 px; the older pages in the new shell).
- `D:\CGTmp\ui-t-shots\B\`: Part B. The six the brief asks for, light at
  1366 x 768: `live-`, `activity-`, `alerts-`, `unknowns-`, `signin-` and
  `change-password-light-1366x768.png` (a `-full` twin shows the whole page
  where it is longer than the window). The `_check-*.png` files are the
  check pictures: each page in the dark theme and at 390 px, Overview at
  1366 and 1920 px, the compact list, the drawers, the rule form, an
  acknowledged alert, a flagged face, the person picker, the enrolment
  dialog and the server's answer, the refused sign-in, the filled and the
  refused change-password form, the account menu, "Go to page", the search
  results, an Operator's Live page and the "no access" view.
  The follow-up (section 13) retook 47 of them on its own scratch run:
  every sign-in, change-password, Alerts, Unknown faces and All activity
  picture and the enrolment dialog, and added `_check-enrol-dialog-dark`,
  `_check-enrol-dialog-390`, `_check-enrol-dialog-add-person` and
  `_check-alerts-rule-form-dark`. The Live, Overview, search, "Go to page",
  bell drawer, Operator and "no access" pictures are from the Part B run
  (nothing on them changed).

## 12. Standing points

- **Background tasks.** The scratch dashboard (started three times, stopped
  three times), the heartbeat keeper and the test run were this session's
  own and are all stopped: 0 CampusGuard processes, nothing listening on
  5377 or 9377. No pilot process, live folder, live config or `current.txt`
  was touched; the TyreBook repository was only read.
- **Sign-in helper.** Node scripts in the session's scratch folder, never in
  the repository, deleted at the end. Every password was random, lived in
  the script's memory and was never printed; the one-time administrator
  password was read inside the script only.
- **Scratch folders.** `%TEMP%\cg-verify-20261210T174919` is deleted; no
  `cg-verify-*` folder is left. No real face picture was opened or made.
- **Push.** Nothing pushed. Ready to push: `a4b04cb` (Part A), `cc3d496`
  (Part B) and this commit (the follow-up), in that order, after the owner's
  gitleaks scan.

## 13. Follow-up (2026-12-10, the owner's answer to the Part B report)

Stylesheets and two sentences only: no `.razor` markup beyond the two
sentences, no C#.

**What changed**

1. **The redesigned pages' fields take the tokens.** The older sheet's
   "Inputs and filters" rule (`campusguard-security-template-v1.css`) now
   leaves out `.alr-input`, `.unk-input` and the shared "Show" select
   (`.uic-count-box`); the fields' own sheets were already written on the
   tokens and now show: white ground, a light line, a 10 px corner (dark:
   the card colour). The older rule's focus ring, placeholder colour and
   36 px height still apply to them.
2. **The enrolment dialog has no text under 12 px.** One block at the end
   of `Persons.razor.css` sets sizes only (12 px for labels, hints and
   steps; 13 px for fields, buttons, section titles and the error line).
   The dialog keeps its older look otherwise.
3. **Two sentences on the sign-in page** (section 5).

**A fault of this follow-up, found and fixed before the commit.** The first
form of the exception was a plain `:not(.alr-input)`. That made the older
rule heavier, and it began to win against the sign-in page's own field
rules: the sign-in and change-password fields came out grey with a 7 px
corner and lost the red line of a too-short password. The scratch walk of
the sign-in page showed it. The exception now sits in `:where()`, which
adds no weight; a test holds that form, and the comparison below shows that
no other field changed.

**Checks on a scratch run** (`%TEMP%`, port 5377, mock hardware and mock
simulator, mock rows, a headless browser; no CampusGuard program, service
or listener was found before either start). 94 checks, all passing in
their final runs:

- **Sign-in and change password: 31.** The whole first sign-in again (the
  form, a refused sign-in, the one-time password, the forced change, the
  live marks, sign-out). The two sentences read as asked; "university",
  "campus security" and "audit ledger" are gone; the fields have their own
  paint in both themes.
- **Unknown faces and the enrolment dialog: 29.** Fields on the tokens in
  both themes (search, camera select, note, person picker); the search
  field filters 3 -> 1 -> 3; flag and undo; the person picker finds a
  person. The dialog from "Enrol as a new person": 12, 13 and 14.7 px text
  only, inside the window at 1366 x 768 (790 x 686) and at 390 px, in both
  themes, "Save & Enroll", "Cancel" and the close button reachable, nothing
  cut or spilling; "Save & Enroll" reaches the server, which refuses the
  stand-in file; "Cancel" closes and nobody is added. The same dialog from
  "+ Add Person" with a chosen file: the same.
- **Alerts: 20.** The search field on the tokens in both themes and it
  filters 3 -> 1 -> 3; acknowledge (3 -> 2 open); "Rules and delivery" with
  its search field and two selects on the tokens, the rule select filters
  the sent lines 3 -> 1 -> 3; the rule form's text area and number field on
  the tokens in both themes; a number typed there is saved (10 -> 25, with
  its audit row).
- **All activity: 12.** The "Show" select on the tokens in both themes and
  at 390 px, and it still changes how many are shown; cards, drawer,
  compact rows.
- **Every other page: 2.** On 22 other pages (Overview, Live, People,
  Vehicles, Cameras, Users, Audit, Reports, Visitors, Incidents, access
  profiles, credentials, restricted areas, system health, system logs,
  Attendance, Analytics, Camera Matches, Entry/Exit, the two ANPR pages,
  change password) every field was measured with the new rule and with the
  rule as `cc3d496` has it, in the browser: 114 fields, light and dark,
  none differs. On the redesigned pages only the new fields differ.

**Still not proven** (as in section 7): a finished enrolment and a tile
with a real picture, because a scratch run may not use a real face picture.
One enrolment in the trial kit rehearsal covers both.

**Left as it is.** The dialog's colours are the older People page's: in the
light theme the snapshot card's file name and its green label are pale.
Sizes were the brief; colours wait for the People page's redesign.

**Standing points of the follow-up.** The scratch dashboard was started
twice and stopped twice (the first run is the one that showed the fault),
the heartbeat keeper likewise; 0 CampusGuard processes and nothing on 5377
or 9377 afterwards. The helper scripts and both scratch folders are
deleted. No password was printed; the stand-in snapshot files were text
bytes, never pictures. No full suite, by the owner's instruction.
