using System.Reflection;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Net;
using CampusGuard.Core.Application.Vehicles.Queries;
using CampusGuard.Core.Application.Incidents;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;
using CampusGuard.Infrastructure.Persistence;
using CampusGuard.VisionWorker.HostedServices;
using CampusGuard.VisionWorker.Pipeline;
using CampusGuard.Web.Configuration;
using CampusGuard.Web.Services;
using CampusGuard.Web.Components.Pages;
using CampusGuard.Core.Application.Users;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace CampusGuard.Tests;

public sealed partial class RecognitionFailureTests
{
    private static void A5Writer(Fixture f, Func<string,Mat,bool> write) =>
        typeof(CameraWorker).GetField("_writePlateImage", P9Private)!.SetValue(f.Worker,write);
    private static async Task A5Visit(Fixture f, int color, long epoch = 1)
    {
        if(epoch != 1) f.Register(epoch);
        using var image = A5Image(color);
        for(int i=1;i<=5;i++)
            await (Task)typeof(CameraWorker).GetMethod("ProcessFrameAsync", P9Private)!.Invoke(f.Worker,
                [new CameraFrameTask("A3-camera-1","Entry","Plate",image.ToBytes(".jpg"),T0.AddSeconds(i*.1),
                    RuntimeKey:"camera:1",PipelineGeneration:epoch,CaptureSequence:i),new Detector(),f.Aligner,new A3Engine(),CancellationToken.None])!;
    }
    private static bool A5Publish(Fixture f, Mat image, string name) =>
        (bool)typeof(CameraWorker).GetMethod("TryWritePlateCrop",P9Private)!.Invoke(f.Worker,[image,name])!;

    [Fact]
    public async Task ANPRA5_ThreePersistedCropsRetrievalDetailsAndIncidentUseExactAssociation()
    {
        using var f=new Fixture();using var db=A3Database(f);
        for(int i=0;i<3;i++) await A5Visit(f,i,i+1);
        var rows=db.GetRecentPlateEvents(20).OrderBy(x=>x.Id).ToArray();Assert.Equal(3,rows.Length);
        Assert.Single(rows.Select(x=>x.TimestampUtc).Distinct());Assert.Equal(3,rows.Select(x=>x.CropFile).Distinct().Count());
        var dtos=await new GetRecentPlateEventsQueryHandler(db).Handle(new(),default);
        for(int i=0;i<3;i++)
        {
            var row=rows[i];Assert.Equal("Available",row.CropStatus);Assert.Equal("Observed",row.Decision);
            Assert.Equal(row.CropFile,db.GetPlateEventById(row.Id)!.CropFile);
            Assert.Equal(row.CropFile,db.GetPlateEventsInRange(T0.AddSeconds(-1),T0.AddSeconds(2)).Single(x=>x.Id==row.Id).CropFile);
            A5Color(Path.Combine(A5Directory(f),row.CropFile!),i);
            var served=await A5Retrieve(A5Directory(f),row.CropFile!);Assert.Equal(200,served.Status);
            Assert.Equal(File.ReadAllBytes(Path.Combine(A5Directory(f),row.CropFile!)),served.Bytes);
            string copy=Path.Combine(f.Root,$"retrieved-{i}.jpg");File.WriteAllBytes(copy,served.Bytes);A5Color(copy,i);
            var dto=dtos.Single(x=>x.Id==row.Id);Assert.Equal(row.CropFile,dto.CropFile);Assert.False(dto.HasAccessAuthority);
            string html=await A5RenderVehicle(dto);Assert.Contains("/plate-snapshots/"+row.CropFile,html);
            Assert.Contains("View this observation",html);
        }
        int incident=db.SaveIncident(new Incident{IncidentNumber="A5-1",Title="Crop association",Category=IncidentWorkflow.Other,Severity=IncidentWorkflow.High,Status=IncidentWorkflow.New});
        foreach(var row in rows) db.SaveIncidentLink(new IncidentLink{IncidentId=incident,LinkType=IncidentLinkTypes.PlateEvent,ReferenceId=row.Id});
        var files=new IncidentEvidenceFileStore(Microsoft.Extensions.Options.Options.Create(new DashboardSettings{DatabasePath=Path.Combine(f.Root,"isolated.db")}));
        Assert.Equal(3,await new PreserveIncidentEvidenceCommandHandler(db,files).Handle(new(incident,"Preserve exact crops","test","Operator"),default));
        var held=db.GetIncidentEvidence(incident).ToArray();Assert.Equal(3,held.Length);
        foreach(var row in rows) {var item=Assert.Single(held,x=>x.FileName==row.CropFile);Assert.Equal("Held",item.Status);Assert.Equal("Plates",item.StorageArea);}
        Assert.Empty(db.GetRecentAccessLogs(20));Assert.Empty(db.GetRecentAlerts(20));
        Assert.Equal(401,(await A5Retrieve(A5Directory(f),rows[0].CropFile!,false)).Status);
        using var reopened=RecoveryDatabase(Path.Combine(f.Root,"a3.db"));
        Assert.Equal(rows.Select(x=>x.CropFile),reopened.GetRecentPlateEvents(20).OrderBy(x=>x.Id).Select(x=>x.CropFile));
    }

    [Theory]
    [InlineData("false")][InlineData("throw")][InlineData("empty")][InlineData("missing")][InlineData("corrupt")][InlineData("wrong-size")][InlineData("truncated")][InlineData("png")]
    public async Task ANPRA5_FailedEvidenceKeepsPassiveObservationAndCleansOnlyStaging(string failure)
    {
        using var f=new Fixture();using var db=A3Database(f);int writes=0;
        A5Writer(f,(path,image)=>{
            writes++;
            if(failure=="missing"){File.Delete(path);return true;}
            if(failure=="empty")return true;
            if(failure=="truncated"){var bytes=image.ToBytes(".jpg");File.WriteAllBytes(path,bytes[..^2]);return true;}
            if(failure=="png"){File.WriteAllBytes(path,image.ToBytes(".png"));return true;}
            if(failure=="wrong-size"){using var wrong=new Mat(1,1,MatType.CV_8UC3,Scalar.All(70));return Cv2.ImWrite(path,wrong);}
            File.WriteAllBytes(path,[1,2,3]);if(failure=="throw")throw new IOException("isolated");return failure=="corrupt";
        });
        await A5Visit(f,0);var row=Assert.Single(db.GetRecentPlateEvents(20));
        Assert.Null(row.CropFile);Assert.Equal("Unavailable",row.CropStatus);Assert.Equal("Observed",row.Decision);Assert.Equal("PassiveAnpr",row.ObservationSource);
        Assert.Empty(Directory.GetFiles(A5Directory(f)));Assert.Equal(1,writes);Assert.Empty(db.GetRecentAccessLogs(20));
        string html=await A5RenderVehicle(Assert.Single(await new GetRecentPlateEventsQueryHandler(db).Handle(new(),default)));
        Assert.Contains("Plate crop unavailable",html);Assert.DoesNotContain("/plate-snapshots/",html);
    }

    [Fact]
    public async Task ANPRA5_BlockedDirectoryAndDisabledCapturePreserveObservation()
    {
        using var f=new Fixture();using var db=A3Database(f);string dir=A5Directory(f);
        Directory.CreateDirectory(Path.GetDirectoryName(dir)!);File.WriteAllText(dir,"blocked");
        await A5Visit(f,0);Assert.Equal("Unavailable",Assert.Single(db.GetRecentPlateEvents(20)).CropStatus);
        Assert.Equal("blocked",File.ReadAllText(dir));
        f.Settings.SavePlateCrops=false;await A5Visit(f,1,2);
        Assert.Equal("Disabled",db.GetRecentPlateEvents(20).First().CropStatus);
    }

    [Fact]
    public async Task ANPRA5_ConcurrentWritesAndCollisionNeverOverwritePublishedContent()
    {
        using var f=new Fixture();
        var names=await Task.WhenAll(Enumerable.Range(0,12).Select(i=>Task.Run(()=>{using var img=A5Image(i%3);return (string)A5Crop(f,img)!;})));
        Assert.Equal(12,names.Distinct().Count());
        for(int i=0;i<12;i++)A5Color(Path.Combine(A5Directory(f),names[i]),i%3);
        byte[] original=File.ReadAllBytes(Path.Combine(A5Directory(f),names[0]));
        using var second=A5Image(1);Assert.False(A5Publish(f,second,names[0]));
        Assert.Equal(original,File.ReadAllBytes(Path.Combine(A5Directory(f),names[0])));Assert.Equal(12,Directory.GetFiles(A5Directory(f)).Length);
        Assert.False(A5Publish(f,second,"../plate_unsafe.jpg"));
    }

    [Theory]
    [InlineData(false)][InlineData(true)]
    public async Task ANPRA5_PersistenceRetryKeepsExactOriginalEvidence(bool lostAck)
    {
        using var f=new Fixture();using var db=A3Database(f);var fault=A4Attach(f,db);fault.AfterCommit=lostAck;fault.ReceiptFailures=2;int writes=0;
        A5Writer(f,(path,img)=>{writes++;return Cv2.ImWrite(path,img);});
        await A5Visit(f,0);var original=fault.Envelope!;Assert.NotNull(original.CropFile);
        A5Color(Path.Combine(A5Directory(f),original.CropFile!),0);byte[] bytes=File.ReadAllBytes(Path.Combine(A5Directory(f),original.CropFile!));
        A5Writer(f,(_,_)=>throw new InvalidOperationException("Retry must not recreate evidence"));
        await A4Retry(f,T0.AddMinutes(1));await A4Retry(f,T0.AddMinutes(2));
        Assert.Equal(1,writes);var row=Assert.Single(db.GetRecentPlateEvents(20));Assert.Equal(original.CropFile,row.CropFile);
        Assert.Equal(bytes,File.ReadAllBytes(Path.Combine(A5Directory(f),row.CropFile!)));Assert.Single(Directory.GetFiles(A5Directory(f)));
        Assert.Equal(original.PayloadHash,db.GetPlateObservationReceipt(original.ObservationId)!.PayloadHash);Assert.Empty(f.Worker.GetPendingPlateObservations());
        Assert.Empty(db.GetRecentAccessLogs(20));
    }

    [Fact]
    public async Task ANPRA5_StagingIsNotRetrievableAndObservationWaitsForPublication()
    {
        using var f=new Fixture();using var db=A3Database(f);using var release=new ManualResetEventSlim();
        var entered=new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        A5Writer(f,(path,image)=>{var ok=Cv2.ImWrite(path,image);entered.TrySetResult(path);if(!release.Wait(TimeSpan.FromSeconds(10)))throw new TimeoutException();return ok;});
        var task=Task.Run(()=>A5Visit(f,0));
        try{string staged=await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));Assert.Empty(db.GetRecentPlateEvents(20));
            Assert.Equal(404,(await A5Retrieve(A5Directory(f),Path.GetFileName(staged))).Status);
            Assert.Empty(Directory.GetFiles(A5Directory(f),"plate_*.jpg"));}
        finally{release.Set();await task.WaitAsync(TimeSpan.FromSeconds(5));}
        Assert.Single(db.GetRecentPlateEvents(20));Assert.Single(Directory.GetFiles(A5Directory(f)));
    }

    [Theory]
    [InlineData("../plate_x.jpg")][InlineData("plate_..jpg")][InlineData("plate_x.png")][InlineData(".plate-x.jpg")]
    [InlineData("C:plate_x.jpg")][InlineData("plate_%2fsecret.jpg")]
    public async Task ANPRA5_RetrievalRejectsUnsafeAndStagingNames(string name)
    {using var f=new Fixture();Directory.CreateDirectory(A5Directory(f));Assert.Equal(404,(await A5Retrieve(A5Directory(f),name)).Status);}

    [Fact]
    public async Task ANPRA5_LegacyFilenameStillServedButLegacyRowIsNeverGuessed()
    {
        using var f=new Fixture();using var db=A3Database(f);using var image=A5Image(1);
        Directory.CreateDirectory(A5Directory(f));string name="plate_camera_20260723_153507_123_ABC123_0.99.jpg";
        Assert.True(Cv2.ImWrite(Path.Combine(A5Directory(f),name),image));Assert.Equal(200,(await A5Retrieve(A5Directory(f),name)).Status);
        db.SavePlateEvent(new PlateEvent{PlateText="ABC123",CameraId="A5"});
        var dto=Assert.Single(await new GetRecentPlateEventsQueryHandler(db).Handle(new(),default));Assert.Null(dto.CropFile);Assert.Equal("Unrecorded",dto.CropStatus);
        Assert.Contains("Plate crop association not recorded",await A5RenderVehicle(dto));
    }

    [Theory]
    [InlineData(false)][InlineData(true)]
    public void ANPRA5_ReceiptProtectsCropAndLegacyEnvelopeHashIsUnchanged(bool sqlite)
    {
        using var f=new Fixture();using var sql=sqlite?A3Database(f):null;IFaceDatabase db=sql??(IFaceDatabase)new MockFaceDatabase();
        var old=new PlateObservation(Guid.NewGuid(),T0,"ABC123","A5",.99,"Normal","Entry",null);
        string json=JsonSerializer.Serialize(new {old.ObservationId,old.ObservedUtc,old.PlateText,old.CameraId,old.Score,old.Category,old.Direction,old.ClipFile,old.AlertMessage,old.Notification});
        Assert.Equal(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json))),old.PayloadHash);
        db.SavePlateObservation(old);Assert.Equal("Unrecorded",db.GetPlateEventById(db.GetPlateObservationReceipt(old.ObservationId)!.PlateEventId)!.CropStatus);
        var current=old with{ObservationId=Guid.NewGuid(),CropFile="plate_exact.jpg",CropStatus="Available"};
        int id=db.SavePlateObservation(current);Assert.Equal(id,db.SavePlateObservation(current));Assert.Equal(current.CropFile,db.GetPlateEventById(id)!.CropFile);
        Assert.ThrowsAny<Exception>(()=>db.SavePlateObservation(current with{CropFile="plate_other.jpg"}));
        Assert.Throws<ArgumentException>(()=>(current with{CropFile=null}).Validate());
    }

    [Theory]
    [InlineData(false)][InlineData(true)]
    public async Task ANPRA5_OutputPathBoundsDoNotInventEvidence(bool unsupportedComponent)
    {
        using var f=new Fixture();using var db=A3Database(f);
        string directory=Path.Combine(f.Root,new string('p',unsupportedComponent?300:60),"plates");
        typeof(CameraWorker).GetField("_plateCropDir",P9Private)!.SetValue(f.Worker,directory);
        await A5Visit(f,0);var row=Assert.Single(db.GetRecentPlateEvents(20));
        if(unsupportedComponent){Assert.Null(row.CropFile);Assert.Equal("Unavailable",row.CropStatus);}
        else{Assert.Equal("Available",row.CropStatus);Assert.True(Path.Combine(directory,row.CropFile!).Length<260);A5Color(Path.Combine(directory,row.CropFile!),0);}
    }

    [Fact]
    public async Task ANPRA5_MissingAfterCommitIs404AndDoesNotSelectAnotherCrop()
    {
        using var f=new Fixture();using var db=A3Database(f);await A5Visit(f,0);await A5Visit(f,1,2);
        var rows=db.GetRecentPlateEvents(20).OrderBy(x=>x.Id).ToArray();
        File.Delete(Path.Combine(A5Directory(f),rows[0].CropFile!));
        Assert.Equal(404,(await A5Retrieve(A5Directory(f),rows[0].CropFile!)).Status);
        Assert.Equal(200,(await A5Retrieve(A5Directory(f),rows[1].CropFile!)).Status);
        Assert.Equal(rows[0].CropFile,db.GetPlateEventById(rows[0].Id)!.CropFile);
    }

    [Fact]
    public void ANPRA5_MigrationDoesNotGuessLegacyEvidenceOrRewriteAudit()
    {
        using var f=new Fixture();string path=Path.Combine(f.Root,"legacy.db");
        using(var c=new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={path}"))
        {
            c.Open();using var cmd=c.CreateCommand();cmd.CommandText="CREATE TABLE PlateEvents(Id INTEGER PRIMARY KEY, TimestampUtc TEXT, PlateText TEXT, CameraId TEXT, Score REAL, Category TEXT, Decision TEXT, Direction TEXT, ClipFile TEXT, ObservationSource TEXT); INSERT INTO PlateEvents VALUES(1,'2026-01-01T00:00:00Z','ABC123','legacy',0.9,'Normal','Grant','Entry','clip.mp4','');";cmd.ExecuteNonQuery();
        }
        using var db=RecoveryDatabase(path);var row=db.GetPlateEventById(1)!;
        Assert.Equal("Grant",row.Decision);Assert.Equal("clip.mp4",row.ClipFile);Assert.Equal("",row.ObservationSource);
        Assert.Null(row.CropFile);Assert.Equal("Unrecorded",row.CropStatus);
    }

    private static async Task<string> A5RenderVehicle(PlateEventDto dto)
    {
        var page=new Vehicles();page.GetType().GetField("_events",P9Private)!.SetValue(page,new List<PlateEventDto>{dto});
        page.GetType().GetField("_ctx",P9Private)!.SetValue(page,new CurrentUserContext("isolated","Admin",UserScope.Unscoped));
        using var services=new ServiceCollection().AddLogging().BuildServiceProvider();
        await using var renderer=new HtmlRenderer(services,services.GetRequiredService<ILoggerFactory>());
        return WebUtility.HtmlDecode(await renderer.Dispatcher.InvokeAsync(async()=>
            (await renderer.RenderComponentAsync<P9MarkupProbe>(ParameterView.FromDictionary(new Dictionary<string,object?>{[nameof(P9MarkupProbe.Page)]=page}))).ToHtmlString()));
    }
    private static async Task<(int Status, byte[] Bytes)> A5Retrieve(string directory, string name, bool authenticated = true)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = directory, EnvironmentName = "SnapshotTests" });
        builder.Configuration.Sources.Clear(); builder.Logging.ClearProviders();
        builder.Services.Configure<DashboardSettings>(o => o.DatabasePath = Path.Combine(Path.GetDirectoryName(directory)!, "unused.db"));
        // SEC-1 3b: the endpoint reads the caller's scope from the database. An
        // Admin account is unscoped, so these tests keep their focus on the file
        // policy; Sec1ScopeTests covers scoped accounts.
        var accounts = new MockFaceDatabase();
        accounts.SaveUser(new User
        {
            Username = "snapshot-test", Role = CampusGuard.Core.Application.Common.AccessControl.Admin,
            IsActive = true, PasswordHash = "h"
        });
        builder.Services.AddSingleton<IFaceDatabase>(accounts);
        builder.Services.AddSingleton<EvidenceAccess>();
        builder.Services.AddAuthorization();
        builder.Services.AddAuthentication("snapshot-tests")
            .AddScheme<AuthenticationSchemeOptions, SnapshotAuthentication>("snapshot-tests", _ => { });
        await using var app = builder.Build();
        app.MapPlateSnapshots();
        var endpoint = Assert.Single(((IEndpointRouteBuilder)app).DataSources.SelectMany(s => s.Endpoints).OfType<RouteEndpoint>());
        Assert.Equal("/plate-snapshots/{name}", endpoint.RoutePattern.RawText);
        Assert.NotNull(endpoint.Metadata.GetMetadata<IAuthorizeData>());
        var context = new DefaultHttpContext { RequestServices = app.Services };
        context.SetEndpoint(endpoint); context.Request.RouteValues["name"] = name; context.Request.Method = "GET";
        if (authenticated) context.User = AccountSession.CreatePrincipal(accounts.GetUserByUsername("snapshot-test")!);
        using var response = new MemoryStream(); context.Response.Body = response;
        var pipeline = new ApplicationBuilder(app.Services);
        pipeline.UseAuthorization(); pipeline.Run(endpoint.RequestDelegate!);
        await pipeline.Build()(context);
        return (context.Response.StatusCode, response.ToArray());
    }

}
