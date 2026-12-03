using CampusGuard.Web.Configuration;
using CampusGuard.Core.Application.Evidence;
using Microsoft.Extensions.Options;

namespace CampusGuard.Web.Services;

/// <summary>Existing authorized face evidence route, shared with isolated route tests.</summary>
public static class FaceSnapshotEndpoint
{
    public static RouteHandlerBuilder MapFaceSnapshots(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapGet("/snapshots/{name}", Handle).RequireAuthorization();

    private static IResult Handle(string name, IOptions<DashboardSettings> options)
    {
        if (!FaceSnapshotFiles.IsSupported(name)) return Results.NotFound();

        string path = Path.Combine(options.Value.ResolveSnapshotsPath(), name);

        return System.IO.File.Exists(path)
            ? Results.File(path, "image/jpeg")
            : Results.NotFound();
    }
}
