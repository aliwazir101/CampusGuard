using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using CampusGuard.Core.Domain.Entities;

namespace CampusGuard.Core.Application.Audit;

/// <summary>
/// Action names added by SEC-1. Older actions keep their string literals at
/// their call sites; the names are part of the stored audit trail and must
/// never be renamed.
/// </summary>
public static class AuditActions
{
    public const string AlertRuleUpdated = "AlertRuleUpdated";
    public const string AlertRuleEnabled = "AlertRuleEnabled";
    public const string AlertRuleDisabled = "AlertRuleDisabled";
    public const string AlertRulesSeeded = "AlertRulesSeeded";
    public const string AlertAcknowledged = "AlertAcknowledged";
    public const string UserRoleChanged = "UserRoleChanged";
    public const string UserActivated = "UserActivated";
    public const string UserDeactivated = "UserDeactivated";
    public const string PasswordChangeFailed = "PasswordChangeFailed";
    public const string Logout = "Logout";
    public const string DefaultAdminSeeded = "DefaultAdminSeeded";
    public const string EvidenceHoldRefreshed = "EvidenceHoldRefreshed";
    public const string IncidentLinked = "IncidentLinked";
    public const string CameraCredentialsMigrated = "CameraCredentialsMigrated";
    public const string AccessDenied = "AccessDenied";
    public const string SessionRevoked = "SessionRevoked";
    public const string PasswordChangeRequired = "PasswordChangeRequired";
    public const string PasswordChanged = "PasswordChanged";
    public const string InitialAdminPasswordFileRemoved = "InitialAdminPasswordFileRemoved";
    public const string RetentionSettingsChanged = "RetentionSettingsChanged";
    public const string RetentionSweep = "RetentionSweep";
    public const string RetentionDryRun = "RetentionDryRun";
    public const string RetentionSweepSkipped = "RetentionSweepSkipped";
    // OPS-2b2: deploy\Reset-AdminPassword.ps1 (Web --reset-admin).
    public const string AdminPasswordReset = "AdminPasswordReset";
    // REC-1 R2: a face from a camera event becomes (or stops being) a template.
    public const string CameraTemplateAdded = "CameraTemplateAdded";
    public const string CameraTemplateReplaced = "CameraTemplateReplaced";
    public const string CameraTemplateRejected = "CameraTemplateRejected";
    public const string CameraTemplateRemoved = "CameraTemplateRemoved";
}

/// <summary>
/// Shared rules for what an audit row may contain. Every IFaceDatabase
/// implementation bounds rows through <see cref="Bounded"/>, so SQLite,
/// PostgreSQL and Mock store identical values. Nothing here ever receives
/// a password, a credential URL or a hub key: callers pass descriptions of
/// a change, never the secret itself.
/// </summary>
public static class AuditText
{
    public const int MaxUsername = 100;
    public const int MaxAction = 50;
    public const int MaxTarget = 255;
    public const int MaxDetails = 1000;

    public static string Clip(string? value, int max)
    {
        string text = value ?? "";
        if (text.Length <= max) return text;
        return max <= 3 ? text[..max] : text[..(max - 3)] + "...";
    }

    /// <summary>Clips every column to the narrowest implementation's limit.</summary>
    public static AuditEntry Bounded(AuditEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        entry.Username = Clip(entry.Username, MaxUsername);
        entry.Action = Clip(entry.Action, MaxAction);
        entry.Target = Clip(entry.Target, MaxTarget);
        entry.Details = Clip(entry.Details, MaxDetails);
        return entry;
    }

    /// <summary>
    /// "field: before -> after" for every field that changed, joined with
    /// "; ". Returns "no field changes" when nothing differs.
    /// </summary>
    public static string Changes(params (string Field, object? Before, object? After)[] fields)
    {
        var parts = fields
            .Where(f => !string.Equals(Format(f.Before), Format(f.After), StringComparison.Ordinal))
            .Select(f => $"{f.Field}: {Format(f.Before)} -> {Format(f.After)}")
            .ToList();
        return parts.Count == 0 ? "no field changes" : string.Join("; ", parts);
    }

    /// <summary>
    /// Keeps at most the last <paramref name="keep"/> characters and never
    /// more than half of the value: a short bearer code is never stored whole.
    /// </summary>
    public static string MaskTail(string? value, int keep = 4)
    {
        string text = (value ?? "").Trim();
        int show = Math.Min(keep, text.Length / 2);
        return show <= 0 ? "***" : "***" + text[^show..];
    }

    /// <summary>
    /// QR credentials are bearer values: only their tail is recorded. Card
    /// and fob UIDs stay readable because administrators identify cards by them.
    /// </summary>
    public static string CredentialLabel(string? type, string? credentialId) =>
        string.Equals(type, "QrCode", StringComparison.OrdinalIgnoreCase)
            ? "QrCode " + MaskTail(credentialId)
            : (credentialId ?? "").Trim();

    /// <summary>
    /// The name recorded for a login attempt. A name that matches no account
    /// may be a password typed into the wrong box, so it is replaced by a
    /// short hash: repeated attempts still correlate, the text is never kept.
    /// </summary>
    public static string LoginName(string? typed, bool accountExists)
    {
        string text = (typed ?? "").Trim();
        if (accountExists) return Clip(text, MaxUsername);
        if (text.Length == 0) return "unknown#empty";

        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(text.ToLowerInvariant()));
        return "unknown#" + Convert.ToHexString(hash, 0, 2).ToLowerInvariant();
    }

    private static string Format(object? value) => value switch
    {
        null => "(none)",
        bool b => b ? "true" : "false",
        string s when s.Length == 0 => "(empty)",
        DateTime d => d.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? ""
    };
}
