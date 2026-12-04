using CampusGuard.Web.Components;
using CampusGuard.Web.Configuration;
using CampusGuard.Web.Services;
using Microsoft.Extensions.Options;
using CampusGuard.Core;
using CampusGuard.Infrastructure;
using CampusGuard.Infrastructure.Diagnostics;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;
using CampusGuard.Core.Application.Audit;
using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Application.Attendance;
using CampusGuard.Core.Application.Attendance.Queries;
using CampusGuard.Core.Application.Persons;

var builder = WebApplication.CreateBuilder(args);

// P5b: write real Web process diagnostics beside the worker logs. The
// path follows the same machine-portable database root and never relies
// on the launching shell's current directory.
string diagnosticLogDirectory = DiagnosticLogPath.ResolveSharedDirectory(
    builder.Configuration["RecognitionSettings:DatabasePath"] ??
    builder.Configuration["Dashboard:DatabasePath"]);
builder.Logging.AddProvider(new DailyFileLoggerProvider(
    diagnosticLogDirectory,
    "Web",
    DiagnosticLogPath.DefaultRetentionDays));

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

// Login hardening: a per-ACCOUNT sliding-window lockout plus a per-IP
// request budget on the login endpoint (knobs in AuthSecuritySettings).
builder.Services.Configure<AuthSecuritySettings>(
    builder.Configuration.GetSection(AuthSecuritySettings.SectionName));
builder.Services.AddSingleton<LoginThrottleService>();
builder.Services.AddRateLimiter(options =>
{
    options.AddPolicy("login", httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = Math.Max(1, httpContext.RequestServices
                    .GetRequiredService<IOptions<AuthSecuritySettings>>()
                    .Value.LoginRequestsPerMinutePerIp),
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));

    // The login form expects a redirect, not a bare 429 page.
    options.OnRejected = (context, _) =>
    {
        context.HttpContext.Response.Redirect(
            "/login?error=Too many attempts from this address. Wait a minute and try again.");
        return ValueTask.CompletedTask;
    };
});

builder.Services.Configure<DashboardSettings>(
    builder.Configuration.GetSection(DashboardSettings.SectionName));

// Machine-portable paths (see PortablePath): one appsettings, every box.
builder.Services.PostConfigure<DashboardSettings>(s =>
{
    s.DatabasePath = CampusGuard.Infrastructure.Common.PortablePath.Resolve(s.DatabasePath);
});

builder.Services.AddSingleton<EventsRepository>();
builder.Services.AddSingleton<SystemLogReaderService>();
builder.Services.AddSingleton<AnprDatasetReviewService>();
builder.Services.AddSingleton<AnprRangeBenchmarkService>();

// Per-circuit user context: role + data scope (Main vs Sub Control Room).
builder.Services.AddScoped<CurrentUserScopeService>();
builder.Services.AddScoped<ToastService>();
builder.Services.AddSingleton<CampusGuard.Core.Application.Incidents.IIncidentEvidenceFileStore, IncidentEvidenceFileStore>();

// P5a: persist a real Web process heartbeat for the System Health page.
builder.Services.AddHostedService<WebHealthHeartbeatService>();
builder.Services.AddHostedService<VisitorPassExpiryService>();

// Register CampusGuard Core and Infrastructure.
//
// U13.5.2: Face Compare is an operational biometric workflow and must use
// the same real OpenCV detector, aligner and SFace embedder as VisionWorker.
// The previous Web configuration could resolve MockFaceDetector,
// MockFaceAligner and MockFaceEmbedder, producing an invalid 50-byte crop and
// a random 512-value vector against the real SFace gallery.
//
// UseMockSimulator remains a separate UI-demo switch below; it must never
// silently replace the biometric services used by enrollment screening.
builder.Configuration["UseMockAI"] = "false";

builder.Services.AddApplicationServices();
builder.Services.AddInfrastructureServices(builder.Configuration);
// SEC-1: one Data Protection key ring shared with the Worker. It protects the
// camera credentials at rest and, from now on, the auth cookie and antiforgery
// tokens too. Production refuses to start without DataProtection:KeyRingPath.
CampusGuard.Infrastructure.Security.CampusGuardDataProtection.AddCampusGuardDataProtection(
    builder.Services, builder.Configuration, builder.Environment.IsProduction());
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
            if (database.SaveUser(defaultAdmin) > 0)
                database.SaveAuditEntry(new AuditEntry
                {
                    Username = "system",
                    Action = AuditActions.DefaultAdminSeeded,
                    Target = defaultAdmin.Username,
                    Details = "empty Users table; first sign-in must change the password"
                });
        }
    }
    catch (Exception ex)
    {
        var logger = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();
        logger.LogWarning(ex, "Failed to seed default administrator account.");
    }
}

// SEC-1: protect any plain-text camera credentials (idempotent; the Worker runs
// it too). Start-CampusGuard starts the Web first, so the live migration happens
// here; the summary line is the runbook's first-start check.
try
{
    CampusGuard.Infrastructure.Security.CameraCredentialMigration.Run(
        app.Services.GetRequiredService<IFaceDatabase>(),
        app.Services.GetRequiredService<CampusGuard.Core.Domain.Common.ICameraCredentialProtector>(),
        app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("CampusGuard.CameraCredentials"));
}
catch (Exception ex)
{
    app.Logger.LogError("Camera credential migration failed ({ErrorType}).", ex.GetType().Name);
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

// Enforces the "login" policy attached to the login endpoint below.
app.UseRateLimiter();

// Exact evidence retrieval; mapping retains the existing authorization and filename policy.
app.MapFaceSnapshots();

app.MapPlateSnapshots();

// U20.2: serves only saved ANPR diagnostic crops from the worker's
// append-only shadow workspace. Strict filename validation prevents traversal.
app.MapGet("/anpr-dataset/crops/{name}", (
    string name,
    AnprDatasetReviewService dataset) =>
{
    string? path = dataset.ResolveCropPath(name);
    return path == null
        ? Results.NotFound()
        : Results.File(path, "image/jpeg", enableRangeProcessing: true);
}).RequireAuthorization(policy => policy.RequireRole("Admin", "Operator"));

// U20.2: reviewed dataset exports are created server-side and downloaded
// through an authenticated, path-safe endpoint.
app.MapGet("/anpr-dataset/exports/{name}", (
    string name,
    AnprDatasetReviewService dataset) =>
{
    string? path = dataset.ResolveExportPath(name);
    return path == null
        ? Results.NotFound()
        : Results.File(
            path,
            "application/zip",
            fileDownloadName: name,
            enableRangeProcessing: true);
}).RequireAuthorization(policy => policy.RequireRole("Admin", "Operator"));

// U20.9: authenticated, path-safe operational readiness exports.
app.MapGet("/anpr-readiness/exports/{name}", (
    string name,
    AnprRangeBenchmarkService benchmark) =>
{
    string? path = benchmark.ResolveExportPath(name);
    if (path == null)
        return Results.NotFound();

    string contentType = name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
        ? "application/zip"
        : name.EndsWith(".csv", StringComparison.OrdinalIgnoreCase)
            ? "text/csv"
            : "application/json";
    return Results.File(
        path,
        contentType,
        fileDownloadName: name,
        enableRangeProcessing: true);
}).RequireAuthorization(policy => policy.RequireRole("Admin", "Operator"));

// Serves an enrolled person's first photo by stable PersonId.
app.MapGet("/enrollment-photo/{personId:int}", (
    int personId,
    IOptions<DashboardSettings> options,
    IFaceDatabase database) =>
{
    if (personId <= 0)
        return Results.NotFound();

    string enrollPath = options.Value.ResolveEnrollPath();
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
        return Results.NotFound();

    var firstImage = Directory.GetFiles(enrollDir)
        .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
        .FirstOrDefault(path =>
            path.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) ||
            path.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase) ||
            path.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ||
            path.EndsWith(".bmp", StringComparison.OrdinalIgnoreCase));

    if (firstImage == null || !System.IO.File.Exists(firstImage))
        return Results.NotFound();

    string contentType = firstImage.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
        ? "image/png"
        : firstImage.EndsWith(".bmp", StringComparison.OrdinalIgnoreCase)
            ? "image/bmp"
            : "image/jpeg";

    return Results.File(firstImage, contentType);
}).RequireAuthorization();

// Serves event evidence clips (MP4) as inline media streams.
app.MapGet("/clips/{name}", (string name, IOptions<DashboardSettings> options) =>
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
    sb.AppendLine("Name,Category,Status,FirstIn,LastOut,FormalEvents,DaysPresentThisMonth");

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

// Range attendance CSV: one row per person per LOCAL day in [from..to].
// Admin-only for the same reason as the single-day export above - sub
// control rooms use the scoped Attendance page instead. Built on the
// same GetAttendanceRangeQuery as the page, so the file always matches
// what the screen shows.
app.MapGet("/attendance-range.csv", async (
    DateTime from,
    DateTime to,
    string? q,
    string? role,
    string? rate,
    string? presence,
    string? punctuality,
    string? recordState,
    IMediator mediator) =>
{
    static string Csv(string s) =>
        s.Contains(',') || s.Contains('"')
            ? "\"" + s.Replace("\"", "\"\"") + "\""
            : s;

    var projection = await mediator.Send(new GetAttendanceRangeQuery(from, to));
    var rows = AttendanceFilterRules.ApplyRange(
        projection,
        new AttendanceRangeFilter(
            q ?? string.Empty,
            role ?? "All",
            rate ?? "All",
            presence ?? "All",
            punctuality ?? "All",
            recordState ?? "All"));

    var sb = new System.Text.StringBuilder();
    sb.AppendLine("Date,RegistrationNo,Name,Role,Status,FirstIn,LastOut,Hours,Scans,Late");
    foreach (var r in rows)
    {
        foreach (var d in r.Days)
        {
            double hours = d.Present && d.FirstIn.HasValue && d.LastOut.HasValue
                ? (d.LastOut.Value - d.FirstIn.Value).TotalHours
                : 0;

            sb.AppendLine(string.Join(",",
                d.DateLocal.ToString("yyyy-MM-dd"),
                Csv(r.RegistrationNo),
                Csv(r.Name),
                Csv(r.PersonType),
                d.Present ? "Present" : d.Scheduled ? "Absent" : "Not Scheduled",
                d.FirstIn?.ToString("HH:mm:ss") ?? "",
                d.LastOut?.ToString("HH:mm:ss") ?? "",
                hours.ToString("F2"),
                d.EventsCount.ToString(),
                d.Scheduled && d.Late ? "Yes" : ""));
        }
    }

    return Results.File(
        System.Text.Encoding.UTF8.GetBytes(sb.ToString()),
        "text/csv",
        fileDownloadName: $"attendance_{from:yyyy-MM-dd}_{to:yyyy-MM-dd}_filtered.csv");
}).RequireAuthorization(policy => policy.RequireRole("Admin"));

app.MapPost("/login-endpoint", async (
    HttpContext httpContext,
    IFaceDatabase database,
    LoginThrottleService throttle,
    ILogger<Program> logger) =>
{
    var form = await httpContext.Request.ReadFormAsync();
    string username = form["username"].ToString().Trim();
    string password = form["password"].ToString();

    if (string.IsNullOrEmpty(username) || string.IsNullOrEmpty(password))
    {
        return Results.Redirect("/login?error=Please enter username and password");
    }

    // Per-ACCOUNT lockout (sliding window), checked before any database
    // or hashing work so locked attempts stay cheap.
    if (throttle.IsLockedOut(username, out int retryMinutes))
    {
        // A name that matches no account may be a password typed into the
        // wrong box: it is never logged or audited as typed (SEC-1 D19).
        string blockedName = AuditText.LoginName(username, database.GetUserByUsername(username) != null);
        logger.LogWarning(
            "Login blocked for {Username}: account throttled ({RetryMinutes} min remaining).",
            blockedName, retryMinutes);
        database.SaveAuditEntry(new AuditEntry
            { Username = blockedName, Action = "LoginBlocked", Details = "account throttled" });
        return Results.Redirect(
            $"/login?error=Too many failed attempts. Try again in {retryMinutes} minute(s).");
    }

    var hasher = new Microsoft.AspNetCore.Identity.PasswordHasher<User>();
    var user = database.GetUserByUsername(username);

    if (user == null)
    {
        // Burn one verification against a throwaway hash so an unknown
        // username costs the same time as a wrong password - response
        // timing must not enumerate valid accounts.
        hasher.VerifyHashedPassword(new User(), LoginSecurity.DummyPasswordHash, password);
        throttle.RecordFailure(username);
        string unknownName = AuditText.LoginName(username, accountExists: false);
        logger.LogWarning("Login failed for {Username}: unknown username.", unknownName);
        database.SaveAuditEntry(new AuditEntry
            { Username = unknownName, Action = "LoginFailed", Details = "unknown username" });
        return Results.Redirect("/login?error=Invalid credentials");
    }

    // The hash is verified BEFORE the IsActive gate so that inactive
    // accounts and wrong passwords cost the same time and return the
    // SAME public message - the login form must not reveal that an
    // account exists but is disabled. The audit trail keeps the true
    // reason for administrators.
    var verifyResult = hasher.VerifyHashedPassword(user, user.PasswordHash, password);

    if (!user.IsActive)
    {
        throttle.RecordFailure(username);
        logger.LogWarning("Login failed for {Username}: account inactive.", username);
        database.SaveAuditEntry(new AuditEntry
            { Username = username, Action = "LoginFailed", Details = "account inactive" });
        return Results.Redirect("/login?error=Invalid credentials");
    }

    if (verifyResult != Microsoft.AspNetCore.Identity.PasswordVerificationResult.Success)
    {
        throttle.RecordFailure(username);
        logger.LogWarning("Login failed for {Username}: wrong password.", username);
        database.SaveAuditEntry(new AuditEntry
            { Username = username, Action = "LoginFailed", Details = "wrong password" });
        return Results.Redirect("/login?error=Invalid credentials");
    }

    throttle.RecordSuccess(username);
    logger.LogInformation("Login succeeded for {Username}.", username);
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
        return Results.Redirect("/change-password");
    }

    return Results.Redirect("/");
}).RequireRateLimiting("login").DisableAntiforgery();

app.MapPost("/logout", async (HttpContext httpContext, IFaceDatabase database, ILogger<Program> logger) =>
{
    string? signedIn = httpContext.User.Identity?.IsAuthenticated == true
        ? httpContext.User.Identity.Name
        : null;
    logger.LogInformation(
        "User {Username} signed out.",
        signedIn ?? "(anonymous)");
    if (!string.IsNullOrEmpty(signedIn))
        database.SaveAuditEntry(new AuditEntry
            { Username = signedIn, Action = AuditActions.Logout, Target = signedIn });
    await httpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    return Results.Redirect("/login");
}).DisableAntiforgery();

app.MapStaticAssets();
app.MapHub<EventHub>("/eventHub");
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode()
    .RequireAuthorization();

app.Run();
