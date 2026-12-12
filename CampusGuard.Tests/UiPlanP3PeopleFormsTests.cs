using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Application.Persons;
using CampusGuard.Core.Application.Persons.Commands;
using CampusGuard.Core.Application.Persons.Queries;
using CampusGuard.Core.Application.Unknowns.Commands;
using CampusGuard.Core.Application.Users;
using CampusGuard.Core.Domain.AI;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Web.Components.Common;
using CampusGuard.Web.Components.Pages;
using CampusGuard.Web.Components.UI;
using CampusGuard.Web.Services;
using Microsoft.AspNetCore.Components;

namespace CampusGuard.Tests;

/// <summary>
/// UI-PLAN P3 (5.5, 5.6; mockup AddPersonTB, owner's notes 2026-12-11): the Add person
/// form (also Add photos and enrol from Unknown faces), the person's Photos tab, Compare a
/// face and Records to fix. Every picture here is a few stub bytes in a scratch folder: no
/// real face, no face models. The enrolment command is answered by a stub; its own rules
/// are tested where they live (EnrollPersonWithPhotos).
/// </summary>
public sealed class UiPlanP3PeopleFormsTests : IDisposable
{
    private readonly string _data = TestTempRoot.NewDirectory("uip3-data");

    public void Dispose() => TestTempRoot.TryDelete(_data);

    /// <summary>The markup without the CSS-isolation attributes and the blanks between tags.</summary>
    private static string Flat(string html) =>
        System.Net.WebUtility.HtmlDecode(Regex.Replace(Regex.Replace(html, @" b-[a-z0-9]{10}", ""), @">\s+<", "><"));

    private static string Page() => Ui4PageHost.Source("CampusGuard.Web", "Components", "Pages", "Persons.razor");

    private static string PhotosTab() => Ui4PageHost.Source("CampusGuard.Web", "Components", "Common", "PersonFaceTemplates.razor");

    private static readonly byte[] StubPicture = Encoding.ASCII.GetBytes("stub picture, not an image");

    /// <summary>A camera photo of an unknown face at Gate A, as Unknown faces links to it.</summary>
    private (int UnknownId, string File) UnknownFace(Ui4PageHost host)
    {
        string file = $"unknown_{Guid.NewGuid():N}.jpg";
        Directory.CreateDirectory(Path.Combine(_data, "Data", "unknown"));
        File.WriteAllBytes(Path.Combine(_data, "Data", "unknown", file), StubPicture);
        int id = host.Db.SaveUnknownPerson(new UnknownPerson
        {
            FirstSeenUtc = DateTime.UtcNow, LastSeenUtc = DateTime.UtcNow, CameraId = Ui4PageHost.GateA, Status = "New",
            BestSnapshotFile = file
        });
        return (id, file);
    }

    private static string EnrolLink(int unknownId, string file) =>
        $"http://localhost/persons?tab=gallery&enroll={Uri.EscapeDataString(file)}&unknownId={unknownId}";

    /// <summary>A stub file in the person's enrolment folder, with its origin record when given.</summary>
    private void StoredPhoto(Ui4PageHost host, int personId, string name, string file, string? origin, DateTime addedUtc,
        string bytes = "stub")
    {
        string folder = Path.Combine(_data, "Enroll", EnrollmentFolderIdentity.Build(personId, name, "Normal"));
        Directory.CreateDirectory(folder);
        byte[] content = Encoding.ASCII.GetBytes(bytes);
        File.WriteAllBytes(Path.Combine(folder, file), content);

        if (origin == null)
            return;

        host.Db.SaveFaceTemplateSource(new FaceTemplateSource
        {
            PersonId = personId, SourceKey = EnrollmentFolderIdentity.StableSourceKey(personId, file),
            FileSha256 = Convert.ToHexString(SHA256.HashData(content)), Origin = origin,
            CameraName = origin == FaceTemplateOrigins.Camera ? Ui4PageHost.GateB : "", AddedBy = "admin", AddedUtc = addedUtc
        });
    }

    // UI-PLAN P4 (owner's note): the year is left out in the current year.
    private static string Day(DateTime utc)
    {
        DateTime local = DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToLocalTime();
        return local.ToString(local.Year == DateTime.Now.Year ? "dd MMM" : "dd MMM yyyy", CultureInfo.InvariantCulture);
    }

    // ---- the Photos tab ------------------------------------------------------------------

    [Fact]
    public async Task ThePhotosTab_ShowsLightTiles_WithWhereEachCameFrom_AndRemoveForAnAdministratorOnly()
    {
        var added = new DateTime(2026, 12, 11, 9, 30, 0, DateTimeKind.Utc);
        using var host = new Ui4PageHost("Admin", dataFolder: _data);
        int id = host.Db.SavePerson(new Person { Name = "Sana Test", RegistrationNo = "STF-0042", PersonType = "Staff" });
        StoredPhoto(host, id, "Sana Test", "a.jpg", FaceTemplateOrigins.Camera, added, "stub-a");
        StoredPhoto(host, id, "Sana Test", "b.jpg", FaceTemplateOrigins.Photo, added, "stub-b");
        StoredPhoto(host, id, "Sana Test", "c.jpg", null, added, "stub-c");

        var admin = new Dictionary<string, object?>
        {
            ["PersonId"] = id, ["User"] = new CurrentUserContext("admin", "Admin", UserScope.Unscoped)
        };
        string html = Flat(await host.RenderAsync<PersonFaceTemplates>(admin));

        Assert.Contains(">Face photos (3)<", html);
        Assert.Equal(3, Ui4PageHost.Count(html, "class=\"pft-tile\""));
        Assert.Contains($">Camera · {Day(added)}<", html);
        Assert.Contains($">Photo · {Day(added)}<", html);
        Assert.Contains(">Not recorded<", html);
        Assert.Equal(2, Ui4PageHost.Count(html, ">Added by admin<"));

        // The large view's words name the camera without its place parts.
        Assert.Contains($"title=\"Camera · Gate B · {Day(added)} · added by admin\"", html);
        Assert.Contains($"title=\"{PersonFaceTemplates.NotRecordedWords}\"", html);

        // Thumbnails through the scoped per-file route; "View photo" on each tile.
        Assert.Contains($"src=\"/enrollment-photo/{id}/a.jpg\"", html);
        Assert.Contains("aria-label=\"View photo 1:", html);

        // Remove is under the camera photo's ... menu only, for an administrator.
        Assert.Equal(1, Ui4PageHost.Count(html, "aria-label=\"More actions for photo"));
        Assert.DoesNotContain(PersonFaceTemplates.FewPhotos, html);

        var operatorView = new Dictionary<string, object?>
        {
            ["PersonId"] = id, ["User"] = new CurrentUserContext("op", "Operator", UserScope.Unscoped)
        };
        string asOperator = Flat(await host.RenderAsync<PersonFaceTemplates>(operatorView));
        Assert.Contains(">Face photos (3)<", asOperator);
        Assert.DoesNotContain("More actions for photo", asOperator);
    }

    [Fact]
    public async Task UnderThreePhotos_ThePhotosTab_AsksForMore_WithAddPhotos_OnlyWhenThePageOffersIt()
    {
        using var host = new Ui4PageHost("Admin", dataFolder: _data);
        int id = host.Db.SavePerson(new Person { Name = "One Photo", RegistrationNo = "STF-0001", PersonType = "Staff" });
        StoredPhoto(host, id, "One Photo", "a.jpg", FaceTemplateOrigins.Photo, DateTime.UtcNow);

        var user = new CurrentUserContext("viewer", "Viewer", UserScope.Unscoped);
        string viewer = Flat(await host.RenderAsync<PersonFaceTemplates>(
            new Dictionary<string, object?> { ["PersonId"] = id, ["User"] = user }));
        Assert.Contains(">Face photos (1)<", viewer);
        Assert.Contains(PersonFaceTemplates.FewPhotos, viewer);
        Assert.DoesNotContain(">Add photos</button>", viewer);

        string withAdd = Flat(await host.RenderAsync<PersonFaceTemplates>(new Dictionary<string, object?>
        {
            ["PersonId"] = id, ["User"] = user, ["OnAddPhotos"] = EventCallback.Factory.Create(this, () => { })
        }));
        Assert.Contains(PersonFaceTemplates.FewPhotos, withAdd);
        Assert.Contains(">Add photos</button>", withAdd);

        int none = host.Db.SavePerson(new Person { Name = "No Photo", RegistrationNo = "STF-0002", PersonType = "Staff" });
        string empty = Flat(await host.RenderAsync<PersonFaceTemplates>(
            new Dictionary<string, object?> { ["PersonId"] = none, ["User"] = user }));
        Assert.Contains(">Face photos (0)<", empty);
        Assert.Contains("No face photos yet.", empty);
    }

    [Fact]
    public void ThePhotosTab_UsesTheSharedDialogs_TokensOnly_AndNoDarkBox()
    {
        string source = PhotosTab();
        Assert.Contains("<ConfirmDialog Open=\"_pending != null\" Heading=\"Remove this camera photo?\"", source);
        Assert.Contains("<Dialog Open=\"_viewing != null\"", source);
        Assert.Contains(">Previous</button>", source);
        Assert.Contains(">Next</button>", source);
        Assert.Equal(3, PeopleView.GoodPhotoCount);
        Assert.Equal("Face photos (4)", PersonFaceTemplates.Heading(4));

        foreach (string name in Ui4PageHost.ClassNames(source))
        {
            Assert.Matches("^(pft(-[a-z0-9-]+)?|(uic|is)-[a-z0-9-]+)$", name);
            Assert.DoesNotContain(UiClassNameRules.RepaintedWords, word => name.Contains(word, StringComparison.Ordinal));
        }

        string css = Regex.Replace(
            Ui4PageHost.Source("CampusGuard.Web", "Components", "Common", "PersonFaceTemplates.razor.css"),
            @"/\*.*?\*/", "", RegexOptions.Singleline);
        Assert.False(Regex.IsMatch(css, @"#[0-9a-fA-F]{3,8}\b"), "a hex colour");
        Assert.False(Regex.IsMatch(css, @"\brgba?\("), "an rgb colour");
        Assert.DoesNotContain("!important", css);
        foreach (Match variable in Regex.Matches(css, @"var\((--[a-z0-9-]+)"))
            Assert.Matches("^--uic?-", variable.Groups[1].Value);

        // No dark box: no tone fill and no navy bar colour behind a photo.
        Assert.DoesNotMatch(@"var\(--ui-tone-[a-z]+-fill\)", css);
        Assert.DoesNotContain("var(--ui-bar)", css);
    }

    // ---- the Add person form -------------------------------------------------------------

    [Fact]
    public async Task EnrolFromUnknownFaces_PutsTheCameraPhotoFirst_OnStaff_WithTheNameAndNumberPrefilled()
    {
        using var host = new Ui4PageHost("Operator", dataFolder: _data);
        var (unknownId, file) = UnknownFace(host);
        host.Navigate(EnrolLink(unknownId, file));

        string type = "", category = "";
        string html = Flat(await host.RenderAsync<Persons>(null, page =>
        {
            type = Ui4PageHost.Field<string>(page, "_enrollType");
            category = Ui4PageHost.Field<string>(page, "_enrollCategory");
            return Task.CompletedTask;
        }));

        // Owner's decision (P3): Staff, also from Unknown faces; the prefilled name and number stay.
        Assert.Equal("Staff", type);
        Assert.Equal("Normal", category);
        Assert.Matches("value=\"Unidentified_\\d{4}_\\d{4}\"", html);
        Assert.Matches("value=\"TEMP-\\d{8}-\\d{4}\"", html);

        Assert.Contains("role=\"dialog\"", html);
        Assert.Contains(">Add person<", html);
        Assert.Contains(PeopleView.FromUnknownLine(Ui4PageHost.GateA), html);
        Assert.Contains("Face photos (<span class=\"ppl-mono\">1</span> of <span class=\"ppl-mono\">5</span>)", html);
        Assert.Equal(4, Ui4PageHost.Count(html, ">+ Add photo</label>"));
        int camera = html.IndexOf(">Camera photo<", StringComparison.Ordinal);
        Assert.True(camera > 0 && camera < html.IndexOf(">+ Add photo</label>", StringComparison.Ordinal));
        Assert.Contains($"src=\"/snapshots/{file}\"", html);
        Assert.Contains("Checking...", html);
        Assert.Contains(PeopleView.PhotoRules, html);
        Assert.Contains("accept=\".jpg,.jpeg,.png,.bmp\"", html);
        Assert.Contains("placeholder=\"e.g. STAFF-0042\"", html);

        // An operator: Normal only, and the reason; no override.
        Assert.Contains(PeopleView.CategoryAdminOnly, html);
        Assert.DoesNotContain(">Watchlist</button>", html);
        Assert.DoesNotContain("Administrator override", html);
        Assert.Contains("Saved to the audit log.", html);
        Assert.Contains(">Cancel</button>", html);
        Assert.Contains(">Save</button>", html);
    }

    [Fact]
    public async Task AnAdministrator_ChoosingWatchlist_SeesTheRedWarning_AndTheOverrideUnderMoreSettings()
    {
        using var host = new Ui4PageHost("Admin", address: "http://localhost/persons", dataFolder: _data);

        string before = Flat(await host.RenderAsync<Persons>(null, page => Ui4PageHost.CallAsync(page, "OpenEnrollModal")));
        Assert.Contains(">Add person<", before);
        Assert.Contains(PeopleView.AddPersonLine, before);
        Assert.Contains("Face photos (<span class=\"ppl-mono\">0</span> of <span class=\"ppl-mono\">5</span>)", before);
        Assert.Equal(5, Ui4PageHost.Count(before, ">+ Add photo</label>"));
        Assert.Contains(">Normal</button>", before);
        Assert.Contains(">VIP</button>", before);
        Assert.Contains(">Watchlist</button>", before);
        Assert.Contains("aria-pressed=\"true\">Normal</button>", before);
        Assert.DoesNotContain(PeopleView.WatchlistWarning, before);
        Assert.Contains("Administrator override", before);

        string after = Flat(await host.RenderAsync<Persons>(null, async page =>
        {
            await Ui4PageHost.CallAsync(page, "OpenEnrollModal");
            await Ui4PageHost.CallAsync(page, "ChooseEnrolCategory", PersonCategory.Blacklist);
        }));
        Assert.Contains("aria-pressed=\"true\">Watchlist</button>", after);
        Assert.Contains(PeopleView.WatchlistWarning, after);
        Assert.Contains("role=\"note\"", after);
    }

    [Fact]
    public async Task AViewer_FollowingTheEnrolLink_SeesTheNoPermissionLine_AndNoForm()
    {
        using var host = new Ui4PageHost("Viewer", dataFolder: _data);
        var (unknownId, file) = UnknownFace(host);
        host.Navigate(EnrolLink(unknownId, file));

        string html = Flat(await host.RenderAsync<Persons>());

        Assert.Contains(PeopleView.EnrolLinkNoPermission, html);
        Assert.DoesNotContain("role=\"dialog\"", html);
        Assert.DoesNotContain("Face photos (", html);
    }

    [Fact]
    public async Task SavingFromUnknownFaces_SendsTheCameraPhoto_MarksTheFaceEnrolled_AndSaysSo()
    {
        using var host = new Ui4PageHost("Admin", dataFolder: _data);
        var (unknownId, file) = UnknownFace(host);
        int savedId = 0;
        host.Mediator.Answers[typeof(EnrollPersonWithPhotosCommand)] = request =>
        {
            var command = (EnrollPersonWithPhotosCommand)request;
            savedId = host.Db.SavePerson(new Person
            {
                Name = command.Name.Trim(), RegistrationNo = command.RegistrationNo.Trim(), PersonType = command.PersonType,
                Status = "Active", ValidTo = DateTime.UtcNow.AddYears(4)
            });
            return true;
        };
        host.Mediator.Answers[typeof(MarkUnknownEnrolledCommand)] = _ => true;
        host.Navigate(EnrolLink(unknownId, file));

        string html = Flat(await host.RenderAsync<Persons>(null, page => Ui4PageHost.CallAsync(page, "SubmitEnrollAsync")));

        var enrol = Assert.Single(host.Mediator.Answered.OfType<EnrollPersonWithPhotosCommand>());
        Assert.StartsWith("Unidentified_", enrol.Name);
        Assert.StartsWith("TEMP-", enrol.RegistrationNo);
        Assert.Equal("Staff", enrol.PersonType);
        Assert.Equal("Normal", enrol.Category);
        Assert.Equal(host.Username, enrol.CreatedByUsername);
        Assert.False(enrol.OverrideScreeningConflict);
        var photo = Assert.Single(enrol.Photos);
        Assert.Equal(file, photo.FileName);
        Assert.Equal(StubPicture, photo.Content);

        var mark = Assert.Single(host.Mediator.Answered.OfType<MarkUnknownEnrolledCommand>());
        Assert.Equal(unknownId, mark.Id);
        Assert.Equal(savedId, mark.PersonId);

        // The form closed, the line says it worked, and the new person is open in the panel.
        Assert.Contains(PeopleView.AddedLine, html);
        Assert.DoesNotContain("role=\"dialog\"", html);
        Assert.Contains("class=\"uic-side\"", html);
        Assert.Contains(enrol.Name, html);
    }

    [Fact]
    public async Task ARefusal_IsShownInTheForm_InPlainWords_WithoutTheOtherPersonForAnOperator()
    {
        const string conflict =
            "Face screening: uploaded photo 'a.jpg' matches existing person 'Someone Else' (PersonId 4, Normal) at 0.71. " +
            "Only an administrator can override this conflict.";
        string noFace = "Enrollment photo validation: photo 'stub.jpg' failed enrollment validation: " +
            EnrollmentScreeningProblem.NoClearFaceMessage;

        var cases = new (string Role, Exception Thrown, string Shown)[]
        {
            ("Operator", new ArgumentException(conflict), PeopleView.ScreeningRefusedForOperator),
            ("Admin", new ArgumentException(conflict), conflict),
            ("Operator", new ArgumentException(noFace), noFace),
            ("Operator", new InvalidOperationException("Face screening is temporarily unavailable. Enrollment was not saved."),
                "Face screening is temporarily unavailable. Enrollment was not saved."),
            ("Operator", new AccessDeniedException("EnrollPersonWithPhotosCommand", "role"), PeopleView.EnrolNotAllowed),
            ("Operator", new IOException("disk"), PeopleView.EnrolFailed)
        };

        foreach (var (role, thrown, shown) in cases)
        {
            using var host = new Ui4PageHost(role, dataFolder: _data);
            var (unknownId, file) = UnknownFace(host);
            host.Mediator.Answers[typeof(EnrollPersonWithPhotosCommand)] = _ => throw thrown;
            host.Navigate(EnrolLink(unknownId, file));

            string html = Flat(await host.RenderAsync<Persons>(null, page => Ui4PageHost.CallAsync(page, "SubmitEnrollAsync")));

            Assert.Contains("role=\"dialog\"", html);
            Assert.Contains(shown, html);
            if (role == "Operator")
                Assert.DoesNotContain("Someone Else", html);
            Assert.DoesNotContain(nameof(MarkUnknownEnrolledCommand), host.Mediator.Sent);
        }
    }

    [Fact]
    public void TheFaceCheck_SaysWhatToDo_AndNamesTheOtherPersonToAnAdministratorOnly()
    {
        var none = new EnrollmentScreeningResult(true, []);
        Assert.Equal(PeopleView.FaceFound, PeopleView.CheckOf(none, isAdmin: false));
        Assert.Equal(PeopleView.NotChecked, PeopleView.CheckOf(new EnrollmentScreeningResult(false, [], "demo"), isAdmin: true));

        var blurred = PeopleView.CheckOf(new EnrollmentScreeningResult(true, [],
            Problems: [new EnrollmentScreeningProblem(0, "a.jpg", EnrollmentScreeningProblem.NoClearFaceCode, "x")]), isAdmin: false);
        Assert.Equal("No clear face", blurred.Word);
        Assert.Equal(Tone.Warning, blurred.Tone);
        Assert.Contains("front-facing", blurred.Advice);

        var twin = new EnrollmentScreeningResult(true, [new EnrollmentScreeningConflict(0, "a.jpg", 4, "Someone Else", "Normal", 0.71)]);
        var forAdmin = PeopleView.CheckOf(twin, isAdmin: true);
        var forOperator = PeopleView.CheckOf(twin, isAdmin: false);
        Assert.True(forAdmin.LooksEnrolled && forOperator.LooksEnrolled);
        Assert.Equal("Already enrolled?", forOperator.Word);
        Assert.Contains("Someone Else", forAdmin.Advice);
        Assert.DoesNotContain("Someone Else", forOperator.Advice);

        var lines = PeopleView.CheckLines([(true, blurred), (false, PeopleView.FaceFound), (false, PeopleView.NotChecked)]);
        Assert.Equal(new[] { "Camera photo: " + blurred.Advice, PeopleView.NotCheckedLine }, lines.Select(line => line.Words));
    }

    [Fact]
    public void TheFormKeepsTheEnrolmentRules()
    {
        string page = Page();

        // The same command, its override and the creator; the unknown face is marked afterwards.
        Assert.Contains("new EnrollPersonWithPhotosCommand(", page);
        Assert.Contains("CreatedByUsername: _ctx.Username", page);
        Assert.Contains("OverrideScreeningConflict:\n                        _overrideScreening", page);
        Assert.Contains("new MarkUnknownEnrolledCommand(", page);
        Assert.True(page.IndexOf("new MarkUnknownEnrolledCommand(", StringComparison.Ordinal) >
                    page.IndexOf("new EnrollPersonWithPhotosCommand(", StringComparison.Ordinal));

        // Owner (P3): Staff from Unknown faces too; the old "Visitor" prefill is gone.
        Assert.Contains("_enrollType = PeopleView.DefaultType;", page);
        Assert.DoesNotContain("_enrollType = \"Visitor\"", page);
        Assert.Equal(new[] { "Staff", "Student", "Faculty", "Visitor" }, PeopleView.EnrolTypes);

        // 1 to 5 photos, 10 MB each, JPG, PNG or BMP: the command's own limits.
        Assert.Equal(5, PeopleView.MaxPhotos);
        Assert.Equal(10L * 1024 * 1024, PeopleView.MaxPhotoBytes);
        Assert.True(PeopleView.IsPhotoFile("a.JPG") && PeopleView.IsPhotoFile("b.jpeg") && PeopleView.IsPhotoFile("c.png") &&
                    PeopleView.IsPhotoFile("d.bmp"));
        Assert.False(PeopleView.IsPhotoFile("e.gif") || PeopleView.IsPhotoFile("f"));

        // What the handler sets: valid 4 years.
        string command = Ui4PageHost.Source("CampusGuard.Core", "Application", "Persons", "Commands", "EnrollPersonWithPhotos.cs");
        Assert.Contains($"ValidTo = DateTime.UtcNow.AddYears({PeopleView.ValidYears})", command);

        // VIP and Watchlist for an administrator only: the form, and the command (SEC-1 D14).
        Assert.Contains("if (!_ctx.IsAdmin)\n            return;\n\n        _enrollCategory = category;", page);
        Assert.Contains("if (!_ctx.IsAdmin && IsRestrictedCategory(_enrollCategory))", page);

        // Cancel asks first, as Esc does, when something was typed or added.
        Assert.Contains("Dirty=\"_enrolTouched\"", page);
        Assert.Contains("return dialog.RequestCloseAsync();", page);

        // Logs carry the exception type only.
        foreach (Match log in Regex.Matches(page, @"Logger\.Log\w+\((?<args>[^;]*)\);"))
            Assert.EndsWith("ex.GetType().Name", log.Groups["args"].Value.Trim());
    }

    // ---- Compare a face ------------------------------------------------------------------

    [Fact]
    public void CompareAFace_SaysWhoItLooksLike_InWords_TheScoreForAnAdministratorOnly()
    {
        var sure = new CompareOutcome(4, "Sana Test", "Normal", 0.71, Sure: true);
        Assert.Equal("Looks like Sana Test", sure.Heading);
        Assert.Equal(Tone.Info, sure.Tone);
        Assert.Equal(Tone.Danger, (sure with { Category = PersonCategory.Blacklist }).Tone);

        var near = sure with { Similarity = 0.41, Sure = false };
        Assert.Equal("Might be Sana Test", near.Heading);
        Assert.Equal(Tone.Warning, near.Tone);

        Assert.Equal("71.0%", PeopleView.Percent(0.71));
        Assert.Equal("0.0%", PeopleView.Percent(double.NaN));
        Assert.StartsWith("Match score 71.0%.", PeopleView.CompareScoreLine(0.71, 0.55));

        string page = Page();
        Assert.Contains("@PeopleView.CompareScoreLine(found.Similarity, _compareScreeningThreshold)", page);
        int score = page.IndexOf("@PeopleView.CompareScoreLine(", StringComparison.Ordinal);
        Assert.Contains("@if (_ctx.IsAdmin)", page[(score - 160)..score]);
        int closest = page.IndexOf("@PeopleView.CompareClosestLine(", StringComparison.Ordinal);
        Assert.Contains("@if (_ctx.IsAdmin && _compareCandidate is { } weakCandidate)", page[(closest - 200)..closest]);
    }

    // ---- Records to fix -------------------------------------------------------------------

    [Fact]
    public async Task RecordsToFix_ListsEachKind_WithCounts_AndTheHeaderCountsThem()
    {
        using var host = new Ui4PageHost("Admin", address: "http://localhost/persons", dataFolder: _data);
        int a = host.Db.SavePerson(new Person { Name = "Ali Khan", RegistrationNo = "STF-0042", PersonType = "Staff", ValidTo = DateTime.UtcNow.AddYears(1) });
        host.Db.SavePerson(new Person { Name = "ali khan ", RegistrationNo = "STF-0043", PersonType = "Staff", ValidTo = DateTime.UtcNow.AddYears(1) });
        int c = host.Db.SavePerson(new Person { Name = "Amna Riaz", RegistrationNo = " stf-0042", PersonType = "Staff", ValidTo = DateTime.UtcNow.AddYears(1) });
        host.Db.SavePerson(new Person { Name = "Old Pass", RegistrationNo = "STU-0009", PersonType = "Student", ValidTo = DateTime.UtcNow.AddDays(-3) });
        StoredPhoto(host, a, "Ali Khan", "a.jpg", null, DateTime.UtcNow, "same-bytes");
        StoredPhoto(host, c, "Amna Riaz", "a.jpg", null, DateTime.UtcNow, "same-bytes");

        string list = Flat(await host.RenderAsync<Persons>());
        var counts = await host.Mediator.Send(new GetPersonCountsQuery(null, UserScope.Unscoped));
        int expected = counts.NeedPhotos + counts.Expired + 1 + 1;
        Assert.Contains($">Records to fix ({expected})</button>", list);

        host.Navigate("http://localhost/persons?tab=review");
        string html = Flat(await host.RenderAsync<Persons>());

        Assert.Contains(">Records to fix<", html);
        Assert.Contains(PeopleView.RecordsPurpose, html);
        foreach (string heading in new[] { "Need photos", "Expired", "Same ID number twice", "Same name twice", "Same photo twice" })
            Assert.Contains($">{heading}</h2>", html);

        Assert.Matches("(?i)>stf-0042<", html);
        Assert.Contains(">Ali Khan<", html);
        Assert.Contains(">Stored photo 1<", html);
        Assert.Contains("Ali Khan · STF-0042", html);
        Assert.Matches("Amna Riaz · \\s*stf-0042", html);
        Assert.Contains("Valid until", html);
        Assert.Contains("Two people can share a name", html);

        // No whole-gallery read, and nothing here changes a record.
        Assert.DoesNotContain(nameof(GetPersonsQuery), host.Mediator.Sent);
        Assert.Empty(host.Mediator.Answered);
    }

    [Fact]
    public async Task PeopleUsedTwice_AreGroupedByTrimmedValue_LetterCaseIgnored_WithinTheAccountsScope()
    {
        using var host = new Ui4PageHost("Admin");
        int a = host.Db.SavePerson(new Person { Name = "Ali Khan", RegistrationNo = "STF-0042", PersonType = "Staff" });
        int b = host.Db.SavePerson(new Person { Name = " ali KHAN", RegistrationNo = "stf-0042 ", PersonType = "Staff" });
        int c = host.Db.SavePerson(new Person { Name = "Bilal", RegistrationNo = "STU-1", PersonType = "Student" });

        var all = await new GetPersonDuplicatesQueryHandler(host.Db).Handle(new GetPersonDuplicatesQuery(), CancellationToken.None);
        Assert.Equal(3, all.People.Count);
        var id = Assert.Single(all.SameIdNumber);
        Assert.Equal(new[] { a, b }, id.People.Select(person => person.Id).Order());
        var name = Assert.Single(all.SameName);
        Assert.Equal(new[] { a, b }, name.People.Select(person => person.Id).Order());

        var one = new UserScope(isUnscoped: false, cameraNames: [], personIds: [a, c]);
        var scoped = await new GetPersonDuplicatesQueryHandler(host.Db).Handle(new GetPersonDuplicatesQuery(one), CancellationToken.None);
        Assert.Equal(new[] { a, c }, scoped.People.Select(person => person.Id).Order());
        Assert.Empty(scoped.SameIdNumber);
        Assert.Empty(scoped.SameName);

        var nobody = await new GetPersonDuplicatesQueryHandler(host.Db).Handle(new GetPersonDuplicatesQuery(UserScope.Empty), CancellationToken.None);
        Assert.Empty(nobody.People);

        var photos = PersonDuplicateGroups.SamePhoto(
            [new EnrollmentPhotoFingerprint(a, "a.jpg", "AA", 1), new EnrollmentPhotoFingerprint(b, "b.jpg", "aa", 1),
             new EnrollmentPhotoFingerprint(c, "c.jpg", "BB", 1)],
            scoped.People);
        Assert.Empty(photos);   // b is not in this account's list, so a's photo is not "used twice" for it
    }
}
