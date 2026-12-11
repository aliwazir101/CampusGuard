using System.Text.RegularExpressions;
using CampusGuard.Core.Application.Persons.Queries;
using CampusGuard.Core.Application.Users;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;
using CampusGuard.Web.Components.Pages;
using CampusGuard.Web.Components.UI;

namespace CampusGuard.Tests;

/// <summary>
/// UI-PLAN P2 (5.4, mockup PeopleTB): the People list, paged by the database, its
/// chips and counts, the panel of the chosen person, and what each role sees. The
/// render tests show the list only: "Compare a face", "Records to fix" and the
/// enrolment form read the enrolment folders, which a test never points at.
/// </summary>
public sealed class UiPlanP2PeoplePageTests
{
    private const string Address = "http://localhost/persons";

    /// <summary>The markup without the CSS-isolation attributes and the blanks between tags.</summary>
    private static string Flat(string html) =>
        System.Net.WebUtility.HtmlDecode(Regex.Replace(Regex.Replace(html, @" b-[a-z0-9]{10}", ""), @">\s+<", "><"));

    private static string Page() => Ui4PageHost.Source("CampusGuard.Web", "Components", "Pages", "Persons.razor");

    private static int Person(Ui4PageHost host, string name, string number, string type = "Staff", int photos = 3,
        string status = "Active", DateTime? validTo = null)
    {
        int id = host.Db.SavePerson(new Person
        {
            Name = name, RegistrationNo = number, PersonType = type, Status = status,
            ValidTo = validTo ?? DateTime.UtcNow.AddYears(2)
        });

        if (photos > 0)
        {
            int profile = host.Db.SaveFaceProfile(new FaceProfile { PersonId = id, EnrollQualityScore = 0.9 });
            for (int i = 0; i < photos; i++)
            {
                host.Db.SaveFaceEmbedding(new FaceEmbedding
                {
                    ProfileId = profile, ModelId = 1, SourceFile = $"p{i}.jpg", FileSha256 = $"{id}-{i}", Embedding = new float[128]
                });
            }
        }

        return id;
    }

    private static void OnList(Ui4PageHost host, int personId, string list = "Blacklist") =>
        host.Db.SaveWatchlistEntry(new WatchlistEntry
        {
            WatchlistId = host.Db.GetWatchlists().Single(w => w.Name == list).Id, PersonId = personId
        });

    private sealed record Five(int Ali, int Amna, int Bilal, int Suspect, int Old);

    private static Five SeedFive(Ui4PageHost host)
    {
        var five = new Five(
            Person(host, "Ali Khan", "STF-0042", photos: 1),
            Person(host, "Amna Riaz", "STF-0017"),
            Person(host, "Bilal Ahmed", "STU-2044", "Student", photos: 0),
            Person(host, "Suspect One", "VIS-0001", "Visitor", photos: 2),
            Person(host, "Old Pass", "STU-0009", "Student", validTo: DateTime.UtcNow.AddDays(-3)));
        OnList(host, five.Suspect);
        return five;
    }

    // ---- the list ------------------------------------------------------------------------

    [Fact]
    public async Task TheList_HasTheCounts_TheChips_TheTable_AndThePager_FromOnePageOfTheDatabase()
    {
        using var host = new Ui4PageHost("Admin", address: Address);
        SeedFive(host);

        string html = Flat(await host.RenderAsync<Persons>());

        Assert.Contains("<h1", html);
        Assert.Contains(">People<", html);
        Assert.Contains("<span class=\"uic-tally-num\">5</span> people", html);
        Assert.Contains("<span class=\"uic-tally-num\">4</span> ready for recognition", html);
        Assert.Contains("<span class=\"uic-tally-num\">1</span> needs photos", html);
        Assert.Contains("<span class=\"uic-tally-num\">1</span> on the watchlist", html);

        // Two chip groups; a choice nobody has is left out.
        Assert.Contains("aria-label=\"Type\"", html);
        Assert.Contains("aria-label=\"Show\"", html);
        Assert.Contains(">Need photos<", html);
        Assert.Contains(">Expired<", html);
        Assert.DoesNotContain(">VIP<", html);
        Assert.DoesNotContain(">Inactive<", html);

        // One row per person, sorted by name; initials, the photo count and its warnings.
        Assert.Equal(6, Ui4PageHost.Count(html, "role=\"row\""));
        int[] order = new[] { "Ali Khan", "Amna Riaz", "Bilal Ahmed", "Old Pass", "Suspect One" }
            .Select(name => html.IndexOf($"title=\"{name}\"", StringComparison.Ordinal)).ToArray();
        Assert.True(order.All(at => at > 0) && order.SequenceEqual(order.Order()), "rows are not in name order");
        Assert.Contains(">AK<", html);
        Assert.Contains(">No photo<", html);
        Assert.Equal(2, Ui4PageHost.Count(html, ">add more<"));
        Assert.Contains(">Watchlist<", html);
        Assert.Equal(1, Ui4PageHost.Count(html, "uic-grid-row is-flag"));
        Assert.Contains(">Expired<", html[html.IndexOf("title=\"Old Pass\"", StringComparison.Ordinal)..]);

        // The pager, and no panel until a person is opened.
        Assert.Contains("aria-label=\"Pages of people\"", html);
        Assert.Contains("Rows per page", html);
        Assert.Contains("Page <span class=\"uic-pager-num\">1</span> of <span class=\"uic-pager-num\">1</span>", html);
        Assert.DoesNotContain("class=\"uic-side\"", html);

        // The header's actions for an administrator.
        Assert.Contains(">Compare a face</button>", html);
        // UI-PLAN P3: the button counts what needs fixing (one without photos, one expired).
        Assert.Contains(">Records to fix (2)</button>", html);
        Assert.Contains(">+ Add person</button>", html);

        // The list never reads the whole gallery.
        Assert.Contains(nameof(GetPersonsPageQuery), host.Mediator.Sent);
        Assert.Contains(nameof(GetPersonCountsQuery), host.Mediator.Sent);
        Assert.DoesNotContain(nameof(GetPersonsQuery), host.Mediator.Sent);
    }

    [Fact]
    public async Task AViewer_SeesThePeople_WithoutAddOrCompare_AndIsToldWhy()
    {
        using var host = new Ui4PageHost("Viewer", address: Address);
        SeedFive(host);

        string html = Flat(await host.RenderAsync<Persons>());

        Assert.Contains(PeopleView.ViewerNote, html);
        Assert.DoesNotContain("Add person", html);
        Assert.DoesNotContain(PeopleView.CompareFace, html);
        Assert.Contains(">Records to fix (2)</button>", html);
        Assert.Contains("title=\"Ali Khan\"", html);
    }

    [Fact]
    public async Task AScopedAccount_SeesOnlyItsPeople_AndNobodyWhenNoneIsAssigned()
    {
        using var db = new Ui4PageHost("Admin");
        var five = SeedFive(db);

        var two = new UserScope(isUnscoped: false, cameraNames: new[] { Ui4PageHost.GateA }, personIds: new[] { five.Ali, five.Suspect });
        using (var host = new Ui4PageHost("Operator", two, Address, db.Db))
        {
            string html = Flat(await host.RenderAsync<Persons>());
            Assert.Contains("<span class=\"uic-tally-num\">2</span> people", html);
            Assert.Contains("title=\"Ali Khan\"", html);
            Assert.Contains("title=\"Suspect One\"", html);
            Assert.DoesNotContain("Amna Riaz", html);
            Assert.DoesNotContain("Bilal Ahmed", html);
        }

        var nobody = new UserScope(isUnscoped: false, cameraNames: new[] { Ui4PageHost.GateA }, personIds: Array.Empty<int>());
        using (var host = new Ui4PageHost("Operator", nobody, Address, db.Db))
        {
            string html = Flat(await host.RenderAsync<Persons>());
            Assert.Contains(PeopleView.NobodyAssignedTitle, html);
            Assert.Contains(PeopleView.NobodyAssignedLine, html);
            Assert.DoesNotContain("role=\"table\"", html);
            Assert.DoesNotContain("Ali Khan", html);
        }
    }

    [Fact]
    public async Task NoPeople_IsAnHonestEmptyState_WithTheWayToAddOne_ForThoseWhoMay()
    {
        using (var host = new Ui4PageHost("Operator", address: Address))
        {
            string html = Flat(await host.RenderAsync<Persons>());
            Assert.Contains(PeopleView.NoPeopleTitle, html);
            Assert.Contains(">" + PeopleView.AddFirstPerson + "</button>", html);
            Assert.DoesNotContain("role=\"table\"", html);
        }

        using (var host = new Ui4PageHost("Viewer", address: Address))
        {
            string html = Flat(await host.RenderAsync<Persons>());
            Assert.Contains(PeopleView.NoPeopleTitle, html);
            Assert.Contains(PeopleView.NoPeopleViewerLine, html);
            Assert.DoesNotContain(PeopleView.AddFirstPerson, html);
        }
    }

    [Fact]
    public async Task ASearchThatFindsNobody_SaysSo_WithClearFilters()
    {
        using var host = new Ui4PageHost("Admin", address: Address + "?q=nobody-by-this-name");
        SeedFive(host);

        string html = Flat(await host.RenderAsync<Persons>());

        Assert.Contains(PeopleView.NoMatchTitle, html);
        Assert.Contains(">" + PeopleView.ClearFilters + "</button>", html);
        Assert.Contains("<span class=\"uic-tally-num\">5</span> people", html);     // the header counts everyone
    }

    // ---- the panel -----------------------------------------------------------------------

    [Fact]
    public async Task ALinkToOnePerson_OpensThePanel_WithReadiness_Facts_LastSeen_AndTheSameName()
    {
        using var host = new Ui4PageHost("Admin", address: Address + "?q=STF-0042");
        var five = SeedFive(host);
        Person(host, "Ali Khan", "STF-0099");
        host.Sighting(Ui4PageHost.GateB, five.Ali, minute: 5);

        string html = Flat(await host.RenderAsync<Persons>());

        Assert.Contains("class=\"uic-side\"", html);
        Assert.Contains("<h2 class=\"uic-side-h\">Ali Khan</h2>", html);
        Assert.Contains("STF-0042 · Staff", html);
        foreach (string tab in new[] { ">Profile<", ">Photos (1)<", ">Sightings<", ">Access<" })
            Assert.Contains(tab, html);

        Assert.Contains("Works, but 3 or more photos recognise better. This person has 1 face photo.", html);
        Assert.Contains("<dt>Last seen</dt>", html);
        Assert.Contains("· Gate B</span>", html);                          // the camera's name without its place parts
        Assert.DoesNotContain("Hostels", html);
        Assert.Contains(PeopleView.SameNameOrIdNumber, html);
        Assert.Contains("Ali Khan · STF-0099", html);
        Assert.Contains(">Add photos</button>", html);
        Assert.Contains(">View photo</button>", html);
        Assert.Contains(nameof(GetPersonActivityQuery), host.Mediator.Sent);

        // A Viewer's panel has no Add photos.
        using var viewer = new Ui4PageHost("Viewer", address: Address + "?q=STF-0042", database: host.Db);
        string seen = Flat(await viewer.RenderAsync<Persons>());
        Assert.Contains("class=\"uic-side\"", seen);
        Assert.DoesNotContain(">Add photos</button>", seen);
    }

    [Fact]
    public async Task ThePanel_SaysWhatARecordMeans_NoPhoto_Watchlist_Expired()
    {
        using var host = new Ui4PageHost("Admin", address: Address + "?q=STU-2044");
        var five = SeedFive(host);
        string none = Flat(await host.RenderAsync<Persons>());
        Assert.Contains("Add at least one photo. Recognition cannot find this person yet.", none);
        Assert.Contains(PeopleView.NoSightings, none);

        host.Navigate(Address + "?q=VIS-0001");
        string watch = Flat(await host.RenderAsync<Persons>());
        Assert.Contains("On the watchlist: a sighting of this person needs attention at once.", watch);

        host.Navigate(Address + "?q=STU-0009");
        string old = Flat(await host.RenderAsync<Persons>());
        Assert.Contains("Ready for recognition.", old);
        Assert.Contains("Expired: the record was valid until ", old);
        Assert.True(five.Old > 0);
    }

    // ---- the rules behind the words ------------------------------------------------------

    [Fact]
    public void TheReadinessLine_FollowsThePhotoCount()
    {
        DateTime now = DateTime.UtcNow;
        PersonPageRow Row(int photos, string status = "Active", string category = "Normal", int days = 300) =>
            new(1, "N-1", "Name", "Staff", status, now.AddDays(-10), now.AddDays(days), now, photos, category);

        Assert.Equal(Tone.Warning, PeopleView.Notes(Row(0), now)[0].Tone);
        Assert.StartsWith("Add at least one photo.", PeopleView.Notes(Row(0), now)[0].Words);
        Assert.StartsWith("Works, but 3 or more photos recognise better.", PeopleView.Notes(Row(2), now)[0].Words);
        Assert.Equal(new PeopleNote(Tone.Success, "Ready for recognition."), Assert.Single(PeopleView.Notes(Row(3), now)));
        Assert.Contains(PeopleView.Notes(Row(3, "Inactive"), now), note => note.Words == "Marked inactive.");
        Assert.Contains(PeopleView.Notes(Row(3, days: -1), now), note => note.Words.StartsWith("Expired:", StringComparison.Ordinal));
        Assert.Contains(PeopleView.Notes(Row(3, category: "Blacklist"), now), note => note.Tone == Tone.Danger);

        Assert.Equal("Watchlist", PeopleView.CategoryWord(Row(3, category: "Blacklist")));
        Assert.Equal("VIP", PeopleView.CategoryWord(Row(3, category: "VIP")));
        Assert.Equal("Normal", PeopleView.CategoryWord(Row(3)));
        Assert.Equal(new[] { "Profile", "Photos (4)", "Sightings", "Access" }, PeopleView.PanelTabs(4));

        Assert.Equal("AK", PeopleView.Initials("Ali Khan"));
        Assert.Equal("MA", PeopleView.Initials("  Muhammad  bin Ali "));
        Assert.Equal("Z", PeopleView.Initials("Zara"));
        Assert.Equal("?", PeopleView.Initials("  "));
        Assert.Equal("Gate B", PeopleView.CameraName(Ui4PageHost.GateB));
    }

    [Fact]
    public void TheChips_CountWhatAClickLists_CrossedWithTheOtherGroup()
    {
        var counts = new PersonCountsDto(
        [
            new PersonTypeTally("Staff", Total: 10, Ready: 8, NeedPhotos: 2, Watchlist: 1, Vip: 0, Active: 9, Inactive: 1, Expired: 0),
            new PersonTypeTally("Student", Total: 5, Ready: 5, NeedPhotos: 0, Watchlist: 0, Vip: 0, Active: 4, Inactive: 0, Expired: 1)
        ]);

        var types = PeopleView.TypeChips(counts, PeopleView.ShowNeedPhotos);
        Assert.Equal(new[] { ("", "All", 2), ("Staff", "Staff", 2), ("Student", "Student", 0) },
            types.Select(chip => (chip.Value, chip.Label, chip.Count ?? -1)));

        var shows = PeopleView.ShowChips(counts, "Student", PeopleView.ShowEveryone);
        Assert.Equal(new[] { ("everyone", 5), ("needphotos", 0), ("watchlist", 0), ("inactive", 0), ("expired", 1) },
            shows.Select(chip => (chip.Value, chip.Count ?? -1)));

        // VIP shows only while someone is VIP, or while it is chosen.
        Assert.DoesNotContain(shows, chip => chip.Value == PeopleView.ShowVip);
        Assert.Contains(PeopleView.ShowChips(counts, "", PeopleView.ShowVip), chip => chip.Value == PeopleView.ShowVip);

        Assert.Equal(("Watchlist", null, false), PeopleView.FilterOf(PeopleView.ShowWatchlist));
        Assert.Equal((null, "Expired", false), PeopleView.FilterOf(PeopleView.ShowExpired));
        Assert.Equal((null, null, true), PeopleView.FilterOf(PeopleView.ShowNeedPhotos));
        Assert.Equal((null, null, false), PeopleView.FilterOf("anything else"));
        Assert.Equal("Blacklist", PersonPaging.StoredCategory("Watchlist"));

        var summary = PeopleView.Summary(counts);
        Assert.Equal(new[] { (15, "people"), (13, "ready for recognition"), (2, "need photos"), (1, "on the watchlist") },
            summary.Select(part => (part.Count, part.Words)));
        Assert.Equal(new[] { (0, "people") }, PeopleView.Summary(PersonCountsDto.Empty).Select(part => (part.Count, part.Words)));
    }

    [Fact]
    public void TheScreeningRefusal_NamesTheMatchAndScore_ToAnAdministratorOnly()
    {
        string command = Ui4PageHost.Source("CampusGuard.Core", "Application", "Persons", "Commands", "EnrollPersonWithPhotos.cs");
        Assert.Contains("\"SECURITY - face screening: \" : \"Face screening: \"", command);
        Assert.Contains("$\"Face screening: {summary}. Only an administrator can override this conflict.\"", command);

        Assert.True(PeopleView.IsScreeningConflict("Face screening: uploaded photo 'a.jpg' matches existing person 'X' (PersonId 4, Normal) at 0.71."));
        Assert.True(PeopleView.IsScreeningConflict("SECURITY - face screening: uploaded photo 'a.jpg' matches ..."));
        Assert.False(PeopleView.IsScreeningConflict("Face screening is temporarily unavailable. Enrollment was not saved."));
        Assert.False(PeopleView.IsScreeningConflict("Enrollment photo validation: photo 'a.jpg' failed enrollment validation: no face"));
        Assert.DoesNotContain("PersonId", PeopleView.ScreeningRefusedForOperator);

        string page = Page();
        Assert.Contains("catch (ArgumentException ex) when (!_ctx.IsAdmin && PeopleView.IsScreeningConflict(ex.Message))", page);
        Assert.Contains("_modalError = PeopleView.ScreeningRefusedForOperator;", page);
    }

    // ---- the source ----------------------------------------------------------------------

    [Fact]
    public void ThePage_KeepsItsLinks_ItsGuards_AndNeverReadsTheWholeGallery()
    {
        string page = Page();

        Assert.Contains("@rendermode InteractiveServer", page);
        foreach (string key in new[] { "\"q\"", "\"tab\"", "\"compare\"", "\"review\"", "\"duplicates\"", "\"prefill\"", "\"unknownId\"", "\"enroll\"" })
            Assert.Contains(key, page);

        // UI-PLAN P3: the whole gallery (every face template) is never read on this page. Records to fix
        // reads the people without templates (GetPersonDuplicatesQuery) and pages the rest in the database;
        // the photo fingerprints are read once, only when Records to fix opens.
        Assert.DoesNotContain("new GetPersonsQuery(", page);
        Assert.Equal(1, Ui4PageHost.Count(page, "new GetPersonDuplicatesQuery("));
        Assert.Equal(1, Ui4PageHost.Count(page, "RefreshPhotoFingerprintCache(enrollRoot, people)"));
        int view = page.IndexOf("private async Task ReadRecordsAsync()", StringComparison.Ordinal);
        int next = page.IndexOf("private async Task ReadNeedPhotosAsync(", StringComparison.Ordinal);
        int read = page.IndexOf("RefreshPhotoFingerprintCache(enrollRoot, people)", StringComparison.Ordinal);
        Assert.True(view > 0 && read > view && read < next);
        Assert.Contains("if (view == ViewReview)\n        {\n            await ReadRecordsAsync();", page);

        // The old sub-tab row is gone; Compare stays behind its role check.
        Assert.DoesNotContain("<nav class=\"u13-tabs\"", page);
        Assert.DoesNotContain("ToolTabClass(", page);
        Assert.Contains("if (view == ViewCompare && !CanUseFaceCompare)", page);

        // Add photos reads the category from the enrolment folder, as before (SEC-1 D14).
        Assert.Contains("_enrollCategory = ResolvePersonCategory(row.Id, row.Name);", page);

        // Plain errors: no exception text on the list.
        Assert.DoesNotContain("_error = ex.Message", page);
    }

    [Fact]
    public void ThePageMarkup_AndItsStyles_FollowTheDesignGuide()
    {
        // UI-PLAN P3: the whole page is rebuilt (the list, the form, Compare a face and Records to fix),
        // so the whole markup and the whole sheet follow the rules the list followed in P2.
        string page = Page();
        int from = page.IndexOf("@if (_activeTab == ViewList)", StringComparison.Ordinal);
        int to = page.IndexOf("\n@code {", StringComparison.Ordinal);
        Assert.True(from > 0 && to > from);
        Assert.DoesNotContain("<style", page);
        Assert.DoesNotContain("people-page", page);
        Assert.DoesNotContain("u13-", page);
        foreach (string name in Ui4PageHost.ClassNames(page[from..to]))
        {
            Assert.Matches("^(ppl|uic|is)-[a-z0-9-]+$", name);
            Assert.DoesNotContain(UiClassNameRules.RepaintedWords, word => name.Contains(word, StringComparison.Ordinal));
        }

        string sheet = Ui4PageHost.Source("CampusGuard.Web", "Components", "Pages", "Persons.razor.css").Replace("\r", "");
        int begin = sheet.IndexOf("/* UI-PLAN P2 (5.4", StringComparison.Ordinal);
        int end = sheet.IndexOf("/* UI-PLAN P3: the form, Compare a face and Records to fix. END */", StringComparison.Ordinal);
        Assert.Equal(0, begin);
        Assert.True(end > begin);
        Assert.True(sheet.IndexOf("/* UI-PLAN P2: People list and panel. END */", StringComparison.Ordinal) < end);
        Assert.Equal("", sheet[end..].Replace("/* UI-PLAN P3: the form, Compare a face and Records to fix. END */", "").Trim());

        string css = Regex.Replace(sheet, @"/\*.*?\*/", "", RegexOptions.Singleline);
        Assert.False(Regex.IsMatch(css, @"#[0-9a-fA-F]{3,8}\b"), "a hex colour");
        Assert.False(Regex.IsMatch(css, @"\brgba?\("), "an rgb colour");
        Assert.DoesNotContain("!important", css);
        foreach (Match variable in Regex.Matches(css, @"var\((--[a-z0-9-]+)"))
            Assert.Matches("^--uic?-", variable.Groups[1].Value);
        foreach (Match name in Regex.Matches(css, @"\.([a-zA-Z_][a-zA-Z0-9_-]*)"))
        {
            Assert.Matches("^(ppl|uic|is)-[a-z0-9-]+$", name.Groups[1].Value);
            Assert.DoesNotContain(UiClassNameRules.RepaintedWords, word => name.Groups[1].Value.Contains(word, StringComparison.Ordinal));
        }
    }
}
