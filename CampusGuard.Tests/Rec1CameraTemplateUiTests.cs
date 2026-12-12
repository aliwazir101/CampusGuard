using System.Text.RegularExpressions;
using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Application.Persons;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Web.Components.Common;
using Xunit;

namespace CampusGuard.Tests;

/// <summary>
/// REC-1 R2b: the dashboard part of camera templates. The server checks are
/// tested in Rec1CameraTemplateTests; these guard the page wiring: Admin-only
/// buttons, one main button per dialog, a warning that needs a tick before
/// Add, and Remove only on camera templates.
/// </summary>
public sealed class Rec1CameraTemplateUiTests
{
    [Theory]
    [InlineData(AccessControl.Admin, true)]
    [InlineData(AccessControl.Operator, false)]
    [InlineData(AccessControl.Viewer, false)]
    [InlineData("", false)]
    public void OnlyAdministrators_ManageCameraTemplates(string role, bool expected)
    {
        Assert.Equal(expected, AccessControl.CanManageCameraTemplates(role));
    }

    // R2c (owner): "still updating" is only a wait, so amber; red stays for
    // refusals the administrator must fix.
    [Theory]
    [InlineData(GalleryScreeningData.NoCompletedLoad, "warn")]
    [InlineData(GalleryScreeningData.Changed, "warn")]
    [InlineData(GalleryScreeningData.FolderNotConverted, "bad")]
    [InlineData(GalleryScreeningData.DuplicateFolders, "bad")]
    [InlineData(GalleryScreeningData.FileUnreadable, "bad")]
    [InlineData(GalleryScreeningData.EnrollRootUnavailable, "bad")]
    [InlineData(GalleryScreeningData.DatabaseUnavailable, "bad")]
    public void ScreeningRefusals_WaitIsAmber_FixIsRed(string reason, string expected)
    {
        var screening = new GalleryScreeningData(false, reason, Array.Empty<FaceEmbedding>(), null, null, "folder");
        var (code, message) = CameraTemplateScreeningMessages.NotCurrent(screening);

        Assert.Equal(expected, CameraTemplateDialog.MessageClass(Assessment(CameraTemplateOutcome.Rejected, code, message)));
    }

    [Theory]
    [InlineData(CameraTemplateOutcome.Accepted, CameraTemplateCodes.Ok, "good")]
    [InlineData(CameraTemplateOutcome.NeedsConfirmation, CameraTemplateCodes.MismatchWarning, "warn")]
    [InlineData(CameraTemplateOutcome.Rejected, CameraTemplateCodes.MatchesOtherPerson, "bad")]
    [InlineData(CameraTemplateOutcome.Rejected, CameraTemplateCodes.QualityRejected, "bad")]
    public void Outcomes_KeepTheirColours(CameraTemplateOutcome outcome, string code, string expected)
    {
        Assert.Equal(expected, CameraTemplateDialog.MessageClass(Assessment(outcome, code, "")));
    }

    private static CameraTemplateAssessment Assessment(CameraTemplateOutcome outcome, string code, string message) =>
        new(outcome, code, message, 1, "", FaceTemplateSourceKinds.AccessLog, 1, "", null, 0, null, null, 0.55, 0, 5, null);

    [Theory]
    [InlineData("CameraMatches.razor", "FaceTemplateSourceKinds.AccessLog", "@if (CanAddTemplate(selected, selectedCaptureUrl))")]
    [InlineData("Unknowns.razor", "FaceTemplateSourceKinds.Unknown", "@if (AccessControl.CanManageCameraTemplates(_ctx.Role) &&")]
    public void AddAsTemplate_IsShownToAdministratorsOnly(string page, string sourceKind, string gate)
    {
        string source = RepoText("CampusGuard.Web", "Components", "Pages", page);

        Assert.Contains("Add as template", source);
        Assert.Contains("AccessControl.CanManageCameraTemplates(_ctx.Role)", source);
        Assert.Contains("<CameraTemplateDialog", source);
        Assert.Contains(sourceKind, source);
        Assert.Contains("Username=\"@_ctx.Username\"", source);

        // The button sits right inside the Admin check (CanAddTemplate starts with it).
        int button = source.IndexOf("Add as template", StringComparison.Ordinal);
        int check = source.LastIndexOf(gate, button, StringComparison.Ordinal);
        Assert.True(check > 0 && button - check < 600, "the button must follow the Admin check");
        Assert.Single(Regex.Matches(source, "Add as template"));
    }

    [Fact]
    public void Dialog_HasOneMainButton_AndAWarningNeedsATick()
    {
        string source = RepoText("CampusGuard.Web", "Components", "Common", "CameraTemplateDialog.razor");

        // Add before the result, Done after it: one main button on screen at a time (UI-PLAN P4b:
        // in the shared Dialog, "ctd-key", with Cancel beside Add).
        Assert.Equal(2, Regex.Matches(source, "class=\"ctd-key\"").Count);
        Assert.Matches(new Regex(@"@if \(_added != null\)\s*\{\s*<button type=""button"" class=""ctd-key"" @onclick=""CloseAsync"">Done</button>\s*\}\s*else\s*\{\s*<button type=""button"" class=""ctd-plain"" disabled=""@_busy"" @onclick=""CloseAsync"">Cancel</button>\s*<button type=""button"" class=""ctd-key"" disabled=""@\(!CanAdd\)"" @onclick=""AddAsync"">Add</button>"), source);
        Assert.Contains("<Dialog Open=\"true\" Heading=\"Add face as template\"", source);

        // Add is enabled for an accepted face, or for a warning once ticked; never for a block.
        Assert.Contains("_assessment.Outcome == CameraTemplateOutcome.Accepted ||", source);
        Assert.Contains("_assessment.Outcome == CameraTemplateOutcome.NeedsConfirmation && _confirmed", source);
        Assert.Contains("ConfirmMismatch: _confirmed", source);
        Assert.Contains("<input type=\"checkbox\" @bind=\"_confirmed\" />", source);

        // A quality refusal lists its reasons (UI-PLAN P4b: whenever the quality check lists a problem,
        // with the owner's line, and Add stays off); anything else shows the server's message.
        Assert.Contains("@if (QualityStopsAdd(_assessment) && _assessment.Quality is { } rejected)", source);
        Assert.Contains("!_busy && _personId is int && _assessment != null && !QualityStopsAdd(_assessment) &&", source);
        Assert.Contains("@_assessment.Message", source);

        // Logs carry the exception type only (no names, no paths).
        foreach (Match log in Regex.Matches(source, @"Logger\.Log\w+\((?<args>[^;]*)\);"))
            Assert.EndsWith("ex.GetType().Name", log.Groups["args"].Value.Trim());
    }

    [Fact]
    public void PersonPage_ListsTemplatesWithOrigin_AndRemovesCameraTemplatesOnlyForAdmins()
    {
        string persons = RepoText("CampusGuard.Web", "Components", "Pages", "Persons.razor");
        // UI-PLAN P3: the Photos tab also gets "Add photos" (only for an account that may add them),
        // "View photo" from the page, and a new read after photos were added.
        Assert.Contains("<PersonFaceTemplates PersonId=\"selectedPerson.Id\" User=\"_ctx\" OnAddPhotos=\"AddPhotosFor(selectedPerson)\"", persons);
        Assert.Contains("_ctx.CanManage ? EventCallback.Factory.Create(this, () => OpenAddPhotosFor(row)) : default", persons);

        string source = RepoText("CampusGuard.Web", "Components", "Common", "PersonFaceTemplates.razor");
        Assert.Contains("new GetPersonFaceTemplatesQuery(", source);
        Assert.Contains("User.Scope", source);
        Assert.Contains("AccessControl.CanManageCameraTemplates(User.Role)", source);
        Assert.Contains("@if (CanRemove && template.IsCameraTemplate)", source);
        Assert.Contains("new RemoveCameraTemplateCommand(", source);

        // Origins: Photo, Camera, or an honest "Not recorded" (never guessed).
        Assert.Contains("FaceTemplateOrigins.Camera => \"Camera\"", source);
        Assert.Contains("FaceTemplateOrigins.Photo => \"Photo\"", source);
        Assert.Contains("_ => \"Not recorded\"", source);

        // Remove asks first, in a dialog with one main button (UI-PLAN P3: the shared ConfirmDialog,
        // opened from the photo's ... menu).
        Assert.Single(Regex.Matches(source, "<ConfirmDialog "));
        Assert.Contains("new MenuAction(\"Remove\", EventCallback.Factory.Create(this, () => AskRemove(template)), Risky: true)", source);
        Assert.Contains("OnConfirm=\"RemoveAsync\"", source);

        // Thumbnails use the scoped per-file route.
        Assert.Contains("$\"/enrollment-photo/{PersonId}/{Uri.EscapeDataString(template.FileName)}\"", source);
        Assert.Contains("evidence.CanReadPersonPhoto(context.User, personId)",
            RepoText("CampusGuard.Web", "Services", "EvidenceAccess.cs"));
    }

    private static string RepoText(params string[] parts) =>
        File.ReadAllText(Path.Combine(new[] { RepoRoot() }.Concat(parts).ToArray()));

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "CampusGuard.slnx")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("CampusGuard.slnx not found above the test binaries.");
    }
}
