using CampusGuard.Web.Configuration;
using CampusGuard.Core.Application.Evidence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace CampusGuard.Web.Services;

/// <summary>Existing authorized face evidence route, shared with isolated route tests.</summary>
public static class FaceSnapshotEndpoint
{
    public static RouteHandlerBuilder MapFaceSnapshots(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapGet("/snapshots/{name}", Handle).RequireAuthorization().WithNoStore();

    private static IResult Handle(string name, IOptions<DashboardSettings> options,
        HttpContext context, [FromServices] EvidenceAccess evidence)
    {
        if (!FaceSnapshotFiles.IsSupported(name)) return Results.NotFound();
        // SEC-1 3b: only files whose owner record is in the account's scope.
        if (!evidence.CanReadFile(context.User, name)) return Results.NotFound();

        string path = Path.Combine(options.Value.ResolveSnapshotsPath(), name);

        return System.IO.File.Exists(path)
            ? Results.File(path, "image/jpeg")
            : Results.NotFound();
    }
}
