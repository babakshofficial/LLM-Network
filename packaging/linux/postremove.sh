#!/bin/sh
# Settings stay in /etc/llm-network after a plain removal, as they do on Windows; purge deletes them and the state.
set -e
case "$1" in
    purge)
        rm -rf /etc/llm-network /var/lib/llm-network
        ;;
esac
if [ -d /run/systemd/system ]; then
    systemctl daemon-reload || true
fi
exit 0
