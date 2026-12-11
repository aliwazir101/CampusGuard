using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Application.Users;
using CampusGuard.Core.Domain.AI;
using CampusGuard.Core.Domain.Common;
using CampusGuard.Core.Domain.Persistence;

namespace CampusGuard.Core.Application.Persons.Queries;

/// <summary>Rows per page of the People list (UI-PLAN P2).</summary>
public static class PersonPaging
{
    public static IReadOnlyList<int> PageSizes { get; } = [25, 50, 100];

    public const int DefaultPageSize = 25;

    public static int ClampPageSize(int size) => PageSizes.Contains(size) ? size : DefaultPageSize;

    public static int PageCount(int total, int pageSize) =>
        Math.Max(1, (int)Math.Ceiling(total / (double)ClampPageSize(pageSize)));

    /// <summary>"Watchlist" on the page is the stored category "Blacklist".</summary>
    public static string? StoredCategory(string? category) =>
        string.IsNullOrWhiteSpace(category) ? null
        : category.Trim().Equals("Watchlist", StringComparison.OrdinalIgnoreCase) ? PersonCategory.Blacklist
        : category.Trim().Equals(PersonCategory.Vip, StringComparison.OrdinalIgnoreCase) ? PersonCategory.Vip
        : category.Trim().Equals(PersonCategory.Blacklist, StringComparison.OrdinalIgnoreCase) ? PersonCategory.Blacklist
        : category.Trim().Equals(PersonCategory.Normal, StringComparison.OrdinalIgnoreCase) ? PersonCategory.Normal
        : null;
}

/// <summary>One page of people, the total, and the page actually shown (a page past the end shows the last one).</summary>
public sealed record PersonsPageDto(IReadOnlyList<PersonPageRow> Items, int Total, int Page, int PageSize)
{
    public static PersonsPageDto Empty(int pageSize) =>
        new(Array.Empty<PersonPageRow>(), 0, 1, PersonPaging.ClampPageSize(pageSize));

    public int PageCount => PersonPaging.PageCount(Total, PageSize);

    /// <summary>The first row's number on this page (1-based), 0 when there are none.</summary>
    public int First => Total == 0 ? 0 : (Page - 1) * PageSize + 1;

    public int Last => Math.Min(Total, Page * PageSize);
}

/// <summary>
/// UI-PLAN P2: the People list, paged by the database. Search on name or ID
/// number; filters by type, category (Normal, VIP, Blacklist or "Watchlist"),
/// status (Active, Inactive, Expired) and "needs photos"; sort by name, type,
/// photos, newest or expiry. A scoped account sees only its assigned people,
/// and nobody when none is assigned.
/// </summary>
public sealed record GetPersonsPageQuery(
    string? Search = null,
    string? PersonType = null,
    string? Category = null,
    string? Status = null,
    bool NeedsPhotos = false,
    string Sort = PersonPageSort.Name,
    bool Descending = false,
    int Page = 1,
    int PageSize = PersonPaging.DefaultPageSize,
    UserScope? Scope = null) : IRequest<PersonsPageDto>;

public sealed class GetPersonsPageQueryHandler : IRequestHandler<GetPersonsPageQuery, PersonsPageDto>
{
    private readonly IFaceDatabase _database;

    public GetPersonsPageQueryHandler(IFaceDatabase database)
    {
        _database = database;
    }

    public Task<PersonsPageDto> Handle(GetPersonsPageQuery request, CancellationToken cancellationToken)
    {
        int pageSize = PersonPaging.ClampPageSize(request.PageSize);
        IReadOnlyCollection<int>? allowed = request.Scope is { IsUnscoped: false } ? request.Scope.PersonIds : null;

        if (allowed is { Count: 0 })
            return Task.FromResult(PersonsPageDto.Empty(pageSize));

        DateTime now = DateTime.UtcNow;
        int page = Math.Max(1, request.Page);

        PersonPageRequest Ask(int pageNumber) => new(
            Search: request.Search,
            PersonType: request.PersonType,
            Category: PersonPaging.StoredCategory(request.Category),
            Status: PersonPageStatus.Normalize(request.Status),
            NeedsPhotos: request.NeedsPhotos,
            Sort: PersonPageSort.Normalize(request.Sort),
            Descending: request.Descending,
            Skip: (pageNumber - 1) * pageSize,
            Take: pageSize,
            NowUtc: now,
            AllowedPersonIds: allowed);

        var result = _database.GetPersonsPage(Ask(page));

        // A page past the end (the list shrank, or a typed page number) shows the last page.
        int lastPage = PersonPaging.PageCount(result.Total, pageSize);
        if (result.Total > 0 && page > lastPage)
        {
            page = lastPage;
            result = _database.GetPersonsPage(Ask(page));
        }

        return Task.FromResult(new PersonsPageDto(result.Items, result.Total, result.Total == 0 ? 1 : page, pageSize));
    }
}

/// <summary>The counts behind the People page's summary line and chips, per person type.</summary>
public sealed record PersonCountsDto(IReadOnlyList<PersonTypeTally> Types)
{
    public static PersonCountsDto Empty { get; } = new(Array.Empty<PersonTypeTally>());

    public int Total => Types.Sum(t => t.Total);
    public int Ready => Types.Sum(t => t.Ready);
    public int NeedPhotos => Types.Sum(t => t.NeedPhotos);
    public int Watchlist => Types.Sum(t => t.Watchlist);
    public int Vip => Types.Sum(t => t.Vip);
    public int Active => Types.Sum(t => t.Active);
    public int Inactive => Types.Sum(t => t.Inactive);
    public int Expired => Types.Sum(t => t.Expired);

    /// <summary>The counts of one type, or of every type when <paramref name="personType"/> is empty.</summary>
    public PersonTypeTally For(string? personType)
    {
        var rows = string.IsNullOrWhiteSpace(personType)
            ? Types
            : Types.Where(t => string.Equals(t.PersonType, personType, StringComparison.OrdinalIgnoreCase)).ToList();

        return new PersonTypeTally(
            personType ?? "",
            rows.Sum(t => t.Total), rows.Sum(t => t.Ready), rows.Sum(t => t.NeedPhotos), rows.Sum(t => t.Watchlist),
            rows.Sum(t => t.Vip), rows.Sum(t => t.Active), rows.Sum(t => t.Inactive), rows.Sum(t => t.Expired));
    }
}

public sealed record GetPersonCountsQuery(string? Search = null, UserScope? Scope = null) : IRequest<PersonCountsDto>;

public sealed class GetPersonCountsQueryHandler : IRequestHandler<GetPersonCountsQuery, PersonCountsDto>
{
    private readonly IFaceDatabase _database;

    public GetPersonCountsQueryHandler(IFaceDatabase database)
    {
        _database = database;
    }

    public Task<PersonCountsDto> Handle(GetPersonCountsQuery request, CancellationToken cancellationToken)
    {
        IReadOnlyCollection<int>? allowed = request.Scope is { IsUnscoped: false } ? request.Scope.PersonIds : null;

        if (allowed is { Count: 0 })
            return Task.FromResult(PersonCountsDto.Empty);

        return Task.FromResult(new PersonCountsDto(
            _database.GetPersonTallies(request.Search, DateTime.UtcNow, allowed)));
    }
}

/// <summary>One row of a person's recent activity, without the match score.</summary>
public sealed record PersonActivityRow(DateTime TimestampUtc, string CameraId, string Direction, string Decision);

/// <summary>A person's newest camera sightings and entries / exits (real rows only).</summary>
public sealed record PersonActivityDto(IReadOnlyList<PersonActivityRow> Sightings, IReadOnlyList<PersonActivityRow> Entries)
{
    public static PersonActivityDto Empty { get; } = new(Array.Empty<PersonActivityRow>(), Array.Empty<PersonActivityRow>());

    /// <summary>The newest of the two lists: when and where the person was last seen, or null.</summary>
    public PersonActivityRow? LastSeen =>
        Sightings.Concat(Entries).OrderByDescending(row => row.TimestampUtc).FirstOrDefault();
}

/// <summary>
/// UI-PLAN P2: the detail panel's one read for one person. A scoped account
/// gets nothing for a person outside its scope; for a person in scope every
/// row is visible (an access log is in scope by its camera OR its person).
/// </summary>
public sealed record GetPersonActivityQuery(int PersonId, int Limit = 10, UserScope? Scope = null)
    : IRequest<PersonActivityDto>;

public sealed class GetPersonActivityQueryHandler : IRequestHandler<GetPersonActivityQuery, PersonActivityDto>
{
    private readonly IFaceDatabase _database;

    public GetPersonActivityQueryHandler(IFaceDatabase database)
    {
        _database = database;
    }

    public Task<PersonActivityDto> Handle(GetPersonActivityQuery request, CancellationToken cancellationToken)
    {
        if (request.PersonId <= 0 || (request.Scope is { IsUnscoped: false } && !request.Scope.AllowsPerson(request.PersonId)))
            return Task.FromResult(PersonActivityDto.Empty);

        int limit = Math.Clamp(request.Limit, 1, 50);

        IReadOnlyList<PersonActivityRow> Read(string classification) =>
            _database.GetRecentAccessLogsForPerson(request.PersonId, classification, limit)
                .Select(log => new PersonActivityRow(log.TimestampUtc, log.CameraId, log.Direction, log.Decision))
                .ToList();

        return Task.FromResult(new PersonActivityDto(
            Read(EventClassification.Observation),
            Read(EventClassification.Access)));
    }
}
