"""Check the workbook, queries and alert rules of M.Super.AppInsights.Activities against the telemetry conventions.

This is no KQL parser. It finds unknown names of tables, columns, dimensions, functions and parameters, not a wrong type or
a wrong result. With --bicep it also compiles main.bicep, which needs the Bicep CLI of GitHub's Ubuntu image.
"""
import json
import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
FOLDER = ROOT / "src/Super.AppInsights.Activities/tools/azure-monitor"
GUIDE = ROOT / "docs/app-insights-workbook.md"
PREFIX = "io.github.marius_bughiu.super."
# The names that the conventions take from OpenTelemetry. They have no prefix.
STANDARD = ("error.type", "exception.", "host.name", "messaging.", "service.")

# The columns that Microsoft documents and the queries may use.
# https://learn.microsoft.com/en-us/azure/azure-monitor/reference/tables/apprequests and the pages of the other tables
COMMON = set("""TimeGenerated AppRoleInstance AppRoleName AppVersion ItemCount Measurements OperationId OperationName ParentId
    Properties _ResourceId _BilledSize _IsBillable""".split())
TABLES = {
    "AppRequests": COMMON | set("DurationMs Id Name ResultCode Source Success Url".split()),
    "AppDependencies": COMMON | set("Data DependencyType DurationMs Id Name ResultCode Success Target".split()),
    "AppExceptions": COMMON | set("Details ExceptionType InnermostMessage InnermostType OuterMessage OuterType ProblemId SeverityLevel".split()),
    "AppEvents": COMMON | {"Name"},
    # https://learn.microsoft.com/en-us/azure/azure-monitor/logs/monitor-workspace
    "_LogOperation": set("TimeGenerated Category Operation Level Detail _ResourceId".split())}
# Operators and functions of KQL that the queries use. Add one here after checking its name in the KQL reference.
LANGUAGE = set("""ago and arg_max arg_min asc between bin by coalesce contains count countif datetime dcount desc distinct dynamic endswith
    extend false iff in inner int isempty isnotempty isnotnull isnull join kind leftanti leftouter let materialize max min mv expand
    not now null on or order percentile print project real replace_string round startswith strcat string sum summarize take to todouble tolong
    tolower top tostring true typeof union where""".split())
RESOURCES = {
    "Microsoft.OperationalInsights/workspaces", "Microsoft.Insights/components", "Microsoft.Authorization/roleAssignments",
    "Microsoft.OperationalInsights/workspaces/savedSearches", "Microsoft.Insights/workbooks", "Microsoft.Insights/scheduledQueryRules"}


def newest():
    versions = [path.stem for path in (ROOT / "docs/telemetry").glob("*.md")]
    return max(versions, key=lambda text: [int(part) for part in text.split(".")])


def conventions(version):
    """The full keys in the tables of one version of the telemetry conventions."""
    text = (ROOT / f"docs/telemetry/{version}.md").read_text(encoding="utf-8")
    keys = re.findall(r"^\| `([\w.]+)` \|", text, re.M)
    return {key if key.startswith(STANDARD) else PREFIX + key for key in keys}


def sent():
    """The dimensions of each table. A test of the package compares these pages with the items that the exporter sends."""
    page = (ROOT / "docs/security/M.Super.AppInsights.Activities.md").read_text(encoding="utf-8")

    def full(names):
        return {name if name.startswith((*STANDARD, "_MS.")) else PREFIX + name for name in names}

    def row(name, text):
        return full(re.findall(r"`([\w.]+)`", re.search(rf"^\| {name} \| (.*)\|$", text, re.M).group(1)))

    items = page[page.index("The dimensions below start with"):page.index("#### Queue items")]
    queue = page[page.index("#### Queue items"):page.index("### Events")]
    bullets = full(name for line in queue.splitlines() if line.startswith("- ") for name in re.findall(r"`([a-z_.]+)`", line))
    summary = (ROOT / f"docs/telemetry/{newest()}.md").read_text(encoding="utf-8")
    summary = summary[summary.index("\n## Run summary"):summary.index("\n## Metrics")]
    counts = full(re.findall(r"^\| `(run\.[\w.]+)` \|", summary, re.M)) - {PREFIX + "run.summary"}
    common = row("All three", items)
    dependency = common | row("Dependency", items) | bullets
    events = {name for line in re.findall(r"^\| .*$", page[page.index("### Events"):page.index("### Records from other packages")], re.M)
              for cell, prefix in zip(line.split("|")[2:4], ("", PREFIX)) for name in
              ([prefix + key for key in re.findall(r"`([\w.]+)`", cell)])}
    return {"AppRequests": common | row("Request", items) | counts, "AppDependencies": dependency,
            "AppExceptions": dependency | row("Exception", items), "AppEvents": events}


def bare(query):
    """The query without comments and without the content of strings, and its strings."""
    code, strings = [], []
    for part in re.findall(r"//[^\n]*|\"(?:[^\"\\\n]|\\.)*\"|'(?:[^'\\\n]|\\.)*'|[^\"'/]+|/|[\"']", query):
        if part.startswith("//"):
            continue
        if len(part) > 1 and part[0] in "\"'":
            strings.append(part[1:-1])
            part = '""'
        elif part in "\"'":
            raise ValueError("A string has no end.")
        code.append(part)
    return "".join(code), strings


def split(text, separator=","):
    """Split at the separators outside brackets."""
    parts, depth, start = [], 0, 0
    for index, char in enumerate(text):
        depth += (char in "([{") - (char in ")]}")
        if char == separator and depth == 0:
            parts.append(text[start:index].strip())
            start = index + 1
    return [part for part in parts + [text[start:].strip()] if part]


def columns(query):
    """The columns that a function returns. Each one ends with a project operator, or one that keeps the columns."""
    code, _ = bare(query)
    last = code.rsplit("| project ", 1)[1].split("|")[0]
    return [re.match(r"\w+", part).group() for part in split(last)]


def balanced(code):
    stack = []
    for char in code:
        if char in "([{":
            stack.append(")]}"["([{".index(char)])
        elif char in ")]}" and (not stack or stack.pop() != char):
            return False
    return not stack


def problems(query, functions, parameters=(), dimensions=None, keys=None):
    """Everything in a query that no table, function, parameter or statement defines."""
    result = []
    try:
        code, strings = bare(query)
    except ValueError as error:
        return [str(error)]
    if not balanced(code):
        result.append("The brackets do not match.")
    result += ["top sorts by one column. Use order by and take." for order in re.findall(r"\|\s*top\b([^|]*)", code) if len(split(order)) > 1]
    words = set(re.findall(r"(?<![\w.])[A-Za-z_]\w*", code))
    tables = words & TABLES.keys()
    known = LANGUAGE | tables | set(parameters) | set(re.findall(r"(\w+)\s*=(?![=~])", code))
    for table in tables:
        known |= TABLES[table]
    for name in words & functions.keys():
        declared, returned = functions[name]
        known |= {name} | set(returned)
        required = sum("=" not in item for item in split(declared))
        for call in re.finditer(rf"\b{name}\(", code):
            depth, end = 1, call.end()
            while depth and end < len(code):
                depth += (code[end] == "(") - (code[end] == ")")
                end += 1
            if not required <= len(split(code[call.end():end - 1])) <= len(split(declared)):
                result.append(f"{name} gets a wrong number of values.")
        if not re.search(rf"\b{name}\(", code):
            result.append(f"{name} needs brackets.")
    result += [f"Unknown name: {word}" for word in sorted(words - known)]

    used = re.findall(r'\bProperties\["([^"]*)"\]', query)
    if len(re.findall(r"\bProperties\b", code)) != len(used):
        result.append("Read a dimension with its full name, as in Properties[\"name\"].")
    if used and len(tables) != 1:
        result.append("Read the dimensions of one table in each query.")
    elif used:
        result += [f"{table} has no dimension {key}." for table in tables for key in used
                   if key not in (dimensions or {}).get(table, set())]
    if keys is not None:
        result += [f"The conventions have no key {key}." for key in used if key.startswith((PREFIX, "messaging.")) and key not in keys]
    result += [f"This key is outside Properties: {text}" for text in strings if text.startswith(PREFIX) and text not in used]
    return result


def declared(bicep):
    """The functions that main.bicep deploys, with their parameters."""
    rows = re.findall(r"\{ name: '(\w+)', parameters: '([^']*)', query: loadTextContent\('functions/(\w+)\.kql'\) \}", bicep)
    if not rows or any(name != file for name, _, file in rows):
        raise ValueError("main.bicep names a function differently from its file.")
    return {name: text for name, text, _ in rows}


def load(folder):
    """The functions as name: (parameters, columns), in the order in which the template deploys them."""
    listed = declared((folder / "main.bicep").read_text(encoding="utf-8"))
    files = {path.stem for path in folder.glob("functions/*.kql")}
    if files != listed.keys():
        raise ValueError(f"main.bicep and the folder have different functions: {sorted(files ^ listed.keys())}")
    return {name: (text, columns((folder / f"functions/{name}.kql").read_text(encoding="utf-8"))) for name, text in listed.items()}


def names(parameters):
    return [item.split(":")[0].strip() for item in split(parameters)]


def check_queries(folder):
    functions, result, before = load(folder), [], {}
    versions, dimensions = set(), sent()
    for name, (parameters, returned) in functions.items():
        query = (folder / f"functions/{name}.kql").read_text(encoding="utf-8")
        version = re.match(r"// Telemetry conventions (\d+\.\d+\.\d+)\.\n", query)
        if not version:
            result.append(f"{name}: The first line must name the version of the telemetry conventions.")
            continue
        versions.add(version.group(1))
        # Microsoft asks for relative times in the alert rule and not in a function.
        if re.search(r"\b(ago|now)\(", query):
            result.append(f"{name}: A function must not use a relative time.")
        # A later version keeps the stable names. The queries must work with it too.
        keys = conventions(version.group(1)) & conventions(newest())
        result += [f"{name}: {text}" for text in problems(query, before, names(parameters), dimensions, keys)]
        before[name] = parameters, returned
    if len(versions) != 1:
        result.append(f"The functions target different versions: {sorted(versions)}")
    for path in sorted(folder.glob("alerts/*.kql")):
        query = path.read_text(encoding="utf-8")
        for name, value in (("__COMPONENT__", "example"), ("__PROCESSES__", '["A", "B"]'), ("__HOURS__", "26")):
            query = query.replace(name, value)
        result += [f"{path.name}: {text}" for text in problems(query, functions)]
        # main.bicep measures this column, splits by Process and reads at most two days.
        if not re.search(r"\| summarize Items = count\(\)( by Process)?\n$", query):
            result.append(f"{path.name}: The query must end with the number of Items.")
        if "ago(" not in query:
            result.append(f"{path.name}: The query must limit the time.")
    return result


def check_workbook(folder):
    functions, result = load(folder), []
    text = (folder / "workbook.json").read_text(encoding="utf-8")
    workbook = json.loads(text)
    if workbook.get("version") != "Notebook/1.0" or workbook.get("fallbackResourceIds") != ["__WORKSPACE__"]:
        result.append("The workbook must name its version and the placeholder of the workspace.")
    version = re.search(r"Telemetry conventions (\S+)\.\n", (folder / "functions/SuperRuns.kql").read_text(encoding="utf-8")).group(1)
    if f"version {version} of the telemetry conventions" not in text:
        result.append("The workbook names another version of the telemetry conventions.")
    items = workbook["items"]
    if len({item["name"] for item in items}) != len(items):
        result.append("Two items have the same name.")
    parameters = [entry for item in items if item["type"] == 9 for entry in item["content"]["parameters"]]
    defined = {entry["name"] for entry in parameters}
    if len({entry["id"] for entry in parameters}) != len(parameters):
        result.append("Two parameters have the same ID.")
    queries = [(entry["name"], entry) for entry in parameters if "query" in entry]
    for item in items:
        if item["type"] == 3:
            queries.append((item["name"], item["content"]))
        elif item["type"] not in (1, 9):
            result.append(f"{item['name']}: Unknown type {item['type']}")
    for name, content in queries:
        if content.get("queryType") != 0 or content.get("resourceType") != "microsoft.operationalinsights/workspaces":
            result.append(f"{name}: The query must run in the workspace.")
        if content.get("timeContextFromParameter") not in defined:
            result.append(f"{name}: The query has no time range.")
        used = set(re.findall(r"\{(\w+)(?::\w+)?\}", content["query"]))
        result += [f"{name}: Unknown parameter {key}" for key in sorted(used - defined)]
        query = re.sub(r"\{TimeRange:grain\}", "1h", content["query"])
        query = re.sub(r"\{Process\}", '"*"', query)
        query = re.sub(r"\{\w+(:\w+)?\}", "1", query)
        result += [f"{name}: {text}" for text in problems(query, functions)]
    return result


def check_guide(folder, page):
    """The guide must describe each function and rule, and its queries must be valid."""
    functions, result = load(folder), []
    result += [f"The guide does not describe {name}." for name in functions if f"| `{name}" not in page]
    bicep = (folder / "main.bicep").read_text(encoding="utf-8")
    result += [f"The guide does not describe the parameter {name}." for name in re.findall(r"^param (\w+) ", bicep, re.M) if not re.search(rf"\b{name}\b", page)]
    for query in re.findall(r"```kusto\n(.*?)```", page, re.S):
        result += [f"Query in the guide: {text}" for text in problems(query, functions)]
    return result


def check_template(template, folder):
    """Compare the compiled template with the files that it loads."""
    resources = template["resources"]
    items = resources.values() if isinstance(resources, dict) else resources
    types = {item["type"] for item in items if not item.get("existing")}
    if types != RESOURCES:
        raise ValueError(f"The template creates other resources: {sorted(types ^ RESOURCES)}")
    text = json.dumps(template)
    for path in [*folder.glob("*/*.kql"), folder / "workbook.json"]:
        if json.dumps(path.read_text(encoding="utf-8"))[1:-1] not in text:
            raise ValueError(f"The template does not deploy {path.name}.")
    defaults = {name: value.get("defaultValue") for name, value in template["parameters"].items()}
    if defaults["enableAlerts"] is not False or defaults["createResources"] is not False or defaults["actionGroupIds"] or defaults["expectedProcesses"]:
        raise ValueError("Alert rules and new resources must stay off by default.")


def main():
    found = check_queries(FOLDER) + check_workbook(FOLDER) + check_guide(FOLDER, GUIDE.read_text(encoding="utf-8"))
    if found:
        sys.exit("\n".join(found))
    print("The names in the queries match the tables and the telemetry conventions. No query has run.")
    if "--bicep" in sys.argv[1:]:
        sys.path.insert(0, str(ROOT / "tools/siem"))
        import bicep
        check_template(bicep.compiled(str(FOLDER / "main.bicep")), FOLDER)
        print("The Azure template compiles without a warning.")


if __name__ == "__main__":
    main()
