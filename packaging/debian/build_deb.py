#!/usr/bin/env python3
"""
Builds and verifies a standards-compliant Debian (.deb) amd64 package for TurboDM
from the self-contained linux-x64 publish directory without requiring dpkg-deb on Windows.
"""

from __future__ import annotations

import hashlib
import io
import os
import struct
import sys
import tarfile
import time
from pathlib import Path

DEFAULT_VERSION = "1.2.3"
PACKAGE_NAME = "turbodm"
ARCH = "amd64"


def add_tar_dir(tar: tarfile.TarFile, arc_path: str, mtime: int) -> None:
    info = tarfile.TarInfo(name=arc_path.rstrip("/") + "/" if arc_path != "./" else "./")
    info.type = tarfile.DIRTYPE
    info.mode = 0o755
    info.uid = 0
    info.gid = 0
    info.uname = "root"
    info.gname = "root"
    info.mtime = mtime
    tar.addfile(info)


def add_tar_bytes(tar: tarfile.TarFile, arc_path: str, data: bytes, mode: int, mtime: int) -> None:
    info = tarfile.TarInfo(name=arc_path)
    info.type = tarfile.REGTYPE
    info.size = len(data)
    info.mode = mode
    info.uid = 0
    info.gid = 0
    info.uname = "root"
    info.gname = "root"
    info.mtime = mtime
    tar.addfile(info, io.BytesIO(data))


def ensure_parent_dirs(tar: tarfile.TarFile, created: set[str], rel_file_path: str, mtime: int) -> None:
    parts = rel_file_path.split("/")
    for i in range(1, len(parts)):
        d = "/".join(parts[:i])
        if d not in created:
            add_tar_dir(tar, d, mtime)
            created.add(d)


def make_ar_archive(members: list[tuple[str, bytes, int]], mtime: int) -> bytes:
    buf = io.BytesIO()
    buf.write(b"!<arch>\n")
    for name, payload, mode in members:
        if len(name) > 16:
            raise ValueError(f"ar member name too long: {name}")
        header = (
            f"{name:<16}"
            f"{mtime:<12}"
            f"{0:<6}"
            f"{0:<6}"
            f"{oct(mode)[2:]:<8}"
            f"{len(payload):<10}"
            "`\n"
        ).encode("ascii")
        assert len(header) == 60
        buf.write(header)
        buf.write(payload)
        if len(payload) % 2 == 1:
            buf.write(b"\n")
    return buf.getvalue()


def build_deb(repo_root: Path, publish_dir: Path, out_deb: Path, version: str = DEFAULT_VERSION) -> None:
    if not (publish_dir / "TurboDM").is_file():
        raise FileNotFoundError(f"Missing Linux binary in {publish_dir}")

    ext_dir = repo_root / "BrowserExtension"
    icon_128 = ext_dir / "icons" / "icon128.png"
    icon_48 = ext_dir / "icons" / "icon48.png"
    if not ext_dir.is_dir() or not icon_128.is_file():
        raise FileNotFoundError("BrowserExtension or icon assets missing")

    mtime = int(time.time())

    # 1. Build data.tar.gz and track md5sums + installed size
    data_buf = io.BytesIO()
    md5_lines: list[str] = []
    total_size_bytes = 0
    created_dirs: set[str] = {"."}

    with tarfile.open(fileobj=data_buf, mode="w:gz", format=tarfile.USTAR_FORMAT) as tar:
        add_tar_dir(tar, "./", mtime)

        def write_data_file(rel_no_dot: str, payload: bytes, mode: int) -> None:
            nonlocal total_size_bytes
            arc = f"./{rel_no_dot}"
            ensure_parent_dirs(tar, created_dirs, arc, mtime)
            add_tar_bytes(tar, arc, payload, mode, mtime)
            digest = hashlib.md5(payload).hexdigest()
            md5_lines.append(f"{digest}  {rel_no_dot}")
            total_size_bytes += len(payload)

        # Published application files -> /usr/lib/turbodm/
        for path in sorted(publish_dir.rglob("*")):
            if not path.is_file():
                continue
            if path.suffix.lower() in {".pdb", ".dbg"}:
                continue
            rel = path.relative_to(publish_dir).as_posix()
            payload = path.read_bytes()
            is_exec = rel == "TurboDM" or rel.endswith(".so") or ".so." in rel
            write_data_file(f"usr/lib/turbodm/{rel}", payload, 0o755 if is_exec else 0o644)

        # Launcher script -> /usr/bin/turbodm
        launcher = b"#!/bin/sh\nexec /usr/lib/turbodm/TurboDM \"$@\"\n"
        write_data_file("usr/bin/turbodm", launcher, 0o755)

        # Desktop entry -> /usr/share/applications/turbodm.desktop
        desktop_entry = (
            "[Desktop Entry]\n"
            "Version=1.0\n"
            "Type=Application\n"
            "Name=TurboDM\n"
            "GenericName=Download Manager\n"
            "Comment=Gelişmiş çoklu bağlantılı indirme yöneticisi\n"
            "Exec=/usr/bin/turbodm %U\n"
            "Icon=turbodm\n"
            "Terminal=false\n"
            "Categories=Network;FileTransfer;\n"
            "Keywords=download;idm;video;youtube;hls;\n"
            "StartupWMClass=TurboDM\n"
        ).encode("utf-8")
        write_data_file("usr/share/applications/turbodm.desktop", desktop_entry, 0o644)

        # Icons
        write_data_file("usr/share/icons/hicolor/128x128/apps/turbodm.png", icon_128.read_bytes(), 0o644)
        if icon_48.is_file():
            write_data_file("usr/share/icons/hicolor/48x48/apps/turbodm.png", icon_48.read_bytes(), 0o644)

        # Browser extension -> /usr/share/turbodm/TarayiciEklentisi/
        for path in sorted(ext_dir.rglob("*")):
            if not path.is_file():
                continue
            rel = path.relative_to(ext_dir).as_posix()
            write_data_file(f"usr/share/turbodm/TarayiciEklentisi/{rel}", path.read_bytes(), 0o644)

    data_tar_gz = data_buf.getvalue()
    installed_kb = max(1, (total_size_bytes + 1023) // 1024)

    # 2. Build control.tar.gz
    control_text = (
        f"Package: {PACKAGE_NAME}\n"
        f"Version: {version}\n"
        "Section: net\n"
        "Priority: optional\n"
        f"Architecture: {ARCH}\n"
        "Maintainer: SaidNurs <said.1960.53.53.gemini@gmail.com>\n"
        f"Installed-Size: {installed_kb}\n"
        "Depends: libc6 (>= 2.31), libgcc-s1, libstdc++6, libx11-6, libice6, libsm6, libfontconfig1, "
        "libicu76 | libicu74 | libicu72 | libicu70 | libicu67\n"
        "Recommends: yt-dlp, ffmpeg, nodejs, xdg-utils\n"
        "Homepage: https://github.com/said19605353gemini-cell/TurboDM\n"
        "Description: TurboDM - IDM benzeri gelismis indirme yoneticisi\n"
        " Coklu baglantili dinamik parca bolme, HLS (.m3u8) akis indirme,\n"
        " YouTube ve video siteleri destegi, zamanlayici, toplu indirme ve\n"
        " Chrome/Edge/Chromium tarayici eklentisi iceren masaustu uygulamasi.\n"
    ).encode("utf-8")

    postinst = (
        "#!/bin/sh\n"
        "set -e\n"
        "if command -v update-desktop-database >/dev/null 2>&1; then\n"
        "    update-desktop-database -q /usr/share/applications || true\n"
        "fi\n"
        "if command -v gtk-update-icon-cache >/dev/null 2>&1; then\n"
        "    gtk-update-icon-cache -q -t -f /usr/share/icons/hicolor || true\n"
        "fi\n"
        "exit 0\n"
    ).encode("utf-8")

    postrm = (
        "#!/bin/sh\n"
        "set -e\n"
        "if command -v update-desktop-database >/dev/null 2>&1; then\n"
        "    update-desktop-database -q /usr/share/applications || true\n"
        "fi\n"
        "if command -v gtk-update-icon-cache >/dev/null 2>&1; then\n"
        "    gtk-update-icon-cache -q -t -f /usr/share/icons/hicolor || true\n"
        "fi\n"
        "exit 0\n"
    ).encode("utf-8")

    md5sums_bytes = ("\n".join(md5_lines) + "\n").encode("utf-8")

    ctrl_buf = io.BytesIO()
    with tarfile.open(fileobj=ctrl_buf, mode="w:gz", format=tarfile.USTAR_FORMAT) as tar:
        add_tar_dir(tar, "./", mtime)
        add_tar_bytes(tar, "./control", control_text, 0o644, mtime)
        add_tar_bytes(tar, "./md5sums", md5sums_bytes, 0o644, mtime)
        add_tar_bytes(tar, "./postinst", postinst, 0o755, mtime)
        add_tar_bytes(tar, "./postrm", postrm, 0o755, mtime)
    control_tar_gz = ctrl_buf.getvalue()

    # 3. Assemble ar archive (.deb)
    deb_bytes = make_ar_archive(
        [
            ("debian-binary", b"2.0\n", 0o100644),
            ("control.tar.gz", control_tar_gz, 0o100644),
            ("data.tar.gz", data_tar_gz, 0o100644),
        ],
        mtime,
    )
    out_deb.write_bytes(deb_bytes)


def verify_deb(deb_path: Path) -> None:
    raw = deb_path.read_bytes()
    assert raw[:8] == b"!<arch>\n", "Invalid ar magic"

    pos = 8
    members: dict[str, bytes] = {}
    order: list[str] = []
    while pos < len(raw):
        hdr = raw[pos : pos + 60]
        assert len(hdr) == 60 and hdr[58:60] == b"`\n", f"Corrupt ar header at {pos}"
        name = hdr[:16].decode("ascii").strip().rstrip("/")
        size = int(hdr[48:58].decode("ascii").strip())
        pos += 60
        payload = raw[pos : pos + size]
        assert len(payload) == size, f"Truncated payload for {name}"
        members[name] = payload
        order.append(name)
        pos += size
        if size % 2 == 1:
            pos += 1

    assert order == ["debian-binary", "control.tar.gz", "data.tar.gz"], f"Unexpected order: {order}"
    assert members["debian-binary"] == b"2.0\n", "Invalid debian-binary"

    # Inspect control.tar.gz
    ctrl_files: dict[str, tuple[int, bytes]] = {}
    with tarfile.open(fileobj=io.BytesIO(members["control.tar.gz"]), mode="r:gz") as tar:
        for m in tar.getmembers():
            if m.isfile():
                ctrl_files[m.name] = (m.mode, tar.extractfile(m).read())

    for req in ["./control", "./md5sums", "./postinst", "./postrm"]:
        assert req in ctrl_files, f"Missing control file {req}"
    assert ctrl_files["./postinst"][0] & 0o777 == 0o755, "postinst must be 0755"
    assert ctrl_files["./postrm"][0] & 0o777 == 0o755, "postrm must be 0755"
    assert b"\r\n" not in ctrl_files["./control"][1], "CRLF found in control"
    assert b"\r\n" not in ctrl_files["./postinst"][1], "CRLF found in postinst"

    # Inspect data.tar.gz and verify md5sums + ELF x86-64 binary
    data_files: dict[str, tuple[int, bytes]] = {}
    with tarfile.open(fileobj=io.BytesIO(members["data.tar.gz"]), mode="r:gz") as tar:
        for m in tar.getmembers():
            if m.isfile():
                data_files[m.name] = (m.mode, tar.extractfile(m).read())

    for must in [
        "./usr/bin/turbodm",
        "./usr/lib/turbodm/TurboDM",
        "./usr/share/applications/turbodm.desktop",
        "./usr/share/icons/hicolor/128x128/apps/turbodm.png",
        "./usr/share/turbodm/TarayiciEklentisi/manifest.json",
    ]:
        assert must in data_files, f"Missing data file {must}"

    assert data_files["./usr/bin/turbodm"][0] & 0o777 == 0o755, "/usr/bin/turbodm must be 0755"
    elf_mode, elf_bytes = data_files["./usr/lib/turbodm/TurboDM"]
    assert elf_mode & 0o777 == 0o755, "/usr/lib/turbodm/TurboDM must be 0755"
    assert elf_bytes[:4] == b"\x7fELF" and elf_bytes[4] == 2 and elf_bytes[5] == 1, "Not 64-bit LE ELF"
    e_machine = struct.unpack("<H", elf_bytes[18:20])[0]
    assert e_machine == 0x3E, f"Expected x86-64 ELF (0x3E), got {hex(e_machine)}"

    # Verify every md5sum matches data_files
    md5_text = ctrl_files["./md5sums"][1].decode("utf-8").strip().splitlines()
    assert len(md5_text) == len(data_files), "md5sums count mismatch"
    for line in md5_text:
        expected_hex, rel_path = line.split("  ", 1)
        actual_hex = hashlib.md5(data_files[f"./{rel_path}"][1]).hexdigest()
        assert expected_hex == actual_hex, f"MD5 mismatch for {rel_path}"

    print(
        f"VERIFIED {deb_path.name}: {len(raw) / (1024*1024):.2f} MB | "
        f"{len(data_files)} files | ELF64 x86-64 OK | md5sums OK"
    )


def main() -> int:
    raw_ver = os.environ.get("TURBODM_VERSION", DEFAULT_VERSION).strip()
    if len(sys.argv) >= 2 and sys.argv[1].strip():
        raw_ver = sys.argv[1].strip()
    version = raw_ver.lstrip("vV") or DEFAULT_VERSION

    repo_root = Path(__file__).resolve().parents[2]
    publish_dir = repo_root / "dist-linux-x64"
    out_deb = repo_root / f"{PACKAGE_NAME}_{version}_{ARCH}.deb"
    build_deb(repo_root, publish_dir, out_deb, version=version)
    verify_deb(out_deb)
    return 0


if __name__ == "__main__":
    sys.exit(main())
