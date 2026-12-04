using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Domain.Common;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Hardware;
using CampusGuard.Core.Domain.Persistence;

namespace CampusGuard.Core.Application.Cameras;

public enum CameraCredentialAction
{
    /// <summary>Keep whatever is stored (the dashboard never sees the stored password).</summary>
    Keep,
    /// <summary>New username; a null Password keeps the stored password.</summary>
    Replace,
    Clear
}

/// <summary>
/// SEC-1: how a save or a stream test treats the camera credential. ToString never
/// prints the password, so the change is safe in any log line or exception.
/// </summary>
public sealed record CameraCredentialChange(CameraCredentialAction Action, string? Username = null, string? Password = null)
{
    public static CameraCredentialChange Keep { get; } = new(CameraCredentialAction.Keep);
    public static CameraCredentialChange Clear { get; } = new(CameraCredentialAction.Clear);

    public static CameraCredentialChange Replace(string username, string? password) =>
        new(CameraCredentialAction.Replace, username, password);

    public override string ToString() =>
        $"CameraCredentialChange {{ Action = {Action}, Username = {(Username is null ? "null" : "set")}, Password = {(Password is null ? "unchanged" : "***")} }}";
}

/// <summary>
/// The one place that decides which credential a camera ends up with. Shared by
/// SaveCamera (to store it) and TestCameraStream (to compose the URL server-side).
/// </summary>
internal sealed class CameraCredentialPlan
{
    private readonly CameraDevice? _stored;
    private readonly string? _storedInline;
    private readonly ICameraCredentialProtector _protector;

    private CameraCredentialPlan(CameraDevice? stored, string? storedInline, ICameraCredentialProtector protector)
    {
        _stored = stored;
        _storedInline = storedInline;
        _protector = protector;
    }

    /// <summary>Clean source to store (no userinfo).</summary>
    public string Source { get; private init; } = "";

    /// <summary>True: keep the stored protected value byte-for-byte.</summary>
    public bool KeepStoredBlob { get; private init; }

    /// <summary>The plain userinfo to store when <see cref="KeepStoredBlob"/> is false; null = none.</summary>
    public string? NewUserInfo { get; private init; }

    public bool HadCredential =>
        !string.IsNullOrEmpty(_stored?.SourceCredential) || _storedInline is not null;

    public string StoredBlob => _stored?.SourceCredential ?? "";

    /// <summary>The currently stored userinfo in plain text; throws when it cannot be read.</summary>
    public string? StoredUserInfo()
    {
        if (!string.IsNullOrEmpty(_stored?.SourceCredential))
        {
            if (!_protector.TryUnprotect(_stored.SourceCredential, out string plain))
                throw new CameraCredentialUnavailableException();
            return plain;
        }

        return _storedInline;
    }

    /// <summary>The userinfo a connection with this plan uses.</summary>
    public string? EffectiveUserInfo() => KeepStoredBlob ? StoredUserInfo() : NewUserInfo;

    public static CameraCredentialPlan Create(
        CameraDevice? stored,
        string requestedSource,
        CameraCredentialChange? change,
        ICameraCredentialProtector protector)
    {
        string requested = (requestedSource ?? "").Trim();
        string? storedInline = stored is null ? null : CameraSourceUrl.Split(stored.Source).UserInfo;

        string clean;
        string? requestInline;
        if (stored is not null &&
            string.Equals(requested, CameraSourceUrl.Display(stored.Source), StringComparison.Ordinal))
        {
            // Unchanged endpoint: DTOs only ever carry the display form, so the stored
            // URL (with any masked query values) is kept exactly as stored.
            clean = CameraSourceUrl.Split(stored.Source).Clean;
            requestInline = null;
        }
        else
        {
            if (CameraSourceUrl.HasQueryCredential(requested))
                throw new ArgumentException(
                    "Put camera credentials in the username and password fields, not in the URL query string.");

            (clean, requestInline) = CameraSourceUrl.Split(requested);
        }

        var plan = new CameraCredentialPlan(stored, storedInline, protector);
        bool network = CameraSourceUrl.IsNetwork(clean);
        var action = change?.Action ?? (requestInline is not null ? CameraCredentialAction.Replace : CameraCredentialAction.Keep);

        if (!network || action == CameraCredentialAction.Clear)
            return new CameraCredentialPlan(stored, storedInline, protector) { Source = clean };

        if (action == CameraCredentialAction.Keep)
        {
            return string.IsNullOrEmpty(stored?.SourceCredential)
                ? new CameraCredentialPlan(stored, storedInline, protector) { Source = clean, NewUserInfo = storedInline }
                : new CameraCredentialPlan(stored, storedInline, protector) { Source = clean, KeepStoredBlob = true };
        }

        string? userInfo;
        if (change is null)
        {
            userInfo = requestInline; // a full URL with userinfo from an API caller
        }
        else if (string.IsNullOrWhiteSpace(change.Username))
        {
            userInfo = null;
        }
        else if (change.Password is not null)
        {
            userInfo = CameraSourceUrl.BuildUserInfo(change.Username, change.Password);
        }
        else
        {
            string storedPassword = CameraSourceUrl.EncodedPassword(plan.StoredUserInfo());
            string user = CameraSourceUrl.BuildUserInfo(change.Username, null);
            userInfo = storedPassword.Length > 0 ? user + ":" + storedPassword : user;
        }

        return new CameraCredentialPlan(stored, storedInline, protector) { Source = clean, NewUserInfo = userInfo };
    }
}

/// <summary>
/// Tests a camera stream on the server: the stored password is composed into the URL
/// here and never travels to the dashboard circuit. The result message is redacted.
/// </summary>
[RequiresRole(AccessControl.Admin)]
public record TestCameraStreamCommand(int CameraId, string Source, CameraCredentialChange? Credential = null)
    : IRequest<RtspValidationResult>, IAuthorizedRequest;

public class TestCameraStreamCommandHandler : IRequestHandler<TestCameraStreamCommand, RtspValidationResult>
{
    private readonly IFaceDatabase _database;
    private readonly ICameraCredentialProtector _protector;
    private readonly IRtspValidator _validator;

    public TestCameraStreamCommandHandler(IFaceDatabase database, ICameraCredentialProtector protector, IRtspValidator validator)
    {
        _database = database;
        _protector = protector;
        _validator = validator;
    }

    public async Task<RtspValidationResult> Handle(TestCameraStreamCommand request, CancellationToken cancellationToken)
    {
        var stored = request.CameraId > 0
            ? _database.GetCameras().FirstOrDefault(c => c.Id == request.CameraId)
            : null;

        string? userInfo;
        string clean;
        try
        {
            var plan = CameraCredentialPlan.Create(stored, request.Source, request.Credential, _protector);
            clean = plan.Source;
            userInfo = plan.EffectiveUserInfo();
        }
        catch (CameraCredentialUnavailableException ex)
        {
            return new RtspValidationResult(false, ex.Message);
        }
        catch (ArgumentException ex)
        {
            return new RtspValidationResult(false, ex.Message);
        }

        var result = await _validator.ValidateStreamAsync(CameraSourceUrl.Compose(clean, userInfo));
        return result with { Message = CameraCredentialRedaction.Scrub(result.Message, userInfo) };
    }
}

/// <summary>Username of the stored credential, for the edit wizard. Never the password.</summary>
[RequiresRole(AccessControl.Admin)]
public record GetCameraCredentialUsernameQuery(int CameraId) : IRequest<string>, IAuthorizedRequest;

public class GetCameraCredentialUsernameQueryHandler : IRequestHandler<GetCameraCredentialUsernameQuery, string>
{
    private readonly IFaceDatabase _database;
    private readonly ICameraCredentialProtector _protector;

    public GetCameraCredentialUsernameQueryHandler(IFaceDatabase database, ICameraCredentialProtector protector)
    {
        _database = database;
        _protector = protector;
    }

    public Task<string> Handle(GetCameraCredentialUsernameQuery request, CancellationToken cancellationToken)
    {
        var stored = _database.GetCameras().FirstOrDefault(c => c.Id == request.CameraId);
        if (stored is null)
            return Task.FromResult("");

        string? userInfo = CameraSourceUrl.Split(stored.Source).UserInfo;
        if (!string.IsNullOrEmpty(stored.SourceCredential))
            userInfo = _protector.TryUnprotect(stored.SourceCredential, out string plain) ? plain : null;

        return Task.FromResult(CameraSourceUrl.UserName(userInfo));
    }
}

public static class CameraCredentialRedaction
{
    /// <summary>Masks URL userinfo plus the literal password (raw and encoded) in a message.</summary>
    public static string Scrub(string? message, string? userInfo)
    {
        string safe = CameraSourceUrl.Redact(message);
        string encoded = CameraSourceUrl.EncodedPassword(userInfo);
        if (encoded.Length == 0)
            return safe;

        string decoded;
        try { decoded = Uri.UnescapeDataString(encoded); }
        catch (UriFormatException) { decoded = encoded; }

        foreach (string secret in new[] { encoded, decoded })
        {
            if (secret.Length > 0)
                safe = safe.Replace(secret, "***", StringComparison.Ordinal);
        }

        return safe;
    }
}
