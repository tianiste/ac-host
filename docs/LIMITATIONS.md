# Known limitations

What the project does not do yet, or does only approximately. Add every new known
limitation when it is found; remove it when it is fixed.

| Limitation | Effect for the user | Why / blocked on | Since |
|------------|---------------------|------------------|-------|
| Built-in tunnel not yet tested between two different networks | Unproven with real routers, CGNAT and strict NATs. Same-PC tests pass. | Needs a test with a friend | 2026-12-08 |
| The tunnel can start on ZeroTier's relay | The first ~15 s of a connection may run at relay latency (~30+ ms extra) until a direct path is found. If none is found, it stays relayed. | How ZeroTier finds paths | 2026-12-08 |
| The tunnel crash fix of 0.7.1 is only tested on one PC | If the tunnel still dies in a real game, the server keeps running and friends on the code have to join again (after about 15 s). | Needs a game with a friend on another network | 2026-12-14 |
| ZeroTier.Sockets can't simply be updated | The tunnel refuses to start with another libzt.dll | `ZtLockFix` patches a libzt bug at fixed offsets | 2026-12-14 |
| A joining PC can't host or run its own AC server at the same time | Join needs local ports 9600 and 8081 | The tunnel mirrors the host's ports on 127.0.0.1 | 2026-12-08 |
| Invites only reach friends who have AC Host open (window or tray) | An invite to an offline friend is not delivered later | Peer-to-peer by choice: no invite server | 2026-12-08 |
| Friends must add each other once, after playing together | No way to add someone you haven't played with | Owner chose "add after joining" over friend codes | 2026-12-08 |
| Friends list lives on one PC | A new PC or reinstall starts with an empty list and a new join code | No accounts; identity is the tunnel node in `%LOCALAPPDATA%\AcHost` | 2026-12-08 |
| Host ports are fixed at 9600/8081 | Joiners assume these ports | No port settings in the UI yet | 2026-12-08 |
| The join code does not carry the password | Friends who join with the code type the password on the Join screen (it is in the "Copy invite" text) | The code is the tunnel node id only | 2026-12-08 |
| Mods can't be shared straight from the host's PC | The host has to upload each mod and paste a download link in **Share mods** | Switched off when libzt's TCP crashed AC Host. The cause is fixed in 0.7.1, so it can come back after a test with a real mod. | 2026-12-10 |
| A mod pack's link is given for each mod in it | A friend missing several mods may download the whole pack more than once if Content Manager installs them one by one. Dragging the pack onto Content Manager installs everything at once. | content.json has one link per car and for the track, no pack entry. Not tested with Content Manager yet. | 2026-12-10 |
| Physics of cars without `data.acd` are not checked | If the host allows such a car, players can drive it with changed physics | AssettoServer only checks `data.acd` | 2026-12-21 |
| Kunos content is recognised by id | A mod that uses a `ks_` id, or a launch car's id, can't be shared | No reliable marker in the files; Kunos ui files have no author | 2026-12-09 |
| No public IP shown when UPnP fails | People who forward ports by hand must look up their IP themselves | Would need an external IP lookup service | 2026-12-08 |
| Practice session only | No qualifying or race sessions | v1 scope | 2026-12-08 |
| Driver list not yet checked with a real driver on the server | Names or cars could show differently than expected | Built from the AssettoServer v0.0.54 source; needs a live test | 2026-12-11 |
| The open log takes the driver list's place | The host can't see both at once; **Hide log** brings the list back | Not enough room for both in the smallest window | 2026-12-11 |
| After a crash, router ports can stay open on routers that refuse UPnP leases | Those routers keep the mapping until AC Host is launched again, which removes it (the server itself always stops with AC Host) | Such routers only accept permanent mappings (UPnP error 725) | 2026-12-08 |
| UPnP lease renewal and leftover cleanup not yet tested on a real router | A router that rejects leases in an unexpected way could fail to map | Needs a test on a few routers | 2026-12-08 |
| The ZeroTier C# wrapper (1.8.4) is buggy and unmaintained | We use only its Node class and native DLL; sockets are our own P/Invoke | See spikes/zerotier | 2026-12-08 |
| Release exe is 66 MB | Larger download | Self-contained .NET + WPF so friends need nothing installed | 2026-12-08 |
| Updates are checked against GitHub's checksum, not a signature | Someone who takes over the GitHub account could ship an update to everyone | Releases aren't signed yet; once they are, the updater should check the signature | 2026-12-21 |
| AC Host in a read-only folder (like Program Files) can't update itself | It shows **Get update**, which opens the download page | It never asks for admin rights for this | 2026-12-21 |
| Windows only | | WPF | 2026-12-08 |
