using System.Text.RegularExpressions;

namespace CampusGuard.Tests;

/// <summary>
/// UI-1: source contracts of the new shell. The gate PCs run on a LAN without
/// internet, so nothing may be loaded from another host; the shell stylesheet
/// loads last; fonts are served from wwwroot with their licences.
/// </summary>
public class Ui1ShellContractTests
{
    private const string ShellSheet = "campusguard-ui1-shell.css";

    // ---- stylesheet and tokens -----------------------------------------

    [Fact]
    public void App_LoadsTheShellStylesheetOnce_AfterEveryOtherStylesheet()
    {
        string app = ReadSource("CampusGuard.Web", "Components", "App.razor");
        var sheets = Regex.Matches(app, @"<link\s+rel=""stylesheet""\s+href=""([^""]+)""")
            .Select(match => match.Groups[1].Value)
            .ToList();

        Assert.Single(sheets, sheet => sheet.Contains(ShellSheet, StringComparison.Ordinal));
        Assert.Contains(ShellSheet, sheets[^1]);
        Assert.True(app.IndexOf(ShellSheet, StringComparison.Ordinal) > app.IndexOf("<HeadOutlet />", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("--ui-shell", "#0F172A")]
    [InlineData("--ui-shell-hover", "#1E293B")]
    [InlineData("--ui-shell-text", "#CBD5E1")]
    [InlineData("--ui-shell-label", "#94A3B8")]
    [InlineData("--ui-shell-marker", "#60A5FA")]
    [InlineData("--ui-ground", "#F4F6F8")]
    [InlineData("--ui-card", "#FFFFFF")]
    [InlineData("--ui-border", "#E2E8F0")]
    [InlineData("--ui-text", "#0F172A")]
    [InlineData("--ui-text-2", "#475569")]
    [InlineData("--ui-action", "#1D4ED8")]
    [InlineData("--ui-critical", "#B91C1C")]
    [InlineData("--ui-review", "#B45309")]
    [InlineData("--ui-device", "#334155")]
    [InlineData("--ui-ok", "#15803D")]
    public void Tokens_AreTheApprovedPalette(string token, string value)
    {
        string css = ReadSource("CampusGuard.Web", "wwwroot", "css", ShellSheet);
        int rootStart = css.IndexOf(":root {", StringComparison.Ordinal);
        Assert.True(rootStart >= 0);
        string root = css[rootStart..css.IndexOf('}', rootStart)];

        Assert.Matches($@"{Regex.Escape(token)}:\s*{Regex.Escape(value)};", root);
    }

    [Fact]
    public void ShellRules_AreScopedToShellClasses()
    {
        // After the tokens, every rule is a shell rule: its selector names a
        // "ui1-" class. A bare "h1 {" or ".card {" here would restyle pages.
        string css = StripComments(ReadSource("CampusGuard.Web", "wwwroot", "css", ShellSheet));
        css = Regex.Replace(css, @"@font-face\s*\{[^}]*\}", "");

        foreach (Match rule in Regex.Matches(css, @"(?<selector>[^{}@]+)\{[^{}]*\}"))
        {
            // The two token blocks are the only rules without a shell class.
            string selector = rule.Groups["selector"].Value.Trim();
            if (selector is ":root" or "html[data-theme=\"dark\"]")
                continue;


            foreach (string part in selector.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                Assert.True(part.Contains(".ui1-", StringComparison.Ordinal), $"Not a shell selector: {part}");
        }
    }

    // ---- fonts and the offline rule ------------------------------------

    [Fact]
    public void Fonts_AreServedFromWwwroot_WithSwapAndTheirLicences()
    {
        string css = ReadSource("CampusGuard.Web", "wwwroot", "css", ShellSheet);
        var faces = Regex.Matches(css, @"@font-face\s*\{(?<body>[^}]*)\}").Select(match => match.Groups["body"].Value).ToList();

        Assert.Equal(3, faces.Count);
        foreach (string family in new[] { "Inter", "Space Grotesk", "Outfit" })
            Assert.Single(faces, face => face.Contains($"font-family: \"{family}\"", StringComparison.Ordinal));

        string fonts = Path.Combine(RepoRoot(), "CampusGuard.Web", "wwwroot", "fonts");
        foreach (string face in faces)
        {
            Assert.Contains("font-display: swap", face);

            var url = Regex.Match(face, @"url\(""\.\./fonts/(?<file>[a-z0-9-]+\.woff2)""\)");
            Assert.True(url.Success, "A font must come from ../fonts/ as .woff2.");

            string file = Path.Combine(fonts, url.Groups["file"].Value);
            Assert.True(File.Exists(file), $"Font file is missing: {file}");
            using var stream = File.OpenRead(file);
            byte[] magic = new byte[4];
            Assert.Equal(4, stream.Read(magic, 0, 4));
            Assert.Equal("wOF2", System.Text.Encoding.ASCII.GetString(magic));
        }

        foreach (string licence in new[] { "OFL-Inter.txt", "OFL-SpaceGrotesk.txt", "OFL-Outfit.txt" })
        {
            string text = File.ReadAllText(Path.Combine(fonts, licence));
            Assert.Contains("SIL Open Font License, Version 1.1", text);
            Assert.Contains("SIL OPEN FONT LICENSE Version 1.1", text);
        }
    }

    [Fact]
    public void WebSources_LoadNoFontStyleScriptOrImageFromAnotherHost()
    {
        string web = Path.Combine(RepoRoot(), "CampusGuard.Web");
        string[] extensions = [".razor", ".css", ".js", ".html", ".cshtml"];
        Regex[] loads =
        [
            new(@"@import\s+(url\(\s*)?['""]?\s*(https?:)?//", RegexOptions.IgnoreCase),
            new(@"url\(\s*['""]?\s*(https?:)?//", RegexOptions.IgnoreCase),
            new(@"<(link|script|img|iframe|source|video|audio|embed|object)\b[^>]*\b(href|src|data)\s*=\s*['""]\s*(https?:)?//", RegexOptions.IgnoreCase),
            new(@"\b(fetch|importScripts)\(\s*['""](https?:)?//", RegexOptions.IgnoreCase),
            new(@"\bimport\s*(\(\s*)?['""](https?:)?//", RegexOptions.IgnoreCase)
        ];

        var offenders = new List<string>();
        foreach (string file in Directory.EnumerateFiles(web, "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(web, file).Replace('\\', '/');
            if (relative.StartsWith("bin/", StringComparison.Ordinal) ||
                relative.StartsWith("obj/", StringComparison.Ordinal) ||
                !extensions.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }

            // The vendored Bootstrap files name web addresses in comments only; its
            // scripts are not loaded by the app. Its stylesheets are still checked.
            if (relative.StartsWith("wwwroot/lib/", StringComparison.Ordinal) && !relative.EndsWith(".css", StringComparison.Ordinal))
                continue;

            string text = StripComments(File.ReadAllText(file));
            if (loads.Any(load => load.IsMatch(text)))
                offenders.Add(relative);
        }

        Assert.True(offenders.Count == 0, "Loaded from another host: " + string.Join(", ", offenders));
    }

    // ---- helpers -------------------------------------------------------

    private static string StripComments(string text) =>
        Regex.Replace(text, @"/\*.*?\*/", "", RegexOptions.Singleline);

    private static string RepoRoot()
    {
        DirectoryInfo? current = new(AppContext.BaseDirectory);

        while (current is not null && !File.Exists(Path.Combine(current.FullName, "CampusGuard.slnx")))
            current = current.Parent;

        Assert.NotNull(current);
        return current!.FullName;
    }

    private static string ReadSource(params string[] parts)
    {
        string path = parts.Aggregate(RepoRoot(), Path.Combine);
        Assert.True(File.Exists(path), $"Expected source file was not found: {path}");
        return File.ReadAllText(path);
    }
}
