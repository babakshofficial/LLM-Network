# LLM-Network

<img src="docs/llm-network-icon.png" width="152" height="152" alt="LLM-Network icon">

[فارسی](README.fa.md)

LLM-Network checks your public IP country and your computer's time zone against rules you choose, and blocks AI services when either check fails. It runs on Windows, Linux and macOS. **The current version supports Claude only**, including Claude Desktop, Claude Code, and Claude websites.

Based on the original Windows app by Taha Davari.

## Screenshots

<img src="docs/screenshots/en-overview.png" width="265" alt="Overview showing protection, public IP and time zone">
<img src="docs/screenshots/en-location.png" width="265" alt="Location tab with country and time zone controls">

The screenshots show the Linux panel; Windows and macOS have the same three tabs.

## Download

Choose a file from the [latest release](https://github.com/babakshofficial/LLM-Network/releases/latest). Every release includes `SHA256SUMS.txt` for checking downloads.

### Windows

| File | How to use it |
| --- | --- |
| `LLM-Network-<version>-setup-win-x64.exe` | Run the setup wizard to install into Program Files and add a Start menu shortcut. The wizard offers startup at sign-in. |
| `LLM-Network-<version>-portable-win-x64.exe` | Run the EXE directly. This edition needs no installation and creates no startup task. |

Both editions are single-file downloads with the .NET runtime included and target Windows 10 and 11 on x64. Accept the UAC prompt to let LLM-Network apply its Windows protection rules. Click the LLM-Network icon in the notification area to reopen the panel.

### Linux

| File | How to use it |
| --- | --- |
| `llm-network_<version>_amd64.deb`, `_arm64.deb` | Debian, Ubuntu and derivatives: `sudo apt install ./llm-network_<version>_amd64.deb` |
| `llm-network-<version>.x86_64.rpm`, `.aarch64.rpm` | Fedora, RHEL and derivatives: `sudo dnf install ./llm-network-<version>.x86_64.rpm` |
| `llm-network-<version>-linux-x64.tar.gz`, `-arm64` | Other distributions: extract it and run `sudo ./install.sh`. Install ICU, OpenSSL 3, fontconfig, libX11, libICE and libSM first; the script checks for them. |

The package installs the protection service (`llm-networkd`), starts it, and adds **LLM-Network** to the applications menu and to sign-in. Open it from the menu or run `llm-network`; the LLM-Network icon appears in the system tray. On GNOME, the tray needs the AppIndicator extension, which Ubuntu includes; on Fedora install `gnome-shell-extension-appindicator`. Packages are built for x64 and arm64 and tested on Ubuntu 24.04 and Fedora 41.

### macOS

| File | How to use it |
| --- | --- |
| `LLM-Network-<version>-macos-arm64.pkg` | Apple silicon Macs |
| `LLM-Network-<version>-macos-x64.pkg` | Intel Macs |

Open the package and follow the installer. It installs **LLM-Network** in Applications, starts the protection service, and adds the menu-bar app to sign-in; macOS may show a "Background items added" notice. Release packages are unsigned until signing credentials are configured: if macOS refuses to open the package, choose **Open Anyway** in **System Settings → Privacy & Security**. Requires macOS 13 or later.

## Use

- Open **Location** to choose the required country. Selecting a different country loads its default list of time zones.
- Choose an allowed time zone and select **Set time zone** to apply it to the computer and run a fresh check. To customize the list, enter one time zone ID per line and select **Save list**. Windows uses Windows IDs (run `tzutil /l` to list them); Linux and macOS accept either Windows IDs or IANA IDs such as `America/Toronto`.
- Select **Check now** in **Overview** or the tray menu to check immediately. Click the protection control in **Overview** to pause or resume protection.
- Open **Settings** for language, check interval, protection layers and recent activity. The defaults are the United States and a 30-second check interval.

The LLM-Network icon is green when both checks match, red when the blocking condition is met, amber when the IP country is unavailable or a protection operation needs attention, and gray before the first check or while protection is paused.

Settings are saved in:

| System | Settings file |
| --- | --- |
| Windows | `%ProgramData%\LLM-Network\config.json` (if you previously used ClaudeGuard, LLM-Network reads its settings until it saves a new file) |
| Linux | `/etc/llm-network/config.json` |
| macOS | `/Library/Application Support/LLM-Network/config.json` |

On Linux and macOS, the checks and protection run in the background service, and the tray app only shows and changes them. Members of the administrator group (`sudo` or `wheel` on Linux, `admin` on macOS) can change settings and exit; other users see a read-only panel. **Exit** in the tray lifts protection and leaves the service idle; opening the tray again resumes it. To reuse settings from another computer, including Windows, copy its file into place and restart the service (`sudo systemctl restart llm-networkd`, or on macOS `sudo launchctl kickstart -k system/io.github.babakshofficial.llm-network.daemon`); Windows time zone IDs in it keep working. See [privileges](docs/privileges.md) for what runs as root and why.

### Protection and privacy

You can independently enable process closing, firewall rules, hosts entries and browser policies. An IP-country mismatch or a time zone mismatch triggers the enabled layers. **Block if the IP country is unavailable** also triggers them when every location service fails. Rules are lifted when the blocking condition clears or you pause or exit the app. The activity panel reports operations that fail.

| Layer | Windows | Linux | macOS |
| --- | --- | --- | --- |
| Close monitored processes | Yes | Yes (asks them to quit, then forces it after 3 seconds) | Yes |
| Firewall | Windows Firewall, outbound TCP | nftables table `llm_network` (iptables if nftables is missing), every protocol | pf anchor `com.apple/llm-network`, every protocol |
| Hosts file | Yes | Yes (`/etc/hosts`) | Yes (`/etc/hosts`) |
| Browser policy | Chrome and Edge | Chrome, Chromium, Edge and Brave | Chrome and Edge, **experimental**: off until enabled under Settings |

To find the country of the public IP, the app asks these services over HTTPS, moving to the next when one is blocked, rate-limited or unreachable, and starting each check with the one that answered last: Country.is, IPinfo, GeoJS, ipwho.is, IP.SB, ifconfig.co and Cloudflare's trace page. Each of them sees your public IP address. When none answers, the activity panel lists why each failed; click an entry to read all of it. An app or browser using different network routing can have a different public IP. Firewall enforcement uses dynamically resolved addresses, which can be shared with other sites or change over time. [Country.is API](https://country.is/), [IPinfo API](https://ipinfo.io/developers/ipinfo-api)

### Known limitations

- Browsers installed as Flatpaks on Linux do not read the system browser policy; the hosts file and firewall still apply.
- macOS browser policy uses Managed Preferences, which device management (MDM) can overwrite. It stays experimental until verified on each supported macOS version.
- The Windows firewall rule blocks TCP only, so traffic over QUIC (UDP) is not covered by that layer; the hosts layer still applies.
- Time zones are matched through ICU data, which follows real-world changes. British Columbia, for example, stopped changing clocks in November 2026, so newer data no longer counts `America/Vancouver` as Pacific Standard Time. On Linux and macOS, Canada's defaults include `America/Vancouver` for this reason; Windows will follow once its own time zone data changes. Settings saved before this change keep their list, so add the zone by hand if a check reports it outside your rules.

## Uninstall

**Windows:** exit any portable copy, then remove the installed edition from **Settings → Apps**. This removes the installed files, shortcut, startup task and protection rules tracked by LLM-Network. For Portable, choose **Exit** in the tray menu, then delete the EXE. Both editions keep saved preferences in ProgramData. If you upgraded from an older build that wrote untracked Chrome or Edge URLBlocklist values, check those browser policies for leftover Claude entries.

**Linux:** `sudo apt remove llm-network` or `sudo dnf remove llm-network`. Removal stops the service, which lifts every protection rule, and keeps your settings; `sudo apt purge llm-network` also deletes them. For a tarball installation run `sudo ./uninstall.sh` (add `--purge` to delete settings) from the extracted folder.

**macOS:** `sudo "/Library/Application Support/LLM-Network/uninstall.sh"`. It stops the service, lifts every protection rule and removes the app, keeping your settings unless you add `--purge`.

If removal reports that some rules could not be removed, run `sudo llm-networkd --remove-protection` on Linux, or `sudo "/Library/Application Support/LLM-Network/llm-networkd" --remove-protection` on macOS.

## Build and release

Use the .NET 8 SDK; any newer SDK also builds the solution. The solution builds on Windows, Linux and macOS.

```bash
dotnet build LlmNetwork.sln -c Release
dotnet run --project tests/LlmNetwork.Tests -c Release --no-build              # Windows only
dotnet test tests/LlmNetwork.Core.Tests -c Release --no-build
dotnet test tests/LlmNetwork.Platform.Windows.Tests -c Release --no-build
dotnet test tests/LlmNetwork.Platform.Unix.Tests -c Release --no-build         # Linux and macOS only
dotnet test tests/LlmNetwork.Daemon.Tests -c Release --no-build                # Linux and macOS only
dotnet test tests/LlmNetwork.Desktop.Tests -c Release --no-build               # Linux and macOS only
```

To package a release locally:

```bash
./scripts/publish.ps1 -Version 1.2.0                     # Windows, needs Inno Setup 6
./scripts/publish.sh linux 1.2.0 --arch x64              # Linux, needs nfpm
./scripts/publish.sh macos 1.2.0 --arch arm64            # on macOS; signs when APPLE_* variables are set
```

Each script writes its packages and a checksum list to `artifacts/release/<version>/`. The Windows regression checks exercise settings migration, Check Now, error recovery and both UI languages.

The GitHub workflow builds and tests pushes and pull requests on Windows, Linux and macOS. Push a version tag such as `v1.2.0` to build every package, install and remove each native package on its CI runner (checking that every protection rule and file is gone afterwards), and publish them all with one combined `SHA256SUMS.txt` to GitHub Releases. Tags with a suffix such as `v1.2.0-rc.1` create prereleases. A manual run of the workflow builds and tests the packages without publishing. [Release workflow](.github/workflows/release.yml)

See [porting notes](docs/porting-notes.md) for how the code is split between the shared core and each platform.

| Directory | Contents |
| --- | --- |
| `src/LlmNetwork.Core/` | OS-independent check loop, settings, activity log and localization loader |
| `src/LlmNetwork.Core/Services/` | Profiles for supported AI services and websites |
| `src/LlmNetwork.Core/Localization/` | Embedded language catalogs |
| `src/LlmNetwork.Core/Protection/` | Protection layer ordering and the interfaces each platform implements |
| `src/LlmNetwork.Platform.Windows/` | Windows protection and time zone integration |
| `src/LlmNetwork.Platform.Unix/` | Linux protection (nftables or iptables, /etc/hosts, Chromium policies, /proc, timedatectl) and, under `MacOS/`, macOS protection (pf anchor, Managed Preferences, ps, systemsetup) |
| `src/LlmNetwork.Daemon/` | `llm-networkd`, the Linux and macOS background service that runs checks as root and serves trays over a local socket |
| `src/LlmNetwork/Ui/` | Windows Forms and tray controls |
| `src/LlmNetwork.Desktop/` | `llm-network`, the Linux and macOS tray and panel (Avalonia), a client of the background service |
| `tests/LlmNetwork.Tests/` | Windows regression checks |
| `tests/LlmNetwork.Core.Tests/` | Cross-platform tests for the shared core |
| `tests/LlmNetwork.Platform.Windows.Tests/` | netsh, hosts and registry policy behavior checked against fakes |
| `tests/LlmNetwork.Platform.Unix.Tests/` | Linux and macOS adapters checked against a scratch root and recorded commands |
| `tests/LlmNetwork.Daemon.Tests/` | The background service end to end over its socket, including administrator checks |
| `tests/LlmNetwork.Desktop.Tests/` | The Linux and macOS panel logic against a fake service, and the real window rendered headless |
| `scripts/`, `packaging/` | Packaging and install tests; `packaging/linux/` holds the nfpm, systemd and desktop files, `packaging/macos/` the bundle, launchd and installer files |

### Add a language

Copy `src/LlmNetwork.Core/Localization/en.json` to a UTF-8 file such as `de.json` in the same directory. Set `Name` to the language’s name as it should appear in the picker, set `RightToLeft` for its writing direction, and translate the values in `Messages`. Preserve the message keys and placeholders such as `{0}`. Keys ending in `@unix`, `@linux` or `@macos` replace the plain key on those systems, where the Windows wording does not fit. The next build discovers the new language automatically and uses English for any missing keys.

### Add a service

Define a `ServiceProfile` with a display name, DNS/hosts domains, and browser-policy domains, then register it in `ServiceCatalog.Supported`. A desktop or CLI integration can also supply a process-matching strategy. Site-only profiles can omit that strategy. The registered profiles feed the protection layers on every platform and the monitored-services list in the panel.

## License

LLM-Network is released under the [MIT License](LICENSE), with the permission of the original author.
