using System.Security.Cryptography;
using CampusGuard.Infrastructure.Common;
using CampusGuard.Infrastructure.Security;
using Microsoft.AspNetCore.DataProtection;

namespace CampusGuard.Web.Services;

/// <summary>
/// The EventHub shared key, resolved once per process (OPS-2 D2):
/// <list type="number">
/// <item><c>EventHub:SharedKey</c> when set: development, scratch and console runs,
/// where Start-CampusGuard.ps1 puts the DPAPI hub key into the child environment.</item>
/// <item>Otherwise <c>EventHub:SharedKeyFile</c>: the key-ring-protected file the Windows
/// service uses. The Web creates it on first start; the Worker reads the same file.</item>
/// <item>Neither: no key; the hub stays closed and dashboards fall back to polling.</item>
/// </list>
/// The source and the file path are logged, never the key.
/// </summary>
public sealed class EventHubKeyProvider
{
    public const string KeySetting = "EventHub:SharedKey";
    public const string KeyFileSetting = "EventHub:SharedKeyFile";

    private readonly Lazy<string?> _key;

    public EventHubKeyProvider(
        IConfiguration configuration,
        IDataProtectionProvider dataProtection,
        ILogger<EventHubKeyProvider> logger)
    {
        _key = new Lazy<string?>(() => Resolve(configuration, dataProtection, logger),
            LazyThreadSafetyMode.ExecutionAndPublication);
    }

    /// <summary>The shared key, or null when none is configured or the file is unreadable.</summary>
    public string? Key => _key.Value;

    private static string? Resolve(IConfiguration configuration, IDataProtectionProvider dataProtection, ILogger logger)
    {
        string? direct = configuration[KeySetting];
        if (!string.IsNullOrWhiteSpace(direct))
        {
            logger.LogInformation("EventHub key: from configuration ({Setting}).", KeySetting);
            return direct;
        }

        string? configuredFile = configuration[KeyFileSetting];
        if (string.IsNullOrWhiteSpace(configuredFile))
            return null;

        string path = PortablePath.Resolve(configuredFile);
        if (!Path.IsPathRooted(path))
        {
            logger.LogError("{Setting} must be an absolute path; the live event hub stays CLOSED.", KeyFileSetting);
            return null;
        }

        try
        {
            var file = new ProtectedSecretFile(dataProtection, ProtectedSecretFile.EventHubKeyPurpose);
            (string secret, bool created) = file.ReadOrCreate(path);
            if (created)
                logger.LogInformation(
                    "EventHub key file created: {Path} (protected with the key ring; the Worker reads the same file).", path);
            else
                logger.LogInformation("EventHub key: read from {Path}.", path);
            return secret;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException
                                       or InvalidDataException or FormatException)
        {
            logger.LogError(
                "EventHub key file {Path} could not be read or created ({ErrorType}); the live event hub stays CLOSED " +
                "and dashboards fall back to polling.", path, ex.GetType().Name);
            return null;
        }
    }
}
