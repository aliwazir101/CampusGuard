using CampusGuard.Core.Domain.Hardware;

namespace CampusGuard.Infrastructure.Hardware;

// 1. Mock Camera Stream Adapter
public class MockCameraAdapter : ICameraAdapter
{
    public string DeviceId { get; }
    public string DeviceName { get; }
    public bool IsConnected { get; private set; }
    public bool IsSimulated => true;
    
    private readonly Random _rand = new();

    public MockCameraAdapter(string id, string name)
    {
        DeviceId = id;
        DeviceName = name;
    }

    public Task<DeviceStatus> GetStatusAsync()
    {
        return Task.FromResult(IsConnected ? DeviceStatus.Online : DeviceStatus.Offline);
    }

    public Task ConnectAsync(string rtspSource)
    {
        IsConnected = true;
        return Task.CompletedTask;
    }

    public Task<byte[]?> CaptureFrameAsync()
    {
        if (!IsConnected) return Task.FromResult<byte[]?>(null);

        // Return a mock tiny dummy JPG representation as bytes
        byte[] mockJpg = new byte[100];
        _rand.NextBytes(mockJpg);
        return Task.FromResult<byte[]?>(mockJpg);
    }

    public Task DisconnectAsync()
    {
        IsConnected = false;
        return Task.CompletedTask;
    }
}

// 2. Mock RFID Reader Adapter
public class MockRfidReaderAdapter : IRfidReaderAdapter
{
    public string DeviceId { get; }
    public string DeviceName { get; }
    public bool IsConnected => true;
    public bool IsSimulated => true;

    public event EventHandler<RfidCardDetectedEventArgs>? OnCardDetected;

    public MockRfidReaderAdapter(string id, string name)
    {
        DeviceId = id;
        DeviceName = name;
    }

    public Task<DeviceStatus> GetStatusAsync()
    {
        return Task.FromResult(DeviceStatus.Online);
    }

    // Trigger mock event
    public void SimulateCardSwipe(string cardId)
    {
        OnCardDetected?.Invoke(this, new RfidCardDetectedEventArgs(cardId, DeviceId));
    }
}

// 3. Mock Door Controller Adapter
public class MockDoorControllerAdapter : IDoorControllerAdapter
{
    public string DeviceId { get; }
    public string DeviceName { get; }
    public bool IsConnected => true;
    public bool IsSimulated => true;
    public bool IsOpen { get; private set; }

    public MockDoorControllerAdapter(string id, string name)
    {
        DeviceId = id;
        DeviceName = name;
    }

    public Task<DeviceStatus> GetStatusAsync()
    {
        return Task.FromResult(DeviceStatus.Online);
    }

    public Task<bool> OpenDoorAsync()
    {
        IsOpen = true;
        Console.WriteLine($"[HARDWARE MOCK] Door Controller {DeviceId} (Open Command Executed) -> RELAY UNLOCKED");
        return Task.FromResult(true);
    }

    public Task<bool> CloseDoorAsync()
    {
        IsOpen = false;
        Console.WriteLine($"[HARDWARE MOCK] Door Controller {DeviceId} (Close Command Executed) -> RELAY LOCKED");
        return Task.FromResult(true);
    }
}

// 4. Mock Hardware Registry
public class MockHardwareRegistry : IHardwareRegistry
{
    private readonly Dictionary<string, IHardwareAdapter> _adapters = new();

    public void RegisterAdapter(IHardwareAdapter adapter)
    {
        _adapters[adapter.DeviceId] = adapter;
    }

    public IHardwareAdapter? GetAdapter(string deviceId)
    {
        return _adapters.TryGetValue(deviceId, out var adapter) ? adapter : null;
    }

    public IEnumerable<T> GetAdapters<T>() where T : IHardwareAdapter
    {
        return _adapters.Values.OfType<T>();
    }
}
