#!/bin/sh
# On removal (Debian "remove", RPM 0), stop the service, which lifts every protection layer, then make sure nothing
# is left behind. Upgrades (Debian "upgrade", RPM 1) keep the service running; postinstall restarts it.
set -e
case "$1" in
    remove|deconfigure|0)
        if [ -d /run/systemd/system ]; then
            systemctl disable --now llm-networkd.service || true
        fi
        if ! /usr/lib/llm-network/llm-networkd --remove-protection; then
            echo "llm-network: some protection rules could not be removed; run 'sudo llm-networkd --remove-protection' before reinstalling, or remove them by hand." >&2
        fi
        ;;
esac
exit 0
