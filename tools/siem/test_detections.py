import json
import re
import unittest
import uuid
from pathlib import Path

import sigma

ROOT = Path(__file__).resolve().parents[2]
FOLDER = ROOT / "detections"
PREFIX = "io.github.marius_bughiu.super."
SCHEMA = json.loads((ROOT / "docs/telemetry/security/1.2.0.schema.json").read_text(encoding="utf-8"))
COLUMNS = json.loads((ROOT / "src/Super.Siem.Activities/tools/sentinel/columns.json").read_text(encoding="utf-8"))
EVENTS = set(SCHEMA["properties"][PREFIX + "security.event"]["examples"])
ARGUMENT = re.compile(r"^io\.github\.marius_bughiu\.super\.activity\.argument\.[A-Za-z][A-Za-z0-9_-]{0,63}$")
# ATT&CK v20. The old T1562.001 is T1685 since v19.
TECHNIQUES = {
    "t1059.001": {"execution"}, "t1098.003": {"persistence", "privilege-escalation"}, "t1136.003": {"persistence"},
    "t1485": {"impact"}, "t1555.006": {"credential-access"}, "t1567.004": {"exfiltration"}, "t1685": {"defense-impairment"}}

RULES = {path.stem: sigma.load(path) for path in sorted((FOLDER / "sigma").glob("*.yml"))}
QUERIES = {path.stem: path.read_text(encoding="utf-8") for path in sorted((FOLDER / "sentinel").glob("*.kql"))}
SAMPLES = {path.stem: json.loads(path.read_text(encoding="utf-8")) for path in sorted((FOLDER / "samples").glob("*.json"))}


def known(field):
    return field in SCHEMA["properties"] or ARGUMENT.match(field) is not None


def problems(event):
    """What is wrong with a record. Covers the parts of the schema that the samples need."""
    found = [f"missing {name}" for name in SCHEMA["required"] if name not in event]
    for name, value in event.items():
        if not known(name):
            found.append(f"unknown {name}")
            continue
        rule = SCHEMA["properties"].get(name, {"type": "string", "maxLength": 256})
        if "$ref" in rule:
            rule = SCHEMA["$defs"][rule["$ref"].rsplit("/", 1)[1]]
        types = {"string": str, "integer": int, "number": (int, float), "boolean": bool}
        if "type" in rule and (not isinstance(value, types[rule["type"]]) or isinstance(value, bool) != (rule["type"] == "boolean")):
            found.append(f"wrong type of {name}")
        elif "enum" in rule and value not in rule["enum"]:
            found.append(f"wrong value of {name}: {value}")
        elif isinstance(value, str) and (len(value) > rule.get("maxLength", 4096) or not re.search(rule.get("pattern", ""), value)):
            found.append(f"wrong text of {name}: {value}")
    for name, others in SCHEMA["dependentRequired"].items():
        found += [f"{name} needs {other}" for other in others if name in event and other not in event]
    if event.get(PREFIX + "security.event") not in EVENTS:
        found.append("unknown event")
    return found


def stanzas(name):
    """The stanzas of a Splunk configuration file. A backslash at the end of a line continues it."""
    result, current = {}, None
    text = (FOLDER / "splunk/default" / name).read_text(encoding="utf-8").replace("\\\n", "\n\0")
    for line in text.split("\n"):
        if line.startswith("\0"):
            current[key] += " " + line[1:]
        elif re.match(r"\[.+\]$", line):
            current = result.setdefault(line[1:-1], {})
        elif line and not line.startswith("#"):
            key, value = line.split(" = ", 1)
            if key in current:
                raise ValueError(f"{key} is there twice")
            current[key] = value
    return result


def event_names(text):
    return set(re.findall(r'"((?:%s)\.[a-z_]+)"' % "|".join(sorted({name.split(".")[0] for name in EVENTS})), text))


class EvaluatorTests(unittest.TestCase):
    def rule(self, condition, **selections):
        return {"detection": {**selections, "condition": condition}}

    def test_text_ignores_case_and_a_list_is_a_choice(self):
        rule = self.rule("a", a={"x": ["One", "t*o"], "y": 2})
        self.assertTrue(sigma.matches(rule, {"x": "one", "y": 2}))
        self.assertTrue(sigma.matches(rule, {"x": "TWOO", "y": 2}))
        for event in ({"x": "three", "y": 2}, {"x": "one", "y": 3}, {"x": "one"}, {}):
            self.assertFalse(sigma.matches(rule, event))

    def test_a_boolean_is_not_a_number(self):
        self.assertTrue(sigma.matches(self.rule("a", a={"x": False}), {"x": False}))
        self.assertFalse(sigma.matches(self.rule("a", a={"x": False}), {"x": 0}))
        self.assertFalse(sigma.matches(self.rule("a", a={"x": 1}), {"x": True}))

    def test_the_condition_follows_the_order_of_sigma(self):
        event = {"x": 1}
        on, off = {"x": 1}, {"x": 2}
        for condition, expected in (("a or b and b", True), ("(a or b) and b", False), ("not b and a", True), ("a and not (a or b)", False),
                                    ("1 of s_*", True), ("all of s_*", False), ("not 1 of s_*", False)):
            self.assertEqual(expected, sigma.matches(self.rule(condition, a=on, b=off, s_1=on, s_2=off), event), condition)

    def test_everything_unknown_is_an_error(self):
        for condition in ("a and", "a b", "(a", "missing", "1 of missing*", "a | count() > 5"):
            with self.assertRaises(ValueError, msg=condition):
                sigma.matches(self.rule(condition, a={"x": 1}), {"x": 1})
        for selection in ({"x|contains": "a"}, {"x": None}, {"x": "a\\*"}, {"x": []}, {"x": ["a", None]}, ["text"], {}):
            # The first event has the field, and the second one never reaches it.
            for event in ({"x": "a"}, {}):
                with self.assertRaises(ValueError, msg=str(selection)):
                    sigma.matches(self.rule("a", a=selection), event)
        with self.assertRaises(ValueError):
            sigma.matches(self.rule("a and not b", a={"x": "a"}, b={"x": "b", "y": None}), {"x": "a"})

    def test_a_correlation_counts_different_values_in_a_moving_period(self):
        def event(second, value, user="u"):
            return {PREFIX + "security.time": f"2026-03-19T10:00:{second:02}.0000000Z", "user": user, "id": value}
        base = {**self.rule("a", a={"id": "*"}), "name": "base"}
        rule = [{"correlation": {"type": "value_count", "rules": ["base"], "group-by": ["user"], "timespan": "10s",
                                 "condition": {"field": "id", "gte": 3}}}, base]
        self.assertEqual([("u",)], sigma.alerts(rule, [event(12, "c"), event(8, "b"), event(5, "a")]))
        self.assertEqual([], sigma.alerts(rule, [event(1, "a"), event(8, "b"), event(12, "c")]))
        self.assertEqual([], sigma.alerts(rule, [event(1, "a"), event(2, "b"), event(3, "b")]))
        self.assertEqual([], sigma.alerts(rule, [event(1, "a"), event(2, "b"), event(3, "c", "other")]))
        rule[0]["correlation"]["type"] = "temporal"
        with self.assertRaises(ValueError):
            sigma.alerts(rule, [])


class RuleTests(unittest.TestCase):
    def test_each_rule_explains_itself(self):
        ids = []
        for name, documents in RULES.items():
            with self.subTest(name):
                self.assertRegex(name, r"^[a-z0-9_]{10,70}$")
                rule = documents[0]
                self.assertEqual("correlation" in rule, name.startswith("mr_"))
                self.assertEqual("correlation" in rule, len(documents) > 1)
                self.assertEqual("experimental", rule["status"])
                self.assertIn(rule["level"], ("low", "medium", "high"))
                self.assertIn("What to do: ", rule["description"])
                self.assertTrue(rule["falsepositives"])
                self.assertRegex(str(rule["date"]), r"^20\d\d-\d\d-\d\d")
                tags = {tag.split(".", 1)[1] for tag in rule.get("tags", [])}
                techniques = tags & set(TECHNIQUES)
                self.assertEqual(tags - techniques, set().union(*(TECHNIQUES[item] for item in techniques)))
                for document in documents:
                    ids.append(document["id"])
                    self.assertEqual(4, uuid.UUID(document["id"]).version)
                    self.assertLessEqual(len(document["title"]), 256)
                    if "detection" in document:
                        self.assertEqual({"product", "service", "definition"}, set(document["logsource"]))
                        self.assertEqual("super_activities", document["logsource"]["product"])
        self.assertEqual(len(ids), len(set(ids)))

    def test_each_link_to_our_docs_has_a_target(self):
        for name, documents in RULES.items():
            for link in documents[0]["references"]:
                if "/blob/main/" in link:
                    path, _, anchor = link.split("/blob/main/")[1].partition("#")
                    text = (ROOT / path).read_text(encoding="utf-8")
                    anchors = {re.sub(r"[^\w\- ]", "", line.lstrip("# ")).lower().replace(" ", "-")
                               for line in text.splitlines() if line.startswith("#")}
                    self.assertTrue(not anchor or anchor in anchors, f"{name}: {link}")

    def test_each_field_and_value_is_in_the_record_format(self):
        for name, documents in RULES.items():
            with self.subTest(name):
                fields = list(documents[0].get("fields", []))
                if "correlation" in documents[0]:
                    fields += documents[0]["correlation"]["group-by"] + [documents[0]["correlation"]["condition"]["field"]]
                for detection in (document["detection"] for document in documents if "detection" in document):
                    for selection in (value for key, value in detection.items() if key != "condition"):
                        for field, values in selection.items():
                            fields.append(field)
                            allowed = EVENTS if field == PREFIX + "security.event" else SCHEMA["properties"].get(field, {}).get("enum")
                            if allowed:
                                self.assertLessEqual(set(values if isinstance(values, list) else [values]), set(allowed))
                    self.assertTrue(any(PREFIX + "security.event" in selection for selection in detection.values() if isinstance(selection, dict)))
                self.assertEqual([], [field for field in fields if not known(field)])

    def test_each_policy_reason_is_in_the_record_format(self):
        reasons = set(SCHEMA["properties"][PREFIX + "security.policy_reason"]["examples"])
        text = json.dumps([RULES["policy_document_rejected"], RULES["policy_not_enforced"]])
        used = {value for block in re.findall(r'policy_reason": \[(.*?)\]', text) for value in re.findall(r'"(\w+)"', block)}
        self.assertEqual(9, len(used))
        self.assertLessEqual(used, reasons)

    def test_each_rule_finds_its_sample_and_nothing_else(self):
        for name, documents in RULES.items():
            with self.subTest(name):
                sample = SAMPLES[name]
                found = sigma.alerts(documents, sample["match"])
                self.assertEqual(1 if "correlation" in documents[0] else len(sample["match"]), len(found))
                self.assertTrue(sample["no_match"])
                self.assertEqual([], sigma.alerts(documents, sample["no_match"]))

    def test_an_event_that_arrives_twice_counts_once(self):
        for name in ("mr_orchestrator_mass_deletion", "mr_robot_repeated_credential_failures"):
            self.assertEqual([], sigma.alerts(RULES[name], SAMPLES[name]["match"][1:] * 2))


class SampleTests(unittest.TestCase):
    def test_each_rule_and_query_has_a_sample(self):
        copies = {"mass_deletion", "repeated_credential_failures"}
        self.assertLessEqual(copies, set(QUERIES))
        for name in copies:
            self.assertTrue({"mr_orchestrator_" + name, "mr_robot_" + name} & set(RULES))
        self.assertEqual(set(SAMPLES), set(RULES) | set(QUERIES) - copies)
        for name in set(QUERIES) - copies:
            self.assertTrue(SAMPLES[name]["expected"])

    def test_each_sample_is_a_valid_record(self):
        for name, sample in SAMPLES.items():
            for event in sample["match"] + sample["no_match"]:
                self.assertEqual([], problems(event), name)
        for name, sample in SAMPLES.items():
            for part in ("match", "no_match"):
                ids = [event[PREFIX + "security.id"] for event in sample[part]]
                self.assertEqual(len(ids), len(set(ids)))

    def test_the_check_finds_an_invalid_record(self):
        event = SAMPLES["orchestrator_user_added"]["match"][0]
        for change in ({"other": "x"}, {PREFIX + "security.outcome": "Success"}, {PREFIX + "security.event": "user.login"},
                       {PREFIX + "security.category_uid": True}, {PREFIX + "job.key": "x"}, {PREFIX + "policy.id": "Demo"}):
            self.assertTrue(problems({**event, **change}), change)


class QueryResultTests(unittest.TestCase):
    """The native queries cannot run here. These short copies of their logic check that each sample has the expected result."""

    def rows(self, name, part):
        short = {"security.event": "event", "security.time": "time", "workflow.instance.id": "own", "job.key": "job",
                 "activity.argument.AssetName": "asset", "activity.argument.RequestUrl": "url"}
        names = {**{PREFIX + key: value for key, value in short.items()}, "host.name": "host", "service.name": "app"}
        return [{**event, **{value: event.get(key) for key, value in names.items()}} for event in SAMPLES[name][part]]

    def check(self, name, result):
        self.assertEqual(sorted(SAMPLES[name]["expected"]), sorted(result(self.rows(name, "match"))))
        self.assertEqual([], sorted(result(self.rows(name, "no_match"))))

    def test_jobs_without_security_events(self):
        self.check("jobs_without_security_events", lambda rows: {row["job"] for row in rows if row["event"] == "job.started"}
                   - {row["job"] for row in rows if row["own"]})

    def test_silent_robot(self):
        def result(rows):
            last, jobs = {}, {}
            for row in rows:
                machine = row["host"].split(".")[0].lower()
                if row["own"]:
                    last[machine] = max(last.get(machine, ""), row["time"])
                elif row["event"] == "job.started" and row["time"] > "2026-03-18T12":
                    jobs.setdefault(machine, []).append(row["host"])
            return [hosts[0] for machine, hosts in jobs.items()
                    if len(hosts) >= 3 and last.get(machine, last.get(machine[:15], "9")) < "2026-03-18T12"]
        self.check("silent_robot", result)

    def assets(self, name, rows):
        """The reads with a name, each with the folder and the name of its asset. The query says which fields hold the folder."""
        columns = {column["name"]: column["field"] for column in COLUMNS}
        fields = [PREFIX + "activity.argument." + argument if argument else columns[column] for argument, column in
                  re.findall(r"tostring\(ActivityArguments\.(\w+)\)|(\w+)", re.search(r"Folder = coalesce\((.+)\)\n", QUERIES[name]).group(1))]
        self.assertEqual(fields, re.findall(r"'([^']+)'", stanzas("props.conf")["super:security"]["EVAL-asset_folder"]))
        return [(next((row[field] for field in fields if field in row), ""), row["asset"], row) for row in rows if row["asset"]]

    def test_many_credentials_in_one_job(self):
        def result(rows):
            jobs = {}
            for folder, asset, row in self.assets("many_credentials_in_one_job", rows):
                jobs.setdefault(row["job"], set()).add((folder, asset))
            return [job for job, assets in jobs.items() if len(assets) >= 10]
        self.assertIn('Assets = dcount(strcat(Folder, "/", Asset))', QUERIES["many_credentials_in_one_job"])
        self.check("many_credentials_in_one_job", result)

    def test_new_credential_for_process(self):
        def result(rows):
            reads = [(row["app"], folder, asset, row["time"] > "2026-03-19T11") for folder, asset, row in self.assets("new_credential_for_process", rows)]
            known = {read[:3] for read in reads if not read[3]}
            return {read[2] for read in reads if read[3] and read[:3] not in known and read[0] in {item[0] for item in known}}
        self.assertIn("on ServiceName, Asset, Folder", QUERIES["new_credential_for_process"])
        self.check("new_credential_for_process", result)

    def test_new_web_host_for_process(self):
        expressions = [re.search(r'extract\(@"([^"]+)"', QUERIES["new_web_host_for_process"]).group(1),
                       re.search(r'rex field=request_url "([^"]+)"', stanzas("savedsearches.conf")["UiPath process called a new web host"]["search"])
                       .group(1).replace("?<web_host>", "")]
        self.assertEqual(expressions[0], expressions[1])

        def result(rows):
            hosts = {recent: {re.search(expressions[0], row["url"]).group(1).lower() for row in rows if (row["time"] > "2026-03-19T11") == recent}
                     for recent in (True, False)}
            return hosts[True] - hosts[False]
        self.check("new_web_host_for_process", result)
        for url, host in (("https://user:secret@example.com:8080/a", "example.com"), ("https://example.com?a=https://other.example", "example.com"),
                          ("http://[2001:db8::1]:80", "[2001:db8::1]")):
            self.assertEqual(host, re.search(expressions[0], url).group(1))


class SentinelTests(unittest.TestCase):
    def test_any_event_of_the_forwarder_is_a_sign_of_life(self):
        # The run events are missing if Super Initialize does not request them.
        searches = stanzas("savedsearches.conf")
        for query in (QUERIES["jobs_without_security_events"], QUERIES["silent_robot"]):
            self.assertIn("isnotempty(WorkflowInstanceId)", query)
            self.assertFalse(any(name.startswith("run.") for name in event_names(query)))
        for title in ("UiPath jobs without security events", "UiPath robot stopped sending security events"):
            self.assertIn("OR workflow_instance=*)", searches[title]["search"])
            self.assertNotIn("run.", searches[title]["search"])

    def test_the_period_covers_orchestrator_events_that_arrive_late(self):
        # Azure Monitor replaces a TimeGenerated of more than two days ago. An event up to that age keeps it.
        template = (FOLDER / "sentinel/rules.bicep").read_text(encoding="utf-8")
        periods = {name: int(days) for name, days in re.findall(r"file: '(\w+)'.*?period: 'P(\d+)D'", template, re.S)}
        for name, query in QUERIES.items():
            if {"orchestrator.audit", "job.started"} & event_names(query):
                self.assertGreater(periods[name], 2, name)
        self.assertIn(f"let Lookback = {periods['jobs_without_security_events'] - 1}d;", QUERIES["jobs_without_security_events"])

    def test_each_query_uses_columns_of_the_table(self):
        columns = {column["name"] for column in COLUMNS} | {"TimeGenerated"}
        for name, query in QUERIES.items():
            with self.subTest(name):
                self.assertTrue(query.startswith("// "))
                code = re.sub(r"(?m)^\s*//.*$", "", query)
                self.assertTrue(event_names(code))
                self.assertLessEqual(event_names(code), EVENTS)
                text = re.sub(r'"[^"]*"', '""', code)
                for opening, closing in ("()", "[]", "{}"):
                    self.assertEqual(text.count(opening), text.count(closing))
                own = set(re.findall(r"\b([A-Z]\w*) =(?!=)", text))
                # A name after a dot is a part of ActivityArguments.
                used = set(re.findall(r"(?<![\w.])([A-Z]\w*)", text))
                self.assertEqual(set(), used - own - columns - {"SuperSecurity_CL"})
                self.assertLessEqual(set(re.findall(r"\.([A-Z]\w*)", text)), {"AssetName", "FolderPath", "OrchestratorFolderPath", "RequestUrl"})

    def test_a_counting_query_groups_like_its_sigma_rule(self):
        # One more column can split a group. A suspended job, for example, can continue on another Robot.
        columns = {column["field"]: column["name"] for column in COLUMNS}
        pairs = [(name, rule) for name, query in QUERIES.items() for rule in re.findall(r"sigma/(mr_\w+)\.yml", query)]
        self.assertEqual({name for name in RULES if name.startswith("mr_")}, {rule for _, rule in pairs})
        for name, rule in pairs:
            with self.subTest(name):
                correlation = RULES[rule][0]["correlation"]
                group, = re.findall(r"\n    by (.+)\n", QUERIES[name])
                self.assertEqual(", ".join(columns[field] for field in correlation["group-by"]),
                                 group.replace(f", Period = bin(EventTime, {correlation['timespan']})", ""))
                self.assertIn(f"let Threshold = {correlation['condition']['gte']};", QUERIES[name])

    def test_the_template_deploys_each_query(self):
        template = (FOLDER / "sentinel/rules.bicep").read_text(encoding="utf-8")
        self.assertEqual(sorted(QUERIES), sorted(re.findall(r"loadTextContent\('(\w+)\.kql'\)", template)))
        self.assertEqual(sorted(QUERIES), sorted(re.findall(r"file: '(\w+)'", template)))
        frequencies = re.findall(r"loadTextContent\('(\w+)\.kql'\).*?frequency: '(\w+)'", template, re.S)
        for name, frequency in frequencies:
            expected = "let Silence = 24h;" if frequency == "P1D" else "let Frequency = 1h;"
            self.assertIn(expected, QUERIES[name], frequency)

    def test_the_pipeline_has_each_column(self):
        pipeline, = sigma.load(FOLDER / "pipelines/sentinel.yml")
        mapping = pipeline["transformations"][0]["mapping"]
        self.assertEqual({column["field"]: column["name"] for column in COLUMNS if not column["field"].endswith("*")}, mapping)
        for name, documents in RULES.items():
            if "correlation" not in documents[0]:
                fields = {field for key, selection in documents[0]["detection"].items() if key != "condition" for field in selection}
                self.assertLessEqual(fields, set(mapping), name)
        replace, embed = pipeline["postprocessing"]
        self.assertEqual("SuperSecurity_CL\n| where ", embed["prefix"])
        # The Kusto plugin writes =~ for text and for booleans.
        for column in COLUMNS:
            for value in ("true", "false"):
                expected = "==" if column["type"] == "boolean" else "=~"
                self.assertEqual(f"{column['name']} {expected} {value}", re.sub(replace["pattern"], replace["replacement"], f"{column['name']} =~ {value}"))


class SplunkTests(unittest.TestCase):
    def test_each_short_name_comes_from_the_record_format(self):
        props = stanzas("props.conf")
        self.assertEqual(["super:security"], list(props))
        fields = [field for value in props["super:security"].values() for field in re.findall(r"'([^']+)'", value)]
        self.assertGreater(len(fields), 15)
        self.assertEqual([], [field for field in fields if not known(field)])

    def test_the_short_names_mean_the_same_as_in_the_collector(self):
        props = stanzas("props.conf")["super:security"]
        guide = (ROOT / "docs/splunk.md").read_text(encoding="utf-8")
        rows = re.findall(r"(?m)^\| `(\w+)` \| `([a-z_.]+)`(?:, the process name)? \|", guide)
        self.assertEqual(6, len(rows))
        for name, field in rows:
            self.assertIn(props["EVAL-" + name], (f"'{field}'", f"'{PREFIX}{field}'"))
        encoder = (ROOT / "src/Super.Siem.Activities/HecEvent.cs").read_text(encoding="utf-8")
        remote = re.findall(r'"(\w+)"', re.search(r"string\[\] Remote = \[(.*?)\]", encoder).group(1))
        other = f"""match('{PREFIX}security.event', "^({'|'.join(remote)})[.]")"""
        self.assertEqual(f"if({other}, 'host.name', null())", props["EVAL-src"])
        self.assertEqual(f"if({other}, null(), 'host.name')", props["EVAL-dest"])
        listed = re.findall(r"(?m)^\| `(\w+)` \| (?:`host\.name`|Always)", guide)
        self.assertEqual({"dest", "src", "vendor_product"}, set(listed))
        self.assertLessEqual(set(listed), {name[5:] for name in props if name.startswith("EVAL-")})

    def test_each_search_uses_known_fields_and_events(self):
        names = {key[5:] for key in stanzas("props.conf")["super:security"] if key.startswith("EVAL-")}
        words = set("""search IN AND OR AS by if null like stats eventstats eval where table max min count dc values rex field lower substr len coalesce split mvindex
            convert ctime fillnull value isnotnull relative_time now _time _indextime super_security""".split())
        searches = stanzas("savedsearches.conf")
        self.assertEqual(5, len(searches))
        for title, search in searches.items():
            with self.subTest(title):
                self.assertEqual("1", search["disabled"])
                self.assertEqual("1", search["enableSched"])
                self.assertTrue(search["description"])
                query = search["search"]
                self.assertTrue(query.startswith("`super_security` "))
                self.assertTrue(event_names(query))
                self.assertLessEqual(event_names(query), EVENTS)
                text = re.sub(r'"[^"]*"', '""', query)
                self.assertEqual(text.count("("), text.count(")"))
                own = set(re.findall(r"(?:eval |, )(\w+)=(?!=)", text)) | set(re.findall(r"AS (\w+)", text)) | set(re.findall(r"\?<(\w+)>", query))
                used = set(re.findall(r"[A-Za-z_]\w*", text))
                self.assertEqual(set(), used - own - names - words)

    def test_the_macro_and_the_titles_belong_together(self):
        self.assertEqual({"super_security"}, set(stanzas("macros.conf")))
        template = (FOLDER / "sentinel/rules.bicep").read_text(encoding="utf-8")
        titles = re.findall(r"\n    name: '([^']+)'", template)
        self.assertLessEqual(set(stanzas("savedsearches.conf")), set(titles))


class GuideTests(unittest.TestCase):
    def test_the_guide_lists_each_file(self):
        guide = (FOLDER / "README.md").read_text(encoding="utf-8")
        files = {path.relative_to(FOLDER).as_posix() for path in (FOLDER / "sigma").iterdir()} | {f"sentinel/{name}.kql" for name in QUERIES}
        self.assertEqual(files, set(re.findall(r"\]\(((?:sigma|sentinel)/\w+\.(?:yml|kql))\)", guide)))


if __name__ == "__main__":
    unittest.main()
