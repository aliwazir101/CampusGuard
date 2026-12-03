using CampusGuard.Core.Application.AccessLogs.Commands;
using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Application.Hardware;
using CampusGuard.Core.Domain.AI;
using CampusGuard.Core.Domain.Common;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;

namespace CampusGuard.Core.Application.Hardware.Commands;

public record CredentialScanResultDto(
    int AccessLogId,
    string Decision,        // Grant | Review | Reject (final, post-correlation)
    string Outcome,         // CredentialCheckResult name: Valid, Unknown, Revoked...
    string PersonName);

/// <summary>
/// One physical credential presentation (RFID card, fob) at a reader.
/// This is THE entry point real reader gateways use - and the Admin
/// simulator uses the exact same path with IsSimulated=true, so demos
/// exercise production logic. Resolution is honest:
///   - the credential must exist in the Credentials table (no positional
///     Card_N => first-person demo mapping),
///   - CredentialPolicy decides validity (assignment, status, window),
///   - the person's watchlist category comes from the SYNCED VIP /
///     Blacklist watchlist tables (same data the face pipeline uses),
///   - invalid-but-known credentials are Rejected and raise an alert.
/// </summary>
public record RecordCredentialScanCommand(
    string CredentialId,
    string ReaderId,
    string Direction,
    bool IsSimulated = false,
    string? SourceEventId = null
) : IRequest<CredentialScanResultDto>;

public class RecordCredentialScanCommandHandler
    : IRequestHandler<RecordCredentialScanCommand, CredentialScanResultDto>
{
    private readonly IFaceDatabase _database;
    private readonly IMediator _mediator;

    public RecordCredentialScanCommandHandler(IFaceDatabase database, IMediator mediator)
    {
        _database = database;
        _mediator = mediator;
    }

    public async Task<CredentialScanResultDto> Handle(
        RecordCredentialScanCommand request, CancellationToken cancellationToken)
    {
        string credentialId = (request.CredentialId ?? "").Trim();
        if (string.IsNullOrWhiteSpace(credentialId))
            throw new ArgumentException("Credential id is required.");

        var credential = _database.GetCredentialByCredentialId(credentialId);
        var outcome = CredentialPolicy.Evaluate(credential, DateTime.UtcNow);

        Person? person = null;
        if (credential?.PersonId is int personId)
            person = _database.GetPersonById(personId);

        string personName = person?.Name
            ?? (credential?.PersonId != null ? $"Person #{credential.PersonId}" : "Unassigned");

        // Map the credential outcome onto the access-event command.
        //   Valid                        -> known person, device-verified.
        //   Unknown / Unassigned        -> anonymous presentation => Review.
        //   Revoked/Expired/NotYetValid -> we KNOW who, but the credential
        //                                  itself is invalid => forced Reject
        //                                  (CredentialInvalid), still Verified
        //                                  because the device did read WHO.
        bool known = outcome is CredentialCheckResult.Valid
                             or CredentialCheckResult.Revoked
                             or CredentialCheckResult.Expired
                             or CredentialCheckResult.NotYetValid;
        bool credentialInvalid = known && outcome != CredentialCheckResult.Valid;

        string category = known && credential!.PersonId.HasValue
            ? ResolveWatchlistCategory(credential.PersonId.Value)
            : "Unknown";

        DateTime nowUtc = DateTime.UtcNow;
        bool faceRequired = outcome == CredentialCheckResult.Valid &&
            AccessCorrelationPolicy.RequiresFace(_database.GetCameras(), request.ReaderId);
        string credentialReference = AccessCorrelationPolicy.CredentialReference(credentialId);
        string replayKey = AccessCorrelationPolicy.ReplayKey(
            credentialId, request.ReaderId, request.Direction,
            request.IsSimulated, nowUtc, request.SourceEventId);

        var log = await _mediator.Send(new RecordAccessEventCommand(
            PersonId: known ? credential!.PersonId : null,
            UnknownPersonId: null,
            CameraId: request.ReaderId, // reader acts as the source device id
            Similarity: known ? 1.0f : 0.0f,
            IsMatch: known,
            Direction: request.Direction,
            // A physical tap implies physical presence; parity with the
            // established RFID convention (a PAD check never ran here in
            // the anti-spoofing sense, but the credential is physical).
            LivenessVerified: true,
            LivenessScore: 1.0f,
            Category: category,
            ClipFile: null,
            EventClassification: EventClassification.Access,
            VerificationLevel: known
                ? VerificationLevel.Verified
                : VerificationLevel.Unverified,
            IsSimulated: request.IsSimulated,
            CredentialInvalid: credentialInvalid,
            FaceVerificationRequired: faceRequired,
            CredentialReference: credentialReference,
            CorrelationReplayKey: replayKey
        ), cancellationToken);

        // Security signal: a known credential used while revoked/expired/
        // not-yet-valid. The transaction was already Rejected above; this
        // makes it visible in the Alerts & Response Center with evidence.
        if (credentialInvalid)
        {
            string prefix = request.IsSimulated ? "[TEST] " : "";
            string message =
                $"{prefix}INVALID CREDENTIAL USED: '{credentialId}' ({outcome}) assigned to " +
                $"{personName} presented at {request.ReaderId} ({request.Direction}). " +
                "Transaction rejected.";

            _database.SaveAlert(new Alert
            {
                TimestampUtc = log.TimestampUtc,
                AlertSource = request.ReaderId,
                Message = message,
                AlertLevel = "Medium",
                IsAcknowledged = false,
                AccessLogId = log.Id
            });

            _database.SaveNotification(new NotificationRecord
            {
                TimestampUtc = DateTime.UtcNow,
                RuleKey = "InvalidCredentialUsed",
                Subject = message,
                Channel = "System",
                Status = "Sent"
            });
        }

        return new CredentialScanResultDto(log.Id, log.Decision, outcome.ToString(), personName);
    }

    /// <summary>
    /// Person category from the SYNCED watchlist tables ("VIP" /
    /// "Blacklist" by name, entries keyed on PersonId) - the same data
    /// the face gallery maintains from enrollment-folder suffixes. No
    /// filesystem access, so this works identically in every process.
    /// </summary>
    private string ResolveWatchlistCategory(int personId)
    {
        var watchlists = _database.GetWatchlists()
            .ToDictionary(w => w.Name, w => w, StringComparer.OrdinalIgnoreCase);

        if (watchlists.TryGetValue("Blacklist", out var blacklist) &&
            _database.GetWatchlistEntries(blacklist.Id).Any(e => e.PersonId == personId))
            return PersonCategory.Blacklist;

        if (watchlists.TryGetValue("VIP", out var vip) &&
            _database.GetWatchlistEntries(vip.Id).Any(e => e.PersonId == personId))
            return PersonCategory.Vip;

        return PersonCategory.Normal;
    }
}
