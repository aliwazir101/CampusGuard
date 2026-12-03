using CampusGuard.Core.Domain.Common;

namespace CampusGuard.Core.Application.CameraMatches;

/// <summary>Display outcome of one camera observation.</summary>
public enum CameraMatchOutcomeKind
{
    Historical,
    Watchlist,
    CoverageReview,
    NoMatch,
    Rejected,
    ManualReview,
    LivenessFailed,
    Unclassified,
    Matched,
    Verified
}

/// <summary>
/// Single rule for Camera Matches badges, colours, status filters, review counts and
/// sorting. It reads ONLY the persisted recognition outcome (authority projection,
/// watchlist membership, coverage category, match flag, stored decision, liveness result
/// and credential verification level). Similarity is a separate score and never decides
/// the outcome: an accepted match is MATCHED at any score, and a high score cannot turn an
/// unaccepted observation into MATCHED. VERIFIED additionally needs credential
/// verification (Verified/Correlated); an accepted face match alone is neither credential
/// verification nor formal access authorization.
/// </summary>
public static class CameraMatchOutcome
{
    public static CameraMatchOutcomeKind Classify(
        bool authorityRevoked,
        bool watchlist,
        string? category,
        bool isMatch,
        string? decision,
        double? livenessScore,
        bool livenessVerified,
        string? verificationLevel)
    {
        if (authorityRevoked) return CameraMatchOutcomeKind.Historical;
        if (watchlist) return CameraMatchOutcomeKind.Watchlist;
        if (IdentityReview.IsCoverageReview(category)) return CameraMatchOutcomeKind.CoverageReview;
        if (!isMatch) return CameraMatchOutcomeKind.NoMatch;
        if (Is(decision, "Reject")) return CameraMatchOutcomeKind.Rejected;
        if (Is(decision, "Review")) return CameraMatchOutcomeKind.ManualReview;
        // Score present + not verified = the passive PAD check ran and FAILED (spoof suspect).
        if (livenessScore.HasValue && !livenessVerified) return CameraMatchOutcomeKind.LivenessFailed;
        if (!Is(decision, "Grant")) return CameraMatchOutcomeKind.Unclassified;

        return Is(verificationLevel, VerificationLevel.Verified) || Is(verificationLevel, VerificationLevel.Correlated)
            ? CameraMatchOutcomeKind.Verified
            : CameraMatchOutcomeKind.Matched;
    }

    /// <summary>Badge text shown on feed cards and the detail panel.</summary>
    public static string Badge(CameraMatchOutcomeKind kind) => kind switch
    {
        CameraMatchOutcomeKind.Historical => "HISTORICAL",
        CameraMatchOutcomeKind.Watchlist => "WATCHLIST",
        CameraMatchOutcomeKind.NoMatch => "NO MATCH",
        CameraMatchOutcomeKind.Rejected => "REJECTED",
        CameraMatchOutcomeKind.Matched => "MATCHED",
        CameraMatchOutcomeKind.Verified => "VERIFIED",
        _ => "REVIEW"
    };

    /// <summary>Status-filter bucket; also the CSS status class (lower-cased).</summary>
    public static string FilterBucket(CameraMatchOutcomeKind kind) => kind switch
    {
        CameraMatchOutcomeKind.Watchlist => "Watchlist",
        CameraMatchOutcomeKind.NoMatch => "No Match",
        CameraMatchOutcomeKind.Matched => "Matched",
        CameraMatchOutcomeKind.Verified => "Verified",
        _ => "Review"
    };

    /// <summary>Counted as review and sorted with review priority (watchlist has its own count and higher priority).</summary>
    public static bool RequiresReview(CameraMatchOutcomeKind kind) =>
        kind is not (CameraMatchOutcomeKind.Watchlist or CameraMatchOutcomeKind.Matched or CameraMatchOutcomeKind.Verified);

    private static bool Is(string? value, string expected) =>
        string.Equals(value, expected, StringComparison.OrdinalIgnoreCase);
}
