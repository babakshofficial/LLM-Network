#!/usr/bin/env bash
# Builds the LLM-Network packages for Linux or macOS. Windows packaging stays in publish.ps1.
#
#   ./scripts/publish.sh linux VERSION [--arch x64|arm64] [--output DIR]
#       .deb and .rpm (needs nfpm on PATH) and a .tar.gz with install.sh, for one architecture.
#   ./scripts/publish.sh macos VERSION [--arch x64|arm64] [--output DIR]
#       A .pkg with the menu-bar app, the service and its launchd jobs (run on macOS).
#       Optional signing: APPLE_APP_IDENTITY, APPLE_INSTALLER_IDENTITY and APPLE_NOTARY_PROFILE
#       (a notarytool keychain profile). Without them the package is unsigned.
#
# Each run also writes SHA256SUMS-<os>-<arch>.txt next to the packages.
set -euo pipefail

usage() { sed -n '2,11p' "$0" | sed 's/^# \{0,1\}//' >&2; exit 64; }

[[ $# -ge 2 ]] || usage
target=$1
version=$2
shift 2
arch=x64
output=""
while [[ $# -gt 0 ]]; do
    case "$1" in
        --arch) arch=${2:?}; shift 2 ;;
        --output) output=${2:?}; shift 2 ;;
        *) usage ;;
    esac
done
[[ $target == linux || $target == macos ]] || usage
[[ $arch == x64 || $arch == arm64 ]] || usage
[[ $version =~ ^[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z]+([.-][0-9A-Za-z]+)*)?$ ]] || { echo "Invalid version: $version" >&2; exit 64; }

repo=$(cd "$(dirname "$0")/.." && pwd)
output=${output:-$repo/artifacts/release/$version}
mkdir -p "$output"
output=$(cd "$output" && pwd)
work=$(mktemp -d "${TMPDIR:-/tmp}/llm-network-publish.XXXXXX")
trap 'rm -rf "$work"' EXIT

publish() { # project rid destination
    dotnet publish "$repo/src/$1/$1.csproj" -c Release -r "$2" --self-contained -o "$3" \
        -p:Version="$version" -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true \
        -p:EnableCompressionInSingleFile=true -p:DebugType=None -p:DebugSymbols=false
}

checksums() { # name files...
    local name=$1; shift
    (cd "$output" && sha256sum "$@" > "$name") 2>/dev/null || (cd "$output" && shasum -a 256 "$@" > "$name")
    echo "$output/$name"
}

linux() {
    command -v nfpm >/dev/null || { echo "nfpm is required: https://nfpm.goreleaser.com/install/" >&2; exit 1; }
    local rid=linux-$arch stage=$work/stage
    publish LlmNetwork.Daemon "$rid" "$work/daemon"
    publish LlmNetwork.Desktop "$rid" "$work/desktop"
    mkdir -p "$stage"
    cp "$work/daemon/llm-networkd" "$work/desktop/llm-network" "$stage/"
    cp "$repo/docs/llm-network-icon.png" "$stage/llm-network.png"

    local package_arch=amd64
    [[ $arch == arm64 ]] && package_arch=arm64
    # nfpm expands variables in fields such as version but not in file paths, so the staging path is filled in here.
    sed "s|\${STAGE}|$stage|g" "$repo/packaging/linux/nfpm.yaml" > "$work/nfpm.yaml"
    local files=() before after
    for packager in deb rpm; do
        before=$(ls "$output")
        (cd "$repo" && VERSION=$version ARCH=$package_arch nfpm package --config "$work/nfpm.yaml" \
            --packager "$packager" --target "$output")
        after=$(comm -13 <(echo "$before") <(ls "$output"))
        [[ -n $after ]] || { echo "nfpm did not create the $packager package" >&2; exit 1; }
        files+=("$after")
    done

    # The tarball mirrors the packages' file layout under root/, with install.sh and uninstall.sh beside it.
    local name=llm-network-$version-linux-$arch
    local tree=$work/$name
    local root=$tree/root
    install -Dm755 "$stage/llm-networkd" "$root/usr/lib/llm-network/llm-networkd"
    install -Dm755 "$stage/llm-network" "$root/usr/lib/llm-network/llm-network"
    for script in postinstall preremove postremove; do
        install -Dm755 "$repo/packaging/linux/$script.sh" "$root/usr/lib/llm-network/$script.sh"
    done
    install -Dm644 "$repo/packaging/linux/llm-networkd.service" "$root/usr/lib/systemd/system/llm-networkd.service"
    install -Dm644 "$repo/packaging/linux/llm-network.desktop" "$root/usr/share/applications/llm-network.desktop"
    install -Dm644 "$repo/packaging/linux/llm-network-autostart.desktop" "$root/etc/xdg/autostart/llm-network.desktop"
    install -Dm644 "$stage/llm-network.png" "$root/usr/share/icons/hicolor/512x512/apps/llm-network.png"
    install -m755 "$repo/packaging/linux/tarball/install.sh" "$repo/packaging/linux/tarball/uninstall.sh" "$tree/"
    install -m644 "$repo/LICENSE" "$tree/"
    tar -C "$work" --owner=0 --group=0 -czf "$output/$name.tar.gz" "$name"
    files+=("$name.tar.gz")

    for file in "${files[@]}"; do echo "$output/$file"; done
    checksums "SHA256SUMS-linux-$arch.txt" "${files[@]}"
}

macos() {
    [[ $(uname -s) == Darwin ]] || { echo "macOS packages need pkgbuild and must be built on macOS." >&2; exit 1; }
    local rid=osx-$arch
    publish LlmNetwork.Daemon "$rid" "$work/daemon"
    publish LlmNetwork.Desktop "$rid" "$work/desktop"

    local payload=$work/payload
    local app=$payload/Applications/LLM-Network.app
    local support="$payload/Library/Application Support/LLM-Network"
    mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources" "$support" "$payload/Library/LaunchDaemons" \
        "$payload/Library/LaunchAgents"
    sed "s/__VERSION__/${version%%-*}/" "$repo/packaging/macos/Info.plist" > "$app/Contents/Info.plist"
    cp "$work/desktop/llm-network" "$app/Contents/MacOS/"
    cp "$repo/LICENSE" "$app/Contents/Resources/"
    cp "$work/daemon/llm-networkd" "$repo/packaging/macos/uninstall.sh" "$support/"
    cp "$repo/packaging/macos/io.github.babakshofficial.llm-network.daemon.plist" "$payload/Library/LaunchDaemons/"
    cp "$repo/packaging/macos/io.github.babakshofficial.llm-network.tray.plist" "$payload/Library/LaunchAgents/"

    # The app icon, from the same artwork as the Windows icon.
    local iconset=$work/llm-network.iconset
    mkdir -p "$iconset"
    for size in 16 32 128 256 512; do
        sips -z $size $size "$repo/docs/llm-network-icon.png" --out "$iconset/icon_${size}x${size}.png" >/dev/null
        sips -z $((size * 2)) $((size * 2)) "$repo/docs/llm-network-icon.png" --out "$iconset/icon_${size}x${size}@2x.png" >/dev/null
    done
    iconutil -c icns "$iconset" -o "$app/Contents/Resources/llm-network.icns"

    if [[ -n ${APPLE_APP_IDENTITY:-} ]]; then
        for binary in "$app/Contents/MacOS/llm-network" "$support/llm-networkd"; do
            codesign --force --timestamp --options runtime --entitlements "$repo/packaging/macos/entitlements.plist" \
                --sign "$APPLE_APP_IDENTITY" "$binary"
        done
        codesign --force --timestamp --options runtime --sign "$APPLE_APP_IDENTITY" "$app"
    fi

    local name=LLM-Network-$version-macos-$arch.pkg
    pkgbuild --root "$payload" --scripts "$repo/packaging/macos/scripts" --identifier io.github.babakshofficial.llm-network \
        --version "${version%%-*}" --install-location / "$work/component.pkg"
    if [[ -n ${APPLE_INSTALLER_IDENTITY:-} ]]; then
        productbuild --package "$work/component.pkg" --sign "$APPLE_INSTALLER_IDENTITY" "$output/$name"
        if [[ -n ${APPLE_NOTARY_PROFILE:-} ]]; then
            xcrun notarytool submit "$output/$name" --keychain-profile "$APPLE_NOTARY_PROFILE" --wait
            xcrun stapler staple "$output/$name"
        fi
    else
        productbuild --package "$work/component.pkg" "$output/$name"
    fi

    echo "$output/$name"
    checksums "SHA256SUMS-macos-$arch.txt" "$name"
}

"$target"
