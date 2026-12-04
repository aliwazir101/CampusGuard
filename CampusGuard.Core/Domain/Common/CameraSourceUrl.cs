using System.Text.RegularExpressions;

namespace CampusGuard.Core.Domain.Common;

/// <summary>
/// SEC-1: camera stream URLs kept apart from their credentials.
/// <c>Cameras.Source</c> holds the URL WITHOUT userinfo
/// (<c>rtsp://host:554/path</c>); the userinfo (<c>user:password</c>, percent-encoded
/// exactly as it appears in a URL) is stored protected in <c>Cameras.SourceCredential</c>
/// and composed back only at connect or test time.
/// Plain string surgery on purpose: Uri/UriBuilder re-encode the userinfo and corrupt
/// passwords that contain @ # % characters. The authority rule is FFmpeg's URL split:
/// the authority ends at the first '/', '?' or '#' after "://", and the userinfo is
/// everything before the LAST '@' inside it, so an unescaped '@' in a password still
/// splits the way the camera connection does.
/// </summary>
public static class CameraSourceUrl
{
    private const string Mask = "***";
    private static readonly char[] AuthorityTerminators = { '/', '?', '#' };

    // Logs and free text: scheme:// up to the LAST '@' before whitespace, so a raw
    // '@', '/' or '#' inside a password is masked too. Over-masking a URL that has
    // '@' in its path is acceptable in a log line; leaking a password is not.
    private static readonly Regex UserInfoInText = new(
        @"(?i)\b([a-z][a-z0-9+.\-]*)://\S*@",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    // Query-string credentials (HTTP cameras): masked in logs and in the UI.
    private static readonly Regex QueryCredentialValue = new(
        @"(?i)([?&;](?:user|username|usr|login|password|passwd|pass|pwd|pw|secret|token|auth|key)=)([^&#\s]*)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    // Password-like query keys: such a URL is refused for new saves (credentials go in
    // the username/password fields, where they are stored protected).
    private static readonly Regex QueryPassword = new(
        @"(?i)[?&;](?:password|passwd|pass|pwd|pw|secret|token|auth|key)=[^&#\s]",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>True for scheme://authority sources (RTSP, HTTP...); false for a USB index.</summary>
    public static bool IsNetwork(string? source) =>
        !string.IsNullOrEmpty(source) && TryAuthority(source, out _, out _);

    public static bool HasUserInfo(string? source) => Split(source).UserInfo is not null;

    public static bool HasQueryCredential(string? source) =>
        !string.IsNullOrEmpty(source) && QueryPassword.IsMatch(source);

    /// <summary>
    /// Splits <c>scheme://userinfo@host/path</c> into the clean URL and the raw
    /// (still percent-encoded) userinfo. Sources without userinfo come back unchanged.
    /// </summary>
    public static (string Clean, string? UserInfo) Split(string? source)
    {
        if (string.IsNullOrEmpty(source) || !TryAuthority(source, out int start, out int end) || end <= start)
            return (source ?? "", null);

        int at = source.LastIndexOf('@', end - 1, end - start);
        if (at < 0)
            return (source, null);

        return (source[..start] + source[(at + 1)..], source[start..at]);
    }

    /// <summary>Puts the userinfo back into a clean network URL (connect/test time only).</summary>
    public static string Compose(string cleanSource, string? userInfo)
    {
        if (string.IsNullOrEmpty(userInfo) || !TryAuthority(cleanSource, out int start, out _))
            return cleanSource;

        if (HasUserInfo(cleanSource))
            throw new ArgumentException("The source already carries credentials.", nameof(cleanSource));

        return cleanSource[..start] + userInfo + "@" + cleanSource[start..];
    }

    /// <summary>The form shown in the UI and carried by DTOs: no userinfo, query credentials masked.</summary>
    public static string Display(string? source) =>
        MaskQueryCredentials(Split(source).Clean);

    /// <summary>Masks every URL userinfo and query credential in free text (logs, exception messages).</summary>
    public static string Redact(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return text ?? "";

        string masked = UserInfoInText.Replace(text, "$1://" + Mask + "@");
        return MaskQueryCredentials(masked);
    }

    /// <summary>host[:port] of a network source, "USB device N" for a device index.</summary>
    public static string Endpoint(string? source)
    {
        string clean = Split(source).Clean.Trim();
        if (clean.Length == 0)
            return "none";

        if (!TryAuthority(clean, out int start, out int end))
            return int.TryParse(clean, out int index) ? $"USB device {index}" : "unknown";

        return end > start ? clean[start..end] : "unknown";
    }

    /// <summary>Percent-encoded userinfo, the same encoding the camera wizard has always used.</summary>
    public static string BuildUserInfo(string username, string? password)
    {
        string user = Uri.EscapeDataString(username.Trim());
        return string.IsNullOrEmpty(password) ? user : user + ":" + Uri.EscapeDataString(password);
    }

    /// <summary>The decoded username of a userinfo value (shown in the edit wizard; never the password).</summary>
    public static string UserName(string? userInfo)
    {
        if (string.IsNullOrEmpty(userInfo))
            return "";

        int colon = userInfo.IndexOf(':');
        string encoded = colon >= 0 ? userInfo[..colon] : userInfo;
        try { return Uri.UnescapeDataString(encoded); }
        catch (UriFormatException) { return encoded; }
    }

    /// <summary>The still-encoded password part of a userinfo value ("" when there is none).</summary>
    public static string EncodedPassword(string? userInfo)
    {
        if (string.IsNullOrEmpty(userInfo))
            return "";

        int colon = userInfo.IndexOf(':');
        return colon >= 0 ? userInfo[(colon + 1)..] : "";
    }

    private static string MaskQueryCredentials(string text) =>
        QueryCredentialValue.Replace(text, m => m.Groups[2].Length == 0 ? m.Value : m.Groups[1].Value + Mask);

    private static bool TryAuthority(string source, out int start, out int end)
    {
        start = end = 0;
        int schemeEnd = source.IndexOf("://", StringComparison.Ordinal);
        if (schemeEnd <= 0)
            return false;

        for (int i = 0; i < schemeEnd; i++)
        {
            char c = source[i];
            bool ok = char.IsAsciiLetter(c) || (i > 0 && (char.IsAsciiDigit(c) || c is '+' or '-' or '.'));
            if (!ok)
                return false;
        }

        start = schemeEnd + 3;
        end = source.IndexOfAny(AuthorityTerminators, start);
        if (end < 0)
            end = source.Length;
        return true;
    }
}
