"""Check license metadata for every locked NuGet package after a local restore."""

import argparse
import json
from pathlib import Path
import re
import sys
import xml.etree.ElementTree as ET


ROOT = Path(__file__).resolve().parents[2]
# Packages that the allow-list cannot judge. CLAUDE.md gives the reason for each one. An entry with a version
# makes every update stop here. The dependency review reads the same list and ignores the versions.
EXCEPTIONS = (
    "pkg:nuget/System.Activities.ViewModels",
    "pkg:nuget/librdkafka.redist@2.16.0",
    "pkg:nuget/Apache.Arrow@18.0.0",
    "pkg:npm/@uipath/cli",
)


def permits(expression, allowed):
    """SPDX alternatives need one permitted branch. All terms in a conjunction must pass."""
    tokens = re.findall(r"[()]|[^\s()]+", expression)[::-1]

    def take():
        if not tokens:
            raise ValueError(f"Incomplete license expression {expression!r}")
        return tokens.pop()

    def identifier():
        name = take()
        if name in ("(", ")", "AND", "OR", "WITH"):
            raise ValueError(f"Invalid license expression {expression!r}")
        return name

    def term():
        if tokens and tokens[-1] == "(":
            take()
            result = choice()
            if take() != ")":
                raise ValueError(f"Unbalanced license expression {expression!r}")
            return result
        name = identifier()
        if tokens and tokens[-1] == "WITH":
            # An SPDX exception changes the terms. Approval of the base license alone
            # does not approve the combination.
            take()
            name += " WITH " + identifier()
        return name.casefold() in allowed

    def conjunction():
        result = term()
        while tokens and tokens[-1] == "AND":
            take()
            result = term() and result  # Always consume the next term.
        return result

    def choice():
        result = conjunction()
        while tokens and tokens[-1] == "OR":
            take()
            result = conjunction() or result
        return result

    result = choice()
    if tokens:
        raise ValueError(f"Unexpected token in license expression {expression!r}")
    return result


def locked_packages(root):
    # Follow the same projects as the solution restore. Missing locks must not silently
    # remove a project from this check. Deduplicate only identical ID/version pairs.
    projects = ET.parse(root / "super-activities.slnx").findall(".//{*}Project")
    packages = {}
    for project in projects:
        path = (root / project.attrib["Path"]).with_name("packages.lock.json")
        for group in json.loads(path.read_text(encoding="utf-8-sig"))["dependencies"].values():
            for name, entry in group.items():
                if entry["type"] == "Project":
                    continue
                version = entry["resolved"]
                if not all(re.fullmatch(r"[\w][\w.+-]*", part) for part in (name, version)):
                    raise ValueError(f"Invalid package ID or version in {path}")
                packages[name.lower(), version.lower()] = (name, version)
    if not packages:
        raise ValueError("No NuGet dependencies found in solution locks")
    return packages


def check(root, allow_licenses, exceptions):
    allowed = {item.strip().casefold() for item in allow_licenses.split(",") if item.strip()}
    entries = {item.strip().casefold() for item in exceptions.split(",")}
    if not allowed or entries != {item.casefold() for item in EXCEPTIONS}:
        raise ValueError("Expected an SPDX allow-list and exactly the package exceptions of this script")
    reviewed = dict(entry.partition("@")[::2] for entry in entries if entry.startswith("pkg:nuget/"))
    packages = locked_packages(root)
    rejected = 0
    for (key, resolved), (name, version) in sorted(packages.items()):
        file = root / ".nuget/packages" / key / resolved / (key + ".nuspec")
        metadata = ET.parse(file).find("{*}metadata")
        if metadata is None or metadata.findtext("{*}id", "").lower() != key:
            raise ValueError(f"Invalid package metadata in {file}")
        license_node = metadata.find("{*}license")
        url = metadata.findtext("{*}licenseUrl")
        label = f"{name} {version}"
        value = (license_node.text or "").strip() if license_node is not None else ""
        named = bool(value) and license_node.get("type", "").casefold() == "expression"
        exception = reviewed.get("pkg:nuget/" + key)
        if named and permits(value, allowed):
            continue
        if exception in ("", resolved):
            print(f"Exception {label} {value or url or 'missing license'}")
        elif exception is not None:
            print(f"Rejected {label} The exception is for version {exception}. Review the new one.")
            rejected += 1
        elif named:
            print(f"Rejected {label} {value}")
            rejected += 1
        else:
            # URL-only and bundled license files cannot establish a specific SPDX ID.
            details = " ".join(filter(None, (value, url))) or "missing license"
            print(f"Manual review {label} {details}")
    print(f"Checked {len(packages)} locked NuGet ID/version pairs, {rejected} rejected")
    return 1 if rejected else 0


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--allow-licenses", required=True)
    parser.add_argument("--allow-dependencies-licenses", default=",".join(EXCEPTIONS))
    args = parser.parse_args()
    try:
        sys.exit(check(ROOT, args.allow_licenses, args.allow_dependencies_licenses))
    except (OSError, ET.ParseError, KeyError, ValueError) as error:
        sys.exit(f"Cannot verify locked NuGet licenses: {error}")
