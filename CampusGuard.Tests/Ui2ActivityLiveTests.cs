using System.Text.RegularExpressions;
using CampusGuard.Core.Application.Activity;
using CampusGuard.Core.Application.Activity.Queries;
using CampusGuard.Core.Domain.Common;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Web.Components.Pages;

namespace CampusGuard.Tests;

/// <summary>
/// UI-2 step 4: live updates, pause, what the browser remembers, and the
/// details drawer. The rules live in <see cref="ActivityLiveState"/> and
/// <see cref="ActivityPrefs"/> and are tested directly; how the page wires
/// them (feed subscriptions, one tick a second, the reload interval) is read
/// from its source.
/// </summary>
public class Ui2ActivityLiveTests
{
    private static readonly DateTime Now = new(2026, 12, 9, 14, 30, 0, DateTimeKind.Local);

    // ---- a pushed record ------------------------------------------------

    [Fact]
    public void APushedRecord_GoesOnTopOfItsOwnPanel_MarkedNew_AndCountedToday()
    {
        var state = Loaded(observations: [Observation(1, -60), Observation(2, -90)], access: []);

        Assert.True(state.Offer(Observation(3, -1), Now));
        Assert.True(state.Offer(AccessRecord(4, -2), Now));

        Assert.Equal(new[] { "F3", "F1", "F2" }, state.Observations.Select(record => record.Key));
        Assert.Equal(new[] { "F4" }, state.Access.Select(record => record.Key));
        Assert.True(state.IsNew("F3"));
        Assert.True(state.IsNew("F4"));
        Assert.False(state.IsNew("F1"));
        Assert.Equal(3, state.ObservationsToday);
        Assert.Equal(1, state.AccessToday);
        Assert.Equal(3, state.Counts.TodayByDevice[ActivityDeviceKind.Camera]);
        Assert.Equal(1, state.Counts.TodayByDevice[ActivityDeviceKind.FaceTerminal]);
        Assert.Contains(ActivityDeviceKind.FaceTerminal, state.Counts.ConnectedDevices);   // its chip wakes up
    }

    [Fact]
    public void ADuplicate_IsDropped_ByKey()
    {
        var state = Loaded(observations: [Observation(1, -60)], access: []);

        Assert.False(state.Offer(Observation(1, -60), Now));          // already loaded
        Assert.True(state.Offer(Observation(2, -5), Now));
        Assert.False(state.Offer(Observation(2, -5), Now));           // pushed twice

        Assert.Equal(new[] { "F2", "F1" }, state.Observations.Select(record => record.Key));
        Assert.Equal(2, state.ObservationsToday);
    }

    [Fact]
    public void EachPanel_IsTrimmedToItsOwnTopN()
    {
        var state = new ActivityLiveState { ObservationCount = 10, AccessCount = 20 };
        state.Load(ActivityFeedDto.Empty, Now);

        for (int i = 1; i <= 25; i++)
        {
            state.Offer(Observation(i, -100 + i), Now);
            state.Offer(AccessRecord(100 + i, -100 + i), Now);
        }

        Assert.Equal(10, state.Observations.Count);
        Assert.Equal(20, state.Access.Count);
        Assert.Equal("F25", state.Observations[0].Key);
        Assert.Equal("F16", state.Observations[^1].Key);
        Assert.Equal("F125", state.Access[0].Key);
        Assert.Equal(25, state.ObservationsToday);                    // the count is today's, not the list's

        // Older than everything shown, and the list is full: not in the Top N.
        Assert.False(state.Offer(Observation(900, -500), Now.AddDays(1)));
        Assert.DoesNotContain(state.Observations, record => record.Key == "F900");
    }

    [Fact]
    public void ALateRecord_TakesItsPlaceByTime_NewestFirst()
    {
        var state = Loaded(observations: [Observation(1, -10), Observation(2, -30)], access: []);

        state.Offer(Observation(3, -20), Now);

        Assert.Equal(new[] { "F1", "F3", "F2" }, state.Observations.Select(record => record.Key));
    }

    [Fact]
    public void TheDeviceChip_AppliesToPushedRecords_ButTheChipCountsStillRise()
    {
        var state = Loaded(observations: [], access: []);
        state.Device = ActivityDeviceKind.Anpr;

        Assert.True(state.Offer(Observation(1, -1), Now));            // a camera record: only the chip count changes
        Assert.Empty(state.Observations);
        Assert.Equal(0, state.ObservationsToday);
        Assert.Equal(1, state.Counts.TodayByDevice[ActivityDeviceKind.Camera]);

        Assert.True(state.Offer(PlateRecord(2, -1), Now));
        Assert.Equal(new[] { "V2" }, state.Observations.Select(record => record.Key));
        Assert.Equal(1, state.ObservationsToday);
    }

    [Fact]
    public void ATestRecord_IsDropped_UnlessAnAdminAskedForTestRecords()
    {
        var state = Loaded(observations: [], access: []);

        Assert.False(state.Offer(Observation(1, -1) with { IsSimulated = true }, Now));
        Assert.Empty(state.Observations);
        Assert.Equal(0, state.Counts.TodayTotal);

        state.IncludeSimulated = true;
        Assert.True(state.Offer(Observation(1, -1) with { IsSimulated = true }, Now));
        Assert.Single(state.Observations);
    }

    // ---- NEW marks ------------------------------------------------------

    [Fact]
    public void TheNewMark_LastsAboutTenSeconds()
    {
        var state = Loaded(observations: [], access: []);
        state.Offer(Observation(1, -1), Now);

        Assert.False(state.Expire(Now.AddSeconds(9)));
        Assert.True(state.IsNew("F1"));

        Assert.True(state.Expire(Now.AddSeconds(10)));
        Assert.False(state.IsNew("F1"));
        Assert.Equal(TimeSpan.FromSeconds(10), ActivityLiveState.NewFor);
    }

    [Fact]
    public void AReload_MarksWhatItBroughtIn_ButNotOnTheFirstLoad_AndNotOldRecords()
    {
        var state = new ActivityLiveState();
        state.Load(Feed([Observation(1, -5)], []), Now);
        Assert.False(state.IsNew("F1"));                              // first load: nothing is "new"

        // A card scan written by the Web itself arrives only with a reload.
        state.Load(Feed([Observation(1, -5)], [AccessRecord(2, -3)]), Now);
        Assert.True(state.IsNew("F2"));
        Assert.False(state.IsNew("F1"));

        // A larger Top N brings in old records: they are not new.
        state.Load(Feed([Observation(1, -5), Observation(9, -3600)], [AccessRecord(2, -3)]), Now);
        Assert.False(state.IsNew("F9"));
        Assert.True(state.IsNew("F2"));                               // still inside its ten seconds
    }

    // ---- pause ----------------------------------------------------------

    [Fact]
    public void WhilePaused_NothingIsInserted_AndTheNewRecordsAreCounted()
    {
        var state = Loaded(observations: [Observation(1, -60)], access: []);
        state.Pause();

        Assert.True(state.Offer(Observation(2, -3), Now));
        Assert.True(state.Offer(AccessRecord(3, -2), Now));
        Assert.False(state.Offer(Observation(2, -3), Now));           // the same record again: still one
        Assert.False(state.Offer(Observation(1, -60), Now));          // already shown

        Assert.True(state.Paused);
        Assert.Equal(2, state.PausedNew);
        Assert.Equal(new[] { "F1" }, state.Observations.Select(record => record.Key));
        Assert.Empty(state.Access);
        Assert.Equal(1, state.ObservationsToday);
        Assert.Equal("Paused · 2 new", ActivityView.PausedLine(state.PausedNew));

        // Resume clears the count; the page reloads, and the reload brings the records in.
        state.Resume();
        Assert.False(state.Paused);
        Assert.Equal(0, state.PausedNew);
        state.Load(Feed([Observation(2, -3), Observation(1, -60)], [AccessRecord(3, -2)]), Now);
        Assert.Equal(new[] { "F2", "F1" }, state.Observations.Select(record => record.Key));
        Assert.Single(state.Access);
    }

    [Fact]
    public void WhilePaused_TheChipStillDecidesWhatCounts()
    {
        var state = Loaded(observations: [], access: []);
        state.Device = ActivityDeviceKind.Anpr;
        state.Pause();

        Assert.False(state.Offer(Observation(1, -1), Now));           // a camera record, hidden by the chip
        Assert.True(state.Offer(PlateRecord(2, -1), Now));
        Assert.Equal(1, state.PausedNew);
    }

    // ---- the status line ------------------------------------------------

    [Fact]
    public void TheStatusLine_SaysWhatArrived_Once()
    {
        var state = Loaded(observations: [], access: []);
        state.Offer(Observation(1, -3), Now);
        state.Offer(Observation(2, -2), Now);
        state.Offer(PlateRecord(3, -2), Now);
        state.Offer(AccessRecord(4, -1), Now);

        Assert.Equal("3 new observations, 1 new access record", state.TakeAnnouncement());
        Assert.Equal("", state.TakeAnnouncement());                   // said once

        Assert.Equal("1 new observation", ActivityLiveState.Announcement(1, 0));
        Assert.Equal("2 new access records", ActivityLiveState.Announcement(0, 2));
        Assert.Equal("", ActivityLiveState.Announcement(0, 0));
    }

    [Fact]
    public void Find_ReadsBothPanels()
    {
        var state = Loaded(observations: [Observation(1, -5)], access: [AccessRecord(2, -3)]);

        Assert.Equal("F1", state.Find("F1")?.Key);
        Assert.Equal(ActivityPanelKind.Access, state.Find("F2")?.Panel);
        Assert.Null(state.Find("F99"));
    }

    // ---- what the browser remembers -------------------------------------

    [Fact]
    public void Prefs_RoundTrip_AndHoldOnlyTheFourChoices()
    {
        var prefs = new ActivityPrefs(50, 100, ActivityPrefs.CardsView, "anpr");

        Assert.Equal("{\"observations\":50,\"access\":100,\"view\":\"cards\",\"device\":\"anpr\"}", prefs.ToJson());
        Assert.Equal(prefs, ActivityPrefs.Parse(prefs.ToJson()));

        // "Show test records" is never remembered: the record has no place for it.
        Assert.Equal(
            new[] { "AccessCount", "Device", "ObservationCount", "View" },
            typeof(ActivityPrefs).GetProperties().Where(p => p.DeclaringType == typeof(ActivityPrefs) && !p.GetMethod!.IsStatic)
                .Select(p => p.Name).Where(name => name != "EqualityContract").OrderBy(name => name));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[1,2,3]")]
    [InlineData("\"cards\"")]
    [InlineData("{}")]
    [InlineData("{\"observations\":\"50\",\"access\":null,\"view\":7,\"device\":{}}")]
    [InlineData("{\"observations\":37,\"access\":-1,\"view\":\"<script>\",\"device\":\"../admin\"}")]
    public void Prefs_ThatAreNotThePagesOwnChoices_BecomeTheDefaults(string? stored)
    {
        Assert.Equal(ActivityPrefs.Default, ActivityPrefs.Parse(stored));
        Assert.Equal(new ActivityPrefs(10, 10, "rows", "all"), ActivityPrefs.Default);      // P4: rows are the default view
    }

    [Fact]
    public void Prefs_KeepWhatIsValid_AndDropTheRest()
    {
        var prefs = ActivityPrefs.Parse("{\"observations\":20,\"access\":999,\"view\":\"cards\",\"device\":\"nope\",\"extra\":true}");

        Assert.Equal(new ActivityPrefs(20, 10, "cards", "all"), prefs);

        // P4: "compact" (the old rows) reads as the new rows.
        Assert.Equal("rows", ActivityPrefs.Parse("{\"view\":\"compact\"}").View);
        Assert.Equal(ActivityPrefs.Default, ActivityPrefs.Parse("{\"view\":\"" + new string('x', 500) + "\"}"));   // oversized
    }

    [Fact]
    public void TheStorageScript_IsOneItem_InTryCatch_AndAsksTheServerNothing()
    {
        string script = ReadSource("CampusGuard.Web", "Components", "Pages", "Activity.razor.js");

        // P4: a new key, so a browser that remembered the old default (cards) opens on rows.
        Assert.Contains("const key = 'campusguard.activity.v2';", script);
        Assert.Contains("export function read()", script);
        Assert.Contains("export function write(value)", script);
        Assert.Equal(2, Regex.Matches(script, @"\btry \{").Count);
        Assert.Equal(2, Regex.Matches(script, @"\} catch \{").Count);
        Assert.Single(Regex.Matches(script, @"localStorage\.getItem\(key\)"));
        Assert.Single(Regex.Matches(script, @"localStorage\.setItem\(key, value\)"));
        Assert.DoesNotContain("fetch", script);
        Assert.DoesNotContain("http", script);
        Assert.DoesNotContain("cookie", script);
    }

    // Found in the hand check (UI-2): a snapshot whose file is gone drew the browser's broken
    // picture frame over the initials. P4: the page's pictures are the shared EvidencePicture,
    // whose own script and sheet hide such a picture; the page keeps no picture script.
    [Fact]
    public void APictureThatCannotLoad_IsHiddenByTheSharedPicture()
    {
        string script = ReadSource("CampusGuard.Web", "Components", "Pages", "Activity.razor.js");
        string shared = ReadSource("CampusGuard.Web", "Components", "UI", "EvidencePicture.razor.js");
        string sheet = ReadSource("CampusGuard.Web", "Components", "UI", "EvidencePicture.razor.css");
        string page = PageSource();

        Assert.DoesNotContain("watchPictures", script);
        Assert.DoesNotContain("watchPictures", page);
        Assert.DoesNotContain("<img", page);
        Assert.Contains("<EvidencePicture Small=\"small\" Large=\"large\" Tone=\"tone\" Src=\"@url\"", page);
        Assert.Contains("<EvidencePicture Small=\"small\" Wide=\"true\" Tone=\"Tone.Plate\" Src=\"@url\"", page);

        Assert.Contains("document.addEventListener('error', event => mark(event.target, true), true);", shared);
        Assert.Matches(@"\.uic-pic-img\[data-uic-missing\] \{\s*display: none;", sheet);

        // The row's thumbnail is the small size: no words in it, the name is beside it.
        Assert.Contains("@Picture(record, small: true)", page);
        Assert.Matches(@"\.uic-pic\.is-small \.uic-pic-word \{\s*display: none;\s*\}", sheet);
    }

    // Found in the hand check: the older sheet paints every paragraph in the muted
    // colour with !important, so a warning written as a paragraph lost its ink.
    [Fact]
    public void TextsWhoseColourMatters_AreNotParagraphs()
    {
        string page = PageSource();
        string empty = ReadSource("CampusGuard.Web", "Components", "UI", "EmptyState.razor");

        Assert.Equal(2, Regex.Matches(page, @"<div class=""act-notice[^""]*"" style=""@notice\.Tone\.Style\(\)"">@notice\.Text</div>").Count);
        Assert.Contains("<div class=\"act-problem\" role=\"alert\">", page);
        Assert.DoesNotMatch(@"<p class=""act-(notice|problem)", page);
        Assert.Contains("<div class=\"uic-none-h\">@Title</div>", empty);
    }

    // ---- how the page wires it ------------------------------------------

    [Fact]
    public void ThePage_SubscribesToBothStreamsOfTheFeed_WithItsLiveScope_AndLetsGoOfBoth()
    {
        string page = PageSource();

        Assert.Contains("LiveFeed.SubscribeAccessEvents(\"All activity\", ScopeService.ReadLiveScopeAsync, OnLiveAccessEventAsync)", page);
        Assert.Contains("LiveFeed.SubscribePlateEvents(\"All activity\", ScopeService.ReadLiveScopeAsync, OnLivePlateEventAsync)", page);
        Assert.Contains("_accessSubscription?.Dispose();", page);
        Assert.Contains("_plateSubscription?.Dispose();", page);
        Assert.Contains("LiveFeed.PublisherStateChanged -= OnPublisherStateChanged;", page);
        Assert.Contains("@implements IAsyncDisposable", page);
        Assert.DoesNotContain("HubConnection", page);                      // OPS-2 D17: pages never connect to the hub

        // Subscribed on first render (the interactive circuit), not while prerendering.
        int afterRender = page.IndexOf("protected override async Task OnAfterRenderAsync(bool firstRender)", StringComparison.Ordinal);
        int subscribe = page.IndexOf("SubscribeLiveFeed();", afterRender, StringComparison.Ordinal);
        int nextMethod = page.IndexOf("private async Task LoadAsync()", afterRender, StringComparison.Ordinal);
        Assert.True(afterRender > 0 && subscribe > afterRender && subscribe < nextMethod);
    }

    [Fact]
    public void APushedRecord_IsMappedByTheSameMapper_AndWaitsForTheTick()
    {
        string page = PageSource();

        Assert.Contains("log = new AccessAuthorityProjection(Database).Apply(log);", page);
        Assert.Contains("Enqueue(ActivityRecordMapper.From(log, _cameras));", page);
        Assert.Contains("Enqueue(ActivityRecordMapper.From(plate, _cameras));", page);

        // The handlers only queue: no render from a feed thread.
        foreach (string handler in new[] { "OnLiveAccessEventAsync(AccessLogDto log)", "OnLivePlateEventAsync(PlateEventDto plate)", "OnPublisherStateChanged()" })
        {
            int start = page.IndexOf("private Task " + handler, StringComparison.Ordinal);
            if (start < 0) start = page.IndexOf("private void " + handler, StringComparison.Ordinal);
            Assert.True(start >= 0, handler);
            int end = page.IndexOf("\n    private ", start + 10, StringComparison.Ordinal);
            Assert.DoesNotContain("StateHasChanged", page[start..end]);
            Assert.DoesNotContain("InvokeAsync", page[start..end]);
        }
    }

    [Fact]
    public void ThePage_RendersOnceASecondAtMost_ReloadsEveryTenSecondsOrMore_AndNotWhilePaused()
    {
        string page = PageSource();

        Assert.Contains("new PeriodicTimer(TimeSpan.FromSeconds(1))", page);
        Assert.Single(Regex.Matches(page, "new PeriodicTimer"));
        Assert.Contains("_reloadSeconds = Math.Max(Settings.Value.RefreshSeconds, 10);", page);
        Assert.Contains("if (!_state.Paused && ++_sinceReload >= _reloadSeconds)", page);
        Assert.Contains("Updates every @_reloadSeconds s", page);
        Assert.Contains("private bool IsLive => _accessSubscription != null && LiveFeed.IsPublisherConnected;", page);

        // One tick, one render: TickAsync ends in a single StateHasChanged.
        int tick = page.IndexOf("private async Task TickAsync()", StringComparison.Ordinal);
        int end = page.IndexOf("private async Task TogglePauseAsync()", tick, StringComparison.Ordinal);
        Assert.Single(Regex.Matches(page[tick..end], @"StateHasChanged\(\)"));
        Assert.Contains("if (++_sinceAnnouncement >= 10)", page[tick..end]);    // the status line: every ten seconds at most

        // Resume reloads and clears the count.
        int toggle = end;
        int toggleEnd = page.IndexOf("// ---- the user's choices", toggle, StringComparison.Ordinal);
        Assert.Matches(@"_state\.Resume\(\);\s*await LoadAsync\(\);", page[toggle..toggleEnd]);
    }

    [Fact]
    public void CardsAndRows_AreRealButtons_AndTheListsAreNotLiveRegions()
    {
        string page = PageSource();

        Assert.Contains("<button type=\"button\" class=\"act-rec-open\" aria-label=\"@ActivityView.OpenLabel(record, _now)\" @onclick=\"() => OpenDetails(record)\">", page);
        Assert.Matches(@"<button type=""button"" class=""act-open"" aria-label=""@ActivityView\.OpenLabel\(record, _now\)""\s+@onclick=""\(\) => OpenDetails\(record\)"" @onclick:stopPropagation=""true"">", page);
        Assert.DoesNotContain("@onclick=\"() => OpenDetails(record)\" tabindex", page);
        Assert.DoesNotContain("<div class=\"act-rec-open\"", page);

        Assert.DoesNotContain("aria-live", page);
        Assert.Single(Regex.Matches(page, "role=\"status\""));
        Assert.Contains("<p class=\"ui1-sr-only\" role=\"status\">@_announcement</p>", page);
    }

    [Fact]
    public void TheDrawer_IsTheSharedSideDrawer_AndOnlyAnAdminSeesDecisionAndScore()
    {
        string page = PageSource();

        Assert.Contains("<SideDrawer Open=\"_selected != null\" OnClose=\"CloseDetails\" Heading=\"@DetailsHeading\">", page);
        Assert.Contains("private void CloseDetails() => _selected = null;", page);

        int details = page.IndexOf("private RenderFragment Details(ActivityRecordDto record)", StringComparison.Ordinal);
        Assert.True(details > 0);
        string body = page[details..];

        int adminGate = body.IndexOf("@if (_ctx?.IsAdmin == true)", StringComparison.Ordinal);
        Assert.True(adminGate > 0);
        Assert.True(body.IndexOf("Stored decision", StringComparison.Ordinal) > adminGate);
        Assert.True(body.IndexOf("record.MatchScore", StringComparison.Ordinal) > adminGate);
        Assert.True(body.IndexOf("ActivityView.ScoreLine", StringComparison.Ordinal) > adminGate);
        Assert.DoesNotContain("MatchScore", page[..details]);              // nowhere else on the page
        Assert.DoesNotContain("record.Decision", page[..details]);

        Assert.Contains("@Picture(record, small: false, large: true)", body);
        Assert.Contains("ActivityView.DetailFields(record, _cameras)", body);
        Assert.Contains("Related record", body);

        // A reload replaces the lists, never the open record.
        int load = page.IndexOf("private async Task LoadAsync()", StringComparison.Ordinal);
        int loadEnd = page.IndexOf("private Task<ActivityFeedDto> ReadFeedAsync()", load, StringComparison.Ordinal);
        Assert.DoesNotContain("_selected", page[load..loadEnd]);
    }

    [Fact]
    public void TheChoices_AreSaved_ButShowTestRecordsNeverIs()
    {
        string page = PageSource();

        foreach (string setter in new[] { "SetCountAsync", "SetDeviceAsync", "SetViewAsync" })
        {
            int start = page.IndexOf("Task " + setter + "(", StringComparison.Ordinal);
            int end = page.IndexOf("\n    }", start, StringComparison.Ordinal);
            Assert.Contains("SavePrefsAsync()", page[start..end]);
        }

        int test = page.IndexOf("private Task SetShowTestAsync(ChangeEventArgs e)", StringComparison.Ordinal);
        int testEnd = page.IndexOf("\n    }", test, StringComparison.Ordinal);
        Assert.DoesNotContain("SavePrefsAsync", page[test..testEnd]);
        Assert.Contains("e.Value is true && _ctx?.IsAdmin == true", page[test..testEnd]);

        Assert.Contains("\"import\", \"./\" + Assets[\"Components/Pages/Activity.razor.js\"]", page);
        Assert.Contains("ActivityPrefs.Parse(await _module.InvokeAsync<string?>(\"read\"))", page);
    }

    [Fact]
    public void DetailFields_AreTheCardsFields_WithTheFullTimeAndTheKindOfRecord()
    {
        var gate = new CameraDevice { Name = "Main Gate", OperationalPurpose = CameraOperationalPurpose.FaceAccess };
        var record = Observation(1, -60) with { RegistrationNo = "REG-1", PersonType = "Staff", Direction = "Entry" };
        var fields = ActivityView.DetailFields(record, [gate]);

        Assert.Equal(
            new[] { "Name", "Outcome", "Time", "Record", "Person type", "Registration no", "Direction", "Device", "Device kind" },
            fields.Select(field => field.Label));
        Assert.Equal("09 Dec 2026, 14:29:00", fields.Single(field => field.Label == "Time").Value);
        Assert.Equal("Camera sighting", fields.Single(field => field.Label == "Record").Value);   // P4: plain words
        Assert.Equal("Camera", fields.Single(field => field.Label == "Device kind").Value);

        // P4: an ordinary camera's stored "Entry" is not a direction worth showing.
        Assert.DoesNotContain(ActivityView.DetailFields(record, []), field => field.Label == "Direction");

        Assert.Equal("Plate", ActivityView.DetailFields(PlateRecord(2, -1), [])[0].Label);
        Assert.Equal("Plate read", ActivityView.DetailFields(PlateRecord(2, -1), []).Single(field => field.Label == "Record").Value);
        Assert.Equal("Entry or exit record", ActivityView.DetailFields(AccessRecord(3, -1), []).Single(field => field.Label == "Record").Value);
        Assert.DoesNotContain(fields, field => field.Label.Contains("score", StringComparison.OrdinalIgnoreCase));
    }

    // P4: one table of every kind. Both lists as one, newest first, cut to the Show count;
    // a pushed record lands in it as it lands in its own list.
    [Fact]
    public void TheTable_IsBothListsAsOne_NewestFirst_CutToTheShowCount()
    {
        var observations = Enumerable.Range(1, 10).Select(i => Observation(i, -100 + i * 2)).ToList();
        var access = Enumerable.Range(11, 10).Select(i => AccessRecord(i, -101 + (i - 10) * 2)).ToList();
        var state = Loaded(observations, access);

        var rows = state.Records();
        Assert.Equal(10, rows.Count);
        Assert.Equal(
            observations.Concat(access).OrderByDescending(record => record.TimestampLocal).Take(10).Select(record => record.Key),
            rows.Select(record => record.Key));
        Assert.Contains(rows, record => record.Panel == ActivityPanelKind.Access);
        Assert.Contains(rows, record => record.Panel == ActivityPanelKind.Observations);
        Assert.Equal(20, state.Today);

        state.Offer(AccessRecord(30, 0), Now);
        Assert.Equal("F30", state.Records()[0].Key);
        Assert.Equal(10, state.Records().Count);

        state.ObservationCount = 20;
        state.AccessCount = 20;
        Assert.Equal(20, state.Records().Count);       // both lists are there to fill it
    }

    // ---- helpers -------------------------------------------------------

    private static ActivityLiveState Loaded(List<ActivityRecordDto> observations, List<ActivityRecordDto> access)
    {
        var state = new ActivityLiveState();
        state.Load(Feed(observations, access), Now);
        return state;
    }

    private static ActivityFeedDto Feed(List<ActivityRecordDto> observations, List<ActivityRecordDto> access)
    {
        var byDevice = observations.Concat(access)
            .GroupBy(record => record.DeviceKind)
            .ToDictionary(group => group.Key, group => group.Count());
        return new ActivityFeedDto(observations, observations.Count, access, access.Count, byDevice, byDevice.Keys.ToHashSet());
    }

    private static ActivityRecordDto Observation(int id, int secondsFromNow) => new(
        Key: "F" + id, RowId: id, TimestampLocal: Now.AddSeconds(secondsFromNow),
        Panel: ActivityPanelKind.Observations, DeviceKind: ActivityDeviceKind.Camera, DeviceName: "Main Gate",
        SourceDeviceId: "Main Gate", SubjectKind: ActivitySubjectKind.Person, DisplayName: "Amna Riaz",
        PersonId: 7, RegistrationNo: "", PersonType: "", Direction: "", Decision: "Grant",
        Category: "Normal", Outcome: ActivityOutcome.Recognised, EvidenceFile: null,
        RelatedEventId: null, IsSimulated: false, AuthorityRevoked: false, IsWatchlist: false, MatchScore: 0.7);

    private static ActivityRecordDto AccessRecord(int id, int secondsFromNow) => Observation(id, secondsFromNow) with
    {
        Panel = ActivityPanelKind.Access, DeviceKind = ActivityDeviceKind.FaceTerminal, DeviceName = "Gate 1 Terminal",
        SourceDeviceId = "Gate 1 Terminal", Direction = "Entry", Outcome = ActivityOutcome.EntryGranted
    };

    private static ActivityRecordDto PlateRecord(int id, int secondsFromNow) => Observation(id, secondsFromNow) with
    {
        Key = "V" + id, DeviceKind = ActivityDeviceKind.Anpr, DeviceName = "ANPR", SourceDeviceId = "ANPR",
        SubjectKind = ActivitySubjectKind.Vehicle, DisplayName = "LEB 5700", PersonId = null,
        Decision = "Observed", Outcome = ActivityOutcome.PlateRead, MatchScore = null
    };

    private static string PageSource() => ReadSource("CampusGuard.Web", "Components", "Pages", "Activity.razor");

    private static string ReadSource(params string[] parts)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "CampusGuard.slnx")))
            directory = directory.Parent;

        string root = directory?.FullName ?? throw new InvalidOperationException("CampusGuard.slnx was not found above the test folder.");
        return File.ReadAllText(Path.Combine([root, .. parts])).Replace("\r\n", "\n");
    }
}
