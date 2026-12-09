using CampusGuard.Core.Application.Alerts;
using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Application.Users;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Infrastructure.Persistence;
using CampusGuard.Web.Services;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.Logging.Abstractions;

namespace CampusGuard.Tests;

/// <summary>
/// UI-1: the one open-alert count of the shell (sidebar badge, top-bar bell,
/// alert drawer). It is the Alerts page's own query with the same window and
/// scope, recounted from the database every time.
/// </summary>
public class Ui1OpenAlertCounterTests
{
    [Fact]
    public async Task Count_IsTheNumberTheAlertsPageCountsAsOpen()
    {
        var db = new MockFaceDatabase();
        int first = db.SaveAlert(Alert("first"));
        db.SaveAlert(Alert("second"));
        db.SaveAlert(Alert("third"));
        Assert.True(db.AcknowledgeAlert(first));

        var mediator = new FakeMediator(db, UserScope.Unscoped);
        var counter = Counter(mediator, new CurrentActor("admin", AccessControl.Admin));

        Assert.Null(counter.Count);
        await counter.RefreshAsync();

        // What Alerts.razor shows as "open": its list, not acknowledged.
        var page = await mediator.Send(new GetRecentAlertsQuery(100, UserScope.Unscoped));
        Assert.Equal(page.Count(alert => !alert.IsAcknowledged), counter.Count);
        Assert.Equal(2, counter.Count);
    }

    [Fact]
    public async Task Refresh_RecountsFromTheDatabase_AndSaysSoOnceWhenTheNumberChanged()
    {
        var db = new MockFaceDatabase();
        int first = db.SaveAlert(Alert("first"));
        db.SaveAlert(Alert("second"));

        var counter = Counter(new FakeMediator(db, UserScope.Unscoped), new CurrentActor("operator", AccessControl.Operator));
        int changes = 0;
        counter.Changed += () => changes++;

        await counter.RefreshAsync();
        Assert.Equal(2, counter.Count);
        Assert.Equal(1, changes);

        await counter.RefreshAsync();
        Assert.Equal(1, changes);  // same number: nothing to redraw

        Assert.True(db.AcknowledgeAlert(first));
        await counter.RefreshAsync();
        Assert.Equal(1, counter.Count);
        Assert.Equal(2, changes);
    }

    [Fact]
    public async Task Count_UsesTheAccountsScope_AndTheSameWindowAsThePage()
    {
        var db = new MockFaceDatabase();
        var mediator = new FakeMediator(db, UserScope.Empty);
        var counter = Counter(mediator, new CurrentActor("operator", AccessControl.Operator));
        db.SaveAlert(Alert("not in this account's scope"));

        await counter.RefreshAsync();

        var query = Assert.Single(mediator.AlertQueries);
        Assert.Equal(OpenAlertCounter.Window, query.Limit);
        Assert.Same(UserScope.Empty, query.Scope);
        Assert.Equal(0, counter.Count);
        Assert.Equal(100, OpenAlertCounter.Window);
    }

    [Theory]
    [InlineData("viewer", AccessControl.Viewer)]
    [InlineData("", "")]
    [InlineData("operator", "")]
    public async Task AnAccountThatMayNotOpenAlerts_GetsNoNumber_AndNoQuery(string username, string role)
    {
        var db = new MockFaceDatabase();
        db.SaveAlert(Alert("open"));
        var mediator = new FakeMediator(db, UserScope.Unscoped);
        var counter = Counter(mediator, new CurrentActor(username, role));

        await counter.RefreshAsync();

        Assert.Null(counter.Count);
        Assert.Empty(mediator.AlertQueries);
    }

    [Fact]
    public async Task AFailedRead_ShowsNoNumber_AndDoesNotThrow()
    {
        var db = new MockFaceDatabase();
        db.SaveAlert(Alert("open"));
        var mediator = new FakeMediator(db, UserScope.Unscoped);
        var counter = Counter(mediator, new CurrentActor("admin", AccessControl.Admin));

        await counter.RefreshAsync();
        Assert.Equal(1, counter.Count);

        mediator.Fail = true;
        await counter.RefreshAsync();
        Assert.Null(counter.Count);
    }

    [Fact]
    public async Task AnOlderSlowerRefresh_DoesNotOverwriteANewerOne()
    {
        var db = new MockFaceDatabase();
        db.SaveAlert(Alert("first"));
        var gate = new TaskCompletionSource();
        var mediator = new FakeMediator(db, UserScope.Unscoped) { Gate = gate };
        var counter = Counter(mediator, new CurrentActor("admin", AccessControl.Admin));

        Task slow = counter.RefreshAsync();     // waits at the gate and answers late
        mediator.Gate = null;

        db.SaveAlert(Alert("second"));
        await counter.RefreshAsync();           // newer: reads 2
        Assert.Equal(2, counter.Count);

        mediator.Stale = 1;                     // what the slow one would have seen
        gate.SetResult();
        await slow;
        Assert.Equal(2, counter.Count);
    }

    [Fact]
    public void CountOpen_IsNotAcknowledged()
    {
        var now = DateTime.UtcNow;
        AlertDto Dto(int id, bool acknowledged) => new(id, now, now.ToLocalTime(), "Gate", "m", "High", acknowledged, null);

        Assert.Equal(2, OpenAlertCounter.CountOpen([Dto(1, false), Dto(2, true), Dto(3, false)]));
        Assert.Equal(0, OpenAlertCounter.CountOpen([]));
    }

    private static Alert Alert(string message) => new()
    {
        TimestampUtc = DateTime.UtcNow,
        AlertSource = "Gate A",
        Message = message,
        AlertLevel = "High"
    };

    private static OpenAlertCounter Counter(FakeMediator mediator, CurrentActor actor) =>
        new(mediator, new CurrentUserScopeService(new SignedOutState(), mediator, new FakeActor(actor)),
            NullLogger<OpenAlertCounter>.Instance);

    private sealed class SignedOutState : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync() =>
            Task.FromResult(new AuthenticationState(new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity())));
    }

    private sealed class FakeActor(CurrentActor actor) : ICurrentActor
    {
        public Task<CurrentActor> GetAsync(CancellationToken cancellationToken = default) => Task.FromResult(actor);
    }

    /// <summary>The scope query answers with a fixed scope; the alert query runs the real handler.</summary>
    private sealed class FakeMediator(MockFaceDatabase db, UserScope scope) : IMediator
    {
        public List<GetRecentAlertsQuery> AlertQueries { get; } = new();
        public bool Fail { get; set; }
        public TaskCompletionSource? Gate { get; set; }
        public int? Stale { get; set; }

        public async Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
        {
            if (request is GetUserScopeQuery)
                return (TResponse)(object)scope;

            var query = Assert.IsType<GetRecentAlertsQuery>(request);
            AlertQueries.Add(query);
            if (Fail) throw new InvalidOperationException("database is away");

            var gate = Gate;
            if (gate != null)
            {
                await gate.Task;
                if (Stale is int stale)
                {
                    var now = DateTime.UtcNow;
                    var old = Enumerable.Range(1, stale)
                        .Select(id => new AlertDto(id, now, now.ToLocalTime(), "Gate A", "stale", "High", false, null))
                        .ToList();
                    return (TResponse)(object)old;
                }
            }

            var alerts = await new GetRecentAlertsQueryHandler(db).Handle(query, cancellationToken);
            return (TResponse)(object)alerts;
        }
    }
}
