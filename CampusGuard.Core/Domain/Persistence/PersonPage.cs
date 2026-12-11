namespace CampusGuard.Core.Domain.Persistence;

/// <summary>
/// UI-PLAN P2: one page of the People list, worked out by the database
/// (search, filters, sort, skip and take) instead of loading every person.
/// <see cref="AllowedPersonIds"/> null = unscoped; an empty set = nobody.
/// </summary>
public sealed record PersonPageRequest(
    string? Search = null,
    string? PersonType = null,
    string? Category = null,
    string? Status = null,
    bool NeedsPhotos = false,
    string Sort = PersonPageSort.Name,
    bool Descending = false,
    int Skip = 0,
    int Take = PersonPageLimits.DefaultTake,
    DateTime NowUtc = default,
    IReadOnlyCollection<int>? AllowedPersonIds = null);

/// <summary>
/// One row of the People list. <see cref="PhotoCount"/> is a grouped count of
/// the stored face templates (never the vectors themselves); <see cref="Category"/>
/// is Normal, VIP or Blacklist from the watchlist tables the Worker keeps in
/// step with the enrolment folders (Blacklist wins over VIP, as in the gallery).
/// </summary>
public sealed record PersonPageRow(
    int Id,
    string RegistrationNo,
    string Name,
    string PersonType,
    string Status,
    DateTime ValidFrom,
    DateTime ValidTo,
    DateTime CreatedUtc,
    int PhotoCount,
    string Category);

public sealed record PersonPageResult(IReadOnlyList<PersonPageRow> Items, int Total)
{
    public static PersonPageResult Empty { get; } = new(Array.Empty<PersonPageRow>(), 0);
}

/// <summary>Counts for one person type, under the same search and scope as the list.</summary>
public sealed record PersonTypeTally(
    string PersonType,
    int Total,
    int Ready,
    int NeedPhotos,
    int Watchlist,
    int Vip,
    int Active,
    int Inactive,
    int Expired);

/// <summary>The sort keys of the People list. Anything else sorts by name.</summary>
public static class PersonPageSort
{
    public const string Name = "name";
    public const string Type = "type";
    public const string Photos = "photos";
    public const string Newest = "newest";
    public const string Expiry = "expiry";

    public static IReadOnlyList<string> All { get; } = [Name, Type, Photos, Newest, Expiry];

    public static string Normalize(string? sort) =>
        All.FirstOrDefault(key => string.Equals(key, sort?.Trim(), StringComparison.OrdinalIgnoreCase)) ?? Name;
}

/// <summary>
/// The status words of the list, worked out the same way in the three
/// databases: Expired when the valid-until date has passed, otherwise Active
/// when the stored status is "Active", otherwise Inactive.
/// </summary>
public static class PersonPageStatus
{
    public const string Active = "Active";
    public const string Inactive = "Inactive";
    public const string Expired = "Expired";

    public static bool IsExpired(DateTime validTo, DateTime nowUtc) =>
        validTo.ToUniversalTime() < nowUtc;

    public static bool IsStoredActive(string? status) =>
        string.Equals(status?.Trim(), Active, StringComparison.OrdinalIgnoreCase);

    public static string Of(string? status, DateTime validTo, DateTime nowUtc) =>
        IsExpired(validTo, nowUtc) ? Expired : IsStoredActive(status) ? Active : Inactive;

    public static string? Normalize(string? status) =>
        new[] { Active, Inactive, Expired }.FirstOrDefault(word =>
            string.Equals(word, status?.Trim(), StringComparison.OrdinalIgnoreCase));
}

public static class PersonPageLimits
{
    public const int DefaultTake = 25;
    public const int MaxTake = 100;

    public static int ClampTake(int take) => Math.Clamp(take, 1, MaxTake);
}
