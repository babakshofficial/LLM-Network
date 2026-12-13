#!/usr/bin/env bash
# Installs the .deb on this machine, lets the real service run its first checks, then purges it and verifies that
# every protection rule and file is gone. Meant for a disposable CI runner: it changes the system while it runs.
#
#   ./scripts/smoke-linux.sh DIRECTORY   (the directory holding llm-network_*_amd64.deb)
set -euo pipefail
dir=${1:?usage: smoke-linux.sh DIRECTORY}
# apt treats an argument as a file only if it is a path starting with / or ./, so make it absolute.
deb=$(cd "$dir" && pwd)/$(cd "$dir" && ls llm-network_*_amd64.deb)
socket=/run/llm-network/ctl.sock

# Compare files as lines, so a missing final newline is not reported as a change.
same_lines() { diff <(sed -e '$a\' "$1") <(sed -e '$a\' "$2"); }

cp /etc/hosts /tmp/hosts.before
# nftables is only recommended by the package; install it so the primary firewall path is exercised.
sudo apt-get update -q
sudo apt-get install -y -q --no-install-recommends nftables "$deb"

for _ in $(seq 1 30); do
    systemctl is-active --quiet llm-networkd && [ -S "$socket" ] && break
    sleep 1
done
systemctl is-active llm-networkd
[ -S "$socket" ]

# The first check runs shortly after start. A runner's UTC clock is outside the default US zones, so the service is
# expected to block, which gives removal something real to clean up.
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
sudo journalctl -u llm-networkd --no-pager | tail -20
echo "== hosts while installed:"; grep -A3 "LLM-Network" /etc/hosts || echo "(no block)"
echo "== nft while installed:"; sudo nft list table inet llm_network 2>&1 | head -5 || true

sudo apt-get purge -y -q llm-network

failed=0
check() { if "$@"; then echo "ok: ${*}"; else echo "FAILED: ${*}" >&2; failed=1; fi; }
check same_lines /tmp/hosts.before /etc/hosts
check bash -c '! sudo nft list table inet llm_network >/dev/null 2>&1'
check bash -c '! sudo iptables -w -S LLM-NETWORK >/dev/null 2>&1'
check test ! -e /etc/opt/chrome/policies/managed/llm-network.json
check test ! -e /usr/lib/llm-network
check test ! -e /etc/llm-network
check bash -c '! systemctl is-active --quiet llm-networkd'
exit $failed
