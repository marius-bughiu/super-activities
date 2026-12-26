import json
import re
import shutil
import tempfile
import unittest
from pathlib import Path
import templates

FUNCTIONS = {"SuperRuns": ('component:string=""', ["Process", "EndTime"]), "SuperJobTimeline": ('job:string, component:string=""', ["Item"])}


def evaluate(query, parameters=(), **tables):
    """A model of the few operators that the queries in these tests use. It is no KQL engine: it tests the logic of a query, not
    whether Azure accepts it."""
    query = re.sub(r"//[^\n]*", "", query)
    functions = {"iff": lambda test, yes, no: yes if test else no, "isempty": lambda text: not text, "isnotempty": bool, "tostring": str,
                 "replace_string": str.replace, "strcat": lambda *parts: "".join(parts), "real": lambda number: number, "null": None,
                 "equal": lambda one, two: one.lower() == two.lower(), "endswith": lambda text, end: text.lower().endswith(end.lower()),
                 "false": False, "true": True, **dict(parameters)}

    def value(text, row):
        text = re.sub(r"\bnot\(", "(not ", text)
        text = re.sub(r"(\w+) (=~|endswith) (\w+(?:\([^()]*\))?)", lambda part: f"{part[2].replace('=~', 'equal')}({part[1]}, {part[3]})", text)
        # The name of a table in an expression means the values of its first column.
        lists = {name: [next(iter(item.values())) for item in rows] for name, rows in tables.items()}
        return eval(" ".join(text.split()), {"__builtins__": {}}, {**functions, **lists, **row})  # Only the files of this repository get here.

    def named(text):
        name, equals, expression = re.match(r"(\w+)(?: (=) (.*))?$", text, re.S).groups()
        return name, expression if equals else name

    def summarize(rows, text):
        items, keys = text.rsplit(" by ", 1)
        keys, groups = templates.split(keys), {}
        for row in rows:
            groups.setdefault(tuple(row[key] for key in keys), []).append(row)
        for group in groups.values():
            result = {key: group[0][key] for key in keys}
            for item in templates.split(items):
                name, function, text = re.match(r"(?:(\w+) = )?(\w+)\((.*)\)$", item, re.S).groups()
                names = templates.split(text)
                if function in ("arg_min", "arg_max"):
                    best = {"arg_min": min, "arg_max": max}[function](group, key=lambda row: row[names[0]])
                    result.update({key: best[key] for key in names})
                else:
                    result[name] = {"min": min, "max": max, "sum": sum, "count": len}[function]([row[text] if text else 1 for row in group])
            yield result

    def pipeline(text):
        text = re.sub(r"^(?:materialize)?\((.*)\)$", r"\1", text.strip(), flags=re.S)
        source, *steps = templates.split(text, "|")
        if source.startswith("union"):
            rows = [row for part in templates.split(source[len("union"):]) for row in pipeline(part)]
        else:
            rows = tables[re.match(r"\w+", source).group()]
        for step in steps:
            operator, rest = step.split(None, 1)
            if operator == "where":
                rows = [row for row in rows if value(rest, row)]
            elif operator == "extend":
                name, expression = named(rest)
                rows = [{**row, name: value(expression, row)} for row in rows]
            elif operator == "project":
                rows = [{name: value(expression, row) for name, expression in map(named, templates.split(rest))} for row in rows]
            elif operator == "summarize":
                rows = list(summarize(rows, rest))
            elif operator == "distinct":
                rows = [{rest: found} for found in dict.fromkeys(row[rest] for row in rows)]
            elif operator == "order":
                _, column, direction = rest.split()
                rows = sorted(rows, key=lambda row: row[column], reverse=direction == "desc")
            else:
                kind, right, keys = re.match(r"kind=(\w+) (\(.*\)|\w+) on (.*)$", rest, re.S).groups()
                right, keys = pipeline(right), templates.split(keys)
                match = {tuple(row[key] for key in keys): row for row in right}  # The right side of these queries has one row for each key.
                pairs = [(row, match.get(tuple(row[key] for key in keys))) for row in rows]
                if kind == "leftouter":
                    rows = [{**(other or dict.fromkeys(right[0], "")), **row} for row, other in pairs]
                else:
                    rows = [row for row, other in pairs if (other is not None) == {"inner": True, "leftanti": False}[kind]]
        return rows

    *statements, last = query.split(";")
    for statement in statements:
        name, text = re.match(r"\s*let (\w+) = (.*)$", statement, re.S).groups()
        tables[name] = pipeline(text)
    return pipeline(last)


def run(span, start, minutes, state, parent="", instance="main", trace="0a1b", **more):
    return dict(TimeGenerated=start, EndTime=start + minutes, DurationMs=minutes, State=state, Success=state in ("Closed", "Unfinished"),
                ErrorType="" if state in ("Closed", "Unfinished") else "System.Exception", SpanId=span, ParentId=parent, WorkflowInstance=instance,
                OperationId=trace, **{"Job": "0a-1b", "Process": "P", "Version": "1", "Computer": "C", "Robot": "R", "Folder": "F", "WorkflowFile": instance + ".xaml", **more})


def event(name, start, trace, job="", resource="appi"):
    return dict(TimeGenerated=start, Name=name, OperationId=trace, ParentId="", _ResourceId="/providers/components/" + resource,
                Properties={templates.PREFIX + "job.key": job})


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

    def test_top_sorts_by_one_column(self):
        for query in ('SuperRuns() | top 5 by Process desc, EndTime desc', 'SuperRuns() | summarize Jobs = count() by Process\n| top 5 by Jobs, Process\n| take 1'):
            self.assertEqual(["top sorts by one column. Use order by and take."], templates.problems(query, FUNCTIONS), query)
        for query in ("SuperRuns() | top 5 by coalesce(EndTime, now()) desc", "SuperRuns() | top 5 by EndTime desc | project Process, EndTime"):
            self.assertEqual([], templates.problems(query, FUNCTIONS), query)

    def jobs(self, *runs):
        query = (templates.FOLDER / "functions/SuperJobs.kql").read_text(encoding="utf-8")
        results = [evaluate(query, SuperRuns=list(rows)) for rows in (runs, runs[::-1])]
        self.assertEqual(*[sorted(rows, key=lambda row: row["Job"]) for rows in results])
        return [(row["State"], row["Failed"], row["ErrorType"], row["RunTimeMs"], row["Parts"], row["TimeGenerated"], row["EndTime"]) for row in results[0]]

    def test_a_job_has_the_result_of_its_first_instance(self):
        child = run("c", 5, 1, "Faulted", instance="child")
        first, last = run("p1", 0, 10, "Unfinished"), run("p2", 120, 5, "Closed")
        self.assertEqual([("Closed", False, "", 10, 1, 0, 10)], self.jobs(run("p", 0, 10, "Closed")))
        self.assertEqual([("Faulted", True, "System.Exception", 10, 1, 0, 10)], self.jobs(run("p", 0, 10, "Faulted"), run("c", 5, 1, "Closed", instance="child")))
        # An isolated workflow without a trace context does not name its caller.
        self.assertEqual([("Unfinished", False, "", 10, 1, 0, 10)], self.jobs(first, child))
        self.assertEqual([("Closed", False, "", 15, 2, 0, 125)], self.jobs(first, child, last))
        self.assertEqual([("Faulted", True, "System.Exception", 15, 2, 0, 125)], self.jobs(first, run("p2", 120, 5, "Faulted"), run("c", 5, 1, "Closed", instance="child")))

    def test_an_isolated_workflow_gives_no_result_while_its_caller_runs(self):
        child = run("c", 5, 1, "Faulted", parent="p", instance="child")
        self.assertEqual([("Unfinished", False, "")], [row[:3] for row in self.jobs(child)])
        self.assertEqual([("Unfinished", False, "")], [row[:3] for row in self.jobs(child, run("d", 7, 1, "Faulted", instance="other"))])
        self.assertEqual([("Closed", False, "", 10, 1, 0, 10)], self.jobs(child, run("p", 0, 10, "Closed")))
        # The caller of a whole job has its own trace. Without a job key the trace names the job.
        self.assertEqual([("Faulted", True)], [row[:2] for row in self.jobs(run("j", 0, 10, "Faulted", parent="x", trace="ffff"))])
        self.assertEqual([("Faulted", True)], [row[:2] for row in self.jobs(run("j", 0, 10, "Faulted", parent="x", trace="ffff", Job="ffff"))])

    def test_each_job_has_its_own_row(self):
        rows = self.jobs(run("a", 0, 1, "Closed"), run("a", 3, 1, "Faulted", trace="0c1d", Job="0c-1d"))
        self.assertEqual(["Closed", "Faulted"], sorted(row[0] for row in rows))

    def test_a_failed_job_shows_the_exception_that_ended_it(self):
        def reason(error, *faults):
            job = {**run("p", 0, 10, "Faulted"), "ErrorType": error}
            jobs = evaluate((folder / "SuperJobs.kql").read_text(encoding="utf-8"), SuperRuns=[job, run("c", 5, 1, "Faulted", parent="p", instance="child")])
            faults = [dict(TimeGenerated=start, ExceptionType=exception, Activity=activity, Handled=handled, Job="0a-1b", FaultKind="System", ActivityType="Throw", Message="")
                      for start, exception, activity, handled in faults]
            found, = evaluate((folder / "SuperFailedJobs.kql").read_text(encoding="utf-8"), SuperJobs=jobs, SuperFaults=faults)
            return found["ExceptionType"], found["Activity"]

        folder, child = templates.FOLDER / "functions", (5, "System.Exception", "In the isolated workflow", "false")
        # The caller handled this exception and ended itself with Terminate Workflow, or with an exception of its own.
        self.assertEqual(("Terminated", ""), reason("Terminated", child))
        self.assertEqual(("My.Exception", "Own"), reason("My.Exception", (4, "My.Exception", "Own", "false"), child))
        self.assertEqual(("System.Exception", "Own"), reason("System.Exception", (9, "System.Exception", "Own", "false"), child, (10, "System.Exception", "Handled", "true")))

    def timeline(self, job="0A-1B", **tables):
        query = (templates.FOLDER / "functions/SuperJobTimeline.kql").read_text(encoding="utf-8")
        tables = {"SuperRuns": [], "SuperActivities": [], "SuperFaults": [], **tables}
        return [row["Name"] for row in evaluate(query, {"job": job, "component": "appi"}, **tables)]

    def test_the_timeline_shows_the_events_of_a_job_without_a_request(self):
        # The caller does not record its trace, so only events leave. Not every event names its job.
        named, unnamed = event("Named", 2, "caller", "0a-1b"), event("Unnamed", 1, "caller")
        others = [event("Other job", 3, "caller", "0c-1d"), event("Other trace", 4, "ffff"), event("Other resource", 5, "caller", "0a-1b", "other")]
        self.assertEqual(["Unnamed", "Named"], self.timeline(AppEvents=[named, unnamed, *others]))
        self.assertEqual([], self.timeline(AppEvents=[unnamed, *others]))
        # Without a caller the trace ID is the job key.
        self.assertEqual(["Unnamed"], self.timeline(AppEvents=[event("Unnamed", 1, "0a1b"), *others]))
        self.assertEqual([], self.timeline(job="", AppEvents=[named, unnamed, *others]))

    def test_each_item_of_a_job_leads_to_the_events_in_its_trace(self):
        events = [event("Unnamed", 9, "caller"), event("Other job", 3, "caller", "0c-1d"), event("Other trace", 4, "ffff")]
        # A job that still runs has sent activities and exceptions, but no request.
        for table, more in (("SuperRuns", {"Process": "Item"}), ("SuperActivities", {"Activity": "Item", "ActivityType": "Assign"}),
                            ("SuperFaults", {"Activity": "Item", "ExceptionType": "System.Exception", "Handled": "true", "Message": ""})):
            with self.subTest(table=table):
                mine, other = run("a", 5, 1, "Closed", trace="caller", **more), run("b", 6, 1, "Closed", trace="ffff", Job="0c-1d", **more)
                self.assertEqual(["Item", "Unnamed"], self.timeline(AppEvents=events, **{table: [other, mine]}))
                # The other functions show the trace ID as the job of a run without a job key.
                mine["Job"] = "caller"
                self.assertEqual(["Item", "Unnamed"], self.timeline(job="caller", AppEvents=events, **{table: [other, mine]}))

    def test_the_list_of_processes_does_not_need_a_request(self):
        workbook = json.loads((templates.FOLDER / "workbook.json").read_text(encoding="utf-8"))
        query = next(entry["query"] for item in workbook["items"] if item["type"] == 9 for entry in item["content"]["parameters"] if entry["name"] == "Process")
        rows = evaluate(query, SuperRuns=[{"Process": "Ended"}], SuperActivities=[{"Process": "Still runs"}, {"Process": "Ended"}])
        self.assertEqual(["Ended", "Still runs"], [row["Process"] for row in rows])

    def test_the_target_counts_finished_queue_items_only(self):
        workbook = json.loads((templates.FOLDER / "workbook.json").read_text(encoding="utf-8"))
        query = next(item for item in workbook["items"] if item["name"] == "queue-items")["content"]["query"]
        before = query.replace("{Process}", '"*"').split("| summarize")[0]
        items = [{"State": state, "Process": "P"} for state in ("Closed", "Executing", "Faulted")]
        self.assertEqual(["Closed", "Faulted"], [row["State"] for row in evaluate(before, SuperQueueItems=items)])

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
