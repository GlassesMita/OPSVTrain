#!/usr/bin/env python3
"""Inspect, rename and stage a local NOFS voicebank.

The CLI edits UTF-8 metadata in a new NOFS. All sidecars are user-managed.
It never changes registration records, editor binaries or a signed SVPK.
"""

from __future__ import annotations

import argparse
import hashlib
import io
import os
import re
import struct
import sys
import tempfile
import zipfile
from pathlib import Path


MAGIC = 0xF580
FORMAT_VERSION = 10
CONTROL = 0x1000
TEXT_RECORD = 1
LIMIT = 512 * 1024 * 1024
TEXT_FIELDS = (b".name", b".vendor", b".version", b".language", b".phoneset", b".multi")


class FormatError(ValueError):
    pass


def read_voice(path: Path) -> bytes:
    if path.stat().st_size > LIMIT:
        raise FormatError(f"{path}: file exceeds 512 MiB")
    data = path.read_bytes()
    if not data.startswith(b"SVPK"):
        return data

    if len(data) < 8:
        raise FormatError(f"{path}: truncated SVPK")
    start = 8 + struct.unpack_from("<I", data, 4)[0]
    if start >= len(data):
        raise FormatError(f"{path}: invalid SVPK payload offset")
    with zipfile.ZipFile(io.BytesIO(data[start:])) as archive:
        if archive.namelist().count("voice.nofs") != 1:
            raise FormatError(f"{path}: SVPK must contain one voice.nofs")
        entry = archive.getinfo("voice.nofs")
        if entry.file_size > LIMIT:
            raise FormatError(f"{path}: voice.nofs exceeds 512 MiB")
        return archive.read(entry)


def parse_voice(data: bytes) -> dict:
    if len(data) < 28:
        raise FormatError("NOFS is too short")
    magic, version = struct.unpack_from("<II", data, 0)
    if magic != MAGIC or version != FORMAT_VERSION:
        raise FormatError("unsupported NOFS container")
    declared = struct.unpack_from("<Q", data, 8)[0]
    if declared not in (0, len(data)):
        raise FormatError("NOFS length mismatch")

    blocks = []
    pos = 16
    while pos < len(data):
        if pos + 12 > len(data):
            raise FormatError("truncated NOFS block")
        size = struct.unpack_from("<I", data, pos)[0]
        if size < 12 or pos + size > len(data):
            raise FormatError("invalid NOFS block size")
        if struct.unpack_from("<I", data, pos + size - 4)[0] != size:
            raise FormatError("NOFS block trailer mismatch")
        kind = struct.unpack_from("<H", data, pos + 4)[0]
        raw = data[pos : pos + size]
        block = {"pos": pos, "size": size, "kind": kind, "raw": raw}
        if kind == TEXT_RECORD:
            key_size = struct.unpack_from("<H", data, pos + 6)[0]
            if key_size > size - 16:
                raise FormatError("invalid NOFS key length")
            value_size = struct.unpack_from("<I", data, pos + 8 + key_size)[0]
            if value_size != size - 16 - key_size:
                raise FormatError("invalid NOFS value length")
            block["key"] = data[pos + 8 : pos + 8 + key_size]
            block["value"] = data[pos + 12 + key_size : pos + 12 + key_size + value_size]
        elif kind != CONTROL:
            raise FormatError(f"unsupported NOFS block kind 0x{kind:x}")
        blocks.append(block)
        pos += size
    if pos != len(data):
        raise FormatError("trailing bytes after NOFS blocks")

    records = [block for block in blocks if block["kind"] == TEXT_RECORD]
    if len({record["key"] for record in records}) != len(records):
        raise FormatError("duplicate NOFS entry")
    controls = [block for block in blocks if block["kind"] == CONTROL]
    if len(controls) > 1 or (controls and controls[0]["pos"] != 16):
        raise FormatError("unexpected NOFS control layout")
    control = controls[0] if controls else None
    indexed = False
    entries: list[tuple[int, int]] = []
    if control and control["size"] != 12:
        count = len(records)
        if not count or 6 + count * 12 + 4 > control["size"]:
            raise FormatError("invalid NOFS index size")
        entries = [struct.unpack_from("<IQ", data, 22 + i * 12) for i in range(count)]
        if {offset for _, offset in entries} != {record["pos"] for record in records}:
            raise FormatError("invalid NOFS index offsets")
        indexed = True
    return {
        "data": data,
        "blocks": blocks,
        "records": records,
        "control": control,
        "indexed": indexed,
        "entries": entries,
    }


def text_field(parsed: dict, key: bytes) -> str | None:
    for record in parsed["records"]:
        if record["key"] == key:
            return record["value"].decode("utf-8", "replace")
    return None


def validate_version(version: str) -> str:
    if not re.fullmatch(r"[0-9]+", version):
        raise FormatError("expected a decimal .version, for example 101")
    return version


def rebuild(parsed: dict, name: str | None, vendor: str | None, version: str | None = None) -> bytes:
    replacements = {}
    for key, value in ((b".name", name), (b".vendor", vendor)):
        if value is not None:
            if not value.strip() or not value.isprintable():
                raise FormatError(f"empty or invalid {key.decode()} field")
            replacements[key] = value.encode("utf-8")
    if version is not None:
        replacements[b".version"] = validate_version(version).encode("ascii")

    output = bytearray(parsed["data"][:16])

    def append_record(key: bytes, value: bytes) -> None:
        total = 16 + len(key) + len(value)
        output.extend(struct.pack("<IHH", total, TEXT_RECORD, len(key)))
        output.extend(key)
        output.extend(struct.pack("<I", len(value)))
        output.extend(value)
        output.extend(struct.pack("<I", total))

    positions: dict[int, int] = {}
    for block in parsed["blocks"]:
        positions[block["pos"]] = len(output)
        if block["kind"] == CONTROL:
            output += block["raw"]
            continue
        append_record(block["key"], replacements.pop(block["key"], block["value"]))

    if parsed["indexed"]:
        if replacements:
            missing = ", ".join(key.decode() for key in replacements)
            raise FormatError(f"indexed NOFS has no field for {missing}")
        control_pos = positions[parsed["control"]["pos"]]
        for i, (code, old_offset) in enumerate(parsed["entries"]):
            struct.pack_into("<IQ", output, control_pos + 6 + i * 12, code, positions[old_offset])
    else:
        for key, value in replacements.items():
            append_record(key, value)
    if len(output) > LIMIT:
        raise FormatError("updated voice exceeds 512 MiB")
    struct.pack_into("<Q", output, 8, len(output))
    return bytes(output)


def _windows_roots() -> list[Path]:
    """Only known personal folders. Never walk the user's home directory."""
    if sys.platform != "win32":
        return []
    import winreg

    roots = [Path.home() / "Documents"]
    try:
        key = r"Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders"
        with winreg.OpenKey(winreg.HKEY_CURRENT_USER, key) as settings:
            documents, _ = winreg.QueryValueEx(settings, "Personal")
            roots.insert(0, Path(os.path.expandvars(documents)))
    except OSError:
        pass
    roots.extend(Path(os.environ[k]) for k in ("APPDATA", "LOCALAPPDATA") if os.environ.get(k))
    return [p for p in roots if p.is_absolute()]


def _linked(path: Path) -> bool:
    return path.is_symlink() or (hasattr(path, "is_junction") and path.is_junction())


def _plain_directory(path: Path) -> bool:
    return path.is_dir() and not any(_linked(p) for p in (path, *path.absolute().parents))


def discover_databases() -> list[Path]:
    """Return existing standard user database candidates without selecting one."""
    suffix = Path("Dreamtonics") / "Synthesizer V Studio" / "databases"
    candidates = [base / suffix for root in _windows_roots() for base in (root / "OPSV", root)]
    return [p for p in dict.fromkeys(candidates) if _plain_directory(p)]


def _check_folder(folder: str) -> None:
    # Apply Windows filename rules on all hosts, including when preparing a portable copy.
    if (not folder or folder.strip() != folder or folder.endswith(".")
            or not folder.isprintable() or re.search(r'[<>:"/\\|?*]', folder)
            or re.fullmatch(r"CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|(?:COM|LPT)[0-9¹²³]",
                            folder.partition(".")[0].rstrip(), re.IGNORECASE)):
        raise FormatError("use a single valid voicebank folder name")


def _only_voice(directory: Path) -> Path:
    """Ignore sidecars entirely, including files added after installation."""
    if not _plain_directory(directory):
        raise FormatError(f"{directory}: expected a real directory without links")
    banks = [p for p in directory.iterdir() if p.suffix.lower() == ".nofs"]
    if len(banks) != 1 or not re.fullmatch(r"voice\.[0-9]+\.nofs", banks[0].name):
        raise FormatError(f"{directory}: expected a single voice.<version>.nofs")
    path = banks[0]
    if _linked(path) or not path.is_file() or not 0 < path.stat().st_size <= LIMIT:
        raise FormatError(f"{path}: expected a regular, nonempty voice file up to 512 MiB")
    return path


def _digest(path: Path) -> bytes:
    with path.open("rb") as data:
        return hashlib.file_digest(data, "sha256").digest()


def install_directory(source: Path, database: Path, folder: str) -> Path:
    """Install only a versioned NOFS without overwriting an existing voice or touching sidecars."""
    _check_folder(folder)
    if not _plain_directory(database):
        raise FormatError(f"{database}: select an existing user voice database without links")
    path = _only_voice(source)
    bank = path.read_bytes()
    version = text_field(parse_voice(bank), b".version")
    if version != path.name.split(".")[1]:
        raise FormatError(f"{path}: internal .version does not match the filename")
    expected = hashlib.sha256(bank).digest()
    destination = database / folder
    if os.path.lexists(destination):
        installed = _only_voice(destination)
        if installed.name == path.name and _digest(installed) == expected:
            return destination
        raise FormatError(f"{destination}: another voice already exists, use a different folder")

    # Build a complete copy on the destination filesystem before it becomes visible.
    with tempfile.TemporaryDirectory(prefix=".opsv-", dir=database) as work:
        payload = Path(work) / "voice"
        payload.mkdir()
        copy = payload / path.name
        copy.write_bytes(bank)
        if _digest(copy) != expected:
            raise FormatError("voice copy does not match the staged NOFS")
        if os.path.lexists(destination):
            raise FormatError(f"{destination}: destination appeared during copy")
        payload.rename(destination)
    return destination


def command_inspect(args: argparse.Namespace) -> int:
    data = read_voice(args.voice)
    parsed = parse_voice(data)
    print(f"container: {'indexed' if parsed['indexed'] else 'flat'}")
    print(f"records: {len(parsed['records'])}")
    for key in TEXT_FIELDS:
        value = text_field(parsed, key)
        if value is not None:
            print(f"{key.decode('ascii')}: {value!r}")
    print("note: this helper does not add, remove or inspect registration records")
    return 0


def command_set(args: argparse.Namespace) -> int:
    if args.name is None and args.vendor is None and args.version is None:
        raise FormatError("provide --name, --vendor or --version")
    parsed = parse_voice(read_voice(args.voice))
    changed = rebuild(parsed, args.name, args.vendor, args.version)
    args.output.parent.mkdir(parents=True, exist_ok=True)
    with args.output.open("xb") as output:
        output.write(changed)
    print(f"wrote {args.output}")
    return 0


def command_stage(args: argparse.Namespace) -> int:
    parsed = parse_voice(read_voice(args.voice))
    version = text_field(parsed, b".version") if args.version is None else args.version
    if not version:
        raise FormatError("NOFS has no .version field, provide --version for a flat container")
    # Preserve safe existing version strings. Explicit overrides must be decimal.
    if version in (".", ".."):
        raise FormatError("unsupported .version value")
    voice_name = f"voice.{version}.nofs"
    _check_folder(voice_name)
    if os.path.lexists(args.output):
        raise FormatError(f"{args.output}: output already exists")
    changed = rebuild(parsed, args.name, args.vendor, args.version)
    args.output.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix=".opsv-", dir=args.output.parent) as work:
        payload = Path(work) / "voice"
        payload.mkdir()
        (payload / voice_name).write_bytes(changed)
        if os.path.lexists(args.output):
            raise FormatError(f"{args.output}: output already exists")
        payload.rename(args.output)
    print(f"staged {args.output}")
    print(f"  {voice_name}")
    if parsed["indexed"]:
        print("container layout was preserved (indexed); the helper did not add or remove registration records")
    else:
        print("container layout was preserved (flat); the helper did not add or remove registration records")
    return 0


def build_parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="command", required=True)

    inspect = commands.add_parser("inspect", help="show NOFS container and display metadata")
    inspect.add_argument("voice", type=Path)
    inspect.set_defaults(func=command_inspect)

    set_fields = commands.add_parser("set", help="copy a NOFS with new display metadata")
    set_fields.add_argument("--voice", type=Path, required=True)
    set_fields.add_argument("--output", type=Path, required=True)
    set_fields.add_argument("--name")
    set_fields.add_argument("--vendor")
    set_fields.add_argument("--version", help="decimal version stored in .version")
    set_fields.set_defaults(func=command_set)

    stage = commands.add_parser("stage", help="create a new directory containing only the versioned NOFS")
    stage.add_argument("--voice", type=Path, required=True)
    stage.add_argument("--output", type=Path, required=True)
    stage.add_argument("--name")
    stage.add_argument("--vendor")
    stage.add_argument("--version", help="decimal version for metadata and the filename")
    stage.set_defaults(func=command_stage)
    return parser


def main() -> int:
    args = build_parser().parse_args()
    try:
        return args.func(args)
    except (OSError, FormatError, zipfile.BadZipFile) as error:
        print(f"error: {error}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    sys.exit(main())
