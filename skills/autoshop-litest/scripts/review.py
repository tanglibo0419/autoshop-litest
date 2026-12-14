"""Offline review of source-bearing H530 .FB files and exported global tables."""
import argparse
import csv
import hashlib
import io
import json
import re
from collections import Counter
from dataclasses import asdict, dataclass
from pathlib import Path

from fe_archive import CATEGORIES, HEADER, IDENTIFIER, Reader, extract, read_fb_content


@dataclass
class DiskFB:
    name: str
    variables: list
    source: bytes
    sha256: str


def digest(data):
    return hashlib.sha256(data).hexdigest()


def read_fb(path):
    if path.suffix.lower() != ".fb":
        raise ValueError("Expected a project .FB file")
    data = path.read_bytes()
    r = Reader(data)
    r.expect(HEADER + b"\0")
    r.read(205 - r.position)
    r.expect(b"\x00\x01" + bytes(10))
    name = r.text("ascii")
    if not IDENTIFIER.fullmatch(name) or r.u32() != 256:
        raise ValueError("Unsupported disk FB definition")
    variables, source, _ = read_fb_content(r, {**CATEGORIES, 3: "INOUT"})
    names = [v.name.casefold() for v in variables]
    if len(set(names)) != len(names) or any(not IDENTIFIER.fullmatch(v.name) for v in variables):
        raise ValueError("Duplicate or unsupported variable name")
    return DiskFB(name, variables, source, digest(data))


# Only explicit ::name references. Keep line positions while skipping strings and comments.
TOKEN = re.compile(
    r"//[^\r\n]*|\(\*.*?(?:\*\)|\Z)|/\*.*?(?:\*/|\Z)|"
    r"'(?:\$.|''|[^'$])*(?:'|\Z)|"
    r'"(?:\$.|""|[^"$])*(?:"|\Z)|'
    r"::\s*(?P<name>[^\W\d]\w*)", re.S)


def references(source):
    text = source.decode("utf8").replace("\r\n", "\n").replace("\r", "\n")
    found = {}
    for match in TOKEN.finditer(text):
        if match["name"]:
            line = text.count("\n", 0, match.start()) + 1
            found.setdefault(match["name"], []).append(line)
    return found


HEADER_ROW = "序号,变量名,数据类型,隐藏初始值,初始值,掉电保持,网络公开,注释,软元件地址,".split(",")


def table(path):
    data = path.read_bytes()
    encoding, sep = ("utf-16", "\t") if data.startswith(b"\xff\xfe") else ("gb18030", ",")
    reader = csv.reader(io.StringIO(data.decode(encoding), newline=""), delimiter=sep, strict=True)
    if next(reader, None) != HEADER_ROW:
        raise ValueError(f"{path.name}: expected native global table header with final empty column")
    rows, parents, ordinals, addresses = {}, {}, set(), {}
    parent = None
    for row in reader:
        if not row:
            continue
        line = reader.line_num
        if len(row) != len(HEADER_ROW) or row[-1] or not row[1].strip() or not row[2].strip():
            raise ValueError(f"{path.name}:{line}: malformed table row")
        ordinal, name = row[:2]
        key = name.casefold()
        if key in rows:
            raise ValueError(f"{path.name}:{line}: duplicate name {name}")
        if ordinal:
            if not ordinal.isdecimal() or int(ordinal) in ordinals:
                raise ValueError(f"{path.name}:{line}: invalid or duplicate ordinal")
            ordinals.add(int(ordinal))
            if row[5] not in ("保持", "不保持") or row[6] not in ("公有", "私有"):
                raise ValueError(f"{path.name}:{line}: unsupported retention or network visibility")
            parent = key
            parents[key] = name
            if row[8]:
                addresses.setdefault(row[8].strip().upper(), []).append(name)
        elif not parent or not key.startswith((parent + "[", parent + ".")):
            raise ValueError(f"{path.name}:{line}: member outside current parent: {name}")
        rows[key] = row
    return rows, parents, {"path": str(path), "sha256": digest(data), "encoding": encoding,
                           "parents": len(parents), "members": len(rows) - len(parents),
                           "same_start_address": {k: v for k, v in addresses.items() if len(v) > 1}}


def changes(left, right):
    return {"added": sorted(right.keys() - left.keys()), "removed": sorted(left.keys() - right.keys()),
            "changed": sorted(k for k in left.keys() & right.keys() if left[k] != right[k]),
            "same_key_order": list(left) == list(right)}


def compare_tables(before, after):
    a, _, first = table(before)
    b, _, second = table(after)
    delta = changes(a, b)
    delta["added"] = [b[k][1] for k in delta["added"]]
    delta["removed"] = [a[k][1] for k in delta["removed"]]
    delta["changed"] = {b[k][1]: {h: [x, y] for h, x, y in zip(HEADER_ROW, a[k], b[k]) if x != y}
                        for k in delta["changed"]}
    return {"before": first, "after": second, "equal_rows": list(a.values()) == list(b.values()), **delta}


def summary(fb):
    return {"name": fb.name, "sha256": fb.sha256, "source_sha256": digest(fb.source),
            "source_bytes": len(fb.source), "variable_counts": dict(Counter(v.category for v in fb.variables)),
            "instances": {v.name: v.data_type for v in fb.variables if v.type_code == 256},
            "explicit_globals": references(fb.source)}


def scan(path):
    if path.is_file() and path.suffix.lower() == ".hcp":
        path = path.parent
    files = sorted(path.iterdir()) if path.is_dir() else [path]
    blocks, skipped, other = {}, {}, []
    for f in files:
        ext = f.suffix.lower()
        if f.is_dir():
            continue
        if ext in {".fc", ".ld", ".il", ".st"}:
            other.append(f.name)
        if ext != ".fb":
            continue
        try:
            blocks[f.name] = read_fb(f)
        except (ValueError, OSError) as exc:
            skipped[f.name] = str(exc)
    if not blocks and not skipped:
        raise ValueError(f"No top-level .FB files in {path}")
    return blocks, {"path": str(path), "read_count": len(blocks), "skipped_fb": skipped,
                    "other_program_files": other, "scope": "top-level disk FB only, HCP registration unchecked"}


def audit(path, tables):
    blocks, report = scan(path)
    report["blocks"] = {file: summary(fb) for file, fb in blocks.items()}
    if tables:
        defined = {}
        report["tables"] = []
        for filename in tables:
            _, parents, stats = table(filename)
            report["tables"].append(stats)
            for key in parents:
                defined.setdefault(key, []).append(str(filename))
        report["ambiguous_in_tables"] = {k: v for k, v in defined.items() if len(v) > 1}
        report["missing_from_tables"] = [
            {"file": file, "name": name, "lines": lines}
            for file, info in report["blocks"].items()
            for name, lines in info["explicit_globals"].items() if name.casefold() not in defined]
    return report


def compare_projects(before, after, verbose=False):
    a, first = scan(before)
    b, second = scan(after)
    files = changes({k: v.sha256 for k, v in a.items()}, {k: v.sha256 for k, v in b.items()})
    details = {}
    for key in files["changed"]:
        left, right = a[key], b[key]
        av = {v.name: v for v in left.variables}
        bv = {v.name: v for v in right.variables}
        delta = changes(av, bv)
        fields, internal = {}, {}
        for name in delta["changed"]:
            old, new = asdict(av[name]), asdict(bv[name])
            edit = {k: [old[k], new[k]] for k in old if old[k] != new[k]}
            if set(edit) == {"flags"}:
                internal[name] = edit["flags"]
            else:
                fields[name] = edit
        delta["changed"] = fields
        delta["flags_only_count"] = len(internal)
        if verbose:
            delta["flags_only"] = internal
        details[key] = {"before": summary(left), "after": summary(right),
                        "body_changed": left.source != right.source, "variables": delta}
    return {"before": first, "after": second,
            "added": [k for k in files["added"] if k not in first["skipped_fb"]],
            "removed": [k for k in files["removed"] if k not in second["skipped_fb"]],
            "changed": details, "unreadable_excluded_from_comparison": bool(first["skipped_fb"] or second["skipped_fb"])}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="command", required=True)
    for cmd in ("inspect", "extract", "audit", "diff", "tables"):
        p = commands.add_parser(cmd)
        p.add_argument("path", type=Path)
        if cmd in ("extract", "diff", "tables"):
            p.add_argument("second", type=Path)
        if cmd == "diff":
            p.add_argument("--verbose", action="store_true", help="Include individual flags-only changes")
        if cmd == "audit":
            p.add_argument("--globals", action="append", default=[], type=Path)
    args = parser.parse_args()
    try:
        if args.command == "audit":
            result = audit(args.path, args.globals)
        elif args.command == "diff":
            result = compare_projects(args.path, args.second, args.verbose)
        elif args.command == "tables":
            result = compare_tables(args.path, args.second)
        else:
            fb = read_fb(args.path)
            result = summary(fb)
            if args.command == "extract":
                extract(fb, args.second)
                result["directory"] = str(args.second)
            else:
                result.update(variables=[asdict(v) for v in fb.variables], source=fb.source.decode("utf8"))
        print(json.dumps({"native_compiled": False, **result}, ensure_ascii=False, indent=2))
        if (result.get("skipped_fb") or result.get("unreadable_excluded_from_comparison")
                or result.get("missing_from_tables") or result.get("ambiguous_in_tables")):
            return 2
    except (OSError, ValueError, csv.Error) as exc:
        parser.exit(1, f"{exc}\n")


if __name__ == "__main__":
    raise SystemExit(main())
