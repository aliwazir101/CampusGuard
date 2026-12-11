using System.Globalization;
using CampusGuard.Core.Application.Persons.Queries;
using CampusGuard.Core.Domain.AI;
using CampusGuard.Core.Domain.Persistence;
using CampusGuard.Web.Components.UI;

namespace CampusGuard.Web.Components.Pages;

/// <summary>One line of the People panel: what the record means, in its colour.</summary>
public sealed record PeopleNote(Tone Tone, string Words);

/// <summary>
/// UI-PLAN P2 (5.4, mockup PeopleTB): the words, chips, columns and readiness
/// rules of the People page, apart from the markup so tests can read them. The
/// list, its counts and its pages come from the database (GetPersonsPageQuery,
/// GetPersonCountsQuery); nothing here invents a number.
/// </summary>
public static class PeopleView
{
    public const string PageTitle = "People";
    public const string Refresh = "Refresh";
    public const string AddPerson = "Add person";
    public const string CompareFace = "Compare a face";
    public const string RecordsToFix = "Records to fix";
    public const string BackToPeople = "Back to people";
    public const string SearchHint = "Search name or ID number";
    public const string TableLabel = "People";
    public const string PagerLabel = "Pages of people";
    public const string SortLabel = "Sort";
    public const string ClearFilters = "Clear filters";

    public const string ViewerNote =
        "You can look people up. Adding people and photos needs an operator or administrator account.";

    public const string NoPeopleTitle = "No people yet";
    public const string NoPeopleLine = "Add a person with one or more clear face photos. Recognition starts with the first photo.";
    public const string AddFirstPerson = "Add the first person";
    public const string NoPeopleViewerLine = "An operator or administrator adds people.";

    public const string NobodyAssignedTitle = "No people are assigned to your account";
    public const string NobodyAssignedLine = "Ask an administrator.";

    public const string NoMatchTitle = "No one matches";
    public const string NoMatchLine = "Change the search, or choose All and Everyone.";

    public const string LoadFailed = "The people could not be read. Try again in a moment.";
    public const string ActivityFailed = "The sightings of this person could not be read. Try again in a moment.";
    public const string NoSightings = "Not seen by a camera yet.";
    public const string NoEntries = "No entries or exits recorded.";
    public const string SameNameOrIdNumber = "Same name or ID number";
    public const string ScreeningRefusedForOperator =
        "Face screening stopped this enrolment: a photo looks like a person who is already enrolled. " +
        "Use other photos, or ask an administrator to check it.";

    /// <summary>
    /// The enrolment command's screening refusal ("Face screening: ..." or "SECURITY - face
    /// screening: ..."), which names the matched person and the score: shown to an
    /// administrator only.
    /// </summary>
    public static bool IsScreeningConflict(string? message) =>
        message != null &&
        (message.StartsWith("Face screening: ", StringComparison.Ordinal) ||
         message.StartsWith("SECURITY - face screening: ", StringComparison.Ordinal));
    // ---- chips -------------------------------------------------------------------------

    public const string TypeAll = "";
    public const string ShowEveryone = "everyone";
    public const string ShowNeedPhotos = "needphotos";
    public const string ShowWatchlist = "watchlist";
    public const string ShowVip = "vip";
    public const string ShowInactive = "inactive";
    public const string ShowExpired = "expired";

    private static readonly (string Value, string Label)[] ShowChoices =
    [
        (ShowEveryone, "Everyone"),
        (ShowNeedPhotos, "Need photos"),
        (ShowWatchlist, "Watchlist"),
        (ShowVip, "VIP"),
        (ShowInactive, "Inactive"),
        (ShowExpired, "Expired")
    ];

    /// <summary>How many people of one type the "Show" choice keeps.</summary>
    public static int CountOf(PersonTypeTally tally, string show) => NormalizeShow(show) switch
    {
        ShowNeedPhotos => tally.NeedPhotos,
        ShowWatchlist => tally.Watchlist,
        ShowVip => tally.Vip,
        ShowInactive => tally.Inactive,
        ShowExpired => tally.Expired,
        _ => tally.Total
    };

    public static string NormalizeShow(string? show) =>
        ShowChoices.Any(choice => choice.Value == show) ? show! : ShowEveryone;

    /// <summary>
    /// The Type chips: All and each type the search finds, each counted under the
    /// chosen "Show" choice, so a chip's number is what a click on it lists.
    /// </summary>
    public static IReadOnlyList<ChipOption> TypeChips(PersonCountsDto counts, string show) =>
    [
        new ChipOption(TypeAll, "All", CountOf(counts.For(null), show)),
        .. counts.Types.Select(type => new ChipOption(type.PersonType, TypeLabel(type.PersonType), CountOf(type, show)))
    ];

    /// <summary>
    /// The Show chips, counted for the chosen type. Everyone always shows; another
    /// choice shows when someone in the search has it, or while it is chosen.
    /// </summary>
    public static IReadOnlyList<ChipOption> ShowChips(PersonCountsDto counts, string type, string chosen)
    {
        var all = counts.For(null);
        var ofType = counts.For(string.IsNullOrEmpty(type) ? null : type);
        return ShowChoices
            .Where(choice => choice.Value == ShowEveryone || choice.Value == chosen || CountOf(all, choice.Value) > 0)
            .Select(choice => new ChipOption(choice.Value, choice.Label, CountOf(ofType, choice.Value)))
            .ToList();
    }

    /// <summary>What the "Show" choice asks the database for.</summary>
    public static (string? Category, string? Status, bool NeedsPhotos) FilterOf(string show) => NormalizeShow(show) switch
    {
        ShowNeedPhotos => (null, null, true),
        ShowWatchlist => ("Watchlist", null, false),
        ShowVip => (PersonCategory.Vip, null, false),
        ShowInactive => (null, PersonPageStatus.Inactive, false),
        ShowExpired => (null, PersonPageStatus.Expired, false),
        _ => (null, null, false)
    };

    public static string TypeLabel(string? type) => string.IsNullOrWhiteSpace(type) ? "No type" : type.Trim();

    // ---- header ------------------------------------------------------------------------

    /// <summary>"1,000 people · 988 ready for recognition · 12 need photos" (the whole list the account sees).</summary>
    public static IReadOnlyList<TallyPart> Summary(PersonCountsDto counts)
    {
        var parts = new List<TallyPart> { new(counts.Total, counts.Total == 1 ? "person" : "people") };
        if (counts.Total == 0) return parts;

        parts.Add(new TallyPart(counts.Ready, "ready for recognition", Tone.Success));
        if (counts.NeedPhotos > 0) parts.Add(new TallyPart(counts.NeedPhotos, counts.NeedPhotos == 1 ? "needs photos" : "need photos", Tone.Warning));
        if (counts.Watchlist > 0) parts.Add(new TallyPart(counts.Watchlist, "on the watchlist", Tone.Danger));
        return parts;
    }

    // ---- table -------------------------------------------------------------------------

    public static IReadOnlyList<DataColumn> Columns { get; } =
    [
        new("name", "Person", Sortable: true),
        new("type", "Type", "110px", Sortable: true),
        new("category", "Category", "110px"),
        new("photos", "Face photos", "120px", Sortable: true),
        new("status", "Status", "100px"),
        new("actions", "Actions", "120px", Hidden: true)
    ];

    /// <summary>The Sort list beside the search: the column sorts and the two the columns do not have.</summary>
    public static IReadOnlyList<(string Key, string Label)> SortChoices { get; } =
    [
        (PersonPageSort.Name, "Name"),
        (PersonPageSort.Type, "Type"),
        (PersonPageSort.Photos, "Face photos"),
        (PersonPageSort.Newest, "Newest"),
        (PersonPageSort.Expiry, "Expiry date")
    ];

    /// <summary>The order a sort starts in: newest first; the others from the top (A-Z, fewest photos, soonest expiry).</summary>
    public static bool StartsDescending(string sort) => PersonPageSort.Normalize(sort) == PersonPageSort.Newest;

    public static string Initials(string? name)
    {
        var words = (name ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(word => char.IsLetterOrDigit(word[0]))
            .ToList();
        return words.Count switch
        {
            0 => "?",
            1 => char.ToUpperInvariant(words[0][0]).ToString(),
            _ => string.Concat(char.ToUpperInvariant(words[0][0]), char.ToUpperInvariant(words[^1][0]))
        };
    }

    public static bool IsWatchlist(PersonPageRow row) =>
        string.Equals(row.Category, PersonCategory.Blacklist, StringComparison.OrdinalIgnoreCase);

    public static bool IsVip(PersonPageRow row) =>
        string.Equals(row.Category, PersonCategory.Vip, StringComparison.OrdinalIgnoreCase);

    /// <summary>The category's words: Watchlist (stored as Blacklist), VIP or Normal.</summary>
    public static string CategoryWord(PersonPageRow row) => IsWatchlist(row) ? "Watchlist" : IsVip(row) ? "VIP" : "Normal";

    public static Tone CategoryTone(PersonPageRow row) => IsWatchlist(row) ? Tone.Danger : Tone.Info;

    public static string StatusOf(PersonPageRow row, DateTime nowUtc) => PersonPageStatus.Of(row.Status, row.ValidTo, nowUtc);

    public static Tone StatusTone(string status) => status switch
    {
        PersonPageStatus.Active => Tone.Success,
        PersonPageStatus.Expired => Tone.Warning,
        _ => Tone.Neutral
    };

    /// <summary>Under 3 photos the count asks for more; at 0 the cell says "No photo".</summary>
    public const int GoodPhotoCount = 3;

    public static string PhotoWords(int count) => count == 1 ? "1 face photo" : $"{count} face photos";

    // ---- panel -------------------------------------------------------------------------

    public static IReadOnlyList<string> PanelTabs(int photoCount) =>
        ["Profile", $"Photos ({photoCount})", "Sightings", "Access"];

    /// <summary>The readiness line first, then what the record's dates, status and category mean.</summary>
    public static IReadOnlyList<PeopleNote> Notes(PersonPageRow row, DateTime nowUtc)
    {
        var notes = new List<PeopleNote>
        {
            row.PhotoCount switch
            {
                <= 0 => new PeopleNote(Tone.Warning, "Add at least one photo. Recognition cannot find this person yet."),
                < GoodPhotoCount => new PeopleNote(Tone.Warning,
                    $"Works, but 3 or more photos recognise better. This person has {PhotoWords(row.PhotoCount)}."),
                _ => new PeopleNote(Tone.Success, "Ready for recognition.")
            }
        };

        string status = StatusOf(row, nowUtc);
        if (status == PersonPageStatus.Expired)
            notes.Add(new PeopleNote(Tone.Warning, $"Expired: the record was valid until {Day(row.ValidTo)}."));
        else if (status == PersonPageStatus.Inactive)
            notes.Add(new PeopleNote(Tone.Neutral, "Marked inactive."));

        if (IsWatchlist(row))
            notes.Add(new PeopleNote(Tone.Danger, "On the watchlist: a sighting of this person needs attention at once."));

        return notes;
    }

    public static string Day(DateTime value) =>
        value.ToLocalTime().ToString("dd MMM yyyy", CultureInfo.InvariantCulture);

    public static string When(DateTime utc, DateTime nowLocal)
    {
        DateTime local = utc.ToLocalTime();
        string clock = local.ToString("HH:mm", CultureInfo.InvariantCulture);
        return local.Date == nowLocal.Date ? $"Today {clock}"
            : local.Date == nowLocal.Date.AddDays(-1) ? $"Yesterday {clock}"
            : local.ToString("dd MMM yyyy HH:mm", CultureInfo.InvariantCulture);
    }

    /// <summary>The camera's display name, without the place parts in square brackets.</summary>
    public static string CameraName(string? stored) => CameraPlace.Parse(stored).DisplayName;
}
