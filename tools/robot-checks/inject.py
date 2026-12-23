"""Install the local Super tool, inject fresh projects, and check them with the UiPath CLI."""
import argparse
import json
import os
from pathlib import Path
import shutil
import subprocess
import uuid
from xml.parsers import expat
from zipfile import ZipFile

import check

FIXTURES = Path(__file__).with_name("inject")
POLICY = Path(__file__).resolve().parents[2] / "docs" / "RuleConfig.json"
ENTRIES = ("Main.xaml", "Flow.xaml", "FlowRef.xaml", "Framework.xaml")
TEST_CASE = "Tests/Check.xaml"
TARGETS = (*ENTRIES, TEST_CASE)
LANGUAGES = ("VisualBasic", "CSharp")


def project(output, platform, language, library=False):
    kind = ("Library" if library else "Inject") + language
    folder = check.project(output, kind, "net8.0", platform, "")
    path = folder / "project.json"
    manifest = json.loads(path.read_text(encoding="utf-8"))
    manifest.update(dependencies={}, expressionLanguage=language)
    if library:
        manifest["designOptions"]["outputType"] = "Library"
    else:
        for entry in ENTRIES[1:]:
            key = uuid.uuid5(uuid.NAMESPACE_URL, f"{folder.name}/{entry}")
            manifest["entryPoints"].append({"filePath": entry, "uniqueId": str(key), "input": [], "output": []})
        manifest["designOptions"]["fileInfoCollection"] = [{
            "fileName": TEST_CASE, "editingStatus": "Publishable",
            "testCaseId": str(uuid.uuid5(uuid.NAMESPACE_URL, f"{folder.name}/{TEST_CASE}")),
        }]
        shutil.copytree(FIXTURES, folder, dirs_exist_ok=True)
        if language == "CSharp":
            main = folder / "Main.xaml"
            source = main.read_text(encoding="utf-8").replace('="VB"', '="C#"').replace(" &amp; ", " + ")
            main.write_text(source, encoding="utf-8")
    path.write_text(json.dumps(manifest, indent=2) + "\n", encoding="utf-8")
    return folder


def check_tool_bundle(feed, version):
    """Verify that the offline tool and UiPath consume the same portable binaries."""
    with ZipFile(feed / f"M.Super.Cli.{version}.nupkg") as tool:
        for package in (check.CORE, check.ABSTRACTIONS):
            dll = package.removeprefix("M.") + ".dll"
            bundled = f"tools/net10.0/any/{dll}"
            with ZipFile(feed / f"{package}.{version}.nupkg") as library:
                if (tool.namelist().count(bundled) != 1 or
                        tool.read(bundled) != library.read(f"lib/net6.0/{dll}")):
                    raise ValueError(f"CLI must bundle the local {package} assembly")


def install(output, config, version):
    tools = output / "tools"
    subprocess.run(["dotnet", "tool", "install", "M.Super.Cli", "--version", version,
                    "--configfile", str(config), "--tool-path", str(tools)],
                   env={**os.environ, "NUGET_PACKAGES": str(output / "tool-packages")}, check=True, timeout=120)
    return tools / ("super.exe" if os.name == "nt" else "super")


def command(tool, folder, verb, *options, expected=0):
    result = subprocess.run([str(tool), verb, str(folder), *options], stdout=subprocess.PIPE,
                            text=True, encoding="utf-8", timeout=60)
    if result.returncode != expected:
        raise RuntimeError(f"{verb} {folder.name} exited {result.returncode}, expected {expected}\n{result.stdout}")
    if verb == "verify":
        name = "missing" if expected else "verify"
        (folder.parent / f"{folder.name}-{name}.json").write_text(result.stdout, encoding="utf-8")
        return json.loads(result.stdout)
    print(result.stdout.strip())


def snapshot(folder):
    return {path.relative_to(folder).as_posix(): path.read_bytes() for path in folder.rglob("*") if path.is_file()}


def locations(xaml):
    """Read opening lines independently for every activity type in this corpus."""
    parser = expat.ParserCreate(namespace_separator=" ")
    lines, ids = [], set()

    def start(name, attrs):
        id_ref = attrs.get("http://schemas.microsoft.com/netfx/2010/xaml/activities/presentation WorkflowViewState.IdRef")
        if id_ref:
            if id_ref in ids:
                raise ValueError(f"Duplicate IdRef {id_ref}")
            ids.add(id_ref)
        local = name.split()[-1]
        if id_ref or local in ("Sequence", "Flowchart", "StateMachine", "WriteLine", "SuperInitialize"):
            lines.append((id_ref, local, parser.CurrentLineNumber))

    parser.StartElementHandler = start
    parser.Parse(xaml, True)
    return lines


def check_report(report, before, after):
    item, = report["projects"]
    files = {file["path"]: file["activities"] for file in item["files"]}
    if len(files) != len(item["files"]) or sorted(files) != sorted(TARGETS):
        raise ValueError(f"Unexpected injection targets: {sorted(files)}")
    for path in TARGETS:
        expected = locations(after[path])
        initializers = [key for key, name, _ in expected if name == "SuperInitialize"]
        original_ids = {key for key, _, _ in locations(before[path]) if key}
        if len(initializers) != 1 or not initializers[0] or not original_ids <= {key for key, _, _ in expected}:
            raise ValueError(f"Missing initializer or lost designer IDs in {path}")
        observed = [(a["file"], a["idRef"], a["type"].split(".")[-1], a["line"])
                    for a in files[path]]
        if observed != [(path, key, name, line) for key, name, line in expected]:
            raise ValueError(f"Wrong activity locations for {path}: {observed}")


def round_trip(tool, folder, version, library=False):
    before = snapshot(folder)
    command(tool, folder, "verify", "--json", expected=0 if library else 1)
    command(tool, folder, "inject", "--version", version, "--dry-run")
    if snapshot(folder) != before:
        raise ValueError(f"Dry run or verification modified {folder.name}")
    command(tool, folder, "inject", "--version", version)
    after = snapshot(folder)
    if library:
        if after != before:
            raise ValueError(f"Modified library {folder.name}")
        return
    report = command(tool, folder, "verify", "--json")
    command(tool, folder, "inject", "--version", version)
    if snapshot(folder) != after:
        raise ValueError(f"Second injection modified {folder.name}")
    manifest = json.loads(before["project.json"])
    manifest["dependencies"] = {check.EXTENSIONS: f"[{version}]"}
    if json.loads(after["project.json"]) != manifest:
        raise ValueError(f"Unexpected project changes in {folder.name}")
    marker = b"<sap2010:WorkflowViewState.ViewStateManager>"
    if before["Main.xaml"].partition(marker)[1:] != after["Main.xaml"].partition(marker)[1:]:
        raise ValueError(f"Modified Studio view state in {folder.name}")
    for path in before.keys() | after.keys():
        if path not in (*TARGETS, "project.json") and before.get(path) != after.get(path):
            raise ValueError(f"Unexpected changes to {path}")
    check_report(report, before, after)
    return before


def compile_project(cli, config, folder, before, hashes):
    injected = {path: (folder / path).read_bytes() for path in TARGETS}
    check.invoke(cli, config, folder, "restore")
    check.check_restore(folder, "Inject", hashes)
    # Keep the new dependency so the same analyzer sees the original and the injected workflows.
    try:
        for path in TARGETS:
            (folder / path).write_bytes(before[path])
        result = check.invoke(cli, config, folder, "analyze", "--policy-file-type", "Studio", "--policy-file", POLICY)
        response = folder.parent / f"{folder.name}-analyze.json"
        response.replace(response.with_name(f"{folder.name}-missing-analyze.json"))
        check.check_findings(result, folder, TARGETS)
    finally:
        for path, content in injected.items():
            (folder / path).write_bytes(content)
    check.invoke(cli, config, folder, "build")
    check.check_findings(check.invoke(cli, config, folder, "analyze"), folder, ())


def run_policy(cli, config, folder, case, blocked, policy=POLICY):
    """Verify both the exit code and the cause. Restore errors must never prove enforcement."""
    process, response = check.run_cli(cli, config, folder, "analyze", "--policy-file-type", "Studio",
                                      "--policy-file", policy, "--stop-on-rule-violation", "--log-level", "info",
                                      report=f"{case}-analyze")
    status = (process.returncode, response["Result"], response["Code"], response["Data"]["Success"])
    wanted = (1, "Failure", "AnalyzeRuleViolation", False) if blocked else (0, "Success", "Analyze", True)
    if status != wanted or (blocked and response.get("ErrorCode") != "execution_failed"):
        raise RuntimeError(f"Unexpected policy result for {case}. See the saved CLI response.")
    return response["Data"]["Findings"]


def analyze_policy(cli, config, folder, case, expected):
    findings = []
    prefix = folder.as_posix() + "/"
    for finding in run_policy(cli, config, folder, case, any(level == "Error" for level, _, _ in expected)):
        level, code = finding["Level"], finding["ErrorCode"]
        if code.startswith("SUPER-") or code == "ST-USG-027" or level in ("Error", "Critical"):
            # The required package rule applies to the whole project.
            path = "" if code == "ST-USG-027" else (finding.get("FilePath") or "").replace("\\", "/").removeprefix(prefix)
            findings.append((level, code, path))
    if sorted(findings) != sorted(expected):
        raise RuntimeError(f"Unexpected findings for {case}: {findings}, expected {expected}")


def check_policy(cli, config, output, platform, version, hashes):
    control, policy = (check.project(output, kind, "net8.0", platform, version) for kind in ("Control", "Policy"))
    for folder, kind in ((control, "Control"), (policy, "Policy")):
        check.invoke(cli, config, folder, "restore")
        check.check_restore(folder, kind, hashes)
    analyze_policy(cli, config, control, "no-package", [("Error", "ST-USG-027", "")])
    analyze_policy(cli, config, policy, "good", [])
    shutil.copyfile(control / "Main.xaml", policy / "Main.xaml")
    analyze_policy(cli, config, policy, "no-init", [("Error", "SUPER-001", "Main.xaml")])
    shutil.copytree(FIXTURES.with_name("policy"), policy, dirs_exist_ok=True)
    analyze_policy(cli, config, policy, "warnings", [
        ("Warning", "SUPER-002", "Main.xaml"), ("Warning", "SUPER-002", "Loop.xaml"),
        ("Warning", "SUPER-004", "Main.xaml"), ("Information", "SUPER-009", "Main.xaml"),
    ])


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--version", required=True)
    parser.add_argument("--feed", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--platform", choices=("Windows", "Portable"), default="Portable")
    args = parser.parse_args()
    cli = shutil.which("uip")
    if not cli:
        parser.error("Install UiPath CLI and add uip to PATH.")
    feed = args.feed.resolve()
    output = args.output.resolve()
    output.mkdir(parents=True)
    hashes = check.package_hashes(feed, args.version)
    check_tool_bundle(feed, args.version)
    config = check.sources(output, feed)
    tool = install(output, config, args.version)
    check_policy(cli, config, output, args.platform, args.version, hashes)
    print("CLI policy blocked missing dependencies and initialization and allowed advisory findings")
    for language in LANGUAGES:
        library = project(output, args.platform, language, library=True)
        round_trip(tool, library, args.version, library=True)
        folder = project(output, args.platform, language)
        before = round_trip(tool, folder, args.version)
        compile_project(cli, config, folder, before, hashes)
        print(f"{folder.name} injected, verified, built and analyzed")


if __name__ == "__main__":
    main()
