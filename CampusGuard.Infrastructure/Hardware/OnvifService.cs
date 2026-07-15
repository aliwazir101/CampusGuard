using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using CampusGuard.Core.Domain.Hardware;

namespace CampusGuard.Infrastructure.Hardware;

public class OnvifService : IOnvifService
{
    public async Task<List<OnvifDevice>> DiscoverDevicesAsync(int timeoutMs)
    {
        var discoveredList = new List<OnvifDevice>();
        var uniqueAddresses = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        using var udp = new UdpClient();
        udp.EnableBroadcast = true;
        udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        udp.Client.ReceiveTimeout = timeoutMs;

        string messageId = Guid.NewGuid().ToString("D");
        string probeXml = $@"<?xml version=""1.0"" encoding=""utf-8""?>
<Envelope xmlns=""http://www.w3.org/2003/05/soap-envelope"" xmlns:dn=""http://www.onvif.org/ver10/network/wsdl"">
  <Header>
    <MessageID>urn:uuid:{messageId}</MessageID>
    <To>urn:schemas-xmlsoap-org:ws:2005:04:discovery</To>
    <Action>http://schemas.xmlsoap-org.ws/2005/04/discovery/Probe</Action>
  </Header>
  <Body>
    <Probe>
      <Types>dn:NetworkVideoTransmitter</Types>
    </Probe>
  </Body>
</Envelope>";

        byte[] requestBytes = Encoding.UTF8.GetBytes(probeXml);
        var multicastEndpoint = new IPEndPoint(IPAddress.Parse("239.255.255.250"), 3702);

        try
        {
            await udp.SendAsync(requestBytes, requestBytes.Length, multicastEndpoint);
        }
        catch
        {
            // Ignore broadcast failure on systems with restricted network interfaces
            return discoveredList;
        }

        var start = DateTime.UtcNow;
        while ((DateTime.UtcNow - start).TotalMilliseconds < timeoutMs)
        {
            try
            {
                if (udp.Available > 0)
                {
                    var result = await udp.ReceiveAsync();
                    string responseXml = Encoding.UTF8.GetString(result.Buffer);

                    string serviceUrl = ExtractXAddr(responseXml);
                    if (!string.IsNullOrEmpty(serviceUrl) && uniqueAddresses.Add(serviceUrl))
                    {
                        // Attempt to resolve host IP for display
                        string name = "ONVIF Camera";
                        try
                        {
                            var uri = new Uri(serviceUrl);
                            name = $"ONVIF Device ({uri.Host})";
                        }
                        catch {}

                        discoveredList.Add(new OnvifDevice(name, serviceUrl));
                    }
                }
                else
                {
                    await Task.Delay(50);
                }
            }
            catch
            {
                break; // Socket timeout or error closed the loop
            }
        }

        return discoveredList;
    }

    public async Task<OnvifDevice> GetDeviceDetailsAsync(string serviceUrl, string username, string password)
    {
        string soapBody = @"<tds:GetDeviceInformation xmlns:tds=""http://www.onvif.org/ver10/device/wsdl"" />";
        string responseXml = await SendSoapRequestAsync(serviceUrl, soapBody, username, password);

        string manufacturer = GetXmlNodeValue(responseXml, "Manufacturer");
        string model = GetXmlNodeValue(responseXml, "Model");
        string serial = GetXmlNodeValue(responseXml, "SerialNumber");
        string firmware = GetXmlNodeValue(responseXml, "FirmwareVersion");

        string name = string.IsNullOrWhiteSpace(model) ? "ONVIF Camera" : $"{manufacturer} {model}";
        return new OnvifDevice(name, serviceUrl, "", manufacturer, model, serial, firmware);
    }

    public async Task<List<OnvifProfile>> GetProfilesAsync(string serviceUrl, string username, string password)
    {
        // 1. Get Media service capabilities URL
        string capBody = @"<tds:GetCapabilities xmlns:tds=""http://www.onvif.org/ver10/device/wsdl""><tds:Category>Media</tds:Category></tds:GetCapabilities>";
        string capResponse = await SendSoapRequestAsync(serviceUrl, capBody, username, password);
        string mediaUrl = ExtractMediaUrl(capResponse);

        if (string.IsNullOrEmpty(mediaUrl))
        {
            mediaUrl = serviceUrl; // Fallback to main service URL
        }

        // 2. Query profiles
        string profBody = @"<trt:GetProfiles xmlns:trt=""http://www.onvif.org/ver10/media/wsdl"" />";
        string profResponse = await SendSoapRequestAsync(mediaUrl, profBody, username, password);

        return ParseProfiles(profResponse);
    }

    public async Task<string> GetStreamUriAsync(string serviceUrl, string profileToken, string username, string password)
    {
        // 1. Get Media capabilities URL
        string capBody = @"<tds:GetCapabilities xmlns:tds=""http://www.onvif.org/ver10/device/wsdl""><tds:Category>Media</tds:Category></tds:GetCapabilities>";
        string capResponse = await SendSoapRequestAsync(serviceUrl, capBody, username, password);
        string mediaUrl = ExtractMediaUrl(capResponse);

        if (string.IsNullOrEmpty(mediaUrl))
        {
            mediaUrl = serviceUrl;
        }

        // 2. Query Stream URI
        string uriBody = $@"<trt:GetStreamUri xmlns:trt=""http://www.onvif.org/ver10/media/wsdl"">
  <trt:StreamSetup>
    <tt:Stream xmlns:tt=""http://www.onvif.org/ver10/schema"">RTP-Unicast</tt:Stream>
    <tt:Transport xmlns:tt=""http://www.onvif.org/ver10/schema"">
      <tt:Protocol>RTSP</tt:Protocol>
    </tt:Transport>
  </trt:StreamSetup>
  <trt:ProfileToken>{profileToken}</trt:ProfileToken>
</trt:GetStreamUri>";

        string uriResponse = await SendSoapRequestAsync(mediaUrl, uriBody, username, password);
        string rtspUri = GetXmlNodeValue(uriResponse, "Uri");

        if (string.IsNullOrEmpty(rtspUri))
        {
            throw new InvalidOperationException("Camera media service did not return an RTSP stream URI.");
        }

        // If credentials are supplied, embed them into the RTSP URL for OpenCV convenience
        if (!string.IsNullOrEmpty(username) && !string.IsNullOrEmpty(password))
        {
            try
            {
                var builder = new UriBuilder(rtspUri)
                {
                    UserName = username,
                    Password = password
                };
                rtspUri = builder.ToString();
            }
            catch {}
        }

        return rtspUri;
    }

    private static async Task<string> SendSoapRequestAsync(string url, string bodyXml, string username, string password)
    {
        using var client = new HttpClient();
        client.Timeout = TimeSpan.FromSeconds(8);

        string authHeader = "";
        if (!string.IsNullOrEmpty(username))
        {
            byte[] nonceBytes = new byte[16];
            using (var rng = RandomNumberGenerator.Create())
            {
                rng.GetBytes(nonceBytes);
            }
            string nonceBase64 = Convert.ToBase64String(nonceBytes);
            string createdStr = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ");
            byte[] createdBytes = Encoding.UTF8.GetBytes(createdStr);
            byte[] passwordBytes = Encoding.UTF8.GetBytes(password ?? "");

            byte[] combined = new byte[nonceBytes.Length + createdBytes.Length + passwordBytes.Length];
            Buffer.BlockCopy(nonceBytes, 0, combined, 0, nonceBytes.Length);
            Buffer.BlockCopy(createdBytes, 0, combined, nonceBytes.Length, createdBytes.Length);
            Buffer.BlockCopy(passwordBytes, 0, combined, nonceBytes.Length + createdBytes.Length, passwordBytes.Length);

            byte[] hashBytes = SHA1.HashData(combined);
            string digest = Convert.ToBase64String(hashBytes);

            authHeader = $@"
<soap:Header>
  <Security s:mustUnderstand=""1"" xmlns=""http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd"" xmlns:s=""http://www.w3.org/2003/05/soap-envelope"">
    <UsernameToken>
      <Username>{username}</Username>
      <Password Type=""http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd#PasswordDigest"">{digest}</Password>
      <Nonce EncodingType=""http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-soap-message-security-1.0.3#Base64Binary"">{nonceBase64}</Nonce>
      <Created xmlns=""http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd"">{createdStr}</Created>
    </UsernameToken>
  </Security>
</soap:Header>";
        }

        string envelope = $@"<?xml version=""1.0"" encoding=""utf-8""?>
<soap:Envelope xmlns:soap=""http://www.w3.org/2003/05/soap-envelope"" xmlns:tt=""http://www.onvif.org/ver10/schema"">
  {authHeader}
  <soap:Body>
    {bodyXml}
  </soap:Body>
</soap:Envelope>";

        var content = new StringContent(envelope, Encoding.UTF8, "application/soap+xml");
        var response = await client.PostAsync(url, content);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync();
    }

    private static string ExtractXAddr(string xml)
    {
        int start = xml.IndexOf("XAddrs", StringComparison.OrdinalIgnoreCase);
        if (start < 0) return "";

        int tagEnd = xml.IndexOf('>', start);
        if (tagEnd < 0) return "";

        int closeTag = xml.IndexOf("</", tagEnd, StringComparison.OrdinalIgnoreCase);
        if (closeTag < 0) return "";

        string addrs = xml[(tagEnd + 1)..closeTag].Trim();
        return addrs.Split(' ').FirstOrDefault() ?? "";
    }

    private static string ExtractMediaUrl(string xml)
    {
        int mediaIndex = xml.IndexOf("Media", StringComparison.OrdinalIgnoreCase);
        if (mediaIndex < 0) return "";

        int xaddrIndex = xml.IndexOf("XAddr", mediaIndex, StringComparison.OrdinalIgnoreCase);
        if (xaddrIndex < 0) return "";

        int tagEnd = xml.IndexOf('>', xaddrIndex);
        if (tagEnd < 0) return "";

        int closeTag = xml.IndexOf("</", tagEnd);
        if (closeTag < 0) return "";

        return xml[(tagEnd + 1)..closeTag].Trim();
    }

    private static string GetXmlNodeValue(string xml, string localName)
    {
        int pos = 0;
        while (pos < xml.Length)
        {
            int index = xml.IndexOf("<", pos, StringComparison.OrdinalIgnoreCase);
            if (index < 0) return "";

            int tagEnd = xml.IndexOf('>', index);
            if (tagEnd < 0) return "";

            string fullTag = xml[(index + 1)..tagEnd];
            string tagName = fullTag.Split(' ').FirstOrDefault() ?? "";
            if (tagName.Contains(':'))
            {
                tagName = tagName.Split(':').Last();
            }

            if (string.Equals(tagName, localName, StringComparison.OrdinalIgnoreCase))
            {
                int closeTag = xml.IndexOf("</", tagEnd, StringComparison.OrdinalIgnoreCase);
                if (closeTag < 0) return "";

                string content = xml[(tagEnd + 1)..closeTag].Trim();
                content = content.Replace("&amp;", "&").Replace("&quot;", "\"").Replace("&lt;", "<").Replace("&gt;", ">");
                return content;
            }

            pos = index + 1;
        }
        return "";
    }

    private static List<OnvifProfile> ParseProfiles(string xml)
    {
        var list = new List<OnvifProfile>();
        int pos = 0;

        while (true)
        {
            int start = xml.IndexOf("Profiles", pos, StringComparison.OrdinalIgnoreCase);
            if (start < 0) break;

            int close = xml.IndexOf("</", start, StringComparison.OrdinalIgnoreCase);
            if (close < 0) break;

            string profileSegment = xml[start..close];

            string token = "";
            int tokenAttr = profileSegment.IndexOf("token=", StringComparison.OrdinalIgnoreCase);
            if (tokenAttr >= 0)
            {
                int valStart = profileSegment.IndexOf('"', tokenAttr);
                if (valStart >= 0)
                {
                    int valEnd = profileSegment.IndexOf('"', valStart + 1);
                    if (valEnd >= 0)
                    {
                        token = profileSegment[(valStart + 1)..valEnd];
                    }
                }
            }

            string name = GetXmlNodeValue(profileSegment, "Name");
            if (string.IsNullOrEmpty(name))
            {
                name = token;
            }

            if (!string.IsNullOrEmpty(token))
            {
                list.Add(new OnvifProfile(name, token));
            }

            pos = close + 2;
        }

        return list;
    }
}
