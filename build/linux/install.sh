#!/bin/sh
# SPDX-License-Identifier: AGPL-3.0-or-later
# Installs Shirmail for the current user (no root): ~/.local/opt/shirmail
set -eu
here=$(cd "$(dirname "$0")" && pwd)
prefix="${XDG_DATA_HOME:-$HOME/.local/share}"
target="$HOME/.local/opt/shirmail"
mkdir -p "$target" "$prefix/applications" "$prefix/icons/hicolor/256x256/apps" "$HOME/.local/bin"
cp -R "$here/app/." "$target/"
chmod +x "$target/Shirmail"
sed "s|@BINDIR@|$target|" "$here/shirmail.desktop" > "$prefix/applications/shirmail.desktop"
cp "$here/shirmail.png" "$prefix/icons/hicolor/256x256/apps/shirmail.png"
ln -sf "$target/Shirmail" "$HOME/.local/bin/shirmail"
command -v update-desktop-database >/dev/null 2>&1 && update-desktop-database "$prefix/applications" || true
if ! command -v secret-tool >/dev/null 2>&1; then
  echo "Note: 'secret-tool' (libsecret-tools) is required to save account passwords securely." >&2
  echo "      Debian/Ubuntu: sudo apt install libsecret-tools   Fedora: sudo dnf install libsecret" >&2
fi
echo "Shirmail installed in $target. Start it from your applications menu or with 'shirmail'."
