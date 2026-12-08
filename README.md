# AC Host

Host an Assetto Corsa server for your friends in one click: pick a track and cars, press
**Host**, and send them the link. Built for the original Assetto Corsa with Content Manager.

## What it does

- Finds your Assetto Corsa install through Steam and lists your cars and tracks (mods included).
- Downloads [AssettoServer](https://github.com/compujuckel/AssettoServer) on first use into
  `%LOCALAPPDATA%\AcHost` (never into the game folder) and writes its config for you.
- Opens the server ports on your router with UPnP, and adds a Windows Firewall rule (one admin prompt).
- Shows invite links for the internet, your VPN (Radmin, Hamachi, ZeroTier, Tailscale) and your LAN.
  The links are clickable in Discord and open Content Manager straight to your server.

## If friends can't connect

If the router has UPnP turned off, or your provider uses CGNAT, the internet link isn't available.
Then either:

- all of you join the same [Radmin VPN](https://www.radmin-vpn.com/) network (free) and share the
  VPN link, or
- forward TCP+UDP `9600` and TCP `8081` to your PC on the router.

## Build

Needs the .NET 10 SDK on Windows.

```powershell
dotnet build AcHost.slnx
```

The app is in `src\AcHost\bin\Debug\net10.0-windows\AcHost.exe`.

See [docs/LIMITATIONS.md](docs/LIMITATIONS.md) for what it doesn't do yet.
