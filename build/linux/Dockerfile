# SPDX-License-Identifier: AGPL-3.0-or-later
# Copyright (C) 2026 Lejiww and Shirmail contributors
#
# Tools that turn the published linux-x64 build into the DEB, RPM, Arch and AppImage packages
# (build/linux/make-linux-packages.sh). Built and run by build/make-packages.py.
FROM debian:trixie-slim

RUN apt-get update \
 && apt-get install -y --no-install-recommends \
      ca-certificates curl dpkg-dev rpm zstd xz-utils libarchive-tools file desktop-file-utils \
 && rm -rf /var/lib/apt/lists/*

# appimagetool (MIT) and the AppImage type 2 runtime (MIT), pinned and checked by SHA-256.
# Only the runtime ends up in the AppImage. appimagetool is unpacked so that it runs without FUSE.
ARG APPIMAGETOOL_URL=https://github.com/AppImage/appimagetool/releases/download/1.9.1/appimagetool-x86_64.AppImage
ARG APPIMAGETOOL_SHA256=ed4ce84f0d9caff66f50bcca6ff6f35aae54ce8135408b3fa33abfc3cb384eb0
ARG RUNTIME_URL=https://github.com/AppImage/type2-runtime/releases/download/20251108/runtime-x86_64
ARG RUNTIME_SHA256=2fca8b443c92510f1483a883f60061ad09b46b978b2631c807cd873a47ec260d
RUN mkdir -p /opt/appimagetool && cd /opt/appimagetool \
 && curl -fsSL --proto '=https' --tlsv1.2 -o appimagetool.AppImage "$APPIMAGETOOL_URL" \
 && echo "$APPIMAGETOOL_SHA256  appimagetool.AppImage" | sha256sum -c - \
 && curl -fsSL --proto '=https' --tlsv1.2 -o runtime-x86_64 "$RUNTIME_URL" \
 && echo "$RUNTIME_SHA256  runtime-x86_64" | sha256sum -c - \
 && chmod 0755 appimagetool.AppImage \
 && ./appimagetool.AppImage --appimage-extract >/dev/null \
 && rm appimagetool.AppImage \
 && ln -s /opt/appimagetool/squashfs-root/AppRun /usr/local/bin/appimagetool

ENV APPIMAGE_EXTRACT_AND_RUN=1 \
    APPIMAGE_RUNTIME=/opt/appimagetool/runtime-x86_64
