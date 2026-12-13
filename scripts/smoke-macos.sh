#!/usr/bin/env bash
# Installs the .pkg on this Mac, lets the real service run its first checks, then uninstalls it and verifies that
# every protection rule and file is gone. Meant for a disposable CI runner: it changes the system while it runs.
#
#   ./scripts/smoke-macos.sh DIRECTORY [arm64|x64]   (the directory holding LLM-Network-*-macos-<arch>.pkg)
set -euo pipefail
dir=${1:?usage: smoke-macos.sh DIRECTORY [arm64|x64]}
arch=${2:-arm64}
pkg=$(ls "$dir"/LLM-Network-*-macos-"$arch".pkg)
label=io.github.babakshofficial.llm-network.daemon
socket=/var/run/llm-network/ctl.sock
support="/Library/Application Support/LLM-Network"

same_lines() { diff <(sed -e '$a\' "$1") <(sed -e '$a\' "$2"); }

cp /etc/hosts /tmp/hosts.before
sudo installer -pkg "$pkg" -target /

for _ in $(seq 1 30); do
    sudo launchctl print "system/$label" 2>/dev/null | grep -q "state = running" && [ -S "$socket" ] && break
    sleep 1
done
sudo launchctl print "system/$label" | grep -E "state =|pid ="
[ -S "$socket" ]

sleep 20
sudo python3 - "$socket" <<'PY'
import json, socket, sys
s = socket.socket(socket.AF_UNIX); s.connect(sys.argv[1]); f = s.makefile("rw")
f.write(json.dumps({"id": 1, "command": "state"}) + "\n"); f.flush()
state = json.loads(f.readline())["state"]
print("status:", state["statusKey"], "| running:", state["running"], "| can modify:", state["canModify"])
print("last check:", state["last"])
for entry in state["activity"]:
    print(" ", entry["key"], entry["arguments"])
assert state["running"] and state["canModify"], "the service should run and accept root"
PY
sudo tail -20 /Library/Logs/LLM-Network/llm-networkd.log
echo "== hosts while installed:"; grep -A3 "LLM-Network" /etc/hosts || echo "(no block)"
echo "== pf anchor while installed:"; sudo pfctl -a com.apple/llm-network -s rules 2>/dev/null || true

sudo "$support/uninstall.sh" --purge

failed=0
check() { if "$@"; then echo "ok: ${*}"; else echo "FAILED: ${*}" >&2; failed=1; fi; }
check same_lines /tmp/hosts.before /etc/hosts
check bash -c "! sudo pfctl -a com.apple/llm-network -s rules 2>/dev/null | grep -q block"
check bash -c "! sudo launchctl print system/$label >/dev/null 2>&1"
check test ! -e /Applications/LLM-Network.app
check test ! -e "$support"
check test ! -e "/Library/LaunchDaemons/$label.plist"
check test ! -e "/Library/Managed Preferences/com.google.Chrome.plist"
exit $failed
