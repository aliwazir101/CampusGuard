using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.DataProtection;

namespace CampusGuard.Infrastructure.Security;

/// <summary>
/// OPS-2 (D2): a secret kept in a file, protected with the shared SEC-1 Data Protection
/// key ring ("enc:v1:" + payload). Services cannot use the operator's DPAPI CurrentUser
/// hub-key file, so the Web creates this file on its first start and the Worker reads it.
/// The folder ACL (deploy\Install-Services.ps1) limits who can read the file; the key
/// ring limits who can decrypt it. A file is never overwritten, and a secret value is
/// never logged or put into an exception message.
/// </summary>
public sealed class ProtectedSecretFile
{
    public const string Prefix = "enc:v1:";

    /// <summary>Purpose of the EventHub shared key (Web hub and Worker publisher).</summary>
    public const string EventHubKeyPurpose = "CampusGuard.EventHub.SharedKey.v1";

    /// <summary>OPS-2c: purpose of the SMTP password (AlertSettings:Email:PasswordFile).</summary>
    public const string SmtpPasswordPurpose = "CampusGuard.Alerts.SmtpPassword.v1";

    /// <summary>32 random bytes in base64url: the same floor as deploy\New-HubKey.ps1.</summary>
    public const int MinimumSecretLength = 43;

    private readonly IDataProtector _protector;

    public ProtectedSecretFile(IDataProtectionProvider provider, string purpose)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentException.ThrowIfNullOrWhiteSpace(purpose);
        _protector = provider.CreateProtector(purpose);
    }

    /// <summary>
    /// Reads and decrypts the secret. Throws <see cref="FileNotFoundException"/> when the
    /// file is missing, <see cref="InvalidDataException"/> when it is not a protected secret
    /// file, and <see cref="CryptographicException"/> when the key ring cannot decrypt it.
    /// </summary>
    public string Read(string path) => Read(path, MinimumSecretLength);

    /// <summary>
    /// As <see cref="Read(string)"/>, with the caller's minimum length (an SMTP password
    /// is chosen by the mail provider, so it only has to be non-empty).
    /// </summary>
    public string Read(string path, int minimumLength)
    {
        string text = File.ReadAllText(path, Encoding.ASCII).Trim();
        if (!text.StartsWith(Prefix, StringComparison.Ordinal))
            throw new InvalidDataException($"{path} is not a protected secret file (expected the '{Prefix}' prefix).");

        string secret = _protector.Unprotect(text[Prefix.Length..]);
        if (secret.Length < Math.Max(1, minimumLength))
            throw new InvalidDataException($"The secret in {path} is shorter than {Math.Max(1, minimumLength)} characters.");
        return secret;
    }

    /// <summary>
    /// OPS-2c: writes a given secret (the SMTP password tool). Without
    /// <paramref name="replace"/> an existing file is refused with
    /// <see cref="IOException"/>; with it the file is replaced in one move. The value
    /// goes through a temporary file in the same folder, never into a message.
    /// </summary>
    public void Write(string path, string secret, bool replace)
    {
        ArgumentException.ThrowIfNullOrEmpty(secret);
        string fullPath = Path.GetFullPath(path);
        string directory = Path.GetDirectoryName(fullPath)
            ?? throw new InvalidDataException($"{fullPath} has no parent folder.");
        Directory.CreateDirectory(directory);

        string temporary = Path.Combine(directory, $".{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(temporary, Prefix + _protector.Protect(secret), Encoding.ASCII);
            File.Move(temporary, fullPath, overwrite: replace);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    /// <summary>
    /// Reads the secret, or creates the file with a new random secret when it does not
    /// exist. Creation writes a temporary file in the same folder and moves it into place
    /// without overwriting, so two starts can never replace each other's secret.
    /// </summary>
    public (string Secret, bool Created) ReadOrCreate(string path)
    {
        string fullPath = Path.GetFullPath(path);
        if (File.Exists(fullPath))
            return (Read(fullPath), false);

        string directory = Path.GetDirectoryName(fullPath)
            ?? throw new InvalidDataException($"{fullPath} has no parent folder.");
        Directory.CreateDirectory(directory);

        string secret = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        string temporary = Path.Combine(directory, $".{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(temporary, Prefix + _protector.Protect(secret), Encoding.ASCII);
            try
            {
                File.Move(temporary, fullPath, overwrite: false);
                return (secret, true);
            }
            catch (IOException) when (File.Exists(fullPath))
            {
                // Another process created it first: that file is the secret.
                return (Read(fullPath), false);
            }
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }
}
