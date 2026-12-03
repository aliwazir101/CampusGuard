using System.Reflection;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;

namespace CampusGuard.Tests;

public sealed partial class RecognitionFailureTests
{
    [Theory]
    [InlineData("Known", false)]
    [InlineData("Unknown", false)]
    [InlineData("Review", false)]
    [InlineData("Known", true)]
    [InlineData("Unknown", true)]
    [InlineData("Review", true)]
    public async Task P44_InitialPersistenceFailureMustNotConsumeObservation(string kind, bool failureReturn)
    {
        using var f = new Fixture(); SetSnapshotImage(f, 2);
        using var db = RecoveryDatabase(Path.Combine(f.Root, "p44-before.db"));
        SeedGroupingCamera(db, Camera);
        if (kind == "Known")
        {
            int id = db.SavePerson(new Person { Name = "Isolated Known", Status = "Active" });
            f.Gallery.Result = new(id, "Isolated Known", .95, true, "Normal");
        }
        if (kind == "Review")
        {
            var g = CoverageGallery(f); File.Move(g.PhotoB, g.PhotoB + ".disabled"); f.LoadGallery();
        }
        var effective = DispatchProxy.Create<IFaceDatabase, InitialObservationFailure>();
        var fault = (InitialObservationFailure)(object)effective;
        fault.Inner = db; fault.Fail = true; fault.FailureReturn = failureReturn;
        var clock = new GroupingClock(T0); AttachGroupingDatabase(f, effective, clock);
        f.Worker.GetType().GetField("_recognitionClock", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(f.Worker, clock);
        try { await f.Process(1, T0); await f.Process(2, T0.AddSeconds(.3)); }
        catch (Exception) when (fault.Calls > 0) { }
        Assert.True(fault.Calls > 0);
        Assert.Empty(db.GetRecentAccessLogs(100));
        fault.Fail = false;
        for (int i = 3; i <= 20; i++)
        {
            clock.Set(T0.AddSeconds(i * .3)); await f.Process(i, T0.AddSeconds(i * .3));
        }
        // The production maintenance sweep is ticked explicitly in this isolated
        // harness. The baseline has no such recovery operation.
        var retry = f.Worker.GetType().GetMethod("RetryPendingRecognitionObservationsAsync");
        if (retry != null) await (Task)retry.Invoke(f.Worker, new object[] { T0.AddSeconds(10), CancellationToken.None })!;
        var row = Assert.Single(db.GetRecentAccessLogs(100));
        Assert.NotNull(row.SnapshotFile);
        AssertSnapshotColor(await File.ReadAllBytesAsync(Path.Combine(SnapshotDirectory(f), row.SnapshotFile!)), 2, "Retried original crop");
        Assert.Equal(kind == "Known", row.IsMatch);
        if (kind != "Known") Assert.Null(row.PersonId);
        if (kind == "Unknown") Assert.Equal(row.SnapshotFile, db.GetUnknownPersonById(row.UnknownPersonId!.Value)!.BestSnapshotFile);
    }

    public class InitialObservationFailure : DispatchProxy
    {
        public IFaceDatabase Inner { get; set; } = null!;
        public bool Fail { get; set; }
        public bool FailureReturn { get; set; }
        public int Calls { get; private set; }
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method!.Name is "SaveAccessLog" or "SaveAccessLogWithAlertIntent" or "SaveRecognitionObservation")
            {
                Calls++;
                if (Fail)
                {
                    if (!FailureReturn) throw new IOException("Isolated initial persistence failure.");
                    if (method.ReturnType == typeof(int)) return -1;
                    var constructor = method.ReturnType.GetConstructors().Single();
                    return constructor.Invoke(constructor.GetParameters().Select(p => p.ParameterType == typeof(int) ? (object)(-1)
                        : p.ParameterType.IsValueType ? Activator.CreateInstance(p.ParameterType) : null).ToArray());
                }
            }
            try { return method.Invoke(Inner, args); }
            catch (TargetInvocationException ex) when (ex.InnerException != null)
            { System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException).Throw(); throw; }
        }
    }
}
