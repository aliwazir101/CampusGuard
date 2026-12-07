using System.Reflection;
using System.Security.Claims;
using System.Text.RegularExpressions;
using CampusGuard.Core.Application.Alerts;
using CampusGuard.Core.Application.Audit;
using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Application.Credentials.Commands;
using CampusGuard.Core.Application.Credentials.Queries;
using CampusGuard.Core.Application.Incidents;
using CampusGuard.Core.Application.Persons;
using CampusGuard.Core.Application.Persons.Commands;
using CampusGuard.Core.Application.Search;
using CampusGuard.Core.Application.Unknowns.Commands;
using CampusGuard.Core.Application.Unknowns.Queries;
using CampusGuard.Core.Application.Users;
using CampusGuard.Core.Application.Visitors.Commands;
using CampusGuard.Core.Application.Visitors.Queries;
using CampusGuard.Core.Domain.Common;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;
using CampusGuard.Infrastructure.Persistence;
using CampusGuard.Web.Configuration;
using CampusGuard.Web.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace CampusGuard.Tests;

/// <summary>
/// SEC-1 3b (decisions D13 and D15): the Sub Control Room scope applies to
/// commands (AuthorizationBehavior), to the lists the dashboard shows, and to
/// the evidence download endpoints. One rule set (<see cref="ScopeRules"/>)
/// serves all three, read from the database at request time, failing closed.
/// </summary>
public sealed class Sec1ScopeTests
{
    private const string OperatorName = "op.gate";
    private const string AdminName = "admin.gate";

    private static readonly Assembly CoreAssembly = typeof(IScopedRequest).Assembly;

    private static readonly string[] ScopedCommandNames =
    {
        "AcknowledgeAlertCommand",
        "AddIncidentLinkCommand",
        "AddIncidentNoteCommand",
        "ApproveVisitorCommand",
        "CreateIncidentCommand",
        "DeleteCredentialCommand",
        "DismissUnknownCommand",
        "EnrollPersonCommand",
        "FlagUnknownCommand",
        "MarkUnknownEnrolledCommand",
        "PreserveIncidentEvidenceCommand",
        "ProcessVisitorPassScanCommand",
        "RefreshIncidentEvidenceCommand",
        "RegisterVisitorCommand",
        "RejectVisitorCommand",
        "ReopenUnknownCommand",
        "RevokeVisitorPassCommand",
        "SaveCredentialCommand",
        "UnflagUnknownCommand",
        "UpdateIncidentCommand",
        "VisitorCheckInCommand",
        "VisitorCheckOutCommand"
    };

    // Operator-level requests that are deliberately NOT IScopedRequest, and why.
    private static readonly Dictionary<string, string> UnscopedOperatorRequests = new(StringComparer.Ordinal)
    {
        // The handler already refuses a person outside the account's scope
        // (Persons page D13 path), and the photos are uploaded, not evidence.
        ["EnrollPersonWithPhotosCommand"] = "handler-checked"
    };

    // One in-scope and one out-of-scope instance of every scoped command.
    private static readonly Dictionary<string, (Func<ScopeWorld, object> In, Func<ScopeWorld, object> Out)> Cases =
        new(StringComparer.Ordinal)
        {
            ["AcknowledgeAlertCommand"] = (
                w => new AcknowledgeAlertCommand(w.AlertIn),
                w => new AcknowledgeAlertCommand(w.AlertOut)),
            ["AddIncidentLinkCommand"] = (
                w => new AddIncidentLinkCommand(w.IncidentOwn, IncidentLinkTypes.UnknownPerson, w.UnknownIn, "k", "Unknown", OperatorName, AccessControl.Operator),
                w => new AddIncidentLinkCommand(w.IncidentOwn, IncidentLinkTypes.UnknownPerson, w.UnknownOut, "k", "Unknown", OperatorName, AccessControl.Operator)),
            ["AddIncidentNoteCommand"] = (
                w => new AddIncidentNoteCommand(w.IncidentLinked, "note", OperatorName, AccessControl.Operator),
                w => new AddIncidentNoteCommand(w.IncidentOut, "note", OperatorName, AccessControl.Operator)),
            ["ApproveVisitorCommand"] = (
                w => new ApproveVisitorCommand(w.VisitorIn),
                w => new ApproveVisitorCommand(w.VisitorOut)),
            ["CreateIncidentCommand"] = (
                w => NewIncident(unknownId: w.UnknownIn),
                w => NewIncident(unknownId: w.UnknownOut)),
            ["DeleteCredentialCommand"] = (
                w => new DeleteCredentialCommand(w.CredentialIn),
                w => new DeleteCredentialCommand(w.CredentialOut)),
            ["DismissUnknownCommand"] = (
                w => new DismissUnknownCommand(w.UnknownIn),
                w => new DismissUnknownCommand(w.UnknownOut)),
            ["EnrollPersonCommand"] = (
                w => new EnrollPersonCommand("New Person", "R-NEW", "Staff", "unknown_in.jpg", "unused"),
                w => new EnrollPersonCommand("New Person", "R-NEW", "Staff", "unknown_out.jpg", "unused")),
            ["FlagUnknownCommand"] = (
                w => new FlagUnknownCommand(w.UnknownIn),
                w => new FlagUnknownCommand(w.UnknownOut)),
            ["MarkUnknownEnrolledCommand"] = (
                w => new MarkUnknownEnrolledCommand(w.UnknownIn, w.InPerson),
                w => new MarkUnknownEnrolledCommand(w.UnknownOut, w.InPerson)),
            ["PreserveIncidentEvidenceCommand"] = (
                w => new PreserveIncidentEvidenceCommand(w.IncidentOwn, "hold", OperatorName, AccessControl.Operator),
                w => new PreserveIncidentEvidenceCommand(w.IncidentOut, "hold", OperatorName, AccessControl.Operator)),
            ["ProcessVisitorPassScanCommand"] = (
                w => new ProcessVisitorPassScanCommand("PASS-IN", "GATE-A", "In"),
                w => new ProcessVisitorPassScanCommand("PASS-IN", "GATE-B", "In")),
            ["RefreshIncidentEvidenceCommand"] = (
                w => new RefreshIncidentEvidenceCommand(w.IncidentLinked, OperatorName, AccessControl.Operator),
                w => new RefreshIncidentEvidenceCommand(w.IncidentOut, OperatorName, AccessControl.Operator)),
            ["RegisterVisitorCommand"] = (
                w => NewVisitor(w.InPerson),
                w => NewVisitor(w.OutPerson)),
            ["RejectVisitorCommand"] = (
                w => new RejectVisitorCommand(w.VisitorIn),
                w => new RejectVisitorCommand(w.VisitorOut)),
            ["ReopenUnknownCommand"] = (
                w => new ReopenUnknownCommand(w.UnknownIn),
                w => new ReopenUnknownCommand(w.UnknownOut)),
            ["RevokeVisitorPassCommand"] = (
                w => new RevokeVisitorPassCommand(w.VisitorIn),
                w => new RevokeVisitorPassCommand(w.VisitorOut)),
            ["SaveCredentialCommand"] = (
                w => new SaveCredentialCommand(CredentialFor(w.CredentialIn, w.InPerson)),
                w => new SaveCredentialCommand(CredentialFor(0, w.OutPerson))),
            ["UnflagUnknownCommand"] = (
                w => new UnflagUnknownCommand(w.UnknownIn),
                w => new UnflagUnknownCommand(w.UnknownOut)),
            ["UpdateIncidentCommand"] = (
                w => UpdateIncident(w.IncidentOwn, w.GateA),
                w => UpdateIncident(w.IncidentOut, w.GateA)),
            ["VisitorCheckInCommand"] = (
                w => new VisitorCheckInCommand(w.VisitorIn, "Gate A"),
                w => new VisitorCheckInCommand(w.VisitorOut, "Gate A")),
            ["VisitorCheckOutCommand"] = (
                w => new VisitorCheckOutCommand(w.VisitorIn),
                w => new VisitorCheckOutCommand(w.VisitorOut))
        };

    public static TheoryData<string> ScopedCommands()
    {
        var data = new TheoryData<string>();
        foreach (string name in ScopedCommandNames)
            data.Add(name);
        return data;
    }

    // ------------------------------------------------------------- inventory

    [Fact]
    public void ScopedRequests_AreExactlyTheD13CommandSet()
    {
        var actual = CoreAssembly.GetTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false } && typeof(IScopedRequest).IsAssignableFrom(t))
            .Select(t => t.Name)
            .OrderBy(n => n, StringComparer.Ordinal);

        Assert.Equal(ScopedCommandNames.OrderBy(n => n, StringComparer.Ordinal), actual);
        Assert.Equal(ScopedCommandNames.OrderBy(n => n, StringComparer.Ordinal), Cases.Keys.OrderBy(n => n, StringComparer.Ordinal));
    }

    [Fact]
    public void EveryOperatorLevelRequest_IsScoped_OrOnTheExplicitList()
    {
        var operatorLevel = CoreAssembly.GetTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false } && typeof(IAuthorizedRequest).IsAssignableFrom(t))
            .Where(t => RequestAuthorization.RequiredRole(t) == AccessControl.Operator)
            .ToList();

        Assert.NotEmpty(operatorLevel);
        foreach (var type in operatorLevel)
        {
            Assert.True(
                typeof(IScopedRequest).IsAssignableFrom(type) || UnscopedOperatorRequests.ContainsKey(type.Name),
                $"{type.Name} is an Operator-level request without a D13 scope rule.");
        }

        foreach (string name in UnscopedOperatorRequests.Keys)
            Assert.Contains(operatorLevel, t => t.Name == name);
    }

    // -------------------------------------------------------------- commands

    [Theory]
    [MemberData(nameof(ScopedCommands))]
    public async Task ScopedCommand_RunsInScope_IsRefusedAndAuditedOutOfScope(string name)
    {
        var w = new ScopeWorld();
        var (inside, outside) = Cases[name];

        var allowed = await RunAsync(inside(w), w.OperatorActor, w.Db);
        Assert.Null(allowed.Error);
        Assert.True(allowed.Ran);
        Assert.DoesNotContain(w.Db.GetRecentAuditEntries(50), e => e.Action == AuditActions.AccessDenied);

        var refused = await RunAsync(outside(w), w.OperatorActor, w.Db);
        Assert.False(refused.Ran);
        var denied = Assert.IsType<AccessDeniedException>(refused.Error);
        Assert.Equal(RequestAuthorization.OutOfScope, denied.Reason);
        var row = Assert.Single(w.Db.GetRecentAuditEntries(50), e => e.Action == AuditActions.AccessDenied);
        Assert.Equal(OperatorName, row.Username);
        Assert.StartsWith(name, row.Target);
        Assert.Equal(RequestAuthorization.OutOfScope, row.Details);
    }

    [Theory]
    [MemberData(nameof(ScopedCommands))]
    public async Task ScopedCommand_AdminAndWorker_AreNotScoped(string name)
    {
        var w = new ScopeWorld();
        var outside = Cases[name].Out;

        var admin = await RunAsync(outside(w), new CurrentActor(AdminName, AccessControl.Admin), w.Db);
        Assert.Null(admin.Error);
        Assert.True(admin.Ran);

        var worker = await RunAsync(outside(w), CurrentActor.System, w.Db);
        Assert.Null(worker.Error);
        Assert.True(worker.Ran);
    }

    [Fact]
    public async Task ScopeIsReadFromTheDatabase_PerRequest_AndFailsClosed()
    {
        var w = new ScopeWorld();
        var ack = new AcknowledgeAlertCommand(w.AlertIn);
        Assert.True((await RunAsync(ack, w.OperatorActor, w.Db)).Ran);

        // Unassigning the camera takes effect on the next request.
        w.Db.SetUserCameras(w.OperatorId, Array.Empty<string>());
        var refused = await RunAsync(ack, w.OperatorActor, w.Db);
        Assert.False(refused.Ran);
        Assert.IsType<AccessDeniedException>(refused.Error);

        // An Operator the database no longer holds as active has no scope.
        w.Db.SetUserCameras(w.OperatorId, new[] { "Gate A" });
        var user = w.Db.GetUserByUsername(OperatorName)!;
        user.IsActive = false;
        w.Db.SaveUser(user);
        Assert.False((await RunAsync(ack, w.OperatorActor, w.Db)).Ran);

        // A scope check that throws is a refusal, not a pass.
        user.IsActive = true;
        w.Db.SaveUser(user);
        Assert.True((await RunAsync(ack, w.OperatorActor, w.Db)).Ran);
        var broken = await RunAsync(ack, w.OperatorActor, ThrowingScopeDatabase(w.Db));
        Assert.False(broken.Ran);
        Assert.Contains("scope check failed", Assert.IsType<AccessDeniedException>(broken.Error).Reason);
    }

    [Fact]
    public async Task CreateIncident_EachNamedTargetMustBeInScope()
    {
        var w = new ScopeWorld();

        async Task<bool> Allowed(CreateIncidentCommand c) => (await RunAsync(c, w.OperatorActor, w.Db)).Ran;

        Assert.True(await Allowed(NewIncident()));
        Assert.True(await Allowed(NewIncident(cameraId: "Gate A")));
        Assert.False(await Allowed(NewIncident(cameraId: "Gate B")));
        Assert.True(await Allowed(NewIncident(alertId: w.AlertIn)));
        Assert.False(await Allowed(NewIncident(alertId: w.AlertOut)));
        Assert.False(await Allowed(NewIncident(alertId: w.AlertNone)));
        Assert.True(await Allowed(NewIncident(accessLogId: w.LogIn)));
        Assert.False(await Allowed(NewIncident(accessLogId: w.LogOut)));

        // A person outside the scope may be named only through an in-scope event of theirs.
        Assert.True(await Allowed(NewIncident(personId: w.InPerson)));
        Assert.False(await Allowed(NewIncident(personId: w.OutPerson)));
        Assert.True(await Allowed(NewIncident(personId: w.OutPerson, accessLogId: w.LogIn)));
        Assert.True(await Allowed(NewIncident(personId: w.OutPerson, alertId: w.AlertIn)));
        Assert.False(await Allowed(NewIncident(personId: w.OutPerson, accessLogId: w.LogOut)));
        Assert.False(await Allowed(NewIncident(personId: w.Stranger, accessLogId: w.LogIn)));

        // Every named target counts: one out-of-scope target refuses the request.
        Assert.False(await Allowed(NewIncident(unknownId: w.UnknownIn, cameraId: "Gate B")));
    }

    [Fact]
    public async Task UpdateIncident_CameraReferenceMustBeInScope_OnlyWhenItChanges()
    {
        var w = new ScopeWorld();

        Assert.True((await RunAsync(UpdateIncident(w.IncidentOwn, w.GateA), w.OperatorActor, w.Db)).Ran);
        Assert.False((await RunAsync(UpdateIncident(w.IncidentOwn, w.GateB), w.OperatorActor, w.Db)).Ran);
        Assert.True((await RunAsync(UpdateIncident(w.IncidentOwn, w.GateB, updateCamera: false), w.OperatorActor, w.Db)).Ran);
        Assert.True((await RunAsync(UpdateIncident(w.IncidentOwn, null), w.OperatorActor, w.Db)).Ran);
    }

    [Fact]
    public async Task SaveCredential_CannotMoveAnotherControlRoomsCredential()
    {
        var w = new ScopeWorld();

        Assert.True((await RunAsync(new SaveCredentialCommand(CredentialFor(0, w.InPerson)), w.OperatorActor, w.Db)).Ran);
        Assert.False((await RunAsync(new SaveCredentialCommand(CredentialFor(w.CredentialOut, w.InPerson)), w.OperatorActor, w.Db)).Ran);
        Assert.False((await RunAsync(new SaveCredentialCommand(CredentialFor(w.CredentialIn, w.OutPerson)), w.OperatorActor, w.Db)).Ran);
        Assert.False((await RunAsync(new SaveCredentialCommand(CredentialFor(0, null)), w.OperatorActor, w.Db)).Ran);
    }

    [Fact]
    public async Task EnrollFromUnknown_FullFrameName_IsOwnedByItsCrop()
    {
        var w = new ScopeWorld();

        Assert.True((await RunAsync(new EnrollPersonCommand("N", "R", "Staff", "unknown_full_in.jpg", "x"), w.OperatorActor, w.Db)).Ran);
        Assert.False((await RunAsync(new EnrollPersonCommand("N", "R", "Staff", "unknown_full_out.jpg", "x"), w.OperatorActor, w.Db)).Ran);
        Assert.False((await RunAsync(new EnrollPersonCommand("N", "R", "Staff", "unknown_orphan.jpg", "x"), w.OperatorActor, w.Db)).Ran);
        Assert.False((await RunAsync(new EnrollPersonCommand("N", "R", "Staff", "", "x"), w.OperatorActor, w.Db)).Ran);
    }

    // ----------------------------------------------------------------- rules

    [Fact]
    public void ForUser_AdminIsUnscoped_MissingOrInactiveIsEmpty_OperatorCarriesItsName()
    {
        var w = new ScopeWorld();

        Assert.True(ScopeRules.ForUsername(w.Db, AdminName).IsUnscoped);
        Assert.Same(UserScope.Empty, ScopeRules.ForUsername(w.Db, "nobody"));
        Assert.Same(UserScope.Empty, ScopeRules.ForUsername(w.Db, ""));

        var scope = ScopeRules.ForUsername(w.Db, " OP.GATE ");
        Assert.False(scope.IsUnscoped);
        Assert.Equal(OperatorName, scope.Username);
        Assert.Equal(new[] { "Gate A" }, scope.CameraNames);
        Assert.Equal(new[] { w.InPerson }, scope.PersonIds);

        var user = w.Db.GetUserByUsername(OperatorName)!;
        user.IsActive = false;
        w.Db.SaveUser(user);
        Assert.Same(UserScope.Empty, ScopeRules.ForUsername(w.Db, OperatorName));
    }

    [Fact]
    public void AlertRule_AccessLogUnion_ObservationGroupCamera_NoCameraIsMainControlRoomOnly()
    {
        var w = new ScopeWorld();
        var scope = w.OperatorScope;

        Assert.True(ScopeRules.AllowsAlert(scope, w.Db, w.Db.GetAlertById(w.AlertIn)));
        Assert.True(ScopeRules.AllowsAlert(scope, w.Db, w.Db.GetAlertById(w.AlertPersonOnB)));
        Assert.False(ScopeRules.AllowsAlert(scope, w.Db, w.Db.GetAlertById(w.AlertOut)));
        Assert.False(ScopeRules.AllowsAlert(scope, w.Db, w.Db.GetAlertById(w.AlertNone)));
        Assert.False(ScopeRules.AllowsAlert(scope, w.Db, null));
        Assert.True(ScopeRules.AllowsAlert(UserScope.Unscoped, w.Db, w.Db.GetAlertById(w.AlertNone)));

        int groupA = w.ObservationAlert("Gate A");
        int groupB = w.ObservationAlert("Gate B");
        Assert.True(ScopeRules.AllowsAlert(scope, w.Db, null, w.Db.GetObservationAlertGroup(groupA)));
        Assert.False(ScopeRules.AllowsAlert(scope, w.Db, null, w.Db.GetObservationAlertGroup(groupB)));
        Assert.False(ScopeRules.AllowsAlert(scope, w.Db, null, null));
    }

    [Fact]
    public void IncidentRule_CreatorOrAnyInScopeLink_PlateLinksNeverCount()
    {
        var w = new ScopeWorld();
        var scope = w.OperatorScope;

        Assert.True(ScopeRules.AllowsIncident(scope, w.Db, w.Db.GetIncidentById(w.IncidentOwn)));
        Assert.True(ScopeRules.AllowsIncident(scope, w.Db, w.Db.GetIncidentById(w.IncidentLinked)));
        Assert.False(ScopeRules.AllowsIncident(scope, w.Db, w.Db.GetIncidentById(w.IncidentOut)));
        Assert.False(ScopeRules.AllowsIncident(scope, w.Db, w.Db.GetIncidentById(w.IncidentPlateOnly)));
        Assert.False(ScopeRules.AllowsIncident(scope, w.Db, null));
        Assert.False(ScopeRules.AllowsIncident(UserScope.Empty, w.Db, w.Db.GetIncidentById(w.IncidentOwn)));

        Assert.True(ScopeRules.AllowsIncidentLink(scope, w.Db, IncidentLinkTypes.Camera, w.GateA));
        Assert.False(ScopeRules.AllowsIncidentLink(scope, w.Db, IncidentLinkTypes.Camera, w.GateB));
        Assert.True(ScopeRules.AllowsIncidentLink(scope, w.Db, IncidentLinkTypes.Person, w.InPerson));
        Assert.True(ScopeRules.AllowsIncidentLink(scope, w.Db, IncidentLinkTypes.AccessLog, w.LogPersonOnB));
        Assert.True(ScopeRules.AllowsIncidentLink(scope, w.Db, IncidentLinkTypes.PlateEvent, w.PlateIn));
        Assert.False(ScopeRules.AllowsIncidentLink(scope, w.Db, IncidentLinkTypes.PlateEvent, w.PlateOut));
        Assert.True(ScopeRules.AllowsIncidentLink(scope, w.Db, IncidentLinkTypes.Visitor, w.VisitorIn));
        Assert.False(ScopeRules.AllowsIncidentLink(scope, w.Db, IncidentLinkTypes.VehiclePlate, 0));
        Assert.False(ScopeRules.AllowsIncidentLink(scope, w.Db, "Something", w.GateA));
    }

    [Fact]
    public void GateRule_CameraNameOrAccessPoint_OfAnInScopeCamera()
    {
        var w = new ScopeWorld();
        var cameras = w.Db.GetCameras().ToList();

        Assert.True(ScopeRules.AllowsGate(w.OperatorScope, cameras, "Gate A"));
        Assert.True(ScopeRules.AllowsGate(w.OperatorScope, cameras, " gate-a "));
        Assert.False(ScopeRules.AllowsGate(w.OperatorScope, cameras, "Gate B"));
        Assert.False(ScopeRules.AllowsGate(w.OperatorScope, cameras, "GATE-B"));
        Assert.False(ScopeRules.AllowsGate(w.OperatorScope, cameras, "Unlisted Gate"));
        Assert.False(ScopeRules.AllowsGate(w.OperatorScope, cameras, ""));
        Assert.True(ScopeRules.AllowsGate(UserScope.Unscoped, cameras, "Unlisted Gate"));
    }

    // ----------------------------------------------------------------- lists

    [Fact]
    public async Task Lists_ShowOnlyInScopeRecords_AndUnscopedSeesEverything()
    {
        var w = new ScopeWorld();
        var scope = w.OperatorScope;

        var visitors = new GetVisitorsQueryHandler(w.Db);
        Assert.Equal(new[] { w.VisitorIn }, (await visitors.Handle(new GetVisitorsQuery(scope), default)).Select(v => v.Id));
        Assert.Equal(2, (await visitors.Handle(new GetVisitorsQuery(), default)).Count);

        var unknowns = new GetUnknownReviewQueueQueryHandler(w.Db);
        var scopedUnknowns = (await unknowns.Handle(new GetUnknownReviewQueueQuery(scope), default)).Select(u => u.Id).ToList();
        Assert.Contains(w.UnknownIn, scopedUnknowns);
        Assert.DoesNotContain(w.UnknownOut, scopedUnknowns);
        Assert.Contains(w.UnknownOut, (await unknowns.Handle(new GetUnknownReviewQueueQuery(), default)).Select(u => u.Id));

        var credentials = new GetCredentialsQueryHandler(w.Db);
        Assert.Equal(new[] { w.CredentialIn }, (await credentials.Handle(new GetCredentialsQuery(scope), default)).Select(c => c.Id));
        Assert.Equal(2, (await credentials.Handle(new GetCredentialsQuery(), default)).Count);

        var alerts = new GetRecentAlertsQueryHandler(w.Db);
        var scopedAlerts = (await alerts.Handle(new GetRecentAlertsQuery(100, scope), default)).Select(a => a.Id).ToList();
        Assert.Equal(new[] { w.AlertIn, w.AlertPersonOnB }.OrderBy(i => i), scopedAlerts.OrderBy(i => i));
        Assert.Equal(4, (await alerts.Handle(new GetRecentAlertsQuery(100), default)).Count);

        var incidents = new GetIncidentsQueryHandler(w.Db);
        var scopedIncidents = (await incidents.Handle(new GetIncidentsQuery(500, scope), default)).Select(i => i.Id).ToList();
        Assert.Equal(new[] { w.IncidentOwn, w.IncidentLinked }.OrderBy(i => i), scopedIncidents.OrderBy(i => i));
        Assert.Equal(4, (await incidents.Handle(new GetIncidentsQuery(), default)).Count);

        var details = new GetIncidentDetailsQueryHandler(w.Db);
        Assert.NotNull(await details.Handle(new GetIncidentDetailsQuery(w.IncidentLinked, scope), default));
        Assert.Null(await details.Handle(new GetIncidentDetailsQuery(w.IncidentOut, scope), default));
        Assert.NotNull(await details.Handle(new GetIncidentDetailsQuery(w.IncidentOut), default));

        var context = new GetAlertIncidentContextQueryHandler(w.Db);
        Assert.NotNull(await context.Handle(new GetAlertIncidentContextQuery(w.AlertIn, scope), default));
        Assert.Null(await context.Handle(new GetAlertIncidentContextQuery(w.AlertOut, scope), default));
        Assert.NotNull(await context.Handle(new GetAlertIncidentContextQuery(w.AlertOut), default));
    }

    [Fact]
    public async Task AlertObservations_AreEmptyForAnAlertOutsideTheScope()
    {
        var w = new ScopeWorld();
        int groupA = w.ObservationAlert("Gate A");
        int groupB = w.ObservationAlert("Gate B");
        var handler = new GetAlertObservationsQueryHandler(w.Db);

        Assert.NotEmpty(await handler.Handle(new GetAlertObservationsQuery(groupA, Scope: w.OperatorScope), default));
        Assert.Empty(await handler.Handle(new GetAlertObservationsQuery(groupB, Scope: w.OperatorScope), default));
        Assert.NotEmpty(await handler.Handle(new GetAlertObservationsQuery(groupB), default));
    }

    [Fact]
    public async Task GlobalSearch_PersonsCamerasAndCredentials_FollowTheScope()
    {
        var w = new ScopeWorld();
        var search = new GlobalSearchQueryHandler(w.Db);

        var people = await search.Handle(new GlobalSearchQuery("Scope", 20, w.OperatorScope), default);
        Assert.Contains(people, h => h.Kind == "Person" && h.Title.Contains("Scope Inside"));
        Assert.DoesNotContain(people, h => h.Kind == "Person" && h.Title.Contains("Scope Outside"));

        var cameras = await search.Handle(new GlobalSearchQuery("Gate", 20, w.OperatorScope), default);
        Assert.Contains(cameras, h => h.Kind == "Camera" && h.Title == "Gate A");
        Assert.DoesNotContain(cameras, h => h.Kind == "Camera" && h.Title == "Gate B");

        var credentials = await search.Handle(new GlobalSearchQuery("CARD", 20, w.OperatorScope), default);
        Assert.Contains(credentials, h => h.Kind == "Credential" && h.Title.Contains("CARD-IN"));
        Assert.DoesNotContain(credentials, h => h.Kind == "Credential" && h.Title.Contains("CARD-OUT"));

        var everyone = await search.Handle(new GlobalSearchQuery("Scope", 20), default);
        Assert.Contains(everyone, h => h.Kind == "Person" && h.Title.Contains("Scope Outside"));
    }

    // --------------------------------------------------------------- evidence

    [Fact]
    public void EvidenceOwners_AndPersonSeenOnCameras_Mock()
    {
        AssertEvidenceLookups(new MockFaceDatabase());
    }

    [Fact]
    public void EvidenceOwners_AndPersonSeenOnCameras_Sqlite_WithFileColumnIndexes()
    {
        string path = TestTempRoot.NewPath("sec1-scope-evidence", ".db");
        try
        {
            using (var db = new SqliteFaceDatabase(NullLogger<SqliteFaceDatabase>.Instance, path))
                AssertEvidenceLookups(db);

            using var connection = new SqliteConnection($"Data Source={path};Pooling=False");
            connection.Open();
            var indexes = new HashSet<string>(StringComparer.Ordinal);
            foreach (string table in new[] { "AccessLogs", "UnknownPersons", "PlateEvents" })
            {
                using var cmd = connection.CreateCommand();
                cmd.CommandText = $"PRAGMA index_list({table});";
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                    indexes.Add(reader.GetString(1));
            }

            foreach (string index in EvidenceIndexes)
                Assert.Contains(index, indexes);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            TestTempRoot.TryDelete(path, includeSiblings: true);
        }
    }

    [Fact]
    public void Postgres_HasTheSameLookups_Indexes_AndTheAccessLogCategoryColumn()
    {
        string source = RepoText("CampusGuard.Infrastructure", "Persistence", "PostgreSqlFaceDatabase.cs");

        foreach (string index in EvidenceIndexes)
            Assert.Contains($"CREATE INDEX IF NOT EXISTS {index} ON", source);
        Assert.Contains("public IReadOnlyList<EvidenceOwner> FindEvidenceOwners(string fileName)", source);
        Assert.Contains("public bool PersonSeenOnCameras(int personId, IReadOnlyCollection<string> cameraNames)", source);

        // The old CLAUDE.md "known gap": Postgres AccessLogs had no Category.
        Assert.Contains("ALTER TABLE AccessLogs ADD COLUMN IF NOT EXISTS Category", source);
        var inserts = Regex.Matches(source, @"INSERT INTO AccessLogs \(([^)]*)\)");
        Assert.NotEmpty(inserts);
        Assert.All(inserts, m => Assert.Contains("Category", m.Groups[1].Value));
    }

    [Fact]
    public async Task EvidenceEndpoints_ServeOnlyInScopeFiles_AndAnswer404Otherwise()
    {
        var w = new ScopeWorld();
        string root = TestTempRoot.NewDirectory("sec1-scope-endpoints");
        try
        {
            await using var host = await EvidenceHost.StartAsync(root, w);
            var op = w.Principal(OperatorName);
            var admin = w.Principal(AdminName);

            var operatorExpectations = new (string Path, int Status)[]
            {
                ("/snapshots/match_in.jpg", 200),            // camera in scope
                ("/snapshots/match_person_b.jpg", 200),      // person in scope, other camera
                ("/snapshots/match_out.jpg", 404),
                ("/snapshots/unknown_in.jpg", 200),
                ("/snapshots/unknown_full_in.jpg", 200),     // owned through its crop
                ("/snapshots/unknown_out.jpg", 404),
                ("/snapshots/unknown_full_out.jpg", 404),
                ("/snapshots/unknown_orphan.jpg", 404),      // no owner record: Main Control Room only
                ("/plate-snapshots/plate_in.jpg", 200),
                ("/plate-snapshots/plate_out.jpg", 404),
                ("/clips/clip_in.mp4", 200),
                ("/clips/clip_out.mp4", 404),
                ("/clips/clip_plate_in.mp4", 200),
                ($"/enrollment-photo/{w.InPerson}", 200),   // assigned person
                ($"/enrollment-photo/{w.OutPerson}", 200),  // seen on an in-scope camera
                ($"/enrollment-photo/{w.Stranger}", 404),
                ($"/enrollment-photo/{w.InPerson}/1.jpg", 200),   // REC-1 R2b: one named template file
                ($"/enrollment-photo/{w.Stranger}/1.jpg", 404)
            };

            foreach (var (path, status) in operatorExpectations)
                Assert.True(status == await host.GetAsync(path, op), $"{path} for the Operator");

            foreach (var (path, _) in operatorExpectations)
                Assert.True(200 == await host.GetAsync(path, admin), $"{path} for the Admin");

            Assert.Equal(404, await host.GetAsync("/snapshots/match_in.jpg", new ClaimsPrincipal(new ClaimsIdentity())));

            // The template-file route serves bare image names from the PersonId folder only.
            foreach (string bad in new[] { "missing.jpg", "1.txt", "..", "..\\1.jpg", "sub\\1.jpg", " " })
                Assert.True(404 == await host.GetAsync($"/enrollment-photo/{w.InPerson}/{bad}", admin), $"template file '{bad}'");
            Assert.Equal(404, await host.GetAsync($"/enrollment-photo/{w.InPerson}/1.jpg", new ClaimsPrincipal(new ClaimsIdentity())));

            // REC-1 R2c: every evidence route answers no-store, served or refused.
            foreach (string path in new[]
                     {
                         "/snapshots/match_in.jpg", "/plate-snapshots/plate_in.jpg", "/clips/clip_in.mp4",
                         $"/enrollment-photo/{w.InPerson}", $"/enrollment-photo/{w.InPerson}/1.jpg",
                         "/snapshots/match_out.jpg", $"/enrollment-photo/{w.Stranger}/1.jpg"
                     })
            {
                var sent = await host.SendAsync(path, op);
                Assert.True(EvidenceEndpoints.NoStoreCacheControl == sent.Response.Headers.CacheControl.ToString(), $"{path} Cache-Control");
                Assert.Equal("no-cache", sent.Response.Headers.Pragma.ToString());
                Assert.Equal("0", sent.Response.Headers.Expires.ToString());
            }

            // The scope is read at request time: a changed assignment applies at once.
            w.Db.SetUserCameras(w.OperatorId, Array.Empty<string>());
            Assert.Equal(404, await host.GetAsync("/snapshots/match_in.jpg", op));
            Assert.Equal(200, await host.GetAsync("/snapshots/match_person_b.jpg", op));
            Assert.Equal(404, await host.GetAsync($"/enrollment-photo/{w.OutPerson}", op));

            var user = w.Db.GetUserByUsername(OperatorName)!;
            user.IsActive = false;
            w.Db.SaveUser(user);
            Assert.Equal(404, await host.GetAsync("/snapshots/match_person_b.jpg", op));
        }
        finally
        {
            TestTempRoot.TryDelete(root);
        }
    }

    // ---------------------------------------------------------- source guards

    [Fact]
    public void WebCallSites_OfScopedListQueries_PassTheAccountScope()
    {
        string web = Path.Combine(RepoRoot(), "CampusGuard.Web");
        var pattern = new Regex(
            @"new (GetRecentAlertsQuery|GetAlertObservationsQuery|GetCredentialsQuery|GetIncidentsQuery|GetIncidentDetailsQuery|GetAlertIncidentContextQuery|GlobalSearchQuery|GetUnknownReviewQueueQuery|GetVisitorsQuery)\(");
        int sites = 0;
        foreach (string file in Directory.EnumerateFiles(web, "*.*", SearchOption.AllDirectories)
                     .Where(f => f.EndsWith(".razor", StringComparison.Ordinal) || f.EndsWith(".cs", StringComparison.Ordinal))
                     .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") &&
                                 !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")))
        {
            foreach (string line in File.ReadAllLines(file))
            {
                if (!pattern.IsMatch(line))
                    continue;
                sites++;
                Assert.True(line.Contains("Scope", StringComparison.Ordinal), $"{Path.GetFileName(file)}: {line.Trim()}");
            }
        }

        Assert.True(sites >= 12, $"expected the known call sites, found {sites}");
    }

    [Fact]
    public void EvidenceRoutes_AllAskEvidenceAccess()
    {
        string program = RepoText("CampusGuard.Web", "Program.cs");
        Assert.Contains("app.MapEvidenceClips();", program);
        Assert.Contains("app.MapEnrollmentPhotos();", program);
        Assert.Contains("AddSingleton<EvidenceAccess>()", program);
        Assert.DoesNotContain("\"/clips/{name}\"", program);
        Assert.DoesNotContain("\"/enrollment-photo/{personId:int}\"", program);

        Assert.Contains("evidence.CanReadFile(context.User, name)", RepoText("CampusGuard.Web", "Services", "FaceSnapshotEndpoint.cs"));
        Assert.Contains("evidence.CanReadFile(context.User, name)", RepoText("CampusGuard.Web", "Services", "PlateSnapshotEndpoint.cs"));
        string evidence = RepoText("CampusGuard.Web", "Services", "EvidenceAccess.cs");
        Assert.Contains("evidence.CanReadFile(context.User, name)", evidence);
        Assert.Contains("evidence.CanReadPersonPhoto(context.User, personId)", evidence);

        string persons = RepoText("CampusGuard.Web", "Components", "Pages", "Persons.razor");
        Assert.Equal(2, Regex.Matches(persons, Regex.Escape("SnapshotInScope(safeFileName, unknownId)")).Count);
        Assert.Contains("SnapshotInScope(_enrollUnknownFileName, _enrollUnknownId)", persons);
    }

    // ---------------------------------------------------------------- helpers

    private static readonly string[] EvidenceIndexes =
    {
        "IX_AccessLogs_SnapshotFile", "IX_AccessLogs_ClipFile", "IX_UnknownPersons_BestSnapshotFile",
        "IX_PlateEvents_CropFile", "IX_PlateEvents_ClipFile", "IX_AccessLogs_PersonId_CameraId"
    };

    private static void AssertEvidenceLookups(IFaceDatabase db)
    {
        DateTime now = DateTime.UtcNow;
        int person = db.SavePerson(new Person { Name = "Lookup Person", RegistrationNo = "L-1" });
        int otherPerson = db.SavePerson(new Person { Name = "Lookup Other", RegistrationNo = "L-2" });
        int log = db.SaveAccessLog(new AccessLog
        {
            TimestampUtc = now, PersonId = person, CameraId = "Gate A", Decision = "Granted",
            SnapshotFile = "match_lookup.jpg", ClipFile = "clip_lookup.mp4"
        });
        int unknown = db.SaveUnknownPerson(new UnknownPerson
        {
            FirstSeenUtc = now, LastSeenUtc = now, SeenCount = 1, BestSnapshotFile = "unknown_lookup.jpg",
            CameraId = "Gate B", Status = "New"
        });
        int plate = db.SavePlateEvent(new PlateEvent
        {
            TimestampUtc = now, PlateText = "LOOK1", CameraId = "Gate C", CropFile = "plate_lookup.jpg",
            ClipFile = "clip_plate_lookup.mp4"
        });

        var snapshot = Assert.Single(db.FindEvidenceOwners("match_lookup.jpg"));
        Assert.Equal(new EvidenceOwner(EvidenceOwnerKinds.AccessLog, log, "Gate A", person), snapshot);
        Assert.Equal(new EvidenceOwner(EvidenceOwnerKinds.AccessLog, log, "Gate A", person), Assert.Single(db.FindEvidenceOwners("clip_lookup.mp4")));
        Assert.Equal(new EvidenceOwner(EvidenceOwnerKinds.UnknownPerson, unknown, "Gate B", null), Assert.Single(db.FindEvidenceOwners("unknown_lookup.jpg")));
        Assert.Equal(new EvidenceOwner(EvidenceOwnerKinds.PlateEvent, plate, "Gate C", null), Assert.Single(db.FindEvidenceOwners("plate_lookup.jpg")));
        Assert.Equal(new EvidenceOwner(EvidenceOwnerKinds.PlateEvent, plate, "Gate C", null), Assert.Single(db.FindEvidenceOwners("clip_plate_lookup.mp4")));
        Assert.Empty(db.FindEvidenceOwners("missing.jpg"));
        Assert.Empty(db.FindEvidenceOwners(""));

        // The full frame is owned through its crop (ScopeRules maps the name).
        Assert.Equal(unknown, Assert.Single(ScopeRules.FindEvidenceOwners(db, "unknown_full_lookup.jpg")).RecordId);

        Assert.True(db.PersonSeenOnCameras(person, new[] { "gate a" }));
        Assert.True(db.PersonSeenOnCameras(person, new[] { "Gate X", "Gate A" }));
        Assert.False(db.PersonSeenOnCameras(person, new[] { "Gate B" }));
        Assert.False(db.PersonSeenOnCameras(otherPerson, new[] { "Gate A" }));
        Assert.False(db.PersonSeenOnCameras(person, Array.Empty<string>()));
        Assert.False(db.PersonSeenOnCameras(0, new[] { "Gate A" }));
    }

    private static CreateIncidentCommand NewIncident(
        int? alertId = null, int? accessLogId = null, int? personId = null, int? unknownId = null, string? cameraId = null) =>
        new("Scope test", "", "Security", "Medium", "", OperatorName, AccessControl.Operator,
            AlertId: alertId, AccessLogId: accessLogId, PersonId: personId, UnknownPersonId: unknownId, CameraId: cameraId);

    private static UpdateIncidentCommand UpdateIncident(int id, int? cameraId, bool updateCamera = true) =>
        new(id, "Scope test", "", "Security", "Medium", "Open", "", "", OperatorName, AccessControl.Operator,
            CameraId: cameraId, UpdateCameraReference: updateCamera);

    private static RegisterVisitorCommand NewVisitor(int hostPersonId) =>
        new("Guest", "35202-0000000-1", "03000000000", "Org", "Meeting", hostPersonId, "Dept", "Office",
            "Admin Block", "Gate A", 4, "Single", null, false, null);

    private static CredentialDto CredentialFor(int id, int? personId) =>
        new(id, "CARD-NEW", "Card", personId, "", "Active", DateTime.UtcNow, DateTime.UtcNow.AddYears(1), "", DateTime.UtcNow);

    private static async Task<(bool Ran, Exception? Error)> RunAsync(object request, CurrentActor actor, IFaceDatabase db)
    {
        Type requestType = request.GetType();
        Type responseType = requestType.GetInterfaces()
            .Single(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IRequest<>))
            .GetGenericArguments()[0];
        var method = typeof(Sec1ScopeTests)
            .GetMethod(nameof(RunTypedAsync), BindingFlags.NonPublic | BindingFlags.Static)!
            .MakeGenericMethod(requestType, responseType);
        return await (Task<(bool, Exception?)>)method.Invoke(null, new[] { request, actor, db })!;
    }

    private static async Task<(bool, Exception?)> RunTypedAsync<TRequest, TResponse>(TRequest request, CurrentActor actor, IFaceDatabase db)
        where TRequest : notnull
    {
        using var services = new ServiceCollection()
            .AddSingleton<ICurrentActor>(new FixedActor(actor))
            .AddSingleton(db)
            .BuildServiceProvider();
        var behavior = new AuthorizationBehavior<TRequest, TResponse>(
            services, NullLogger<AuthorizationBehavior<TRequest, TResponse>>.Instance);
        bool ran = false;
        try
        {
            await behavior.Handle(request, () =>
            {
                ran = true;
                return Task.FromResult(default(TResponse)!);
            }, CancellationToken.None);
            return (ran, null);
        }
        catch (Exception ex)
        {
            return (ran, ex);
        }
    }

    private static string RepoRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null && !File.Exists(Path.Combine(current.FullName, "CampusGuard.slnx")))
            current = current.Parent;
        Assert.NotNull(current);
        return current!.FullName;
    }

    private static string RepoText(params string[] parts) =>
        File.ReadAllText(Path.Combine(new[] { RepoRoot() }.Concat(parts).ToArray()));

    private sealed class FixedActor(CurrentActor actor) : ICurrentActor
    {
        public Task<CurrentActor> GetAsync(CancellationToken cancellationToken = default) => Task.FromResult(actor);
    }

    private static IFaceDatabase ThrowingScopeDatabase(IFaceDatabase inner)
    {
        var proxy = DispatchProxy.Create<IFaceDatabase, ThrowingLookups>();
        ((ThrowingLookups)(object)proxy).Inner = inner;
        return proxy;
    }

    /// <summary>Resolves the account and its scope, then fails every record lookup.</summary>
    public class ThrowingLookups : DispatchProxy
    {
        private static readonly HashSet<string> Passthrough = new(StringComparer.Ordinal)
        {
            nameof(IFaceDatabase.GetUserByUsername), nameof(IFaceDatabase.GetUserCameras),
            nameof(IFaceDatabase.GetUserPersons), nameof(IFaceDatabase.SaveAuditEntry)
        };

        public IFaceDatabase Inner { get; set; } = null!;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            targetMethod != null && Passthrough.Contains(targetMethod.Name)
                ? targetMethod.Invoke(Inner, args)
                : throw new InvalidOperationException("lookup failed");
    }

    /// <summary>
    /// A small campus: the Operator's Sub Control Room has camera "Gate A" and
    /// person "Scope Inside". Everything on "Gate B" or about "Scope Outside"
    /// belongs to another control room, unless a rule says otherwise.
    /// </summary>
    private sealed class ScopeWorld
    {
        public MockFaceDatabase Db { get; } = new();
        public int OperatorId { get; }
        public int InPerson { get; }
        public int OutPerson { get; }
        public int Stranger { get; }
        public int GateA { get; }
        public int GateB { get; }
        public int LogIn { get; }
        public int LogOut { get; }
        public int LogPersonOnB { get; }
        public int AlertIn { get; }
        public int AlertOut { get; }
        public int AlertPersonOnB { get; }
        public int AlertNone { get; }
        public int UnknownIn { get; }
        public int UnknownOut { get; }
        public int IncidentOwn { get; }
        public int IncidentLinked { get; }
        public int IncidentOut { get; }
        public int IncidentPlateOnly { get; }
        public int VisitorIn { get; }
        public int VisitorOut { get; }
        public int CredentialIn { get; }
        public int CredentialOut { get; }
        public int PlateIn { get; }
        public int PlateOut { get; }

        public CurrentActor OperatorActor { get; } = new(OperatorName, AccessControl.Operator);

        public UserScope OperatorScope => ScopeRules.ForUsername(Db, OperatorName);

        public ScopeWorld()
        {
            DateTime now = DateTime.UtcNow;
            InPerson = Db.SavePerson(new Person { Name = "Scope Inside", RegistrationNo = "S-IN" });
            OutPerson = Db.SavePerson(new Person { Name = "Scope Outside", RegistrationNo = "S-OUT" });
            Stranger = Db.SavePerson(new Person { Name = "Never Seen", RegistrationNo = "S-NONE" });

            GateA = Db.SaveCamera(new CameraDevice { Name = "Gate A", Source = "0", AssociatedAccessPointId = "GATE-A", Enabled = true });
            GateB = Db.SaveCamera(new CameraDevice { Name = "Gate B", Source = "1", AssociatedAccessPointId = "GATE-B", Enabled = true });

            OperatorId = Db.SaveUser(new User { Username = OperatorName, Role = AccessControl.Operator, IsActive = true, PasswordHash = "h-op" });
            Db.SetUserCameras(OperatorId, new[] { "Gate A" });
            Db.SetUserPersons(OperatorId, new[] { InPerson });
            Db.SaveUser(new User { Username = AdminName, Role = AccessControl.Admin, IsActive = true, PasswordHash = "h-admin" });

            LogIn = Db.SaveAccessLog(new AccessLog
            {
                TimestampUtc = now, PersonId = OutPerson, CameraId = "Gate A", IsMatch = true, Decision = "Granted",
                SnapshotFile = "match_in.jpg", ClipFile = "clip_in.mp4"
            });
            LogOut = Db.SaveAccessLog(new AccessLog
            {
                TimestampUtc = now, PersonId = OutPerson, CameraId = "Gate B", IsMatch = true, Decision = "Granted",
                SnapshotFile = "match_out.jpg", ClipFile = "clip_out.mp4"
            });
            LogPersonOnB = Db.SaveAccessLog(new AccessLog
            {
                TimestampUtc = now, PersonId = InPerson, CameraId = "Gate B", IsMatch = true, Decision = "Granted",
                SnapshotFile = "match_person_b.jpg"
            });

            AlertIn = Db.SaveAlert(new Alert { TimestampUtc = now, AlertSource = "Gate A", Message = "in", AlertLevel = "High", AccessLogId = LogIn });
            AlertOut = Db.SaveAlert(new Alert { TimestampUtc = now, AlertSource = "Gate B", Message = "out", AlertLevel = "High", AccessLogId = LogOut });
            AlertPersonOnB = Db.SaveAlert(new Alert { TimestampUtc = now, AlertSource = "Gate B", Message = "person", AlertLevel = "High", AccessLogId = LogPersonOnB });
            AlertNone = Db.SaveAlert(new Alert { TimestampUtc = now, AlertSource = "Gate A", Message = "none", AlertLevel = "High" });

            UnknownIn = Db.SaveUnknownPerson(new UnknownPerson
            {
                FirstSeenUtc = now, LastSeenUtc = now, SeenCount = 1, BestSnapshotFile = "unknown_in.jpg", CameraId = "Gate A", Status = "New"
            });
            UnknownOut = Db.SaveUnknownPerson(new UnknownPerson
            {
                FirstSeenUtc = now, LastSeenUtc = now, SeenCount = 1, BestSnapshotFile = "unknown_out.jpg", CameraId = "Gate B", Status = "New"
            });

            PlateIn = Db.SavePlateEvent(new PlateEvent
            {
                TimestampUtc = now, PlateText = "ABC123", CameraId = "Gate A", CropFile = "plate_in.jpg", ClipFile = "clip_plate_in.mp4"
            });
            PlateOut = Db.SavePlateEvent(new PlateEvent
            {
                TimestampUtc = now, PlateText = "XYZ789", CameraId = "Gate B", CropFile = "plate_out.jpg"
            });

            IncidentOwn = Db.SaveIncident(NewIncidentRow("INC-OWN", "Op.Gate"));
            IncidentLinked = Db.SaveIncident(NewIncidentRow("INC-LINKED", AdminName));
            Db.SaveIncidentLink(Link(IncidentLinked, IncidentLinkTypes.UnknownPerson, UnknownIn));
            IncidentOut = Db.SaveIncident(NewIncidentRow("INC-OUT", AdminName));
            Db.SaveIncidentLink(Link(IncidentOut, IncidentLinkTypes.UnknownPerson, UnknownOut));
            Db.SaveIncidentLink(Link(IncidentOut, IncidentLinkTypes.Camera, GateB));
            Db.SaveIncidentLink(Link(IncidentOut, IncidentLinkTypes.Person, OutPerson));
            IncidentPlateOnly = Db.SaveIncident(NewIncidentRow("INC-PLATE", AdminName));
            Db.SaveIncidentLink(Link(IncidentPlateOnly, IncidentLinkTypes.VehiclePlate, 0));

            VisitorIn = Db.SaveVisitor(new Visitor { Name = "Guest In", Cnic = "35202-1111111-1", PassCode = "PASS-IN", HostPersonId = InPerson, Gate = "Gate A" });
            VisitorOut = Db.SaveVisitor(new Visitor { Name = "Guest Out", Cnic = "35202-2222222-2", PassCode = "PASS-OUT", HostPersonId = OutPerson, Gate = "Gate B" });

            CredentialIn = Db.SaveCredential(new Credential { CredentialId = "CARD-IN", Type = "Card", PersonId = InPerson, Status = "Active", ValidFrom = now, ValidTo = now.AddYears(1) });
            CredentialOut = Db.SaveCredential(new Credential { CredentialId = "CARD-OUT", Type = "Card", PersonId = OutPerson, Status = "Active", ValidFrom = now, ValidTo = now.AddYears(1) });
        }

        public ClaimsPrincipal Principal(string username) =>
            AccountSession.CreatePrincipal(Db.GetUserByUsername(username)!);

        /// <summary>An observation-group alert (unidentified face) on one camera.</summary>
        public int ObservationAlert(string camera)
        {
            int log = Db.SaveAccessLog(new AccessLog
            {
                TimestampUtc = DateTime.UtcNow, CameraId = camera, IsMatch = false, Decision = "Unknown",
                Category = "Unknown", EventClassification = EventClassification.Observation
            });
            var admission = Db.SaveObservationAlert(
                new Alert { TimestampUtc = DateTime.UtcNow, AlertSource = camera, Message = "observation", AlertLevel = "High", AccessLogId = log },
                ObservationAlertPolicy.Unknown, TimeProvider.System);
            return admission.AlertId;
        }

        private static Incident NewIncidentRow(string number, string createdBy) => new()
        {
            IncidentNumber = number, Title = number, Description = "", Category = "Security", Severity = "Medium",
            Status = "Open", AssignedTo = "", CreatedBy = createdBy, CreatedUtc = DateTime.UtcNow, UpdatedUtc = DateTime.UtcNow,
            ResolutionSummary = ""
        };

        private static IncidentLink Link(int incidentId, string type, int referenceId) => new()
        {
            IncidentId = incidentId, LinkType = type, ReferenceId = referenceId, ReferenceKey = $"{type}:{referenceId}",
            DisplayLabel = type, CreatedUtc = DateTime.UtcNow
        };
    }

    /// <summary>The four evidence routes in memory, over a scratch data folder.</summary>
    private sealed class EvidenceHost : IAsyncDisposable
    {
        private readonly WebApplication _app;
        private readonly Dictionary<string, RouteEndpoint> _endpoints;

        private EvidenceHost(WebApplication app)
        {
            _app = app;
            _endpoints = ((IEndpointRouteBuilder)app).DataSources
                .SelectMany(s => s.Endpoints)
                .OfType<RouteEndpoint>()
                .ToDictionary(e => e.RoutePattern.RawText!, StringComparer.Ordinal);
        }

        public static async Task<EvidenceHost> StartAsync(string root, ScopeWorld world)
        {
            string data = Path.Combine(root, "Data");
            string snapshots = Path.Combine(data, "unknown");
            string clips = Path.Combine(data, "clips");
            string plates = Path.Combine(data, "plates");
            string enroll = Path.Combine(root, "Enroll");
            foreach (string folder in new[] { snapshots, clips, plates, enroll })
                Directory.CreateDirectory(folder);

            byte[] bytes = "synthetic evidence bytes"u8.ToArray();
            foreach (string name in new[]
                     {
                         "match_in.jpg", "match_out.jpg", "match_person_b.jpg", "unknown_in.jpg", "unknown_full_in.jpg",
                         "unknown_out.jpg", "unknown_full_out.jpg", "unknown_orphan.jpg"
                     })
                await File.WriteAllBytesAsync(Path.Combine(snapshots, name), bytes);
            foreach (string name in new[] { "plate_in.jpg", "plate_out.jpg" })
                await File.WriteAllBytesAsync(Path.Combine(plates, name), bytes);
            foreach (string name in new[] { "clip_in.mp4", "clip_out.mp4", "clip_plate_in.mp4" })
                await File.WriteAllBytesAsync(Path.Combine(clips, name), bytes);
            foreach (int personId in new[] { world.InPerson, world.OutPerson, world.Stranger })
            {
                string folder = Path.Combine(enroll, EnrollmentFolderIdentity.Build(personId, $"Person {personId}", "Staff"));
                Directory.CreateDirectory(folder);
                await File.WriteAllBytesAsync(Path.Combine(folder, "1.jpg"), bytes);
            }

            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = root, EnvironmentName = "ScopeTests" });
            builder.Configuration.Sources.Clear();
            builder.Logging.ClearProviders();
            builder.Services.Configure<DashboardSettings>(o =>
            {
                o.DatabasePath = Path.Combine(data, "facerec.db");
                o.SnapshotsPath = snapshots;
            });
            builder.Services.AddSingleton<IFaceDatabase>(world.Db);
            builder.Services.AddSingleton<EvidenceAccess>();
            builder.Services.AddAuthorization();
            var app = builder.Build();
            app.MapFaceSnapshots();
            app.MapPlateSnapshots();
            app.MapEvidenceClips();
            app.MapEnrollmentPhotos();
            return new EvidenceHost(app);
        }

        public async Task<int> GetAsync(string path, ClaimsPrincipal user) =>
            (await SendAsync(path, user)).Response.StatusCode;

        public async Task<HttpContext> SendAsync(string path, ClaimsPrincipal user)
        {
            string[] parts = path.TrimStart('/').Split('/', 2);
            string[] template = parts[0] == "enrollment-photo" ? parts[1].Split('/', 2) : Array.Empty<string>();
            var (pattern, key) = parts[0] switch
            {
                "snapshots" => ("/snapshots/{name}", "name"),
                "plate-snapshots" => ("/plate-snapshots/{name}", "name"),
                "clips" => ("/clips/{name}", "name"),
                "enrollment-photo" when template.Length == 2 => ("/enrollment-photo/{personId:int}/{file}", "personId"),
                "enrollment-photo" => ("/enrollment-photo/{personId:int}", "personId"),
                _ => throw new ArgumentException(path)
            };

            var endpoint = _endpoints[pattern];
            var context = new DefaultHttpContext { RequestServices = _app.Services, User = user };
            context.SetEndpoint(endpoint);
            context.Request.Method = "GET";
            context.Request.RouteValues[key] = template.Length == 2 ? template[0] : parts[1];
            if (template.Length == 2)
                context.Request.RouteValues["file"] = template[1];
            context.Response.Body = new MemoryStream();
            await endpoint.RequestDelegate!(context);
            return context;
        }

        public ValueTask DisposeAsync() => _app.DisposeAsync();
    }
}
