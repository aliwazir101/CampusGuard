namespace CampusGuard.Core.Application.Alerts;

public enum AlertStatusFilter
{
    Open,
    Acknowledged,
    All
}

public enum AlertDateFilter
{
    Today,
    Last7Days,
    AllLoaded
}

/// <summary>The list filters of the Alerts page. Null severity or group = all.</summary>
public sealed record AlertFilter(
    AlertStatusFilter Status = AlertStatusFilter.Open,
    AlertSeverity? Severity = null,
    AlertGroup? Group = null,
    AlertDateFilter Date = AlertDateFilter.AllLoaded,
    string Search = "")
{
    public static AlertFilter Default { get; } = new();

    public bool IsDefault => this == Default;
}

/// <summary>A stored alert with its reading, read once per load (never per render).</summary>
public sealed record AlertItem(AlertDto Alert, AlertReading Reading)
{
    public bool IsOpen => !Alert.IsAcknowledged;
}

/// <summary>One line of "What happened". <see cref="When"/> is null for a state without a stored time.</summary>
public sealed record AlertTimelineEntry(DateTime? When, string Text);

/// <summary>
/// UI-3: the rules of the Alerts list, as pure functions: what is open, the
/// order, the filters, the summary line and the timeline.
/// </summary>
public static class AlertBoard
{
    public static List<AlertItem> Read(IEnumerable<AlertDto> alerts) =>
        alerts.Select(alert => new AlertItem(alert, AlertReader.Read(alert))).ToList();

    /// <summary>
    /// An alert is open until it is acknowledged: the rule of the sidebar
    /// badge (<c>OpenAlertCounter.CountOpen</c>), so the two numbers agree.
    /// </summary>
    public static int OpenCount(IEnumerable<AlertItem> items) => items.Count(item => item.IsOpen);

    /// <summary>
    /// Not acknowledged first; then the most serious; then, among open
    /// alerts, the one waiting longest. Acknowledged alerts are not waiting,
    /// so among them the newest comes first.
    /// </summary>
    public static List<AlertItem> Order(IEnumerable<AlertItem> items)
    {
        var all = items.ToList();

        var open = all.Where(item => item.IsOpen)
            .OrderBy(item => item.Reading.Severity)
            .ThenBy(item => item.Alert.TimestampUtc)
            .ThenBy(item => item.Alert.Id);

        var acknowledged = all.Where(item => !item.IsOpen)
            .OrderBy(item => item.Reading.Severity)
            .ThenByDescending(item => item.Alert.TimestampUtc)
            .ThenByDescending(item => item.Alert.Id);

        return open.Concat(acknowledged).ToList();
    }

    public static List<AlertItem> Apply(IEnumerable<AlertItem> items, AlertFilter filter, DateTime nowLocal)
    {
        string search = (filter.Search ?? "").Trim();

        return Order(items.Where(item =>
            MatchesStatus(item, filter.Status) &&
            (filter.Severity is not { } severity || item.Reading.Severity == severity) &&
            (filter.Group is not { } group || item.Reading.Group == group) &&
            MatchesDate(item.Alert.TimestampLocal, filter.Date, nowLocal) &&
            (search.Length == 0 || MatchesSearch(item, search))));
    }

    public static bool MatchesStatus(AlertItem item, AlertStatusFilter status) => status switch
    {
        AlertStatusFilter.Open => item.IsOpen,
        AlertStatusFilter.Acknowledged => !item.IsOpen,
        _ => true
    };

    public static bool MatchesDate(DateTime timestampLocal, AlertDateFilter date, DateTime nowLocal) => date switch
    {
        AlertDateFilter.Today => timestampLocal.Date == nowLocal.Date,
        AlertDateFilter.Last7Days => timestampLocal >= nowLocal.AddDays(-7),
        _ => true
    };

    /// <summary>The words an operator may type: title, sentence, place, kind, severity, and the stored text.</summary>
    public static bool MatchesSearch(AlertItem item, string search)
    {
        bool Has(string? value) => (value ?? "").Contains(search, StringComparison.OrdinalIgnoreCase);

        return Has(item.Reading.Title) || Has(item.Reading.Sentence) || Has(item.Reading.Where) ||
               Has(GroupLabel(item.Reading.Group)) || Has(AlertSeverities.Label(item.Reading.Severity)) ||
               Has(item.Alert.Message) || Has(item.Alert.AlertSource);
    }

    /// <summary>"3 open · 1 critical · oldest has waited 41 min".</summary>
    public static string Summary(IEnumerable<AlertItem> items, DateTime nowLocal)
    {
        var open = items.Where(item => item.IsOpen).ToList();
        if (open.Count == 0)
            return "No open alerts.";

        var parts = new List<string> { $"{open.Count} open" };

        int critical = open.Count(item => item.Reading.Severity == AlertSeverity.Critical);
        if (critical > 0)
            parts.Add($"{critical} critical");

        DateTime oldest = open.Min(item => item.Alert.TimestampLocal);
        parts.Add($"oldest has waited {Waited(nowLocal - oldest)}");

        return string.Join(" · ", parts);
    }

    /// <summary>"under a minute", "41 min", "3 h 12 min", "2 days".</summary>
    public static string Waited(TimeSpan time)
    {
        if (time < TimeSpan.FromMinutes(1)) return "under a minute";
        if (time < TimeSpan.FromHours(1)) return $"{(int)time.TotalMinutes} min";
        if (time < TimeSpan.FromDays(1))
            return time.Minutes == 0 ? $"{(int)time.TotalHours} h" : $"{(int)time.TotalHours} h {time.Minutes} min";

        int days = (int)time.TotalDays;
        return days == 1 ? "1 day" : $"{days} days";
    }

    /// <summary>Under an item: "Waiting 41 min", or "Acknowledged".</summary>
    public static string AgeLine(AlertItem item, DateTime nowLocal) =>
        item.IsOpen ? $"Waiting {Waited(nowLocal - item.Alert.TimestampLocal)}" : "Acknowledged";

    /// <summary>
    /// "What happened": the alert, its observation group and its
    /// acknowledgement. Who acknowledged and when is not stored on an alert,
    /// so that line has no time.
    /// </summary>
    public static IReadOnlyList<AlertTimelineEntry> Timeline(AlertItem item)
    {
        var entries = new List<AlertTimelineEntry>();
        var alert = item.Alert;

        if (alert.ObservationGroup is { } group)
        {
            DateTime first = group.FirstObservedUtc.ToLocalTime();
            if (first < alert.TimestampLocal)
                entries.Add(new(first, "First sighting of this group."));
        }

        entries.Add(new(alert.TimestampLocal, "Alert opened. " + item.Reading.Sentence));

        if (alert.ObservationGroup is { ObservationCount: > 1 } more)
            entries.Add(new(more.LatestObservedUtc.ToLocalTime(),
                $"Latest of {more.ObservationCount} sightings at this camera, grouped into this alert. They may be different people."));

        entries.Add(new(null, alert.IsAcknowledged
            ? "Acknowledged."
            : "Not acknowledged yet."));

        return entries;
    }

    public static string GroupLabel(AlertGroup group) => group switch
    {
        AlertGroup.Person => "People",
        AlertGroup.RestrictedArea => "Restricted areas",
        AlertGroup.Unknown => "Unknown people",
        AlertGroup.Plate => "Vehicles",
        AlertGroup.Device => "Devices",
        _ => "Other"
    };
}
