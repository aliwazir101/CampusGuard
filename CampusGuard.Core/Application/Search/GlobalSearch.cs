using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Application.Users;
using CampusGuard.Core.Domain.Persistence;

namespace CampusGuard.Core.Application.Search;

/// <summary>
/// One hit in the global search dropdown. Kind drives the icon/label
/// grouping; Url is where clicking the result navigates. Everything the
/// UI needs to render and route is here - the layout does no data work.
/// </summary>
public record SearchHit(
    string Kind,        // Person | Vehicle | Camera | Credential
    string Title,
    string Subtitle,
    string Url);

/// <summary>
/// Case- and separator-insensitive substring matching shared by the query
/// and its tests, so "leb 5700" matches a "LEB-5700" plate and "ali"
/// matches "Dr. Ali". Kept pure and static for direct unit testing.
/// </summary>
public static class SearchMatch
{
    /// <summary>Lower-cased, letters+digits only (drops spaces, dashes, dots).</summary>
    public static string Fold(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var chars = text.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray();
        return new string(chars);
    }

    /// <summary>True when the folded needle is a substring of the folded haystack.</summary>
    public static bool Contains(string? haystack, string foldedNeedle)
    {
        if (foldedNeedle.Length == 0) return false;
        return Fold(haystack).Contains(foldedNeedle);
    }
}

/// <summary>
/// SEC-1 3b: with a scope, people, cameras and credentials are limited to
/// the account's scope (the plate watchlist is campus-wide).
/// </summary>
public record GlobalSearchQuery(string Term, int Limit = 8, UserScope? Scope = null) : IRequest<List<SearchHit>>;

/// <summary>
/// Pure builders for the URLs a search hit navigates to. Kept separate
/// and static so the (branching) deep-link logic is unit-testable
/// without spinning up a database.
/// </summary>
public static class SearchLinks
{
    /// <summary>
    /// Deep link to the People page pre-filtered to one person. Prefers
    /// the (unique) registration number and falls back to the name, so
    /// clicking a person result lands on exactly that record.
    /// </summary>
    public static string PersonUrl(string? registrationNo, string? name)
    {
        string focus = !string.IsNullOrWhiteSpace(registrationNo)
            ? registrationNo!
            : (name ?? "");
        return $"/persons?q={Uri.EscapeDataString(focus)}";
    }

    /// <summary>Deep link to the Credentials page pre-filtered to one card id.</summary>
    public static string CredentialUrl(string? credentialId)
        => $"/credentials?q={Uri.EscapeDataString(credentialId ?? "")}";

    /// <summary>
    /// UI-PLAN P4: deep link to Vehicles with the plate chosen. The Vehicles page
    /// reads <c>?plate=</c> from P6 on; until then it opens the page.
    /// </summary>
    public static string VehicleUrl(string? plate)
        => $"/vehicles?plate={Uri.EscapeDataString(plate ?? "")}";

    /// <summary>Deep link to the Cameras page pre-filtered to one camera name.</summary>
    public static string CameraUrl(string? name)
        => $"/cameras?q={Uri.EscapeDataString(name ?? "")}";
}

public class GlobalSearchQueryHandler : IRequestHandler<GlobalSearchQuery, List<SearchHit>>
{
    private readonly IFaceDatabase _database;

    public GlobalSearchQueryHandler(IFaceDatabase database)
    {
        _database = database;
    }

    public Task<List<SearchHit>> Handle(GlobalSearchQuery request, CancellationToken cancellationToken)
    {
        string needle = SearchMatch.Fold(request.Term);
        var hits = new List<SearchHit>();

        // A blank or single-character (after folding) term is not worth
        // running - the dropdown stays closed until there's real intent.
        if (needle.Length < 2)
            return Task.FromResult(hits);

        int limit = Math.Clamp(request.Limit, 1, 25);

        // People - by name or registration number. The URL carries the
        // registration number (unique) as ?q= so the People page opens
        // pre-filtered to exactly this person; name is the fallback when
        // there is no registration number.
        UserScope? scoped = ScopeRules.IsUnscoped(request.Scope) ? null : request.Scope;

        foreach (var p in _database.GetPersons().Where(p => scoped == null || scoped.AllowsPerson(p.Id)))
        {
            if (SearchMatch.Contains(p.Name, needle) || SearchMatch.Contains(p.RegistrationNo, needle))
            {
                hits.Add(new SearchHit(
                    "Person",
                    p.Name,
                    $"{p.PersonType} - {p.RegistrationNo}",
                    SearchLinks.PersonUrl(p.RegistrationNo, p.Name)));
            }
        }

        // Vehicles - by watchlisted plate.
        foreach (var v in _database.GetPlateWatchEntries())
        {
            if (SearchMatch.Contains(v.Plate, needle) || SearchMatch.Contains(v.PlateKey, needle))
                hits.Add(new SearchHit(
                    "Vehicle",
                    v.Plate,
                    $"{v.Category} watchlist",
                    SearchLinks.VehicleUrl(v.Plate)));
        }

        // Cameras - by name.
        foreach (var c in _database.GetCameras().Where(c => scoped == null || scoped.AllowsCamera(c.Name)))
        {
            if (SearchMatch.Contains(c.Name, needle))
                hits.Add(new SearchHit(
                    "Camera",
                    c.Name,
                    c.Enabled ? "Camera - enabled" : "Camera - disabled",
                    SearchLinks.CameraUrl(c.Name)));
        }

        // Credentials - by card id.
        foreach (var cr in _database.GetCredentials().Where(cr => scoped == null || scoped.AllowsPerson(cr.PersonId)))
        {
            if (SearchMatch.Contains(cr.CredentialId, needle))
                hits.Add(new SearchHit(
                    "Credential",
                    cr.CredentialId,
                    $"{cr.Type} - {cr.Status}",
                    SearchLinks.CredentialUrl(cr.CredentialId)));
        }

        // Stable, useful ordering: exact (folded) matches first, then
        // alphabetical, then capped.
        var ordered = hits
            .OrderByDescending(h => SearchMatch.Fold(h.Title) == needle)
            .ThenBy(h => h.Title, StringComparer.OrdinalIgnoreCase)
            .Take(limit)
            .ToList();

        return Task.FromResult(ordered);
    }
}
