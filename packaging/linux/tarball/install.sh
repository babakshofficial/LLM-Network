#!/bin/sh
# Installs LLM-Network from the extracted tarball, for distributions without .deb or .rpm support. Run as root.
set -e
here=$(cd "$(dirname "$0")" && pwd)
if [ "$(id -u)" -ne 0 ]; then
    echo "Run this script as root, for example: sudo ./install.sh" >&2
    exit 1
fi
# The .deb and .rpm pull these in; a tarball cannot, so check before installing anything.
missing=""
for library in libicuuc libssl.so.3 libfontconfig libX11.so.6 libICE.so.6 libSM.so.6; do
    ldconfig -p 2>/dev/null | grep -q "$library" || missing="$missing $library"
done
if [ -n "$missing" ]; then
    echo "Missing system libraries:$missing" >&2
    echo "Install them first, for example: ICU (libicu), OpenSSL 3, fontconfig, libX11, libICE and libSM." >&2
    exit 1
fi

cp -R "$here/root/." /
ln -sf /usr/lib/llm-network/llm-networkd /usr/sbin/llm-networkd
ln -sf /usr/lib/llm-network/llm-network /usr/bin/llm-network
sh "$here/root/usr/lib/llm-network/postinstall.sh" configure
echo "LLM-Network installed. Open it from the applications menu or run llm-network."
