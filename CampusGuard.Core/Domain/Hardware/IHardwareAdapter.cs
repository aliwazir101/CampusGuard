namespace CampusGuard.Core.Domain.Hardware;

public enum DeviceStatus
{
    Online,
    Offline,
    Error
}

public class RfidCardDetectedEventArgs : EventArgs
{
    public string CardId { get; }
    public string ReaderId { get; }
    public DateTime Timestamp { get; }

    public RfidCardDetectedEventArgs(string cardId, string readerId)
    {
        CardId = cardId;
        ReaderId = readerId;
        Timestamp = DateTime.UtcNow;
    }
}

public interface IHardwareAdapter
{
    string DeviceId { get; }
    string DeviceName { get; }
    bool IsConnected { get; }
    bool IsSimulated { get; }
    Task<DeviceStatus> GetStatusAsync();
}

public interface ICameraAdapter : IHardwareAdapter
{
    Task ConnectAsync(string rtspSource);
    Task<byte[]?> CaptureFrameAsync();
    Task DisconnectAsync();
}

public interface IRfidReaderAdapter : IHardwareAdapter
{
    event EventHandler<RfidCardDetectedEventArgs> OnCardDetected;
}

public interface IDoorControllerAdapter : IHardwareAdapter
{
    Task<bool> OpenDoorAsync();
    Task<bool> CloseDoorAsync();
}

public interface IHardwareRegistry
{
    void RegisterAdapter(IHardwareAdapter adapter);
    IHardwareAdapter? GetAdapter(string deviceId);
    IEnumerable<T> GetAdapters<T>() where T : IHardwareAdapter;
}
