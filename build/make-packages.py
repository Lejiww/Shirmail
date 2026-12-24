# SPDX-License-Identifier: AGPL-3.0-or-later
# Copyright (C) 2026 Lejiww and Shirmail contributors
"""Builds the Shirmail packages of one version on this computer (no CI):

  artifacts/release/<version>/
    Shirmail-<version>-win-x64.zip            portable Windows build
    Shirmail-Setup-<version>-win-x64.exe      per-user installer (when Inno Setup 6 is installed)
    Shirmail-<version>-linux-x64.tar.gz       shirmail/{app/, install.sh, uninstall.sh, shirmail.desktop, shirmail.png}
    Shirmail-<version>-linux-x64.deb          Debian, Ubuntu
    Shirmail-<version>-linux-x64.rpm          Fedora, openSUSE, RHEL
    Shirmail-<version>-linux-x64.pkg.tar.zst  Arch Linux (pacman -U)
    Shirmail-<version>-linux-x64.AppImage     any Linux distribution
    Shirmail-<version>-osx-arm64.zip          Shirmail.app
    Shirmail-<version>-osx-x64.zip            Shirmail.app
    Shirmail-<version>-android.apk            Android app (arm64), signed with the release key
    SHA256SUMS.txt
    aur/PKGBUILD                              build/linux/arch/PKGBUILD for this release (AUR, not a release file)

Every package carries a one-line "package-kind" file next to the executable, read by the in-app updater to know
how Shirmail was installed: zip, tarball, deb, rpm, arch, appimage or macos (none in the Windows installer).

The DEB, RPM, Arch and AppImage packages are built in a Docker container (build/linux/Dockerfile and
make-linux-packages.sh). Without Docker they are skipped with a message, and the tar.gz is still made.

Archives are written here with the Unix permissions they need (executables 0755), so that the Linux and macOS
packages can be made from Windows. Usage: python build/make-packages.py [--only win-x64,android,...] [--iscc PATH]

The Android package needs the .NET Android workload (dotnet workload install android) and the release key: a
keystore whose alias is "shirmail", and its password in a text file, given by SHIRMAIL_ANDROID_KEYSTORE and
SHIRMAIL_ANDROID_KEYSTORE_PASS (default: ~/.shirmail-signing/shirmail-release.jks and .pass). Every version must be
signed with the same key, or Android refuses it as an update.
"""

import argparse
import hashlib
import io
import os
import re
import shutil
import subprocess
import sys
import tarfile
import zipfile
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
RIDS = ["win-x64", "linux-x64", "osx-arm64", "osx-x64", "android"]
SIGNING = Path.home() / ".shirmail-signing"
ISCC_PLACES = [
    Path(os.environ.get("ProgramFiles(x86)", r"C:\Program Files (x86)")) / "Inno Setup 6" / "ISCC.exe",
    Path(os.environ.get("ProgramFiles", r"C:\Program Files")) / "Inno Setup 6" / "ISCC.exe",
    Path(os.environ.get("LOCALAPPDATA", "")) / "Programs" / "Inno Setup 6" / "ISCC.exe",
]
EXECUTABLE = 0o755
REGULAR = 0o644
PACKAGER_DOCKERFILE = ROOT / "build" / "linux" / "Dockerfile"


def package_kind(kind: str) -> bytes:
    """Content of the package-kind marker file, read by the updater."""
    return (kind + "\n").encode("ascii")


def version() -> str:
    props = (ROOT / "Directory.Build.props").read_text(encoding="utf-8")
    match = re.search(r"<Version>([^<]+)</Version>", props)
    if not match:
        sys.exit("No <Version> in Directory.Build.props")
    return match.group(1).strip()


def publish(rid: str) -> Path:
    out = ROOT / "artifacts" / "publish" / rid
    if out.exists():
        shutil.rmtree(out)
    command = ["dotnet", "publish", str(ROOT / "src" / "Shirmail.App"), "-c", "Release", "-r", rid,
               "--self-contained", "true", "-o", str(out), "-nologo", "-v", "quiet"]
    print("publish", rid, flush=True)
    subprocess.run(command, check=True)
    # The licences of every component shipped, next to the executable (and so in every package).
    subprocess.run([sys.executable, str(ROOT / "build" / "third-party-notices.py"), str(out / "THIRD-PARTY-NOTICES.txt")], check=True)
    return out


def is_executable(rid: str, name: str) -> bool:
    if rid.startswith("win"):
        return False
    return name == "Shirmail" or name.endswith(".so") or name.endswith(".dylib") or "." not in name


def add_tree_tar(tar: tarfile.TarFile, source: Path, prefix: str, rid: str) -> None:
    for path in sorted(source.rglob("*")):
        if path.is_dir():
            continue
        relative = path.relative_to(source).as_posix()
        add_file_tar(tar, path.read_bytes(), f"{prefix}/{relative}", EXECUTABLE if is_executable(rid, path.name) else REGULAR)


def add_file_tar(tar: tarfile.TarFile, data: bytes, name: str, mode: int) -> None:
    info = tarfile.TarInfo(name)
    info.size = len(data)
    info.mode = mode
    info.mtime = 0
    tar.addfile(info, io.BytesIO(data))


def add_file_zip(archive: zipfile.ZipFile, data: bytes, name: str, mode: int) -> None:
    info = zipfile.ZipInfo(name, date_time=(2026, 1, 1, 0, 0, 0))
    info.create_system = 3  # Unix: the permissions below are read by unzip and the macOS Archive Utility
    info.external_attr = (0o100000 | mode) << 16
    info.compress_type = zipfile.ZIP_DEFLATED
    archive.writestr(info, data)


def windows(published: Path, release: Path, ver: str, iscc: Path | None) -> list[Path]:
    made = []
    portable = release / f"Shirmail-{ver}-win-x64.zip"
    with zipfile.ZipFile(portable, "w", zipfile.ZIP_DEFLATED) as archive:
        for path in sorted(published.rglob("*")):
            if path.is_file():
                archive.write(path, f"Shirmail/{path.relative_to(published).as_posix()}")
        archive.write(ROOT / "LICENSE", "Shirmail/LICENSE")
        archive.write(ROOT / "NOTICE", "Shirmail/NOTICE")
        marker = zipfile.ZipInfo("Shirmail/package-kind", date_time=(2026, 1, 1, 0, 0, 0))
        marker.compress_type = zipfile.ZIP_DEFLATED
        archive.writestr(marker, package_kind("zip"))
    made.append(portable)
    if iscc is None:
        print("Inno Setup 6 not found: no Windows installer (portable zip only).")
        return made

    installers = ROOT / "artifacts" / "installers"
    installers.mkdir(parents=True, exist_ok=True)
    subprocess.run([str(iscc), "/Q", f"/DAppVersion={ver}", f"/DSourceDir={published}", str(ROOT / "build" / "windows" / "shirmail.iss")], check=True)
    setup = installers / f"Shirmail-Setup-{ver}-win-x64.exe"
    shutil.copy2(setup, release / setup.name)
    made.append(release / setup.name)
    return made


def linux(published: Path, release: Path, ver: str) -> Path:
    target = release / f"Shirmail-{ver}-linux-x64.tar.gz"
    linux_dir = ROOT / "build" / "linux"
    with tarfile.open(target, "w:gz") as tar:
        add_tree_tar(tar, published, "shirmail/app", "linux-x64")
        add_file_tar(tar, package_kind("tarball"), "shirmail/app/package-kind", REGULAR)
        for script in ("install.sh", "uninstall.sh"):
            add_file_tar(tar, (linux_dir / script).read_bytes().replace(b"\r\n", b"\n"), f"shirmail/{script}", EXECUTABLE)
        add_file_tar(tar, (linux_dir / "shirmail.desktop").read_bytes().replace(b"\r\n", b"\n"), "shirmail/shirmail.desktop", REGULAR)
        add_file_tar(tar, (ROOT / "src" / "Shirmail.Desktop" / "Assets" / "Icons" / "shirmail-256.png").read_bytes(), "shirmail/shirmail.png", REGULAR)
        add_file_tar(tar, (ROOT / "LICENSE").read_bytes(), "shirmail/LICENSE", REGULAR)
        add_file_tar(tar, (ROOT / "NOTICE").read_bytes(), "shirmail/NOTICE", REGULAR)
    return target


def docker_ready() -> bool:
    if shutil.which("docker") is None:
        return False
    result = subprocess.run(["docker", "info"], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    return result.returncode == 0


def linux_packages(published: Path, release: Path, ver: str) -> list[Path]:
    """The DEB, RPM, Arch and AppImage packages, made in a container by build/linux/make-linux-packages.sh."""
    base = f"Shirmail-{ver}-linux-x64"
    made = [release / f"{base}.{suffix}" for suffix in ("deb", "rpm", "pkg.tar.zst", "AppImage")]
    for stale in made:  # never listed in SHA256SUMS next to a tarball they were not made from
        stale.unlink(missing_ok=True)
    if not docker_ready():
        print("Docker is not available: no DEB, RPM, Arch or AppImage package (tar.gz only). "
              "Start Docker and run again with --only linux-x64.")
        return []
    dockerfile = PACKAGER_DOCKERFILE.read_bytes().replace(b"\r\n", b"\n")
    image = f"shirmail-linux-packager:{hashlib.sha256(dockerfile).hexdigest()[:12]}"
    known = subprocess.run(["docker", "image", "inspect", image], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    if known.returncode != 0:
        print("build", image, flush=True)
        subprocess.run(["docker", "build", "-q", "-t", image, "-"], input=dockerfile, check=True, stdout=subprocess.DEVNULL)
    command = ["docker", "run", "--rm",
               "--mount", f"type=bind,source={ROOT},target=/src,readonly",
               "--mount", f"type=bind,source={release},target=/out"]
    if hasattr(os, "getuid"):
        command += ["-e", f"HOST_UID={os.getuid()}", "-e", f"HOST_GID={os.getgid()}"]
    command += [image, "bash", "/src/build/linux/make-linux-packages.sh", ver,
                "/src/" + published.relative_to(ROOT).as_posix(), "/src", "/out"]
    print("linux packages", flush=True)
    subprocess.run(command, check=True)
    return made


def aur_pkgbuild(tarball: Path, release: Path, ver: str) -> Path:
    """build/linux/arch/PKGBUILD with this version and the checksum of its tarball (outside the release files)."""
    template = (ROOT / "build" / "linux" / "arch" / "PKGBUILD").read_text(encoding="utf-8").replace("\r\n", "\n")
    digest = hashlib.sha256(tarball.read_bytes()).hexdigest()
    target = release / "aur" / "PKGBUILD"
    target.parent.mkdir(exist_ok=True)
    target.write_text(template.replace("@VERSION@", ver).replace("@SHA256@", digest), encoding="utf-8", newline="\n")
    return target


def icns() -> bytes:
    from PIL import Image  # Pillow writes the macOS icon set from the official logo

    source = Image.open(ROOT / "build" / "shirmail-logo-icon.png").convert("RGBA")
    buffer = io.BytesIO()
    source.resize((1024, 1024), Image.LANCZOS).save(buffer, format="ICNS")
    return buffer.getvalue()


def macos(published: Path, release: Path, ver: str, rid: str, icon: bytes) -> Path:
    target = release / f"Shirmail-{ver}-{rid}.zip"
    plist = (ROOT / "build" / "macos" / "Info.plist").read_text(encoding="utf-8").replace("@VERSION@", ver).replace("\r\n", "\n")
    with zipfile.ZipFile(target, "w") as archive:
        for path in sorted(published.rglob("*")):
            if path.is_file():
                relative = path.relative_to(published).as_posix()
                add_file_zip(archive, path.read_bytes(), f"Shirmail.app/Contents/MacOS/{relative}", EXECUTABLE if is_executable(rid, path.name) else REGULAR)
        add_file_zip(archive, plist.encode("utf-8"), "Shirmail.app/Contents/Info.plist", REGULAR)
        add_file_zip(archive, b"APPL????", "Shirmail.app/Contents/PkgInfo", REGULAR)
        add_file_zip(archive, icon, "Shirmail.app/Contents/Resources/shirmail.icns", REGULAR)
        add_file_zip(archive, (ROOT / "LICENSE").read_bytes(), "Shirmail.app/Contents/Resources/LICENSE", REGULAR)
        add_file_zip(archive, (ROOT / "NOTICE").read_bytes(), "Shirmail.app/Contents/Resources/NOTICE", REGULAR)
        add_file_zip(archive, package_kind("macos"), "Shirmail.app/Contents/MacOS/package-kind", REGULAR)
    return target


def android(release: Path, ver: str) -> Path:
    keystore = Path(os.environ.get("SHIRMAIL_ANDROID_KEYSTORE", SIGNING / "shirmail-release.jks"))
    password = Path(os.environ.get("SHIRMAIL_ANDROID_KEYSTORE_PASS", SIGNING / "shirmail-release.pass"))
    if not keystore.is_file() or not password.is_file():
        sys.exit(f"Android release key not found: {keystore} and {password}")
    out = ROOT / "artifacts" / "publish" / "android"
    if out.exists():
        shutil.rmtree(out)
    # A signed APK left by an earlier build counts as up to date: it is always signed again, with this key.
    for stale in (ROOT / "src" / "Shirmail.Android" / "bin" / "Release").rglob("*-Signed.apk*"):
        stale.unlink()
    # Built over an earlier build, the APK loses the files the Java libraries bring beside their code: always from nothing.
    shutil.rmtree(ROOT / "src" / "Shirmail.Android" / "obj" / "Release", ignore_errors=True)
    print("publish android", flush=True)
    subprocess.run(["dotnet", "publish", str(ROOT / "src" / "Shirmail.Android"), "-c", "Release", "-r", "android-arm64",
                    "-o", str(out), "-nologo", "-v", "quiet",
                    "-p:AndroidKeyStore=true", f"-p:AndroidSigningKeyStore={keystore}",
                    "-p:AndroidSigningKeyAlias=shirmail",
                    # The password reaches the signing tool through the environment, never on a command line.
                    "-p:AndroidSigningStorePass=env:SHIRMAIL_ANDROID_SIGNING", "-p:AndroidSigningKeyPass=env:SHIRMAIL_ANDROID_SIGNING"],
                   check=True, env={**os.environ, "SHIRMAIL_ANDROID_SIGNING": password.read_text(encoding="utf-8").strip()})
    signed = next(out.glob("*-Signed.apk"), None)
    if signed is None:
        sys.exit(f"No signed APK in {out}")
    with zipfile.ZipFile(signed) as apk:
        if "META-INF/MANIFEST.MF" not in apk.namelist():
            sys.exit(f"The APK was not signed: {signed}")
        if not any(name.startswith("META-INF/services/") for name in apk.namelist()):
            sys.exit(f"The APK lacks the services of its Java libraries: {signed}")
    target = release / f"Shirmail-{ver}-android.apk"
    shutil.copy2(signed, target)
    return target


def checksums(release: Path) -> Path:
    lines = []
    for path in sorted(release.iterdir()):
        if path.name == "SHA256SUMS.txt" or not path.is_file():
            continue
        digest = hashlib.sha256(path.read_bytes()).hexdigest()
        lines.append(f"{digest}  {path.name}")
    target = release / "SHA256SUMS.txt"
    target.write_text("\n".join(lines) + "\n", encoding="utf-8", newline="\n")
    return target


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--only", help="comma-separated runtime identifiers (default: all)")
    parser.add_argument("--iscc", help="path of Inno Setup's ISCC.exe (default: looked for)")
    args = parser.parse_args()
    rids = args.only.split(",") if args.only else RIDS
    unknown = [r for r in rids if r not in RIDS]
    if unknown:
        sys.exit(f"Unknown runtime identifier: {', '.join(unknown)}")

    ver = version()
    release = ROOT / "artifacts" / "release" / ver
    release.mkdir(parents=True, exist_ok=True)
    iscc = Path(args.iscc) if args.iscc else next((p for p in ISCC_PLACES if p.is_file()), None)
    icon = icns() if any(r.startswith("osx") for r in rids) else b""
    for rid in rids:
        if rid == "android":
            path = android(release, ver)
            print(f"  {path.name}  {path.stat().st_size / 1_048_576:.1f} MB")
            continue
        published = publish(rid)
        if rid == "win-x64":
            made = windows(published, release, ver, iscc)
        elif rid == "linux-x64":
            tarball = linux(published, release, ver)
            made = [tarball] + linux_packages(published, release, ver)
            print(f"  {aur_pkgbuild(tarball, release, ver).relative_to(release).as_posix()}")
        else:
            made = [macos(published, release, ver, rid, icon)]
        for path in made:
            print(f"  {path.name}  {path.stat().st_size / 1_048_576:.1f} MB")

    print("  " + checksums(release).name)
    print(f"Packages in {release}")


if __name__ == "__main__":
    main()
