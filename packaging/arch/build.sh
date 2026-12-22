#!/usr/bin/env bash
# Builds dist/AmericasLauncher-v<version>-x86_64.pkg.tar.zst from the tar.gz that packaging/linux/build.sh made.
# Usage, on Arch: packaging/arch/build.sh 3.5.4
set -euo pipefail
version=${1:?version, e.g. 3.5.4}
root=$(cd "$(dirname "$0")/../.." && pwd)
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT

cp "$root/packaging/arch/PKGBUILD" "$root/LICENSE" "$root/dist/AmericasLauncher-v$version-linux-x64.tar.gz" "$work/"
cp "$root/packaging/linux/americas-launcher.png" "$work/"
sed 's|^Exec=.*|Exec=/usr/bin/americas-launcher|' "$root/packaging/linux/americas-launcher.desktop" > "$work/americas-launcher.desktop"

cd "$work"
# The program is built already, so nothing has to be installed here (-d).
AL_VERSION=$version PKGDEST=$work PKGEXT=.pkg.tar.zst makepkg -df
mv "americas-launcher-$version-1-x86_64.pkg.tar.zst" "$root/dist/AmericasLauncher-v$version-x86_64.pkg.tar.zst"
