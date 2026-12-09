# Code signing policy

AC Host has applied to the [SignPath Foundation](https://signpath.org) program that signs open
source software for free. Once approved, release binaries are signed with:
free code signing provided by [SignPath.io](https://about.signpath.io), certificate by
[SignPath Foundation](https://signpath.org).

## What gets signed

Only `AcHost.exe` from the [GitHub releases](https://github.com/tianiste/ac-host/releases) of
this repository. It is built by the GitHub Actions workflow
[`.github/workflows/release.yml`](.github/workflows/release.yml) on GitHub-hosted runners, from the
tagged source in this repository, and submitted for signing from that workflow. Nothing built on a
personal machine is signed. Every signing request is approved by hand.

## Team roles

- Committers and reviewers: [tianiste](https://github.com/tianiste)
- Approvers: [tianiste](https://github.com/tianiste)

Changes from anyone else (pull requests) are reviewed by a committer before they are merged. All
team members use multi-factor authentication on GitHub and SignPath.

## Privacy

AC Host has no account, no analytics and no telemetry. It only connects to other systems for
the features you use:

| When | Connects to | What is sent |
|------|-------------|--------------|
| First **Start** | GitHub (`github.com`) | A download request for the [AssettoServer](https://github.com/compujuckel/AssettoServer) release it runs |
| While AC Host is open | ZeroTier's public root servers, and the PCs of people you play with | The built-in tunnel's node ID (your join code) and your IP address, as needed to connect peers. See [ZeroTier](https://www.zerotier.com). |
| Friends | Friends in your list, and people whose server you join or who join yours | Your Assetto Corsa online name, and while you host: your server name and track |
| **Start** (hosting) | Your own router (UPnP) | A request to open ports 9600 and 8081 to this PC, removed again on **Stop** |
| While hosting | Players who join | AssettoServer's normal game traffic. The server is not listed in the public lobby. |
| While hosting, if you share mods from your PC | Friends who join with your code | Zip files of the cars and track you chose in **Share mods**, when their Content Manager asks for them |

## Changes to your PC and how to remove them

- **Files:** everything AC Host writes is in `%LOCALAPPDATA%\AcHost` (settings, the downloaded
  server, the tunnel identity, crash logs in `logs`, zips of mods you share in `shared`). Nothing is written to the Assetto Corsa folder; the server only
  links to its `content` folder.
- **Firewall:** the first **Start** adds an inbound Windows Firewall rule named
  `AC Host - AssettoServer`, after Windows asks for permission.
- **Router:** port mappings made with UPnP are removed when you press **Stop** or close AC Host.
  They are leased for one hour and renewed while hosting, so after a crash they expire on their
  own; on routers that only allow permanent mappings, the next launch of AC Host removes them.

To uninstall: close AC Host (also from the tray, if you use it), delete `AcHost.exe` and the
`%LOCALAPPDATA%\AcHost` folder, and remove the firewall rule from an administrator prompt:

```powershell
netsh advfirewall firewall delete rule name="AC Host - AssettoServer"
```
