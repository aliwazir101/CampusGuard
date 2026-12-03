using System.Text.RegularExpressions;
using Xunit;

namespace CampusGuard.Tests;

public sealed class DemoThemeFidelityUiContractTests
{
    [Fact]
    public void App_LoadsU221ThemeFidelityAfterLegacySecurityTemplate()
    {
        string source = ReadSource("CampusGuard.Web", "Components", "App.razor");
        const string legacy = "campusguard-security-template-v1.css?v=ui2-20261027";
        const string fidelity = "campusguard-u22-1-theme-fidelity.css?v=ui3-20261028";

        int legacyIndex = source.IndexOf(legacy, StringComparison.Ordinal);
        int fidelityIndex = source.IndexOf(fidelity, StringComparison.Ordinal);

        Assert.True(legacyIndex >= 0, "Legacy security template link is missing.");
        Assert.True(fidelityIndex > legacyIndex, "U22.1 fidelity stylesheet must load after the legacy template.");
        Assert.True(
            Regex.Matches(source, Regex.Escape(fidelity), RegexOptions.CultureInvariant).Count == 1,
            "U22.1 fidelity stylesheet must be referenced exactly once.");
    }

    [Fact]
    public void ThemeFidelity_DefinesExplicitLightAndDarkShellOwnership()
    {
        string css = ReadSource("CampusGuard.Web", "wwwroot", "css", "campusguard-u22-1-theme-fidelity.css");

        Assert.True(css.Contains("html[data-theme=\"light\"] body .page.shell-theme-root", StringComparison.Ordinal));
        Assert.True(css.Contains("html[data-theme=\"dark\"] body .page.shell-theme-root", StringComparison.Ordinal));
        Assert.True(css.Contains("html[data-theme=\"light\"] body .page.shell-theme-root .top-row", StringComparison.Ordinal));
        Assert.True(css.Contains("html[data-theme=\"light\"] body .page.shell-theme-root > .sidebar", StringComparison.Ordinal));
        Assert.True(css.Contains("html[data-theme=\"light\"] body .nav-shell .nav-item > a.nav-link.active", StringComparison.Ordinal));
        Assert.True(css.Contains("color-scheme: light !important", StringComparison.Ordinal));
    }

    [Fact]
    public void ThemeFidelity_RepairsDashboardContrastAndMixedTableSurfaces()
    {
        string css = ReadSource("CampusGuard.Web", "wwwroot", "css", "campusguard-u22-1-theme-fidelity.css");

        Assert.True(css.Contains("body .so-page .so-header h1:focus", StringComparison.Ordinal));
        Assert.True(css.Contains("html[data-theme=\"light\"] body .so-page .so-panel-header.priority h2", StringComparison.Ordinal));
        Assert.True(css.Contains("html[data-theme=\"light\"] body .so-page .so-activity-table th", StringComparison.Ordinal));
        Assert.True(css.Contains("html[data-theme=\"light\"] body .so-page .so-activity-table td", StringComparison.Ordinal));
        Assert.True(css.Contains("html[data-theme=\"light\"] body .so-page .so-kpi.alert", StringComparison.Ordinal));
        Assert.True(css.Contains("html[data-theme=\"dark\"] body .so-page .so-activity-table td", StringComparison.Ordinal));
        Assert.True(css.Contains("background: #ffffff !important", StringComparison.Ordinal));
        Assert.True(css.Contains("color: #111827 !important", StringComparison.Ordinal));
    }

    [Fact]
    public void ThemeFidelity_RemainsStaticLocalAndNonFunctional()
    {
        string css = ReadSource("CampusGuard.Web", "wwwroot", "css", "campusguard-u22-1-theme-fidelity.css");

        Assert.False(css.Contains("@keyframes", StringComparison.OrdinalIgnoreCase));
        Assert.False(css.Contains("animation-name", StringComparison.OrdinalIgnoreCase));
        Assert.False(css.Contains("http://", StringComparison.OrdinalIgnoreCase));
        Assert.False(css.Contains("https://", StringComparison.OrdinalIgnoreCase));
        Assert.True(css.Contains("animation: none !important", StringComparison.Ordinal));
        Assert.True(css.Contains("transition: none !important", StringComparison.Ordinal));
        Assert.False(css.Contains("CampusGuard.Core", StringComparison.Ordinal));
        Assert.False(css.Contains("CampusGuard.Infrastructure", StringComparison.Ordinal));
        Assert.False(css.Contains("CampusGuard.VisionWorker", StringComparison.Ordinal));
    }

    private static string ReadSource(params string[] parts)
    {
        DirectoryInfo? current = new(AppContext.BaseDirectory);

        while (current is not null && !File.Exists(Path.Combine(current.FullName, "CampusGuard.slnx")))
            current = current.Parent;

        Assert.NotNull(current);

        string path = parts.Aggregate(current!.FullName, (path, part) => Path.Combine(path, part));
        Assert.True(File.Exists(path), $"Expected source file was not found: {path}");
        return File.ReadAllText(path);
    }
}
