"""Offline regression tests. No AutoShop, PLC, clipboard or private samples needed."""
import json
import subprocess
import tempfile
import unittest
from pathlib import Path

import fe_archive as fe
import review

ROOT = Path(__file__).resolve().parent.parent
ASSETS = ROOT / "assets"
FB = ASSETS / "skillprobe-1.bin"
FC = ASSETS / "fc-skillprobe-plus.bin"


def node(tool, *args, reject=False):
    result = subprocess.run(["node", str(ROOT / "scripts" / tool), *map(str, args)],
                            encoding="utf8", capture_output=True, timeout=15)
    if (result.returncode != 0) != reject:
        raise AssertionError(f"unexpected status {result.returncode} {result.stderr}")
    return result.stderr if reject else result.stdout


def disk_bytes():
    data = FB.read_bytes()
    return data[4 + data[3] * 2:]


class Checks(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.tmp = Path(folder.name)

    def test_captures(self):
        for path in ASSETS.glob("*.bin"):
            with self.subTest(sample=path.name):
                fc = path.name.startswith("fc-")
                tool = "fc-clipboard.js" if fc else "clipboard.js"
                info = json.loads(node(tool, "inspect", path))
                self.assertEqual(info["bytes"], 8192)
                self.assertEqual(info["sha256"], review.digest(path.read_bytes()))
                self.assertIn(" FC " if fc else " FB ", info["format"])
                self.assertTrue(info["decodedBody"].strip())

    def test_wrong_kind(self):
        for tool, sample in [("clipboard.js", FC), ("fc-clipboard.js", FB)]:
            error = node(tool, "inspect", sample, reject=True)
            self.assertIn("flag", error)

    def test_preserve_templates(self):
        source = self.tmp / "body.st"
        for tool, path in [("clipboard.js", ASSETS / "fb-multisegcomp-inout-real.bin"),
                           ("fc-clipboard.js", ASSETS / "fc-maxint-formatted-capture.bin")]:
            before = json.loads(node(tool, "inspect", path))
            text = before["decodedBody"] + "\n// edit"
            source.write_bytes(text.encode("ascii"))
            out = self.tmp / (tool + ".bin")
            node(tool, "build", path, source, out)
            after = json.loads(node(tool, "inspect", out))
            self.assertEqual(text, after["decodedBody"])
            offset = before["bodyOffset"] - 4
            self.assertEqual(out.read_bytes()[:offset], path.read_bytes()[:offset])
            self.assertIn("EEXIST", node(tool, "build", path, source, out, reject=True))

    def build(self, variables, body="Count := 1;", fc=False, reject=False):
        spec = self.tmp / "规格.json"
        out = self.tmp / "output.bin"
        spec.write_text(json.dumps(dict(name="AutoShopTest", variables=variables, body=body)),
                        encoding="utf-8-sig")
        tool = "fc-clipboard.js" if fc else "clipboard.js"
        message = node(tool, "build-block", FC if fc else FB, spec, out, reject=reject)
        if reject:
            self.assertFalse(out.exists())
            return message
        self.assertEqual(json.loads(node(tool, "inspect", out))["decodedBody"], body)
        return out

    def test_fb_boundaries(self):
        out = self.build([dict(name="Count", type="INT", initialValue="-32768"),
                          dict(name="AutoShopValue", type="DINT", initialValue="2147483647")])
        data = out.read_bytes()
        disk = self.tmp / "test.FB"
        disk.write_bytes(data[4 + data[3]*2:])
        self.assertEqual([v.initial_value for v in review.read_fb(disk).variables], ["-32768", "2147483647"])

    def test_fb_rejections(self):
        var = dict(name="Count", type="INT")
        for extra, expected in [({"category": "IN"}, "VAR only"), ({"comment": "ignored"}, "unsupported"),
                                ({"initialValue": "50000"}, "out of range"),
                                ({"type": "DINT", "initialValue": "-2147483649"}, "out of range")]:
            self.assertIn(expected, self.build([{**var, **extra}], reject=True))
        self.assertIn("Duplicate", self.build([var, dict(name="count", type="INT")], reject=True))
        self.assertIn("8192", self.build([var], "a" * 8192, reject=True))

    def test_fc(self):
        var = dict(name="Count", type="INT", category="OUT")
        self.assertIn("initial values", self.build([{**var, "initialValue": "1"}], fc=True, reject=True))
        self.build([var], "Count := 1;\nCount := Count + 1;", fc=True)

    def test_references(self):
        src = """// ::Ignore
x := '::Quoted'; (* ::Fake *) x := ::参数[0].v;
y := "::No"; /* ::skip */ z := ::A + ::A;"""
        self.assertEqual(review.references(src.encode()), {"参数": [2], "A": [3, 3]})

    def test_export_identifiers(self):
        # Reassemble a synthetic outer envelope from a captured definition.
        raw = disk_bytes()
        for label in (b"FB", b"FB200_Auto"):
            name = b"SkillProbe"
            wide = lambda b: b"\xff\xfe\xff" + bytes([len(b)]) + b.decode().encode("utf-16le")
            data = (raw[:217] + bytes([len(label)]) + label + bytes(2) + wide(b"1.0") +
                    b"\x01\0\0\0" + wide(name) + raw[:205] + raw[217:])
            blob = fe.encrypt_archive(data + bytes(-len(data) % 8))
            self.assertEqual(fe.build_archive(blob), blob)
            info = fe.parse_archive(fe.decrypt_archive(fe.build_archive(blob, name="SkillTestX")))
            self.assertEqual((info.archive_name, info.name), (label.decode(), "SkillTestX"))

    def test_audit_and_diff(self):
        p, q = self.tmp / "a", self.tmp / "b"
        p.mkdir()
        q.mkdir()
        source = self.tmp / "body.st"
        source.write_bytes(b"ProbeValue := ::GlobalA;")
        binary = self.tmp / "block.bin"
        node("clipboard.js", "build", FB, source, binary)
        data = binary.read_bytes()
        (p / "probe.FB").write_bytes(disk_bytes())
        (q / "probe.FB").write_bytes(data[4 + data[3]*2:])
        (q / "MAIN.LD").write_bytes(b"")
        table = self.tmp / "globals.csv"
        for name, missing in [("Other", 1), ("globalA", 0)]:
            text = ",".join(review.HEADER_ROW) + f"\n1,{name},INT,,0,保持,公有,,D100,\n"
            table.write_bytes(text.encode("gb18030"))
            report = review.audit(q, [table])
            self.assertEqual(len(report["missing_from_tables"]), missing)
            self.assertEqual(report["other_program_files"], ["MAIN.LD"])
        change = review.compare_projects(p, q)["changed"]["probe.FB"]
        self.assertTrue(change["body_changed"])
        self.assertEqual(change["variables"]["changed"], {})

    def test_partial_scan(self):
        p, q = self.tmp / "before", self.tmp / "after"
        p.mkdir()
        q.mkdir()
        (p / "probe.FB").write_bytes(disk_bytes())
        (q / "probe.FB").write_bytes(disk_bytes()[:240])
        delta = review.compare_projects(p, q)
        self.assertTrue(delta["unreadable_excluded_from_comparison"])
        self.assertEqual(delta["removed"], [])
        self.assertIn("probe.FB", delta["after"]["skipped_fb"])

    def test_csv(self):
        header = ",".join(review.HEADER_ROW)
        row = "1,参数,REAL,,0.0,保持,公有,,D100,"
        text = header + "\r\n" + row + "\r\n"
        first, second = self.tmp / "原.csv", self.tmp / "导回.csv"
        first.write_bytes(text.encode("gb18030"))
        second.write_bytes(text.replace(",", "\t").encode("utf-16"))
        self.assertTrue(review.compare_tables(first, second)["equal_rows"])
        second.write_bytes(text.replace("D100", "D200").encode("gb18030"))
        self.assertEqual(review.compare_tables(first, second)["changed"]["参数"]["软元件地址"], ["D100", "D200"])
        for bad in [text + row, text.replace("1,参数", ",参数.x"), text.replace("D100,", "D100")]:
            second.write_bytes(bad.encode("gb18030"))
            with self.assertRaises(ValueError):
                review.table(second)

    def test_guide(self):
        results = json.loads(node("find-instruction.js", "TONR"))["results"]
        self.assertIn(905, [item["page"] for item in results])


if __name__ == "__main__":
    unittest.main(verbosity=2)
