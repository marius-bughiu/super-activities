"""Check the rules of M.Super.Governance.Activities with the UiPath CLI and published UiPath activities."""
import argparse
import hashlib
import json
from pathlib import Path
import re
import shutil
import string
import xml.etree.ElementTree as ET

import check
import inject

# RuleFixtureTests.cs runs the same workflows on every platform, without the CLI.
FIXTURES = Path(__file__).with_name("rules")
PACKAGES = {"UiPath.Database.Activities": "3.1.0", "UiPath.System.Activities": "26.10.2",
            "UiPath.WebAPI.Activities": "2.5.3"}
SETTINGS = "Data/settings.json"
IDREF = "{http://schemas.microsoft.com/netfx/2010/xaml/activities/presentation}WorkflowViewState.IdRef"
# "<activity>": <problem> for a workflow, <path>: <problem> for the project.
SUBJECT = re.compile(r'"?(.+?)"?: ')
# One activity and the two project rules remain when a policy raises every rule to Error with these parameters.
REMAINING = "SUPER-SEC-003 current switch"
ENFORCED = {"SUPER-SEC-003": {"AllowedHosts": "*.contoso.com", "Suppressions": "Main.xaml|SUPER-SEC-003 older switch"},
            "SUPER-SUP-001": {"ApprovedFeeds": "https://packages.contoso.com/*"}, "SUPER-SUP-002": {"ProductionProjects": "*"}}
RULES = ("SUPER-AI-", "SUPER-SEC-", "SUPER-SUP-")


def text(length, alphabet=string.ascii_uppercase + string.ascii_lowercase + string.digits):
    """Build the value that Synthetic.cs uses, so the unit tests cover it."""
    blocks = (hashlib.sha256(f"{length}/{len(alphabet)}/{block}".encode()).digest() for block in range(length // 32 + 1))
    return "".join(alphabet[value % len(alphabet)] for block in blocks for value in block)[:length]


# Assembled here, so the repository holds no text that looks like a credential.
SECRETS = {"github": "ghp_" + text(36), "password": "Tulip" + "-River-" + "4821"}


def project(output, platform, language, version):
    folder = check.project(output, "Rules" + language, "net8.0", platform, version)
    shutil.copytree(FIXTURES / language, folder, dirs_exist_ok=True)
    shutil.copytree(FIXTURES / "Data", folder / "Data")
    (folder / "Data/feeds.config").rename(folder / "nuget.config")
    if platform == "Portable":
        (folder / "Desktop.xaml").unlink()  # Invoke PowerShell, Multiple Assign and Private need Windows.
    for path in (*folder.glob("*.xaml"), folder / SETTINGS):
        content = path.read_text(encoding="utf-8")
        for name, secret in SECRETS.items():
            content = content.replace(f"@@{name}@@", secret)
        path.write_text(content, encoding="utf-8")
    path = folder / "project.json"
    manifest = json.loads(path.read_text(encoding="utf-8"))
    packages = {check.GOVERNANCE: version, **PACKAGES}
    manifest.update(expressionLanguage=language, dependencies={name: f"[{pin}]" for name, pin in packages.items()})
    path.write_text(json.dumps(manifest, indent=2) + "\n", encoding="utf-8")
    return folder


def sources(output, feed):
    """Add the public feeds of this repository. The UiPath activities are not in its lock files."""
    path = check.sources(output, feed)
    config = ET.parse(path)
    config.find("packageSources").extend(ET.parse(check.ROOT / "nuget.config").findall("packageSources/add"))
    config.write(path, encoding="utf-8")
    return path


def write_policy(path, parameters=None):
    """Adapt the documented sample to a team that only wants the rules of the package.

    With parameters, each of them blocks and is suppressed unless listed.
    """
    policy = json.loads(inject.POLICY.read_text(encoding="utf-8"))
    for rule in policy["Rules"]:
        if rule["Id"] == "ST-USG-027":
            rule["Parameters"] = [{"Name": "RequiredPackages", "Value": check.GOVERNANCE}]
        elif not rule["Id"].startswith(RULES):
            # M.Super.Extensions comes along and brings its own rules for projects with Super Initialize.
            rule["IsEnabled"] = False
        elif parameters is not None:
            rule["ErrorLevel"] = "Error"
            values = parameters.get(rule["Id"], {"Suppressions": "*"})
            for parameter in rule["Parameters"]:
                parameter["Value"] = values.get(parameter["Name"])
    path.write_text(json.dumps(policy, indent=2) + "\n", encoding="utf-8")
    # The CLI reports Info as Information.
    return {rule["Id"]: {"Info": "Information"}.get(rule["ErrorLevel"], rule["ErrorLevel"]) for rule in policy["Rules"]}


def activities(folder):
    """List the file, the name and the designer ID of each activity. The names are unique."""
    return [(path.name, activity.get("DisplayName"), activity.get(IDREF))
            for path in folder.glob("*.xaml") for activity in ET.parse(path).iter() if activity.get("DisplayName")]


def expected(folder, levels):
    """An activity that starts with a rule ID is reported by that rule. All others stay quiet."""
    findings = [(levels["SUPER-SEC-002"], "SUPER-SEC-002", "", SETTINGS, "")]
    for path, name, designer in activities(folder):
        if (code := name.split(" ")[0]) in levels:
            findings.append((levels[code], code, path, name, designer))
    return findings


def packages(folder, levels):
    """SUPER-SUP-001 and 002 stay quiet until a policy sets their parameters."""
    findings = [(levels["SUPER-SUP-001"], "SUPER-SUP-001", "", "nuget.config", "")]
    # The package under test is the only one that can be a prerelease.
    if "-" in json.loads((folder / "project.json").read_text(encoding="utf-8"))["dependencies"][check.GOVERNANCE]:
        findings.append((levels["SUPER-SUP-002"], "SUPER-SUP-002", "", "project.json", ""))
    return findings


def reported(findings, folder):
    """Read what a user sees: the level, the rule, the file, the activity and its designer ID."""
    ids = {name: designer for _, name, designer in activities(folder)}
    result = []
    for finding in findings:
        level, code = finding["Level"], finding["ErrorCode"]
        if not code.startswith("SUPER-") and level not in ("Error", "Critical"):
            continue
        path = (finding.get("FilePath") or "").replace("\\", "/").removeprefix(folder.as_posix()).lstrip("/")
        subject = SUBJECT.match(finding["Description"])
        # UiPath can leave one of the two location fields empty. See docs/sarif.md.
        designer = finding.get("ActivityIdRef") or ids.get(finding.get("ActivityDisplayName"), "")
        result.append((level, code, path, subject[1] if subject else "", designer))
    return result


def compare(case, wanted, found):
    """Describe every difference, because one CI run should show all of them."""
    missing, extra = list(wanted), []
    for finding in found:
        if finding in missing:
            missing.remove(finding)
        else:
            extra.append(finding)
    return [f"{case}: missing {finding}" for finding in missing] + [f"{case}: unexpected {finding}" for finding in extra]


def leaks(output):
    """The CLI keeps its response, and a published project keeps its findings. Neither may hold a credential."""
    return [f"{path.name} contains a credential" for path in sorted(output.glob("*.json"))
            if any(secret in path.read_text(encoding="utf-8") for secret in SECRETS.values())]


def analyze(cli, config, output, folder):
    problems = []
    for case, parameters in (("sample", None), ("enforced", ENFORCED)):
        policy = output / f"{folder.name}-{case}-policy.json"
        levels = write_policy(policy, parameters)
        wanted = expected(folder, levels)
        if parameters:
            wanted = [finding for finding in wanted if finding[3] == REMAINING] + packages(folder, levels)
        findings = inject.run_policy(cli, config, folder, case, blocked=bool(parameters), policy=policy)
        problems += compare(f"{folder.name} {case}", wanted, reported(findings, folder))
    return problems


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
    feed, output = args.feed.resolve(), args.output.resolve()
    output.mkdir(parents=True)
    hashes = check.package_hashes(feed, args.version, check.closure(check.GOVERNANCE))
    config = sources(output, feed)
    problems = []
    for language in inject.LANGUAGES:
        folder = project(output, args.platform, language, args.version)
        check.invoke(cli, config, folder, "restore")
        check.check_restore(folder, "Governance", hashes)
        problems += analyze(cli, config, output, folder)
        print(f"{folder.name} analyzed with the sample policy and with every rule at Error")
    problems += leaks(output)
    if problems:
        raise SystemExit("\n".join(problems))
    print("Each rule reported its activities and nothing else. No response contains a credential.")


if __name__ == "__main__":
    main()
