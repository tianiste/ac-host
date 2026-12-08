# ZeroTier (libzt) spike

A throwaway test of the embedded-ZeroTier idea. It isn't part of the app build.
The results are in [docs/decisions.md](../../docs/decisions.md).

```powershell
dotnet build spikes/zerotier
# terminal 1
spikes\zerotier\bin\Debug\net10.0\win-x64\ztspike.exe host            # prints its node id
# terminal 2 (a separate copy of the build output, so each process has its own zt-* storage)
ztspike.exe client <host node id>
```

The host echoes TCP on 9600 and UDP on 9601 inside the ad-hoc network `ff258025e3000000`
(ports 9600-9699). The client measures round-trip times.

Things this spike found out about `ZeroTier.Sockets` 1.8.4:

- `Socket.Send` and `Socket.Receive` ignore `size` and always pass the whole buffer length, and they
  don't pin the array. This sends garbage and corrupts memory. The `Zt` class at the bottom calls
  the native `CSharp_zts_bsd_send` and `CSharp_zts_bsd_recv` correctly instead.
- The compiled DLL doesn't match the C# source shipped in the package (for example, `GetNetwork` is missing).
- `IsNetworkTransportReady` is never true on ad-hoc networks (no routes). Wait for an address instead.
- Ad-hoc networks assign 6PLANE addresses: `fc` + (nwid hi32 XOR lo32) + node id + `::1`.
