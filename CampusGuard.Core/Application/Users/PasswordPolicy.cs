using System.Security.Cryptography;
using System.Text;

namespace CampusGuard.Core.Application.Users;

/// <summary>
/// SEC-1 D17: dashboard passwords are 12 to 128 characters, with no
/// composition rules, and may be neither the username nor the default
/// password every account started with before SEC-1. The sign-in endpoint
/// applies the same rule to the password just entered and sets
/// MustChangePassword when it fails, so old weak passwords are replaced at
/// the next sign-in.
/// </summary>
public static class PasswordPolicy
{
    public const int MinLength = 12;
    public const int MaxLength = 128;

    /// <summary>Shown next to every new-password field.</summary>
    public const string Requirement =
        "12 to 128 characters; not your username and not the old default password.";

    // SHA-256 of the pre-SEC-1 default password. Only the hash is kept, so
    // the literal never appears in the source again.
    private const string LegacyDefaultSha256 =
        "9a4aabf0e5cf71cae2cea646613ce7e2a5919fa758e56819704be25a3a2c1f0b";

    // No look-alike characters (0/O, 1/l/I), so a temporary password can be
    // read out or typed without mistakes.
    private const string TemporaryAlphabet =
        "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789";

    /// <summary>Why <paramref name="password"/> is refused for <paramref name="username"/>, or null when it is acceptable.</summary>
    public static string? Validate(string? password, string? username)
    {
        if (string.IsNullOrEmpty(password) || password.Length < MinLength)
            return $"The password must be at least {MinLength} characters.";

        if (password.Length > MaxLength)
            return $"The password must be at most {MaxLength} characters.";

        if (!string.IsNullOrWhiteSpace(username) &&
            string.Equals(password.Trim(), username.Trim(), StringComparison.OrdinalIgnoreCase))
            return "The password must not be the username.";

        if (IsLegacyDefault(password))
            return "The password must not be the old default password.";

        return null;
    }

    /// <summary>True when the password fails the policy (checked at every successful sign-in).</summary>
    public static bool RequiresChange(string? password, string? username) =>
        Validate(password, username) != null;

    /// <summary>True when <paramref name="password"/> is the pre-SEC-1 default.</summary>
    public static bool IsLegacyDefault(string? password)
    {
        if (password == null)
            return false;

        return CryptographicOperations.FixedTimeEquals(
            SHA256.HashData(Encoding.UTF8.GetBytes(password)),
            Convert.FromHexString(LegacyDefaultSha256));
    }

    /// <summary>A random password that meets the policy (initial admin, new users).</summary>
    public static string GenerateTemporary(int length = 16) =>
        RandomNumberGenerator.GetString(TemporaryAlphabet, Math.Clamp(length, MinLength, MaxLength));
}
