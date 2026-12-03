using OpenCvSharp;

namespace CampusGuard.Infrastructure.AI.Anpr;

// Inference boundary; production registration still uses the existing native engine.
public interface IAnprEngine : IDisposable
{
    AnprFrameAnalysis AnalyzeDetailed(Mat frame, PlateDetectionRoi? detectionRoi = null);
    PlateShadowRead ReadShadow(Mat frame, PlateResult plate);
    bool IsShadowAvailable { get; }
    string ShadowModelName { get; }
}
