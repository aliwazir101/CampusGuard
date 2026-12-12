using System.Text.Json;
using CampusGuard.Core.Application.Activity.Queries;

namespace CampusGuard.Web.Components.Pages;

/// <summary>
/// UI-2: what the All activity page remembers in this browser (localStorage,
/// through <c>Activity.razor.js</c>): Top N, rows or cards, and the device
/// chip. P4: one table, so the page writes the same Top N to both counts;
/// rows are the default view and "compact" (the old rows) reads as rows. Nothing about a person, and never "Show test
/// records". Whatever the browser hands back is read as untrusted text:
/// anything that is not one of the page's own choices becomes the default.
/// </summary>
public sealed record ActivityPrefs(int ObservationCount, int AccessCount, string View, string Device)
{
    public const string RowsView = "rows";
    public const string CardsView = "cards";

    public static ActivityPrefs Default { get; } = new(
        GetActivityFeedQuery.DefaultCount, GetActivityFeedQuery.DefaultCount, RowsView, ActivityView.AllDevices);

    public static string NormalizeView(string? view) =>
        string.Equals(view, CardsView, StringComparison.Ordinal) ? CardsView : RowsView;

    public static string NormalizeDevice(string? device) =>
        ActivityView.DeviceOf(device).HasValue ? device! : ActivityView.AllDevices;

    public static ActivityPrefs Parse(string? stored)
    {
        if (string.IsNullOrWhiteSpace(stored) || stored.Length > 400)
            return Default;

        try
        {
            using var document = JsonDocument.Parse(stored);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return Default;

            return new ActivityPrefs(
                GetActivityFeedQuery.ClampCount(Number(root, "observations")),
                GetActivityFeedQuery.ClampCount(Number(root, "access")),
                NormalizeView(Text(root, "view")),
                NormalizeDevice(Text(root, "device")));
        }
        catch (JsonException)
        {
            return Default;
        }
    }

    public string ToJson() => JsonSerializer.Serialize(new Dictionary<string, object>
    {
        ["observations"] = GetActivityFeedQuery.ClampCount(ObservationCount),
        ["access"] = GetActivityFeedQuery.ClampCount(AccessCount),
        ["view"] = NormalizeView(View),
        ["device"] = NormalizeDevice(Device)
    });

    private static int Number(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int number)
            ? number
            : 0;

    private static string? Text(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
