"""Build a new AutoShop H530 project from a JSON spec via local MCP and check the packed result."""
import argparse
from copy import deepcopy
import json
import hashlib
from pathlib import Path
import re
import shutil
import subprocess
import sys

from native_mcp import NativeMCP, require, save
from project_checks import compiled, diagnostics, globals_in, normalized_type, repair_one, sha, verify


def identifier(value):
    require(isinstance(value, str) and re.fullmatch(r"[^\W\d]\w{0,63}", value) and not
            re.fullmatch(r"CON|PRN|AUX|NUL|COM\d|LPT\d", value, re.I), f"Invalid name: {value!r}")
    return value


def unique(records, label):
    names = [identifier(r["name"]).casefold() for r in records]
    require(len(set(names)) == len(names), f"Duplicate name in {label}")


def load_spec(path):
    def no_duplicates(pairs):
        obj = dict(pairs)
        require(len(pairs) == len(obj), "Duplicate JSON keys")
        return obj
    spec = json.loads(path.read_text("utf-8-sig"), object_pairs_hook=no_duplicates)
    allowed = set(("projectPath compile packHcpp model description hardware motionAxes axes etherCatCycleUs "
                   "enums structs variableTables variables pous hmiExport libraries").split())
    require(isinstance(spec, dict) and not set(spec)-allowed, "Unknown top-level spec fields")
    require(isinstance(spec["model"], str) and spec["model"].strip(), "Specify the PLC model")
    for option in ("projectPath", "compile", "packHcpp"):
        spec.pop(option, None)
    if "hmiExport" in spec:
        spec["hmiExport"].pop("outputPath", None)
    require(not ("motionAxes" in spec and "axes" in spec), "Choose axes or motionAxes")
    for lib in spec.get("libraries", []):
        require(isinstance(lib, str) and Path(lib).is_absolute() and Path(lib).suffix.lower() == ".flib"
                and Path(lib).is_file(), "Use an absolute path to an existing approved .flib")
    for key in ("structs", "enums", "pous"):
        unique(spec.get(key, []), key)
    for table in spec.get("variableTables", []):
        identifier(table["tableName"])
    variables = [v for _, v in globals_in(spec)]
    unique(variables, "global variables and FB instances")
    for table, v in globals_in(spec):
        identifier(table)
        normalized_type(v["dataType"])
        require(type(v.get("retain", False)) is bool, f"retain must be boolean: {v['name']}")
        require(isinstance(v.get("initValue", ""), str), f"initValue must be a string: {v['name']}")
    require(sum(p["kind"] == "MAIN" for p in spec["pous"]) == 1, "Exactly one MAIN required")
    for p in spec["pous"]:
        require(p["kind"] in ("FB", "FC", "MAIN", "INT", "SBR"), "Invalid POU kind")
        require(p["language"] in ("ST", "LD"), "Expected ST or LD")
        require((p["name"].upper() == "MAIN") == (p["kind"] == "MAIN"), "MAIN name/kind mismatch")
        if p["kind"] == "MAIN":
            require(p["language"] == "LD", "Use a MAIN ladder calling an ST subroutine")
        if "sourceFile" in p:
            require("code" not in p and p["language"] == "ST", "Use sourceFile only instead of ST code")
            file = (path.parent / p.pop("sourceFile")).resolve()
            require(file.suffix.lower() == ".st" and file.is_relative_to(path.parent),
                    "sourceFile must be a .st file within the specification folder")
            p["code"] = file.read_text("utf-8-sig")
        if p["language"] == "ST":
            require(p.get("code", "").strip() and not ("il" in p or "networks" in p), f"Invalid ST: {p['name']}")
        else:
            require("code" not in p and bool(p.get("il", "").strip()) != bool(p.get("networks")),
                    f"Provide either il or networks for {p['name']}")
            for net in p.get("networks", []):
                require(net["il"].strip(), "Empty ladder network")
        unique(p.get("parameters", []), p["name"])
        for parameter in p.get("parameters", []):
            normalized_type(parameter["dataType"])
            require(parameter["direction"] in ("VAR_INPUT", "VAR_OUTPUT", "VAR_IN_OUT", "VAR"),
                    "Invalid POU parameter direction")
    return spec


def check_files(folder, name, comp, cpu):
    project = folder / (name + "_project")
    archive = folder / (name + ".hcpp")
    require(comp["architecture"] == "H530" and comp["gcmModal"] == cpu["gcmModal"], "Compiled wrong CPU")
    require(Path(comp["hcpPath"]).resolve() == project / (name + ".hcp")
            and Path(comp["hcppPath"]).resolve() == archive, "Unexpected compiler output path")
    require(archive.stat().st_size == comp["hcppSize"] > 0 and (project / (name + ".hcp")).is_file(),
            "Missing or incomplete project package")
    artifacts = {x["relativePath"]: x["sizeBytes"] for x in comp["artifacts"]}
    hashes = {}
    for fn in ("Output.prg", "userprog.prg"):
        file = project / fn
        require(file.stat().st_size == artifacts.get(fn) and file.stat().st_size > 0, f"Missing output: {fn}")
        hashes[fn] = sha(file)
    return archive, project, hashes


def publish(client, folder, name, spec, result, cpu, report):
    comp = result.get("compile", result)
    archive, source, hashes = check_files(folder, name, comp, cpu)
    fresh = folder / "readback"
    fresh.mkdir()
    copy = fresh / archive.name
    shutil.copyfile(archive, copy)
    original = sha(archive)
    actual = client.call(fresh, "inspect_project", dict(projectPath=str(copy), includePouSource=True))
    require(sha(copy) == original, "The verification process modified the package")
    reopened = fresh / (name + "_project")
    require(Path(actual["projectDir"]).resolve() == reopened, "Unexpected unpack directory")
    for fn, digest in hashes.items():
        require(sha(reopened / fn) == digest, f"Packaged artifact mismatch: {fn}")
    checks = verify(spec, actual, source, reopened, cpu)
    if any(p["language"] == "ST" and p["kind"] in ("INT", "SBR") for p in spec["pous"]):
        obj = source / "Temp" / "stuserprog.o"
        require(obj.is_file() and obj.stat().st_size > 0, "No fresh ST object file in build workspace")
        checks["st_object_sha256"] = sha(obj)
    pending = folder / "checked"
    pending.mkdir()
    if "hmiExport" in spec:
        export = result["hmiExport"]
        tags = folder / ("HMI.json" if spec["hmiExport"].get("format") == "json" else "HMI.csv")
        require(export["ok"] and Path(export["outputPath"]).resolve() == tags and tags.stat().st_size,
                "HMI export missing")
        shutil.copyfile(tags, pending / tags.name)
        checks["hmi_tags"] = export["tagCount"]
    shutil.copyfile(archive, pending / archive.name)
    require(sha(pending / archive.name) == original, "Package copy mismatch")
    save(pending / "spec.json", spec)
    checks.update(sha256=original, artifacts=hashes, summary=comp.get("summary"),
                  warnings=comp["warningCount"], elapsed_ms=comp.get("elapsedMs"))
    save(pending / "verification.json", checks)
    target = folder.parent / "delivery"
    pending.rename(target)
    report.update(status="verified", output=str(target / archive.name), checks=checks)


def fingerprint(spec):
    return hashlib.sha256(json.dumps(spec, sort_keys=True, ensure_ascii=False).encode()).hexdigest()


def revise(previous, spec, patch_path, report):
    prior = json.loads((previous / "report.json").read_text("utf-8"))
    require(prior["status"] == "compile_failed", "revise requires a failed compilation")
    history = prior["history"] + [x["spec_sha256"] for x in prior["attempts"]]
    require(len(history) < 4 and fingerprint(spec) == history[-1], "Retry budget exhausted or spec changed")
    patch = json.loads(patch_path.read_text("utf-8-sig"))
    require(set(patch) == {"pou", "before", "after", "reason"} and patch["reason"].strip(),
            "One evidence-backed ST patch required")
    require(any(x.get("pou", "").casefold() == patch["pou"].casefold()
                and x["severity"] == "error" for x in prior["attempts"][-1]["issues"]),
            "Patch must target the diagnosed POU")
    target = [p for p in spec["pous"] if p["name"] == patch["pou"] and p["language"] == "ST"]
    require(len(target) == 1, "No matching ST POU")
    body = target[0]["code"]
    require(patch["before"].strip() and patch["after"].strip() and body.count(patch["before"]) == 1,
            "Expected unique non-empty source match")
    target[0]["code"] = body.replace(patch["before"], patch["after"], 1)
    require(fingerprint(spec) not in history, "Repeated specification")
    report.update(history=history, previous=str(previous), revision=patch)
    return prior["project_name"]


def build(client, spec, out, name, limit, report):
    report["project_name"] = identifier(name)
    limit = min(limit, 3 - len(report["history"]))
    report["cpu"] = cpu = client.preflight(spec["model"], out)
    for index in range(limit+1):
        folder = out / f"attempt-{index+1:02d}"
        folder.mkdir()
        request = dict(deepcopy(spec), projectPath=str(folder / (name + ".hcpp")), compile=True, packHcpp=True)
        if "hmiExport" in request:
            export = request["hmiExport"]
            export["outputPath"] = str(folder / ("HMI.json" if export.get("format") == "json" else "HMI.csv"))
        save(folder / "request.json", request)
        step = dict(folder=folder.name, spec_sha256=fingerprint(spec), input_sha256=sha(folder / "request.json"))
        report["attempts"].append(step)
        result = client.call(folder, "build_project", request)
        comp = result.get("compile", result)
        issues = diagnostics(comp, spec)
        step.update(summary=comp.get("summary"), errors=comp.get("errorCount"),
                    warnings=comp.get("warningCount"), issues=issues)
        if compiled(result, comp):
            step["compiled"] = True
            report["status"] = "readback_failed"
            publish(client, folder, name, spec, result, cpu, report)
            return
        step["compiled"] = False
        step["error"] = comp.get("error") or result.get("error")
        if not comp.get("compileCompleted") or not comp.get("errorCount"):
            raise ValueError(step["error"] or "Missing or conflicting compiler evidence")
        if index == limit:
            break
        fix = repair_one(spec, issues)
        if not fix:
            break
        step["repair"] = fix
        save(folder / "repair.json", fix)
    report["status"] = "compile_failed"


def main():
    cli = argparse.ArgumentParser(description=__doc__)
    commands = cli.add_subparsers(dest="command", required=True)
    doctor = commands.add_parser("doctor")
    doctor.add_argument("model")
    gen = commands.add_parser("build")
    gen.add_argument("spec", type=Path)
    gen.add_argument("output", type=Path)
    gen.add_argument("--name", default="Project")
    retry = commands.add_parser("revise", help="Rebuild after one targeted ST correction")
    retry.add_argument("previous", type=Path)
    retry.add_argument("patch", type=Path)
    retry.add_argument("output", type=Path)
    for action in (gen, retry):
        action.add_argument("--max-fixes", type=int, default=2, choices=range(4))
    args = cli.parse_args()
    if args.command == "doctor":
        print(json.dumps(NativeMCP().preflight(args.model), ensure_ascii=False, indent=2))
        return 0
    out = args.output.resolve()
    out.mkdir(parents=True, exist_ok=False)
    spec_path = (args.spec if args.command == "build" else args.previous / "next-spec.json").resolve()
    report = dict(status="blocked", source=str(spec_path), attempts=[], history=[])
    spec = None
    try:
        spec = load_spec(spec_path)
        name = args.name if args.command == "build" else revise(args.previous.resolve(), spec, args.patch, report)
        save(out / "input.json", spec)
        build(NativeMCP(), spec, out, name, args.max_fixes, report)
    except (ValueError, KeyError, AttributeError, IndexError, TypeError, OSError, subprocess.SubprocessError) as e:
        report["error"] = f"{type(e).__name__}: {e}"
    if spec is not None and report["status"] != "verified":
        save(out / "next-spec.json", spec)
    save(out / "report.json", report)
    print(json.dumps(report, ensure_ascii=False, indent=2))
    return {"verified": 0, "compile_failed": 2, "readback_failed": 3}.get(report["status"], 1)


if __name__ == "__main__":
    try:
        sys.exit(main())
    except (ValueError, KeyError, OSError, subprocess.SubprocessError) as error:
        sys.exit(str(error))
