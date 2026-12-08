# Decisions

Why things are the way they are. Architecture decisions are presented to the owner first
(options, trade-offs, recommendation) and recorded here once the owner has chosen.
Newest first.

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
