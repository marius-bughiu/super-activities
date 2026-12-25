import json
import unittest
import bicep


class BicepTests(unittest.TestCase):
    def template(self):
        columns = json.loads((bicep.FOLDER / "columns.json").read_text(encoding="utf-8"))
        queries = [path.read_text(encoding="utf-8") for path in bicep.FOLDER.glob("parsers/*.kql")]
        return {"variables": {"$fxv#0": columns, "functions": queries},
                "resources": [{"type": name} for name in sorted(bicep.RESOURCES)]}

    def test_warnings_and_errors_are_findings(self):
        text = "/x/main.bicep(3,7) : Warning no-unused-params: text\n/x/main.bicep(4,1) : Error BCP018: text\nBuild done"
        self.assertEqual(2, len(bicep.findings(text)))
        self.assertEqual([], bicep.findings("WARNING: a new version is available\n"))

    def test_the_compiled_template_must_match_its_files(self):
        bicep.check(self.template(), bicep.FOLDER)
        symbolic = self.template()
        symbolic["resources"] = {str(i): item for i, item in enumerate(symbolic["resources"])}
        symbolic["resources"]["workspace"] = {"type": "Other", "existing": True}
        bicep.check(symbolic, bicep.FOLDER)
        for change in (lambda t: t["variables"]["$fxv#0"].pop(), lambda t: t["variables"]["functions"].pop(), lambda t: t["resources"].pop()):
            broken = self.template()
            change(broken)
            with self.assertRaises(ValueError):
                bicep.check(broken, bicep.FOLDER)


if __name__ == "__main__":
    unittest.main()
