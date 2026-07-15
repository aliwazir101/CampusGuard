using CampusGuard.Web.Components;
using CampusGuard.Web.Configuration;
using CampusGuard.Web.Services;
using Microsoft.Extensions.Options;
using CampusGuard.Core;
using CampusGuard.Infrastructure;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using System.Security.Claims;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

builder.Services.AddSignalR();

builder.Services.AddCascadingAuthenticationState();
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.LoginPath = "/login";
        options.AccessDeniedPath = "/login";
        options.ExpireTimeSpan = TimeSpan.FromHours(8);
        options.SlidingExpiration = true;
    });

builder.Services.AddAuthorization();

builder.Services.Configure<DashboardSettings>(
    builder.Configuration.GetSection(DashboardSettings.SectionName));

// Machine-portable paths (see PortablePath): one appsettings, every box.
builder.Services.PostConfigure<DashboardSettings>(s =>
{
    s.DatabasePath = CampusGuard.Infrastructure.Common.PortablePath.Resolve(s.DatabasePath);
});

builder.Services.AddSingleton<EventsRepository>();

// Per-circuit user context: role + data scope (Main vs Sub Control Room).
builder.Services.AddScoped<CurrentUserScopeService>();
builder.Services.AddScoped<ToastService>();

// Register CampusGuard Core & Infrastructure (Mock Mode)
builder.Services.AddApplicationServices();
builder.Services.AddInfrastructureServices(builder.Configuration);
// Demo-only fake event generator. OFF by default; enable with
// "UseMockSimulator": "true" for UI demos without a worker.
if (string.Equals(builder.Configuration["UseMockSimulator"], "true", StringComparison.OrdinalIgnoreCase))
    builder.Services.AddHostedService<MockVisionSimulator>();

var app = builder.Build();

// Seed default User admin account if table is empty
using (var scope = app.Services.CreateScope())
{
    try
    {
        var database = scope.ServiceProvider.GetRequiredService<IFaceDatabase>();
        var users = database.GetUsers();
        if (!users.Any())
        {
            var defaultAdmin = new User
            {
                Username = "admin",
                DisplayName = "System Administrator",
                Role = "Admin",
                IsActive = true,
                MustChangePassword = true,
                CreatedUtc = DateTime.UtcNow
            };
            var hasher = new Microsoft.AspNetCore.Identity.PasswordHasher<User>();
            defaultAdmin.PasswordHash = hasher.HashPassword(defaultAdmin, "ChangeMe123!");
            database.SaveUser(defaultAdmin);
        }
    }
    catch (Exception ex)
    {
        var logger = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();
        logger.LogWarning(ex, "Failed to seed default administrator account.");
    }
}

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

app.UseAuthentication();
app.UseAuthorization();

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
}).RequireAuthorization();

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
}).RequireAuthorization();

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
        ? Results.File(path, "video/mp4", enableRangeProcessing: true)
        : Results.NotFound();
}).RequireAuthorization();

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
    // Admin-only: this export reads through EventsRepository (raw
    // SQLite, bypasses IFaceDatabase), so rather than duplicating the
    // scope filter in raw SQL, sub control rooms use the scoped
    // Attendance page instead.
}).RequireAuthorization(policy => policy.RequireRole("Admin"));

app.MapPost("/login-endpoint", async (HttpContext httpContext, IFaceDatabase database) =>
{
    Console.WriteLine("--> POST /login-endpoint request received.");
    var form = await httpContext.Request.ReadFormAsync();
    string username = form["username"].ToString().Trim();
    string password = form["password"].ToString();
    Console.WriteLine($"--> Login attempt for username: '{username}'");

    if (string.IsNullOrEmpty(username) || string.IsNullOrEmpty(password))
    {
        Console.WriteLine("--> Error: Username or password was empty.");
        return Results.Redirect("/login?error=Please enter username and password");
    }

    var user = database.GetUserByUsername(username);
    if (user == null)
    {
        Console.WriteLine($"--> Error: User '{username}' not found in database.");
        database.SaveAuditEntry(new AuditEntry
            { Username = username, Action = "LoginFailed", Details = "unknown username" });
        return Results.Redirect("/login?error=Invalid credentials");
    }

    if (!user.IsActive)
    {
        Console.WriteLine($"--> Error: User '{username}' is inactive.");
        database.SaveAuditEntry(new AuditEntry
            { Username = username, Action = "LoginFailed", Details = "account inactive" });
        return Results.Redirect("/login?error=Account inactive");
    }

    var hasher = new Microsoft.AspNetCore.Identity.PasswordHasher<User>();
    var verifyResult = hasher.VerifyHashedPassword(user, user.PasswordHash, password);
    if (verifyResult != Microsoft.AspNetCore.Identity.PasswordVerificationResult.Success)
    {
        Console.WriteLine($"--> Error: Password verification failed for user '{username}'.");
        database.SaveAuditEntry(new AuditEntry
            { Username = username, Action = "LoginFailed", Details = "wrong password" });
        return Results.Redirect("/login?error=Invalid credentials");
    }

    Console.WriteLine($"--> Success: User '{username}' authenticated successfully. Setting cookie...");
    user.LastLoginUtc = DateTime.UtcNow;
    database.SaveUser(user);
    database.SaveAuditEntry(new AuditEntry
        { Username = username, Action = "LoginSucceeded" });

    var claims = new List<Claim>
    {
        new Claim(ClaimTypes.Name, user.Username),
        new Claim(ClaimTypes.GivenName, user.DisplayName),
        new Claim(ClaimTypes.Role, user.Role),
        new Claim("UserId", user.Id.ToString()),
        new Claim("MustChangePassword", user.MustChangePassword ? "true" : "false")
    };

    var identity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
    var principal = new ClaimsPrincipal(identity);

    await httpContext.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, principal, new AuthenticationProperties
    {
        IsPersistent = true,
        ExpiresUtc = DateTimeOffset.UtcNow.AddHours(8),
        RedirectUri = "/"
    });

    if (user.MustChangePassword)
    {
        Console.WriteLine($"--> Redirecting '{username}' to force password change.");
        return Results.Redirect("/change-password");
    }

    Console.WriteLine($"--> Redirecting '{username}' to dashboard root.");
    return Results.Redirect("/");
}).DisableAntiforgery();

app.MapPost("/logout", async (HttpContext httpContext) =>
{
    Console.WriteLine("--> POST /logout request received. Signing out...");
    await httpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    return Results.Redirect("/login");
}).DisableAntiforgery();

app.MapStaticAssets();
app.MapHub<EventHub>("/eventHub");
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode()
    .RequireAuthorization();

app.Run();
