using CampusGuard.Core.Domain.Common;

namespace CampusGuard.Core.Domain.AI;

public record FaceMatch(string PersonName, double Similarity, bool IsMatch, string Category);

public interface IFaceDetector
{
    CoreFaceDetection[] Detect(byte[] frameBytes);
}

public interface IFaceAligner
{
    byte[] AlignAndCrop(byte[] frameBytes, CoreFaceDetection face);
}

public interface IFaceEmbedder
{
    float[]? GetEmbedding(byte[] alignedFaceBytes);
}

public interface IFaceGallery
{
    void Load();
    FaceMatch Match(float[] embedding);
}

public static class PersonCategory
{
    public const string Normal = "Normal";
    public const string Vip = "VIP";
    public const string Blacklist = "Blacklist";
}
