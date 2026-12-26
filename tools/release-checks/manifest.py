"""Check the package graph and keep the release workflow's pre-checkout allow-lists in sync."""

import argparse
from graphlib import TopologicalSorter
import json
from pathlib import Path
import re
from xml.etree import ElementTree


ROOT = Path(__file__).resolve().parents[2]
# PackAsTool embeds the project outputs. Only published NuGet edges belong in release.json.
CLI = "M.Super.Cli"
CORE = "M.Super.Extensions.Core"
ABSTRACTIONS = "M.Super.Extensions.Abstractions"
CLI_BUNDLE = (CORE, ABSTRACTIONS)
# NuGet's own readers for configurations, licenses, versions and signatures in super deps audit, and
# Azure.Identity and the MCP SDK with their dependencies for super trace and super mcp.
CLI_LIBRARIES = ("Azure.Core.dll", "Azure.Identity.dll", "Microsoft.Bcl.AsyncInterfaces.dll",
                 "Microsoft.Extensions.AI.Abstractions.dll", "Microsoft.Extensions.Configuration.Abstractions.dll",
                 "Microsoft.Extensions.DependencyInjection.Abstractions.dll", "Microsoft.Extensions.Diagnostics.Abstractions.dll",
                 "Microsoft.Extensions.FileProviders.Abstractions.dll", "Microsoft.Extensions.Hosting.Abstractions.dll",
                 "Microsoft.Extensions.Logging.Abstractions.dll", "Microsoft.Extensions.Options.dll",
                 "Microsoft.Extensions.Primitives.dll", "Microsoft.Identity.Client.dll",
                 "Microsoft.Identity.Client.Extensions.Msal.dll", "Microsoft.IdentityModel.Abstractions.dll",
                 "ModelContextProtocol.Core.dll", "Newtonsoft.Json.dll", "NuGet.Common.dll", "NuGet.Configuration.dll",
                 "NuGet.Frameworks.dll", "NuGet.Packaging.dll", "NuGet.Versioning.dll", "System.ClientModel.dll",
                 "System.Diagnostics.DiagnosticSource.dll", "System.Memory.Data.dll", "System.Security.Cryptography.Pkcs.dll",
                 "System.Security.Cryptography.ProtectedData.dll",
                 "runtimes/win/lib/net10.0/System.Security.Cryptography.Pkcs.dll")
PACKAGE = re.compile(r"M\.Super(?:\.[A-Z][A-Za-z0-9]*)+")
NUMBER = r"(?:0|[1-9][0-9]*)"
IDENTIFIER = rf"(?:{NUMBER}|[0-9]*[A-Za-z-][0-9A-Za-z-]*)"
VERSION = re.compile(rf"{NUMBER}\.{NUMBER}\.{NUMBER}(?:-{IDENTIFIER}(?:\.{IDENTIFIER})*)?")


def distinct(pairs):
    result = {}
    for key, value in pairs:
        if key in result:
            raise ValueError(f"Duplicate key {key} in JSON")
        result[key] = value
    return result


def order(packages):
    """Return each package after its dependencies. Graphlib detects cycles."""
    for package, deps in packages.items():
        if not isinstance(deps, list) or not all(isinstance(dep, str) and dep in packages for dep in deps):
            raise ValueError(f"Invalid or unknown dependencies for {package}: {deps}")
        if len(set(deps)) != len(deps):
            raise ValueError(f"Duplicate dependency for {package}")
    return list(TopologicalSorter(packages).static_order())


def load(root):
    data = json.loads((root / ".github/release.json").read_text(encoding="utf-8"), object_pairs_hook=distinct)
    if (not isinstance(data, dict) or data.keys() != {"packages", "train"}
            or not all(isinstance(value, dict) for value in data.values()) or not data["packages"]):
        raise ValueError("Expected packages and train objects in release.json")
    packages, train = data["packages"], data["train"]
    if train.keys() - packages.keys():
        raise ValueError(f"Unknown train packages: {sorted(train.keys() - packages.keys())}")
    if len(set(map(str.casefold, packages))) != len(packages):
        raise ValueError("Duplicate package IDs ignoring case")

    props = root / "Directory.Build.props"
    floor = ElementTree.parse(props).findtext(".//MinVerMinimumMajorMinor", "1.0") if props.exists() else "1.0"
    projects = {}
    for path in (root / "src").glob("*/*.csproj"):
        project = ElementTree.parse(path)
        if project.findtext(".//IsPackable", "").lower() == "false":
            continue
        package = project.findtext(".//PackageId")
        if (package != "M." + path.stem or path.parent.name != path.stem
                or not PACKAGE.fullmatch(package)
                or project.findtext(".//MinVerTagPrefix") != package + "-v"):
            raise ValueError(f"Invalid package identity or tag prefix in {path}")
        projects[package] = (path, project)
    if projects.keys() != packages.keys():
        raise ValueError(f"Package list differs from src projects: {sorted(projects.keys() ^ packages.keys())}")

    for package in order(packages):
        path, project = projects[package]
        references = [(path.parent / ref.get("Include").replace("\\", "/")).resolve()
                      for ref in project.findall(".//ProjectReference[@Include]")]
        dependencies = packages[package]
        if package == CLI:
            if (dependencies or project.findtext(".//PackAsTool") != "true" or
                    packages.get(CORE) != [ABSTRACTIONS] or packages.get(ABSTRACTIONS) != []):
                raise ValueError(f"{CLI} must bundle Core and Abstractions without NuGet dependencies")
            dependencies = [CORE]
        expected = [projects[dep][0].resolve() for dep in dependencies]
        if sorted(references) != sorted(expected):
            raise ValueError(f"{package} dependencies differ from its ProjectReferences")
        if package in train:
            version = train[package]
            minimum = project.findtext(".//MinVerMinimumMajorMinor", floor)
            if not isinstance(version, str) or not VERSION.fullmatch(version):
                raise ValueError(f"Invalid release version {version} for {package}")
            if tuple(map(int, version.split(".")[:2])) < tuple(map(int, minimum.split("."))):
                raise ValueError(f"Release {package} at {minimum}.0 or later")
            if "-" not in version and any("-" in train.get(dep, "") for dep in packages[package]):
                raise ValueError(f"Stable {package} cannot pin a prerelease train dependency")
    return data


def sync(root, packages, write=False):
    # GitHub needs literal filters and choices before a runner can check out release.json.
    path = root / ".github/workflows/release.yml"
    original = text = path.read_text(encoding="utf-8")
    tags = "".join(f"      - '{name}-v*'\n" for name in packages)
    options = "".join(f"          - {name}\n" for name in [*packages, "train"])
    pattern = "|".join(map(re.escape, packages))
    for match, replacement in [
        (r"^    tags:\n(?:      - .*\n)+", "    tags:\n" + tags),
        (r"^        options:\n(?:          - .*\n)+", "        options:\n" + options),
        (r"^          packages=.*$", f"          packages='{pattern}'"),
    ]:
        text, count = re.subn(match, lambda _: replacement, text, flags=re.MULTILINE)
        if count != 1:
            raise ValueError(f"Expected exactly one {replacement.splitlines()[0].strip()} in release.yml")
    if original != text:
        if not write:
            raise ValueError("Update release.yml with python3 -B tools/release-checks/manifest.py --write")
        path.write_text(text, encoding="utf-8")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--write", action="store_true", help="Update release.yml from .github/release.json")
    args = parser.parse_args()
    try:
        sync(ROOT, load(ROOT)["packages"], args.write)
    except ValueError as error:
        parser.error(str(error))
