using System.Reflection;
using CampusGuard.Core.Domain.Persistence;
using CampusGuard.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace CampusGuard.Tests;

public sealed partial class RecognitionFailureTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task P43_PersistedWorkerObservationMustRetainDurableAdmissionIntentAcrossRestart(bool stopBeforeAdmission)
    {
        using var f = new Fixture(); SetSnapshotImage(f, 2);
        string path = Path.Combine(f.Root, "p43-loss.db");
        using (var db = new SqliteFaceDatabase(NullLogger<SqliteFaceDatabase>.Instance, path))
        {
            SeedGroupingCamera(db, Camera);
            IFaceDatabase effective = db;
            if (stopBeforeAdmission)
            {
                effective = DispatchProxy.Create<IFaceDatabase, AdmissionStopDatabase>();
                ((AdmissionStopDatabase)(object)effective).Inner = db;
            }
            else
            {
                using var connection = new SqliteConnection($"Data Source={path}"); connection.Open();
                using var fail = connection.CreateCommand();
                fail.CommandText = "CREATE TRIGGER P43FailNotification BEFORE INSERT ON NotificationLog BEGIN SELECT RAISE(ABORT,'isolated failure'); END;";
                fail.ExecuteNonQuery();
            }
            AttachGroupingDatabase(f, effective);
            await f.Process(1, T0, detector: SnapshotFaces(1));
            try { await f.Process(2, T0.AddSeconds(.3), detector: SnapshotFaces(1)); }
            catch (OperationCanceledException) { } // isolated process-stop boundary
            catch (SqliteException) { } // injected admission failure
            Assert.Empty(GroupingAlerts(db));
            Assert.Empty(db.GetRecentNotifications(100));
        }
        // Opening storage/constructing a handler does not itself run a sweep.
        // The event, crop, review record and retry intent must survive.
        using var reopened = new SqliteFaceDatabase(NullLogger<SqliteFaceDatabase>.Instance, path);
        _ = GroupingHandler(reopened, new GroupingClock(T0.AddSeconds(10)));
        var row = Assert.Single(reopened.GetRecentAccessLogs(100), r => r.CameraId == Camera);
        Assert.False(row.IsMatch); Assert.Null(row.PersonId); Assert.NotEqual("Grant", row.Decision);
        Assert.Equal(row.SnapshotFile, reopened.GetUnknownPersonById(row.UnknownPersonId!.Value)!.BestSnapshotFile);
        AssertSnapshotColor(await File.ReadAllBytesAsync(Path.Combine(SnapshotDirectory(f), row.SnapshotFile!)), 2, "Surviving observation crop");
        Assert.Empty(GroupingAlerts(reopened));
        // Fails before correction: there is nothing durable for any retry to find.
        Assert.Single(reopened.GetUnprocessedOutboxMessages(), m => m.Type == "ObservationAlertAdmission/v1");
    }

    public class AdmissionStopDatabase : DispatchProxy
    {
        public IFaceDatabase Inner { get; set; } = null!;
        public bool StopAfter { get; set; }
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            bool admission = method!.Name is "SaveObservationAlert" or "TryProcessObservationAlertWork";
            if (admission && !StopAfter) throw new OperationCanceledException("Isolated stop after observation commit.");
            object? result;
            try { result = method.Invoke(Inner, args); }
            catch (TargetInvocationException ex) when (ex.InnerException != null) {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException).Throw(); throw;
            }
            if (admission && StopAfter) throw new OperationCanceledException("Isolated stop after admission commit.");
            return result;
        }
    }
}
