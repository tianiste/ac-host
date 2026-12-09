# Known limitations

What the project does not do yet, or does only approximately. Add every new known
limitation when it is found; remove it when it is fixed.

| Limitation | Effect for the user | Why / blocked on | Since |
|------------|---------------------|------------------|-------|
| Built-in tunnel not yet tested between two different networks | Unproven with real routers, CGNAT and strict NATs. Same-PC tests pass. | Needs a test with a friend | 2026-12-08 |
| The tunnel can start on ZeroTier's relay | The first ~15 s of a connection may run at relay latency (~30+ ms extra) until a direct path is found. If none is found, it stays relayed. | How ZeroTier finds paths | 2026-12-08 |
| A joining PC can't host or run its own AC server at the same time | Join needs local ports 9600 and 8081 | The tunnel mirrors the host's ports on 127.0.0.1 | 2026-12-08 |
| Invites only reach friends who have AC Host open (window or tray) | An invite to an offline friend is not delivered later | Peer-to-peer by choice: no invite server | 2026-12-08 |
| Friends must add each other once, after playing together | No way to add someone you haven't played with | Owner chose "add after joining" over friend codes | 2026-12-08 |
| Friends list lives on one PC | A new PC or reinstall starts with an empty list and a new join code | No accounts; identity is the tunnel node in `%LOCALAPPDATA%\AcHost` | 2026-12-08 |
| Host ports are fixed at 9600/8081 | Joiners assume these ports | No port settings in the UI yet | 2026-12-08 |
| The join code does not carry the password | Friends who join with the code type the password in Content Manager (it is in the "Copy invite" text) | The code is the tunnel node id only | 2026-12-08 |
| Mods shared from the host's PC only reach friends who join with the code | Friends on the internet link or a VPN address need a download link instead | The file server is only reachable through the tunnel | 2026-12-09 |
| Sharing mods from the PC is not tested between two PCs yet | Content Manager's Install from a tunnel URL is unproven. The file server, the zips and AssettoServer passing the links on were tested on one PC. | Needs a test with a friend | 2026-12-09 |
| A joiner needs local port 8082 free to download shared mods | If it is taken, joining works but Install fails | The tunnel mirrors the host's file server on 127.0.0.1:8082 | 2026-12-09 |
| The first download of a big shared mod waits for it to be packed | Content Manager may wait a minute or more on a large track | Zips are packed in the background on Start, then cached until the mod changes | 2026-12-09 |
| Kunos content is recognised by id | A mod that uses a `ks_` id, or a launch car's id, can't be shared | No reliable marker in the files; Kunos ui files have no author | 2026-12-09 |
| No public IP shown when UPnP fails | People who forward ports by hand must look up their IP themselves | Would need an external IP lookup service | 2026-12-08 |
| Practice session only | No qualifying or race sessions | v1 scope | 2026-12-08 |
| After a crash, router ports can stay open on routers that refuse UPnP leases | Those routers keep the mapping until AC Host is launched again, which removes it (the server itself always stops with AC Host) | Such routers only accept permanent mappings (UPnP error 725) | 2026-12-08 |
| UPnP lease renewal and leftover cleanup not yet tested on a real router | A router that rejects leases in an unexpected way could fail to map | Needs a test on a few routers | 2026-12-08 |
| The ZeroTier C# wrapper (1.8.4) is buggy and unmaintained | We use only its Node class and native DLL; sockets are our own P/Invoke | See spikes/zerotier | 2026-12-08 |
| Release exe is 66 MB | Larger download | Self-contained .NET + WPF so friends need nothing installed | 2026-12-08 |
| Windows only | | WPF | 2026-12-08 |
