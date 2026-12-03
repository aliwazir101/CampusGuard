using CampusGuard.Core.Domain.AI;
using OpenCvSharp;
using OpenCvSharp.Dnn;

namespace CampusGuard.Infrastructure.AI;

public class OpenCvFaceEmbedder : IFaceEmbedder, IDisposable
{
    private const int AlignedSize = 112;
    private const int EmbeddingLength = 128; // SFace dimension

    private readonly Net? _net;
    private readonly object _sync = new();

    public bool IsAvailable => _net != null;
    public int EmbeddingDimensions => EmbeddingLength;

    public OpenCvFaceEmbedder() : this(Path.Combine(
        AppContext.BaseDirectory, "AI", "face_recognition_sface_2021dec.onnx")) { }

    // Explicit path also allows isolated missing/corrupt-asset tests.
    public OpenCvFaceEmbedder(string modelPath)
    {
        try
        {
            if (File.Exists(modelPath))
            {
                _net = Net.ReadNetFromONNX(modelPath);
                if (_net?.Empty() == true)
                {
                    _net.Dispose();
                    _net = null;
                }
            }
        }
        catch
        {
            // Fail closed without logging model paths or native exception payloads.
            // The worker reports model unavailability through device health.
            _net = null;
        }
    }

    public float[]? GetEmbedding(byte[] alignedFaceBytes)
    {
        if (_net == null || alignedFaceBytes == null || alignedFaceBytes.Length == 0)
            return null;

        using var aligned = Cv2.ImDecode(alignedFaceBytes, ImreadModes.Color);
        if (aligned == null || aligned.Empty())
            return null;

        // Preprocessing: scale 1.0, 112x112, swapRB = true (BGR -> RGB), no crop
        using var blob = CvDnn.BlobFromImage(
            aligned,
            1.0,
            new Size(AlignedSize, AlignedSize),
            new Scalar(0, 0, 0),
            swapRB: true,
            crop: false);

        var embedding = new float[EmbeddingLength];

        lock (_sync)
        {
            _net.SetInput(blob);
            using var output = _net.Forward();

            for (int i = 0; i < EmbeddingLength; i++)
                embedding[i] = output.Get<float>(0, i);
        }

        Normalize(embedding);
        return embedding;
    }

    private static void Normalize(float[] v)
    {
        double sum = 0;
        for (int i = 0; i < v.Length; i++)
            sum += (double)v[i] * v[i];

        double norm = Math.Sqrt(sum);
        if (norm <= 0)
            return;

        for (int i = 0; i < v.Length; i++)
            v[i] = (float)(v[i] / norm);
    }

    public void Dispose()
    {
        _net?.Dispose();
        GC.SuppressFinalize(this);
    }
}
