#!/usr/bin/env python3
"""Inspect, rename and stage a local NOFS voicebank.

This helper edits only the UTF-8 display fields in a NOFS (and copies
sidecar files when staging). It never changes registration records, an
editor installation, or a signed SVPK package.
"""

from __future__ import annotations

import argparse
import io
import shutil
import struct
import sys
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
    data = path.read_bytes()
    if len(data) > LIMIT:
        raise FormatError(f"{path}: file exceeds 512 MiB")
    if not data.startswith(b"SVPK"):
        return data

    start = 8 + struct.unpack_from("<I", data, 4)[0]
    if start >= len(data):
        raise FormatError(f"{path}: invalid SVPK payload offset")
    with zipfile.ZipFile(io.BytesIO(data[start:])) as archive:
        names = archive.namelist()
        if "voice.nofs" not in names:
            raise FormatError(f"{path}: SVPK has no voice.nofs")
        voice = archive.read("voice.nofs")
    if len(voice) > LIMIT:
        raise FormatError(f"{path}: voice.nofs exceeds 512 MiB")
    return voice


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
    control = next((block for block in blocks if block["kind"] == CONTROL and block["pos"] == 16), None)
    indexed = False
    entries: list[tuple[int, int]] = []
    if control and records:
        count = len(records)
        if 6 + count * 12 + 4 <= control["size"]:
            candidates = [struct.unpack_from("<IQ", data, 22 + i * 12) for i in range(count)]
            offsets = [offset for _, offset in candidates]
            if len(set(offsets)) == count and set(offsets) == {record["pos"] for record in records}:
                indexed = True
                entries = candidates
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


def rebuild(parsed: dict, name: str | None, vendor: str | None) -> bytes:
    replacements = {}
    if name is not None:
        replacements[b".name"] = name.encode("utf-8")
    if vendor is not None:
        replacements[b".vendor"] = vendor.encode("utf-8")

    output = bytearray(parsed["data"][:16])
    positions: dict[int, int] = {}
    for block in parsed["blocks"]:
        positions[block["pos"]] = len(output)
        if block["kind"] == CONTROL:
            output += block["raw"]
            continue
        value = replacements.get(block["key"], block["value"])
        total = 16 + len(block["key"]) + len(value)
        output += struct.pack("<IHH", total, TEXT_RECORD, len(block["key"]))
        output += block["key"] + struct.pack("<I", len(value)) + value
        output += struct.pack("<I", total)

    if parsed["indexed"]:
        control_pos = positions[parsed["control"]["pos"]]
        for i, (code, old_offset) in enumerate(parsed["entries"]):
            struct.pack_into("<IQ", output, control_pos + 6 + i * 12, code, positions[old_offset])
    struct.pack_into("<Q", output, 8, len(output))
    return bytes(output)


def require_new_file(path: Path) -> None:
    if path.exists():
        raise FormatError(f"{path}: output already exists")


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
    if args.name is None and args.vendor is None:
        raise FormatError("provide --name and/or --vendor")
    parser = parse_voice(read_voice(args.voice))
    # The two fields are optional in the container; report which requested field is absent.
    keys = {record["key"] for record in parser["records"]}
    if args.name is not None and b".name" not in keys:
        raise FormatError("NOFS has no .name field")
    if args.vendor is not None and b".vendor" not in keys:
        raise FormatError("NOFS has no .vendor field")
    require_new_file(args.output)
    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.output.write_bytes(rebuild(parser, args.name, args.vendor))
    print(f"wrote {args.output}")
    return 0


def command_stage(args: argparse.Namespace) -> int:
    for label, path in (("license", args.license), ("profile", args.profile), ("background", args.background)):
        if path is not None and not path.is_file():
            raise FormatError(f"{label} file not found: {path}")
    parser = parse_voice(read_voice(args.voice))
    version = text_field(parser, b".version")
    if not version:
        raise FormatError("NOFS has no .version field")
    keys = {record["key"] for record in parser["records"]}
    if args.name is not None and b".name" not in keys:
        raise FormatError("NOFS has no .name field")
    if args.vendor is not None and b".vendor" not in keys:
        raise FormatError("NOFS has no .vendor field")
    if any(char in version for char in "/\\") or version in (".", ".."):
        raise FormatError("unsupported .version value")
    if args.output.exists():
        raise FormatError(f"{args.output}: output already exists")
    changed = rebuild(parser, args.name, args.vendor)
    args.output.mkdir(parents=True)
    voice_name = f"voice.{version}.nofs"
    (args.output / voice_name).write_bytes(changed)
    shutil.copyfile(args.license, args.output / "license.txt")
    if args.profile is not None:
        shutil.copyfile(args.profile, args.output / "profile.png")
    if args.background is not None:
        shutil.copyfile(args.background, args.output / "background.png")
    print(f"staged {args.output}")
    print(f"  {voice_name}")
    print("  license.txt")
    if args.profile is not None:
        print("  profile.png")
    if args.background is not None:
        print("  background.png")
    if parser["indexed"]:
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

    set_fields = commands.add_parser("set", help="copy a NOFS with new .name/.vendor")
    set_fields.add_argument("--voice", type=Path, required=True)
    set_fields.add_argument("--output", type=Path, required=True)
    set_fields.add_argument("--name")
    set_fields.add_argument("--vendor")
    set_fields.set_defaults(func=command_set)

    stage = commands.add_parser("stage", help="create a local voicebank directory for side-loading")
    stage.add_argument("--voice", type=Path, required=True)
    stage.add_argument("--output", type=Path, required=True)
    stage.add_argument("--name")
    stage.add_argument("--vendor")
    stage.add_argument("--license", type=Path, required=True)
    stage.add_argument("--profile", type=Path)
    stage.add_argument("--background", type=Path)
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
