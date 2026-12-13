#!/bin/bash
# SPDX-License-Identifier: AGPL-3.0-or-later
# Copyright (C) 2026 Lejiww and Shirmail contributors
#
# Builds the system packages of Shirmail from the published linux-x64 build:
#   Shirmail-<version>-linux-x64.deb          Debian, Ubuntu
#   Shirmail-<version>-linux-x64.rpm          Fedora, openSUSE, RHEL
#   Shirmail-<version>-linux-x64.pkg.tar.zst  Arch Linux (pacman -U)
#   Shirmail-<version>-linux-x64.AppImage     any distribution
# Runs in the image of build/linux/Dockerfile (see build/make-packages.py).
#
# Usage: make-linux-packages.sh <version> <published folder> <source root> <output folder>
set -euo pipefail

if [ $# -ne 4 ]; then
  echo "usage: $0 <version> <published folder> <source root> <output folder>" >&2
  exit 2
fi
version=$1
published=$2
source_root=$3
out=$4

linux_dir="$source_root/build/linux"
icon="$source_root/src/Shirmail.Desktop/Assets/Icons/shirmail-256.png"
maintainer='Lejiww <200924567+Lejiww@users.noreply.github.com>'
homepage='https://github.com/Lejiww/Shirmail'
summary='Free and open source email client'
description='Shirmail is a free and open source email client for IMAP and SMTP accounts, with a local cache, offline work, search, calendars and contacts. It needs no account of its own and sends no telemetry.'
base="Shirmail-$version-linux-x64"

work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT

for required in "$published/Shirmail" "$icon" "$linux_dir/shirmail.desktop" "$source_root/LICENSE" "$source_root/NOTICE"; do
  [ -f "$required" ] || { echo "missing: $required" >&2; exit 1; }
done
mkdir -p "$out"
rm -f "$out/$base.deb" "$out/$base.rpm" "$out/$base.pkg.tar.zst" "$out/$base.AppImage"

# The published build, with Unix permissions, and the package-kind marker read by the updater.
stage_app() {
  local target=$1 kind=$2
  mkdir -p "$target"
  cp -R "$published/." "$target/"
  find "$target" -type d -exec chmod 0755 {} +
  find "$target" -type f -exec chmod 0644 {} +
  find "$target" -type f \( -name Shirmail -o -name '*.so' -o ! -name '*.*' \) -exec chmod 0755 {} +
  printf '%s\n' "$kind" > "$target/package-kind"
  chmod 0644 "$target/package-kind"
}

desktop_entry() {
  sed -e 's/\r$//' -e "s|@BINDIR@|$1|" "$linux_dir/shirmail.desktop"
}

# The tree shared by the system packages: /opt/shirmail, /usr/bin/shirmail, menu entry, icon, licences.
system_tree() {
  local root=$1 kind=$2
  stage_app "$root/opt/shirmail" "$kind"
  install -d -m 0755 "$root/usr/bin" "$root/usr/share/applications" "$root/usr/share/icons/hicolor/256x256/apps"
  ln -s /opt/shirmail/Shirmail "$root/usr/bin/shirmail"
  desktop_entry /opt/shirmail > "$root/usr/share/applications/shirmail.desktop"
  chmod 0644 "$root/usr/share/applications/shirmail.desktop"
  install -m 0644 "$icon" "$root/usr/share/icons/hicolor/256x256/apps/shirmail.png"
  if [ "$kind" = deb ]; then
    install -d -m 0755 "$root/usr/share/doc/shirmail"
    {
      echo 'Format: https://www.debian.org/doc/packaging-manuals/copyright-format/1.0/'
      echo 'Upstream-Name: Shirmail'
      echo "Upstream-Contact: $maintainer"
      echo "Source: $homepage"
      echo 'Comment: The licences of the bundled components are in /opt/shirmail/THIRD-PARTY-NOTICES.txt.'
      echo
      echo 'Files: *'
      echo 'Copyright: 2026 Lejiww and Shirmail contributors'
      echo 'License: AGPL-3.0-or-later'
      sed -e 's/\r$//' -e 's/^[[:space:]]*$/./' -e 's/^/ /' "$source_root/NOTICE"
      echo ' .'
      sed -e 's/\r$//' -e 's/^[[:space:]]*$/./' -e 's/^/ /' "$source_root/LICENSE"
    } > "$root/usr/share/doc/shirmail/copyright"
    chmod 0644 "$root/usr/share/doc/shirmail/copyright"
  else
    install -d -m 0755 "$root/usr/share/licenses/shirmail"
    sed -e 's/\r$//' "$source_root/LICENSE" > "$root/usr/share/licenses/shirmail/LICENSE"
    sed -e 's/\r$//' "$source_root/NOTICE" > "$root/usr/share/licenses/shirmail/NOTICE"
    chmod 0644 "$root/usr/share/licenses/shirmail/LICENSE" "$root/usr/share/licenses/shirmail/NOTICE"
  fi
  desktop-file-validate "$root/usr/share/applications/shirmail.desktop"
}

# Refreshes the menu and icon caches when the tools are there; never fails.
refresh_caches='if command -v update-desktop-database >/dev/null 2>&1; then update-desktop-database -q /usr/share/applications || true; fi
if command -v gtk-update-icon-cache >/dev/null 2>&1; then gtk-update-icon-cache -q -t -f /usr/share/icons/hicolor || true; fi
exit 0'

# Versions: a pre-release suffix ("0.2.0-beta.1") sorts before the release in every package manager.
deb_version=${version//-/\~}
rpm_version=${version//-/\~}
arch_version=${version//-/}

build_deb() {
  local root="$work/deb"
  system_tree "$root" deb
  install -d -m 0755 "$root/DEBIAN"
  local size
  size=$(du -sk --exclude=DEBIAN "$root" | cut -f1)
  cat > "$root/DEBIAN/control" <<EOF
Package: shirmail
Version: $deb_version
Architecture: amd64
Maintainer: $maintainer
Installed-Size: $size
Depends: libc6 (>= 2.27), libgcc-s1, libstdc++6, libicu78 | libicu77 | libicu76 | libicu74 | libicu72 | libicu70, libssl3t64 | libssl3, libfontconfig1, libx11-6, libice6, libsm6
Recommends: libsecret-tools, libwebkit2gtk-4.1-0, libnotify-bin
Section: mail
Priority: optional
Homepage: $homepage
Description: $summary
 $description
EOF
  for script in postinst postrm; do
    printf '#!/bin/sh\nset -e\n%s\n' "$refresh_caches" > "$root/DEBIAN/$script"
    chmod 0755 "$root/DEBIAN/$script"
  done
  dpkg-deb --root-owner-group -Zxz --build "$root" "$out/$base.deb" >/dev/null
  rm -rf "$root"
}

build_rpm() {
  local stage="$work/rpm-stage" top="$work/rpmbuild"
  system_tree "$stage" rpm
  mkdir -p "$top/SPECS"
  sed -e 's/\r$//' \
      -e "s|@RPM_VERSION@|$rpm_version|" \
      -e "s|@SUMMARY@|$summary|" \
      -e "s|@HOMEPAGE@|$homepage|" \
      -e "s|@MAINTAINER@|$maintainer|" \
      -e "s|@DESCRIPTION@|$description|" \
      -e "s|@STAGE@|$stage|" \
      "$linux_dir/shirmail.spec.in" > "$top/SPECS/shirmail.spec"
  rpmbuild -bb --quiet --target x86_64 \
    --define "_topdir $top" \
    --define '_build_id_links none' \
    --define '_binary_payload w19T.zstdio' \
    "$top/SPECS/shirmail.spec"
  cp "$top/RPMS/x86_64/shirmail-$rpm_version-1.x86_64.rpm" "$out/$base.rpm"
  rm -rf "$stage" "$top"
}

# Same layout as makepkg: .PKGINFO, a gzipped .MTREE, then the files, compressed with zstd.
build_arch() {
  local root="$work/arch"
  system_tree "$root" arch
  local size
  size=$(du -sb "$root" | cut -f1)
  cat > "$root/.PKGINFO" <<EOF
pkgname = shirmail
pkgbase = shirmail
xdata = pkgtype=pkg
pkgver = $arch_version-1
pkgdesc = $summary
url = $homepage
builddate = ${SOURCE_DATE_EPOCH:-$(date +%s)}
packager = $maintainer
size = $size
arch = x86_64
license = AGPL-3.0-or-later
depend = glibc
depend = gcc-libs
depend = icu
depend = openssl
depend = fontconfig
depend = libx11
depend = libice
depend = libsm
optdepend = libsecret: save account passwords (secret-tool)
optdepend = webkit2gtk-4.1: rich text editor
optdepend = libnotify: desktop notifications (notify-send)
EOF
  (
    cd "$root"
    shopt -s dotglob globstar
    export LC_COLLATE=C LANG=C
    printf '%s\0' **/* \
      | bsdtar -cnf - --format=mtree \
          --options='!all,use-set,type,uid,gid,mode,time,size,md5,sha256,link' \
          --null --files-from - --exclude .MTREE \
      | gzip -c -f -n > .MTREE
    printf '%s\0' **/* \
      | bsdtar --no-fflags -cnf - --null --files-from - \
      | zstd -q -c -T0 -19 - > "$out/$base.pkg.tar.zst"
  )
  rm -rf "$root"
}

build_appimage() {
  local appdir="$work/Shirmail.AppDir"
  stage_app "$appdir/opt/shirmail" appimage
  cat > "$appdir/AppRun" <<'EOF'
#!/bin/sh
here=$(dirname "$(readlink -f "$0")")
exec "$here/opt/shirmail/Shirmail" "$@"
EOF
  chmod 0755 "$appdir/AppRun"
  desktop_entry /opt/shirmail | sed -e 's|^Exec=.*|Exec=Shirmail|' > "$appdir/shirmail.desktop"
  desktop-file-validate "$appdir/shirmail.desktop"
  install -m 0644 "$icon" "$appdir/shirmail.png"
  ln -s shirmail.png "$appdir/.DirIcon"
  install -d -m 0755 "$appdir/usr/share/licenses/shirmail"
  sed -e 's/\r$//' "$source_root/LICENSE" > "$appdir/usr/share/licenses/shirmail/LICENSE"
  sed -e 's/\r$//' "$source_root/NOTICE" > "$appdir/usr/share/licenses/shirmail/NOTICE"
  local log
  if ! log=$(ARCH=x86_64 appimagetool --no-appstream --runtime-file "$APPIMAGE_RUNTIME" "$appdir" "$work/$base.AppImage" 2>&1); then
    echo "$log" >&2
    exit 1
  fi
  install -m 0755 "$work/$base.AppImage" "$out/$base.AppImage"
  rm -rf "$appdir" "$work/$base.AppImage"
}

echo "deb";      build_deb
echo "rpm";      build_rpm
echo "arch";     build_arch
echo "appimage"; build_appimage

if [ -n "${HOST_UID:-}" ]; then
  chown "$HOST_UID:${HOST_GID:-$HOST_UID}" "$out/$base.deb" "$out/$base.rpm" "$out/$base.pkg.tar.zst" "$out/$base.AppImage"
fi
