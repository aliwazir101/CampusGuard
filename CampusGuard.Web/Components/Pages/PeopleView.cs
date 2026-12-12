using System.Globalization;
using CampusGuard.Core.Application.Persons.Commands;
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

    /// <summary>
    /// UI-PLAN P4 (owner's note): photo files are saved but the recognition service has not
    /// made their face templates yet (it does so within about a minute). Neutral, not amber.
    /// </summary>
    public const string GettingReady = "Photo saved · getting ready (about a minute)";

    /// <summary>The list cell's short form of <see cref="GettingReady"/>.</summary>
    public const string GettingReadyShort = "Getting ready";

    /// <summary>True when the person has photo files on disk and no face template yet.</summary>
    public static bool IsGettingReady(PersonPageRow row, int photoFiles) => row.PhotoCount <= 0 && photoFiles > 0;

    /// <summary>
    /// The readiness line first, then what the record's dates, status and category mean.
    /// <paramref name="photoFiles"/> is the number of the person's photo files (the panel reads it).
    /// </summary>
    public static IReadOnlyList<PeopleNote> Notes(PersonPageRow row, DateTime nowUtc, int photoFiles = 0)
    {
        var notes = new List<PeopleNote>
        {
            row.PhotoCount switch
            {
                <= 0 when photoFiles > 0 => new PeopleNote(Tone.Neutral, GettingReady),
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

    // ---- UI-PLAN P3 (5.5, mockup AddPersonTB): Add person, Add photos, enrol from Unknown faces

    public const int MaxPhotos = 5;
    public const long MaxPhotoBytes = 10 * 1024 * 1024;

    /// <summary>The enrolment command makes a new record valid for this many years.</summary>
    public const int ValidYears = 4;

    /// <summary>Owner, P3: the form opens on Staff, also when it comes from Unknown faces.</summary>
    public const string DefaultType = "Staff";

    /// <summary>The four types the form has always offered (decision D3 is open), Staff first.</summary>
    public static IReadOnlyList<string> EnrolTypes { get; } = ["Staff", "Student", "Faculty", "Visitor"];

    /// <summary>An administrator's choices; Watchlist is stored as Blacklist.</summary>
    public static IReadOnlyList<(string Value, string Label)> EnrolCategories { get; } =
        [("Normal", "Normal"), (PersonCategory.Vip, "VIP"), (PersonCategory.Blacklist, "Watchlist")];

    public const string AddPersonLine = "Photos first, then who the person is.";
    public const string AddPhotosLine = "Add up to 5 more face photos of this person.";
    public const string PhotoRules = "JPG, PNG or BMP, up to 10 MB each, one face per photo.";
    public const string IdNumberHint = "Staff card, student or visitor number.";
    public const string ValidHint = "4 years from today.";
    public const string CategoryAdminOnly = "Only an administrator adds VIP or watchlist people.";
    public const string WatchlistWarning =
        "Watchlist raises an alert every time this person is seen. Use it only for a real reason, " +
        "and never for members of the public during a trial.";
    public const string OverrideWords =
        "Save even if a photo looks like someone already enrolled, for example a twin. " +
        "Check the photos by eye first. Recorded in the audit log.";
    public const string RestrictedAddPhotos =
        "Only an administrator adds photos to a VIP or watchlist person. Ask an administrator.";
    public const string EnrolLinkNoPermission =
        "That link adds a person from Unknown faces. Adding people needs an operator or administrator account.";
    public const string EnrolNotAllowed = "Your account may not save this. Ask an administrator.";
    public const string EnrolFailed = "The person was not saved. Try again in a moment.";
    public const string AddedLine = "Added. Recognition uses the photos within a minute.";
    public const string PhotosAddedLine = "Photos added. Recognition uses them within a minute.";
    public const string NotCheckedLine = "The face check could not run just now. Save checks the photos again.";

    public static string FromUnknownLine(string? camera) =>
        string.IsNullOrWhiteSpace(camera)
            ? "From Unknown faces: the camera photo is already added."
            : $"From Unknown faces: the photo from {camera} is already added.";

    public static bool IsWatchlistCategory(string? category) =>
        string.Equals(category, PersonCategory.Blacklist, StringComparison.OrdinalIgnoreCase);

    /// <summary>A stored category in words: Watchlist (stored as Blacklist), VIP or Normal.</summary>
    public static string CategoryWordOf(string? category) =>
        IsWatchlistCategory(category) ? "Watchlist"
        : string.Equals(category, PersonCategory.Vip, StringComparison.OrdinalIgnoreCase) ? "VIP"
        : "Normal";

    public static string SlotWord(bool fromCamera, int index) =>
        fromCamera ? "Camera photo" : $"Photo {(index + 1).ToString(CultureInfo.InvariantCulture)}";

    private static readonly string[] PhotoExtensions = [".jpg", ".jpeg", ".png", ".bmp"];

    /// <summary>The enrolment command's own list of file types.</summary>
    public static bool IsPhotoFile(string? fileName) =>
        PhotoExtensions.Contains(Path.GetExtension(fileName ?? "").ToLowerInvariant());

    public static string NotAPhoto(string fileName) => $"\"{fileName}\" is not a JPG, PNG or BMP photo.";

    public static string TooLarge(string fileName) => $"\"{fileName}\" is larger than 10 MB.";

    public static string TooManyPhotos(int free) =>
        free <= 0
            ? "The form holds 5 photos. Take one out to add another."
            : $"The form holds 5 photos: the first {free.ToString(CultureInfo.InvariantCulture)} you chose were added.";

    public static PhotoCheck NotChecked { get; } = new(Tone.Neutral, "Not checked");
    public static PhotoCheck FaceFound { get; } = new(Tone.Success, "Face found");

    /// <summary>
    /// One photo's face check before saving: the screening the enrolment command runs
    /// again on Save. The other person's name is for an administrator only.
    /// </summary>
    public static PhotoCheck CheckOf(EnrollmentScreeningResult result, bool isAdmin)
    {
        if (!result.Available)
            return NotChecked;

        if (result.Problems?.OrderBy(problem => problem.PhotoIndex).FirstOrDefault() is { } problem)
            return new PhotoCheck(Tone.Warning, ProblemWord(problem.Code), ProblemAdvice(problem.Code));

        if (result.Conflicts.OrderByDescending(conflict => conflict.Similarity).FirstOrDefault() is { } conflict)
        {
            return new PhotoCheck(Tone.Danger, "Already enrolled?",
                isAdmin
                    ? $"Looks like {conflict.MatchedPersonName}, who is already enrolled. Check the photos by eye."
                    : "Looks like a person who is already enrolled. Use other photos, or ask an administrator to check it.",
                LooksEnrolled: true);
        }

        return FaceFound;
    }

    /// <summary>The lines under the photo slots: what to do about each photo the check did not pass.</summary>
    public static IReadOnlyList<PeopleNote> CheckLines(IReadOnlyList<(bool FromCamera, PhotoCheck? Check)> photos)
    {
        var lines = new List<PeopleNote>();
        for (int i = 0; i < photos.Count; i++)
        {
            if (photos[i].Check is { Advice: { } advice } check)
                lines.Add(new PeopleNote(check.Tone, $"{SlotWord(photos[i].FromCamera, i)}: {advice}"));
        }

        if (photos.Any(photo => photo.Check == NotChecked))
            lines.Add(new PeopleNote(Tone.Neutral, NotCheckedLine));

        return lines;
    }

    private static bool IsNoClearFace(string code) =>
        code is EnrollmentScreeningProblem.NoClearFaceCode or "NoFace";

    private static bool IsIncomplete(string code) =>
        code is "PartialFace" or "IncompleteFace" or "InvalidFaceGeometry";

    public static string ProblemWord(string code) =>
        IsNoClearFace(code) ? "No clear face"
        : code == "MultipleFaces" ? "More than one face"
        : code == "FaceTooSmall" ? "Face too small"
        : IsIncomplete(code) ? "Face not complete"
        : code == "LowDetectionConfidence" ? "Face not clear"
        : code == "BlurredFace" ? "Too blurred"
        : "Not usable";

    public static string ProblemHeading(string code) =>
        IsNoClearFace(code) ? "No clear face found"
        : code == "MultipleFaces" ? "More than one face"
        : code == "FaceTooSmall" ? "The face is too small"
        : IsIncomplete(code) ? "The face is not complete"
        : code == "LowDetectionConfidence" ? "The face is not clear"
        : code == "BlurredFace" ? "The photo is too blurred"
        : "This photo cannot be used";

    public static string ProblemAdvice(string code) =>
        IsNoClearFace(code) ? "Use a front-facing photo taken from about 1 to 1.5 m, with the whole head in the picture."
        : code == "MultipleFaces" ? "Use a photo with one person only."
        : code == "FaceTooSmall" ? "Use a closer photo where the face is larger."
        : IsIncomplete(code) ? "Use a photo showing the whole face: both eyes, nose, mouth and chin."
        : code == "LowDetectionConfidence" ? "Use a front-facing photo with clearer light and nothing over the face."
        : code == "BlurredFace" ? "Use a sharper photo, without movement blur."
        : "Use a clear photo with exactly one face.";

    // ---- UI-PLAN P3 (5.6): Compare a face ---------------------------------------------

    public const string ComparePurpose = "Upload a photo to see who it looks like among enrolled people.";
    public const string CompareRules = "One clear photo of one person. JPG, PNG or BMP, up to 10 MB.";
    public const string CompareWaiting = "Choose a photo to see who it looks like.";
    public const string CompareNobody = "No one enrolled looks like this.";
    public const string CompareCannotCompare =
        "This photo cannot be compared with the saved faces. Ask an administrator to check the face models.";
    public const string CompareUnavailable =
        "Comparing faces is not available on this computer just now. Try again later, or ask an administrator.";
    public const string CompareFailed = "The photo could not be compared. Try again.";
    public const string CompareNotInYourList = "This person is not in your list of people.";

    public static string Percent(double value) =>
        (double.IsFinite(value) ? Math.Clamp(value, 0d, 1d) : 0d).ToString("P1", CultureInfo.InvariantCulture).Replace(" ", "");

    public static string CompareScoreLine(double similarity, double threshold) =>
        $"Match score {Percent(similarity)}. The face check treats {Percent(threshold)} or more as the same person. " +
        "Only administrators see this score.";

    public static string CompareClosestLine(double similarity, double floor) =>
        $"Closest score {Percent(similarity)}, under {Percent(floor)}, so no name is shown. Only administrators see this score.";

    // ---- UI-PLAN P3 (5.6): Records to fix ---------------------------------------------

    public const string RecordsPurpose = "Records that may need a look. Nothing here changes a record: open a person to check.";
    public const string RecordsToFixCounts =
        "Counts people who need photos, expired records, and ID numbers and names used twice. " +
        "Photos used twice are counted when the list opens.";

    /// <summary>"Records to fix (12)"; without a number while the count could not be read.</summary>
    public static string RecordsToFixButton(int? count) =>
        count is int n ? $"{RecordsToFix} ({n.ToString("N0", CultureInfo.InvariantCulture)})" : RecordsToFix;
}

/// <summary>One photo's face check in the Add person form; Advice says what to do about it.</summary>
public sealed record PhotoCheck(Tone Tone, string Word, string? Advice = null, bool LooksEnrolled = false);

/// <summary>What "Compare a face" found: sure (at the screening threshold) or a near candidate.</summary>
public sealed record CompareOutcome(int PersonId, string Name, string Category, double Similarity, bool Sure)
{
    public string Heading => Sure ? $"Looks like {Name}" : $"Might be {Name}";

    public string Line => Sure
        ? "Check the photos by eye before you act."
        : "Not close enough to be sure. Check the photos by eye.";

    public Tone Tone => !Sure ? Tone.Warning : PeopleView.IsWatchlistCategory(Category) ? Tone.Danger : Tone.Info;
}
