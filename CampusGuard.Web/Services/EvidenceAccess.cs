using System.Security.Claims;
using CampusGuard.Core.Application.Persons;
using CampusGuard.Core.Application.Users;
using CampusGuard.Core.Domain.Persistence;
using CampusGuard.Web.Configuration;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace CampusGuard.Web.Services;

/// <summary>
/// SEC-1 3b (D15): evidence downloads (face snapshots, plate crops, clips,
/// enrollment photos) are limited to the signed-in account's control-room
/// scope, read from the database at request time. A file is served when a
/// record that owns it is in scope (<see cref="ScopeRules"/>); otherwise the
/// endpoint answers 404, exactly like a missing file.
/// </summary>
public sealed class EvidenceAccess
{
    private readonly IFaceDatabase _database;

    public EvidenceAccess(IFaceDatabase database)
    {
        _database = database;
    }

    /// <summary>The account's scope now; anything unresolved is the empty scope.</summary>
    public UserScope ScopeFor(ClaimsPrincipal? user)
    {
        var actor = AccountSession.ResolveActor(user, _database);
        if (string.IsNullOrEmpty(actor.Username) || string.IsNullOrEmpty(actor.Role))
            return UserScope.Empty;

        return ScopeRules.ForUsername(_database, actor.Username);
    }

    public bool CanReadFile(ClaimsPrincipal? user, string? fileName)
    {
        var scope = ScopeFor(user);
        return ScopeRules.AllowsEvidenceFile(scope, _database, fileName);
    }

    public bool CanReadPersonPhoto(ClaimsPrincipal? user, int personId)
    {
        var scope = ScopeFor(user);
        return ScopeRules.AllowsPersonPhoto(scope, _database, personId);
    }
}

/// <summary>Clip and enrollment-photo routes (moved from Program.cs for tests).</summary>
public static class EvidenceEndpoints
{
    public static RouteHandlerBuilder MapEvidenceClips(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapGet("/clips/{name}", HandleClip).RequireAuthorization().WithNoStore();

    public static RouteHandlerBuilder MapEnrollmentPhotos(this IEndpointRouteBuilder endpoints)
    {
        // REC-1 R2b: one named template file of the person (the person page lists them).
        endpoints.MapGet("/enrollment-photo/{personId:int}/{file}", HandleEnrollmentTemplatePhoto)
            .RequireAuthorization().WithNoStore();
        return endpoints.MapGet("/enrollment-photo/{personId:int}", HandleEnrollmentPhoto)
            .RequireAuthorization().WithNoStore();
    }

    /// <summary>
    /// REC-1 R2c: faces, plates and clips are never kept in a browser or proxy
    /// cache (a shared control-room PC, a scope change, an expired record).
    /// Set before the handler runs, so a 404 carries it too.
    /// </summary>
    public static RouteHandlerBuilder WithNoStore(this RouteHandlerBuilder builder) =>
        builder.AddEndpointFilter(async (context, next) =>
        {
            var headers = context.HttpContext.Response.Headers;
            headers.CacheControl = NoStoreCacheControl;
            headers.Pragma = "no-cache";
            headers.Expires = "0";
            return await next(context);
        });

    public const string NoStoreCacheControl = "no-store, no-cache, private, max-age=0";

    private static IResult HandleClip(
        string name,
        IOptions<DashboardSettings> options,
        HttpContext context,
        [FromServices] EvidenceAccess evidence)
    {
        // Camera display names can carry "[Group: ... | Bldg: ...]" metadata;
        // the worker's Sanitize keeps [ ] (they are valid Windows filename
        // chars), so evidence clips legitimately contain brackets. Allow
        // them here - traversal stays blocked by the ".." and separator
        // checks plus the fixed .mp4 extension.
        if (string.IsNullOrEmpty(name) ||
            !name.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase) ||
            !name.All(c => char.IsLetterOrDigit(c) || c == '-' || c == '_' || c == '.' || c == '[' || c == ']') ||
            name.Contains(".."))
        {
            return Results.NotFound();
        }

        if (!evidence.CanReadFile(context.User, name))
            return Results.NotFound();

        string path = Path.Combine(options.Value.ResolveClipsPath(), name);

        return File.Exists(path)
            ? Results.File(path, "video/mp4", enableRangeProcessing: true)
            : Results.NotFound();
    }

    // REC-1 R2b: serves one template file from the person's PersonId folder,
    // with the same scope rule as the first photo. Bare file names only.
    private static IResult HandleEnrollmentTemplatePhoto(
        int personId,
        string file,
        IOptions<DashboardSettings> options,
        HttpContext context,
        [FromServices] EvidenceAccess evidence)
    {
        if (personId <= 0 || string.IsNullOrWhiteSpace(file) ||
            !string.Equals(Path.GetFileName(file), file, StringComparison.Ordinal) ||
            file.Contains("..", StringComparison.Ordinal) ||
            !EnrollmentImageTypes.TryGetValue(Path.GetExtension(file), out string? contentType))
        {
            return Results.NotFound();
        }

        if (!evidence.CanReadPersonPhoto(context.User, personId))
            return Results.NotFound();

        string? enrollDir = EnrollmentFolderIdentity.FindDirectory(options.Value.ResolveEnrollPath(), personId);
        if (enrollDir == null)
            return Results.NotFound();

        string path = Path.Combine(enrollDir, file);
        return File.Exists(path) ? Results.File(path, contentType) : Results.NotFound();
    }

    private static readonly Dictionary<string, string> EnrollmentImageTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".png"] = "image/png",
        [".bmp"] = "image/bmp"
    };

    /// <summary>
    /// The file <c>/enrollment-photo/{personId}</c> serves: the first picture in the
    /// person's enrolment folder, or null when there is none. The endpoint and the
    /// Alerts page (UI-4b) both ask this, so a page does not request a photo that is
    /// not there. It does not check scope: the endpoint does that first.
    /// </summary>
    public static string? EnrollmentPhotoFile(string enrollPath, int personId, IFaceDatabase database)
    {
        if (personId <= 0)
            return null;

        string? enrollDir = EnrollmentFolderIdentity.FindDirectory(enrollPath, personId);

        // Temporary read-only compatibility for a legacy folder before the
        // VisionWorker has had a chance to migrate it. Ambiguous names return
        // null and therefore fail closed.
        if (enrollDir == null)
        {
            var person = database.GetPersonById(personId);
            if (person != null)
                enrollDir = EnrollmentFolderIdentity.FindLegacyDirectory(enrollPath, person.Name);
        }

        if (enrollDir == null)
            return null;

        var firstImage = Directory.GetFiles(enrollDir)
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(path =>
                path.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith(".bmp", StringComparison.OrdinalIgnoreCase));

        return firstImage != null && File.Exists(firstImage) ? firstImage : null;
    }

    // Serves an enrolled person's first photo by stable PersonId.
    private static IResult HandleEnrollmentPhoto(
        int personId,
        IOptions<DashboardSettings> options,
        IFaceDatabase database,
        HttpContext context,
        [FromServices] EvidenceAccess evidence)
    {
        if (personId <= 0)
            return Results.NotFound();

        if (!evidence.CanReadPersonPhoto(context.User, personId))
            return Results.NotFound();

        string? firstImage = EnrollmentPhotoFile(options.Value.ResolveEnrollPath(), personId, database);
        if (firstImage == null)
            return Results.NotFound();

        string contentType = firstImage.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
            ? "image/png"
            : firstImage.EndsWith(".bmp", StringComparison.OrdinalIgnoreCase)
                ? "image/bmp"
                : "image/jpeg";

        return Results.File(firstImage, contentType);
    }
}
