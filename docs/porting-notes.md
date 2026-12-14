# Porting notes

How the app was taken from Windows-only to Windows, Linux and macOS, and what to keep in mind when changing it.

## Goal and the Windows contract

Apart from its name, the Windows edition must behave exactly as it did before the port. `tests/LlmNetwork.Tests/Program.cs`, the original Windows regression harness, runs on every push and has changed only by the rename, as have `src/LlmNetwork/Program.cs` and `Ui/MainForm.cs`. Windows keeps:

- `LLM-Network.exe`, elevated through its manifest, with `--background` and `--remove-protection` (exit codes 0/1/2), the `ClaudeGuard-SingleInstance` mutex and `LLM-Network-Show` event;
- `%ProgramData%\LLM-Network\config.json` with its ClaudeGuard fallback;
- the netsh rule `ClaudeGuard-Block` (outbound TCP), hosts markers `# >>> ClaudeGuard`, the HKLM Chrome/Edge `URLBlocklist` values with ownership under `SOFTWARE\ClaudeGuard\BrowserPolicy`;
- the Inno Setup installer and its scheduled task.

The ClaudeGuard identifiers stay so that installs still clean up what the oldest releases wrote. The rename was a clean break: the installer has a new AppId and settings live in a new folder, so releases made under the previous name are neither upgraded nor read.

## Layout

```
LlmNetwork.Core (net8.0, no OS APIs)
  AppConfig/ConfigStore, Checker, Localization, ServiceCatalog, TimeZoneIds
  ProtectionEngine      check loop, settings rules, activity log, status (was inside the Windows TrayApp)
  ProtectionEnforcer    layer order and retry state (was the Windows Enforcer)
  Protection/           the interfaces each platform implements; HostsDocument
  Ipc/                  service protocol and client

LlmNetwork.Platform.Windows (net8.0-windows)   netsh, hosts, registry policy, WMI, tzutil
LlmNetwork.Platform.Unix (net8.0)              shared: /etc/hosts, signals, commands, time zone, layout
  Linux/                                       nftables/iptables, Chromium policy files, /proc
  MacOS/                                       pf anchor, Managed Preferences, ps

LlmNetwork → LLM-Network.exe (WinForms, Windows) the original app; TrayApp is now a thin shell over ProtectionEngine
LlmNetwork.Daemon → llm-networkd (Linux, macOS) ProtectionEngine on one thread + socket server
LlmNetwork.Desktop → llm-network (Linux, macOS) Avalonia tray and panel; PanelModel holds the logic
```

Projects and namespaces are named `LlmNetwork`, because an identifier cannot contain a hyphen. Executables, paths, service IDs and everything users see are named LLM-Network (`llm-network` where lower case is the convention).

## How a check flows

1. A timer (the WinForms timer on Windows, the service's loop elsewhere) calls `ProtectionEngine.CheckNowAsync`: the first check 150 ms after start, then one per interval.
2. `Checker` looks up the IP country (Country.is, then IPinfo) and reads the time zone.
3. `ProtectionEnforcer.ReconcileAsync` brings every layer to the wanted state in a fixed order: hosts off, firewall, hosts on, browser policy, processes. A layer whose update fails is marked unknown and retried on the next check.
4. The engine logs each layer change and raises events; the UI redraws.

The engine is not thread-safe by design: both hosts run it on one thread whose `SynchronizationContext` resumes every await on that thread (the WinForms UI thread; `EngineThread` in the service). Engine tests run the same way (`SingleThread` in the tests).

## Platform interfaces

`ProtectionPlatform` bundles `IFirewallController`, `IHostsFileController`, `IBrowserPolicyController`, `IProcessSource` and `IProcessTerminator`; `ITimeZoneService` and `ICommandRunner` sit beside it. All system commands go through `ICommandRunner`, so `DryRunCommandRunner` can record them instead, and Unix adapters take a `UnixRoot` so tests and `--dry-run` edit a scratch directory instead of `/`.

| Interface | Windows | Linux | macOS |
| --- | --- | --- | --- |
| Firewall | `NetshFirewall` | `NftablesFirewall`, `IptablesFirewall`, `MissingFirewall` | `PfAnchorFirewall` |
| Hosts | `WindowsHostsFile` | `EtcHostsFile` | `EtcHostsFile` (macOS cache flush) |
| Browser policy | `BrowserPolicy` (registry) | `ChromiumPolicyFiles` | `ManagedPreferencesPolicy` (gated by `MacBrowserPolicy`) |
| Processes | `WmiProcessSource`, `WindowsProcessTerminator` | `ProcFsProcessSource`, `SignalTerminator` | `PsProcessSource`, `SignalTerminator` |
| Time zone | `WindowsTimeZone` | `UnixTimeZoneService` (timedatectl) | `UnixTimeZoneService` (systemsetup) |

To add a platform, implement these, add a factory like `LinuxProtection`/`MacProtection`, and give it a `UnixLayout` (or equivalent) for its paths.

## Settings across platforms

`config.json` is the same schema everywhere. Version 2 added `SchemaVersion` and `MacBrowserPolicy`; files without them load as before, and older builds ignore them. Allowed time zones are stored as typed: Windows IDs (the defaults) or IANA IDs. `TimeZoneIds` compares them by reducing IANA IDs to Windows IDs with ICU's CLDR data, so a Linux clock on `America/Toronto` satisfies `Eastern Standard Time`. On Linux and macOS the panel offers each allowed Windows ID as its country's IANA zone.

The builds must keep ICU (never `InvariantGlobalization`): without it IANA IDs cannot be mapped and every time zone check would fail. The Linux packages depend on libicu; macOS ships ICU.

ICU data follows real-world changes and differs between systems. British Columbia's move to permanent UTC−7 in November 2026 means newer data (macOS) no longer maps `America/Vancouver` to Pacific Standard Time while Ubuntu 24.04's still does. Tests therefore avoid zones whose mapping is in flux. On Linux and macOS, `AppConfig.DefaultTimeZones` adds `America/Vancouver` to Canada's defaults, and `TimeZoneIds.ToIana` accepts an IANA ID the system has data for even when ICU gives it no Windows ID. Windows keeps the plain `AppConfig.Countries` list.

## Messages

`Localization` looks up `Key@linux`/`Key@macos`, then `Key@unix`, then `Key`. Windows has no suffixes, so it always reads the plain keys; Linux and macOS replace Windows-specific wording ("Windows Firewall", "Windows time zone") with their own.

## Things that bit during the port

- nftables names cannot contain hyphens, hence `llm_network`; the pf table uses the same name for consistency.
- A pf token from `pfctl -E` does not survive a reboot, so it lives in `/var/run`, which macOS clears at boot.
- A file renamed into `/etc` keeps the temporary file's SELinux label; `EtcHostsFile` runs `restorecon` where SELinux is active.
- `/etc/hosts` is a link on macOS; writes go to the link target.
- .NET's `TimeZoneInfo.Local.Id` can be `localtime` when `/etc/localtime` is a copy rather than a link; the service then asks `timedatectl` or reads `/etc/timezone`.
- `dotnet test` inside `unshare --net` needs the loopback interface brought up first.
- nfpm does not expand variables in file paths, and rpm only removes directories the package declares.
- apt treats an argument as a local file only when it starts with `/` or `./`.
- A tarball installation cannot pull in libicu and the other libraries the packages depend on, so its installer checks for them.

## Open items

- Signing and notarizing macOS packages: the workflow does it when `APPLE_*` secrets are set.
- A native review of the Persian strings added for Linux and macOS.
- Verifying that Chrome and Edge on macOS honor Managed Preferences written this way (`chrome://policy`), on each supported macOS version, before `MacBrowserPolicy` leaves experimental.
