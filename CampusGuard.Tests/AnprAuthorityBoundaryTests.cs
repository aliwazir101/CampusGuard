using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Net;
using CampusGuard.Core.Application.AccessEvents.Queries;
using CampusGuard.Core.Application.AccessLogs.Commands;
using CampusGuard.Core.Application.Attendance.Queries;
using CampusGuard.Core.Application.Dashboard.Queries;
using CampusGuard.Core.Application.Reports.Queries;
using CampusGuard.Core.Application.Vehicles.Queries;
using CampusGuard.Core.Domain.Common;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Hardware;
using CampusGuard.Infrastructure.AI.Anpr;
using CampusGuard.Infrastructure.Hardware;
using CampusGuard.Infrastructure.Persistence;
using CampusGuard.VisionWorker.Configuration;
using CampusGuard.VisionWorker.HostedServices;
using CampusGuard.VisionWorker.Plates;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using CampusGuard.Web.Components.Pages;
using OpenCvSharp;

using CampusGuard.Core.Application.Activity.Queries;
using CampusGuard.Core.Application.Users;
using CampusGuard.Core.Domain.Persistence;
using CampusGuard.Web.Services;
using Microsoft.Data.Sqlite;

namespace CampusGuard.Tests;

public sealed partial class RecognitionFailureTests
{
    private sealed class A2Engine(string text = "ABC123", double confidence = .99, bool fail = false) : IAnprEngine
    {
        public bool IsShadowAvailable => false;
        public string ShadowModelName => "isolated";
        public AnprFrameAnalysis AnalyzeDetailed(Mat mat, PlateDetectionRoi? roi = null) => fail
            ? throw new InvalidOperationException("isolated inference unavailable")
            : new([new(new Rect(80,150,140,40), .99f, text, [], confidence)], [], 1,
                PlateDetectionRoiPlanner.Create(mat.Width, mat.Height, null));
        public PlateShadowRead ReadShadow(Mat mat, PlateResult plate) =>
            new DisabledPlateShadowReader(PlateShadowReadStatus.Disabled, "isolated", "disabled").Read(mat,plate.Corners,plate.Box);
        public void Dispose() { }
    }
    private sealed class A2Door : IDoorControllerAdapter
    {
        public string DeviceId => "A2-door";
        public string DeviceName => DeviceId;
        public bool IsConnected => true;
        public bool IsSimulated => false; // exercises production acknowledgement with fake IO only
        public int Opens;
        public Task<DeviceStatus> GetStatusAsync() => Task.FromResult(DeviceStatus.Online);
        public Task<bool> OpenDoorAsync() { Opens++; return Task.FromResult(true); }
        public Task<bool> CloseDoorAsync() => Task.FromResult(true);
    }
    private static async Task A2Frames(Fixture f, IAnprEngine engine)
    {
        using var image = new Mat(360,640,MatType.CV_8UC3,new Scalar(20,80,180));
        byte[] bytes=image.ToBytes(".jpg");
        for(int i=1;i<=5;i++) await (Task)typeof(CameraWorker).GetMethod("ProcessFrameAsync",P9Private)!.Invoke(f.Worker,
            new object?[]{new CameraFrameTask(Camera,"Entry","Plate",bytes,DateTime.UtcNow,
                RuntimeKey:"camera:1",PipelineGeneration:1,CaptureSequence:i),new Detector(),f.Aligner,engine,CancellationToken.None})!;
    }
    private static RecordingMediator A2Attach(Fixture f, SqliteFaceDatabase db, RecordAccessEventCommandHandler handler)
    {
        f.Settings.DatabasePath=Path.Combine(f.Root,"a2.db");
        f.Settings.SavePlateCrops=true; f.Settings.AnprPaddlePromotionEnabled=false;
        f.Settings.AnprPaddleShadowSaveDiagnosticCrops=false; f.Settings.AnprCandidateSaveRejectedOverlays=false;
        f.Settings.AnprRoiSaveOverlay=false;
        ((CameraSettings)typeof(CameraWorker).GetField("_settings",P9Private)!.GetValue(f.Worker)!).AnprFrameStride=1;
        typeof(CameraWorker).GetField("_database",P9Private)!.SetValue(f.Worker,db);
        var mediator=new RecordingMediator(handler);
        typeof(CameraWorker).GetField("_mediator",P9Private)!.SetValue(f.Worker,mediator);
        var watch=new PlateWatchlistService(NullLogger<PlateWatchlistService>.Instance,Options.Create(f.Settings),db);
        watch.Load(); typeof(CameraWorker).GetField("_plateWatchlist",P9Private)!.SetValue(f.Worker,watch);
        return mediator;
    }
    [Theory]
    [InlineData("unregistered")]
    [InlineData("registered")]
    [InlineData("expired")]
    [InlineData("Blacklist")]
    [InlineData("VIP")]
    public async Task ANPRA2_WorkerObservationsNeverGrantOrCompletePendingAccess(string kind)
    {
        using var f=new Fixture(); using var db=RecoveryDatabase(Path.Combine(f.Root,"a2.db"));
        int person=db.SavePerson(new Person{Name="A2 Person",RegistrationNo="A2",PersonType="Student",Status="Active",ValidFrom=DateTime.UtcNow.AddDays(-1),ValidTo=DateTime.UtcNow.AddYears(1)});
        db.SaveCamera(new CameraDevice{Name=Camera,Enabled=true,Purpose="Plate",OperationalPurpose=CameraOperationalPurpose.AccessVerification,AssociatedAccessPointId="A2-rfid",DoorControllerId="A2-door"});
        if(kind is "registered" or "expired")db.SaveRegisteredVehicle(new RegisteredVehicle{Plate="ABC123",PlateKey="ABC123",OwnershipType="Student",OwnerPersonId=person,Status="Active",ValidFromUtc=DateTime.UtcNow.AddDays(-5),ValidUntilUtc=DateTime.UtcNow.AddDays(kind=="expired"?-1:1)});
        if(kind is "Blacklist" or "VIP")db.SavePlateWatchEntry(new PlateWatchEntry{Plate="ABC123",PlateKey="ABC123",Category=kind,CreatedBy="isolated",CreatedUtc=DateTime.UtcNow});
        var registry=new MockHardwareRegistry();var door=new A2Door();registry.RegisterAdapter(door);
        var handler=new RecordAccessEventCommandHandler(db,registry,NullLogger<RecordAccessEventCommandHandler>.Instance);
        var pending=await handler.Handle(new(person,null,"A2-rfid",1,true,"Entry",true,1,"Normal",null,
            EventClassification:EventClassification.Access,VerificationLevel:VerificationLevel.Verified,
            FaceVerificationRequired:true,CredentialReference:"A2-card",CorrelationReplayKey:Guid.NewGuid().ToString()),default);
        var mediator=A2Attach(f,db,handler);await A2Frames(f,new A2Engine());
        var row=Assert.Single(db.GetRecentPlateEvents(20));
        var formal=await new GetAccessEventsQueryHandler(db).Handle(new(),default);
        var stats=await new GetEntryExitStatsQueryHandler(db).Handle(new(),default);
        var dashboard=await new GetDashboardStatsQueryHandler(db).Handle(new(),default);
        var report=Assert.Single(await new GetReportEventsQueryHandler(db).Handle(new(DateTime.Today,DateTime.Today,null,null,"Vehicle"),default));
        var attendance=Assert.Single(await new GetAttendanceProjectionQueryHandler(db).Handle(new(DateTime.Today),default));
        string pendingState=db.GetAccessCorrelation(pending.Id)!.State;
        File.WriteAllText(Path.Combine(f.Root,"a2-observed.json"),JsonSerializer.Serialize(new{kind,row.Decision,report.EventClassification,report.AuthorityStatus,formalCount=formal.Count,stats.EntriesToday,dashboard.GrantedToday,attendance.Present,pendingState,door.Opens,mediatorCalls=mediator.Commands.Count,alerts=db.GetRecentAlerts(20).Count()}));
        Assert.Equal("Observed",row.Decision);
        Assert.Equal(EventClassification.Observation,report.EventClassification);
        Assert.Contains("no access authority",report.AuthorityStatus);
        Assert.Single(formal);Assert.All(formal,x=>Assert.Equal("Face",x.EventType));
        Assert.Equal(0,stats.EntriesToday);Assert.Equal(0,dashboard.GrantedToday);
        Assert.False(attendance.Present);Assert.Equal("AwaitingFace",pendingState);
        Assert.Equal(0,door.Opens);Assert.Empty(mediator.Commands);
        Assert.Equal(kind=="Blacklist"?1:0,db.GetRecentAlerts(20).Count());
        Assert.Single(await new GetRecentPlateEventsQueryHandler(db).Handle(new(),default));
    }
    [Fact]
    public async Task ANPRA2_LegacyStoredGrantIsPreservedButNotFormalAccess()
    {
        using var f=new Fixture();using var db=RecoveryDatabase(Path.Combine(f.Root,"legacy.db"));
        int id=db.SavePlateEvent(new PlateEvent{PlateText="LEG123",CameraId=Camera,Decision="Grant",TimestampUtc=DateTime.UtcNow});
        Assert.Empty(await new GetAccessEventsQueryHandler(db).Handle(new(),default));
        Assert.Equal(0,(await new GetEntryExitStatsQueryHandler(db).Handle(new(),default)).EntriesToday);
        Assert.Equal(0,(await new GetDashboardStatsQueryHandler(db).Handle(new(),default)).GrantedToday);
        var report=Assert.Single(await new GetReportEventsQueryHandler(db).Handle(new(DateTime.Today,DateTime.Today,null,null,"Vehicle"),default));
        Assert.Equal("Grant",report.Decision);Assert.Contains("unverified",report.AuthorityStatus);
        Assert.Equal("Grant",db.GetPlateEventById(id)!.Decision);
    }
    [Fact]
    public async Task ANPRA2_FormalHandlerStillGrantsAndCreditsAttendance()
    {
        using var f=new Fixture();using var db=RecoveryDatabase(Path.Combine(f.Root,"formal.db"));
        int person=db.SavePerson(new Person{Name="Formal",RegistrationNo="FORMAL",PersonType="Student",Status="Active",ValidFrom=DateTime.UtcNow.AddDays(-1),ValidTo=DateTime.UtcNow.AddYears(1)});
        db.SaveCamera(new CameraDevice{Name="A2-rfid",Enabled=true,Purpose="RFID",OperationalPurpose=CameraOperationalPurpose.FaceAccess,DoorControllerId="A2-door"});
        var registry=new MockHardwareRegistry();var door=new A2Door();registry.RegisterAdapter(door);
        var handler=new RecordAccessEventCommandHandler(db,registry,NullLogger<RecordAccessEventCommandHandler>.Instance);
        var row=await handler.Handle(new(person,null,"A2-rfid",1,true,"Entry",true,1,"Normal",null,EventClassification:EventClassification.Access,VerificationLevel:VerificationLevel.Verified),default);
        Assert.Equal(1,door.Opens);
        Assert.Equal("Grant",row.Decision);Assert.Single(await new GetAccessEventsQueryHandler(db).Handle(new(),default));
        Assert.Equal(1,(await new GetEntryExitStatsQueryHandler(db).Handle(new(),default)).EntriesToday);
        Assert.Equal(1,(await new GetDashboardStatsQueryHandler(db).Handle(new(),default)).GrantedToday);
        Assert.True(Assert.Single(await new GetAttendanceProjectionQueryHandler(db).Handle(new(DateTime.Today),default)).Present);
    }

    [Theory]
    [InlineData("empty")]
    [InlineData("low-confidence")]
    [InlineData("inference-unavailable")]
    public async Task ANPRA2_UnacceptedInferenceCannotCreateAuthority(string mode)
    {
        using var f=new Fixture();using var db=RecoveryDatabase(Path.Combine(f.Root,"unavailable.db"));
        var mediator=A2Attach(f,db,GroupingHandler(db,TimeProvider.System));
        await A2Frames(f,new A2Engine(mode=="empty"?"":"ABC123",mode=="low-confidence"?.01:.99,mode=="inference-unavailable"));
        Assert.Empty(db.GetRecentPlateEvents(20));Assert.Empty(db.GetRecentAccessLogs(20));Assert.Empty(mediator.Commands);
        Assert.Equal(0,(await new GetDashboardStatsQueryHandler(db).Handle(new(),default)).GrantedToday);
    }
    [Fact]
    public async Task ANPRA2_UnavailableWatchlistCannotFallBackToGrant()
    {
        using var f=new Fixture();using var db=RecoveryDatabase(Path.Combine(f.Root,"watch-unavailable.db"));
        A2Attach(f,db,GroupingHandler(db,TimeProvider.System));
        var proxy=DispatchProxy.Create<IFaceDatabase,FaultDatabase>();var fault=(FaultDatabase)(object)proxy;
        fault.Inner=db;fault.Available=true;fault.FailMethod="GetPlateWatchEntries";
        var watch=new PlateWatchlistService(NullLogger<PlateWatchlistService>.Instance,Options.Create(f.Settings),proxy);watch.Load();
        typeof(CameraWorker).GetField("_plateWatchlist",P9Private)!.SetValue(f.Worker,watch);
        typeof(CameraWorker).GetField("_database",P9Private)!.SetValue(f.Worker,proxy);
        await A2Frames(f,new A2Engine());
        Assert.Equal("Observed",Assert.Single(db.GetRecentPlateEvents(10)).Decision);
        Assert.Empty(await new GetAccessEventsQueryHandler(db).Handle(new(),default));
        // A1-07 health/readiness remains pending; failure cannot acquire access authority.
    }
    [Fact]
    public async Task ANPRA2_LegacySchemaMigrationPreservesValuesAndDoesNotInventProvenance()
    {
        using var f=new Fixture();string path=Path.Combine(f.Root,"old-schema.db");
        using(var conn=new SqliteConnection($"Data Source={path}"))
        {
            conn.Open();using var cmd=conn.CreateCommand();cmd.CommandText=@"CREATE TABLE PlateEvents (Id INTEGER PRIMARY KEY AUTOINCREMENT,TimestampUtc TEXT NOT NULL,PlateText TEXT NOT NULL,CameraId TEXT NOT NULL,Score REAL NOT NULL,Category TEXT NOT NULL,Decision TEXT NOT NULL,Direction TEXT NOT NULL,ClipFile TEXT);
INSERT INTO PlateEvents VALUES (1,$now,'OLD123','old-camera',0.99,'Normal','Grant','Entry','existing.mp4');";
            cmd.Parameters.AddWithValue("$now",DateTime.UtcNow.ToString("o"));cmd.ExecuteNonQuery();
        }
        using(var db=RecoveryDatabase(path))
        {
            var legacy=db.GetPlateEventById(1)!;Assert.Equal("Grant",legacy.Decision);Assert.Equal("",legacy.ObservationSource);Assert.Equal("existing.mp4",legacy.ClipFile);
            db.SavePlateEvent(new PlateEvent{PlateText="NEW123",CameraId=Camera,ObservationSource=PlateObservationAuthority.PassiveAnpr});
            Assert.Empty(await new GetAccessEventsQueryHandler(db).Handle(new(),default));
        }
        using var reopened=RecoveryDatabase(path);
        var rows=reopened.GetRecentPlateEvents(10).ToArray();Assert.Equal(2,rows.Length);
        Assert.Equal("",rows.Single(x=>x.Id==1).ObservationSource);Assert.Equal("Grant",rows.Single(x=>x.Id==1).Decision);
        Assert.Equal(PlateObservationAuthority.PassiveAnpr,rows.Single(x=>x.Id!=1).ObservationSource);
        Assert.All(reopened.GetPlateEventsInRange(DateTime.UtcNow.AddDays(-1),DateTime.UtcNow.AddDays(1)),x=>Assert.Equal(x.ObservationSource,reopened.GetPlateEventById(x.Id)!.ObservationSource));
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ANPRA2_ProvidersAndUnknownProvenanceStayNonAuthoritative(bool sqlite)
    {
        using var f=new Fixture();using var sql=sqlite?RecoveryDatabase(Path.Combine(f.Root,"provider.db")):null;
        IFaceDatabase db=sql is null?new MockFaceDatabase():sql;
        foreach(string source in new[]{"",PlateObservationAuthority.PassiveAnpr,"FormalAccess"})
            db.SavePlateEvent(new PlateEvent{PlateText="ABC123",CameraId=Camera,ObservationSource=source,Decision="Grant"});
        var rows=(await new GetRecentPlateEventsQueryHandler(db).Handle(new(),default)).Where(x=>x.CameraId==Camera).ToArray();
        Assert.Equal(3,rows.Length);Assert.All(rows,x=>{Assert.False(x.HasAccessAuthority);Assert.Equal("Unverified",x.VerificationLevel);Assert.Equal("Observation",x.EventClassification);});
        Assert.Contains(rows,x=>x.ObservationSource=="FormalAccess"&&x.AuthorityStatus.Contains("unverified"));
        Assert.DoesNotContain(await new GetAccessEventsQueryHandler(db).Handle(new(),default),x=>x.EventType=="Plate");
    }
    [Theory]
    [InlineData("vehicles",false)] [InlineData("vehicles",true)]
    [InlineData("report",false)] [InlineData("report",true)]
    public async Task ANPRA2_ProductionMarkupDistinguishesStoredDecisionAndAuthority(string surface,bool legacy)
    {
        using var f=new Fixture();using var db=RecoveryDatabase(Path.Combine(f.Root,"render.db"));
        db.SavePlateEvent(new PlateEvent{PlateText="RENDER123",CameraId=Camera,Decision=legacy?"Grant":"Observed",ObservationSource=legacy?"":PlateObservationAuthority.PassiveAnpr});
        var rows=await new GetRecentPlateEventsQueryHandler(db).Handle(new(),default);
        var reports=await new GetReportEventsQueryHandler(db).Handle(new(DateTime.Today,DateTime.Today,null,null,"Vehicle"),default);
        ComponentBase page=surface=="report"?P9Page("report",new(new(0,0,0,0,0,0),[]),reports):new Vehicles();
        void Set(string name,object value)=>page.GetType().GetField(name,P9Private)!.SetValue(page,value);
        Set("_ctx",new CurrentUserContext("isolated","Admin",UserScope.Unscoped));
        if(surface=="vehicles")Set("_events",rows);
        using var services=new ServiceCollection().AddLogging().BuildServiceProvider();
        await using var renderer=new HtmlRenderer(services,services.GetRequiredService<ILoggerFactory>());
        string html=WebUtility.HtmlDecode(await renderer.Dispatcher.InvokeAsync(async()=>
            (await renderer.RenderComponentAsync<P9MarkupProbe>(ParameterView.FromDictionary(new Dictionary<string,object?>{[nameof(P9MarkupProbe.Page)]=page}))).ToHtmlString()));
        Assert.Contains(Assert.Single(rows).AuthorityStatus,html);Assert.Contains("RENDER123",html);
        Assert.DoesNotContain("Verified (ANPR)",html);Assert.DoesNotContain("Formal ANPR movements",html);
        Assert.DoesNotContain("u14-decision grant\">Grant",html);
        if(Environment.GetEnvironmentVariable("CAMPUSGUARD_A2_EVIDENCE_DIR") is {Length:>0} output)
        {Directory.CreateDirectory(output);await File.WriteAllTextAsync(Path.Combine(output,$"{surface}-{legacy}.html"),html);}
    }
    // UI-4: the old first page (Home) became Overview and Live. This is the "home" case of
    // the test above, on the page that now shows records: Live's feed and numbers, rendered
    // whole against the same database.
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task ANPRA2_TheLivePageShowsAPlateReadAsAnObservation(bool legacy)
    {
        using var f=new Fixture();using var db=RecoveryDatabase(Path.Combine(f.Root,"render-live.db"));
        db.SavePlateEvent(new PlateEvent{PlateText="RENDER123",CameraId=Camera,Decision=legacy?"Grant":"Observed",ObservationSource=legacy?"":PlateObservationAuthority.PassiveAnpr});
        using var host=new Ui4PageHost(CampusGuard.Core.Application.Common.AccessControl.Admin,database:db);
        string html=WebUtility.HtmlDecode(await host.RenderAsync<Live>());
        Assert.Contains("RENDER123",html);Assert.Contains(">Plate read<",html);
        Assert.DoesNotContain("Verified (ANPR)",html);Assert.DoesNotContain("Formal ANPR movements",html);
        Assert.DoesNotContain("u14-decision grant\">Grant",html);
        // A stored "Grant" on a passive read is never shown as a decision, and never counted as an entry.
        Assert.DoesNotContain(">Grant<",html);Assert.DoesNotContain(">Entry granted<",html);
        Assert.Contains(LiveView.EntriesLine,html);Assert.DoesNotContain("Entries today:",html);
        Assert.Matches(@"<span class=""lv-num-value""[^>]*>1</span>\s*<span class=""lv-num-label""[^>]*>Vehicles seen</span>",html);
    }
    [Fact]
    public async Task ANPRA2_ReportExportActivityAndScopeRetainObservationAuthority()
    {
        using var f=new Fixture();using var db=RecoveryDatabase(Path.Combine(f.Root,"export.db"));
        db.SavePlateEvent(new PlateEvent{PlateText="LEG123",CameraId=Camera,Decision="Grant"});
        db.SavePlateEvent(new PlateEvent{PlateText="NEW123",CameraId=Camera,ObservationSource=PlateObservationAuthority.PassiveAnpr});
        db.SavePlateEvent(new PlateEvent{PlateText="HIDDEN123",CameraId="other-camera",ObservationSource=PlateObservationAuthority.PassiveAnpr});
        var scope=new UserScope(false,[Camera],[]);
        var reports=await new GetReportEventsQueryHandler(db).Handle(new(DateTime.Today,DateTime.Today,null,null,"Vehicle",scope),default);
        Assert.Equal(2,reports.Count);Assert.All(reports,x=>Assert.Equal("Observation",x.EventClassification));
        Assert.Equal(2,(await new GetDashboardStatsQueryHandler(db).Handle(new(scope),default)).AnprToday);
        var activity=await new GetRecentActivityQueryHandler(new P9ActivityMediator(db)).Handle(new(20,scope),default);
        Assert.Equal(2,activity.Count);Assert.All(activity,x=>Assert.NotEqual("Formal access transaction",x.AuthorityStatus));
        var page=P9Page("report",new(new(0,0,0,0,0,0),[]),reports);var sink=new P9DownloadSink();
        typeof(Reports).GetProperty("JS",P9Private)!.SetValue(page,sink);
        // Set the actual export query context, not only a replacement CSV builder.
        typeof(Reports).GetField("_ctx",P9Private)!.SetValue(page,new CurrentUserContext("isolated","Admin",scope));
        await (Task)typeof(Reports).GetMethod("ExportCsvAsync",P9Private)!.Invoke(page,null)!;
        string csv=Encoding.UTF8.GetString(sink.Bytes);
        Assert.Contains("LEG123",csv);Assert.Contains("Grant",csv);Assert.Contains("access authority unverified",csv);
        Assert.Contains("NEW123",csv);Assert.Contains("no access authority",csv);Assert.DoesNotContain("HIDDEN123",csv);Assert.DoesNotContain("Formal access transaction",csv);
        QuestPDF.Settings.License=QuestPDF.Infrastructure.LicenseType.Community;
        await (Task)typeof(Reports).GetMethod("ExportPdfAsync",P9Private)!.Invoke(page,null)!;
        Assert.StartsWith("%PDF",Encoding.ASCII.GetString(sink.Bytes.Take(8).ToArray()));
        if(Environment.GetEnvironmentVariable("CAMPUSGUARD_A2_EVIDENCE_DIR") is {Length:>0} output)
        {Directory.CreateDirectory(output);await File.WriteAllTextAsync(Path.Combine(output,"observations.csv"),csv);await File.WriteAllBytesAsync(Path.Combine(output,"observations.pdf"),sink.Bytes);}
    }

    [Fact]
    public void ANPRA2_CompiledLiveEntryExitWiringOnlySubscribesToFormalStream()
    {
        // Inspect the actual compiled wiring without running the page (OPS-2 D17: the page
        // reads the in-process LiveEventFeed; it never connects to the hub).
        var ops=typeof(System.Reflection.Emit.OpCodes).GetFields(BindingFlags.Public|BindingFlags.Static)
            .Where(x=>x.FieldType==typeof(System.Reflection.Emit.OpCode))
            .Select(x=>(System.Reflection.Emit.OpCode)x.GetValue(null)!).ToDictionary(x=>unchecked((ushort)x.Value));
        (List<string> Strings,List<MethodBase> Calls) Scan(MethodInfo body)
        {
            byte[] il=body.GetMethodBody()!.GetILAsByteArray()!;
            var strings=new List<string>();var calls=new List<MethodBase>();
            for(int i=0;i<il.Length;)
            {
                ushort key=il[i++];if(key==0xfe)key=(ushort)(0xfe00|il[i++]);var op=ops[key];
                if(op==System.Reflection.Emit.OpCodes.Ldstr)strings.Add(body.Module.ResolveString(BitConverter.ToInt32(il,i)));
                if(op.OperandType==System.Reflection.Emit.OperandType.InlineMethod)
                {try{if(body.Module.ResolveMethod(BitConverter.ToInt32(il,i)) is {} called)calls.Add(called);}catch(ArgumentException){}}
                i+=op.OperandType switch {
                    System.Reflection.Emit.OperandType.InlineNone=>0,
                    System.Reflection.Emit.OperandType.ShortInlineBrTarget or System.Reflection.Emit.OperandType.ShortInlineI or System.Reflection.Emit.OperandType.ShortInlineVar=>1,
                    System.Reflection.Emit.OperandType.InlineVar=>2,
                    System.Reflection.Emit.OperandType.InlineI8 or System.Reflection.Emit.OperandType.InlineR=>8,
                    System.Reflection.Emit.OperandType.InlineSwitch=>4+4*BitConverter.ToInt32(il,i),
                    _=>4 };
            }
            return (strings,calls);
        }
        var subscribe=Scan(typeof(EntryExit).GetMethod("SubscribeLiveFeed",P9Private)!);
        Assert.Contains(subscribe.Calls,m=>m.DeclaringType==typeof(CampusGuard.Web.Services.LiveEventFeed)&&m.Name==nameof(CampusGuard.Web.Services.LiveEventFeed.SubscribeAccessEvents));
        Assert.DoesNotContain(subscribe.Calls,m=>m.Name==nameof(CampusGuard.Web.Services.LiveEventFeed.SubscribePlateEvents));
        // Nowhere on the page either: its methods, lambdas and async state machines.
        const BindingFlags All=BindingFlags.Instance|BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.DeclaredOnly;
        IEnumerable<Type> WithNested(Type t)=>new[]{t}.Concat(t.GetNestedTypes(All).SelectMany(WithNested));
        var everyCall=WithNested(typeof(EntryExit)).SelectMany(t=>t.GetMethods(All)).Where(m=>m.GetMethodBody() is not null).SelectMany(m=>Scan(m).Calls).ToList();
        Assert.Contains(everyCall,m=>m.Name==nameof(CampusGuard.Web.Services.LiveEventFeed.SubscribeAccessEvents));
        Assert.DoesNotContain(everyCall,m=>m.Name==nameof(CampusGuard.Web.Services.LiveEventFeed.SubscribePlateEvents));
        // The handler keeps the formal Access classification filter.
        var handler=typeof(EntryExit).GetMethod("OnLiveAccessEventAsync",P9Private)!;
        var state=handler.GetCustomAttribute<System.Runtime.CompilerServices.AsyncStateMachineAttribute>()!.StateMachineType;
        Assert.Contains(EventClassification.Access,Scan(state.GetMethod("MoveNext",P9Private)!).Strings);
    }

}
