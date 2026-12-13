#!/bin/sh
# Starts (or, on upgrade, restarts) the protection service. Debian passes "configure"; RPM passes 1 or 2.
set -e
if [ -d /run/systemd/system ]; then
    systemctl daemon-reload || true
    systemctl enable llm-networkd.service || true
    systemctl restart llm-networkd.service || true
fi
exit 0
