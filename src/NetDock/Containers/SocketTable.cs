using System.Net;

namespace NetDock.Containers;

/// <summary>Reads the TCP sockets that Linux shows in <c>/proc/net/tcp</c> and <c>/proc/net/tcp6</c>.</summary>
internal static class SocketTable
{
    /// <returns>Where processes listen. An address of IPv4 in the form of IPv6 comes back as one of IPv4.</returns>
    public static IPEndPoint[] FindListeners(string tables) =>
    [
        .. tables
            .Split('\n')
            .Select(l => l.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            // The state LISTEN.
            .Where(c => c is [_, _, _, "0A", ..])
            .Select(c => c[1].Split(':'))
            .Select(a => new IPEndPoint(ParseAddress(a[0]), Convert.ToInt32(a[1], 16))),
    ];

    // The kernel writes every four bytes as one number, so on the usual processors the last of them comes first.
    private static IPAddress ParseAddress(string digits)
    {
        var bytes = Convert.FromHexString(digits);
        for (var i = 0; i < bytes.Length; i += 4)
            Array.Reverse(bytes, i, 4);

        var address = new IPAddress(bytes);
        return address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
    }
}
