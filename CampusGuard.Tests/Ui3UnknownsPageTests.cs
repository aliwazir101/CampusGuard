using System.Text.RegularExpressions;
using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Application.Persons.Queries;
using CampusGuard.Core.Application.Unknowns;
using CampusGuard.Core.Application.Unknowns.Commands;
using CampusGuard.Core.Application.Unknowns.Queries;
using CampusGuard.Core.Application.Users;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;
using CampusGuard.Infrastructure.Persistence;
using CampusGuard.Web.Components.Pages;
using CampusGuard.Web.Configuration;
using CampusGuard.Web.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.HtmlRendering.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.JSInterop;

namespace CampusGuard.Tests;

/// <summary>
/// UI-3 step 5: the Unknown faces page and its second view. Source contracts
/// (route, the commands, one place that reads the list, guarded class names, a
/// rule for every class) and the page rendered against a temporary database
/// and a temporary snapshot folder for each role.
/// </summary>
public class Ui3UnknownsPageTests
{
    private const string GateA = "Gate A [Group: Gates | Bldg: Main Block]";
    private const string GateB = "Gate B";

    // ====================================================================
    // Source contracts
    // ====================================================================

    [Fact]
    public void ThePage_KeepsItsRoute_AndSendsTheSameCommands()
    {
        string page = PageSource();

        Assert.Contains("@page \"/unknowns\"", page);
        Assert.Contains("@rendermode InteractiveServer", page);
        // Any signed-in role opens it; a Viewer reads only (the layout requires a sign-in).
        Assert.DoesNotContain("[Authorize(Roles", page);

        Assert.Contains("new DismissUnknownCommand(id, (note ?? \"\").Trim(), _ctx.Username)", page);
        Assert.Contains("new FlagUnknownCommand(id, (note ?? \"\").Trim(), _ctx.Username)", page);
        Assert.Contains("new UnflagUnknownCommand(id, _ctx.Username)", page);
        Assert.Contains("new ReopenUnknownCommand(id, _ctx.Username)", page);
        Assert.Contains("new MarkUnknownEnrolledCommand(record.Id, person.Id, _ctx.Username)", page);
        Assert.Contains("new SearchPersonsQuery(text, 6, _ctx.Scope)", page);

        // Every decision checks the role first (the server refuses anyway).
        string code = page[page.IndexOf("@code {", StringComparison.Ordinal)..];
        Assert.Equal(3, Count(code, "!UnknownsView.CanDecide(_ctx.Role)"));

        Assert.Contains("[SupplyParameterFromQuery(Name = \"view\")]", page);
        Assert.Equal("/unknowns?view=files", UnknownsView.FilesHref);
    }

    [Fact]
    public void ThePage_ReadsItsListInOnePlace_AndNeverWhileRendering()
    {
        string page = PageSource();
        string markup = page[..page.IndexOf("@code {", StringComparison.Ordinal)];
        string code = page[page.IndexOf("@code {", StringComparison.Ordinal)..];

        Assert.DoesNotContain("Mediator.Send", markup);
        Assert.DoesNotContain("File.Exists", markup);
        Assert.DoesNotContain("Repo.", markup);
        Assert.Single(Regex.Matches(code, @"new GetUnknownReviewQueueQuery\(_ctx\.Scope\)"));

        // One timer, every 10 seconds (it was 5); a load that is running is followed by one more, not doubled.
        Assert.Single(Regex.Matches(code, @"new PeriodicTimer\(TimeSpan\.FromSeconds\(10\)\)"));
        Assert.Contains("_loadAgain = true;", code);

        // The folder is listed for an administrator only, and not at the 10-second reload.
        Assert.Single(Regex.Matches(code, @"Repo\.GetUnknownSnapshots\(300\)"));
        Assert.Contains("if (!UnknownsView.CanSeeFiles(_ctx.Role))", code);
        Assert.Contains("await LoadAsync(withFiles: false);\n                    StateHasChanged();", code.Replace("\r\n", "\n"));

        // The disk is asked about the chosen face only, when the choice changes.
        Assert.Equal(2, Count(code, "File.Exists("));
        Assert.Contains("if (key == _filesCheckedFor)", code);

        // A failed reload keeps what was loaded.
        string failure = code[code.IndexOf("Unknown faces: the list could not be loaded.", StringComparison.Ordinal)..];
        failure = failure[..failure.IndexOf("finally", StringComparison.Ordinal)];
        Assert.Contains("_loadFailed = true;", failure);
        Assert.DoesNotContain("_records", failure);
    }

    [Fact]
    public void ThePage_IsBuiltFromTheSharedComponents_WithItsOwnGuardedClassNames()
    {
        string page = PageSource();

        foreach (string component in new[] { "PageHeader", "FilterChips", "EmptyState", "EvidencePicture" })
            Assert.Contains("<" + component + " ", page);

        foreach (string name in ClassNames(page))
        {
            Assert.True(Regex.IsMatch(name, "^(unk|is)-[a-z0-9-]+$"), $"class \"{name}\"");
            foreach (string word in UiClassNameRules.RepaintedWords)
                Assert.False(name.Contains(word, StringComparison.Ordinal), $"\"{name}\" contains \"{word}\"");
        }

        Assert.DoesNotContain("<style", page);                              // styles live in Unknowns.razor.css
        Assert.DoesNotContain("<img", page);                                // pictures go through EvidencePicture
        Assert.DoesNotContain("target=\"_blank\"", page);
        Assert.DoesNotMatch(@"<p[\s>]", page);                              // the older sheets grey every <p>
        Assert.DoesNotContain("<table", page);
        Assert.Equal(Count(page, "<svg "), Regex.Matches(page, @"<svg [^>]*aria-hidden=""true""").Count);
        Assert.DoesNotContain(page, c => c > 0x2000);                       // no emoji
        Assert.DoesNotContain("uk-", page.Replace("unk-", ""));             // the old page's classes are gone
        Assert.DoesNotContain("NavigationManager", page);                   // links are links now, not button clicks
    }

    [Fact]
    public void ThePage_SaysEveryState_InWords()
    {
        string page = PageSource();

        Assert.Contains("UnknownsView.LoadingLine", page);                  // loading
        Assert.Contains("UnknownsView.EmptyTitle(", page);                  // empty
        Assert.Contains("UnknownsView.LoadFailedLine", page);               // error, with a way out
        Assert.Contains(">Try again</button>", page);
        Assert.Contains("UnknownsView.ReadOnlyLine", page);                 // no permission (a Viewer)
        Assert.Contains("UnknownsView.FilesAdminOnlyLine", page);
        Assert.Contains("UnknownsView.SnapshotExpiredLine", page);          // removed after its keeping time
        Assert.Contains("UnknownsView.NoSnapshotLine", page);

        // Decision d: the count, the last time and the order appear only when the data has them.
        Assert.Contains("_showSeen = UnknownBoard.HasRepeatSightings(_records);", page);
        Assert.Equal(1, Count(page, "UnknownsView.OrderChips"));
        Assert.Contains("@if (_showSeen)", page);

        // Decision j and g: no promise about evidence.
        Assert.DoesNotContain("evidence preserved", page, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("keeps this snapshot", page, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TheStylesheet_HasARuleForEveryClass_AndStylesButtonsUnderAParent()
    {
        string page = PageSource();
        string css = Regex.Replace(Source("CampusGuard.Web", "Components", "Pages", "Unknowns.razor.css"), @"/\*.*?\*/", "", RegexOptions.Singleline);
        var styled = Regex.Matches(css, @"\.([a-zA-Z_][a-zA-Z0-9_-]*)").Select(m => m.Groups[1].Value).ToHashSet();
        var used = ClassNames(page).ToHashSet();

        Assert.Empty(used.Except(styled));
        // One shared class is sized from here: the picture box, when it shows the whole frame.
        Assert.Equal(new[] { "uic-pic" }, styled.Except(used));

        // The older sheets round every button (0,2,1): a button's own rule names a parent first.
        foreach (Match rule in Regex.Matches(css, @"(?m)^([^{}@\r\n][^{}]*)\{"))
        foreach (string selector in rule.Groups[1].Value.Split(',').Select(s => s.Trim()).Where(s => s.Length > 0))
        foreach (string button in new[] { ".unk-btn", ".unk-tile-open", ".unk-who", ".unk-act", ".unk-more" })
            Assert.False(!selector.Contains(' ') && Regex.IsMatch(selector, "^" + Regex.Escape(button) + @"(?![a-z0-9-])"), $"\"{selector}\" has no parent.");

        Assert.True(Count(css, "outline: 3px solid var(--ui-focus)") >= 8);
        Assert.Contains("@media (max-width: 1100px)", css);
        Assert.Contains("@media (max-width: 640px)", css);
        Assert.Matches(@"\.unk-page \.unk-btn \{\s*min-height: var\(--ui-control\);", css);   // UI-T: the button height token
        // The older sheets size every input with (0,2,1): the field's rule names its label first.
        Assert.Contains(".unk-field .unk-input {", css);
        Assert.DoesNotMatch(@"(?m)^\.unk-input \{", css);
        Assert.Matches(@"\.unk-tick \{[^}]*width: var\(--ui-control\);\s*height: var\(--ui-control\);", css);      // the tick is a target as high as a button

        string script = Source("CampusGuard.Web", "Components", "Pages", "Unknowns.razor.js");
        Assert.Contains("export function reveal(id)", script);
        Assert.DoesNotContain("fetch(", script);
        Assert.DoesNotContain("localStorage", script);
    }

    // ====================================================================
    // The page, rendered
    // ====================================================================

    [Fact]
    public async Task AnEmptyDatabase_ShowsTheHonestEmptyState()
    {
        using var t = new PageHost(AccessControl.Admin);

        string html = await t.RenderAsync();

        Assert.Contains("No unknown faces waiting.", html);
        Assert.Contains("New ones appear here as cameras see them.", html);
        Assert.Contains(UnknownsView.ChooseTitle, html);
        Assert.DoesNotContain("unk-tile", html);
        Assert.DoesNotContain("could not be loaded", html);
        Assert.DoesNotContain(UnknownsView.ReadOnlyLine, html);
    }

    [Fact]
    public async Task AnOperator_SeesTheGallery_TheChosenFace_AndItsActions()
    {
        using var t = new PageHost(AccessControl.Operator, new UserScope(false, [GateA], [], "operator1"));
        int first = t.Face(GateA, "unknown_a1.jpg", onDisk: true);
        t.Face(GateA, "unknown_a2.jpg", onDisk: true);
        int other = t.Face(GateB, "unknown_b1.jpg", onDisk: true);        // another control room's camera

        string html = await t.RenderAsync();

        // Two tiles, newest first; the first is chosen. The other camera's face is never sent.
        Assert.Equal(2, Regex.Matches(html, @"<li class=""unk-tile[^""]*""").Count);
        Assert.Single(Regex.Matches(html, @"<li class=""unk-tile is-chosen\s*"""));
        Assert.DoesNotContain("unknown_b1.jpg", html);
        Assert.DoesNotContain("Gate B", html);
        Assert.Contains("Gate A", html);
        Assert.DoesNotContain("[Group:", html.Replace("value=\"" + GateA + "\"", ""));      // the display name, never the stored name (but the camera choice keeps it as its value)

        // Status chips with counts, and no "Seen" order: every record is one sighting.
        Assert.Matches(@"To review</span>\s*<span class=""uic-pick-n""[^>]*>2</span>", html);
        Assert.DoesNotContain("Seen most often", html);
        Assert.DoesNotContain("Seen once", html);

        // The chosen face: every action of a face to review, each with its line.
        foreach (string label in new[] { UnknownBoard.EnrolNewLabel, UnknownBoard.LinkLabel, UnknownBoard.FlagLabel, UnknownBoard.DismissLabel })
            Assert.Contains(">" + label + "</span>", StripScope(html));
        Assert.Contains("unknownId=", html);
        Assert.Contains(UnknownsView.NoteLabel, html);
        Assert.Contains(">Compare face</a>", StripScope(html));
        Assert.Contains("unk-tick-box", html);

        // An Operator gets no template button and no second view.
        Assert.DoesNotContain("Add as template", html);
        Assert.DoesNotContain(UnknownsView.FilesTitle, html);
        Assert.DoesNotContain(UnknownsView.ReadOnlyLine, html);
        Assert.True(first > 0 && other > 0);
    }

    [Fact]
    public async Task AViewer_ReadsOnly()
    {
        using var t = new PageHost(AccessControl.Viewer, new UserScope(false, [GateA], [], "viewer1"));
        t.Face(GateA, "unknown_a1.jpg", onDisk: true);

        string html = await t.RenderAsync();

        Assert.Contains(UnknownsView.ReadOnlyLine, html);
        Assert.Contains("unk-tile", html);
        Assert.DoesNotContain("unk-tick", html);
        Assert.DoesNotContain("unk-todo", html);
        Assert.DoesNotContain(">" + UnknownBoard.DismissLabel + "<", html);
        Assert.DoesNotContain(UnknownBoard.FlagLabel, html);
        Assert.DoesNotContain(UnknownsView.NoteLabel, html);
        Assert.DoesNotContain("Compare face", html);                       // the People page refuses a Viewer
        Assert.Contains(">Camera matches</a>", StripScope(html));
        Assert.DoesNotContain("Add as template", html);
    }

    [Fact]
    public async Task AnAdministrator_SeesTheTemplateButton_AndTheSecondViewsButtonWithItsCount()
    {
        using var t = new PageHost(AccessControl.Admin);
        t.Face(GateA, "unknown_a1.jpg", onDisk: true);
        t.LooseFile("unknown_old_1.jpg");
        t.LooseFile("unknown_old_2.jpg");
        t.LooseFile("unknown_full_a1.jpg");                                // the whole frame of record a1

        string html = await t.RenderAsync();

        Assert.Contains("Add as template", html);
        Assert.Contains(@"href=""/unknowns?view=files""", html);
        Assert.Contains("Snapshot files with no record (2)", html);
        // The whole frame is on disk, so the page offers to show it.
        Assert.Contains(">Whole frame</button>", StripScope(html));
    }

    [Fact]
    public async Task WithoutTheFileOnDisk_NothingThatNeedsTheFileIsOffered()
    {
        using var t = new PageHost(AccessControl.Admin);
        t.Face(GateA, "unknown_gone.jpg", onDisk: false);

        string html = await t.RenderAsync();

        Assert.DoesNotContain(UnknownBoard.EnrolNewLabel, html);
        Assert.DoesNotContain("Add as template", html);
        Assert.DoesNotContain("Compare face", html);
        Assert.DoesNotContain("Whole frame", html);
        // The decisions that need no file stay.
        Assert.Contains(UnknownBoard.LinkLabel, html);
        Assert.Contains(UnknownBoard.FlagLabel, html);
        Assert.Contains(UnknownBoard.DismissLabel, html);
    }

    [Fact]
    public async Task AFlaggedFace_OffersTheIncidentForItsCamera_AndStillEnrolment()
    {
        using var t = new PageHost(AccessControl.Operator, new UserScope(false, [GateA], [], "operator1"));
        int id = t.Face(GateA, "unknown_a1.jpg", onDisk: true);
        await new FlagUnknownCommandHandler(t.Db).Handle(new FlagUnknownCommand(id, "Tried two doors", "guard1"), default);

        // The page opens on "To review": the flagged face is counted on its chip, not shown.
        string review = await t.RenderAsync();
        Assert.DoesNotContain("unk-tile", review);
        Assert.Matches(@"Flagged</span>\s*<span class=""uic-pick-n""[^>]*>1</span>", review);

        var flagged = (await new GetUnknownReviewQueueQueryHandler(t.Db).Handle(new GetUnknownReviewQueueQuery(), default)).Single();
        var actions = UnknownBoard.Actions(flagged, canDecide: true, hasSnapshot: true);
        Assert.Equal(UnknownActionKind.CreateIncident, actions[0].Kind);
        Assert.Equal("/incidents?cameraId=" + Uri.EscapeDataString(GateA), UnknownsView.HrefOf(actions[0], flagged));
        Assert.Contains(actions, a => a.Kind == UnknownActionKind.EnrolNew && !a.IsMain);
        Assert.Contains("Flagged by guard1", UnknownBoard.DecisionLine(flagged, DateTime.Now));
        Assert.EndsWith("Note: Tried two doors", UnknownBoard.DecisionLine(flagged, DateTime.Now));
    }

    [Fact]
    public async Task TheSecondView_IsForAnAdministrator_AndListsOnlyFilesWithNoRecord()
    {
        using var admin = new PageHost(AccessControl.Admin, view: "files");
        admin.Face(GateA, "unknown_a1.jpg", onDisk: true);
        admin.LooseFile("unknown_old_1.jpg");

        string html = await admin.RenderAsync();

        Assert.Contains(">Snapshot files with no record</h1>", StripScope(html));
        Assert.Single(Regex.Matches(html, @"<li class=""unk-file"""));
        Assert.Contains("unknown_old_1.jpg", html);
        Assert.DoesNotContain("unknown_a1.jpg", html);
        Assert.Contains(@"href=""/persons?tab=gallery&amp;enroll=unknown_old_1.jpg""", html);
        Assert.Contains(@"href=""/persons?tab=compare&amp;prefill=unknown_old_1.jpg""", html);
        Assert.Contains("Back to unknown faces", html);
        Assert.DoesNotContain("unk-cols", html);

        // An Operator who types the address gets a calm line, and no file name.
        using var op = new PageHost(AccessControl.Operator, new UserScope(false, [GateA], [], "operator1"), view: "files");
        op.LooseFile("unknown_old_1.jpg");

        string refused = await op.RenderAsync();

        Assert.Contains(UnknownsView.FilesAdminOnlyLine, refused);
        Assert.DoesNotContain("unknown_old_1.jpg", refused);
        Assert.DoesNotContain("unk-file", refused);
    }

    // UI-4 (small fix 3): a whole frame whose face crop has no record is listed, and marked.
    [Fact]
    public async Task TheSecondView_ListsAWholeFrameWhoseFaceHasNoRecord_MarkedWholeFrame()
    {
        using var admin = new PageHost(AccessControl.Admin, view: "files");
        admin.Face(GateA, "unknown_a1.jpg", onDisk: true);
        admin.LooseFile("unknown_full_a1.jpg");                            // the whole frame of record a1: that record's picture
        admin.LooseFile("unknown_old_1.jpg");                              // a face crop with no record
        admin.LooseFile("unknown_full_lost.jpg");                          // a whole frame; its face crop has no record

        string html = StripScope(await admin.RenderAsync());

        Assert.Equal(2, Regex.Matches(html, "<li class=\"unk-file\"").Count);
        Assert.Contains("unknown_full_lost.jpg", html);
        Assert.DoesNotContain("unknown_full_a1.jpg", html);

        // Only the whole frame carries the mark; both files keep the two actions.
        Assert.Single(Regex.Matches(html, ">Whole frame<"));
        string frame = html[html.IndexOf("unknown_full_lost.jpg", StringComparison.Ordinal)..];
        Assert.Contains("href=\"/persons?tab=gallery&amp;enroll=unknown_full_lost.jpg\"", html);
        Assert.Contains("href=\"/persons?tab=compare&amp;prefill=unknown_full_lost.jpg\"", html);
        Assert.Contains(">Enrol</a>", frame);
        Assert.Contains(">Compare face</a>", frame);

        // The button on the main view counts it too.
        using var main = new PageHost(AccessControl.Admin);
        main.LooseFile("unknown_old_1.jpg");
        main.LooseFile("unknown_full_lost.jpg");
        Assert.Contains("Snapshot files with no record (2)", await main.RenderAsync());
    }

    // ---- helpers -------------------------------------------------------

    /// <summary>A temporary database and snapshot folder, the real query handlers, and one signed-in account.</summary>
    private sealed class PageHost : IDisposable
    {
        private readonly string _folder = TestTempRoot.NewDirectory("ui3-unknowns-page");
        private readonly ServiceProvider _services;

        public SqliteFaceDatabase Db { get; }

        public PageHost(string role, UserScope? scope = null, string? view = null)
        {
            string database = Path.Combine(_folder, "facerec.db");
            Directory.CreateDirectory(Path.Combine(_folder, "unknown"));
            Db = new SqliteFaceDatabase(NullLogger<SqliteFaceDatabase>.Instance, database);
            Db.SaveCamera(new CameraDevice { Name = GateA, Source = "verify-no-camera", Enabled = true, Purpose = "Face" });
            Db.SaveCamera(new CameraDevice { Name = GateB, Source = "verify-no-camera", Enabled = true, Purpose = "Face" });

            var settings = Options.Create(new DashboardSettings { DatabasePath = database });
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddSingleton<IJSRuntime>(new NoScript());
            services.AddSingleton<IMediator>(new PageMediator(Db, scope ?? UserScope.Unscoped));
            services.AddSingleton<ICurrentActor>(new PageActor(role));
            services.AddSingleton<AuthenticationStateProvider, SignedOutState>();
            services.AddSingleton<NavigationManager>(new PageAddress("http://localhost/unknowns" + (view == null ? "" : "?view=" + view)));
            services.AddSupplyValueFromQueryProvider();
            services.AddSingleton<CurrentUserScopeService>();
            services.AddSingleton(settings);
            services.AddSingleton(new EventsRepository(settings));
            _services = services.BuildServiceProvider();
        }

        private int _minutes = 60;

        /// <summary>A face to review; each one is newer than the one before. The file is text, never a picture.</summary>
        public int Face(string camera, string snapshot, bool onDisk)
        {
            DateTime seen = DateTime.UtcNow.AddMinutes(-(_minutes -= 5));
            if (onDisk)
                LooseFile(snapshot);
            return Db.SaveUnknownPerson(new UnknownPerson { FirstSeenUtc = seen, LastSeenUtc = seen, BestSnapshotFile = snapshot, CameraId = camera });
        }

        public void LooseFile(string name) => File.WriteAllText(Path.Combine(_folder, "unknown", name), "not a picture");

        public async Task<string> RenderAsync()
        {
            await using var renderer = new PageRenderer(_services, _services.GetRequiredService<ILoggerFactory>());
            return await renderer.Dispatcher.InvokeAsync(async () =>
            {
                var root = renderer.BeginRenderingComponent(typeof(Unknowns), ParameterView.Empty);
                await root.QuiescenceTask;
                return root.ToHtmlString();
            });
        }

        public void Dispose()
        {
            _services.Dispose();
            Db.Dispose();
            TestTempRoot.TryDelete(_folder);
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
                GetUnknownReviewQueueQuery query => (TResponse)(object)await new GetUnknownReviewQueueQueryHandler(db).Handle(query, cancellationToken),
                SearchPersonsQuery query => (TResponse)(object)await new SearchPersonsQueryHandler(db).Handle(query, cancellationToken),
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

    /// <summary>The HTML without the scoped-CSS attributes the build adds (" b-xxxxxxxxxx").</summary>
    private static string StripScope(string html) => Regex.Replace(html, @" b-[a-z0-9]{10}", "");

    /// <summary>Class names in the page's markup; <c>@(flag ? "is-x" : "")</c> reads as <c>is-x</c>.</summary>
    private static IEnumerable<string> ClassNames(string page)
    {
        string flat = Regex.Replace(page, @"@\([^()]* \? ""([a-z0-9-]*)"" : """"\)", "$1");
        return Regex.Matches(flat, @"class=""([^""]*)""")
            .SelectMany(m => m.Groups[1].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Distinct();
    }

    private static string PageSource() => Source("CampusGuard.Web", "Components", "Pages", "Unknowns.razor");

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
