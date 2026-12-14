using System.IO;
using System.Runtime.InteropServices;

namespace AcHost.Tunnel;

/// <summary>
/// Works around a bug in libzt 1.8.4 that crashes the process. libzt gives its IPv4 interface lwIP's
/// tcpip_input, which takes lwIP's core lock for every packet, but gives its IPv6 interface plain
/// ethernet_input, which doesn't. Ad-hoc networks are IPv6 only, so every packet we received was
/// handled without the lock and corrupted TCP. This points the IPv6 interface at tcpip_input too.
/// See docs/decisions.md, 2026-12-14, for how the addresses were found.
/// </summary>
internal static unsafe class ZtLockFix
{
    // Offsets in the pinned ZeroTier.Sockets 1.8.4 libzt.dll (win-x64), recognised by these two.
    private const uint Timestamp = 0x61AEFD8E, ImageSize = 0x17B000;
    private const int NetifList = 0x171090, EthernetInput = 0x22930, TcpipInput = 0x22720;
    // struct netif: the next interface comes first.
    private const int NetifInput = 0xB8;

    /// <summary>
    /// Call from the node's start until it returns true, which means the interface exists and is fixed.
    /// A node that has joined before creates it, and receives packets on it, before it is even online.
    /// </summary>
    public static bool Apply()
    {
        var dll = NativeLibrary.Load("libzt", typeof(ZtLockFix).Assembly, null); // already loaded: same handle
        var pe = dll + Marshal.ReadInt32(dll, 0x3C);
        if ((uint)Marshal.ReadInt32(pe, 8) != Timestamp || (uint)Marshal.ReadInt32(pe, 0x50) != ImageSize)
            throw new IOException("This libzt.dll is not the version AC Host was made for.");

        var found = false;
        for (var netif = Marshal.ReadIntPtr(dll, NetifList); netif != 0; netif = Marshal.ReadIntPtr(netif))
        {
            var input = Marshal.ReadIntPtr(netif, NetifInput);
            if (input == dll + EthernetInput) Volatile.Write(ref *(nint*)(netif + NetifInput), dll + TcpipInput);
            else if (input != dll + TcpipInput) continue;
            found = true;
        }
        return found;
    }
}
