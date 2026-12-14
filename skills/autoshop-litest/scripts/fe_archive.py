"""Read the single, source-bearing LiteST FB layout verified with AutoShop 6.2."""

import argparse
import csv
import hashlib
import json
import re
import struct
from collections import Counter
from dataclasses import asdict, dataclass
from pathlib import Path


MASK = 0xFFFFFFFF
DELTA = 0x9E3779B9
# Constants from the AutoShop library file codec, not project credentials.
FORMAT_KEY = (0xDEF1, 0xFACE, 0xBABE, 0xD00D)
SOURCE_KEY = b"clSoftwareS"
HEADER = b"AutoShop"
TYPES = {1: "BOOL", 4: "INT", 16: "DINT", 32: "REAL"}
CATEGORIES = {0: "VAR", 1: "IN", 2: "OUT"}
IDENTIFIER = re.compile(r"[A-Za-z_][A-Za-z0-9_]{0,63}")


def decrypt_archive(blob):
    if not blob or len(blob) % 8:
        raise ValueError("Expected an archive made of complete 8-byte blocks")
    decoded = bytearray()
    for left, right in struct.iter_unpack("<II", blob):
        total = (32 * DELTA) & MASK
        for _ in range(32):
            mix = ((left << 4) ^ (left >> 5)) + left
            right = (right - (mix ^ (total + FORMAT_KEY[(total >> 11) & 3]))) & MASK
            total = (total - DELTA) & MASK
            mix = ((right << 4) ^ (right >> 5)) + right
            left = (left - (mix ^ (total + FORMAT_KEY[total & 3]))) & MASK
        decoded.extend(struct.pack("<II", left, right))
    return bytes(decoded)


def encrypt_archive(decoded):
    if len(decoded) % 8:
        raise ValueError("Expected complete 8-byte blocks")
    encoded = bytearray()
    for left, right in struct.iter_unpack("<II", decoded):
        total = 0
        for _ in range(32):
            mix = ((right << 4) ^ (right >> 5)) + right
            left = (left + (mix ^ (total + FORMAT_KEY[total & 3]))) & MASK
            total = (total + DELTA) & MASK
            mix = ((left << 4) ^ (left >> 5)) + left
            right = (right + (mix ^ (total + FORMAT_KEY[(total >> 11) & 3]))) & MASK
        encoded.extend(struct.pack("<II", left, right))
    return bytes(encoded)


class Reader:
    def __init__(self, data, position=0):
        self.data = data
        self.position = position

    def read(self, size):
        end = self.position + size
        if end > len(self.data):
            raise ValueError("Truncated archive record")
        value = self.data[self.position:end]
        self.position = end
        return value

    def expect(self, value):
        if self.read(len(value)) != value:
            raise ValueError(f"Unexpected archive field at offset {self.position - len(value)}")

    def text(self, encoding="utf-8"):
        size = self.read(1)[0]
        return self.read(size).decode(encoding)

    def wide_text(self):
        self.expect(b"\xff\xfe\xff")
        size = self.read(1)[0]
        return self.read(size * 2).decode("utf-16-le")

    def u32(self):
        return int.from_bytes(self.read(4), "little")


@dataclass
class Variable:
    category: str
    name: str
    data_type: str
    initial_value: str
    comment: str
    type_code: int
    flags: tuple[int, ...]


@dataclass
class FunctionBlock:
    name: str
    version: str
    variables: list[Variable]
    source: bytes
    name_wide_offset: int
    name_ascii_offset: int
    source_offset: int
    archive_name: str


def read_fb_content(reader, categories):
    """Read the shared table and source after a verified FB definition flag."""
    count = reader.u32()
    if count > 1000:
        raise ValueError("Invalid FB variable count")
    variables = []
    for _ in range(count):
        raw_type = reader.text("ascii")
        type_code = reader.u32()
        variable_name = reader.text("ascii")
        comment = reader.text()
        initial_value = reader.text()
        flags = tuple(reader.u32() for _ in range(4))
        if flags[0] not in categories:
            raise ValueError(f"Unsupported variable category: {flags[0]}")
        data_type = TYPES.get(type_code, raw_type)
        if not data_type:
            raise ValueError(f"Unknown variable data type code: {type_code}")
        variables.append(Variable(categories[flags[0]], variable_name, data_type,
                                  initial_value, comment, type_code, flags))

    reader.expect(b"\x00" * 4)
    reader.expect(HEADER)
    reader.read(205 - len(HEADER))
    length = reader.u32()
    if not length or length + 32 > len(reader.data) - reader.position:
        raise ValueError("No supported LiteST source section in this FB")
    source_offset = reader.position
    source = bytes(
        ((value ^ ((index & 255) if index % 2 == 0 else 0)) -
         SOURCE_KEY[index % len(SOURCE_KEY)]) & 255
        for index, value in enumerate(reader.read(length))
    )
    text = source.decode("utf-8")
    if not text.strip() or any(ord(c) < 32 and c not in "\t\r\n" for c in text):
        raise ValueError("Unsupported LiteST source encoding")
    return variables, source, source_offset


def parse_archive(decoded):
    if not decoded.startswith(HEADER + b"\x00"):
        raise ValueError("Unrecognized AutoShop archive header")
    reader = Reader(decoded, 217)
    archive_name = reader.text("ascii")
    if not IDENTIFIER.fullmatch(archive_name):
        raise ValueError("Unsupported export identifier")
    reader.expect(b"\x00\x00")
    version = reader.wide_text()
    if reader.u32() != 1:
        raise ValueError("Only the single-FB archive layout is supported")
    name_wide_offset = reader.position + 4
    name = reader.wide_text()
    if not IDENTIFIER.fullmatch(name):
        raise ValueError("Unsupported FB name")

    definition_header = decoded.find(HEADER, reader.position, reader.position + 64)
    if definition_header < 0:
        raise ValueError("FB definition header missing")
    reader = Reader(decoded, definition_header + 205)
    name_ascii_offset = reader.position + 1
    if reader.text("ascii") != name or reader.u32() != 256:
        raise ValueError("Unexpected FB definition")
    variables, source, source_offset = read_fb_content(reader, CATEGORIES)
    return FunctionBlock(name, version, variables, source,
                         name_wide_offset, name_ascii_offset, source_offset, archive_name)


def build_archive(template, source=None, name=None):
    decoded = decrypt_archive(template)
    fb = parse_archive(decoded)
    if source is None:
        source = fb.source
    else:
        if not source.strip() or not re.fullmatch(rb"[\t\n\r\x20-\x7e]+", source):
            raise ValueError("Replacement LiteST source must be nonempty ASCII")
        if len(source) != len(fb.source):
            raise ValueError(f"Replacement must be {len(fb.source)} bytes to preserve archive offsets")
        original_breaks = re.findall(rb"\r\n|\r|\n", fb.source)
        if re.findall(rb"\r\n|\r|\n", source) != original_breaks:
            raise ValueError("Replacement must preserve line-break count and style")

    target = bytearray(decoded)
    name = fb.name if name is None else name
    if name != fb.name:
        if not IDENTIFIER.fullmatch(name) or len(name) != len(fb.name):
            raise ValueError("New FB name must be an ASCII identifier of the original length")
        for encoding, offset in (("ascii", fb.name_ascii_offset), ("utf-16-le", fb.name_wide_offset)):
            old = fb.name.encode(encoding)
            if decoded.find(old) != offset or decoded.find(old, offset + 1) != -1:
                raise ValueError("Unexpected additional FB name field in template")
            target[offset:offset + len(old)] = name.encode(encoding)

    encoded_source = bytes(
        ((value + SOURCE_KEY[index % len(SOURCE_KEY)]) & 255) ^
        ((index & 255) if index % 2 == 0 else 0)
        for index, value in enumerate(source)
    )
    target[fb.source_offset:fb.source_offset + len(source)] = encoded_source
    output = encrypt_archive(target)
    readback = decrypt_archive(output)
    after = parse_archive(readback)
    if (readback != target or after.name != name or after.source != source or
            after.variables != fb.variables or after.version != fb.version or
            after.archive_name != fb.archive_name):
        raise ValueError("Generated archive failed verification")
    return output


def extract(fb, output):
    output.mkdir(parents=True, exist_ok=False)
    (output / f"{fb.name}.st").write_bytes(fb.source)
    with (output / f"{fb.name}.variables.csv").open("w", encoding="utf-8-sig", newline="") as file:
        writer = csv.writer(file)
        writer.writerow(["Category", "Name", "Type", "InitialValue", "Comment"])
        writer.writerows((v.category, v.name, v.data_type, v.initial_value, v.comment)
                         for v in fb.variables)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="command", required=True)
    inspect_cmd = commands.add_parser("inspect", help="Inspect a single LiteST FB archive")
    inspect_cmd.add_argument("archive", type=Path)
    extract_cmd = commands.add_parser("extract", help="Extract LiteST source and variable CSV")
    extract_cmd.add_argument("archive", type=Path)
    extract_cmd.add_argument("output", type=Path, help="New extraction directory")
    build_cmd = commands.add_parser("build", help="Generate an FE file from a source-bearing template")
    build_cmd.add_argument("archive", type=Path, help="Existing FE template")
    build_cmd.add_argument("output", type=Path, help="New FE output path")
    build_cmd.add_argument("--source", type=Path, help="Replacement source with the same byte and line counts")
    build_cmd.add_argument("--name", help="Replacement FB name with the same character count")
    args = parser.parse_args()
    try:
        blob = args.archive.read_bytes()
        if args.command == "build":
            if args.output.suffix.lower() != ".fe":
                raise ValueError("Output filename must end in .fe")
            source = args.source.read_bytes() if args.source else None
            output = build_archive(blob, source, args.name)
            with args.output.open("xb") as file:
                file.write(output)
            print(f"Wrote and verified {args.output} ({len(output)} bytes)")
            return

        fb = parse_archive(decrypt_archive(blob))
        if args.command == "inspect":
            print(json.dumps({
                "name": fb.name,
                "archive_name": fb.archive_name,
                "export_version": fb.version,
                "sha256": hashlib.sha256(blob).hexdigest(),
                "source_bytes": len(fb.source),
                "variable_counts": dict(Counter(v.category for v in fb.variables)),
                "variables": [asdict(v) for v in fb.variables],
            }, ensure_ascii=True, indent=2))
        else:
            extract(fb, args.output)
            print(f"{fb.name}, export version {fb.version}: "
                  f"{len(fb.variables)} variables, {len(fb.source)} source bytes")
    except (OSError, ValueError) as error:
        parser.exit(1, f"{error}\n")


if __name__ == "__main__":
    main()
