# AC Host

Host an Assetto Corsa server for your friends in one click, even when your router's ports are closed.
Pick a track and cars, press **Start**, and send your friends the join code or a link. Built for the
original Assetto Corsa with Content Manager.

## Install

1. Download **AcHost.exe** from the [latest release](https://github.com/tianiste/ac-host/releases/latest).
2. Put it anywhere and double-click it. There is no installer and nothing else to install.
3. If Windows SmartScreen says "Windows protected your PC", click **More info**, then **Run anyway**
   (the exe is not code-signed).

Your friends download the same exe to join.

## Hosting

- Finds your Assetto Corsa install through Steam and lists your cars and tracks (mods included).
- Downloads [AssettoServer](https://github.com/compujuckel/AssettoServer) on first use into
  `%LOCALAPPDATA%\AcHost` (never into the game folder) and writes its config for you.
- **Built-in tunnel:** gives you a join code like `8FDDB-95969`. Friends running AC Host paste it in
  **Join** and connect through an embedded ZeroTier network. It works with closed ports and CGNAT,
  and needs no accounts or installs.
- Also opens the server ports with UPnP and adds a Windows Firewall rule (one admin prompt), and shows
  links for the internet, your VPN (Radmin, Hamachi, ZeroTier, Tailscale) and your LAN. The links are
  clickable in Discord and open Content Manager straight to your server, for friends without AC Host.
- Track and session presets: save a setup and load it again in one click.

## Joining

1. Your friend presses **Start** and sends you their join code.
2. In AC Host, switch to **JOIN**, paste the code and press **Connect**.
3. Press **Open in Content Manager**, pick a car and drive. Keep AC Host open while you play.

The host's server appears on your PC as `127.0.0.1`. You need the same cars and track as the host.

## If friends can't connect

- Use the join code: it doesn't depend on ports.
- Without AC Host, friends need the internet link. That needs UPnP on the host's router, or
  forwarding TCP+UDP `9600` and TCP `8081`. Behind CGNAT it can't work; use the join code or a VPN.

## Build

Needs the .NET 10 SDK on Windows.

```powershell
dotnet build AcHost.slnx
```

Release build (one self-contained `publish\AcHost.exe`; nothing else to install):

```powershell
dotnet publish src/AcHost -p:PublishProfile=win-x64
```

### Releasing

CI builds the exe on every push. To publish a release, set `<Version>` in
`src/AcHost/AcHost.csproj`, commit, then push a matching tag:

```powershell
git tag v0.2.0
git push origin v0.2.0
```

The workflow checks that the tag matches `<Version>`, builds `AcHost.exe` and attaches it with a
SHA-256 checksum to a new GitHub release.

See [docs/LIMITATIONS.md](docs/LIMITATIONS.md) for what it doesn't do yet, and
[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) for bundled components.
