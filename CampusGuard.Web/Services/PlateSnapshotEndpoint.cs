using CampusGuard.Core.Application.Evidence;
using CampusGuard.Web.Configuration;
using Microsoft.Extensions.Options;

namespace CampusGuard.Web.Services;

public static class PlateSnapshotEndpoint
{
    public static RouteHandlerBuilder MapPlateSnapshots(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapGet("/plate-snapshots/{name}", Handle).RequireAuthorization();

    private static IResult Handle(string name, IOptions<DashboardSettings> options)
    {
        if (!PlateCropFiles.IsSupported(name)) return Results.NotFound();
        string path = Path.Combine(options.Value.ResolvePlatesPath(), name);
        return File.Exists(path) ? Results.File(path, "image/jpeg") : Results.NotFound();
    }
}
