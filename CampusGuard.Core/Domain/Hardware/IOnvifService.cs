using System.Collections.Generic;
using System.Threading.Tasks;

namespace CampusGuard.Core.Domain.Hardware;

public record OnvifDevice(
    string Name, 
    string ServiceUrl, 
    string RtspUrl = "",
    string Manufacturer = "",
    string Model = "",
    string SerialNumber = "",
    string FirmwareVersion = ""
);

public record OnvifProfile(
    string Name, 
    string Token
);

public interface IOnvifService
{
    Task<List<OnvifDevice>> DiscoverDevicesAsync(int timeoutMs);
    Task<OnvifDevice> GetDeviceDetailsAsync(string serviceUrl, string username, string password);
    Task<List<OnvifProfile>> GetProfilesAsync(string serviceUrl, string username, string password);
    Task<string> GetStreamUriAsync(string serviceUrl, string profileToken, string username, string password);
}
