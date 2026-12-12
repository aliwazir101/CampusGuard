using System.Text.RegularExpressions;
using CampusGuard.Core.Application.Alerts;
using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Application.Persons;
using CampusGuard.Core.Application.Users;
using CampusGuard.Core.Domain.AI;
using CampusGuard.Core.Domain.Common;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;
using CampusGuard.Infrastructure.Persistence;
using CampusGuard.Web.Components.Pages;
using CampusGuard.Web.Components.UI;
using CampusGuard.Web.Configuration;
using CampusGuard.Web.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.HtmlRendering.Infrastructure;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.JSInterop;

namespace CampusGuard.Tests;

/// <summary>
/// UI-3 step 3: the Alerts page and its Rules and delivery view. Source
/// contracts (route, roles, commands, one place that reads the list, guarded
/// class names, a rule for every class), the shared EvidencePicture, and the
/// page rendered against a temporary database for each role.
/// </summary>
public class Ui3AlertsPageTests
{
    private const string GateA = "Gate A";
    private const string GateB = "Gate B";

    // ====================================================================
    // Source contracts
    // ====================================================================

    [Fact]
    public void ThePage_KeepsItsRouteItsRolesAndItsCommands()
    {
        string page = PageSource();

        Assert.Contains("@page \"/alerts\"", page);
        Assert.Contains("@rendermode InteractiveServer", page);
        Assert.Contains("@attribute [Authorize(Roles = \"Admin,Operator\")]", page);

        // The commands are sent exactly as before, with the account the database holds now.
        Assert.Contains("new AcknowledgeAlertCommand(alert.Id, actor.Username)", page);
        Assert.Contains("new SaveAlertRuleCommand(rule, actor.Username)", page);
        Assert.Contains("new SaveAlertRuleCommand(rule with { Enabled = !rule.Enabled }, actor.Username)", page);
        Assert.Contains("_canEditRules = (await ScopeService.GetAsync()).IsAdmin;", page);
        // Switching, opening the editor and saving each check the role again (the server refuses anyway).
        Assert.Equal(3, Count(page[page.IndexOf("@code {", StringComparison.Ordinal)..], "if (!_canEditRules"));

        // The second view has its own address; the page reads it from the query.
        Assert.Contains("[SupplyParameterFromQuery(Name = \"view\")]", page);
        Assert.Equal("/alerts?view=delivery", AlertsView.DeliveryHref);
    }

    [Fact]
    public void ThePage_ReadsItsListInOnePlace_AndNeverWhileRendering()
    {
        string page = PageSource();
        string markup = page[..page.IndexOf("@code {", StringComparison.Ordinal)];
        string code = page[page.IndexOf("@code {", StringComparison.Ordinal)..];

        Assert.DoesNotContain("Mediator.Send", markup);
        Assert.Single(Regex.Matches(code, @"new GetRecentAlertsQuery\(100, _ctx\.Scope\)"));
        Assert.Single(Regex.Matches(code, @"new GetNotificationsQuery\("));
        Assert.Single(Regex.Matches(code, @"new GetAlertEvidenceQuery\("));
        Assert.Contains("new GetAlertEvidenceQuery(alertId, (await ScopeService.GetAsync()).Scope)", code);

        // One timer, every 10 seconds; a load that is still running is not started twice.
        Assert.Single(Regex.Matches(code, @"new PeriodicTimer\(TimeSpan\.FromSeconds\(10\)\)"));
        Assert.Contains("if (_busy)", code);
        Assert.DoesNotContain("System.Threading.Timer", code);

        // The record behind the chosen alert is asked for once, not at every reload.
        Assert.Contains("if (_evidenceFor == alertId)", code);

        // The grouped sightings are read again only for another alert or a new count.
        string sightings = Source("CampusGuard.Web", "Components", "Common", "AlertObservationList.razor");
        Assert.Contains("_loadedAlert == Group.AlertId && _loadedCount == Group.ObservationCount", sightings);
    }

    [Fact]
    public void ThePage_IsBuiltFromTheSharedComponents_WithItsOwnGuardedClassNames()
    {
        string page = PageSource();

        foreach (string component in new[] { "PageHeader", "Panel", "FilterChips", "EmptyState", "StatusBadge", "SideDrawer", "EvidencePicture" })
            Assert.Contains("<" + component + " ", page);
        Assert.Equal(6, Count(page, "<FilterChips "));

        foreach (string name in ClassNames(page))
        {
            Assert.True(Regex.IsMatch(name, "^(alr|is)-[a-z0-9-]+$"), $"class \"{name}\"");
            foreach (string word in UiClassNameRules.RepaintedWords)
                Assert.False(name.Contains(word, StringComparison.Ordinal), $"\"{name}\" contains \"{word}\"");
        }

        Assert.DoesNotContain("<style", page);                              // styles live in Alerts.razor.css
        Assert.DoesNotContain("<img", page);                                // pictures go through EvidencePicture
        Assert.DoesNotContain("target=\"_blank\"", page);
        Assert.DoesNotMatch(@"<p[\s>]", page);                              // the older sheets grey every <p>
        Assert.DoesNotContain("<table", page);
        Assert.Equal(Count(page, "<svg "), Regex.Matches(page, @"<svg [^>]*aria-hidden=""true""").Count);
        Assert.DoesNotContain(page, c => c > 0x2000);                       // no emoji
        Assert.DoesNotContain("cg-alerts", page);
        Assert.DoesNotContain("u9-", page);
    }

    [Fact]
    public void ThePage_SaysEveryState_InWords()
    {
        string page = PageSource();

        Assert.Contains("AlertsView.LoadingLine", page);                    // loading
        Assert.Contains("AlertsView.NothingLoadedTitle", page);             // empty
        Assert.Contains("AlertsView.NoOpenTitle", page);
        Assert.Contains("AlertsView.FilteredEmptyTitle", page);
        Assert.Contains("The alerts could not be loaded. What is shown may be old.", page);   // error, with a way out
        Assert.Contains(">Try again</button>", page);
        Assert.Contains("AlertsView.RecordNotAvailable", page);             // missing, or outside the account's scope
        Assert.Contains("AlertsView.PictureExpired", page);                 // removed after its keeping time
        Assert.Contains("AlertsView.RulesReadOnlyLine", page);              // no permission

        // A failed reload keeps what was loaded: the list is not emptied.
        string code = page[page.IndexOf("@code {", StringComparison.Ordinal)..];
        string failure = code[code.IndexOf("Alerts: the list could not be loaded.", StringComparison.Ordinal)..];
        failure = failure[..failure.IndexOf("finally", StringComparison.Ordinal)];
        Assert.Contains("_loadFailed = true;", failure);
        Assert.DoesNotContain("_items", failure);

        // Decision b: no name and no time is claimed for an acknowledgement. Decision g: no promise about evidence.
        Assert.DoesNotContain("Acknowledged by", page);
        Assert.DoesNotContain("evidence preserved", page, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ScoresAndStoredValues_SitInsideTheAdministratorsBlock()
    {
        string page = PageSource();
        string markup = page[..page.IndexOf("@code {", StringComparison.Ordinal)];

        int gate = markup.IndexOf("@if (AlertsView.CanSeeAdminDetails(_ctx?.Role))", StringComparison.Ordinal);
        Assert.True(gate > 0);
        foreach (string label in new[] { "Match score", "Stored decision", "Alert number", "Stored level", "Stored source", "reading.AdminDetails" })
        {
            Assert.Equal(1, Count(markup, label));
            Assert.True(markup.IndexOf(label, StringComparison.Ordinal) > gate, label);
        }

        // Outside it the page speaks through the reader: never the stored message itself.
        Assert.DoesNotContain("Alert.Message", markup);
        Assert.DoesNotContain(".Similarity", markup);
    }

    [Fact]
    public void TheStylesheet_HasARuleForEveryClass_AndStylesButtonsUnderAParent()
    {
        string page = PageSource();
        string css = Regex.Replace(Source("CampusGuard.Web", "Components", "Pages", "Alerts.razor.css"), @"/\*.*?\*/", "", RegexOptions.Singleline);
        var styled = Regex.Matches(css, @"\.([a-zA-Z_][a-zA-Z0-9_-]*)").Select(m => m.Groups[1].Value).ToHashSet();
        var used = ClassNames(page).ToHashSet();

        Assert.Empty(used.Except(styled));
        Assert.Empty(styled.Except(used));

        // The older sheets size every input with (0,2,1): the field's rule names its label first.
        Assert.Contains(".alr-field .alr-input {", css);
        Assert.DoesNotMatch(@"(?m)^\.alr-input \{", css);

        // The older sheets round every button (0,2,1): a button's own rule names a parent first.
        foreach (Match rule in Regex.Matches(css, @"(?m)^([^{}@\r\n][^{}]*)\{"))
        foreach (string selector in rule.Groups[1].Value.Split(',').Select(s => s.Trim()).Where(s => s.Length > 0))
        foreach (string button in new[] { ".alr-btn", ".alr-item", ".alr-send", ".alr-more" })
            Assert.False(!selector.Contains(' ') && Regex.IsMatch(selector, "^" + Regex.Escape(button) + @"(?![a-z0-9-])"), $"\"{selector}\" has no parent.");

        // Focus is an outline with the focus token; the layout has its narrow form.
        Assert.True(Count(css, "outline: 3px solid var(--ui-focus)") >= 8);
        Assert.Contains("@media (max-width: 1100px)", css);
        Assert.Contains("@media (max-width: 640px)", css);
        Assert.Matches(@"\.alr-page \.alr-btn,\s*\.alr-acts \.alr-btn \{\s*min-height: var\(--ui-control\);", css);   // UI-T: the button height token
    }

    [Fact]
    public void TheScript_OnlyMovesToTheChosenAlert_OnANarrowScreen()
    {
        string script = Source("CampusGuard.Web", "Components", "Pages", "Alerts.razor.js");

        Assert.Contains("export function reveal(id)", script);
        Assert.Contains("(max-width: 1100px)", script);
        Assert.Contains("prefers-reduced-motion", script);
        Assert.DoesNotContain("fetch(", script);
        Assert.DoesNotContain("localStorage", script);
        Assert.DoesNotContain("innerHTML", script);
    }

    // ====================================================================
    // EvidencePicture
    // ====================================================================

    [Fact]
    public async Task EvidencePicture_ShowsLettersAndWords_UnderThePicture()
    {
        using var t = new PageHost(AccessControl.Admin);

        string none = await t.RenderAsync<EvidencePicture>(new()
        {
            [nameof(EvidencePicture.Letters)] = "RS",
            [nameof(EvidencePicture.Word)] = "No snapshot",
            [nameof(EvidencePicture.Tone)] = Tone.Danger
        });
        Assert.Contains("--uic-fill:var(--ui-tone-danger-fill)", none.Replace(" ", ""));
        Assert.Matches(@"<span class=""uic-pic-letters""[^>]*>RS</span>", none);
        Assert.Matches(@"<span class=""uic-pic-word""[^>]*>No snapshot</span>", none);
        Assert.DoesNotContain("<img", none);

        string picture = await t.RenderAsync<EvidencePicture>(new()
        {
            [nameof(EvidencePicture.Src)] = "/snapshots/match_1.jpg",
            [nameof(EvidencePicture.Alt)] = "Snapshot",
            [nameof(EvidencePicture.Letters)] = "RS",
            [nameof(EvidencePicture.Large)] = true
        });
        Assert.Contains("uic-pic is-large", picture);
        // Under the picture the box already says why it may be missing.
        Assert.Matches(@"<span class=""uic-pic-word""[^>]*>Picture not available</span>", picture);
        Assert.Matches(@"<img class=""uic-pic-img"" src=""/snapshots/match_1\.jpg"" alt=""Snapshot"" loading=""lazy""", picture);

        string plate = await t.RenderAsync<EvidencePicture>(new() { [nameof(EvidencePicture.Wide)] = true, [nameof(EvidencePicture.Letters)] = "AB1234" });
        Assert.Contains("is-wide", plate);
        Assert.Contains(">No picture</span>", plate);

        string script = Source("CampusGuard.Web", "Components", "UI", "EvidencePicture.razor.js");
        Assert.Contains("data-uic-missing", script);
        Assert.Contains("uic-pic-img", script);
        Assert.DoesNotContain("fetch(", script);
        Assert.Contains(".uic-pic-img[data-uic-missing]", Source("CampusGuard.Web", "Components", "UI", "EvidencePicture.razor.css"));
    }

    // ====================================================================
    // The page, rendered
    // ====================================================================

    [Fact]
    public async Task AnEmptyDatabase_ShowsTheHonestEmptyState()
    {
        using var t = new PageHost(AccessControl.Admin);

        string html = await t.RenderAsync<Alerts>();

        Assert.Contains(AlertsView.NothingLoadedTitle, html);
        Assert.Contains("No open alerts.", html);
        Assert.DoesNotContain("alr-item", html);
        Assert.DoesNotContain("could not be loaded", html);
        Assert.Contains(@"href=""/alerts?view=delivery""", html);
        Assert.Contains(">Rules and delivery</a>", html);
    }

    [Fact]
    public async Task AnAdministrator_SeesTheChosenAlert_ItsPictureAndTheStoredDetails()
    {
        using var t = new PageHost(AccessControl.Admin);
        int person = t.Person("Rashid Saleem");
        t.EnrolmentPhoto(person, "Rashid Saleem");      // UI-4b: the photo is asked for only when one is on file
        int sighting = t.Sighting(GateA, person, "match_20261209_rashid.jpg");
        t.Alert(GateA, $"Blacklist face detected: Rashid Saleem at {GateA}.", accessLogId: sighting);

        string html = await t.RenderAsync<Alerts>();
        var item = Assert.Single(AlertBoard.Read(await new GetRecentAlertsQueryHandler(t.Db).Handle(new GetRecentAlertsQuery(10), default)));

        // WATCH-1: a watchlist alert is marked (red outline and block, solid WATCHLIST pill).
        Assert.Single(Regex.Matches(html, @"<button type=""button"" class=""alr-item is-chosen\s+is-watchlist"""));
        Assert.Contains(@"aria-pressed=""true""", html);
        Assert.Matches($@"<h2 class=""alr-h""[^>]*>\s*{Regex.Escape(item.Reading.Title)}\s*<span class=""alr-watchmark""[^>]*>WATCHLIST</span>\s*</h2>", html);
        Assert.Contains("1 open", html);
        Assert.Contains("Not acknowledged", html);
        Assert.Contains("How sure is the system?", html);
        Assert.Contains("What happened", html);
        Assert.Contains("What to do now", html);
        Assert.Contains("Acknowledge", html);

        // The snapshot and the enrolled photo, each in a box that never looks broken.
        Assert.Contains(@"src=""/snapshots/match_20261209_rashid.jpg""", html);
        Assert.Contains($@"src=""/enrollment-photo/{person}""", html);
        Assert.Contains("Photo on record", html);

        Assert.Contains("Details for administrators", html);
        Assert.Contains("Match score", html);
        Assert.Contains("0.81.", html);
        Assert.Contains("Stored source", html);
    }

    [Fact]
    public async Task AnOperator_Acknowledges_ButSeesNoScoreAndNoStoredValues()
    {
        using var t = new PageHost(AccessControl.Operator, new UserScope(false, [GateA], [], "operator1"));
        int person = t.Person("Rashid Saleem");
        int sighting = t.Sighting(GateA, person, "match_20261209_rashid.jpg");
        t.Alert(GateA, $"Blacklist face detected: Rashid Saleem at {GateA}.", accessLogId: sighting);

        string html = await t.RenderAsync<Alerts>();

        Assert.Contains("alr-item is-chosen", html);
        Assert.Matches(@"<button type=""button"" class=""alr-btn is-go""[^>]*>\s*Acknowledge\s*</button>", html);
        Assert.Contains("How sure is the system?", html);
        Assert.DoesNotContain("Details for administrators", html);
        Assert.DoesNotContain("Match score", html);
        Assert.DoesNotContain("0.81", html);
        Assert.DoesNotContain("Stored", html);
        Assert.DoesNotContain("Blacklist face detected", html);            // the stored message is the administrators' detail
    }

    [Fact]
    public async Task APersonWithNoPhotoOnFile_GetsThePlaceholderAtOnce_AndNoPhotoIsRequested()
    {
        // UI-4b: the page used to ask /enrollment-photo/{id} anyway, got a 404 in the browser
        // console, and only then showed the placeholder.
        using var t = new PageHost(AccessControl.Admin);
        int person = t.Person("Rashid Saleem");
        t.Alert(GateA, $"Blacklist face detected: Rashid Saleem at {GateA}.",
            accessLogId: t.Sighting(GateA, person, "match_20261209_rashid.jpg"));

        string html = await t.RenderAsync<Alerts>();

        Assert.Contains("Photo on record", html);
        Assert.DoesNotContain("/enrollment-photo/", html);
        Assert.Matches($@"<span class=""uic-pic-word""[^>]*>{AlertsView.NoPhotoOnRecord}</span>", html);
        Assert.Contains(@"src=""/snapshots/match_20261209_rashid.jpg""", html);     // the sighting's own picture still loads
    }

    [Fact]
    public async Task AScopedOperator_NeverSeesAnAlertFromAnotherCamera()
    {
        using var t = new PageHost(AccessControl.Operator, new UserScope(false, [GateA], [], "operator1"));
        int person = t.Person("Bilal Khan");
        t.Alert(GateB, $"Blacklist face detected: Bilal Khan at {GateB}.", accessLogId: t.Sighting(GateB, person, "match_b.jpg"));
        t.Alert("Worker", "Worker heartbeat is stale. [health:WorkerStale:worker:20261209T101500Z]");   // campus-wide: Main Control Room only

        string html = await t.RenderAsync<Alerts>();

        Assert.DoesNotContain("alr-item", html);
        Assert.DoesNotContain("Bilal", html);
        Assert.DoesNotContain("match_b.jpg", html);
        Assert.DoesNotContain("heartbeat", html);
        Assert.Contains(AlertsView.NothingLoadedTitle, html);
    }

    [Fact]
    public async Task AnAcknowledgedAlert_IsNotOpen_AndOffersNoAcknowledgeButton()
    {
        using var t = new PageHost(AccessControl.Admin);
        int alert = t.Alert(GateA, $"Blacklist face detected: Rashid Saleem at {GateA}.", accessLogId: t.Sighting(GateA, t.Person("Rashid Saleem")));
        Assert.True(t.Db.AcknowledgeAlert(alert));

        string html = await t.RenderAsync<Alerts>();

        // The default filter is "not acknowledged": the list is empty, and it says so.
        Assert.Contains("No open alerts.", html);
        Assert.DoesNotContain("alr-item", html);
        Assert.DoesNotContain("alr-btn is-go", html);
    }

    [Fact]
    public async Task TheDeliveryView_IsReadOnlyForAnOperator_AndEditableForAnAdministrator()
    {
        using var admin = new PageHost(AccessControl.Admin, view: "delivery");
        admin.Db.SaveAlertRule(new AlertRule { RuleKey = "BlacklistFace", DisplayName = "Blacklist face", Enabled = true, Recipients = "guard@example.org", CooldownMinutes = 10 });
        admin.Db.SaveAlertRule(new AlertRule { RuleKey = "CameraOffline", DisplayName = "Camera offline", Enabled = false, CooldownMinutes = 30, ThresholdMinutes = 5 });
        admin.Db.SaveNotification(new NotificationRecord { RuleKey = "BlacklistFace", Subject = $"Blacklist face at {GateA}", Channel = "Email", Status = "Failed", Error = "The mail server refused the sign-in." });

        string html = await admin.RenderAsync<Alerts>();

        Assert.Contains(">Rules and delivery</h1>", html);
        Assert.Contains(AlertsView.RuleName("BlacklistFace"), html);
        Assert.Contains("guard@example.org", html);
        Assert.Contains("Alert after", html);
        Assert.Contains(">Edit</button>", html);
        Assert.Contains("Turn off", html);
        Assert.Contains("Turn on", html);
        Assert.DoesNotContain(AlertsView.RulesReadOnlyLine, html);
        Assert.Contains("alr-send", html);
        Assert.Contains("Failed", html);
        Assert.Contains(AlertsView.NoRetryLine, html);
        Assert.DoesNotContain("alr-cols", html);                            // the alert list belongs to the other view

        using var op = new PageHost(AccessControl.Operator, new UserScope(false, [GateA], [], "operator1"), view: "delivery");
        op.Db.SaveAlertRule(new AlertRule { RuleKey = "BlacklistFace", DisplayName = "Blacklist face", Enabled = true, Recipients = "guard@example.org", CooldownMinutes = 10 });

        string read = await op.RenderAsync<Alerts>();

        Assert.Contains(AlertsView.RulesReadOnlyLine, read);
        Assert.Contains(AlertsView.RuleName("BlacklistFace"), read);
        Assert.DoesNotContain(">Edit</button>", read);
        Assert.DoesNotContain("Turn off", read);
    }

    // ---- helpers -------------------------------------------------------

    /// <summary>A temporary SQLite database, the real query handlers, and one signed-in account.</summary>
    private sealed class PageHost : IDisposable
    {
        private readonly string _path = TestTempRoot.NewPath("ui3-alerts-page", ".db");
        private readonly string _data = TestTempRoot.NewDirectory("ui3-alerts-data");   // UI-4b: its Enroll folder
        private readonly ServiceProvider _services;

        public SqliteFaceDatabase Db { get; }

        public PageHost(string role, UserScope? scope = null, string? view = null)
        {
            Db = new SqliteFaceDatabase(NullLogger<SqliteFaceDatabase>.Instance, _path);
            Db.SaveCamera(new CameraDevice { Name = GateA, Source = "verify-no-camera", Enabled = true, Purpose = "Face" });
            Db.SaveCamera(new CameraDevice { Name = GateB, Source = "verify-no-camera", Enabled = true, Purpose = "Face" });

            var services = new ServiceCollection();
            services.AddLogging();
            services.AddSingleton<IJSRuntime>(new NoScript());
            services.AddSingleton<IFaceDatabase>(Db);
            services.AddSingleton(Options.Create(new DashboardSettings { DatabasePath = Path.Combine(_data, "Data", "facerec.db") }));
            services.AddSingleton<IMediator>(new PageMediator(Db, scope ?? UserScope.Unscoped));
            services.AddSingleton<ICurrentActor>(new PageActor(role));
            services.AddSingleton<AuthenticationStateProvider, SignedOutState>();
            services.AddSingleton<NavigationManager>(new PageAddress("http://localhost/alerts" + (view == null ? "" : "?view=" + view)));
            services.AddSupplyValueFromQueryProvider();
            services.AddSingleton<CurrentUserScopeService>();
            services.AddSingleton<OpenAlertCounter>();
            _services = services.BuildServiceProvider();
        }

        public int Person(string name) =>
            Db.SavePerson(new Person { Name = name, RegistrationNo = "REG-" + name.Length, PersonType = "Visitor" });

        /// <summary>A stand-in enrolment photo (a few bytes, no picture) in the person's folder.</summary>
        public void EnrolmentPhoto(int personId, string name)
        {
            string folder = Path.Combine(_data, "Enroll", EnrollmentFolderIdentity.Build(personId, name, "Normal"));
            Directory.CreateDirectory(folder);
            File.WriteAllBytes(Path.Combine(folder, "photo1.jpg"), [0xFF, 0xD8, 0xFF, 0xD9]);
        }

        public int Sighting(string camera, int? personId, string? snapshot = null) =>
            Db.SaveAccessLog(new AccessLog
            {
                TimestampUtc = DateTime.UtcNow, PersonId = personId, CameraId = camera, Similarity = 0.81, IsMatch = personId.HasValue,
                Direction = "Entry", Decision = "Reject", Category = personId.HasValue ? PersonCategory.Blacklist : "Unknown",
                EventClassification = EventClassification.Observation, VerificationLevel = VerificationLevel.Unverified,
                SnapshotFile = snapshot
            });

        public int Alert(string source, string message, int? accessLogId = null) =>
            Db.SaveAlert(new Alert
            {
                TimestampUtc = DateTime.UtcNow, AlertSource = source, Message = message, AlertLevel = "High", AccessLogId = accessLogId
            });

        public async Task<string> RenderAsync<TComponent>(Dictionary<string, object?>? parameters = null)
            where TComponent : IComponent
        {
            await using var renderer = new PageRenderer(_services, _services.GetRequiredService<ILoggerFactory>());
            return await renderer.Dispatcher.InvokeAsync(async () =>
            {
                var root = renderer.BeginRenderingComponent(
                    typeof(TComponent), parameters == null ? ParameterView.Empty : ParameterView.FromDictionary(parameters));
                await root.QuiescenceTask;
                return root.ToHtmlString();
            });
        }

        public void Dispose()
        {
            _services.Dispose();
            Db.Dispose();
            TestTempRoot.TryDelete(_path);
            TestTempRoot.TryDelete(_data);
        }
    }

    /// <summary>
    /// The page is an interactive page; here it is rendered once, to HTML, the way the
    /// server prerenders it. The stock HtmlRenderer refuses a page with a render mode.
    /// </summary>
    private sealed class PageRenderer(IServiceProvider services, ILoggerFactory loggers) : StaticHtmlRenderer(services, loggers)
    {
        protected override IComponent ResolveComponentForRenderMode(
            Type componentType, int? parentComponentId, IComponentActivator componentActivator, IComponentRenderMode renderMode) =>
            componentActivator.CreateInstance(componentType);
    }

    /// <summary>The page's read requests, answered by the real handlers. A command here is a test's mistake.</summary>
    private sealed class PageMediator(IFaceDatabase db, UserScope scope) : IMediator
    {
        public async Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default) =>
            request switch
            {
                GetUserScopeQuery => (TResponse)(object)scope,
                GetRecentAlertsQuery query => (TResponse)(object)await new GetRecentAlertsQueryHandler(db).Handle(query, cancellationToken),
                GetNotificationsQuery query => (TResponse)(object)await new GetNotificationsQueryHandler(db).Handle(query, cancellationToken),
                GetAlertRulesQuery query => (TResponse)(object)await new GetAlertRulesQueryHandler(db).Handle(query, cancellationToken),
                GetAlertEvidenceQuery query => (TResponse)(object)(await new GetAlertEvidenceQueryHandler(db).Handle(query, cancellationToken))!,
                GetAlertObservationsQuery query => (TResponse)(object)await new GetAlertObservationsQueryHandler(db).Handle(query, cancellationToken),
                _ => throw new InvalidOperationException("Unexpected request in a render test: " + request.GetType().Name)
            };
    }

    private sealed class PageActor(string role) : ICurrentActor
    {
        public Task<CurrentActor> GetAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new CurrentActor("ui3." + role.ToLowerInvariant(), role));
    }

    private sealed class SignedOutState : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync() =>
            Task.FromResult(new AuthenticationState(new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity())));
    }

    private sealed class PageAddress : NavigationManager
    {
        public PageAddress(string address) => Initialize("http://localhost/", address);
    }

    /// <summary>Static rendering never calls into the browser.</summary>
    private sealed class NoScript : IJSRuntime
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) =>
            throw new InvalidOperationException("No browser in a render test.");

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) =>
            throw new InvalidOperationException("No browser in a render test.");
    }

    /// <summary>Class names in the page's markup; <c>@(flag ? "is-x" : "")</c> reads as <c>is-x</c>.</summary>
    private static IEnumerable<string> ClassNames(string page)
    {
        string flat = Regex.Replace(page, @"@\([^()]* \? ""([a-z0-9-]*)"" : """"\)", "$1");
        return Regex.Matches(flat, @"class=""([^""]*)""")
            .SelectMany(m => m.Groups[1].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Distinct();
    }

    private static string PageSource() => Source("CampusGuard.Web", "Components", "Pages", "Alerts.razor");

    private static int Count(string text, string part)
    {
        int count = 0;
        for (int at = text.IndexOf(part, StringComparison.Ordinal); at >= 0;
             at = text.IndexOf(part, at + part.Length, StringComparison.Ordinal))
            count++;
        return count;
    }

    private static string Source(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "CampusGuard.slnx")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return File.ReadAllText(Path.Combine([dir!.FullName, .. parts]));
    }
}
