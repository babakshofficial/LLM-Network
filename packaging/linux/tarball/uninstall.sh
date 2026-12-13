#!/bin/sh
# Removes a tarball installation. Settings stay in /etc/llm-network unless --purge is given. Run as root.
set -e
if [ "$(id -u)" -ne 0 ]; then
    echo "Run this script as root, for example: sudo ./uninstall.sh" >&2
    exit 1
fi
sh /usr/lib/llm-network/preremove.sh remove
rm -f /usr/sbin/llm-networkd /usr/bin/llm-network /usr/lib/systemd/system/llm-networkd.service \
    /usr/share/applications/llm-network.desktop /etc/xdg/autostart/llm-network.desktop \
    /usr/share/icons/hicolor/512x512/apps/llm-network.png
mode=remove
[ "${1:-}" = "--purge" ] && mode=purge
postremove=/usr/lib/llm-network/postremove.sh
cp "$postremove" /tmp/llm-network-postremove.sh
rm -rf /usr/lib/llm-network
sh /tmp/llm-network-postremove.sh "$mode"
rm -f /tmp/llm-network-postremove.sh
echo "LLM-Network removed."
