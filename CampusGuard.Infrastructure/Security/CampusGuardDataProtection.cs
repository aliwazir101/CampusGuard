using System.Security.Cryptography;
using CampusGuard.Core.Domain.Common;
using CampusGuard.Infrastructure.Common;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace CampusGuard.Infrastructure.Security;

/// <summary>
/// SEC-1 (D1-D3): one Data Protection key ring shared by the Web and the Worker.
/// The Web's cookies and antiforgery tokens use it too. Keys are persisted in
/// DataProtection:KeyRingPath and, on Windows, encrypted with DPAPI LocalMachine;
/// the folder ACL (deploy\New-KeyRing.ps1) limits who can read them.
/// Production refuses to start without an existing key-ring folder, so the apps
/// never create one with inherited permissions.
/// </summary>
public static class CampusGuardDataProtection
{
    public const string ApplicationName = "CampusGuard";
    public const string KeyRingPathSetting = "DataProtection:KeyRingPath";

    public static string ResolveKeyRingPath(IConfiguration configuration, bool isProduction)
    {
        string? configured = configuration[KeyRingPathSetting];
        if (!string.IsNullOrWhiteSpace(configured))
        {
            string path = PortablePath.Resolve(configured);
            if (!Path.IsPathRooted(path))
                path = Path.Combine(AppContext.BaseDirectory, path);

            if (isProduction && !Directory.Exists(path))
                throw new InvalidOperationException(
                    $"The Data Protection key-ring folder does not exist: {path}. " +
                    "Create it with deploy\\New-KeyRing.ps1 (restricted ACL) before starting. See docs/DEPLOYMENT.md.");

            return Path.GetFullPath(path);
        }

        if (isProduction)
            throw new InvalidOperationException(
                "DataProtection:KeyRingPath must be set in Production (the default environment when " +
                "DOTNET_ENVIRONMENT / ASPNETCORE_ENVIRONMENT is not set). It names the key ring shared by " +
                "the Web and the Worker. For a development run pass --DataProtection:KeyRingPath=<folder> " +
                "or set the environment to Development. See docs/DEPLOYMENT.md.");

        // Development: a Keys folder beside the data folder (<root>\Data\facerec.db -> <root>\Keys),
        // so the scratch and dev data sets each carry their own ring.
        string database = PortablePath.Resolve(configuration["RecognitionSettings:DatabasePath"] ?? "Data/facerec.db");
        if (!Path.IsPathRooted(database))
            database = Path.Combine(AppContext.BaseDirectory, database);

        string? dataDirectory = Path.GetDirectoryName(Path.GetFullPath(database));
        string root = (dataDirectory is null ? null : Directory.GetParent(dataDirectory)?.FullName)
                      ?? AppContext.BaseDirectory;
        return Path.Combine(root, "Keys");
    }

    public static IServiceCollection AddCampusGuardDataProtection(
        this IServiceCollection services,
        IConfiguration configuration,
        bool isProduction)
    {
        string keyRing = ResolveKeyRingPath(configuration, isProduction);
        Directory.CreateDirectory(keyRing);

        var builder = services.AddDataProtection()
            .SetApplicationName(ApplicationName)
            .PersistKeysToFileSystem(new DirectoryInfo(keyRing));

        if (OperatingSystem.IsWindows())
            builder.ProtectKeysWithDpapi(protectToLocalMachine: true);

        services.AddSingleton<ICameraCredentialProtector, DataProtectionCameraCredentialProtector>();
        return services;
    }
}

/// <summary>Camera userinfo protected with the shared key ring ("enc:v1:" + payload).</summary>
public sealed class DataProtectionCameraCredentialProtector : ICameraCredentialProtector
{
    public const string Purpose = "CampusGuard.CameraCredentials.v1";

    private readonly IDataProtector _protector;

    public DataProtectionCameraCredentialProtector(IDataProtectionProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        _protector = provider.CreateProtector(Purpose);
    }

    public string Protect(string userInfo)
    {
        ArgumentException.ThrowIfNullOrEmpty(userInfo);
        return CameraCredentialFormat.Prefix + _protector.Protect(userInfo);
    }

    public bool TryUnprotect(string? stored, out string userInfo)
    {
        userInfo = "";
        if (!CameraCredentialFormat.IsProtected(stored))
            return false;

        try
        {
            userInfo = _protector.Unprotect(stored![CameraCredentialFormat.Prefix.Length..]);
            return true;
        }
        catch (CryptographicException)
        {
            return false;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
