using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Pulsar4X.Client.Hosting;

/// <summary>One local address as the OS reports it.</summary>
public readonly record struct LocalAddress(IPAddress Address, bool InterfaceUp, bool IsLoopbackInterface);

/// <summary>One line of the console's "where to connect" block.</summary>
public sealed record HostAddressLine(string Label, string Endpoint, string? Note);

/// <summary>The addresses players can use to reach the hosted server.</summary>
public static class HostAddresses
{
    /// <summary>LAN addresses others on the network can use: IPv4, interface up, not loopback, not link-local
    /// (169.254/16, which means "no DHCP"). Sorted private ranges first, then numerically.</summary>
    public static IReadOnlyList<IPAddress> SelectLan(IEnumerable<LocalAddress> addresses)
        => addresses
            .Where(a => a.InterfaceUp && !a.IsLoopbackInterface)
            .Select(a => a.Address)
            .Where(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a))
            .Where(a => { var b = a.GetAddressBytes(); return !(b[0] == 169 && b[1] == 254) && !(b[0] == 0); })
            .Distinct()
            .OrderBy(a => IsPrivate(a) ? 0 : 1)
            .ThenBy(a => BitConverter.ToUInt32(a.GetAddressBytes().Reverse().ToArray(), 0))
            .ToList();

    /// <summary>RFC 1918 private ranges.</summary>
    public static bool IsPrivate(IPAddress a)
    {
        var b = a.GetAddressBytes();
        return a.AddressFamily == AddressFamily.InterNetwork
               && (b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168));
    }

    /// <summary>The OS's addresses (best effort: empty when the OS will not say).</summary>
    public static IReadOnlyList<LocalAddress> Detect()
    {
        try
        {
            var list = new List<LocalAddress>();
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                bool up = nic.OperationalStatus == OperationalStatus.Up;
                bool loop = nic.NetworkInterfaceType == NetworkInterfaceType.Loopback;
                foreach (var unicast in nic.GetIPProperties().UnicastAddresses)
                    list.Add(new LocalAddress(unicast.Address, up, loop));
            }
            return list;
        }
        catch (Exception e) when (e is NetworkInformationException or PlatformNotSupportedException or InvalidOperationException)
        {
            return Array.Empty<LocalAddress>();
        }
    }

    /// <summary>
    /// What the console shows: the bind and port as given, this computer's own address (what the host joins on),
    /// each LAN address when the server listens on every interface, and the internet note.
    /// </summary>
    public static IReadOnlyList<HostAddressLine> Describe(string bind, int port, IReadOnlyList<IPAddress> lan)
    {
        var lines = new List<HostAddressLine>();
        bool any = bind is "0.0.0.0" or "::" or "[::]";
        lines.Add(new HostAddressLine("Listening", HostTokens.FormatEndpoint(bind, port),
            any ? "every network on this computer" : null));
        bool loopbackOnly = IPAddress.TryParse(bind, out var b) && IPAddress.IsLoopback(b);
        if (any || loopbackOnly)
            lines.Add(new HostAddressLine("This computer", HostTokens.FormatEndpoint("127.0.0.1", port), null));
        if (any)
        {
            if (lan.Count == 0)
                lines.Add(new HostAddressLine("LAN", "(no network address found)", null));
            foreach (var address in lan)
                lines.Add(new HostAddressLine("LAN", HostTokens.FormatEndpoint(address.ToString(), port), null));
            lines.Add(new HostAddressLine("Internet", "your public IP:" + port,
                $"forward TCP port {port} on your router to a LAN address above"));
        }
        else if (loopbackOnly)
            lines.Add(new HostAddressLine("Note", "", "only this computer can connect"));
        return lines;
    }

    /// <summary>The address the host's own client joins on: loopback when the server listens there or on every
    /// interface, otherwise the bind address itself.</summary>
    public static string JoinAddress(string bind)
    {
        if (bind is "0.0.0.0") return "127.0.0.1";
        if (bind is "::" or "[::]") return "::1";
        return bind;
    }
}
