#!/usr/bin/env bash
# Installs or updates Americas Launcher on Linux:
#
#   curl -fsSL https://raw.githubusercontent.com/FabioPlunser/AmericasLauncher-linux/main/install.sh | bash
#
# Arch Linux and its relatives get a pacman package (asks for the sudo password). Everything else gets the AppImage in
# ~/.local/bin with a menu entry, without sudo. Options go after "bash -s --":
#   --appimage         the AppImage on Arch too
#   --version v3.5.4   that release instead of the newest
#   --uninstall        removes the launcher; your settings, saves and games stay
set -euo pipefail

main() {
  local repo=FabioPlunser/AmericasLauncher-linux
  local mode='' tag=''
  while [ $# -gt 0 ]; do
    case $1 in
      --appimage) mode=appimage ;;
      --version) tag=${2:?--version needs a release, for example v3.5.4}; shift ;;
      --uninstall) uninstall; return ;;
      *) die "unknown option $1 (there are --appimage, --version <tag> and --uninstall)" ;;
    esac
    shift
  done

  [ "$(uname -s)" = Linux ] || die "this script is for Linux. The Windows download is on https://github.com/$repo/releases/latest"
  [ "$(uname -m)" = x86_64 ] || die "there are only builds for x86_64, and this is $(uname -m)."
  [ "$(id -u)" != 0 ] || [ -n "${AL_ALLOW_ROOT:-}" ] || die "run it as your own user, without sudo. It asks for the password itself if it needs one."
  command -v curl >/dev/null || die "curl is missing."
  if [ -z "$mode" ]; then
    # SteamOS has pacman, but its system is read-only.
    if command -v pacman >/dev/null && ! grep -qi '^ID=steamos' /etc/os-release; then mode=pacman; else mode=appimage; fi
  fi

  if [ -z "$tag" ]; then
    # The page redirects to /releases/tag/<tag>.
    tag=$(curl -fsSLI -o /dev/null -w '%{url_effective}' "https://github.com/$repo/releases/latest") || die "GitHub could not be reached."
    case $tag in */releases/tag/*) tag=${tag##*/} ;; *) die "https://github.com/$repo has no release yet." ;; esac
  fi
  [[ $tag == v* ]] || tag=v$tag
  [[ $tag =~ ^v[0-9.]+$ ]] || die "$tag is not a release."

  local file
  if [ "$mode" = pacman ]; then file=AmericasLauncher-$tag-x86_64.pkg.tar.zst; else file=AmericasLauncher-$tag-linux-x64.AppImage; fi
  work=$(mktemp -d)
  trap 'rm -rf "$work"' EXIT
  say "Downloading $file"
  local base=https://github.com/$repo/releases/download/$tag
  curl -fL --progress-bar -o "$work/$file" "$base/$file" || die "the download failed: $base/$file"
  curl -fsSL -o "$work/SHA256SUMS" "$base/SHA256SUMS" || die "the checksums could not be downloaded."
  (cd "$work" && grep -F "  $file" SHA256SUMS | sha256sum --check --status -) || die "$file does not match its checksum. Nothing was installed."

  if [ "$mode" = pacman ]; then
    local sudo=sudo
    [ "$(id -u)" != 0 ] || sudo=
    chmod 755 "$work"
    $sudo pacman -U --noconfirm --needed "$work/$file"
    say "Installed Americas Launcher $tag. Start it from the menu or with: americas-launcher"
    say "To update, run this command again."
  else
    install_appimage "$work/$file"
    say "Installed Americas Launcher $tag. Start it from the menu or with: $bin"
    say "It updates itself."
    command -v fusermount3 >/dev/null || command -v fusermount >/dev/null ||
      say "FUSE is missing, and AppImages need it: install the package fuse3 (or fuse) if the launcher does not start."
  fi
}

data=${XDG_DATA_HOME:-$HOME/.local/share}
bin=$HOME/.local/bin/americas-launcher
entry=$data/applications/americas-launcher.desktop
icon=$data/icons/hicolor/256x256/apps/americas-launcher.png

install_appimage() {
  mkdir -p "$(dirname "$bin")" "$(dirname "$entry")" "$(dirname "$icon")"
  chmod +x "$1"
  (cd "$work" && "$1" --appimage-extract americas-launcher.png >/dev/null 2>&1) || true
  [ ! -f "$work/squashfs-root/americas-launcher.png" ] || cp "$work/squashfs-root/americas-launcher.png" "$icon"
  # Renamed into place, so that a launcher that is running keeps its old file.
  cp "$1" "$bin.new"
  mv -f "$bin.new" "$bin"
  cat > "$entry" <<EOF
[Desktop Entry]
Type=Application
Name=Americas Launcher
Comment=Install, build and launch the community runners
Exec="$bin"
Icon=americas-launcher
Categories=Game;
Terminal=false
StartupWMClass=AmericasLauncher
EOF
  refresh_menu
}

uninstall() {
  if command -v pacman >/dev/null && pacman -Qq americas-launcher >/dev/null 2>&1; then
    sudo pacman -R --noconfirm americas-launcher
  fi
  rm -f "$bin" "$entry" "$icon"
  refresh_menu
  say "Removed. Your settings, saves and runners are still in $data/AmericasLauncher."
}

refresh_menu() {
  if command -v update-desktop-database >/dev/null; then update-desktop-database -q "$data/applications" 2>/dev/null || true; fi
}

say() { printf '%s\n' "$*"; }
die() { printf 'Error: %s\n' "$*" >&2; exit 1; }

# Everything is in functions, so a download that stops half way runs nothing.
main "$@"
