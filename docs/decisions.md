# Decisions

Why things are the way they are. Architecture decisions are presented to the owner first
(options, trade-offs, recommendation) and recorded here once the owner has chosen.
Newest first.

## 2026-12-21: New window layout and an update button

- **Context:** The owner asked for a redesign and an update button. Setup was squeezed into the
  narrow side while most of the window stayed empty, the offline state was shown four times, and
  updates could only be waited for.
- **Chosen:** Setup gets the wide side, with the picked track large and the cars as a photo grid. A
  side panel always shows the status and the main button, with the join code and drivers below it. The
  log is one line along the bottom and opens over the full width. Amber is only used for what to press
  next and what needs attention.
- **Car grid:** WPF has no virtualizing wrap panel, so the list shows rows of cars (`MainWindow.Cars.cs`)
  and only builds the rows in view.
- **Update button:** always at the top. It checks also with automatic updates off, and then installs
  only when **Restart to update** is pressed. A build from source only opens the download page.

## 2026-12-21: Ask before hosting cars without data.acd

- **Context:** AssettoServer refuses to start when a car has no `data.acd` (packed physics), because
  it can't check that everyone uses the same data. Some mods only have an unpacked `data` folder, so
  one such car stopped the whole server, and the reason was only in the log.
- **Chosen:** Check the picked cars before starting and ask: allow them for this start, take them
  off the list, or cancel. Allowing sets `MissingCarChecksums` in `extra_cfg.yml`; the next start
  without such cars sets it back to `false`. Nothing else in that file is changed.
- **Verified** against the real AssettoServer v0.0.54 with such a mod: it starts with the setting on,
  both in an existing `extra_cfg.yml` and in a new one with only that setting, and fails without it.

## 2026-12-21: Automatic updates from GitHub releases

- **Context:** The owner asked for AC Host to update itself when a new release is on GitHub. It is a
  single exe that people put anywhere, without an installer.
- **Options:**
  1. An update framework (Velopack): needs an installer and other release files.
  2. Own updater: download `AcHost.exe` from the latest release and swap it.
- **Used:** 2, as the release stays one exe and the workflow doesn't change.
- **How:** `Updater.cs` asks GitHub's API at launch and every 6 hours, downloads to
  `%LOCALAPPDATA%\AcHost\update` and checks the SHA-256 GitHub reports. The swap happens on exit only,
  after the tunnel has stopped, so hosting is never interrupted and the tunnel process can't be
  restarted as another version. A running exe can't be overwritten but can be renamed, so the old one
  becomes `AcHost.exe.old` and is deleted at the next launch.
- **Consequences:** Every published release reaches everyone. Users of 0.7.1 and older need one more
  manual download.

## 2026-12-14: Tunnel crash fixed, tunnel in its own process

- **Context:** AC Host 0.7.0 crashed (access violation in libzt.dll) a minute after a friend joined
  with the code, and the server went down with it. So game traffic was affected too, not only the
  bulk downloads of 0.5.0.
- **Cause:** A bug in libzt 1.8.4, found in the disassembly after the crash dumps of 2026-12-09 and
  2026-12-14 all showed the same fault (`libzt.dll+0x1a094`, on ZeroTier's receive thread). libzt
  gives its IPv4 interface lwIP's `tcpip_input`, which takes lwIP's core lock for each packet, but its
  IPv6 interface plain `ethernet_input`, which doesn't. Ad-hoc networks are IPv6 only, so every packet
  we received raced with our own socket calls. The dumps show the list of threads waiting in `poll`
  being followed into freed stack memory; other crashes were in TCP's send and close. This is also
  what broke the bulk downloads of 0.5.0.
- **Fix:** `Tunnel/ZtLockFix.cs` points the IPv6 interface at `tcpip_input` once it exists. It uses
  fixed offsets into the pinned DLL, checks the DLL's timestamp and size first, and refuses to start
  the tunnel if they differ. **Updating ZeroTier.Sockets means finding the offsets again.**
- **Also:** libzt now runs in a second AcHost.exe (`--tunnel`), as a fault in it ends the process.
  `TunnelProcess` (app) and `TunnelWorker` (tunnel) exchange JSON lines over stdin and stdout. If the
  tunnel dies, the server keeps running, and the tunnel is started again with the same join code,
  hosting, join and friends.
- **Tried and dropped:** Only avoiding `poll`. The tunnel still crashed (in TCP send and close) about
  once a minute, and Windows stretched the 1 ms sleeps it needs, which raised latency to 31 ms.
- **Found in review and fixed too:** the join side opened a new tunnel socket for every lobby ping
  (one per 2 s) and never closed it. libzt allows about 1000, so a friend would have lost the tunnel
  after about 35 minutes. Unused ones are now closed after 2 minutes.
- **Agreed by the owner:** fix the cause and move the tunnel to its own process.
- **Verified on one PC,** two nodes:
  - 0.7.0 under load (UDP, TCP and HTTP at once): the host crashed within seconds.
  - Fixed, 10 minutes with 16 UDP flows plus TCP and HTTP: no crash, no TCP or HTTP error,
    307,248 of 309,096 UDP packets echoed (losses in the first 10 s), 0.2 to 0.7 ms RTT median, then
    100 MB echoed intact over one TCP connection.
  - Two real app windows with a real AssettoServer (other ports, router step left out): host, join by
    code, add friend, invite, disconnect, connect again, stop and start, close.
  - 1500 lobby pings from new ports: all answered, sockets stay bounded.
  - Either tunnel process killed while joined: the server kept running, and the join side reached it
    again after 9 to 14 s with the same code.
- **Known:** the first packet of each new sender takes about 250 ms longer, in 0.7.0 too. The ping on
  the Join screen therefore times the second packet.
- **Not verified yet:** a real game with a friend on another network.

## 2026-12-11: Driver list from the server's entry list endpoint

- **Context:** The host wants to see who is on the server and in which car.
- **Endpoint:** `GET http://127.0.0.1:<HTTP_PORT>/JSON|<steam id>`, checked in the AssettoServer
  v0.0.54 source: `AssettoServer/Network/Http/HttpController.cs` (route `/JSON{guid}`, drops the
  first character and accepts an empty id) and
  `AssettoServer.Shared/Network/Http/ServerQueryClient.cs`, which calls it the same way.
- **Fields** (`AssettoServer.Shared/Network/Http/Responses/EntryListResponse.cs`): `Cars`, one item
  per slot, with `Model` (car id), `DriverName` (null for a free slot) and `IsConnected`.
  `IsConnected` is true while a client holds the slot (`EntryCarManager`).
- **Why not the others:** `/INFO` only has the number of clients. `/api/details` has the same driver
  fields inside a much larger answer.
- **Implementation:** `Server/DriverQuery.cs`, polled every 3 s while the server runs. A failed or
  unreadable answer is shown as "unavailable", never as an empty server.

## 2026-12-10: One mod pack, one link

- **Context:** With sharing from the PC switched off, the host had to upload every mod and paste a
  link for each. The owner asked for one zip of all picked mods and one link.
- **Implementation:** `Content/ModPack.cs` zips the picked track and non-Kunos cars as
  `content/<cars|tracks>/<id>/...` (the layout Content Manager installs from) to a file the host
  picks. **Use for all** writes the pasted link into every mod's link, so content.json and the
  rest stay as they were.

## 2026-12-10: Sharing mods from the host's PC switched off (links only)

- **Context:** In 0.5.0 a friend's Content Manager downloading a mod shared from the host's PC
  crashed the host's AC Host (access violation in libzt.DLL).
- **Cause:** libzt 1.8.4 (the newest NuGet package; upstream 1.8.10 has no TCP fixes) can't carry
  bulk TCP. Reproduced with two tunnel nodes on one PC: the receiver stops at about 80 to 250 KB
  while the sender has more queued, then the process crashes in `zts_bsd_send` or `zts_bsd_close`.
  Same with blocking sends, paced sends, a warmed-up direct path, and small `Range` pieces over
  fresh connections. Game traffic (UDP, small TCP) looked unaffected, which turned out to be
  wrong (see 2026-12-14).
- **Also fixed:** libzt on Windows reports a full send buffer as errno 140 (MSVC's EWOULDBLOCK),
  not 11; `ZtSocket` treated it as a dead connection. The file server now answers `bytes=N-M`
  ranges too.
- **Options presented:** (1) links only for now; (2) a reliable file transfer over the tunnel's
  UDP, bigger work and needs a two-PC test.
- **Chosen by the owner:** Links only for now. `ContentShare.PcSharingAvailable` is false, the
  "Share from my PC" tick is hidden, and content.json only carries links, so the file server and
  tunnel port 9614 stay closed. Saved ticks are kept for when it comes back.

## 2026-12-09: Missing mods installed through Content Manager, shared from the host's PC or by link

- **Context:** Friends who miss the host's track or a car can't join. The owner wants them to be
  able to install the missing files.
- **How others do it:** AssettoServer sends `cfg/cm_content/content.json` (a `url` and `version`
  per car and for the track, read in v0.0.54's `ACServerConfiguration`) in `/api/details`, and
  Content Manager shows Install. Public servers fill it with links; some server wrappers serve the
  files themselves; big communities ship one mod pack.
- **Options presented:** (1) the host pastes download links; (2) the host's PC serves the files
  through the tunnel; both.
- **Chosen by the owner:** Both. A link wins over sharing from the PC, as it works for everyone.
- **Implementation:** `Content/ContentShare.cs` writes content.json on Start from the per-mod
  settings (`ModShares` in settings.json). `Content/ContentServer.cs` is a small HTTP server on
  `127.0.0.1:8082` that serves only the ticked mods by id, as zips laid out as
  `content/<cars|tracks>/<id>/...`, cached in `%LOCALAPPDATA%\AcHost\shared` and rebuilt when the
  folder's file count, size or newest write time changes. The tunnel carries it on ZeroTier port
  9614 (9613 is FriendLink) to the joiner's `127.0.0.1:8082`, the URL written in content.json.
- **Kunos content** is never offered: ids starting with `ks_`, plus the launch cars and tracks
  listed in `Content/KunosContent.cs` (checked against a real install: exactly the non-`ks_` cars
  without an author field).
- **Verified on one PC:** content.json contents, AssettoServer v0.0.54 passing it through
  `/api/details`, zip download, cache, `Range` resume, and 404 for unshared ids and path tricks.
  **Not verified yet:** Content Manager installing from the tunnel URL on a second PC.

## 2026-12-08: Password in invite links

- **Context:** Friends had to type the server password after clicking an invite link.
- **Chosen by the owner:** Put it in the links (implementation detail, no options presented).
- **How:** Content Manager's `race/online/join` reads `plainPassword` as is. Its `password`
  parameter is XOR-encrypted with a key from CM's closed `InternalUtils`, so we can't produce it.
  acstuff.ru forwards the query unchanged to `acmanager://` (checked).
- **Consequences:** The password is readable in the link, and acstuff.ru receives it with the
  request. Fine for a password meant to keep strangers off a friends' server, not for a reused one.

## 2026-12-08: Clean up after a crash

- **Context:** If AC Host crashed or was killed, AssettoServer kept running and the UPnP mappings
  stayed on the router until the next Start.
- **Chosen by the owner:** Clean up however AC Host exits (implementation detail, no options presented).
- **Server:** `Server/KillOnExitJob.cs` puts AssettoServer in a Windows job object with
  `JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE`; Windows kills it when our process ends. Verified with a
  `FailFast` parent: the child dies with the job and survives without it. `KillLeftovers` stays
  as a fallback.
- **Router:** UPnP and NAT-PMP mappings are leased for 1 hour and renewed every 30 minutes
  (before, NAT-PMP mappings silently expired after 2 hours). Routers that refuse leases get a
  permanent mapping. Open mappings are listed in `%LOCALAPPDATA%\AcHost\portmaps.json`; the next
  launch removes the ones still carrying our "AC Host" description.
- **Unhandled errors:** `App` saves a crash log to `%LOCALAPPDATA%\AcHost\logs`, stops the server,
  releases the ports, tells the user and exits. Unobserved task exceptions are logged only.

## 2026-12-08: MIT license and SignPath Foundation code signing

- **Context:** SmartScreen warns on the unsigned exe. Options presented: Microsoft Store (MSIX),
  Azure Artifact Signing (individuals only in the US/Canada), SignPath Foundation (free for OSS),
  a bought certificate, or nothing.
- **Chosen by the owner:** SignPath Foundation, with AC Host under the MIT license.
- **libzt:** ZeroTier.Sockets 1.8.4 is BSL 1.1 with Change Date 2026-01-01 and Change License
  Apache 2.0 (package `LICENSE.txt`), so it is Apache 2.0 now and no longer blocks OSS signing.
- **CI:** `release.yml` signs only on `v*` tags and only when the `SIGNPATH_API_TOKEN` secret exists
  (repo variables `SIGNPATH_ORGANIZATION_ID`, optional `SIGNPATH_PROJECT_SLUG` default `ac-host`,
  `SIGNPATH_SIGNING_POLICY_SLUG` default `release-signing`). Artifact configuration to use on
  SignPath: `.signpath/artifact-configuration.xml`. Action inputs taken from the action's
  `action.yml` and docs.signpath.io/trusted-build-systems/github.

## 2026-12-08: Friends and invites without accounts, peer-to-peer over the tunnel

- **Context:** The owner wants to add friends and send them invites, with no login, showing the
  same name as in Steam / Assetto Corsa.
- **Options presented:** (1) peer-to-peer over the built-in tunnel: no server, but the friend must
  have AC Host open; (2) a small invite mailbox service (e.g. a Cloudflare Worker): invites wait
  for offline friends, but needs hosting and a deploy.
- **Chosen by the owner:** Option 1; friends are added after playing together (no separate friend
  code step); staying in the tray is an opt-in setting, off by default.
- **Identity:** A friend is their ZeroTier node id (the join code), which is permanent per install
  and authenticated by ZeroTier. Names are not unique, so they are only shown, never used as the
  address. The name is read from `Documents\Assetto Corsa\cfg\race.ini` `[REMOTE] NAME` (AC's online
  name), then `[CAR_0] DRIVER_NAME`, then the `PersonaName` of the most recent user in Steam's
  `config\loginusers.vdf`; keys checked on the owner's install.
- **Protocol (`Tunnel/FriendLink.cs`):** JSON datagrams on tunnel UDP port 9613 (inside the ad-hoc
  range): `hello` every 20 s to each friend (with what we host), answered only by people who have
  us in their own list, so "online" implies both added each other; `hi` after joining someone's
  server and `invite`, both repeated every 1.5 s until acknowledged, because the first datagram to
  a new peer is often dropped while ZeroTier finds the path; `bye` on exit. The sender is taken
  from the 6PLANE source address, never from the message.
- **Other changes:** the tunnel node now starts when the app opens (needed for presence); only one
  AC Host runs per Windows user (a second start brings the first window up), because two processes
  can't share the node identity; Windows Forms is referenced for the tray icon only.

## 2026-12-08: UI follows the owner's "interface_redesign" mockup

- **Context:** The owner provided an HTML/Tailwind mockup ("AC Host, 90s Touge Drift Edition").
- **Chosen by the owner:** Copy that design into the WPF app: its palette, Chakra Petch /
  Plus Jakarta Sans / IBM Plex Mono and Material Icons Outlined (bundled, licenses in
  `THIRD-PARTY-NOTICES.md`), the panda stripe, status bar, share cards, log with coloured levels,
  empty states and presets drawer.
- **Additions not in the mockup:** a HOST / JOIN switch in the header, the join code card, Join
  mode (code form, host server card with live ping), and the built-in tunnel checkbox. The mockup's
  example presets are not shipped; presets are the user's own saved setups.

## 2026-12-08: Built-in tunnel for closed ports: embedded ZeroTier (libzt) spike

- **Context:** Hosting must work even when the host's ports are closed (no UPnP, CGNAT), like
  Hamachi but built into the app. Friends then run AC Host in Join mode, which forwards
  `127.0.0.1:9600/8081` through the tunnel to the host's server.
- **Options:**
  1. WebRTC tunnel (SIPSorcery): needs a code-exchange server (Cloudflare Worker) and optionally a relay.
  2. Embedded ZeroTier (libzt, ad-hoc network): no server, no accounts. ZeroTier's public roots find
     peers and relay traffic when a direct path is impossible.
  3. Automate the installed ZeroTier app: needs an install, admin rights and a ZeroTier account.
- **License:** libzt is BSL 1.1. The grant forbids only selling hosted ZeroTier services and
  closed-source commercial derivative works. AC Host is open source and free, so it's allowed.
- **Spike result** (`spikes/zerotier`, two nodes on the owner's PC, NuGet `ZeroTier.Sockets` 1.8.4):
  - Node online in about 5 s, ad-hoc network joined right after, TCP connect 0.4 s.
  - Through the relay (first ~15 s): ~34 ms RTT median, 0 loss.
  - After the direct path took over: **0.11 ms** RTT median, 0 of 2,767 UDP datagrams lost.
    libzt itself adds no meaningful latency.
  - The C# wrapper is broken: `Send` and `Receive` ignore `size` and don't pin buffers, which
    corrupts memory. Workaround verified: P/Invoke the native `CSharp_zts_bsd_*` functions directly.
    Its readiness check never fires on ad-hoc networks, and the shipped source doesn't match the DLL.
- **Recommended:** Option 2. Use the NuGet package only for the native `libzt.dll` and `Node`, and
  write a small P/Invoke socket layer of our own (socket/bind/listen/accept/connect/send/recv/
  sendto/recvfrom/close).
- **Chosen by the owner:** Option 2, built in (2026-12-08). Implementation:
  - `Tunnel/ZtSocket.cs`: own P/Invoke over `CSharp_zts_*`. libzt is built without
    `LWIP_NETCONN_FULLDUPLEX`, so each socket serialises stack calls behind a lock, waits with
    `poll` and reads with `MSG_DONTWAIT`.
  - Tunnel ports inside the ad-hoc network: 9610 HTTP, 9611 game TCP, 9612 game UDP. The host gives
    every friend's UDP flow its own local socket (recvfrom/sendto with lwIP `sockaddr_in6`).
  - The join code is the host's 10-hex-digit node id. The joiner mirrors the server on
    `127.0.0.1:8081/9600`.
  - Verified on one PC against the real AssettoServer: /INFO through the tunnel, game TCP connect,
    400/400 UDP lobby checks (0xC8) at 0.29 ms median.
- **Not verified yet:** NAT traversal between two different networks, including a host behind
  CGNAT. Next test: the owner and a friend on another network run the spike or the first Join build.

## 2026-12-08: Server content via a junction to the game's content folder

- **Context:** AssettoServer reads `content/cars` and `content/tracks` next to its executable,
  and its docs warn never to extract it into the Assetto Corsa folder (Steam SDK conflict).
- **Options:**
  1. Copy the selected cars and tracks into the server folder: safe, but slow and wastes disk.
  2. Make `content` a directory junction to `<AC>\content`: instant, no copies, no admin rights.
- **Recommended:** 2.
- **Chosen:** 2 (implementation detail inside the agreed design).
- **Consequences:** The server sees exactly what the host has installed. Revisit if
  AssettoServer turns out to write into the content folder.

## 2026-12-08: Session format for v1

- **Context:** The goal is "host a map and friends join", not running race events.
- **Chosen:** One looping practice session, not registered to the Kunos lobby
  (`REGISTER_TO_LOBBY=0`), so only people with the address or link can join. Race weekends
  can be added later.

## 2026-12-08: Stack, server and networking

- **Context:** A Windows tool so a player can host an Assetto Corsa (original, with Content
  Manager) server for friends, without having to know about ports or config files.
- **Options:**
  1. C# / WPF desktop app: native on Windows, same stack as Content Manager.
  2. Electron or Python: heavier runtime, no real advantage here.
  3. In-game CSP Lua app: sandboxed, cannot start processes or open tunnels.
- **Server:** AssettoServer (open source, better stability and CM integration) instead of the
  stock `acServer.exe`. Pinned to the latest stable release, v0.0.54 (2023-12-22). The 0.0.55
  line exists only as pre-releases.
- **Networking:** Try UPnP port mapping first (Mono.Nat), add a Windows Firewall rule (one UAC
  prompt), and when UPnP fails, point the user to Radmin VPN. A built-in VPN was left out of v1.
- **Recommended:** C# / WPF + AssettoServer + UPnP with a Radmin VPN fallback.
- **Chosen by the owner:** As recommended (2026-12-08).
- **Consequences:** Windows only. Moving to the 0.0.55 line later means checking config changes.
