#!/bin/sh
# SPDX-License-Identifier: AGPL-3.0-or-later
# Removes Shirmail for the current user. Local data is kept unless --purge is given.
set -eu
prefix="${XDG_DATA_HOME:-$HOME/.local/share}"
rm -rf "$HOME/.local/opt/shirmail"
rm -f "$prefix/applications/shirmail.desktop" "$prefix/icons/hicolor/256x256/apps/shirmail.png" "$HOME/.local/bin/shirmail"
if [ "${1:-}" = "--purge" ]; then
  rm -rf "${XDG_CONFIG_HOME:-$HOME/.config}/Shirmail"
  command -v secret-tool >/dev/null 2>&1 && secret-tool clear application shirmail 2>/dev/null || true
  echo "Local data and saved passwords removed. Messages on your mail servers are not affected."
else
  echo "Shirmail removed. Local data kept in ${XDG_CONFIG_HOME:-$HOME/.config}/Shirmail (use --purge to delete it)."
fi
