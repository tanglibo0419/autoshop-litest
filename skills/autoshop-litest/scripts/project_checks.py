"""Conservative LiteST diagnostic handling and post-compile verification."""
import difflib
import hashlib
import re
from decimal import Decimal, InvalidOperation

from native_mcp import require

LOCATION = re.compile(r"(?:错误|警告)\s+([\w]+)(?:\.(?:ST|FC|FB|LD))?[,，]\s*【行号[:：]\s*(\d+)】", re.I)


def sha(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def globals_in(spec):
    for table in [dict(tableName="MainVar", variables=spec.get("variables", [])), *spec.get("variableTables", [])]:
        for var in table["variables"]:
            yield var.get("tableName", table["tableName"]), var


def diagnostics(comp, spec):
    blocks = {p["name"].casefold(): p for p in spec["pous"]}
    names = [v["name"] for _, v in globals_in(spec)]
    issues = []
    for d in comp.get("diagnostics", []) + comp.get("stPretreatDiagnostics", []):
        message = str(d.get("Message", d.get("message", d))) if isinstance(d, dict) else str(d)
        severity = str(d.get("Severity", "error")).lower() if isinstance(d, dict) else "error"
        if severity == "info" or message.startswith("统计"):
            continue
        info = dict(severity=severity, message=message)
        match = LOCATION.search(message)
        if match:
            key, line = match[1].casefold(), int(match[2])
            info.update(pou=match[1], line=line)
            p = blocks.get(key)
            if p and p["language"] == "ST":
                lines = p["code"].splitlines()
                if 1 <= line <= len(lines):
                    info["context"] = {i+1: lines[i] for i in range(max(0, line-3), min(line+2, len(lines)))}
                missing = re.search(r"'(\w+)'不存在", message)
                if missing:
                    allowed = names + [v["name"] for v in p.get("parameters", [])]
                    candidates = {s.casefold(): s for s in allowed}
                    info["candidates_only"] = [candidates[s] for s in difflib.get_close_matches(
                        missing[1].casefold(), candidates, n=3, cutoff=.7)]
        issues.append(info)
    return issues


def repair_one(spec, issues):
    """Only repair clearly delimited whole statements on a compiler-reported line."""
    for issue in issues:
        if issue["severity"] != "error" or "context" not in issue or ";" not in issue["message"]:
            continue
        p = next(x for x in spec["pous"] if x["name"].casefold() == issue["pou"].casefold())
        lines = p["code"].splitlines(keepends=True)
        i = issue["line"] - 1
        old = lines[i].rstrip("\r\n")
        # Avoid comments, quoted text and expressions continued onto the next line.
        if any(tok in "".join(lines[:i+1]) for tok in ("(*", "/*", "'", '"')):
            continue
        body, sep, comment = old.partition("//")
        core = body.rstrip()
        fullwidth = core.endswith("；")
        statement = core.removesuffix("；").strip()
        if not re.fullmatch(r"(?:END_IF|END_CASE|END_FOR|END_WHILE|END_REPEAT|"
                            r"(?:::)?[^\W\d]\w*(?:\.\w+)*\s*:=\s*[\w.]+(?:\s*[-+*/]\s*[\w.]+)*)",
                            statement, re.I):
            continue
        following = next((s.strip() for s in lines[i+1:] if s.strip() and not s.lstrip().startswith("//")), "")
        if not fullwidth and following and not re.match(
                r"^(?:END_\w+|ELSE|ELSIF|IF|CASE|FOR|WHILE)\b|^(?:::)?\w+\s*:=", following, re.I):
            continue
        new = core.removesuffix("；") + ";" + body[len(core):] + sep + comment
        lines[i] = new + lines[i][len(old):]
        p["code"] = "".join(lines)
        return dict(pou=p["name"], line=i+1, before=old, after=new,
                    rule="fullwidth_semicolon" if fullwidth else "missing_semicolon")
    return None


def compiled(result, comp):
    return (result.get("ok") is True and not result.get("mcpError") and comp.get("ok") is True
            and comp.get("compileCompleted") is True and comp.get("hasErrors") is False
            and type(comp.get("errorCount")) is int and comp["errorCount"] == 0
            and not comp.get("stPretreatDiagnostics")
            and not any(d.get("Severity", "").lower() == "error" for d in comp.get("diagnostics", [])))


def normalized_type(t):
    t = re.sub(r"\s+", "", t.upper())
    array = re.fullmatch(r"ARRAY\[(.+)\]OF(\w+)", t)
    if array:
        dims = []
        for bounds in array[1].split(","):
            start, end = map(int, bounds.split(".."))
            require(start == 0 and end >= start, "Only zero-based arrays have verified index semantics")
            dims.append(str(end+1))
        return array[2] + "[" + ",".join(dims) + "]"
    return t.replace("][", ",")


def same_initial(expected, actual, data_type, enums):
    if expected == actual:
        return True
    if data_type.upper() == "BOOL":
        values = {"TRUE": 1, "ON": 1, "1": 1, "FALSE": 0, "OFF": 0, "0": 0}
        return expected.upper() in values and values[expected.upper()] == values.get(actual.upper())
    if data_type in enums:
        return enums[data_type].get(expected) == actual
    try:
        return Decimal(expected) == Decimal(actual)
    except InvalidOperation:
        return False


def verify(spec, actual, source, reopened, cpu):
    require(actual.get("ok") and not actual.get("mcpError"), actual.get("error", "Reopen failed"))
    require(actual["architecture"] == "H530" and actual["gcmModal"] == cpu["gcmModal"]
            and actual["hardwareFile"].lower() == cpu["hardwareFile"].lower(), "Reopened CPU mismatch")
    blocks = {x["name"].casefold(): x for x in actual["pous"]}
    require(len(blocks) == len(actual["pous"]) and set(blocks) == {p["name"].casefold() for p in spec["pous"]},
            "POU list differs from specification")
    notes = []
    for p in spec["pous"]:
        name = p["name"]
        block = blocks[name.casefold()]
        require(block["exists"] and block["kind"] == p["kind"] and block["language"] == p["language"],
                f"POU kind or language mismatch: {name}")
        file = block["fileName"]
        require((source / file).resolve().parent == source and (reopened / file).resolve().parent == reopened,
                f"Unexpected POU path: {file}")
        require((source/file).stat().st_size and sha(source/file) == sha(reopened/file),
                f"Package changed POU bytes: {file}")
        details = block.get("details", block)
        if p["language"] == "ST":
            require(details["code"].splitlines() == p["code"].splitlines(), f"ST readback mismatch: {name}")
        else:
            require((details.get("il") or "").strip(), f"No ladder readback: {name}")
            requested = p.get("il") or "\n".join(n["il"] for n in p["networks"])
            def instructions(text):
                return [" ".join(s.split()) for s in text.splitlines() if s.strip() and not s.strip().startswith("//")]
            if instructions(requested) != instructions(details["il"]):
                notes.append(f"{name}: IL reordered or changed, review ladder semantics before use")
        if p["kind"] in ("FB", "FC"):
            def signature(items):
                return [(v["name"], v["direction"], normalized_type(v["dataType"])) for v in items]
            require(signature(p.get("parameters", [])) == signature(details["parameters"]),
                    f"Interface mismatch: {name}")
        if "timerMs" in p:
            require(p["timerMs"] == block["timerMs"], f"Interrupt period mismatch: {name}")

    enums = {}
    for key in ("structs", "enums"):
        found = {item["name"]: item for item in actual[key]}
        for typ in spec.get(key, []):
            name = typ["name"]
            require(name in found, f"Missing type: {name}")
            if key == "structs":
                def members(x):
                    return [(m["name"], normalized_type(m["dataType"])) for m in x["members"]]
                require(members(typ) == members(found[name]), f"Structure layout mismatch: {name}")
                if any(m.get("initValue") for m in typ["members"]):
                    notes.append(f"{name}: structure member defaults need separate review")
            else:
                enums[name] = {str(m["value"]): m["name"] for m in found[name]["members"]}
                for m in typ["members"]:
                    require(enums[name].get(str(m["value"])) == m["name"], f"Enum mismatch: {name}")
    tables = actual["variables"]
    variables = {(v["tableName"], v["name"]): v for v in tables["globals"]}
    instances = {x["name"]: x["fbType"] for x in tables["fbInstances"]}
    for table, wanted in globals_in(spec):
        name = wanted["name"]
        if name in instances:
            require(instances[name] == wanted["dataType"], f"FB instance mismatch: {name}")
            continue
        require((table, name) in variables, f"Missing global: {table}.{name}")
        got = variables[table, name]
        require(normalized_type(wanted["dataType"]) == normalized_type(got["dataType"]), f"Type mismatch: {name}")
        if "retain" in wanted:
            require(wanted["retain"] == got["retain"], f"RETAIN mismatch: {name}, requested {wanted['retain']}, read {got['retain']}")
        if "softElem" in wanted or "address" in wanted:
            addr = wanted.get("softElem", wanted.get("address", ""))
            require(addr.upper() == (got["softElem"] or "").upper(), f"Device address mismatch: {name}")
        if wanted.get("initValue") not in ("", None):
            require(same_initial(str(wanted["initValue"]), str(got["initValue"]), wanted["dataType"], enums),
                    f"Initial value mismatch: {name}")
    axes = spec.get("motionAxes", spec.get("axes", []))
    if axes:
        expected = {(a["axisId"], a["name"]) for a in axes}
        require(expected == {(a["AxisId"], a["Name"]) for a in actual["hardware"]["motionAxes"]}, "Axis list mismatch")
    if axes or spec.get("hardware"):
        notes.append("Check detailed hardware, communications and axis parameters separately")
    return dict(pous=len(blocks), globals=len(variables), instances=len(instances), review=notes)
