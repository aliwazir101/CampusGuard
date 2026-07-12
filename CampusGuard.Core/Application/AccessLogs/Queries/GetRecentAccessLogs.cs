using CampusGuard.Core.Domain.Persistence;
using CampusGuard.Core.Application.Common;

namespace CampusGuard.Core.Application.AccessLogs.Queries;

public record AccessLogDto(
    int Id,
    DateTime TimestampLocal,
    string PersonName,
    string PersonType,
    string RegistrationNo,
    string CameraId,
    double Similarity,
    bool IsMatch,
    string Direction,
    bool LivenessVerified,
    double? LivenessScore,
    string Decision,
    string Category,
    string? ClipFile
);

public record GetRecentAccessLogsQuery(int Count = 50) : IRequest<List<AccessLogDto>>;

public class GetRecentAccessLogsQueryHandler : IRequestHandler<GetRecentAccessLogsQuery, List<AccessLogDto>>
{
    private readonly IFaceDatabase _database;

    public GetRecentAccessLogsQueryHandler(IFaceDatabase database)
    {
        _database = database;
    }

    public Task<List<AccessLogDto>> Handle(GetRecentAccessLogsQuery request, CancellationToken cancellationToken)
    {
        var persons = _database.GetPersons().ToDictionary(p => p.Id);
        var logs = _database.GetRecentAccessLogs(request.Count);

        var list = logs.Select(l =>
        {
            string name = "Unknown";
            string type = "Visitor";
            string regNo = "-";

            if (l.PersonId.HasValue && persons.TryGetValue(l.PersonId.Value, out var p))
            {
                name = p.Name;
                type = p.PersonType;
                regNo = p.RegistrationNo;
            }
            else if (l.UnknownPersonId.HasValue)
            {
                name = $"Unknown #{l.UnknownPersonId}";
            }

            return new AccessLogDto(
                l.Id,
                l.TimestampUtc.ToLocalTime(),
                name,
                type,
                regNo,
                l.CameraId,
                l.Similarity,
                l.IsMatch,
                l.Direction,
                l.LivenessVerified,
                l.LivenessScore,
                l.Decision,
                l.Category,
                l.ClipFile
            );
        }).ToList();

        return Task.FromResult(list);
    }
}
