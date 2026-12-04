# SPDX-License-Identifier: AGPL-3.0-or-later
# Copyright (C) 2026 Lejiww and Shirmail contributors
"""Writes THIRD-PARTY-NOTICES.txt for the packages: every component shipped with Shirmail, its version, its
licence and the licence text, as the licences ask (MIT: the copyright and permission notice; Apache-2.0: a copy
of the licence). Read from the packages restored for Shirmail.App (dotnet list --include-transitive), their
.nuspec and licence files in the local NuGet cache, the fonts and the editor's own notices.

Usage: python build/third-party-notices.py OUTPUT_FILE
"""

import json
import re
import subprocess
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
NUGET = Path.home() / ".nuget" / "packages"

# Build-time packages that are not part of what is shipped.
NOT_SHIPPED = {"Microsoft.NET.ILLink.Tasks", "Avalonia.BuildServices"}

MIT = """Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated
documentation files (the "Software"), to deal in the Software without restriction, including without limitation the
rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and to permit
persons to whom the Software is furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all copies or substantial portions of the
Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE
WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR
COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR
OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE."""


def packages() -> list[tuple[str, str]]:
    output = subprocess.run(
        ["dotnet", "list", str(ROOT / "src" / "Shirmail.App" / "Shirmail.App.csproj"), "package", "--include-transitive", "--format", "json"],
        check=True, capture_output=True, text=True, encoding="utf-8").stdout
    found = set()
    for project in json.loads(output)["projects"]:
        for framework in project.get("frameworks", []):
            for kind in ("topLevelPackages", "transitivePackages"):
                for package in framework.get(kind, []):
                    if package["id"] not in NOT_SHIPPED:
                        found.add((package["id"], package["resolvedVersion"]))
    return sorted(found, key=lambda p: p[0].lower())


def nuspec(folder: Path) -> str:
    files = list(folder.glob("*.nuspec"))
    return files[0].read_text(encoding="utf-8-sig") if files else ""


def tag(text: str, name: str) -> str:
    match = re.search(rf"<{name}[^>]*>([^<]*)</{name}>", text)
    return match.group(1).strip() if match else ""


def licence_file(folder: Path, spec: str) -> str:
    declared = re.search(r'<license type="file">([^<]+)</license>', spec)
    candidates = [folder / declared.group(1)] if declared else []
    candidates += sorted(p for p in folder.iterdir() if re.match(r"(?i)licen[cs]e(\.(txt|md))?$", p.name))
    for candidate in candidates:
        if candidate.is_file():
            return candidate.read_text(encoding="utf-8", errors="replace").strip()
    return ""


def section(title: str, body: str) -> str:
    return f"{'=' * 100}\n{title}\n{'=' * 100}\n\n{body.strip()}\n\n"


def main() -> None:
    if len(sys.argv) != 2:
        sys.exit(__doc__)

    apache_needed = False
    parts = [
        "Shirmail includes the following third-party components. Each is the property of its authors and is used\n"
        "under the licence named below. Shirmail itself is licensed under the GNU AGPL v3 or later (LICENSE, NOTICE).\n\n"
    ]
    for package_id, package_version in packages():
        folder = NUGET / package_id.lower() / package_version.lower()
        spec = nuspec(folder) if folder.is_dir() else ""
        expression = re.search(r'<license type="expression">([^<]+)</license>', spec)
        licence = expression.group(1) if expression else "see licence text"
        authors = tag(spec, "authors")
        copyright_line = tag(spec, "copyright") or (f"Copyright (c) {authors}" if authors else "")
        project = tag(spec, "projectUrl")
        text = licence_file(folder, spec) if folder.is_dir() else ""
        kept = ROOT / "build" / "licenses" / f"{package_id}-LICENSE.txt"
        if not text and kept.is_file():
            # The package carries no licence file: the one of its repository, at the commit it was built from.
            text = kept.read_text(encoding="utf-8").strip()
        if not text and licence == "MIT":
            text = f"{copyright_line}\n\n{MIT}" if copyright_line else MIT
        if not text and licence == "Apache-2.0":
            text = f"{copyright_line}\n\nLicensed under the Apache License, Version 2.0 (full text at the end of this file)."
        if licence == "Apache-2.0":
            apache_needed = True
        header = f"{package_id} {package_version} — {licence}" + (f"\n{project}" if project else "")
        parts.append(section(header, text or f"{copyright_line}\nLicence: {licence}"))

    fonts = ROOT / "src" / "Shirmail.Desktop" / "Assets" / "Fonts" / "FontAwesome-LICENSE.txt"
    parts.append(section("Font Awesome Free — SIL OFL 1.1 (fonts), CC BY 4.0 (icons), MIT (code)", fonts.read_text(encoding="utf-8")))
    parts.append(section("Inter typeface (in Avalonia.Fonts.Inter) — SIL Open Font License 1.1",
                         "Copyright (c) 2016 The Inter Project Authors (https://github.com/rsms/inter).\n"
                         "Licensed under the SIL Open Font License, Version 1.1: https://openfontlicense.org"))
    editor = ROOT / "src" / "Shirmail.Desktop" / "editor" / "THIRD-PARTY-LICENSES.txt"
    parts.append(section("Formatted editor (TipTap, ProseMirror and their dependencies, bundled in editor.js)", editor.read_text(encoding="utf-8")))
    parts.append(section("SQLite — public domain", "The SQLite library is in the public domain (https://sqlite.org/copyright.html)."))
    if apache_needed:
        parts.append(section("Apache License, Version 2.0", (ROOT / "build" / "licenses" / "Apache-2.0.txt").read_text(encoding="utf-8")))

    Path(sys.argv[1]).write_text("".join(parts), encoding="utf-8", newline="\n")


if __name__ == "__main__":
    main()
