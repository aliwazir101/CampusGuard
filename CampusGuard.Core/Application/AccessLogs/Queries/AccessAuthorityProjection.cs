using CampusGuard.Core.Domain.Common;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;

namespace CampusGuard.Core.Application.AccessLogs.Queries;

/// <summary>
/// Read-only presentation of the existing durable receipt. False means no
/// revocation recorded, NOT permission to open a door. No age/enrollment inference.
/// Cache only within one query; never retain this across dashboard refreshes.
/// </summary>
public sealed class AccessAuthorityProjection(IFaceDatabase database)
{
    public const string RevokedLabel = "Historical observation — access authority revoked";
    private readonly Dictionary<int, bool> _revoked = new();

    /// <summary>Preload only the observation rows this query will project/count.
    /// Query-local and all-or-throw; absent receipts retain P9 legacy semantics.</summary>
    public void Load(IEnumerable<AccessLog> logs)
    {
        var ids = logs.Where(l => string.Equals(l.EventClassification, EventClassification.Observation, StringComparison.OrdinalIgnoreCase))
            .Select(l => l.Id).Distinct().Where(id => !_revoked.ContainsKey(id)).ToArray();
        if (ids.Length == 0) return;
        var receipts = database.GetRecognitionObservationRevocations(ids);
        foreach (int id in ids) _revoked[id] = receipts.TryGetValue(id, out bool revoked) && revoked;
    }

    public bool IsRevoked(AccessLog log) => IsRevoked(log.Id, log.EventClassification);

    public bool IsRevoked(int id, string classification)
    {
        if (!string.Equals(classification, EventClassification.Observation, StringComparison.OrdinalIgnoreCase)) return false;
        if (!_revoked.TryGetValue(id, out bool value))
            _revoked[id] = value = database.IsRecognitionObservationHistorical(id);
        return value;
    }

    // Live payloads from older producers may omit metadata. Resolve from the
    // durable receipt before displaying them; storage failure must not imply Grant.
    public AccessLogDto Apply(AccessLogDto row) => row with
    {
        AccessAuthorityRevoked = IsRevoked(row.Id, row.EventClassification)
    };

    public static string Status(bool revoked, string classification) => revoked ? RevokedLabel :
        string.Equals(classification, EventClassification.Access, StringComparison.OrdinalIgnoreCase)
            ? "Formal access transaction"
            : "Camera observation — not a formal access transaction";
}
