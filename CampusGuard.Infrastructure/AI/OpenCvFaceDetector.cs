using CampusGuard.Core.Domain.AI;
using CampusGuard.Core.Domain.Common;
using OpenCvSharp;

namespace CampusGuard.Infrastructure.AI;

public class OpenCvFaceDetector : IFaceDetector, IDisposable
{
    private const int LandmarkStartColumn = 4;
    private const int LandmarkCount = 5;
    private const int ScoreColumn = 14;

    private const float ScoreThreshold = 0.8f;
    private const float NmsThreshold = 0.3f;
    private const int TopK = 5000;

    private readonly string _modelPath;
    private FaceDetectorYN? _detector;
    private Size _inputSize;
    private bool _modelFailed;
    private readonly object _sync = new();

    public bool IsAvailable => !_modelFailed && File.Exists(_modelPath);

    public void CheckAvailability()
    {
        lock (_sync)
        {
            if (!IsAvailable) throw new FaceModelUnavailableException();
            if (_detector != null) return;
            try { EnsureDetector(new Size(320, 320)); }
            catch { _modelFailed = true; throw new FaceModelUnavailableException(); }
        }
    }

    public OpenCvFaceDetector() : this(Path.Combine(AppContext.BaseDirectory, "AI", "yunet.onnx")) { }

    public OpenCvFaceDetector(string modelPath) => _modelPath = modelPath;

    public CoreFaceDetection[] Detect(byte[] frameBytes)
    {
        if (!IsAvailable)
            throw new FaceModelUnavailableException();
        if (frameBytes == null || frameBytes.Length == 0)
            throw new InvalidFaceInputException();

        lock (_sync)
        {
            using var frame = Cv2.ImDecode(frameBytes, ImreadModes.Color);
            if (frame == null || frame.Empty())
                throw new InvalidFaceInputException();

            CheckAvailability();
            try { EnsureDetector(new Size(frame.Width, frame.Height)); }
            catch { _modelFailed = true; throw new FaceModelUnavailableException(); }

            using var facesMat = new Mat();
            int count = _detector!.Detect(frame, facesMat);

            if (count <= 0 || facesMat.Empty())
                return Array.Empty<CoreFaceDetection>();

            int rows = facesMat.Rows;
            var results = new List<CoreFaceDetection>(rows);

            for (int i = 0; i < rows; i++)
            {
                var rawBox = new Rect(
                    (int)facesMat.At<float>(i, 0),
                    (int)facesMat.At<float>(i, 1),
                    (int)facesMat.At<float>(i, 2),
                    (int)facesMat.At<float>(i, 3));

                var box = ClampToFrame(rawBox, _inputSize);

                if (box.Width <= 0 || box.Height <= 0)
                    continue;

                var landmarks = new FacePoint[LandmarkCount];
                for (int p = 0; p < LandmarkCount; p++)
                {
                    landmarks[p] = new FacePoint(
                        facesMat.At<float>(i, LandmarkStartColumn + p * 2),
                        facesMat.At<float>(i, LandmarkStartColumn + p * 2 + 1));
                }

                results.Add(new CoreFaceDetection
                {
                    Box = new FaceRect(box.X, box.Y, box.Width, box.Height),
                    Score = facesMat.At<float>(i, ScoreColumn),
                    Landmarks = landmarks
                });
            }

            return results.ToArray();
        }
    }

    private void EnsureDetector(Size frameSize)
    {
        if (_detector != null &&
            frameSize.Width == _inputSize.Width &&
            frameSize.Height == _inputSize.Height)
        {
            return;
        }

        _detector?.Dispose();

        _detector = FaceDetectorYN.Create(
            model: _modelPath,
            config: "",
            inputSize: frameSize,
            scoreThreshold: ScoreThreshold,
            nmsThreshold: NmsThreshold,
            topK: TopK);

        _inputSize = frameSize;
    }

    private static Rect ClampToFrame(Rect box, Size frame)
    {
        int x = Math.Clamp(box.X, 0, frame.Width - 1);
        int y = Math.Clamp(box.Y, 0, frame.Height - 1);
        int right = Math.Clamp(box.X + box.Width, 0, frame.Width);
        int bottom = Math.Clamp(box.Y + box.Height, 0, frame.Height);

        return new Rect(x, y, Math.Max(right - x, 0), Math.Max(bottom - y, 0));
    }

    public void Dispose()
    {
        _detector?.Dispose();
        GC.SuppressFinalize(this);
    }
}
