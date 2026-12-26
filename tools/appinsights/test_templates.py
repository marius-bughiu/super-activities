import json
import shutil
import tempfile
import unittest
from pathlib import Path
import templates

FUNCTIONS = {"SuperRuns": ('component:string=""', ["Process", "EndTime"]), "SuperJobTimeline": ('job:string, component:string=""', ["Item"])}


class TemplateTests(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.folder = Path(folder.name) / "azure-monitor"
        shutil.copytree(templates.FOLDER, self.folder)

    def change(self, name, old, new):
        path = self.folder / name
        text = path.read_text(encoding="utf-8")
        self.assertIn(old, text)
        path.write_text(text.replace(old, new), encoding="utf-8")

    def test_the_shipped_files_have_no_findings(self):
        self.assertEqual([], templates.check_queries(templates.FOLDER))
        self.assertEqual([], templates.check_workbook(templates.FOLDER))
        self.assertEqual([], templates.check_guide(templates.FOLDER, templates.GUIDE.read_text(encoding="utf-8")))

    def test_the_conventions_and_the_sent_dimensions_are_read_from_the_docs(self):
        prefix, sent = templates.PREFIX, templates.sent()
        self.assertTrue({prefix + "job.key", prefix + "queue.name", "error.type", "messaging.operation.name"} <= templates.conventions("1.2.0"))
        self.assertNotIn(prefix + "error.type", templates.conventions("1.2.0"))
        self.assertTrue({prefix + "run.outcome", prefix + "run.transactions.unknown", "error.type"} <= sent["AppRequests"])
        self.assertTrue({prefix + "activity.type", prefix + "queue.name", "messaging.message.id"} <= sent["AppDependencies"])
        self.assertTrue({"DurationMs", prefix + "activity.duration_ms"} <= sent["AppEvents"])
        # The display name is the name of the dependency. The summary goes to a custom event.
        self.assertNotIn(prefix + "activity.display_name", sent["AppDependencies"])
        self.assertIn(prefix + "activity.display_name", sent["AppExceptions"])
        self.assertNotIn(prefix + "run.summary", sent["AppRequests"])

    def test_a_wrong_name_is_a_finding(self):
        for old, new, finding in (
                ("AppRequests\n", "AppRequest\n", "Unknown name: AppRequest"),
                ("State = ResultCode", "State = resultCode", "Unknown name: resultCode"),
                ("run.segment", "run.segments", "AppRequests has no dimension"),
                ("workflow.file", "activity.type", "AppRequests has no dimension"),
                ('Properties["error.type"]', "Properties.error", "Read a dimension with its full name"),
                ("tolong(", "tolng(", "Unknown name: tolng"),
                ("tostring(Properties", "tostring((Properties", "The brackets do not match"),
                ("component) or", "components) or", "Unknown name: components")):
            with self.subTest(new=new):
                shutil.rmtree(self.folder)
                shutil.copytree(templates.FOLDER, self.folder)
                self.change("functions/SuperRuns.kql", old, new)
                self.assertTrue(any(text.startswith(f"SuperRuns: {finding}") for text in templates.check_queries(self.folder)))

    def test_a_dimension_must_be_in_the_conventions(self):
        key = templates.PREFIX + "job.key"
        query = f'AppRequests | where isnotempty(Properties["{key}"])'
        self.assertEqual([], templates.problems(query, {}, (), {"AppRequests": {key}}, {key}))
        self.assertEqual([f"The conventions have no key {key}."], templates.problems(query, {}, (), {"AppRequests": {key}}, set()))
        self.assertEqual([f"This key is outside Properties: {key}"], templates.problems(f'AppRequests | where Name == "{key}"', {}))

    def test_a_function_gets_the_declared_values(self):
        for query in ("SuperRuns()", 'SuperRuns("a") | where Process == "x"', 'SuperJobTimeline("a", "b") | project Item'):
            self.assertEqual([], templates.problems(query, FUNCTIONS), query)
        for query in ("SuperJobTimeline()", 'SuperRuns("a", "b")', "SuperRuns | count", 'SuperRuns("a") | project Item', 'SuperRuns("a'):
            self.assertEqual(1, len(templates.problems(query, FUNCTIONS)), query)

    def test_comments_and_strings_are_no_names(self):
        self.assertEqual([], templates.problems('// Unknown words, "quotes and (brackets\nSuperRuns("Other words // here")', FUNCTIONS))

    def test_a_function_needs_the_version_and_no_relative_time(self):
        self.change("functions/SuperRuns.kql", "// Telemetry conventions 1.2.0.\n", "")
        self.change("functions/SuperJobs.kql", "1.2.0", "1.1.0")
        self.change("functions/SuperFaults.kql", "AppExceptions\n", "AppExceptions\n| where TimeGenerated > ago(1h)\n")
        found = templates.check_queries(self.folder)
        self.assertTrue(any("first line must name the version" in text for text in found))
        self.assertTrue(any("must not use a relative time" in text for text in found))
        self.assertTrue(any("different versions" in text for text in found))

    def test_a_query_that_the_template_does_not_deploy_is_a_finding(self):
        (self.folder / "functions/SuperOther.kql").write_text("AppRequests\n| project Name\n", encoding="utf-8")
        with self.assertRaisesRegex(ValueError, "SuperOther"):
            templates.check_queries(self.folder)

    def test_an_alert_rule_needs_the_measured_column_and_a_time_limit(self):
        self.change("alerts/FailedJobs.kql", "Items = count()", "Failures = count()")
        self.change("alerts/DailyCap.kql", "| where TimeGenerated > ago(1h)\n", "")
        found = templates.check_queries(self.folder)
        self.assertEqual(["DailyCap.kql: The query must limit the time.", "FailedJobs.kql: The query must end with the number of Items."], sorted(found))

    def test_the_workbook_needs_known_parameters_queries_and_names(self):
        workbook = json.loads((self.folder / "workbook.json").read_text(encoding="utf-8"))

        def findings(edit):
            broken = json.loads(json.dumps(workbook))
            edit(broken, next(item for item in broken["items"] if item["name"] == "failed-jobs"))
            (self.folder / "workbook.json").write_text(json.dumps(broken), encoding="utf-8")
            return "\n".join(templates.check_workbook(self.folder))

        self.assertEqual("", findings(lambda book, item: None))
        for edit, finding in (
                (lambda book, item: item["content"].update(query='SuperFailedJobs("{Resource}")'), "Unknown parameter Resource"),
                (lambda book, item: item["content"].update(query='SuperFailedJobs("{Component}") | project Reason'), "Unknown name: Reason"),
                (lambda book, item: item["content"].update(timeContextFromParameter="Range"), "no time range"),
                (lambda book, item: item["content"].update(resourceType="microsoft.insights/components"), "run in the workspace"),
                (lambda book, item: item.update(name="error-rate"), "same name"),
                (lambda book, item: item.update(type=99), "Unknown type"),
                (lambda book, item: book.update(fallbackResourceIds=[]), "placeholder of the workspace"),
                (lambda book, item: book["items"][0]["content"].update(json="1.1.0"), "another version")):
            with self.subTest(finding=finding):
                self.assertIn(finding, findings(edit))

    def test_the_guide_describes_every_function_and_parameter(self):
        page = templates.GUIDE.read_text(encoding="utf-8")
        found = templates.check_guide(self.folder, page.replace("| `SuperJobs", "| `Jobs").replace("silenceInHours", "").replace("```kusto\n", "```kusto\nTypo\n", 1))
        self.assertIn("The guide does not describe SuperJobs.", found)
        self.assertIn("The guide does not describe the parameter silenceInHours.", found)
        self.assertIn("Query in the guide: Unknown name: Typo", found)

    def test_the_compiled_template_must_match_its_files(self):
        def template():
            files = [path.read_text(encoding="utf-8") for path in [*self.folder.glob("*/*.kql"), self.folder / "workbook.json"]]
            return {"variables": {"files": files}, "resources": [{"type": name} for name in sorted(templates.RESOURCES)],
                    "parameters": {"enableAlerts": {"defaultValue": False}, "createResources": {"defaultValue": False},
                                   "actionGroupIds": {"defaultValue": []}, "expectedProcesses": {"defaultValue": []}}}

        templates.check_template(template(), self.folder)
        for change in (lambda t: t["variables"]["files"].pop(), lambda t: t["variables"]["files"].pop(0), lambda t: t["resources"].pop(),
                       lambda t: t["parameters"].update(enableAlerts={"defaultValue": True}),
                       lambda t: t["parameters"].update(actionGroupIds={"defaultValue": ["x"]})):
            broken = template()
            change(broken)
            with self.assertRaises(ValueError):
                templates.check_template(broken, self.folder)


if __name__ == "__main__":
    unittest.main()
