"""Offline checks for the AutoShop project flow. No worker, GUI or controller needed."""
import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import Mock

from native_mcp import save
from project_checks import compiled, diagnostics, repair_one, verify
from project_flow import build, check_files, identifier, load_spec, revise, fingerprint


class ProjectFlowTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name).resolve()
        self.spec = load_spec(Path(__file__).resolve().parents[1] / "assets" / "project-demo.json")
        self.pou = self.spec["pous"][2]
        self.pou["code"] = "X := 2"
        self.failure = dict(ok=False, errorCount=1, compileCompleted=True,
                            diagnostics=[dict(Severity="error", Message="错误  SBR_Calc, 【行号:1】: 请检查“;”")])
        self.client = Mock()
        self.client.preflight.return_value = dict(gcmModal="H5U")
        self.client.call.return_value = self.failure

    def test_repair(self):
        for source in ["X := 2", "X := 2；", "X := 2  // test", "END_IF"]:
            self.pou["code"] = source
            issues = diagnostics(self.failure, self.spec)
            self.assertTrue(repair_one(self.spec, issues))
            self.assertEqual(self.pou["code"], source.replace("；", "").replace("2", "2;")
                             if source != "END_IF" else "END_IF;")

    def test_ambiguous_and_comments(self):
        for source in ["X := ;", "X := 2\n + Y;", "(* X := 2 *)", "X := '；'", "// X := 2", "X := 2;"]:
            self.pou["code"] = source
            self.assertIsNone(repair_one(self.spec, diagnostics(self.failure, self.spec)))
            self.assertEqual(self.pou["code"], source)

    def test_no_silent_symbol_substitution(self):
        self.failure["diagnostics"][0]["Message"] = "错误  SBR_Calc, 【行号:1】: 'G_SAMPLO'不存在"
        issues = diagnostics(self.failure, self.spec)
        self.assertIn("g_Sample", issues[0]["candidates_only"])
        self.assertIsNone(repair_one(self.spec, issues))

    def test_false_success(self):
        valid = dict(ok=True, hasErrors=False, compileCompleted=True, errorCount=0)
        self.assertTrue(compiled(valid, valid))
        for bad in [self.failure, dict(valid, hasErrors=True), dict(valid, compileCompleted=False),
                    dict(valid, diagnostics=[dict(Severity="error")]), dict(valid, errorCount=1)]:
            self.assertFalse(compiled(dict(ok=True, compile=bad), bad))
        self.assertFalse(compiled(dict(ok=True, mcpError=True), valid))

    def test_bounded_repair(self):
        report = dict(history=[], attempts=[])
        build(self.client, self.spec, self.root, "Test", 3, report)
        self.assertEqual(len(report["attempts"]), 2)
        self.assertEqual(report["status"], "compile_failed")
        self.assertFalse((self.root / "delivery").exists())
        req = [json.loads(f.read_text("utf8")) for f in sorted(self.root.glob("*/request.json"))]
        self.assertNotEqual(req[0]["projectPath"], req[1]["projectPath"])
        self.assertEqual(req[0]["pous"][2]["code"], "X := 2")
        self.assertEqual(req[1]["pous"][2]["code"], "X := 2;")

    def test_retry_limit(self):
        report = dict(history=["a","b","c"], attempts=[])
        build(self.client, self.spec, self.root, "Test", 3, report)
        self.assertEqual(len(report["attempts"]), 1)
        self.assertNotIn("repair", report["attempts"][0])

    def test_unique_patch(self):
        self.pou["code"] = "X := 2;\nX := 2;"
        report = dict(status="compile_failed", history=[], project_name="Test",
                      attempts=[dict(issues=diagnostics(self.failure, self.spec), spec_sha256=fingerprint(self.spec))])
        save(self.root / "report.json", report)
        patch = dict(pou="SBR_Calc", before="X := 2;", after="X := 1;", reason="test")
        save(self.root / "fix.json", patch)
        with self.assertRaisesRegex(ValueError, "unique"):
            revise(self.root, self.spec, self.root / "fix.json", {})

    def test_paths(self):
        for name in ["../Test", "a/b", "COM1", "A:B"]:
            with self.assertRaises(ValueError):
                identifier(name)
        self.pou.pop("code")
        self.pou["sourceFile"] = "../outside.st"
        path = self.root / "spec.json"
        save(path, self.spec)
        with self.assertRaisesRegex(ValueError, "sourceFile"):
            load_spec(path)

    def test_utf8_source(self):
        self.pou.pop("code")
        self.pou["sourceFile"] = "计算.st"
        body = "// 注释\nX := 42;"
        (self.root / "计算.st").write_text(body, encoding="utf-8-sig")
        file = self.root / "spec.json"
        save(file, dict(self.spec, projectPath="unrelated.hcpp"))
        spec = load_spec(file)
        self.assertEqual(spec["pous"][2]["code"], body)
        self.assertNotIn("projectPath", spec)

    def test_missing_artifacts(self):
        (self.root / "A.hcpp").write_bytes(b"PPCH")
        p = self.root / "A_project"
        p.mkdir()
        (p / "A.hcp").touch()
        (p / "Output.prg").write_bytes(b"x")
        comp = dict(gcmModal="H5U", architecture="H530", hcppSize=4,
                    hcpPath=str(p/"A.hcp"), hcppPath=str(self.root/"A.hcpp"),
                    artifacts=[dict(relativePath="Output.prg", sizeBytes=1)])
        with self.assertRaises((OSError, ValueError)):
            check_files(self.root, "A", comp, comp)

    def test_readback_blocks_retain_drift(self):
        cpu = dict(architecture="H530", gcmModal="H5U", hardwareFile="H5U.dll")
        var = dict(name="Count", dataType="INT", retain=True)
        actual = dict(cpu, ok=True, pous=[], structs=[], enums=[],
                      variables=dict(globals=[dict(var, retain=False, tableName="MainVar")], fbInstances=[]))
        with self.assertRaisesRegex(ValueError, "RETAIN"):
            verify(dict(pous=[], variables=[var]), actual, self.root, self.root, cpu)


if __name__ == "__main__":
    unittest.main(verbosity=2)
