using CampusGuard.Web.Components;
using CampusGuard.Web.Configuration;
using CampusGuard.Web.Services;
using Microsoft.Extensions.Options;
using CampusGuard.Core;
using CampusGuard.Infrastructure;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

builder.Services.AddSignalR();

builder.Services.Configure<DashboardSettings>(
    builder.Configuration.GetSection(DashboardSettings.SectionName));

builder.Services.AddSingleton<EventsRepository>();

// Register CampusGuard Core & Infrastructure (Mock Mode)
builder.Services.AddApplicationServices();
builder.Services.AddInfrastructureServices(builder.Configuration);
// Demo-only fake event generator. OFF by default; enable with
// "UseMockSimulator": "true" for UI demos without a worker.
if (string.Equals(builder.Configuration["UseMockSimulator"], "true", StringComparison.OrdinalIgnoreCase))
    builder.Services.AddHostedService<MockVisionSimulator>();

var app = builder.Build();

// Configure the HTTP request pipeline.
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
}
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseHttpsRedirection();

app.UseAntiforgery();

// Serves unknown-face snapshots from the worker's data folder. The file
// name is strictly validated: no separators, fixed prefix and extension.
app.MapGet("/snapshots/{name}", (string name, IOptions<DashboardSettings> options) =>
{
    if (string.IsNullOrEmpty(name) ||
        name.IndexOfAny(new[] { '/', '\\' }) >= 0 ||
        name.Contains("..") ||
        !name.StartsWith("unknown_", StringComparison.OrdinalIgnoreCase) ||
        !name.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase))
    {
        return Results.NotFound();
    }

    string path = Path.Combine(options.Value.ResolveSnapshotsPath(), name);

    return System.IO.File.Exists(path)
        ? Results.File(path, "image/jpeg")
        : Results.NotFound();
});

// Serves enrolled person's first photo
app.MapGet("/enrollment-photo/{name}", (string name, IOptions<DashboardSettings> options) =>
{
    if (string.IsNullOrEmpty(name) ||
        name.IndexOfAny(new[] { '/', '\\' }) >= 0 ||
        name.Contains(".."))
    {
        return Results.NotFound();
    }

    string enrollPath = options.Value.ResolveEnrollPath();
    string enrollDir = Path.Combine(enrollPath, name);

    if (!Directory.Exists(enrollDir))
    {
        enrollDir = Path.Combine(enrollPath, $"{name} [VIP]");
    }
    if (!Directory.Exists(enrollDir))
    {
        enrollDir = Path.Combine(enrollPath, $"{name} [BLACKLIST]");
    }

    if (!Directory.Exists(enrollDir))
    {
        return Results.NotFound();
    }

    var firstImage = Directory.GetFiles(enrollDir)
        .FirstOrDefault(f => f.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) || 
                             f.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase) || 
                             f.EndsWith(".png", StringComparison.OrdinalIgnoreCase) || 
                             f.EndsWith(".bmp", StringComparison.OrdinalIgnoreCase));

    if (firstImage == null || !System.IO.File.Exists(firstImage))
    {
        return Results.NotFound();
    }

    string contentType = firstImage.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? "image/png" : "image/jpeg";

    return Results.File(firstImage, contentType);
});

// Serves event evidence clips (MP4) as inline media streams.
app.MapGet("/clips/{name}", (string name, IOptions<DashboardSettings> options) =>
{
    if (string.IsNullOrEmpty(name) ||
        !name.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase) ||
        !name.All(c => char.IsLetterOrDigit(c) || c == '-' || c == '_' || c == '.') ||
        name.Contains(".."))
    {
        return Results.NotFound();
    }

    string path = Path.Combine(options.Value.ResolveClipsPath(), name);

    return System.IO.File.Exists(path)
        ? Results.File(path, "video/mp4")
        : Results.NotFound();
});

// Attendance CSV export for one local day: /attendance.csv?date=2026-07-12
app.MapGet("/attendance.csv", (string? date, EventsRepository repo) =>
{
    DateTime day = DateTime.Today;

    if (!string.IsNullOrEmpty(date) &&
        DateTime.TryParseExact(date, "yyyy-MM-dd", null,
            System.Globalization.DateTimeStyles.None, out var parsed))
    {
        day = parsed;
    }

    var rows = repo.GetAttendance(day);

    var sb = new System.Text.StringBuilder();
    sb.AppendLine("Name,Category,Status,FirstSeen,LastSeen,Events,DaysPresentThisMonth");

    foreach (var r in rows)
    {
        sb.Append('"').Append(r.Name.Replace("\"", "\"\"")).Append('"').Append(',');
        sb.Append(r.Category).Append(',');
        sb.Append(r.Present ? "Present" : "Absent").Append(',');
        sb.Append(r.FirstLocal.HasValue ? r.FirstLocal.Value.ToString("HH:mm:ss") : "").Append(',');
        sb.Append(r.LastLocal.HasValue ? r.LastLocal.Value.ToString("HH:mm:ss") : "").Append(',');
        sb.Append(r.Events).Append(',');
        sb.Append(r.DaysThisMonth);
        sb.AppendLine();
    }

    return Results.File(
        System.Text.Encoding.UTF8.GetBytes(sb.ToString()),
        "text/csv",
        fileDownloadName: $"attendance_{day:yyyy-MM-dd}.csv");
});

app.MapStaticAssets();
app.MapHub<EventHub>("/eventHub");
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Run();
