using System.Security.Cryptography;
using System.Text;

namespace CampusGuard.Core.Application.Persons;

/// <summary>
/// REC-1 R1b: one fingerprint of the person records the face gallery depends
/// on - who exists, their name and status, and who is on which watchlist. The
/// Worker compares it about once a minute and reloads the gallery only when
/// it differs, so a person deleted, renamed, deactivated or moved between
/// watchlists directly in the database is noticed without a restart and
/// without anyone touching the Enroll folder.
///
/// All three IFaceDatabase implementations feed their rows through this one
/// function. The result is two SHA-256 values in hex, "persons.watchlists": it
/// carries no name and is safe to keep in memory or compare, but there is no
/// reason to log it.
/// </summary>
public static class PersonRosterStamp
{
    public static string Compute(
        IEnumerable<(int Id, string Name, string Status)> persons,
        IEnumerable<(string Watchlist, int PersonId)> watchlistEntries)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        foreach (var person in persons.OrderBy(p => p.Id))
            Append(hash, "P", person.Id, person.Name, person.Status);
        string personsPart = Convert.ToHexString(hash.GetHashAndReset());

        foreach (var entry in watchlistEntries
                     .OrderBy(e => e.Watchlist, StringComparer.Ordinal)
                     .ThenBy(e => e.PersonId))
            Append(hash, "W", entry.PersonId, entry.Watchlist, string.Empty);

        return personsPart + "." + Convert.ToHexString(hash.GetHashAndReset());
    }

    /// <summary>
    /// The stamp a gallery load leaves behind, from the stamps read just before
    /// and just after it. Persons come from BEFORE the load: a person changed
    /// while the load ran still differs at the next check. Watchlists come from
    /// AFTER it: the load itself rewrites them from the Enroll folder names (the
    /// source of truth for VIP and Blacklist), and its own correction must not
    /// count as a change. Empty when either read failed.
    /// </summary>
    public static string AfterLoad(string before, string after)
    {
        int beforeDot = before.IndexOf('.');
        int afterDot = after.IndexOf('.');
        if (beforeDot <= 0 || afterDot <= 0) return string.Empty;
        return string.Concat(before.AsSpan(0, beforeDot), after.AsSpan(afterDot));
    }

    // Length-prefixed fields: "ab" + "c" can never hash like "a" + "bc".
    private static void Append(IncrementalHash hash, string kind, int id, string? first, string? second)
    {
        first ??= string.Empty;
        second ??= string.Empty;
        hash.AppendData(Encoding.UTF8.GetBytes(
            $"{kind}|{id}|{first.Length}:{first}|{second.Length}:{second}\n"));
    }
}
