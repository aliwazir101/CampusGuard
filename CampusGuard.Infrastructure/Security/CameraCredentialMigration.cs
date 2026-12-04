using CampusGuard.Core.Application.Audit;
using CampusGuard.Core.Domain.Common;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;
using Microsoft.Extensions.Logging;

namespace CampusGuard.Infrastructure.Security;

public sealed record CameraCredentialMigrationResult(
    int Cameras,
    int Protected,
    int Migrated,
    int Failed,
    int QueryCredentials,
    bool? Scrubbed);

/// <summary>
/// SEC-1: moves plain-text userinfo out of Cameras.Source into the protected
/// SourceCredential column. Runs at every start of both apps and is idempotent:
/// a protected row is left alone. Every new value is read back before it is
/// written (a credential is never dropped for one that cannot be read). After a
/// migration the database scrubs freed pages and its WAL, and one audit row
/// records the counts. Logs carry counts and camera ids only.
/// </summary>
public static class CameraCredentialMigration
{
    public static CameraCredentialMigrationResult Run(
        IFaceDatabase database,
        ICameraCredentialProtector protector,
        ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(database);
        ArgumentNullException.ThrowIfNull(protector);
        ArgumentNullException.ThrowIfNull(logger);

        var cameras = database.GetCameras().ToList();
        int alreadyProtected = 0, migrated = 0, failed = 0, queryCredentials = 0;
        // Counted up front: an in-memory store updates these objects in place.
        int plainBefore = cameras.Count(c => CameraSourceUrl.HasUserInfo(c.Source));

        foreach (var camera in cameras)
        {
            if (CameraSourceUrl.HasQueryCredential(camera.Source))
            {
                queryCredentials++;
                logger.LogWarning(
                    "Camera {CameraId} carries credentials in its URL query string, which cannot be moved to protected storage. Re-enter it on /cameras with the username and password fields.",
                    camera.Id);
            }

            var (clean, userInfo) = CameraSourceUrl.Split(camera.Source);
            if (userInfo is null)
            {
                if (CameraCredentialFormat.IsProtected(camera.SourceCredential))
                    alreadyProtected++;
                continue;
            }

            try
            {
                string blob = camera.SourceCredential;
                if (!CameraCredentialFormat.IsProtected(blob))
                {
                    blob = protector.Protect(userInfo);
                    if (!protector.TryUnprotect(blob, out string check) ||
                        !string.Equals(check, userInfo, StringComparison.Ordinal))
                    {
                        failed++;
                        logger.LogError("Camera {CameraId}: the protected credential did not read back; the row was left unchanged.", camera.Id);
                        continue;
                    }
                }

                database.SaveCamera(CopyWith(camera, clean, blob));
                migrated++;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                failed++;
                logger.LogError("Camera {CameraId}: credential migration failed ({ErrorType}); the row was left unchanged.",
                    camera.Id, ex.GetType().Name);
            }
        }

        bool? scrubbed = null;
        if (migrated > 0)
        {
            scrubbed = database.ScrubFreedPages();
            database.SaveAuditEntry(new AuditEntry
            {
                Username = "system",
                Action = AuditActions.CameraCredentialsMigrated,
                Target = "Cameras",
                Details = $"migrated={migrated}; failed={failed}; scrub={(scrubbed == true ? "done" : "pending")}"
            });
        }

        int plainLeft = plainBefore - migrated;
        var level = failed > 0 || plainLeft > 0 ? LogLevel.Error : LogLevel.Information;
        logger.Log(level,
            "Camera credential check: {Cameras} camera(s), {Protected} already protected, {Migrated} migrated now, " +
            "{PlainText} still plain text, {Failed} failed, {QueryCredentials} with query-string credentials; free-page scrub {Scrub}.",
            cameras.Count, alreadyProtected, migrated, plainLeft, failed, queryCredentials,
            scrubbed switch { true => "done", false => "PENDING", null => "not needed" });

        return new CameraCredentialMigrationResult(cameras.Count, alreadyProtected, migrated, failed, queryCredentials, scrubbed);
    }

    private static CameraDevice CopyWith(CameraDevice c, string source, string credential) => new()
    {
        Id = c.Id,
        Name = c.Name,
        Source = source,
        SourceCredential = credential,
        Enabled = c.Enabled,
        ShowPreview = c.ShowPreview,
        Direction = c.Direction,
        Purpose = c.Purpose,
        OperationalPurpose = c.OperationalPurpose,
        IsEntryExitSource = c.IsEntryExitSource,
        AssociatedAccessPointId = c.AssociatedAccessPointId,
        DoorControllerId = c.DoorControllerId,
        RestrictedAreaId = c.RestrictedAreaId
    };
}
