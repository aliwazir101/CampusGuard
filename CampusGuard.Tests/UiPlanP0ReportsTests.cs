using System.Net;
using System.Reflection;
using CampusGuard.Core.Application.Reports.Queries;
using CampusGuard.Web.Components.Pages;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CampusGuard.Tests;

/// <summary>
/// UI-PLAN P0 (owner decision D1): Daily reports shows only figures counted
/// from the loaded records. The former "Executive BI Analytics" tab carried
/// fixed figures nothing in the app measures; it must not come back, and the
/// page opens on the records.
/// </summary>
public sealed class UiPlanP0ReportsTests
{
    // Every fixed figure or claim the removed tab showed.
    private static readonly string[] InventedTexts =
    [
        "SECURE", "RISK INDEX", "87.5%", "98.4%", "92.4%", "84.1%", "98.2%", "95.0%",
        "100% Cleared", "6 / 8 Resolved", "8.2 Minutes", "Executive BI Analytics",
        "Executive Report Summary", "SLA Resolution Rate", "System Node Health",
        "Fence Intrusion", "Fight / Violence", "CNIC Barcode Scan Rate", "Host Authorization Rate",
        "Business Intelligence"
    ];

    [Fact]
    public void ReportsSource_HasNoInventedFiguresAndNoTabs()
    {
        string source = File.ReadAllText(Path.Combine(SolutionRoot(), "CampusGuard.Web", "Components", "Pages", "Reports.razor"));
        foreach (string text in InventedTexts)
            Assert.DoesNotContain(text, source);
        Assert.DoesNotContain("_activeTab", source);
        Assert.DoesNotContain("bi-progress", source);
    }

    [Fact]
    public async Task Reports_OpensOnTheRecords_WithCountsFromTheRows()
    {
        var rows = new List<ReportEventDto>
        {
            Row(1, "Person", "Ayesha Test", "Normal"),
            Row(2, "Vehicle", "ABC123", "Normal"),
            Row(3, "Vehicle", "XYZ789", "Blacklist"),
            Row(4, "Vehicle", "LMN456", "Normal"),
        };

        string html = await RenderAsync(rows);

        foreach (string text in InventedTexts)
            Assert.DoesNotContain(text, html);
        Assert.Contains("Showing 4 records", html);
        Assert.Contains("Plate reads in these records: <strong>3</strong>, <strong>1</strong> on the watchlist.", html);
        Assert.Contains("A plate read does not mean the vehicle was let in.", html);
        Assert.Contains("ABC123", html);
        Assert.Contains("Export PDF", html);
    }

    [Fact]
    public async Task Reports_WithoutPlateReads_ShowsNoPlateLine()
    {
        string html = await RenderAsync([Row(1, "Person", "Ayesha Test", "Normal")]);

        Assert.DoesNotContain("Plate reads in these records", html);
        Assert.Contains("Showing 1 records", html);
    }

    private static ReportEventDto Row(int id, string type, string subject, string category) =>
        new(id, DateTime.Today.AddHours(9), type, subject, type == "Vehicle" ? "Vehicle" : "Staff",
            category, 0.9, "Gate", "Observed", null);

    private static async Task<string> RenderAsync(List<ReportEventDto> rows)
    {
        var page = new Reports();
        typeof(Reports).GetField("_events", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(page, rows);
        using var services = new ServiceCollection().AddLogging().BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        string html = await renderer.Dispatcher.InvokeAsync(async () => (await renderer.RenderComponentAsync<RecognitionFailureTests.P9MarkupProbe>(
            ParameterView.FromDictionary(new Dictionary<string, object?> { [nameof(RecognitionFailureTests.P9MarkupProbe.Page)] = page }))).ToHtmlString());
        return WebUtility.HtmlDecode(html);
    }

    private static string SolutionRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "CampusGuard.slnx")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("CampusGuard.slnx not found above the test folder.");
    }
}
