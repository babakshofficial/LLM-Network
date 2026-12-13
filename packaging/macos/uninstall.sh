#!/bin/sh
# Removes LLM-Network. Stopping the service lifts its protection rules first. Settings in
# /Library/Application Support/LLM-Network/config.json stay unless --purge is given.
# Run with: sudo "/Library/Application Support/LLM-Network/uninstall.sh"
set -e
if [ "$(id -u)" -ne 0 ]; then
    echo "Run with sudo." >&2
    exit 1
fi
DAEMON=io.github.babakshofficial.llm-network.daemon
TRAY=io.github.babakshofficial.llm-network.tray
SUPPORT="/Library/Application Support/LLM-Network"

launchctl bootout "system/$DAEMON" 2>/dev/null || true
for uid in $(ps -axo uid=,comm= | awk '$2 ~ /LLM-Network.app\/Contents\/MacOS\/llm-network$/ { print $1 }' | sort -u); do
    launchctl bootout "gui/$uid/$TRAY" 2>/dev/null || true
done
pkill -x llm-network 2>/dev/null || true
if ! "$SUPPORT/llm-networkd" --remove-protection; then
    echo "Some protection rules could not be removed; run: sudo \"$SUPPORT/llm-networkd\" --remove-protection" >&2
fi

rm -f "/Library/LaunchDaemons/$DAEMON.plist" "/Library/LaunchAgents/$TRAY.plist"
rm -rf /Applications/LLM-Network.app /Library/Logs/LLM-Network
if [ "${1:-}" = "--purge" ]; then
    rm -rf "$SUPPORT"
elif [ -d "$SUPPORT" ]; then
    find "$SUPPORT" -mindepth 1 -maxdepth 1 ! -name config.json -exec rm -rf {} +
fi
pkgutil --forget io.github.babakshofficial.llm-network >/dev/null 2>&1 || true
echo "LLM-Network removed."
