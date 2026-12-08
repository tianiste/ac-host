# Known limitations

What the project does not do yet, or does only approximately. Add every new known
limitation when it is found; remove it when it is fixed.

| Limitation | Effect for the user | Why / blocked on | Since |
|------------|---------------------|------------------|-------|
| Not tested with friends on other networks | UPnP, CGNAT and VPN paths are unproven in real use | Needs a test session with real friends | 2026-12-08 |
| Password is not in the invite link | Friends have to type the password | Content Manager encrypts passwords in links; not implemented | 2026-12-08 |
| No automatic download of missing mod cars or tracks | Friends must already have the same mods | Needs `cm_content/content.json` with download URLs | 2026-12-08 |
| No public IP shown when UPnP fails | People who forward ports by hand must look up their IP themselves | Would need an external IP lookup service | 2026-12-08 |
| Practice session only | No qualifying or race sessions | v1 scope | 2026-12-08 |
| If AC Host crashes, the server keeps running and the router ports stay open | Ports stay busy until the next Host (which stops the old server) | No job object or crash cleanup yet | 2026-12-08 |
| Windows only | | WPF | 2026-12-08 |
