<img src="branding/icon-256.png" alt="AC Host icon" width="96" align="right">

# AC Host

Host an Assetto Corsa server for your friends in one click. No port forwarding, no ini files.

Pick a track and cars, press **Start**, and send your friends a join code. It works even when your
router's ports are closed. AC Host is for the original Assetto Corsa with Content Manager, on Windows.

![AC Host, ready to host](docs/images/host-offline.png)

## Contents

- [Install](#install)
- [Host a server in 3 steps](#host-a-server-in-3-steps)
- [Join a friend in 3 steps](#join-a-friend-in-3-steps)
- [Friends and invites](#friends-and-invites)
- [How it works](#how-it-works)
- [When friends can't connect](#when-friends-cant-connect)
- [FAQ](#faq)
- [Limitations](#limitations)
- [Build](#build)
- [License and code signing](#license-and-code-signing)

## Install

1. Download **AcHost.exe** from the [latest release](https://github.com/tianiste/ac-host/releases/latest).
2. Put it anywhere and double-click it. There is no installer and nothing else to install.
3. If Windows says "Windows protected your PC", click **More info**, then **Run anyway**.
   This happens because the exe is not code-signed.

AC Host uses the [SignPath Foundation](https://signpath.org) for free code signing of its releases
(application in progress). See the [Code signing policy](CODE_SIGNING_POLICY.md).

AC Host keeps itself up to date: it downloads new releases from GitHub in the background and installs
them when you close it, or right away with **Restart to update** at the top. **Check for updates** in the
same place looks for a new version now. To turn the automatic updates off, untick
**Update AC Host automatically** under **Advanced**; the button keeps working. Versions up to 0.7.1 can't do this yet: download
the next release by hand once.

Your friends download the same exe to join. To remove AC Host completely, see the uninstall
steps in the [code signing policy](CODE_SIGNING_POLICY.md#changes-to-your-pc-and-how-to-remove-them).

## Host a server in 3 steps

**1. Set up.** AC Host finds your Assetto Corsa folder through Steam and lists your cars and tracks,
mods included. If it can't find the game, **Advanced** opens by itself: press **Browse** there and
pick the `assettocorsa` folder. Then pick a **Track**, tick the **Cars** you want and, if you like,
set a server name, a password, the player slots and the session length. The **Built-in tunnel** (leave
it ticked) is under **Advanced**. With many cars, type in the filter; **Selected only** shows just the ticked cars and
**Clear** unticks them all.

**2. Press Start.** The first time, AC Host downloads the server (AssettoServer). Windows then asks
once for permission to add a firewall rule. Say yes. After a few seconds the status turns green:
**SERVER RUNNING**.

**3. Share.** Under **Share with friends**, press **Copy code** (or **Copy invite**, which adds a short
message and your password) and send it to your friends, for example on Discord.

![Server running, with a join code and the driver list](docs/images/host-running.png)

There are three kinds of invites. The join code is shown first; the links and addresses are under
**Other ways to join** (already open if there is no join code).

| Invite | Who it's for | Needs open ports? |
|--------|--------------|-------------------|
| **Join code** (like `7C3E9-1A4F2`) | Friends who run AC Host | No |
| **Internet** link | Friends anywhere, with just Content Manager | Yes (UPnP or forwarded ports) |
| **Local network** / **VPN** address | People on your Wi-Fi, or in the same VPN (Radmin, Hamachi, ZeroTier, Tailscale, WireGuard) | No |

The links are clickable in Discord and open Content Manager straight to your server.
To drive on your own server, press **Join myself**. Press **Stop** when you're done.
Keep AC Host open while you play.

While the server runs, **Drivers** lists who is on it and which car they're in.

### Presets

Press **Track presets** above the track to save the current track, cars and session under a name, and load it again
in one click later.

![Track and session presets](docs/images/presets.png)

### Share mods with friends who don't have them

Press **Share mods** under **Cars**. The easiest way is **one pack, one link**:

1. Press **Make a pack...** and save the zip. AC Host puts the track and every modded car you
   picked in it, laid out the way Content Manager installs them.
2. Upload the zip (Google Drive, Mega, Dropbox...) and copy a link anyone can open.
3. Paste the link and press **Use for all**, then **Start**.

You can also paste a separate link for each mod, for example the mod's own download page. Links
work for everyone, also friends who join with the internet link. Friends can drag the pack onto
Content Manager's window too, to install everything in one go.

> Sharing a mod straight from your PC (version 0.5.0) is switched off since 0.5.1: the tunnel
> library crashed AC Host during downloads. The cause is fixed since 0.7.1, but downloads have not
> been tested again yet. Until then, upload the mod's zip somewhere and paste the link.

When a friend opens your server in Content Manager and misses one of these, Content Manager shows
**Install** and does the rest. Kunos cars and tracks are never shared: friends get those from Steam.
Only share mods you're allowed to share: many are paid, or their makers ask not to re-upload them.

## Join a friend in 3 steps

You need Content Manager. If you're missing the host's track or a car and the host shares it,
Content Manager shows **Install** for it.

1. Your friend presses **Start** and sends you their join code.
2. Open AC Host, switch to **JOIN** at the top, paste the code, type the password if the server has
   one, and press **Connect**.
   The first time this can take up to a minute.
3. When it says **CONNECTED**, press **Open in Content Manager**, pick a car and drive.

![Connected to a friend's server](docs/images/join-connected.png)

Keep AC Host open while you play. The host's server shows up on your PC as `127.0.0.1`.
Joining changes nothing on your router or firewall.

## Friends and invites

After someone joins your server with your join code (or you join theirs), AC Host offers to add
them as a friend. Once you've both added each other, press **Friends** at the top to:

- see who's **online** (green) and who's **hosting** (yellow),
- **Invite** an online friend to the server you're hosting. It pops up on their screen with a
  **Join** button.
- **Join** a friend who's hosting, in one click, without asking for their code.

![Friends list](docs/images/friends.png)

There's no account or login. Friends show with their Assetto Corsa online name, and are
remembered on your PC. Invites only reach friends who have AC Host open. Tick **Keep running in
the tray** in the Friends panel so you can be invited even with the window closed.

## How it works

When you press **Start**, AC Host:

1. Downloads [AssettoServer](https://github.com/compujuckel/AssettoServer) v0.0.54 into
   `%LOCALAPPDATA%\AcHost` (the first time only). Nothing is written into your game folder.
2. Links the server to your game's `content` folder, so no cars or tracks are copied.
3. Writes the server config from your choices.
4. Adds a Windows Firewall rule (one permission prompt, the first time).
5. Asks your router to open the ports with UPnP: TCP+UDP `9600` and TCP `8081`.
6. Starts the built-in tunnel and shows your join code.

There are two ways for a friend to reach your server.

**The join code** goes through a built-in tunnel (ZeroTier, built into AC Host; no account and no
install). It finds a direct path between the two PCs when it can, and is relayed when it can't.
That's why it doesn't care about router ports.

![How the join code connects a friend](docs/images/join-code-diagram.svg)

**The internet link** goes straight to your router. It only works if the router let AC Host open the
ports (UPnP) or you forwarded them yourself.

![How the internet link connects a friend](docs/images/internet-link-diagram.svg)

## When friends can't connect

The quickest fix is almost always: **use the join code**. It doesn't depend on ports.

If the router doesn't open the ports, the **Internet** row (under **Other ways to join**) says
**not available** and tells you why:

![Internet link not available](docs/images/host-no-upnp.png)

| What you see | What it means | What to do |
|--------------|---------------|------------|
| Internet: "No UPnP router found" | Your router has UPnP turned off, or doesn't support it | Use the join code. Or turn on UPnP in the router settings. Or forward TCP+UDP `9600` and TCP `8081` to your PC. |
| Internet: "The router refused some ports" | Something else already uses those ports on the router | Use the join code, or free the ports in the router settings |
| Internet: "...is not public (your provider probably uses CGNAT)" | Your internet provider shares one public address between many homes. Links from outside can't reach you. | Use the join code, or a VPN like Radmin VPN |
| Join code: "not available" | The built-in tunnel couldn't start (the reason is shown) | Friends can use the internet or VPN address. Check the log and try Start again. |
| Friend: "A join code looks like 8FDDB-95969" | The code was not copied fully | Copy it again with **Copy code** |
| Friend: "That's this PC's own join code" | You pasted your own code on the host PC | On the host PC, use **Join myself** instead |
| Friend connects, but Content Manager shows the cars or track as missing | The friend doesn't have the same mods | The host shares them with **Share mods** and presses Start again, then the friend presses **Install** in Content Manager. Kunos DLC has to come from Steam. |
| Friend: "Port 8082 is in use, so mods the host shares can't be downloaded" | Another program uses port `8082` on the friend's PC | Close that program and connect again. Joining itself still works. |
| Friend can't join while hosting their own server | Joining uses local ports `9600` and `8081` | Stop the other server first |

The bottom of the window shows the latest message; press **Show log** to see each step. The log opens by itself when
something fails, with the reason in it.

## FAQ

**Do my friends need AC Host?**
For the join code, yes. For the internet link or a VPN address, no: Content Manager is enough.

**Does it change anything in my game folder?**
No. The server lives in `%LOCALAPPDATA%\AcHost` and only links to your `content` folder.

**Why does Windows ask for permission?**
To add a firewall rule so friends can reach the server. It asks once. If you say no, the join code
still works, but friends using the internet link may not get through.

**What happens to my router when I stop?**
**Stop** closes the server and the tunnel, and removes the ports AC Host opened.

**Is my password in the link?**
Yes. Links fill the password in for your friends, so anyone you send a link to can join. It is
also in the **Copy invite** text, for friends who type the address by hand or use the join code
(they type it on the **JOIN** screen).

**What is CGNAT?**
Some internet providers share one public address between many customers. Then nobody outside can
connect to you directly, and the internet link can't work. The join code still works.

**Where do shared mods go on my PC?**
AC Host packs them into `%LOCALAPPDATA%\AcHost\shared` and reuses the zip until the mod changes.
You can delete that folder at any time.

**Is the join code secret?**
Anyone with your code can reach your server while it's running. Set a password if you only want
your friends in.

## Limitations

- Windows only.
- Practice session only (no qualifying or race yet).
- Missing mods are only installed for friends if the host pastes a download link for them
  (**Share mods**). Sharing straight from the host's PC is switched off for now.
- Ports are fixed at `9600` and `8081`.
- The tunnel has not been tested across many different networks yet.
- Invites only reach friends who have AC Host open (window or tray); they are not saved for later.
- Your friends list lives on your PC. A new PC starts with an empty list and a new join code.
- The tunnel runs as a second AcHost.exe, so a crash in it doesn't stop the server. It starts again
  by itself, but friends who joined with the code have to join again.
- If AC Host crashes, the server stops with it, but on routers that only allow permanent UPnP
  mappings the ports stay open until AC Host is started again.

The full list is in [docs/LIMITATIONS.md](docs/LIMITATIONS.md).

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
SHA-256 checksum to a new GitHub release. Every AC Host with automatic updates on then installs it,
so only publish what everyone should get; pre-releases are ignored. When SignPath signing is set up (the
`SIGNPATH_API_TOKEN` secret exists), the exe is signed before it is attached; each release then
waits for the signing request to be approved on SignPath.

## License and code signing

AC Host is [MIT licensed](LICENSE). Bundled components and their licenses are listed in
[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md). How releases are built and signed, and what
AC Host sends over the network, is in the [Code signing policy](CODE_SIGNING_POLICY.md).
