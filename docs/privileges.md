# Privileges

Every protection layer changes system-wide state: the firewall, the hosts file, machine browser policies, other users' processes and the system clock's time zone. Each platform therefore runs that work with administrator rights, in the way that platform expects.

## Windows

The whole app runs elevated. Its manifest requests administrator rights, so Windows shows a UAC prompt when it starts; the installer's sign-in task starts it with the highest privileges. Whoever can use the tray icon of that elevated process can change settings, pause protection or exit. Nothing here changed with the Linux and macOS work.

## Linux and macOS

A graphical app should not run as root, and asking for a password on every check would mean a prompt every 30 seconds. The work is therefore split in two:

| Part | Runs as | Started by | Does |
| --- | --- | --- | --- |
| `llm-networkd`, the protection service | root | systemd (`llm-networkd.service`) or launchd (`io.github.babakshofficial.llm-network.daemon`), at boot | Checks the connection, applies and lifts every protection layer, sets the time zone, saves settings |
| `llm-network`, the tray and panel | the signed-in user | the desktop at sign-in, or the user | Shows the service's state and sends it commands |

They talk over a Unix domain socket: `/run/llm-network/ctl.sock` on Linux, `/var/run/llm-network/ctl.sock` on macOS. Any local user may connect and watch the status. The service identifies each connection from the kernel (`SO_PEERCRED` on Linux, `LOCAL_PEERCRED` on macOS), not from anything the client sends, and accepts these commands only from root or members of an administrator group (`sudo` or `wheel` on Linux, `admin` on macOS; checked with `id`, so directory-service accounts count too):

- check now
- save settings (including pausing protection)
- set the time zone
- exit (lift protection and idle) and resume

This matches Windows, where the person at the elevated tray can do the same. Other users see a read-only panel.

The service runs from boot rather than from sign-in, so protection is in place before anyone signs in. That is stricter than Windows, where protection starts with the tray app.

### What the service changes, and how it undoes it

| Layer | Linux | macOS | Removed by |
| --- | --- | --- | --- |
| Firewall | nftables table `inet llm_network`, or iptables/ip6tables chain `LLM-NETWORK` | pf anchor `com.apple/llm-network` and a pf enable reference (`pfctl -E` token) | Deleting the table/chain or flushing the anchor and releasing the token |
| Hosts | Lines between `# >>> LLM-Network` and `# <<< LLM-Network` in `/etc/hosts` | Same, in `/private/etc/hosts` | Removing only those lines |
| Browser policy | `llm-network.json` in the Chrome, Chromium, Edge and Brave managed-policy folders | `URLBlocklist` entries in `/Library/Managed Preferences/com.google.Chrome.plist` and `com.microsoft.Edge.plist` (experimental) | Deleting that file and any folders the service created / removing only the entries the service recorded as its own |
| Processes | Signals matching processes | Same | Nothing to undo |
| Time zone | `timedatectl set-timezone` | `systemsetup -settimezone` | Only when you choose another zone |

Nothing outside these objects is edited: firewalld, ufw, `/etc/pf.conf` and other browser policies are left alone. Before its first hosts edit, the service keeps a copy of the original in `/var/lib/llm-network/hosts.bak` (macOS: `/Library/Application Support/LLM-Network/hosts.bak`).

Protection is lifted when:

1. the blocking condition clears, or protection is paused;
2. a tray chooses **Exit**;
3. the service stops (`systemctl stop`, `launchctl bootout`, shutdown), because it handles SIGTERM by lifting every layer first;
4. the service starts again after a crash, because its first check brings every layer back in line: anything left over that is no longer needed is removed;
5. the package is removed, which stops the service and then runs `llm-networkd --remove-protection` as a safety net.

`llm-networkd --remove-protection` can also be run by hand. It exits with 0 when everything was removed, 1 when something could not be, and 2 when the service is still running (stop it first).

### Trying it without root

`llm-networkd --dry-run [--root DIR]` runs the service as any user. It records system commands instead of running them, and edits a copy of `/etc/hosts` and the other files under `DIR` (a new temporary folder by default). Point a tray at it with `llm-network --socket DIR/run/llm-network/ctl.sock` (on macOS, `DIR/var/run/llm-network/ctl.sock`). A dry run still looks up the public IP country over the network.
