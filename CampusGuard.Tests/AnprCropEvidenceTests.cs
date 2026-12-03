using System.Reflection;
using CampusGuard.VisionWorker.HostedServices;
using CampusGuard.Infrastructure.AI.Anpr;
using OpenCvSharp;

namespace CampusGuard.Tests;

public sealed partial class RecognitionFailureTests
{
    private static string A5Directory(Fixture f) => (string)typeof(CameraWorker).GetField("_plateCropDir", P9Private)!.GetValue(f.Worker)!;
    private static object? A5Crop(Fixture f, Mat image, string camera = "same-camera") =>
        typeof(CameraWorker).GetMethod("SavePlateCrop", P9Private)!.Invoke(f.Worker,
            [image, new PlateResult(new Rect(80,150,140,40), .99f, "ABC123", [], .99), camera, T0, "ABC123"]);
    private static Mat A5Image(int color) => new(360,640,MatType.CV_8UC3,
        color == 0 ? new Scalar(0,0,240) : color == 1 ? new Scalar(240,0,0) : new Scalar(0,240,0));
    private static void A5Color(string path, int color)
    {
        using var image = Cv2.ImRead(path); Assert.False(image.Empty());
        var mean = Cv2.Mean(image); Assert.True(color == 0 ? mean.Val2 > 220 && mean.Val0 < 20 : color == 1 ? mean.Val0 > 220 && mean.Val2 < 20 : mean.Val1 > 220 && mean.Val0 < 20);
    }

    [Fact]
    public void ANPRA5_RepeatedTimestampPreservesBothActualCrops()
    {
        using var f = new Fixture(); using var red = A5Image(0); using var blue = A5Image(1);
        A5Crop(f,red); string first = Assert.Single(Directory.GetFiles(A5Directory(f),"plate_*.jpg"));
        A5Color(first,0); A5Crop(f,blue);
        Assert.Equal(2,Directory.GetFiles(A5Directory(f),"plate_*.jpg").Length);
        A5Color(first,0); A5Color(Directory.GetFiles(A5Directory(f),"plate_*.jpg").Single(p=>p!=first),1);
    }

    [Fact]
    public void ANPRA5_NoSuccessLogForUnwrittenCrop()
    {
        using var f = new Fixture(); using var image = A5Image(0);
        A5Crop(f,image,new string('X',300));
        int files = Directory.Exists(A5Directory(f)) ? Directory.GetFiles(A5Directory(f),"plate_*.jpg").Length : 0;
        int successes = f.Logger.Entries.Count(x=>x.Contains("Plate crop saved:"));
        Assert.Equal(files,successes);
    }

    [Fact]
    public async Task ANPRA5_ProductionObservationHasExactCropReference()
    {
        using var f = new Fixture(); using var db = A3Database(f);
        await A3Warm(f,5);
        var row = Assert.Single(db.GetRecentPlateEvents(20));
        string? name = row.GetType().GetProperty("CropFile")?.GetValue(row) as string;
        Assert.False(string.IsNullOrEmpty(name), "Persisted observation must reference its exact crop.");
        Assert.True(File.Exists(Path.Combine(A5Directory(f),name!)));
    }
}
