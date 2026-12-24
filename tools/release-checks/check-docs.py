"""Verify the Studio documentation inside each packed NuGet archive."""

import json
from pathlib import Path
import re
import sys
from xml.etree import ElementTree
from zipfile import ZipFile

import manifest


SRC = Path(__file__).resolve().parents[2] / "src"
DOCS = "content/docs/"
TOOL = "tools/net10.0/any/"
SEQUENCE = "{http://schemas.microsoft.com/netfx/2009/xaml/activities}Sequence"


def check_cli(archive, metadata):
    types = [item.get("name") for item in metadata.findall("{*}packageTypes/{*}packageType")]
    if types != ["DotnetTool"]:
        raise ValueError("M.Super.Cli must be a DotnetTool package")
    settings = TOOL + "DotnetToolSettings.xml"
    required = [settings, TOOL + "Super.Cli.deps.json", TOOL + "Super.Cli.runtimeconfig.json"]
    for path in required:
        if archive.namelist().count(path) != 1:
            raise ValueError(f"Expected one {path}")
    tool = ElementTree.fromstring(archive.read(settings))
    commands = tool.findall("Commands/Command")
    if (tool.tag != "DotNetCliTool" or len(commands) != 1 or commands[0].get("Name") != "super" or
            commands[0].get("EntryPoint") != "Super.Cli.dll" or commands[0].get("Runner") != "dotnet"):
        raise ValueError("Expected the super command to run Super.Cli.dll with dotnet")


def setting_keys(project):
    # Check the repository's literal public keys independently of the generator's
    # registration collector. The class name does not always match the filename.
    for path in project.glob("*.cs"):
        source = path.read_text(encoding="utf-8-sig")
        for body in re.findall(r"\bclass\s+\w+SettingKeys\s*\{([^}]*)\}", source):
            for name, value in re.findall(r"public\s+const\s+string\s+(\w+)\s*=\s*([^;]+);", body):
                if name != "Category":
                    yield json.loads(value)


def example_steps(text):
    sample = re.search(r"^```xml\s*\n(.*?)^```", text, re.MULTILINE | re.DOTALL)
    if not sample:
        return []
    root = ElementTree.fromstring(sample[1])
    # A sequence around the activity can declare the variables that it needs.
    steps = root if root.tag == SEQUENCE else [root]
    return [step.tag for step in steps if step.tag != SEQUENCE + ".Variables"]


def check(package, src=SRC):
    with ZipFile(package) as archive:
        spec, = (name for name in archive.namelist() if name.endswith(".nuspec"))
        metadata = ElementTree.fromstring(archive.read(spec)).find("{*}metadata")
        package_id = metadata.findtext("{*}id")
        if not re.fullmatch(r"M\.Super\.[\w.]+", package_id):
            raise ValueError(f"Unexpected package ID {package_id}")
        if any(Path(name).name.partition(".")[0].lower() == "packagedocs" for name in archive.namelist()) or any(
                dep.get("id", "").lower() == "packagedocs" for dep in metadata.findall(".//{*}dependency")):
            raise ValueError("PackageDocs is a build tool and cannot ship with the package")

        assembly = package_id.removeprefix("M.")
        project = src / assembly
        catalog = project / "Resources/ActivitiesMetadata.json"
        actual = [name[len(DOCS):] for name in archive.namelist() if name.startswith(DOCS)]
        if package_id in (manifest.ABSTRACTIONS, manifest.CORE, manifest.CLI):
            # The portable libraries and the command-line tool have no Studio surface.
            if catalog.exists() or any(name.lower().startswith(DOCS) or Path(name).name.lower() == "activitiesmetadata.json"
                                       for name in archive.namelist()):
                raise ValueError(f"{package_id} cannot have Studio pages or an activities catalog")
            expected = [f"lib/net6.0/{assembly}.dll"]
            if package_id == manifest.CLI:
                check_cli(archive, metadata)
                expected = [TOOL + name.removeprefix("M.") + ".dll" for name in (manifest.CLI, *manifest.CLI_BUNDLE)]
                expected += [TOOL + name for name in manifest.CLI_LIBRARIES]
            dlls = [name for name in archive.namelist() if name.lower().endswith(".dll")]
            if sorted(dlls) != sorted(expected):
                raise ValueError(f"{package_id} must ship exactly {expected}")
            dependencies = [item.get("id") for item in metadata.findall(".//{*}dependency")]
            if package_id == manifest.CORE:
                if dependencies != [manifest.ABSTRACTIONS]:
                    raise ValueError(f"{package_id} must depend only on {manifest.ABSTRACTIONS}")
            elif dependencies:
                raise ValueError(f"{package_id} must have no dependencies")
            return

        activities = json.loads(catalog.read_bytes())["Activities"]
        expected = ["overview.md", "settings.md"]
        if package_id == "M.Super.AppInsights.Activities":
            expected += ["telemetry-schema.md", "troubleshooting.md"]
        examples = {}
        for entry in activities:
            # A generic type name ends with its number of type arguments, as in PollUntil`1.
            namespace, name = entry["FullName"].partition("`")[0].rsplit(".", 1)
            path = f"activities/{name}.md"
            expected.append(path)
            examples[path] = f"{{clr-namespace:{namespace};assembly={assembly}}}{name}"

        if sorted(actual) != sorted(expected):
            raise ValueError(f"Expected {DOCS} pages {sorted(expected)}, found {sorted(actual)}")
        for path in expected:
            text = archive.read(DOCS + path).decode("utf-8-sig").strip()
            if not text:
                raise ValueError(f"Empty {DOCS}{path}")
            if path in examples and example_steps(text) != [examples[path]]:
                raise ValueError(f"Expected XAML for {examples[path]} in {path}")
            if path == "settings.md":
                keys = sorted(setting_keys(project))
                documented = sorted(re.findall(r"`(Super\.[\w.]+)`", text))
                if documented != keys:
                    raise ValueError(f"Expected settings.md keys {keys}, found {documented}")
            if path == "telemetry-schema.md" and "```kusto" not in text:
                raise ValueError(f"Missing Kusto sample in {path}")


if __name__ == "__main__":
    packages = sorted(Path(sys.argv[1]).glob("*.nupkg"))
    if not packages:
        raise SystemExit("No packages to check")
    for package in packages:
        try:
            check(package)
        except (ValueError, ElementTree.ParseError, OSError) as exc:
            raise SystemExit(f"{package.name}: {exc}") from exc
        print(f"Checked Studio documentation policy for {package.name}")
