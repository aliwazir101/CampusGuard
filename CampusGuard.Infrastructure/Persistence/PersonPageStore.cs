using System.Data.Common;
using System.Globalization;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;

namespace CampusGuard.Infrastructure.Persistence;

/// <summary>
/// UI-PLAN P2: the People list's page, counts and one person's recent rows,
/// shared by the SQLite and PostgreSQL databases (the caller holds its lock
/// and its connection, as with <see cref="FaceTemplateSourceStore"/>). Every
/// value is a parameter; only fixed SQL words are put together here. The
/// photo count is a grouped count of FaceEmbeddings (no vector is read) and
/// the category comes from the watchlist tables, Blacklist before VIP.
/// </summary>
internal static class PersonPageStore
{
    private const string PageColumns =
        "Id, RegistrationNo, Name, PersonType, Status, ValidFrom, ValidTo, CreatedUtc, Photos, Category";

    private const string AccessLogColumns =
        "Id, TimestampUtc, PersonId, UnknownPersonId, CameraId, Similarity, IsMatch, Direction, LivenessVerified, " +
        "LivenessScore, Decision, Category, ClipFile, EventClassification, VerificationLevel, RelatedEventId, " +
        "IsSimulated, SnapshotFile, EvidenceExpiredUtc";

    internal static PersonPageResult GetPage(DbConnection connection, PersonPageRequest request, bool postgres)
    {
        int[]? allowed = request.AllowedPersonIds?.Distinct().ToArray();
        if (allowed is { Length: 0 })
            return PersonPageResult.Empty;

        var values = new List<(string Name, object Value)>();
        string baseSql = BaseSql(request.Search, request.NowUtc, allowed, postgres, values);
        string where = Filters(request, values);

        int total;
        using (var count = ObservationAlertStore.Command(connection, null,
                   baseSql + " SELECT COUNT(*) FROM base" + where + ";", values.ToArray()))
        {
            total = Convert.ToInt32(count.ExecuteScalar(), CultureInfo.InvariantCulture);
        }

        if (total == 0)
            return PersonPageResult.Empty;

        values.Add(("take", PersonPageLimits.ClampTake(request.Take)));
        values.Add(("skip", Math.Max(0, request.Skip)));

        var rows = new List<PersonPageRow>();
        using var cmd = ObservationAlertStore.Command(connection, null,
            baseSql + " SELECT " + PageColumns + " FROM base" + where +
            " ORDER BY " + OrderBy(request.Sort, request.Descending, postgres) +
            " LIMIT @take OFFSET @skip;",
            values.ToArray());
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            rows.Add(new PersonPageRow(
                Convert.ToInt32(reader.GetValue(0), CultureInfo.InvariantCulture),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetString(4),
                ObservationAlertStore.ReadTime(reader, 5),
                ObservationAlertStore.ReadTime(reader, 6),
                ObservationAlertStore.ReadTime(reader, 7),
                Convert.ToInt32(reader.GetValue(8), CultureInfo.InvariantCulture),
                reader.GetString(9)));
        }

        return new PersonPageResult(rows, total);
    }

    internal static IReadOnlyList<PersonTypeTally> GetTallies(
        DbConnection connection, string? search, DateTime nowUtc, IReadOnlyCollection<int>? allowedPersonIds, bool postgres)
    {
        int[]? allowed = allowedPersonIds?.Distinct().ToArray();
        if (allowed is { Length: 0 })
            return Array.Empty<PersonTypeTally>();

        var values = new List<(string Name, object Value)>();
        string baseSql = BaseSql(search, nowUtc, allowed, postgres, values);

        using var cmd = ObservationAlertStore.Command(connection, null,
            baseSql + @"
SELECT PersonType,
       COUNT(*),
       SUM(CASE WHEN Photos > 0 THEN 1 ELSE 0 END),
       SUM(CASE WHEN Photos = 0 THEN 1 ELSE 0 END),
       SUM(CASE WHEN Category = 'Blacklist' THEN 1 ELSE 0 END),
       SUM(CASE WHEN Category = 'VIP' THEN 1 ELSE 0 END),
       SUM(CASE WHEN Expired = 0 AND StoredActive = 1 THEN 1 ELSE 0 END),
       SUM(CASE WHEN Expired = 0 AND StoredActive = 0 THEN 1 ELSE 0 END),
       SUM(Expired)
FROM base
GROUP BY PersonType
ORDER BY PersonType;",
            values.ToArray());

        var tallies = new List<PersonTypeTally>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            int Int(int index) => reader.IsDBNull(index)
                ? 0
                : Convert.ToInt32(reader.GetValue(index), CultureInfo.InvariantCulture);

            tallies.Add(new PersonTypeTally(
                reader.GetString(0), Int(1), Int(2), Int(3), Int(4), Int(5), Int(6), Int(7), Int(8)));
        }

        return tallies;
    }

    internal static IReadOnlyList<AccessLog> GetRecentForPerson(
        DbConnection connection, int personId, string eventClassification, int limit, bool postgres)
    {
        if (personId <= 0 || string.IsNullOrWhiteSpace(eventClassification))
            return Array.Empty<AccessLog>();

        // IX_AccessLogs_PersonId keeps this to the person's own rows.
        using var cmd = ObservationAlertStore.Command(connection, null,
            "SELECT " + AccessLogColumns + " FROM AccessLogs" +
            " WHERE PersonId = @person AND EventClassification = @class AND IsSimulated = " +
            (postgres ? "FALSE" : "0") +
            " ORDER BY TimestampUtc DESC, Id DESC LIMIT @limit;",
            ("person", personId), ("class", eventClassification), ("limit", Math.Clamp(limit, 1, 50)));

        var rows = new List<AccessLog>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            rows.Add(new AccessLog
            {
                Id = Convert.ToInt32(r.GetValue(0), CultureInfo.InvariantCulture),
                TimestampUtc = Utc(ObservationAlertStore.ReadTime(r, 1)),
                PersonId = r.IsDBNull(2) ? null : Convert.ToInt32(r.GetValue(2), CultureInfo.InvariantCulture),
                UnknownPersonId = r.IsDBNull(3) ? null : Convert.ToInt32(r.GetValue(3), CultureInfo.InvariantCulture),
                CameraId = r.GetString(4),
                Similarity = r.GetDouble(5),
                IsMatch = Convert.ToBoolean(r.GetValue(6), CultureInfo.InvariantCulture),
                Direction = r.GetString(7),
                LivenessVerified = Convert.ToBoolean(r.GetValue(8), CultureInfo.InvariantCulture),
                LivenessScore = r.IsDBNull(9) ? null : r.GetDouble(9),
                Decision = r.GetString(10),
                Category = r.GetString(11),
                ClipFile = r.IsDBNull(12) ? null : r.GetString(12),
                EventClassification = r.GetString(13),
                VerificationLevel = r.GetString(14),
                RelatedEventId = r.IsDBNull(15) ? null : Convert.ToInt32(r.GetValue(15), CultureInfo.InvariantCulture),
                IsSimulated = Convert.ToBoolean(r.GetValue(16), CultureInfo.InvariantCulture),
                SnapshotFile = r.IsDBNull(17) ? null : r.GetString(17),
                EvidenceExpiredUtc = r.IsDBNull(18) ? null : Utc(ObservationAlertStore.ReadTime(r, 18))
            });
        }

        return rows;
    }

    /// <summary>The "base" CTE: one row per person in search and scope, with its photo count, category and status flags.</summary>
    private static string BaseSql(
        string? search, DateTime nowUtc, int[]? allowed, bool postgres, List<(string Name, object Value)> values)
    {
        DateTime now = nowUtc == default ? DateTime.UtcNow : nowUtc.ToUniversalTime();
        values.Add(("now", ObservationAlertStore.Time(now, postgres)));

        string expired = postgres
            ? "p.ValidTo < @now"
            : "julianday(p.ValidTo) < julianday(@now)";

        string searchClause = string.Empty;
        string token = (search ?? string.Empty).Trim();
        if (token.Length > 0)
        {
            values.Add(("search", token));
            searchClause = postgres
                ? " AND (POSITION(LOWER(@search) IN LOWER(p.Name)) > 0 OR POSITION(LOWER(@search) IN LOWER(p.RegistrationNo)) > 0)"
                : " AND (instr(lower(p.Name), lower(@search)) > 0 OR instr(lower(p.RegistrationNo), lower(@search)) > 0)";
        }

        string scopeClause = string.Empty;
        if (allowed != null)
        {
            var names = new List<string>(allowed.Length);
            for (int index = 0; index < allowed.Length; index++)
            {
                values.Add(($"scope{index}", allowed[index]));
                names.Add($"@scope{index}");
            }

            scopeClause = $" AND p.Id IN ({string.Join(", ", names)})";
        }

        return $@"
WITH ph AS (
    SELECT fp.PersonId AS PersonId, COUNT(fe.Id) AS Photos
    FROM FaceProfiles fp
    JOIN FaceEmbeddings fe ON fe.ProfileId = fp.Id
    GROUP BY fp.PersonId),
wl AS (
    SELECT we.PersonId AS PersonId,
           MAX(CASE WHEN w.Name = 'Blacklist' THEN 2 WHEN w.Name = 'VIP' THEN 1 ELSE 0 END) AS Mark
    FROM WatchlistEntries we
    JOIN Watchlists w ON w.Id = we.WatchlistId
    GROUP BY we.PersonId),
base AS (
    SELECT p.Id AS Id, p.RegistrationNo AS RegistrationNo, p.Name AS Name, p.PersonType AS PersonType,
           p.Status AS Status, p.ValidFrom AS ValidFrom, p.ValidTo AS ValidTo, p.CreatedUtc AS CreatedUtc,
           COALESCE(ph.Photos, 0) AS Photos,
           CASE COALESCE(wl.Mark, 0) WHEN 2 THEN 'Blacklist' WHEN 1 THEN 'VIP' ELSE 'Normal' END AS Category,
           CASE WHEN {expired} THEN 1 ELSE 0 END AS Expired,
           CASE WHEN LOWER(TRIM(p.Status)) = 'active' THEN 1 ELSE 0 END AS StoredActive
    FROM Persons p
    LEFT JOIN ph ON ph.PersonId = p.Id
    LEFT JOIN wl ON wl.PersonId = p.Id
    WHERE 1 = 1{searchClause}{scopeClause})";
    }

    private static string Filters(PersonPageRequest request, List<(string Name, object Value)> values)
    {
        var parts = new List<string>();

        if (!string.IsNullOrWhiteSpace(request.PersonType))
        {
            values.Add(("type", request.PersonType.Trim()));
            parts.Add("LOWER(PersonType) = LOWER(@type)");
        }

        if (!string.IsNullOrWhiteSpace(request.Category))
        {
            values.Add(("category", request.Category.Trim()));
            parts.Add("Category = @category");
        }

        switch (PersonPageStatus.Normalize(request.Status))
        {
            case PersonPageStatus.Active:
                parts.Add("Expired = 0 AND StoredActive = 1");
                break;
            case PersonPageStatus.Inactive:
                parts.Add("Expired = 0 AND StoredActive = 0");
                break;
            case PersonPageStatus.Expired:
                parts.Add("Expired = 1");
                break;
        }

        if (request.NeedsPhotos)
            parts.Add("Photos = 0");

        return parts.Count == 0 ? string.Empty : " WHERE " + string.Join(" AND ", parts);
    }

    private static string OrderBy(string? sort, bool descending, bool postgres)
    {
        string direction = descending ? "DESC" : "ASC";
        string name = postgres ? "LOWER(Name)" : "Name COLLATE NOCASE";
        string type = postgres ? "LOWER(PersonType)" : "PersonType COLLATE NOCASE";
        string from = postgres ? "ValidFrom" : "julianday(ValidFrom)";
        string to = postgres ? "ValidTo" : "julianday(ValidTo)";

        return PersonPageSort.Normalize(sort) switch
        {
            PersonPageSort.Type => $"{type} {direction}, {name} ASC, Id ASC",
            PersonPageSort.Photos => $"Photos {direction}, {name} ASC, Id ASC",
            PersonPageSort.Newest => $"{from} {direction}, {name} ASC, Id ASC",
            PersonPageSort.Expiry => $"{to} {direction}, {name} ASC, Id ASC",
            _ => $"{name} {direction}, Id {direction}"
        };
    }

    private static DateTime Utc(DateTime value) =>
        value.Kind == DateTimeKind.Utc ? value : value.ToUniversalTime();
}
