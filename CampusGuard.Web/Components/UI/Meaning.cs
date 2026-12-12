using CampusGuard.Core.Application.Activity;
using CampusGuard.Core.Application.Alerts;

namespace CampusGuard.Web.Components.UI;

/// <summary>
/// WATCH-1 (UI-PLAN 5.10a, P5a, owner's evening notes 2026-12-12): what a
/// sighting means, the one thing its colour says. The same on All activity
/// (rows and cards), Live and Alerts.
/// </summary>
public enum Meaning
{
    /// <summary>Strong red: a solid red bar, a red outline, a solid "WATCHLIST" pill.</summary>
    Watchlist,

    /// <summary>Purple.</summary>
    Vip,

    /// <summary>Green.</summary>
    Recognised,

    /// <summary>Neutral grey: an unknown face is normal at a mall.</summary>
    Unknown,

    /// <summary>Amber: needs a look (needs review, identity unverified).</summary>
    NeedsLook,

    /// <summary>No person meaning (a plate read, an entry, a device matter): the record keeps its own tone.</summary>
    None
}

/// <summary>
/// WATCH-1: the one rule and the one helper for colours by meaning
/// (<c>docs/ui/DESIGN-GUIDE.md</c>, "Colours by meaning"). Read only: it
/// looks at what is already stored (outcome, category, alert kind) and never
/// changes a record, an alert or a decision.
/// </summary>
public static class Meanings
{
    /// <summary>The words of the solid red pill.</summary>
    public const string WatchlistWord = "WATCHLIST";

    /// <summary>A record's meaning: watchlist first, then VIP, recognised, unknown, needs a look.</summary>
    public static Meaning Of(ActivityRecordDto record) => Of(record.Outcome, record.Category, record.IsWatchlist);

    /// <summary>The same rule from the stored outcome and category.</summary>
    public static Meaning Of(ActivityOutcome outcome, string? category = null, bool isWatchlist = false)
    {
        if (isWatchlist || outcome is ActivityOutcome.Watchlist or ActivityOutcome.WatchlistPlate)
            return Meaning.Watchlist;

        return outcome switch
        {
            ActivityOutcome.Recognised when IsVip(category) => Meaning.Vip,
            ActivityOutcome.Recognised => Meaning.Recognised,
            ActivityOutcome.UnknownPerson => Meaning.Unknown,
            ActivityOutcome.NeedsReview or ActivityOutcome.IdentityUnverified => Meaning.NeedsLook,
            _ => Meaning.None
        };
    }

    /// <summary>
    /// An alert's meaning: a watchlist face or plate, or a VIP seen. Every other
    /// alert is <see cref="Meaning.None"/> and keeps its severity's colour.
    /// </summary>
    public static Meaning Of(AlertKind kind) => kind switch
    {
        AlertKind.WatchlistFace or AlertKind.WatchlistPlate => Meaning.Watchlist,
        AlertKind.VipFace => Meaning.Vip,
        _ => Meaning.None
    };

    /// <summary>The tone of a meaning; <paramref name="otherwise"/> for <see cref="Meaning.None"/>.</summary>
    public static Tone ToneOf(Meaning meaning, Tone otherwise = Tone.Neutral) => meaning switch
    {
        Meaning.Watchlist => Tone.Danger,
        Meaning.Vip => Tone.Vip,
        Meaning.Recognised => Tone.Success,
        Meaning.Unknown => Tone.Neutral,
        Meaning.NeedsLook => Tone.Warning,
        _ => otherwise
    };

    /// <summary>An alert's tone: its meaning when it has one, else its severity's (the Alerts page's rule).</summary>
    public static Tone ToneOf(AlertReading reading, Tone severityTone) => ToneOf(Of(reading.Kind), severityTone);

    /// <summary>The stored category says VIP.</summary>
    public static bool IsVip(string? category) =>
        string.Equals((category ?? "").Trim(), "VIP", StringComparison.OrdinalIgnoreCase);
}
