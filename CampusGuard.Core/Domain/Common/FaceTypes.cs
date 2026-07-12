namespace CampusGuard.Core.Domain.Common;

public record FaceRect(int X, int Y, int Width, int Height);

public record FacePoint(float X, float Y);

public class CoreFaceDetection
{
    public FaceRect Box { get; init; } = new(0, 0, 0, 0);
    public float Score { get; init; }
    public FacePoint[] Landmarks { get; init; } = Array.Empty<FacePoint>();
}
