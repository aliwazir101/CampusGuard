using System.Globalization;
using System.Text.RegularExpressions;
using CampusGuard.Web.Components.UI;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;

namespace CampusGuard.Tests;

/// <summary>
/// UI-2: the shared components under <c>Components/UI/</c>, rendered for real
/// (static HTML, as <see cref="Ui1SectionTabsTests"/> does), and their source
/// contracts: UI-1 tokens only, class names the older sheets do not repaint,
/// a stylesheet and a documented example each, and no existing page changed
/// to use them in this batch.
/// </summary>
public class Ui2ComponentsTests
{
    private static readonly string[] ComponentNames =
        ["PageHeader", "Panel", "StatusBadge", "FilterChips", "TopNSelect", "EmptyState", "SideDrawer", "FocusTrap", "EvidencePicture"];

    // ---- rendered ------------------------------------------------------

    [Fact]
    public async Task PageHeader_ShowsTitlePurposeAndActions()
    {
        string html = await RenderAsync<PageHeader>(new()
        {
            [nameof(PageHeader.Title)] = "All activity",
            [nameof(PageHeader.Purpose)] = "Every device on one page. Newest record on top.",
            [nameof(PageHeader.Actions)] = Fragment("<button type=\"button\">Pause live</button>")
        });

        Assert.Matches(@"<h1 class=""uic-lead-h""[^>]*>All activity</h1>", html);
        Assert.Matches(@"<p class=""uic-lead-why""[^>]*>Every device on one page\. Newest record on top\.</p>", html);
        Assert.Matches(@"<div class=""uic-lead-acts""[^>]*><button type=""button"">Pause live</button></div>", html);

        string bare = await RenderAsync<PageHeader>(new() { [nameof(PageHeader.Title)] = "People" });
        Assert.DoesNotContain("uic-lead-why", bare);
        Assert.DoesNotContain("uic-lead-acts", bare);
        Assert.Single(Regex.Matches(bare, "<h1"));
    }

    [Fact]
    public async Task Panel_HasANamedRegion_AHeading_ABody_AndOptionalParts()
    {
        string html = await RenderAsync<Panel>(new()
        {
            [nameof(Panel.Heading)] = "Observations",
            [nameof(Panel.Description)] = "What cameras and ANPR saw.",
            [nameof(Panel.HeadingExtra)] = Fragment("<span>Live</span>"),
            [nameof(Panel.Tools)] = Fragment("<select></select>"),
            [nameof(Panel.ChildContent)] = Fragment("<p>rows</p>"),
            [nameof(Panel.Footer)] = Fragment("Showing 10 of 42 today"),
            [nameof(Panel.Scroll)] = true
        });

        Assert.Matches(@"<section class=""uic-box"" aria-label=""Observations""", html);
        Assert.Matches(@"<h2 class=""uic-box-h""[^>]*>Observations</h2><span>Live</span>", Regex.Replace(html, @">\s+<", "><"));
        Assert.Contains("What cameras and ANPR saw.", html);
        Assert.Matches(@"<div class=""uic-box-tools""[^>]*><select></select></div>", html);
        Assert.Matches(@"<div class=""uic-box-body is-scroll""[^>]*><p>rows</p></div>", html);
        Assert.Matches(@"<div class=""uic-box-foot""[^>]*>Showing 10 of 42 today</div>", html);

        string bare = await RenderAsync<Panel>(new()
        {
            [nameof(Panel.Heading)] = "Access records",
            [nameof(Panel.AriaLabel)] = "Entries and exits"
        });
        Assert.Contains("aria-label=\"Entries and exits\"", bare);
        Assert.DoesNotContain("uic-box-why", bare);
        Assert.DoesNotContain("uic-box-tools", bare);
        Assert.DoesNotContain("uic-box-foot", bare);
        Assert.DoesNotContain("is-scroll", bare);

        // UI-T: Flush takes the body's padding away (a table or a list of rows runs to the card's edge).
        Assert.DoesNotContain("data-uic-flush", html);
        Assert.DoesNotContain("data-uic-flush", bare);
        string flush = await RenderAsync<Panel>(new()
        {
            [nameof(Panel.Heading)] = "To do",
            [nameof(Panel.Flush)] = true
        });
        Assert.Matches(@"<div class=""uic-box-body\s*"" data-uic-flush=""true""", flush);
        Assert.Contains(".uic-box-body[data-uic-flush]", ReadSource("CampusGuard.Web", "Components", "UI", "Panel.razor.css"));
    }

    [Theory]
    [InlineData(Tone.Info, "info", "--ui-action")]
    [InlineData(Tone.Success, "success", "--ui-ok")]
    [InlineData(Tone.Warning, "warning", "--ui-review")]
    [InlineData(Tone.Danger, "danger", "--ui-critical")]
    [InlineData(Tone.Device, "device", "--ui-device")]
    [InlineData(Tone.Plate, "plate", "--ui-plate")]
    [InlineData(Tone.Exit, "exit", "--ui-exit")]
    [InlineData(Tone.Neutral, "neutral", "--ui-text-2")]
    public async Task StatusBadge_SaysItsWords_InItsTonesTokens(Tone tone, string key, string ink)
    {
        string html = await RenderAsync<StatusBadge>(new()
        {
            [nameof(StatusBadge.Tone)] = tone,
            [nameof(StatusBadge.Text)] = "Plate <read>"
        });

        Assert.Contains("Plate &lt;read&gt;", html);                       // words, encoded
        Assert.Contains($"data-tone=\"{key}\"", html);
        Assert.Contains($"--uic-fill: var(--ui-tone-{key}-fill);", html);
        Assert.Contains($"--uic-ink: var({ink});", html);
        Assert.Contains($"--uic-tint: var(--ui-tone-{key}-tint);", html);   // UI-T: the pill's ground and its line
        Assert.Contains($"--uic-line: var(--ui-tone-{key}-line);", html);
        Assert.DoesNotContain("is-soft", html);

        string soft = await RenderAsync<StatusBadge>(new()
        {
            [nameof(StatusBadge.Tone)] = tone,
            [nameof(StatusBadge.Soft)] = true,
            [nameof(StatusBadge.ChildContent)] = Fragment("<b>Exit</b>")
        });
        Assert.Contains("class=\"uic-tag is-soft\"", soft);
        Assert.Contains("<b>Exit</b>", soft);
    }

    [Fact]
    public async Task FilterChips_AreButtons_WithOneChosen_CountsAndADisabledNote()
    {
        IReadOnlyList<ChipOption> options =
        [
            new("all", "All", 42),
            new("camera", "Cameras", 40),
            new("anpr", "ANPR", 2),
            new("card", "Card readers", Disabled: true, DisabledNote: "none connected yet")
        ];

        string html = await RenderAsync<FilterChips>(new()
        {
            [nameof(FilterChips.Label)] = "Devices",
            [nameof(FilterChips.Options)] = options,
            [nameof(FilterChips.Value)] = "camera"
        });

        Assert.Matches(@"<div class=""uic-picks"" role=""group"" aria-label=""Devices""", html);
        var buttons = Regex.Matches(html, @"<button type=""button"" class=""uic-pick""[^>]*>").Select(m => m.Value).ToList();
        Assert.Equal(4, buttons.Count);
        Assert.Single(buttons, b => b.Contains("aria-pressed=\"true\""));
        Assert.Contains("aria-pressed=\"true\"", buttons[1]);
        Assert.Single(buttons, b => Regex.IsMatch(b, @"\sdisabled"));
        Assert.Matches(@"\sdisabled", buttons[3]);

        Assert.Equal(3, Regex.Matches(html, "uic-pick-n\"").Count);           // a count on each usable chip
        Assert.Matches(@"<span class=""uic-pick-note""[^>]*>none connected yet</span>", html);
        Assert.Contains(">40<", html);
    }

    [Theory]
    [InlineData(10)]
    [InlineData(50)]
    public async Task TopNSelect_OffersTenTwentyFiftyAHundred_WithTheValueChosen(int value)
    {
        string html = await RenderAsync<TopNSelect>(new()
        {
            [nameof(TopNSelect.Value)] = value,
            [nameof(TopNSelect.AriaLabel)] = "Observations to show"
        });

        Assert.Contains("aria-label=\"Observations to show\"", html);
        Assert.Equal(
            new[] { "Top 10", "Top 20", "Top 50", "Top 100" },
            Regex.Matches(html, @"<option[^>]*>([^<]+)</option>").Select(m => m.Groups[1].Value));

        var chosen = Regex.Matches(html, @"<option value=""(\d+)""[^>]*\sselected[^>]*>").Select(m => m.Groups[1].Value).ToList();
        Assert.Equal(new[] { value.ToString(CultureInfo.InvariantCulture) }, chosen);
        Assert.Equal(new[] { 10, 20, 50, 100 }, TopNSelect.DefaultOptions);
    }

    [Fact]
    public async Task EmptyState_ExplainsItself_Calmly()
    {
        string html = await RenderAsync<EmptyState>(new()
        {
            [nameof(EmptyState.Title)] = "No entry or exit records yet.",
            [nameof(EmptyState.Line)] = "They appear here when a face terminal is connected."
        });

        // The heading is not a paragraph: the older sheet paints every p muted.
        Assert.Matches(@"<div class=""uic-none-h""[^>]*>No entry or exit records yet\.</div>", html);
        Assert.Contains(">They appear here when a face terminal is connected.</p>", html);
        Assert.Contains("uic-none-h", html);
        Assert.Contains("uic-none-line", html);
        Assert.Matches(@"<svg class=""uic-none-icon""[^>]*aria-hidden=""true""", html);
        Assert.DoesNotContain("uic-none-act", html);
        Assert.DoesNotContain("role=\"alert\"", html);                     // an empty list is not an error
        Assert.DoesNotContain("error", html, StringComparison.OrdinalIgnoreCase);

        string withAction = await RenderAsync<EmptyState>(new()
        {
            [nameof(EmptyState.Title)] = "No vehicles yet",
            [nameof(EmptyState.ChildContent)] = Fragment("<a href=\"/vehicles\">Open vehicles</a>")
        });
        Assert.Matches(@"<div class=""uic-none-act""[^>]*><a href=""/vehicles"">Open vehicles</a></div>", withAction);
        Assert.DoesNotContain("uic-none-line", withAction);
    }

    [Fact]
    public async Task SideDrawer_IsADialogOnlyWhileOpen_WithACloseButtonThatTakesTheFocus()
    {
        var parameters = new Dictionary<string, object?>
        {
            [nameof(SideDrawer.Heading)] = "Amna Riaz",
            [nameof(SideDrawer.ChildContent)] = Fragment("<p>details</p>"),
            [nameof(SideDrawer.Footer)] = Fragment("<a href=\"/persons\">Open person</a>")
        };

        string closed = await RenderAsync<SideDrawer>(new(parameters) { [nameof(SideDrawer.Open)] = false });
        Assert.DoesNotContain("role=\"dialog\"", closed);
        Assert.DoesNotContain("details", closed);

        string open = await RenderAsync<SideDrawer>(new(parameters) { [nameof(SideDrawer.Open)] = true });
        Assert.Matches(@"<div class=""uic-trap"" data-uic-trap=""t[0-9a-f]{10}""", open);
        Assert.Matches(@"<div class=""uic-sheet"" role=""dialog"" aria-modal=""true"" aria-label=""Amna Riaz""", open);
        Assert.Matches(@"<button type=""button"" class=""uic-sheet-x"" data-uic-first[^>]*>Close</button>", open);
        Assert.Matches(@"<button type=""button"" class=""uic-sheet-shade"" tabindex=""-1"" aria-label=""Close""", open);
        Assert.Contains("<p>details</p>", open);
        Assert.Contains("<a href=\"/persons\">Open person</a>", open);

        // Esc, the trap and the focus return are wired in the source.
        string source = ReadSource("CampusGuard.Web", "Components", "UI", "SideDrawer.razor");
        Assert.Contains("<FocusTrap Active=\"Open\">", source);
        Assert.Contains("e.Key == \"Escape\" ? OnClose.InvokeAsync()", source);
    }

    [Fact]
    public async Task FocusTrap_RendersItsContentOnlyWhileActive_AndItsScriptTrapsTabAndReturnsFocus()
    {
        string idle = await RenderAsync<FocusTrap>(new()
        {
            [nameof(FocusTrap.Active)] = false,
            [nameof(FocusTrap.ChildContent)] = Fragment("<button>inside</button>")
        });
        Assert.DoesNotContain("inside", idle);

        string active = await RenderAsync<FocusTrap>(new()
        {
            [nameof(FocusTrap.ChildContent)] = Fragment("<button>inside</button>")
        });
        Assert.Matches(@"<div class=""uic-trap"" data-uic-trap=""t[0-9a-f]{10}""[^>]*><button>inside</button></div>", active);

        string script = ReadSource("CampusGuard.Web", "Components", "UI", "FocusTrap.razor.js");
        Assert.Contains("export function watch()", script);
        Assert.Contains("export function engage(id, autoFocus)", script);
        Assert.Contains("export function release(id)", script);
        Assert.Contains("event.key !== 'Tab'", script);
        Assert.Contains("opener.focus()", script);
        Assert.Contains("element.tabIndex >= 0", script);                  // tabindex="-1" is not a Tab stop
        Assert.DoesNotContain("localStorage", script);
        Assert.DoesNotContain("http", script);

        // The wrapper adds no box of its own.
        Assert.Contains("display: contents;", ReadSource("CampusGuard.Web", "Components", "UI", "FocusTrap.razor.css"));
    }

    [Fact]
    public void ThePalette_KeepsTabInside_AndReturnsTheFocus_ThroughFocusTrap()
    {
        // The UI-1 leftover: Ctrl K opened a dialog that Tab could leave, and closing
        // it dropped the focus on the page body.
        string palette = ReadSource("CampusGuard.Web", "Components", "Common", "CommandPalette.razor");

        Assert.Contains("@using CampusGuard.Web.Components.UI", palette);
        Assert.Single(Regex.Matches(palette, "<FocusTrap "));
        int open = palette.IndexOf("<FocusTrap Active=\"_isOpen\" AutoFocus=\"false\">", StringComparison.Ordinal);
        int dialog = palette.IndexOf("role=\"dialog\" aria-modal=\"true\"", StringComparison.Ordinal);
        int close = palette.IndexOf("</FocusTrap>", StringComparison.Ordinal);
        Assert.True(open >= 0 && open < dialog && dialog < close, "The dialog sits inside the trap.");

        // The palette still focuses its own text box, and its rows stay out of the Tab order
        // (the arrow keys choose a row), so Tab has one stop and stays on it.
        Assert.Contains("await _searchInput.FocusAsync();", palette);
        Assert.Contains("tabindex=\"-1\"", palette);
        Assert.Contains("case \"Escape\":", palette);
    }

    // ---- tones and tokens ----------------------------------------------

    [Fact]
    public void Tone_HasTheSevenAgreedValues_AndExit()
    {
        Assert.Equal(
            new[] { "Info", "Success", "Warning", "Danger", "Device", "Plate", "Exit", "Neutral" },
            Enum.GetNames<Tone>());
    }

    [Fact]
    public void EveryTone_MapsToTokensTheShellSheetDefines_InBothThemes()
    {
        var (light, dark) = ShellTokens();

        foreach (var tone in Enum.GetValues<Tone>())
        {
            Assert.True(light.ContainsKey(tone.FillToken()), $"{tone}: {tone.FillToken()} is not in :root.");
            Assert.True(light.ContainsKey(tone.InkToken()), $"{tone}: {tone.InkToken()} is not in :root.");
            Assert.True(dark[tone.InkToken()] != light[tone.InkToken()], $"{tone}: {tone.InkToken()} has no dark value.");
        }
    }

    [Theory]
    [InlineData(Tone.Info)]
    [InlineData(Tone.Success)]
    [InlineData(Tone.Warning)]
    [InlineData(Tone.Danger)]
    [InlineData(Tone.Device)]
    [InlineData(Tone.Plate)]
    [InlineData(Tone.Exit)]
    [InlineData(Tone.Neutral)]
    public void EveryFill_CarriesWhiteTextAtFourPointFiveToOneOrBetter_InBothThemes(Tone tone)
    {
        var (light, dark) = ShellTokens();
        string onFill = light["--ui-on-fill"];
        Assert.Equal("#FFFFFF", onFill);

        string lightFill = light[tone.FillToken()];
        string darkFill = dark.GetValueOrDefault(tone.FillToken(), lightFill);

        Assert.True(Contrast(lightFill, onFill) >= 4.5, $"{tone} light {lightFill}: {Contrast(lightFill, onFill):F2}:1");
        Assert.True(Contrast(darkFill, onFill) >= 4.5, $"{tone} dark {darkFill}: {Contrast(darkFill, onFill):F2}:1");

        // The same meaning as text on a card passes too, in each theme.
        Assert.True(Contrast(light[tone.InkToken()], light["--ui-card"]) >= 4.5, $"{tone} ink, light");
        Assert.True(Contrast(dark[tone.InkToken()], dark["--ui-card"]) >= 4.5, $"{tone} ink, dark");
    }

    // UI-T: a status pill is the tone's ink on its tint, with a thin line.
    [Theory]
    [InlineData(Tone.Info)]
    [InlineData(Tone.Success)]
    [InlineData(Tone.Warning)]
    [InlineData(Tone.Danger)]
    [InlineData(Tone.Device)]
    [InlineData(Tone.Plate)]
    [InlineData(Tone.Exit)]
    [InlineData(Tone.Neutral)]
    public void EveryPill_ShowsItsInkOnItsTintAtFourPointFiveToOneOrBetter_InBothThemes(Tone tone)
    {
        var (light, dark) = ShellTokens();

        Assert.True(light.ContainsKey(tone.TintToken()), $"{tone}: {tone.TintToken()} is not in :root.");
        Assert.True(dark[tone.TintToken()] != light[tone.TintToken()], $"{tone}: {tone.TintToken()} has no dark value.");

        double onLight = Contrast(light[tone.InkToken()], light[tone.TintToken()]);
        double onDark = Contrast(dark[tone.InkToken()], dark[tone.TintToken()]);
        Assert.True(onLight >= 4.5, $"{tone} pill, light: {onLight:F2}:1");
        Assert.True(onDark >= 4.5, $"{tone} pill, dark: {onDark:F2}:1");

        // The line is a see-through colour, so it has a value in each theme's block.
        string css = ReadSource("CampusGuard.Web", "wwwroot", "css", "campusguard-ui1-shell.css");
        Assert.Equal(2, Regex.Matches(css, Regex.Escape(tone.LineToken()) + @":\s*rgba\(").Count);
    }

    // UI-T: every text colour on every surface it can stand on, in both themes.
    [Fact]
    public void TextTokens_PassFourPointFiveToOne_OnEverySurface_InBothThemes()
    {
        var (light, dark) = ShellTokens();

        foreach (var (theme, name) in new[] { (light, "light"), (dark, "dark") })
        {
            foreach (string text in new[] { "--ui-text", "--ui-text-body", "--ui-text-2", "--ui-text-3" })
                foreach (string surface in new[] { "--ui-ground", "--ui-card", "--ui-card-hover", "--ui-row-alt", "--ui-row-flag", "--ui-bar" })
                {
                    double ratio = Contrast(theme[text], theme[surface]);
                    Assert.True(ratio >= 4.5, $"{text} on {surface}, {name}: {ratio:F2}:1");
                }

            // The chosen menu line and the chosen chip: the action blue on its tint.
            double chosen = Contrast(theme["--ui-action"], theme["--ui-action-tint"]);
            Assert.True(chosen >= 4.5, $"--ui-action on --ui-action-tint, {name}: {chosen:F2}:1");
            Assert.True(Contrast(theme["--ui-action"], theme["--ui-bar"]) >= 4.5, $"--ui-action on --ui-bar, {name}");
        }
    }

    [Fact]
    public void TheNewTokens_AreAdded_UnderNewNames()
    {
        var (light, dark) = ShellTokens();

        Assert.Equal("#4338CA", light["--ui-plate"]);
        Assert.Equal("#0369A1", light["--ui-exit"]);
        Assert.Equal("#A5B4FC", dark["--ui-plate"]);
        Assert.Equal("#7DD3FC", dark["--ui-exit"]);

        // The two slate fills are one step lighter on dark; the others are the same in both themes.
        Assert.Equal("#334155", light["--ui-tone-device-fill"]);
        Assert.Equal("#475569", dark["--ui-tone-device-fill"]);
        Assert.Equal("#475569", light["--ui-tone-neutral-fill"]);
        Assert.Equal("#64748B", dark["--ui-tone-neutral-fill"]);
        foreach (string same in new[] { "info", "success", "warning", "danger", "plate", "exit" })
            Assert.Equal(light[$"--ui-tone-{same}-fill"], dark[$"--ui-tone-{same}-fill"]);

        // UI-T: the action blue is the mockup's; Ui1ShellContractTests.Tokens_AreTheApprovedPalette pins the palette.
        Assert.Equal("#2563EB", light["--ui-action"]);
        Assert.Equal("#60A5FA", dark["--ui-action"]);
        Assert.Equal("#2563EB", light["--ui-action-fill"]);
        Assert.Equal("#B91C1C", light["--ui-critical-fill"]);
    }

    // ---- source contracts ----------------------------------------------

    [Fact]
    public void EveryComponent_HasItsStylesheet_AndAnExampleInTheDocument()
    {
        string folder = Path.Combine(RepoRoot(), "CampusGuard.Web", "Components", "UI");
        string document = ReadSource("docs", "ui", "COMPONENTS.md");

        var found = Directory.EnumerateFiles(folder, "*.razor").Select(Path.GetFileNameWithoutExtension).OrderBy(n => n).ToList();
        Assert.Equal(ComponentNames.OrderBy(n => n), found);

        foreach (string name in ComponentNames)
        {
            Assert.True(File.Exists(Path.Combine(folder, name + ".razor.css")), $"{name} has no stylesheet.");
            Assert.Contains($"## {name}", document);
            Assert.Contains($"<{name}", document);
        }
    }

    [Fact]
    public void ComponentAndPageStyles_UseUi1TokensOnly_AndClassNamesTheOlderSheetsDoNotRepaint()
    {
        var sheets = Directory
            .EnumerateFiles(Path.Combine(RepoRoot(), "CampusGuard.Web", "Components", "UI"), "*.razor.css")
            .Append(Path.Combine(RepoRoot(), "CampusGuard.Web", "Components", "Pages", "Activity.razor.css"))
            .Append(Path.Combine(RepoRoot(), "CampusGuard.Web", "Components", "Pages", "Alerts.razor.css"))
            .Append(Path.Combine(RepoRoot(), "CampusGuard.Web", "Components", "Pages", "Unknowns.razor.css"))
            .Where(File.Exists)
            .ToList();
        Assert.True(sheets.Count >= ComponentNames.Length);

        foreach (string sheet in sheets)
        {
            string file = Path.GetFileName(sheet);
            string css = Regex.Replace(File.ReadAllText(sheet), @"/\*.*?\*/", "", RegexOptions.Singleline);

            // No colour of its own: every colour is a token (or made from tokens).
            Assert.False(Regex.IsMatch(css, @"#[0-9a-fA-F]{3,8}\b"), $"{file} has a hex colour.");
            Assert.False(Regex.IsMatch(css, @"\brgba?\("), $"{file} has an rgb colour.");
            foreach (Match variable in Regex.Matches(css, @"var\((--[a-z0-9-]+)"))
                Assert.True(
                    variable.Groups[1].Value.StartsWith("--ui-", StringComparison.Ordinal) ||
                    variable.Groups[1].Value.StartsWith("--uic-", StringComparison.Ordinal),
                    $"{file} reads {variable.Groups[1].Value}.");

            // Class names: the component or page prefix, or a state ("is-"), and no repainted word.
            var classes = Regex.Matches(css, @"\.([a-zA-Z_][a-zA-Z0-9_-]*)").Select(m => m.Groups[1].Value).Distinct().ToList();
            foreach (string name in classes)
            {
                Assert.True(Regex.IsMatch(name, "^(uic|act|alr|unk|is)-[a-z0-9-]+$"), $"{file}: class \"{name}\" has no agreed prefix.");
                foreach (string word in UiClassNameRules.RepaintedWords)
                    Assert.False(name.Contains(word, StringComparison.Ordinal), $"{file}: the class \"{name}\" contains \"{word}\".");
            }

            // The older sheets strip box-shadow from buttons with !important: focus is an outline.
            Assert.DoesNotContain("!important", css);
        }
    }

    [Fact]
    public void ComponentMarkup_UsesOnlyTheGuardedClassNames()
    {
        foreach (string file in Directory.EnumerateFiles(Path.Combine(RepoRoot(), "CampusGuard.Web", "Components", "UI"), "*.razor"))
        {
            string markup = File.ReadAllText(file);

            // class="x @(Flag ? "is-y" : "")" reads as class="x is-y".
            string flat = Regex.Replace(markup, @"@\(\w+ \? ""([a-z0-9-]*)"" : """"\)", "$1");
            foreach (Match attribute in Regex.Matches(flat, "class=\"([^\"]*)\""))
            {
                foreach (string name in attribute.Groups[1].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                    Assert.True(Regex.IsMatch(name, "^(uic|is)-[a-z0-9-]+$"), $"{Path.GetFileName(file)}: class \"{name}\".");
            }

            Assert.Equal(Regex.Matches(markup, "<svg ").Count, Regex.Matches(markup, @"<svg [^>]*aria-hidden=""true""").Count);
            Assert.DoesNotContain(markup, c => c > 0x2000);                 // no emoji or pictographs
        }
    }

    [Fact]
    public void OnlyTheRebuiltPages_UseTheComponents()
    {
        string components = Path.Combine(RepoRoot(), "CampusGuard.Web", "Components");
        var users = Directory.EnumerateFiles(components, "*.razor", SearchOption.AllDirectories)
            .Where(file => !file.Contains(Path.Combine("Components", "UI") + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            .Where(file => Regex.IsMatch(File.ReadAllText(file), @"<(PageHeader|Panel|StatusBadge|FilterChips|TopNSelect|EmptyState|SideDrawer|FocusTrap|EvidencePicture)\b"))
            .Select(file => Path.GetFileName(file))
            .OrderBy(name => name)
            .ToList();

        // UI-2: the new page, and the palette (FocusTrap: the UI-1 leftover of step 5).
        // UI-3: Alerts and Unknown faces. UI-4: Live, Overview and the "no access" view. Every other page keeps its old markup until its own batch.
        Assert.Equal(
            new[] { "Activity.razor", "Alerts.razor", "CommandPalette.razor", "Live.razor", "NoAccess.razor", "Overview.razor", "Unknowns.razor" },
            users);
    }

    // ---- helpers -------------------------------------------------------

    private static RenderFragment Fragment(string markup) => builder => builder.AddMarkupContent(0, markup);

    private static async Task<string> RenderAsync<TComponent>(Dictionary<string, object?> parameters)
        where TComponent : IComponent
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IJSRuntime>(new NoScript());

        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        return await renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<TComponent>(ParameterView.FromDictionary(parameters))).ToHtmlString());
    }

    /// <summary>Static rendering never calls into the browser.</summary>
    private sealed class NoScript : IJSRuntime
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) =>
            throw new InvalidOperationException("No browser in a render test.");

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) =>
            throw new InvalidOperationException("No browser in a render test.");
    }

    /// <summary>The token blocks of the shell sheet: <c>:root</c> and the dark theme.</summary>
    private static (Dictionary<string, string> Light, Dictionary<string, string> Dark) ShellTokens()
    {
        string css = ReadSource("CampusGuard.Web", "wwwroot", "css", "campusguard-ui1-shell.css");
        css = Regex.Replace(css, @"/\*.*?\*/", "", RegexOptions.Singleline);

        Dictionary<string, string> Block(string selector)
        {
            int start = css.IndexOf(selector + " {", StringComparison.Ordinal);
            Assert.True(start >= 0, $"No {selector} block.");
            string block = css[start..css.IndexOf('}', start)];
            return Regex.Matches(block, @"(--ui-[a-z0-9-]+):\s*(#[0-9A-Fa-f]{6});")
                .ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value.ToUpperInvariant());
        }

        var light = Block(":root");
        var dark = new Dictionary<string, string>(light);
        foreach (var (token, value) in Block("html[data-theme=\"dark\"]"))
            dark[token] = value;
        return (light, dark);
    }

    /// <summary>WCAG 2 contrast ratio of two #RRGGBB colours.</summary>
    internal static double Contrast(string first, string second)
    {
        static double Luminance(string hex)
        {
            static double Channel(int value)
            {
                double c = value / 255d;
                return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
            }

            int r = int.Parse(hex.AsSpan(1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            int g = int.Parse(hex.AsSpan(3, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            int b = int.Parse(hex.AsSpan(5, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            return 0.2126 * Channel(r) + 0.7152 * Channel(g) + 0.0722 * Channel(b);
        }

        double a = Luminance(first), z = Luminance(second);
        return (Math.Max(a, z) + 0.05) / (Math.Min(a, z) + 0.05);
    }

    private static string ReadSource(params string[] parts) =>
        File.ReadAllText(Path.Combine([RepoRoot(), .. parts]));

    private static string RepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "CampusGuard.slnx")))
            directory = directory.Parent;

        return directory?.FullName ?? throw new InvalidOperationException("CampusGuard.slnx was not found above the test folder.");
    }
}
