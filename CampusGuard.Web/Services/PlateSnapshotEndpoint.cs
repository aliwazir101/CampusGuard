using CampusGuard.Core.Application.Evidence;
using CampusGuard.Web.Configuration;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace CampusGuard.Web.Services;

public static class PlateSnapshotEndpoint
{
    public static RouteHandlerBuilder MapPlateSnapshots(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapGet("/plate-snapshots/{name}", Handle).RequireAuthorization().WithNoStore();

    private static IResult Handle(string name, IOptions<DashboardSettings> options,
        HttpContext context, [FromServices] EvidenceAccess evidence)
    {
        if (!PlateCropFiles.IsSupported(name)) return Results.NotFound();
        // SEC-1 3b: only crops whose plate event camera is in the account's scope.
        if (!evidence.CanReadFile(context.User, name)) return Results.NotFound();
        string path = Path.Combine(options.Value.ResolvePlatesPath(), name);
        return File.Exists(path) ? Results.File(path, "image/jpeg") : Results.NotFound();
    }
}
