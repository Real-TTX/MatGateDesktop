using System.Net;
using System.Net.Sockets;
using MatGate.Core.Models;

namespace MatGate.Core.Business;

/// <summary>
/// macOS' "Lokales Netzwerk" (Local Network privacy, macOS 15+): an app may reach a computer in the local network only once the user
/// allowed it (System Settings › Privacy &amp; Security › Local Network). Until then every connection there fails at once with "No route to
/// host" - which the engine can only report as "not reachable", although Microsoft's own client gets through (it has the permission).
/// <para>
/// The test tells the two apart: one UDP datagram to the target. Allowed, the system sends it at once (also when the computer is off -
/// UDP waits for nobody); refused, the send fails at once (EPIPE/EHOSTUNREACH). Measured on macOS 27 (16.12.2026): an ad-hoc signed bundle
/// without the permission got EPIPE for every address of the local network and none for the internet; the same program from a shell (no
/// bundle, not subject to the rule) got through. The first access also makes macOS ask the user.
/// </para>
/// </summary>
public static class LocalNetworkAccess
{
    /// <summary>The discard port: nothing answers there and nothing minds one stray byte.</summary>
    private const int ProbePort = 9;

    /// <summary>For tests: the platform check and the probe (null = macOS and a real datagram).</summary>
    internal static Func<bool>? IsSubjectForTests { get; set; }

    internal static Func<IPAddress, bool>? SendForTests { get; set; }

    /// <summary>Whether the rule can apply here at all: only macOS has it.</summary>
    public static bool IsSubject => IsSubjectForTests?.Invoke() ?? OperatingSystem.IsMacOS();

    /// <summary>
    /// The host a connection reaches directly from this computer, or null when the rule does not apply to it: a connection through a
    /// MatGate server goes to its relay (on this computer) or runs there, a desk connection goes to its desk server, a website is the browser's.
    /// </summary>
    public static string? DirectHost(RemoteConnection connection) =>
        connection.Via == ConnectVia.Matgate || connection.Protocol is ConnectionProtocol.Desk or ConnectionProtocol.Web
            ? null
            : connection.Host.Trim() is { Length: > 0 } host ? host : null;

    /// <summary>
    /// An address of the local network: private IPv4 (10/8, 172.16/12, 192.168/16), link-local (169.254/16, fe80::/10) and unique local
    /// IPv6 (fc00::/7). Loopback is not: macOS never asks for it.
    /// </summary>
    public static bool IsLocal(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            var bytes = address.GetAddressBytes();
            return bytes[0] == 10
                   || (bytes[0] == 172 && bytes[1] is >= 16 and <= 31)
                   || (bytes[0] == 192 && bytes[1] == 168)
                   || (bytes[0] == 169 && bytes[1] == 254);
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            return address.IsIPv6LinkLocal || address.IsIPv6UniqueLocal;
        }

        return false;
    }

    /// <summary>
    /// True when macOS keeps this app out of the local network where <paramref name="host"/> is. False everywhere else - other systems,
    /// addresses outside the local network, a name that does not resolve (the connection says that better itself).
    /// </summary>
    public static async Task<bool> IsBlockedAsync(string host, CancellationToken cancellationToken)
    {
        if (!IsSubject)
        {
            return false;
        }

        IPAddress[] addresses;
        if (IPAddress.TryParse(host.Trim('[', ']'), out var literal))
        {
            addresses = [literal];
        }
        else
        {
            try
            {
                using var resolving = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                resolving.CancelAfter(TimeSpan.FromSeconds(5));
                addresses = await Dns.GetHostAddressesAsync(host, resolving.Token);
            }
            catch (Exception exception) when (exception is SocketException or ArgumentException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
            {
                return false;
            }
        }

        var local = addresses.FirstOrDefault(IsLocal);
        return local is not null && !CanSend(local);
    }

    private static bool CanSend(IPAddress address)
    {
        if (SendForTests is { } send)
        {
            return send(address);
        }

        try
        {
            using var socket = new Socket(address.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
            socket.Connect(new IPEndPoint(address, ProbePort));
            socket.Send([0]);
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }
}
