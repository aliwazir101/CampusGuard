using System.Security.Cryptography;
using System.Text;
using CampusGuard.Core.Domain.Common;
using CampusGuard.Core.Domain.Entities;

namespace CampusGuard.Core.Application.Hardware;

public static class AccessCorrelationState
{
    public const string NotRequired = "NotRequired";
    public const string AwaitingFace = "AwaitingFace";
    public const string Granted = "Granted";
    public const string Denied = "Denied";
    public const string Expired = "Expired";
    public const string Cancelled = "Cancelled";

    public static bool IsTerminal(string? state) =>
        string.Equals(state, NotRequired, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(state, Granted, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(state, Denied, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(state, Expired, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(state, Cancelled, StringComparison.OrdinalIgnoreCase);
}

public static class DoorCommandState
{
    public const string NotRequested = "NotRequested";
    public const string Claimed = "Claimed";
    public const string Succeeded = "Succeeded";
    public const string Failed = "Failed";
    public const string Skipped = "Skipped";
}

/// <summary>
/// Pure correlation rules shared by credential ingestion, the event handler
/// and tests. A reader requires face verification only when an enabled camera
/// is explicitly mapped to that access point for AccessVerification/FaceAccess.
/// No camera-name or timing-only fallback is allowed.
/// </summary>
public static class AccessCorrelationPolicy
{
    public const int CredentialReplayWindowSeconds = 3;

    public static bool RequiresFace(IEnumerable<CameraDevice> devices, string accessPointId) =>
        GetWatcherNames(devices, accessPointId).Count > 0;

    public static HashSet<string> GetWatcherNames(
        IEnumerable<CameraDevice> devices, string accessPointId)
    {
        if (devices is null || string.IsNullOrWhiteSpace(accessPointId))
            return new(StringComparer.OrdinalIgnoreCase);

        return devices
            .Where(c => c.Enabled &&
                        string.Equals(c.AssociatedAccessPointId, accessPointId,
                            StringComparison.OrdinalIgnoreCase) &&
                        (string.Equals(c.OperationalPurpose,
                             CameraOperationalPurpose.AccessVerification,
                             StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(c.OperationalPurpose,
                             CameraOperationalPurpose.FaceAccess,
                             StringComparison.OrdinalIgnoreCase)))
            .Select(c => c.Name)
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    public static string CredentialReference(string credentialId)
    {
        if (string.IsNullOrWhiteSpace(credentialId)) return "";
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(credentialId.Trim()));
        return Convert.ToHexString(hash.AsSpan(0, 8));
    }


    public static string FormalEventReference(string accessPointId, int? personId)
    {
        string raw = $"FORMAL|{accessPointId.Trim().ToUpperInvariant()}|{personId?.ToString() ?? "UNKNOWN"}";
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(raw));
        return Convert.ToHexString(hash.AsSpan(0, 8));
    }

    public static string FormalEventReplayKey(
        string accessPointId, int? personId, string direction,
        bool isSimulated, DateTime timestampUtc)
    {
        long bucket = timestampUtc.ToUniversalTime().Ticks /
            TimeSpan.FromSeconds(CredentialReplayWindowSeconds).Ticks;
        string raw = string.Join("|",
            "FORMAL",
            accessPointId.Trim().ToUpperInvariant(),
            personId?.ToString() ?? "UNKNOWN",
            direction.Trim().ToUpperInvariant(),
            isSimulated ? "TEST" : "REAL",
            bucket.ToString());
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw)));
    }

    public static string ReplayKey(
        string credentialId,
        string readerId,
        string direction,
        bool isSimulated,
        DateTime timestampUtc,
        string? sourceEventId = null)
    {
        string source = string.IsNullOrWhiteSpace(sourceEventId)
            ? (timestampUtc.ToUniversalTime().Ticks /
               TimeSpan.FromSeconds(CredentialReplayWindowSeconds).Ticks).ToString()
            : sourceEventId.Trim();

        string raw = string.Join("|",
            readerId.Trim().ToUpperInvariant(),
            credentialId.Trim().ToUpperInvariant(),
            direction.Trim().ToUpperInvariant(),
            isSimulated ? "TEST" : "REAL",
            source);

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw)));
    }
}
