using CampusGuard.Core.Application.Activity;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Web.Components.Pages;
using CampusGuard.Web.Components.UI;

namespace CampusGuard.Web.Navigation;

/// <summary>One line of "Recent activity" in the top bar's notification panel.</summary>
/// <param name="Type">The card's colour class: "critical", "warning", "success", or none.</param>
public sealed record ShellActivityLine(DateTime Timestamp, string Title, string Details, string Type);

/// <summary>
/// UI-4 (owner's answer j): the words and colours of the notification panel's
/// "Recent activity". They are the All activity page's own (the same record
/// mapper, outcome words and tones), so one sighting never reads two ways:
/// an unmatched face is "Unknown person" in the warning colour, and red is
/// only for a threat (a watchlist face or plate, a denied entry). A device is
/// shown by its display name, never with the stored name's "[Group: ...]" part.
/// </summary>
public static class ShellActivity
{
    public const string Threat = "critical";
    public const string Caution = "warning";
    public const string Granted = "success";
    public const string Plain = "";

    public static ShellActivityLine From(AccessLog log)
    {
        // The panel shows no name and no picture: only what happened, and where.
        var record = ActivityRecordMapper.From(log, person: null, authorityRevoked: false, cameras: []);
        string where = record.Panel == ActivityPanelKind.Access ? "At " : "Seen at ";

        return new(record.TimestampLocal, record.OutcomeLabel, where + record.DeviceName, TypeOf(record.Outcome));
    }

    public static ShellActivityLine From(PlateEvent plate)
    {
        var record = ActivityRecordMapper.From(plate, cameras: []);

        return new(record.TimestampLocal, record.OutcomeLabel, $"{record.DisplayName} at {record.DeviceName}", TypeOf(record.Outcome));
    }

    /// <summary>The card's colour class, from the outcome's one meaning (ActivityView.ToneOf).</summary>
    public static string TypeOf(ActivityOutcome outcome) => ActivityView.ToneOf(outcome) switch
    {
        Tone.Danger => Threat,
        Tone.Warning => Caution,
        Tone.Success => Granted,
        _ => Plain
    };
}
