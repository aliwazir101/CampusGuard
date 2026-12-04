using CampusGuard.Core.Domain.Entities;

namespace CampusGuard.Core.Domain.Common;

/// <summary>
/// SEC-1: protects camera userinfo at rest. The production implementation is
/// ASP.NET Core Data Protection over the key ring shared by the Web and the Worker
/// (DataProtection:KeyRingPath, DPAPI LocalMachine on Windows).
/// </summary>
public interface ICameraCredentialProtector
{
    /// <summary>Returns <see cref="CameraCredentialFormat.Prefix"/> + ciphertext.</summary>
    string Protect(string userInfo);

    /// <summary>
    /// False when the value is not a protected credential or cannot be read with this
    /// key ring (wrong machine, lost or revoked key). Callers fail closed on false.
    /// </summary>
    bool TryUnprotect(string? stored, out string userInfo);
}

public static class CameraCredentialFormat
{
    /// <summary>Version tag on every stored credential. A new scheme gets a new prefix.</summary>
    public const string Prefix = "enc:v1:";

    public static bool IsProtected(string? value) =>
        !string.IsNullOrEmpty(value) && value.StartsWith(Prefix, StringComparison.Ordinal);

    /// <summary>
    /// The write guard every IFaceDatabase implementation runs in SaveCamera: no
    /// userinfo in Source, and SourceCredential is empty or protected. The messages
    /// never echo the values.
    /// </summary>
    public static void EnsureStorable(CameraDevice camera)
    {
        ArgumentNullException.ThrowIfNull(camera);

        if (CameraSourceUrl.HasUserInfo(camera.Source))
            throw new ArgumentException(
                "Camera source must not carry credentials; they are stored protected in SourceCredential.");

        if (!string.IsNullOrEmpty(camera.SourceCredential) && !IsProtected(camera.SourceCredential))
            throw new ArgumentException("Camera SourceCredential must be a protected value.");
    }
}

/// <summary>A stored camera credential exists but cannot be read with this key ring.</summary>
public sealed class CameraCredentialUnavailableException : Exception
{
    public CameraCredentialUnavailableException()
        : base("The stored camera credential cannot be read with this key ring. Re-enter the camera password.")
    {
    }
}
