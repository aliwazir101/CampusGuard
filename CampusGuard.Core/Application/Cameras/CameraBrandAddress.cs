using System.Globalization;
using System.Text.RegularExpressions;

namespace CampusGuard.Core.Application.Cameras;

/// <summary>The address a brand's cameras use. Dahua and CP Plus share one.</summary>
public enum CameraAddressFamily
{
    Dahua,
    Hikvision
}

/// <summary>The camera's main stream (full picture, best for faces) or its sub stream.</summary>
public enum CameraStreamChoice
{
    Main,
    Sub
}

/// <summary>The parts of a brand address: the IP address, the RTSP port, the channel and the stream.</summary>
public sealed record CameraBrandParts(CameraAddressFamily Family, string Ip, int Port, int Channel, CameraStreamChoice Stream);

/// <summary>
/// UI-PLAN P4b (owner's rehearsal note, 2026-12-12): nobody remembers an rtsp://
/// address, so the camera form asks for the brand, the IP address, the channel and
/// the stream, and builds the address from them:
/// <list type="bullet">
/// <item>Dahua and CP Plus: <c>rtsp://ip:554/cam/realmonitor?channel=c&amp;subtype=0</c> (Sub: <c>subtype=1</c>);</item>
/// <item>Hikvision: <c>rtsp://ip:554/Streaming/Channels/c01</c> (Sub: <c>c02</c>).</item>
/// </list>
/// <see cref="Parse"/> reads an address back into its parts only when building those
/// parts gives exactly the same text, so a form that shows a stored address as parts
/// never changes it. An account or password is never part of the address.
/// </summary>
public static partial class CameraBrandAddress
{
    public const int DefaultPort = 554;
    public const int MaxChannel = 999;

    /// <summary>The address of these parts.</summary>
    public static string Build(CameraBrandParts parts)
    {
        string ip = parts.Ip.Trim();
        if (!IsIpv4(ip)) throw new ArgumentException("The IP address must be four numbers with dots.", nameof(parts));
        if (parts.Port is < 1 or > 65535) throw new ArgumentOutOfRangeException(nameof(parts), "The RTSP port is out of range.");
        if (parts.Channel is < 1 or > MaxChannel) throw new ArgumentOutOfRangeException(nameof(parts), "The channel is out of range.");

        string port = parts.Port.ToString(CultureInfo.InvariantCulture);
        string channel = parts.Channel.ToString(CultureInfo.InvariantCulture);
        bool sub = parts.Stream == CameraStreamChoice.Sub;

        return parts.Family switch
        {
            CameraAddressFamily.Hikvision => $"rtsp://{ip}:{port}/Streaming/Channels/{channel}{(sub ? "02" : "01")}",
            _ => $"rtsp://{ip}:{port}/cam/realmonitor?channel={channel}&subtype={(sub ? "1" : "0")}"
        };
    }

    /// <summary>The address of what is typed, or null while a part is missing or wrong.</summary>
    public static string? TryBuild(CameraAddressFamily family, string? ip, string? channel, CameraStreamChoice stream, string? port)
    {
        if (!IsIpv4(ip) || !TryChannel(channel, out int c) || !TryPort(port, out int p))
            return null;

        return Build(new CameraBrandParts(family, ip!.Trim(), p, c, stream));
    }

    /// <summary>
    /// The parts of an address written exactly in one of the two patterns, or null.
    /// Any other address (another path, no port, a host name, an account in it) is
    /// shown and kept as the full address.
    /// </summary>
    public static CameraBrandParts? Parse(string? address)
    {
        string text = address ?? "";

        Match m = DahuaPattern().Match(text);
        CameraAddressFamily family = CameraAddressFamily.Dahua;
        if (!m.Success)
        {
            m = HikvisionPattern().Match(text);
            family = CameraAddressFamily.Hikvision;
        }

        if (!m.Success) return null;

        string ip = m.Groups["ip"].Value;
        if (!IsIpv4(ip) || !TryPort(m.Groups["port"].Value, out int port) || !TryChannel(m.Groups["c"].Value, out int channel))
            return null;

        string stream = m.Groups["s"].Value;
        var parts = new CameraBrandParts(family, ip, port, channel,
            stream is "1" or "02" ? CameraStreamChoice.Sub : CameraStreamChoice.Main);

        // Only an address this form would write itself is read as parts.
        return string.Equals(Build(parts), text, StringComparison.Ordinal) ? parts : null;
    }

    /// <summary>An IPv4 address as four numbers from 0 to 255 with dots, no leading zeros.</summary>
    public static bool IsIpv4(string? value) => value != null && Ipv4Pattern().IsMatch(value.Trim());

    /// <summary>A channel from 1 to <see cref="MaxChannel"/>.</summary>
    public static bool TryChannel(string? text, out int channel) =>
        int.TryParse(text?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out channel) &&
        channel is >= 1 and <= MaxChannel;

    /// <summary>A TCP port from 1 to 65535.</summary>
    public static bool TryPort(string? text, out int port) =>
        int.TryParse(text?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out port) &&
        port is >= 1 and <= 65535;

    [GeneratedRegex(@"^(25[0-5]|2[0-4][0-9]|1[0-9][0-9]|[1-9]?[0-9])(\.(25[0-5]|2[0-4][0-9]|1[0-9][0-9]|[1-9]?[0-9])){3}$", RegexOptions.CultureInvariant)]
    private static partial Regex Ipv4Pattern();

    [GeneratedRegex(@"^rtsp://(?<ip>[0-9.]{7,15}):(?<port>[0-9]{1,5})/cam/realmonitor\?channel=(?<c>[1-9][0-9]{0,2})&subtype=(?<s>[01])$", RegexOptions.CultureInvariant)]
    private static partial Regex DahuaPattern();

    [GeneratedRegex(@"^rtsp://(?<ip>[0-9.]{7,15}):(?<port>[0-9]{1,5})/Streaming/Channels/(?<c>[1-9][0-9]{0,2})(?<s>0[12])$", RegexOptions.CultureInvariant)]
    private static partial Regex HikvisionPattern();
}
