using CampusGuard.Core.Application.AccessLogs.Commands;
using CampusGuard.Core.Domain.AI;
using CampusGuard.Core.Domain.Persistence;
using CampusGuard.Core.Application.Common;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CampusGuard.Web.Services;

/// <summary>
/// Demo-only fake event generator for UI walkthroughs without a running
/// worker. OFF by default; enable with "UseMockSimulator": "true" in
/// appsettings.json (pair it with "UseMockDatabase": "true" so the fake
/// events never touch a real database).
/// </summary>
public class MockVisionSimulator : BackgroundService
{
    private readonly IServiceProvider _services;
    private readonly ILogger<MockVisionSimulator> _logger;
    private readonly Random _rand = new();

    public MockVisionSimulator(IServiceProvider services, ILogger<MockVisionSimulator> logger)
    {
        _services = services;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogWarning(
            "Mock vision SIMULATOR is enabled - the events below are FAKE " +
            "(demo mode, not camera data).");

        await Task.Delay(3000, stoppingToken);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _services.CreateScope();
                var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
                var database = scope.ServiceProvider.GetRequiredService<IFaceDatabase>();

                var persons = database.GetPersons().ToList();

                bool known = persons.Count > 0 && _rand.NextDouble() < 0.7;

                if (known)
                {
                    var person = persons[_rand.Next(persons.Count)];
                    double similarity = 0.55 + _rand.NextDouble() * 0.4;

                    await mediator.Send(new RecordAccessEventCommand(
                        PersonId: person.Id,
                        UnknownPersonId: null,
                        CameraId: "Cam_Demo_1",
                        Similarity: similarity,
                        IsMatch: true,
                        Direction: _rand.NextDouble() < 0.5 ? "Entry" : "Exit",
                        LivenessVerified: false,
                        LivenessScore: null,
                        Category: PersonCategory.Normal,
                        // P7b: demo events are test data, never official traffic.
                        IsSimulated: true,
                        ClipFile: null), stoppingToken);
                }
                else
                {
                    await mediator.Send(new RecordAccessEventCommand(
                        PersonId: null,
                        UnknownPersonId: null,
                        CameraId: "Cam_Demo_1",
                        Similarity: _rand.NextDouble() * 0.4,
                        IsMatch: false,
                        Direction: "Entry",
                        LivenessVerified: false,
                        LivenessScore: null,
                        Category: "Unknown",
                        // P7b: demo events are test data, never official traffic.
                        IsSimulated: true,
                        ClipFile: null), stoppingToken);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Simulator tick failed.");
            }

            await Task.Delay(TimeSpan.FromSeconds(4 + _rand.Next(5)), stoppingToken);
        }
    }
}
