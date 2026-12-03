using CampusGuard.Core.Application.Incidents;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Infrastructure.Persistence;

namespace CampusGuard.Tests;

public class IncidentWorkflowTests
{
    [Theory]
    [InlineData(IncidentWorkflow.New, IncidentWorkflow.Assigned, true)]
    [InlineData(IncidentWorkflow.New, IncidentWorkflow.Investigating, true)]
    [InlineData(IncidentWorkflow.New, IncidentWorkflow.Closed, false)]
    [InlineData(IncidentWorkflow.Assigned, IncidentWorkflow.New, true)]
    [InlineData(IncidentWorkflow.Investigating, IncidentWorkflow.Resolved, true)]
    [InlineData(IncidentWorkflow.Resolved, IncidentWorkflow.Closed, true)]
    [InlineData(IncidentWorkflow.Closed, IncidentWorkflow.Investigating, true)]
    [InlineData(IncidentWorkflow.Closed, IncidentWorkflow.New, false)]
    public void TransitionMatrix_IsExplicit(string current, string next, bool expected)
        => Assert.Equal(expected, IncidentWorkflow.CanTransition(current, next));

    [Fact]
    public void CanonicalValues_AreCaseInsensitive()
    {
        Assert.Equal(IncidentWorkflow.Critical, IncidentWorkflow.CanonicalSeverity("critical"));
        Assert.Equal(IncidentWorkflow.RestrictedArea, IncidentWorkflow.CanonicalCategory("restricted area"));
        Assert.Equal(IncidentWorkflow.Investigating, IncidentWorkflow.CanonicalStatus("INVESTIGATING"));
    }

    [Fact]
    public void Validation_RejectsMissingTitleAndUnknownEnums()
    {
        Assert.NotNull(IncidentWorkflow.Validate("", IncidentWorkflow.Other, IncidentWorkflow.Medium, IncidentWorkflow.New));
        Assert.NotNull(IncidentWorkflow.Validate("Case", "NoSuchCategory", IncidentWorkflow.Medium, IncidentWorkflow.New));
        Assert.NotNull(IncidentWorkflow.Validate("Case", IncidentWorkflow.Other, "Extreme", IncidentWorkflow.New));
    }

    [Fact]
    public void IncidentNumber_IsHumanReadableAndStableLength()
    {
        string number = IncidentWorkflow.BuildIncidentNumber(
            new DateTime(2026, 7, 19, 12, 0, 0, DateTimeKind.Utc),
            Guid.Parse("12345678-1234-1234-1234-123456789abc"));

        Assert.StartsWith("INC-20260719-", number);
        Assert.Equal(20, number.Length);
    }

    [Fact]
    public async Task Viewer_CannotCreateIncident()
    {
        var db = new MockFaceDatabase();
        var handler = new CreateIncidentCommandHandler(db);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => handler.Handle(
            NewCreate("Viewer"), CancellationToken.None));
    }

    [Fact]
    public async Task CreateFromAlert_LinksAlertAndAccessEvent_AndDeduplicates()
    {
        var db = new MockFaceDatabase();
        int alertId = db.SaveAlert(new Alert
        {
            AlertSource = "Restricted Area",
            Message = "Unauthorized person at VC Office",
            AlertLevel = "Critical",
            AccessLogId = 77
        });
        var handler = new CreateIncidentCommandHandler(db);

        int first = await handler.Handle(NewCreate("Operator") with { AlertId = alertId }, CancellationToken.None);
        int second = await handler.Handle(NewCreate("Operator") with { AlertId = alertId }, CancellationToken.None);

        Assert.Equal(first, second);
        Assert.Single(db.GetIncidents(100));
        var links = db.GetIncidentLinks(first).ToList();
        Assert.Contains(links, l => l.LinkType == IncidentLinkTypes.Alert && l.ReferenceId == alertId);
        Assert.Contains(links, l => l.LinkType == IncidentLinkTypes.AccessLog && l.ReferenceId == 77);
    }

    [Fact]
    public async Task ResolvedIncident_RequiresResolutionSummary()
    {
        var db = new MockFaceDatabase();
        int id = await new CreateIncidentCommandHandler(db).Handle(NewCreate("Operator"), CancellationToken.None);
        var incident = db.GetIncidentById(id)!;
        var handler = new UpdateIncidentCommandHandler(db);

        await Assert.ThrowsAsync<ArgumentException>(() => handler.Handle(new UpdateIncidentCommand(
            id, incident.Title, incident.Description, incident.Category, incident.Severity,
            IncidentWorkflow.Resolved, incident.AssignedTo, "", "operator", "Operator"),
            CancellationToken.None));
    }

    [Fact]
    public async Task OperatorCannotClose_ButAdminCan()
    {
        var db = new MockFaceDatabase();
        int id = await new CreateIncidentCommandHandler(db).Handle(NewCreate("Operator"), CancellationToken.None);
        var update = new UpdateIncidentCommandHandler(db);
        var incident = db.GetIncidentById(id)!;

        await update.Handle(new UpdateIncidentCommand(
            id, incident.Title, incident.Description, incident.Category, incident.Severity,
            IncidentWorkflow.Resolved, incident.AssignedTo, "Investigation completed.", "operator", "Operator"),
            CancellationToken.None);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => update.Handle(new UpdateIncidentCommand(
            id, incident.Title, incident.Description, incident.Category, incident.Severity,
            IncidentWorkflow.Closed, incident.AssignedTo, "Investigation completed.", "operator", "Operator"),
            CancellationToken.None));

        Assert.True(await update.Handle(new UpdateIncidentCommand(
            id, incident.Title, incident.Description, incident.Category, incident.Severity,
            IncidentWorkflow.Closed, incident.AssignedTo, "Investigation completed.", "admin", "Admin"),
            CancellationToken.None));
    }

    [Fact]
    public async Task NotesPersistInIncidentTimeline()
    {
        var db = new MockFaceDatabase();
        int id = await new CreateIncidentCommandHandler(db).Handle(NewCreate("Operator"), CancellationToken.None);
        int noteId = await new AddIncidentNoteCommandHandler(db).Handle(
            new AddIncidentNoteCommand(id, "Guard dispatched to location.", "operator", "Operator"),
            CancellationToken.None);

        Assert.True(noteId > 0);
        Assert.Contains(db.GetIncidentNotes(id), n => n.Text == "Guard dispatched to location.");
    }


    [Fact]
    public async Task Viewer_CannotUpdateOrAddNotes()
    {
        var db = new MockFaceDatabase();
        int id = await new CreateIncidentCommandHandler(db).Handle(NewCreate("Operator"), CancellationToken.None);
        var incident = db.GetIncidentById(id)!;

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            new UpdateIncidentCommandHandler(db).Handle(new UpdateIncidentCommand(
                id, incident.Title, incident.Description, incident.Category, incident.Severity,
                incident.Status, incident.AssignedTo, incident.ResolutionSummary,
                "viewer", "Viewer"), CancellationToken.None));

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            new AddIncidentNoteCommandHandler(db).Handle(
                new AddIncidentNoteCommand(id, "Should not be saved", "viewer", "Viewer"),
                CancellationToken.None));
    }

    [Fact]
    public void AlertLink_CanBelongToOnlyOneIncident()
    {
        var db = new MockFaceDatabase();
        int first = db.SaveIncident(new Incident
        {
            IncidentNumber = "INC-20260719-FIRST",
            Title = "First",
            Category = IncidentWorkflow.Other,
            Severity = IncidentWorkflow.Medium,
            Status = IncidentWorkflow.New
        });
        int second = db.SaveIncident(new Incident
        {
            IncidentNumber = "INC-20260719-SECOND",
            Title = "Second",
            Category = IncidentWorkflow.Other,
            Severity = IncidentWorkflow.Medium,
            Status = IncidentWorkflow.New
        });

        Assert.True(db.SaveIncidentLink(new IncidentLink
        {
            IncidentId = first,
            LinkType = IncidentLinkTypes.Alert,
            ReferenceId = 42,
            DisplayLabel = "Alert #42"
        }) > 0);

        Assert.Equal(-1, db.SaveIncidentLink(new IncidentLink
        {
            IncidentId = second,
            LinkType = IncidentLinkTypes.Alert,
            ReferenceId = 42,
            DisplayLabel = "Alert #42"
        }));
    }

    [Fact]
    public async Task CreateIncident_RejectsFreeTextAssigneeCameraAndVehicle()
    {
        var db = new MockFaceDatabase();
        var handler = new CreateIncidentCommandHandler(db);

        await Assert.ThrowsAsync<ArgumentException>(() => handler.Handle(
            NewCreate("Operator") with { AssignedTo = "Random Officer" },
            CancellationToken.None));

        await Assert.ThrowsAsync<ArgumentException>(() => handler.Handle(
            NewCreate("Operator") with { CameraId = "Made Up Camera" },
            CancellationToken.None));

        await Assert.ThrowsAsync<ArgumentException>(() => handler.Handle(
            NewCreate("Operator") with { VehiclePlate = "FAKE-001" },
            CancellationToken.None));
    }

    [Fact]
    public async Task CreateIncident_StoresStableSelectedReferences()
    {
        var db = new MockFaceDatabase();

        int userId = db.SaveUser(new User
        {
            Username = "operator.one",
            DisplayName = "Operator One",
            Role = "Operator",
            IsActive = true
        });

        int cameraId = db.SaveCamera(new CameraDevice
        {
            Name = "VC Office Camera",
            Source = "rtsp://test",
            Enabled = true,
            Direction = "Entry",
            Purpose = "Face"
        });

        db.SavePlateWatchEntry(new PlateWatchEntry
        {
            Plate = "ABC-123",
            PlateKey = "ABC123",
            Category = "Blacklist",
            CreatedBy = "tester"
        });

        int incidentId = await new CreateIncidentCommandHandler(db).Handle(
            NewCreate("Operator") with
            {
                AssignedTo = "operator.one",
                AssignedUserId = userId,
                CameraId = "VC Office Camera",
                VehiclePlate = "ABC-123"
            },
            CancellationToken.None);

        var incident = db.GetIncidentById(incidentId)!;
        Assert.Equal("operator.one", incident.AssignedTo);

        var links = db.GetIncidentLinks(incidentId).ToList();
        Assert.Contains(links, l =>
            l.LinkType == IncidentLinkTypes.Camera &&
            l.ReferenceId == cameraId &&
            l.DisplayLabel == "VC Office Camera");
        Assert.Contains(links, l =>
            l.LinkType == IncidentLinkTypes.VehiclePlate &&
            l.ReferenceKey == "ABC123");
    }

    private static CreateIncidentCommand NewCreate(string role) => new(
        "Unauthorized access attempt",
        "Test incident",
        IncidentWorkflow.AccessViolation,
        IncidentWorkflow.High,
        "",
        "tester",
        role);
    [Fact]
    public async Task UpdateIncident_CanReplaceOrClearPrimaryCamera()
    {
        var db = new MockFaceDatabase();
        int firstCameraId = db.SaveCamera(new CameraDevice
        {
            Name = "VC Office Camera",
            Source = "rtsp://one",
            Enabled = true
        });
        int secondCameraId = db.SaveCamera(new CameraDevice
        {
            Name = "Server Room Camera",
            Source = "rtsp://two",
            Enabled = true
        });

        int incidentId = await new CreateIncidentCommandHandler(db).Handle(
            NewCreate("Operator") with { CameraId = "VC Office Camera" },
            CancellationToken.None);
        var incident = db.GetIncidentById(incidentId)!;
        var update = new UpdateIncidentCommandHandler(db);

        Assert.True(await update.Handle(new UpdateIncidentCommand(
            incidentId, incident.Title, incident.Description, incident.Category, incident.Severity,
            incident.Status, incident.AssignedTo, incident.ResolutionSummary, "operator", "Operator",
            null, secondCameraId, true), CancellationToken.None));

        var changed = db.GetIncidentLinks(incidentId).Where(l => l.LinkType == IncidentLinkTypes.Camera).ToList();
        Assert.Single(changed);
        Assert.Equal(secondCameraId, changed[0].ReferenceId);
        Assert.Contains(db.GetIncidentNotes(incidentId), n => n.Text.Contains("Primary camera changed"));

        Assert.True(await update.Handle(new UpdateIncidentCommand(
            incidentId, incident.Title, incident.Description, incident.Category, incident.Severity,
            incident.Status, incident.AssignedTo, incident.ResolutionSummary, "operator", "Operator",
            null, null, true), CancellationToken.None));

        Assert.DoesNotContain(db.GetIncidentLinks(incidentId), l => l.LinkType == IncidentLinkTypes.Camera);
        Assert.Contains(db.GetIncidentNotes(incidentId), n => n.Text.Contains("Primary camera link removed"));
    }

    [Fact]
    public async Task UpdateIncident_RejectsUnknownCameraAndViewerMutation()
    {
        var db = new MockFaceDatabase();
        int incidentId = await new CreateIncidentCommandHandler(db).Handle(NewCreate("Operator"), CancellationToken.None);
        var incident = db.GetIncidentById(incidentId)!;
        var update = new UpdateIncidentCommandHandler(db);

        await Assert.ThrowsAsync<ArgumentException>(() => update.Handle(new UpdateIncidentCommand(
            incidentId, incident.Title, incident.Description, incident.Category, incident.Severity,
            incident.Status, incident.AssignedTo, incident.ResolutionSummary, "operator", "Operator",
            null, 99999, true), CancellationToken.None));

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => update.Handle(new UpdateIncidentCommand(
            incidentId, incident.Title, incident.Description, incident.Category, incident.Severity,
            incident.Status, incident.AssignedTo, incident.ResolutionSummary, "viewer", "Viewer",
            null, null, true), CancellationToken.None));
    }

}
