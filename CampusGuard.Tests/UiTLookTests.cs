using System.Text.RegularExpressions;

namespace CampusGuard.Tests;

/// <summary>
/// UI-T Part B: Live, All activity, Alerts, Unknown faces, the "no access" view, sign-in
/// and change-password take the compact light look. Only the look changes: these tests
/// hold the stylesheets to the shell's tokens, and the two sign-in pages to the form
/// they always were.
/// </summary>
public sealed class UiTLookTests
{
    private const string ShellSheet = "campusguard-ui1-shell.css";

    private static string Page(string name) => Ui4PageHost.Source("CampusGuard.Web", "Components", "Pages", name);

    private static string Sheet(string name) => Regex.Replace(Page(name), @"/\*.*?\*/", "", RegexOptions.Singleline);

    private static string Shell() => Ui4PageHost.Source("CampusGuard.Web", "wwwroot", "css", ShellSheet);

    // Class names written in the markup: plain names only, not the Razor expressions beside them.
    private static IEnumerable<string> PlainClassNames(string page) =>
        Regex.Matches(page, @"class=""([^""]*)""")
            .SelectMany(m => m.Groups[1].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Where(name => Regex.IsMatch(name, "^[a-z][a-z0-9-]*$"))
            .Distinct();

    [Theory]
    [InlineData("Live.razor.css")]
    [InlineData("Activity.razor.css")]
    [InlineData("Alerts.razor.css")]
    [InlineData("Unknowns.razor.css")]
    [InlineData("NoAccess.razor.css")]
    [InlineData("Login.razor.css")]
    [InlineData("ChangePassword.razor.css")]
    public void APageSheet_TakesColoursSizesAndCornersFromTheShellTokens(string file)
    {
        string sheet = Sheet(file);
        string shell = Shell();

        // Colours: tokens only.
        Assert.DoesNotMatch(@"#[0-9a-fA-F]{3,8}\b", sheet);
        Assert.DoesNotMatch(@"\b(rgb|rgba|hsl|hsla)\(", sheet);
        Assert.DoesNotContain("color-mix(", sheet);
        Assert.DoesNotContain("gradient(", sheet);

        // Focus stays visible.
        Assert.DoesNotContain("outline: none", sheet);
        Assert.DoesNotContain("outline: 0", sheet);
        Assert.Contains("outline: 3px solid var(--ui-focus);", sheet);

        // Nothing is under 12 px: a size is a size token, or a number of 12 or more.
        foreach (Match size in Regex.Matches(sheet, @"font-size:\s*([^;]+);"))
        {
            string value = size.Groups[1].Value.Trim();
            if (value.StartsWith("var(--ui-size-", StringComparison.Ordinal))
                continue;

            Match number = Regex.Match(value, @"^(\d+)px$");
            Assert.True(number.Success && int.Parse(number.Groups[1].Value) >= 12, $"{file}: font-size {value}");
        }

        // Corners: a radius token, none, a circle or a pill.
        foreach (Match corner in Regex.Matches(sheet, @"border-radius:\s*([^;]+);"))
        {
            string value = corner.Groups[1].Value.Replace("!important", "").Trim();
            Assert.True(value is "0" or "50%" or "999px" || value.StartsWith("var(--ui-radius", StringComparison.Ordinal),
                $"{file}: border-radius {value}");
        }

        // No button or link keeps the old 40 px height: click heights are tokens.
        Assert.DoesNotMatch(@"\.[a-z]+-(btn|go|link)[^{}]*\{[^}]*min-height: 40px;", sheet);

        // Every token the sheet asks for is defined in the shell stylesheet.
        foreach (Match token in Regex.Matches(sheet, @"var\((--ui-[a-z0-9-]+)"))
            Assert.True(shell.Contains(token.Groups[1].Value + ":", StringComparison.Ordinal), $"{file}: {token.Groups[1].Value} is not a shell token");
    }

    [Theory]
    [InlineData("Live.razor.css")]
    [InlineData("Activity.razor.css")]
    [InlineData("Alerts.razor.css")]
    [InlineData("Unknowns.razor.css")]
    [InlineData("NoAccess.razor.css")]
    public void ARedesignedPagesSheet_NeverSaysImportant(string file)
    {
        Assert.DoesNotContain("!important", Sheet(file));
    }

    // The older sheets paint every input with !important. The two sign-in sheets answer
    // with !important on the input's own rules, and nowhere else.
    [Theory]
    [InlineData("Login.razor.css", "input.si-input")]
    [InlineData("ChangePassword.razor.css", "input.cpw-input")]
    public void ASignInSheet_SaysImportant_OnlyOnItsInputs(string file, string input)
    {
        string sheet = Sheet(file);

        var rules = Regex.Matches(sheet, @"([^{}]+)\{([^{}]*)\}")
            .Where(rule => rule.Groups[2].Value.Contains("!important", StringComparison.Ordinal))
            .ToList();

        Assert.NotEmpty(rules);
        foreach (Match rule in rules)
            Assert.Contains(input, rule.Groups[1].Value);
    }

    [Fact]
    public void TheShell_HasTheTokens_ThePagesAskFor()
    {
        string shell = Shell();

        Assert.Contains("--ui-size-lead: 18px;", shell);          // a record's heading in a details area
        Assert.Contains("--ui-control: 36px;", shell);
        Assert.Contains("--ui-control-chip: 30px;", shell);
        Assert.Contains("--ui-control-small: 28px;", shell);
        Assert.Contains("--ui-row: 36px;", shell);
    }

    // A status is the tone's ink on its tint (UI-T), no longer white on a solid fill.
    [Theory]
    [InlineData("Activity.razor.css", ".act-rec-strip")]
    [InlineData("Alerts.razor.css", ".alr-strip")]
    [InlineData("Unknowns.razor.css", ".unk-strip")]
    [InlineData("Live.razor.css", ".lv-need-mark")]
    public void AStatusStrip_IsTheTonesInkOnItsTint(string file, string selector)
    {
        string sheet = Sheet(file);
        Match rule = Regex.Match(sheet, @"(?m)^" + Regex.Escape(selector) + @" \{([^}]*)\}");

        Assert.True(rule.Success, $"{file}: no rule for {selector}");
        Assert.Contains("background: var(--uic-tint);", rule.Groups[1].Value);
        Assert.Contains("color: var(--uic-ink);", rule.Groups[1].Value);
        Assert.DoesNotContain("--uic-fill", rule.Groups[1].Value);
    }

    // Numbers, times and plates are in JetBrains Mono.
    [Theory]
    [InlineData("Live.razor.css", ".lv-num-value")]
    [InlineData("Live.razor.css", ".lv-row-when")]
    [InlineData("Live.razor.css", ".lv-clock")]
    [InlineData("Activity.razor.css", ".act-line-time")]
    [InlineData("Activity.razor.css", ".act-rec-time")]
    [InlineData("Activity.razor.css", ".act-plate-text")]
    [InlineData("Alerts.razor.css", ".alr-item-age")]
    [InlineData("Alerts.razor.css", ".alr-send-when")]
    [InlineData("Alerts.razor.css", ".alr-step-when")]
    [InlineData("Unknowns.razor.css", ".unk-strip-when")]
    public void ANumberOrATime_IsInTheMonoFont(string file, string selector)
    {
        Match rule = Regex.Match(Sheet(file), @"(?m)^" + Regex.Escape(selector) + @" \{([^}]*)\}");

        Assert.True(rule.Success, $"{file}: no rule for {selector}");
        Assert.Contains("font-family: var(--ui-font-mono);", rule.Groups[1].Value);
    }

    [Fact]
    public void SignIn_IsTheFormItAlwaysWas_InTheNewLook()
    {
        string page = Page("Login.razor");

        // What the page does: a plain post of two named fields with the antiforgery token.
        Assert.Contains("@page \"/login\"", page);
        Assert.Contains("@attribute [AllowAnonymous]", page);
        Assert.Contains("<form action=\"/login-endpoint\" method=\"post\">", page);
        Assert.Contains("<AntiforgeryToken />", page);
        Assert.Contains("<input type=\"text\" id=\"si-user\" name=\"username\" class=\"si-input\" placeholder=\"Enter username\" required autofocus />", page);
        Assert.Contains("<input type=\"password\" id=\"si-pass\" name=\"password\" class=\"si-input\" placeholder=\"Enter password\" required />", page);
        Assert.Contains("<button type=\"submit\" class=\"si-btn\">Sign In</button>", page);
        Assert.Equal(2, Ui4PageHost.Count(page, "<input "));
        Assert.Equal(1, Ui4PageHost.Count(page, "<form "));
        Assert.Equal(1, Ui4PageHost.Count(page, "<button "));

        // The message of a refused sign-in comes from the query string, as before.
        Assert.Contains("[SupplyParameterFromQuery]", page);
        Assert.Contains("public string? Error { get; set; }", page);
        Assert.Contains("@if (!string.IsNullOrEmpty(Error))", page);
        Assert.Contains("<span>@Error</span>", page);
        Assert.DoesNotContain("@rendermode", page);
        Assert.DoesNotContain("@onclick", page);
        Assert.DoesNotContain("@inject IMediator", page);

        // The words are the ones it had.
        Assert.Contains("<PageTitle>CampusGuard AI - Secure Gateway</PageTitle>", page);
        Assert.Contains(">CampusGuard AI</h2>", page);
        Assert.Contains(">Console Gateway</div>", page);
        Assert.Contains("for=\"si-user\">Username</label>", page);
        Assert.Contains("for=\"si-pass\">Password</label>", page);
        Assert.Contains("Enter your university or organization login ID.", page);
        Assert.Contains("<strong>Security Notice:</strong> Authorized personnel only. All access transactions are recorded under campus security audit ledger guidelines.", page);

        // The look: the scoped sheet, no style block, no inline style, no emoji.
        Assert.DoesNotContain("<style", page);
        Assert.DoesNotContain("style=\"", page);
        Assert.DoesNotContain(page, c => c > 0x2000);
        AssertClassNames(page, "si-");
        AssertEveryClassHasARule(page, Sheet("Login.razor.css"));
    }

    [Fact]
    public void ChangePassword_KeepsItsFieldsAndItsCode_InTheNewLook()
    {
        string page = Page("ChangePassword.razor");

        Assert.Contains("@page \"/change-password\"", page);
        Assert.Contains("@rendermode InteractiveServer", page);
        Assert.Contains("@inject CampusGuard.Web.Services.AccountPasswordChange PasswordChange", page);

        // The three fields, bound as before; the new password and its repeat are read while typing.
        Assert.Contains("<input type=\"password\" id=\"cpw-now\" @bind=\"_currentPassword\" class=\"cpw-input\" placeholder=\"Enter current password\" />", page);
        Assert.Contains("<input type=\"password\" id=\"cpw-new\" @bind=\"_newPassword\" @bind:event=\"oninput\" class=\"cpw-input @GetPasswordClass()\" placeholder=\"Enter new password\" />", page);
        Assert.Contains("<input type=\"password\" id=\"cpw-again\" @bind=\"_confirmPassword\" @bind:event=\"oninput\" class=\"cpw-input @GetConfirmPasswordClass()\" placeholder=\"Confirm new password\" />", page);
        Assert.Equal(3, Ui4PageHost.Count(page, "<input "));
        Assert.Contains("<button class=\"cpw-btn\" @onclick=\"HandleSubmit\">Confirm Update</button>", page);
        Assert.Equal(1, Ui4PageHost.Count(page, "<button "));
        Assert.DoesNotContain("<form", page);

        // The server decides: policy, verification, audit, and the end of the other sessions.
        Assert.Contains("var outcome = PasswordChange.Change(", page);
        Assert.Contains("authState.User.Identity?.Name, _currentPassword, _newPassword, _confirmPassword);", page);
        Assert.Contains("_error = outcome.Error;", page);
        Assert.Contains("\"/login?error=\" + Uri.EscapeDataString(\"Password changed. Sign in with your new password.\"),", page);
        Assert.Contains("forceLoad: true);", page);
        Assert.Contains("return _newPassword.Length < PasswordPolicy.MinLength || _newPassword.Length > PasswordPolicy.MaxLength", page);
        Assert.Contains("return _confirmPassword != _newPassword ? \"is-invalid-cg\" : \"is-valid-cg\";", page);

        // The words are the ones it had.
        Assert.Contains("<PageTitle>CampusGuard AI - Reset Credentials</PageTitle>", page);
        Assert.Contains(">Update Credentials</h2>", page);
        Assert.Contains(">Security protocol requires you to update your password before accessing the system.</p>", page);
        Assert.Contains("for=\"cpw-now\">Current Password</label>", page);
        Assert.Contains("for=\"cpw-new\">New Password</label>", page);
        Assert.Contains("for=\"cpw-again\">Confirm New Password</label>", page);
        Assert.Contains("<div class=\"cpw-hint\">@PasswordPolicy.Requirement</div>", page);
        Assert.Contains("<div class=\"cpw-mismatch\">Passwords do not match yet.</div>", page);
        Assert.Contains("<span>@_error</span>", page);
        Assert.Contains("<span>@_success</span>", page);

        // The look: the scoped sheet, with a rule for both states the code can name.
        Assert.DoesNotContain("<style", page);
        Assert.DoesNotContain("style=\"", page);
        Assert.DoesNotContain(page, c => c > 0x2000);
        AssertClassNames(page, "cpw-");

        string sheet = Sheet("ChangePassword.razor.css");
        AssertEveryClassHasARule(page, sheet);
        Assert.Contains("input.cpw-input.is-invalid-cg {", sheet);
        Assert.Contains("input.cpw-input.is-valid-cg {", sheet);
    }

    // Overview (Part B, the owner's second point): on a wide screen the name has a set
    // width, so the time, the name and the device read together on the left; the match,
    // the outcome and the action keep their set widths at every size.
    [Fact]
    public void OverviewsTable_KeepsTimeNameAndDeviceTogether_OnAWideScreen()
    {
        string sheet = Sheet("Overview.razor.css");

        Assert.Matches(@"@media \(min-width: 1500px\) \{\s*\.ov-col\.is-who \{\s*width: 220px;\s*\}\s*\}", sheet);
        Assert.Matches(@"\.ov-col\.is-when \{\s*width: 88px;", sheet);
        Assert.Matches(@"\.ov-col\.is-score \{\s*width: 62px;", sheet);
        Assert.Matches(@"\.ov-col\.is-result \{\s*width: 150px;", sheet);
        Assert.Matches(@"\.ov-col\.is-act \{\s*width: 174px;", sheet);
        Assert.Matches(@"\.ov-rows \{[^}]*table-layout: fixed;", sheet);
    }

    private static void AssertClassNames(string page, string prefix)
    {
        var names = PlainClassNames(page).ToList();
        Assert.NotEmpty(names);

        foreach (string name in names)
        {
            Assert.True(name.StartsWith(prefix, StringComparison.Ordinal), $"class \"{name}\" does not start with \"{prefix}\"");
            foreach (string word in UiClassNameRules.RepaintedWords)
                Assert.False(name.Contains(word, StringComparison.Ordinal), $"class \"{name}\" holds \"{word}\", which the older sheets repaint");
        }
    }

    private static void AssertEveryClassHasARule(string page, string sheet)
    {
        foreach (string name in PlainClassNames(page))
            Assert.True(Regex.IsMatch(sheet, @"\." + Regex.Escape(name) + @"(?![a-z0-9-])"), $"no rule for .{name}");
    }
}
