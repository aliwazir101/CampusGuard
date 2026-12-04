using CampusGuard.Core.Domain.Common;
using CampusGuard.VisionWorker.Configuration;

namespace CampusGuard.VisionWorker.HostedServices;

/// <summary>
/// SEC-1: the URL a camera pipeline actually opens. The protected userinfo is
/// composed into the clean source here, at connect time only, and never stored
/// or logged. Fails closed: a credential that this key ring cannot read (or no
/// protector at all) throws <see cref="CameraCredentialUnavailableException"/>
/// before any connection attempt, so the camera is never hit with wrong or
/// missing credentials (Dahua locks the account after repeated 401s).
/// </summary>
public static class CameraConnectSource
{
    /// <summary>True when the row still carries plain-text userinfo in Source (pre-migration).</summary>
    public static bool IsLegacyPlainText(CameraConfig camera) =>
        string.IsNullOrEmpty(camera.SourceCredential) && CameraSourceUrl.HasUserInfo(camera.Source);

    public static string Resolve(CameraConfig camera, ICameraCredentialProtector? protector)
    {
        ArgumentNullException.ThrowIfNull(camera);

        if (string.IsNullOrEmpty(camera.SourceCredential))
            return camera.Source;

        if (protector is null || !protector.TryUnprotect(camera.SourceCredential, out string userInfo))
            throw new CameraCredentialUnavailableException();

        return CameraSourceUrl.Compose(CameraSourceUrl.Split(camera.Source).Clean, userInfo);
    }
}
