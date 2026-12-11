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
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;
using CampusGuard.Core.Application.Audit;
using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Application.Attendance;
using CampusGuard.Core.Application.Attendance.Queries;
using CampusGuard.Core.Application.Persons;

// OPS-2: as a Windows service the working directory is System32, so the content
// root is pinned to the app folder (console and scratch runs are unchanged).
var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = Microsoft.Extensions.Hosting.WindowsServices.WindowsServiceHelpers.IsWindowsService()
        ? AppContext.BaseDirectory
        : null
});

// OPS-2 D3: deployment settings from --runtime-config <web.json>, added last so
// they win. A missing or refused file stops the Web before anything else runs.
if (!CampusGuard.Infrastructure.Hosting.RuntimeConfigFile.TryAdd(
        builder.Configuration, args, out string? runtimeConfigPath, out string? runtimeConfigError))
{
    Console.Error.WriteLine(runtimeConfigError);
    Environment.ExitCode = CampusGuard.Infrastructure.Hosting.HostFaultExitCode.FaultExitCode;
    return;
}

// TRIAL-1: with PathGuard:Root set (the trial kit), every path the Web uses must
// resolve inside that folder; otherwise it stops here, before it logs or opens the
// database (stderr only: a log file could itself be outside). Off for the KUST pilot.
var pathGuardProblems = CampusGuard.Infrastructure.Hosting.PathGuard.Check(
    builder.Configuration, CampusGuard.Infrastructure.Hosting.PathGuard.HostKind.Web);
if (pathGuardProblems.Count > 0)
{
    Console.Error.WriteLine("Refusing to start (PathGuard): " + string.Join(" ", pathGuardProblems));
    Environment.ExitCode = CampusGuard.Infrastructure.Hosting.HostFaultExitCode.FaultExitCode;
    return;
}

// OPS-2b2: deploy\Reset-AdminPassword.ps1 runs the Web as a console tool
// (--reset-admin <user> --reset-admin-file <path>) while the dashboard is
// stopped. It resets one Admin password and exits; the host never starts and
// needs no key ring. Its lines go to the usual web-<date>.log (never the password).
if (AdminPasswordReset.IsRequested(args))
{
    using var resetLoggers = LoggerFactory.Create(logging => logging.AddProvider(new DailyFileLoggerProvider(
        DiagnosticLogPath.ResolveSharedDirectory(
            builder.Configuration["RecognitionSettings:DatabasePath"] ?? builder.Configuration["Dashboard:DatabasePath"]),
        "Web",
        DiagnosticLogPath.DefaultRetentionDays)));
    Environment.ExitCode = AdminPasswordReset.RunFromCommandLine(builder.Configuration, args, resetLoggers, Console.Out);
    return;
}

// OPS-2c: deploy\Set-SmtpPassword.ps1 runs the Web as a console tool
// (--set-smtp-password-file <path> [--replace]) to write the key-ring-protected SMTP
// password file; the password arrives on standard input and is never printed.
if (SmtpPasswordFileTool.IsRequested(args))
{
    using var smtpLoggers = LoggerFactory.Create(logging => logging.AddProvider(new DailyFileLoggerProvider(
        DiagnosticLogPath.ResolveSharedDirectory(
            builder.Configuration["RecognitionSettings:DatabasePath"] ?? builder.Configuration["Dashboard:DatabasePath"]),
        "Web",
        DiagnosticLogPath.DefaultRetentionDays)));
    // UTF-8 on standard input: Set-SmtpPassword.ps1 writes the password's UTF-8 bytes.
    using var smtpInput = new StreamReader(Console.OpenStandardInput(), new System.Text.UTF8Encoding(false));
    Environment.ExitCode = SmtpPasswordFileTool.RunFromCommandLine(
        builder.Configuration, builder.Environment.IsProduction(), args, smtpInput, Console.Out, smtpLoggers);
    return;
}

// OPS-2: no-op in a console; the service lifetime under the service manager.
builder.Services.AddWindowsService(options => options.ServiceName = "CampusGuardWeb");
// Health events reach the Event Log explicitly; ordinary warnings stay in the daily log.
if (OperatingSystem.IsWindows())
    builder.Logging.AddFilter<Microsoft.Extensions.Logging.EventLog.EventLogLoggerProvider>(_ => false);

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

// OPS-2e (D11-D16): HTTPS on the LAN. With Https:Enabled the Web sets its listeners
// itself (Urls is ignored): HTTPS on BindAddress:Port with the store certificate, and
// plain HTTP on 127.0.0.1:LoopbackHttpPort for the Worker's /eventHub and /healthz
// only. Without it, Production refuses any non-loopback binding: the dashboard never
// goes on the LAN over plain HTTP. Localhost HTTP stays for development and the pilot.
var httpsSettings = LanHttps.Read(builder.Configuration);
var httpsStatus = LanHttpsStatus.Disabled;
System.Security.Cryptography.X509Certificates.X509Certificate2? httpsCertificate = null;
var httpsWarnings = new List<string>();
if (httpsSettings.Enabled)
{
    var problems = LanHttps.Validate(httpsSettings, builder.Configuration);
    if (problems.Count > 0)
    {
        RefuseToStart("Refusing to start: " + string.Join(" ", problems));
        return;
    }

    httpsCertificate = LanHttps.FindCertificate(httpsSettings, out string? certificateError);
    if (httpsCertificate is null)
    {
        RefuseToStart(certificateError!);
        return;
    }

    var certificateCheck = LanHttps.Check(httpsCertificate, httpsSettings, DateTimeOffset.UtcNow);
    if (certificateCheck.Errors.Count > 0)
    {
        RefuseToStart("Refusing to start: " + string.Join(" ", certificateCheck.Errors));
        return;
    }

    httpsWarnings.AddRange(certificateCheck.Warnings);
    LanHttps.Apply(builder, httpsSettings, httpsCertificate);
    httpsStatus = new LanHttpsStatus(true, LanHttps.PublicUrl(httpsSettings), httpsCertificate.Thumbprint,
        httpsCertificate.NotAfter.ToUniversalTime());
}
else if (builder.Environment.IsProduction() && LanHttps.FindLanBinding(builder.Configuration) is { } lanBinding)
{
    RefuseToStart(
        $"Refusing to start: the dashboard would listen on {lanBinding}, beyond this PC, over plain HTTP. " +
        "Set Urls to http://localhost:<port>, or set up HTTPS (the Https section, docs/DEPLOYMENT.md).");
    return;
}
builder.Services.AddSingleton(httpsStatus);

// Add services to the container.
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

builder.Services.AddSignalR();
// OPS-2 D2: the hub key, from EventHub:SharedKey or the protected EventHub:SharedKeyFile.
builder.Services.AddSingleton<EventHubKeyProvider>();
// OPS-2 D17: live events reach the pages in process, filtered by each circuit's scope.
builder.Services.AddSingleton<LiveEventFeed>();

builder.Services.AddCascadingAuthenticationState();
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.LoginPath = "/login";
        // UI-4: a signed-in account without the role gets the "no access" view,
        // not the sign-in page (which is only for someone who is not signed in).
        options.AccessDeniedPath = CampusGuard.Web.Navigation.NavigationModel.NoAccessRoute;
        options.ExpireTimeSpan = AccountSession.SessionLifetime;
        options.SlidingExpiration = true;
        // SEC-1 D16: re-check the account behind the cookie (role, active
        // flag, password stamp) every CookieRevalidationMinutes.
        options.Events.OnValidatePrincipal = AccountSession.ValidateCookieAsync;
    })
    // OPS-2 D17: the Worker's hub key (header only), used by /eventHub alone.
    .AddEventPublisher();

builder.Services.AddAuthorization(options => options.AddEventPublisherPolicy());

// SEC-1 D16: the database, not the cookie, decides who may act. Live circuits
// are re-checked every CircuitRevalidationMinutes; every command reads the
// actor's role from the database (Core AuthorizationBehavior).
builder.Services.AddHttpContextAccessor();
builder.Services.AddSingleton(new UserSecurityEvents(TimeProvider.System));
builder.Services.AddScoped<Microsoft.AspNetCore.Components.Authorization.AuthenticationStateProvider,
    RevalidatingAccountStateProvider>();
builder.Services.AddScoped<ICurrentActor, WebCurrentActor>();
builder.Services.AddSingleton<EvidenceAccess>();
builder.Services.AddSingleton<AccountSignIn>();
builder.Services.AddSingleton<AccountPasswordChange>();
// SEC-1 D18: the first administrator's one-time password file (never a literal).
builder.Services.AddSingleton(new InitialAdminPasswordFile(
    InitialAdminPasswordFile.ResolveFolder(builder.Configuration, builder.Environment.IsProduction())));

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
// UI-1: the one open-alert count behind the sidebar badge and the top-bar bell.
builder.Services.AddScoped<OpenAlertCounter>();
// UI P1: the top-bar status reads again at once after a camera change on /cameras.
builder.Services.AddScoped<MonitoringStatusSignal>();
builder.Services.AddScoped<ToastService>();
builder.Services.AddSingleton<CampusGuard.Core.Application.Incidents.IIncidentEvidenceFileStore, IncidentEvidenceFileStore>();

// P5a: persist a real Web process heartbeat for the System Health page.
builder.Services.AddHostedService<WebHealthHeartbeatService>();
// OPS-2c (D7/D8): email and the outbox sweep run here too (the Worker-down email can
// only come from the Web; the delivery lease prevents double sends). The Worker seeds
// the alert rules; the Web only reads them. HealthWatchService raises "Vision Worker
// not responding" and feeds the layout's health banner.
CampusGuard.Infrastructure.Notifications.NotificationServiceCollectionExtensions.AddCampusGuardNotifications(
    builder.Services, builder.Configuration, seedAlertRules: false);
builder.Services.AddHostedService<CampusGuard.Infrastructure.Notifications.AlertRetryService>();
builder.Services.AddSingleton<HealthWatchService>();
builder.Services.AddHostedService(provider => provider.GetRequiredService<HealthWatchService>());
// UI-4: the Live and Overview pages read the banner's snapshot through this.
builder.Services.AddSingleton<IHealthBannerSource>(provider => provider.GetRequiredService<HealthWatchService>());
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

// SEC-1 D18: on a database with no accounts, create the first administrator
// with a random one-time password written to the initial-admin file (never
// logged, never a literal). The first sign-in must change it.
using (var scope = app.Services.CreateScope())
{
    var logger = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();
    try
    {
        InitialAdminAccount.SeedIfEmpty(
            scope.ServiceProvider.GetRequiredService<IFaceDatabase>(),
            scope.ServiceProvider.GetRequiredService<InitialAdminPasswordFile>(),
            logger);
    }
    catch (Exception ex)
    {
        logger.LogWarning("Failed to seed the initial administrator account ({ErrorType}).", ex.GetType().Name);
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

if (runtimeConfigPath is not null)
    app.Logger.LogInformation("Runtime config: {Path}", runtimeConfigPath);
// OPS-2 D2: resolve the hub key now, so a service creates its key file on the first
// start and the log says where the key came from (never the key).
_ = app.Services.GetRequiredService<EventHubKeyProvider>().Key;

if (httpsCertificate is not null)
{
    app.Logger.LogInformation("{Https}", LanHttps.Describe(httpsSettings, httpsCertificate));
    foreach (string warning in httpsWarnings)
        app.Logger.LogWarning("HTTPS certificate: {Warning}", warning);
}

// Configure the HTTP request pipeline.
// OPS-2e: first, so the loopback listener answers only /eventHub and /healthz and
// redirects everything else to HTTPS. There is no UseHttpsRedirection: it would also
// redirect the Worker's loopback hub connection.
if (httpsSettings.Enabled)
    app.UseLanHttpsListeners(httpsSettings);
if (!app.Environment.IsDevelopment())
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
// D12: HSTS only in HTTPS mode (30 days, no includeSubDomains, no preload).
if (httpsSettings.Enabled)
    app.UseHsts();
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);

app.UseAuthentication();

// UI-4: Overview ("/") is the Administrator's page. An Operator or a Viewer who
// asks for it gets Live, before the page is authorized or drawn: no "no access"
// answer and no flash. A move inside the app is handled in Routes.razor.
app.Use(async (context, next) =>
{
    if ((HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method)) &&
        CampusGuard.Web.Navigation.NavigationModel.RedirectFor(context.Request.Path, context.User) is { } target)
    {
        context.Response.Redirect(target);
        return;
    }

    await next();
});

app.UseAuthorization();

// SEC-1 addition 4: while MustChangePassword is set, only the change-password
// page (and sign-in/out) is served.
app.UsePasswordChangeGate();

// After authentication and authorization (antiforgery tokens are bound to the user).
app.UseAntiforgery();

// Enforces the "login" policy attached to the login endpoint below.
app.UseRateLimiter();

// Exact evidence retrieval; mapping retains the existing authorization and filename policy.
app.MapFaceSnapshots();

app.MapPlateSnapshots();

// U20.2: serves only saved ANPR diagnostic crops from the worker's
// append-only shadow workspace. Strict filename validation prevents traversal.
// SEC-1 D14: the ANPR dataset and readiness tools are Admin-only.
app.MapGet("/anpr-dataset/crops/{name}", (
    string name,
    AnprDatasetReviewService dataset) =>
{
    string? path = dataset.ResolveCropPath(name);
    return path == null
        ? Results.NotFound()
        : Results.File(path, "image/jpeg", enableRangeProcessing: true);
}).RequireAuthorization(policy => policy.RequireRole("Admin"));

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
}).RequireAuthorization(policy => policy.RequireRole("Admin"));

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
}).RequireAuthorization(policy => policy.RequireRole("Admin"));

// SEC-1 3b: enrollment photo and evidence clips, limited to the account's
// control-room scope (Services/EvidenceAccess.cs).
app.MapEnrollmentPhotos();

// Serves event evidence clips (MP4) as inline media streams.
app.MapEvidenceClips();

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

app.MapPost("/login-endpoint", async (HttpContext httpContext, AccountSignIn accounts) =>
{
    var form = await httpContext.Request.ReadFormAsync();
    string username = form["username"].ToString().Trim();
    string password = form["password"].ToString();

    // Lockout, anti-enumeration, rehash and the sign-in policy check live in
    // AccountSignIn (SEC-1); every failure returns the same public message.
    var attempt = accounts.Verify(username, password);
    if (!attempt.Succeeded)
        return Results.Redirect("/login?error=" + attempt.Error);

    var user = attempt.User!;
    await httpContext.SignInAsync(
        CookieAuthenticationDefaults.AuthenticationScheme,
        AccountSession.CreatePrincipal(user),
        AccountSession.NewSignInProperties(DateTimeOffset.UtcNow));

    return Results.Redirect(user.MustChangePassword
        ? "/change-password"
        : CampusGuard.Web.Navigation.NavigationModel.LandingRoute(user.Role));
}).RequireRateLimiting("login").DisableAntiforgery();

// SEC-1: sign-out needs the antiforgery token of the signed-in user, so another
// site cannot sign users out. A request whose session is already gone (the
// cookie check just ended it) has nothing to protect and is simply redirected.
app.MapPost("/logout", async (
    HttpContext httpContext,
    Microsoft.AspNetCore.Antiforgery.IAntiforgery antiforgery,
    IFaceDatabase database,
    ILogger<Program> logger) =>
{
    string? signedIn = httpContext.User.Identity?.IsAuthenticated == true
        ? httpContext.User.Identity.Name
        : null;
    if (!string.IsNullOrEmpty(signedIn) && !await antiforgery.IsRequestValidAsync(httpContext))
    {
        logger.LogWarning("Sign-out for {Username} refused: missing or invalid antiforgery token.", signedIn);
        return Results.BadRequest();
    }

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
// OPS-2 D17: publisher-only (the Worker, by key); pages read LiveEventFeed instead.
app.MapEventPublisherHub();
// OPS-2: liveness probe for Start-CampusGuard.ps1 and monitoring. Anonymous, no details.
app.MapGet("/healthz", () => Results.Text("ok", "text/plain")).AllowAnonymous();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode()
    .RequireAuthorization();

// OPS-2: a failed background service, or a host that cannot start (port taken),
// ends with exit code 1, so the service manager's restart actions run. A stop
// someone asked for keeps exit code 0.
CampusGuard.Infrastructure.Hosting.HostFaultExitCode.Attach(app);
try
{
    app.Run();
}
catch (Exception ex)
{
    // The host has logged the failure and is disposed: report on stderr only.
    Console.Error.WriteLine($"CampusGuard Web stopped on a fatal error ({ex.GetType().Name}): {ex.Message}");
    Environment.ExitCode = CampusGuard.Infrastructure.Hosting.HostFaultExitCode.FaultExitCode;
}

// A refusal before the host exists: stderr for a console, the daily Web log for a
// service (which has no console), and exit code 1 for the service manager.
void RefuseToStart(string message)
{
    Console.Error.WriteLine(message);
    using var refusalLoggers = LoggerFactory.Create(logging => logging.AddProvider(new DailyFileLoggerProvider(
        diagnosticLogDirectory, "Web", DiagnosticLogPath.DefaultRetentionDays)));
    refusalLoggers.CreateLogger("CampusGuard.Web.Https").LogError("{Refusal}", message);
    Environment.ExitCode = CampusGuard.Infrastructure.Hosting.HostFaultExitCode.FaultExitCode;
}
