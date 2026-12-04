# SPDX-License-Identifier: AGPL-3.0-or-later
# Copyright (C) 2026 Lejiww and Shirmail contributors
"""Generates the Shirmail application icons from the official logo (build/shirmail-logo-icon.png).

Usage: python build/make-icon.py [output dir]   (default: src/Shirmail.Desktop/Assets/Icons)
Requires Pillow. Produces shirmail.ico (16-256 px), shirmail-256.png, shirmail-1024.png.
"""
import sys
from pathlib import Path

from PIL import Image

ROOT = Path(__file__).resolve().parent.parent
SOURCE = ROOT / "build" / "shirmail-logo-icon.png"
ICO_SIZES = [(16, 16), (24, 24), (32, 32), (48, 48), (64, 64), (128, 128), (256, 256)]


def main() -> None:
    out = Path(sys.argv[1]) if len(sys.argv) > 1 else ROOT / "src" / "Shirmail.Desktop" / "Assets" / "Icons"
    out.mkdir(parents=True, exist_ok=True)
    logo = Image.open(SOURCE).convert("RGBA")
    logo.resize((1024, 1024), Image.LANCZOS).save(out / "shirmail-1024.png", optimize=True)
    icon = logo.resize((256, 256), Image.LANCZOS)
    icon.save(out / "shirmail-256.png", optimize=True)
    icon.save(out / "shirmail.ico", sizes=ICO_SIZES)


if __name__ == "__main__":
    main()
