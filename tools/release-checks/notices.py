"""Generate or check THIRD-PARTY-NOTICES after a standard locked solution restore.

Follow each library's evaluated public PackageReferences through project.assets.json.
This is the library's resolved dependency graph, including framework placeholders.
A consuming project's framework and version choices may change its graph.
"""

import argparse
import json
from pathlib import Path
import re
import sys
import xml.etree.ElementTree as ET
from zipfile import BadZipFile, ZipFile


ROOT = Path(__file__).resolve().parents[2]
NOTICES = "THIRD-PARTY-NOTICES"
# Optional text for data that a project embeds and for libraries of a tool whose package has no license file.
BUNDLED = "BUNDLED-NOTICES"
LICENSE_FILE = re.compile(r"(?i)licen[cs]e(?:\.(?:txt|md))?")
NOTICE_FILE = re.compile(r"(?i)(?:third-?party-?)?notices?(?:\.(?:txt|md))?")
# A sentence near the end of each license proves that the text is there.
LICENSE_TEXTS = {"Apache-2.0": "END OF TERMS AND CONDITIONS",
                 "MIT": "shall be included in all copies or substantial portions of the Software."}
# Files of M.Super.Siem.Activities that an administrator runs or deploys.
SIEM_TOOLS = ("tools/Register-SuperEventLog.ps1", "tools/sentinel/main.bicep", "tools/sentinel/columns.json",
              "tools/sentinel/parsers/SuperSecurity.kql", "tools/sentinel/parsers/vimAuditEventSuperActivities.kql",
              "tools/sentinel/parsers/vimAgentEventSuperActivities.kql")
# The workbook, queries and alert rules in M.Super.AppInsights.Activities.
APPINSIGHTS = Path(__file__).resolve().parents[2] / "src/Super.AppInsights.Activities"
APPINSIGHTS_TOOLS = tuple(sorted(path.relative_to(APPINSIGHTS).as_posix() for path in APPINSIGHTS.glob("tools/**/*") if path.is_file()))
# The lock file controls our restore, but only the nuspec constrains consumers.
CORVUS_VERSION = "5.8.15"
# Native libraries inside a package that its own license file omits.
NATIVE = {"librdkafka.redist": (
    "OpenSSL | Apache-2.0 | The OpenSSL Project Authors",
    "curl | curl | Daniel Stenberg and contributors",
    "zlib | Zlib | Jean-loup Gailly and Mark Adler",
    "Zstandard | BSD-3-Clause OR GPL-2.0-only | Meta Platforms, Inc. and affiliates",
    "Visual C++ runtime (Windows files only) | Microsoft Software License Terms | Microsoft Corporation",
)}


def runtime_reference(reference):
    # NuGet writes PrivateAssets as suppressParent and folds IncludeAssets and
    # ExcludeAssets into include. The serialized flag sets are comma-separated.
    def flags(name, default=""):
        return set(re.split(r"[,; ]+", reference.get(name, default).lower()))

    include = flags("include", "All")
    # Packed nuspec dependencies instead use include/exclude.
    private = flags("suppressParent") | flags("exclude")
    return ("all" in include or "runtime" in include) and not private.intersection({"all", "runtime"})


def dependencies(assets):
    public = set()
    resolved = set()
    for framework, settings in assets["project"]["frameworks"].items():
        graph = assets["targets"][framework]
        packages = {key.split("/")[0].lower(): key for key in graph}
        pending = [name.lower() for name, ref in settings.get("dependencies", {}).items()
                   if ref["target"] == "Package" and runtime_reference(ref)]
        public.update(pending)
        visited = set()
        while pending:
            name = pending.pop()
            if name in visited:
                continue
            visited.add(name)
            key = packages[name]
            node = graph[key]
            if node["type"] != "package":
                raise ValueError(f"Expected a restored NuGet package for {key}")
            # Build-only packages have no runtime assets. Keep following their
            # edges so a transitive runtime dependency cannot disappear.
            if any(node.get(group) for group in ("runtime", "runtimeTargets", "native", "resource")):
                resolved.add(key)
            pending.extend(child.lower() for child in node.get("dependencies", {}))
    return public, sorted(resolved, key=lambda key: key.lower().split("/"))


def manifest_path(key, folders):
    name, version = key.split("/")
    if not all(re.fullmatch(r"[\w][\w.+-]*", part) for part in (name, version)):
        raise ValueError(f"Invalid restored ID or version {key}")
    spec = Path(name.lower(), version.lower(), name.lower() + ".nuspec")
    path = next((Path(folder) / spec for folder in folders if (Path(folder) / spec).is_file()), None)
    if path is None:
        raise FileNotFoundError(f"Cannot find {spec} in the restored package folders")
    return path


def license_row(key, folders):
    name, version = key.split("/")
    path = manifest_path(key, folders)
    metadata = ET.parse(path).find("{*}metadata")
    if (metadata is None or metadata.findtext("{*}id", "").lower() != name.lower()
            or metadata.findtext("{*}version", "").lower() != version.lower()):
        raise ValueError(f"Unexpected package identity in {path}")
    license_node = metadata.find("{*}license")
    if license_node is None:
        # Legacy manifests can supply only a URL. Never infer an SPDX ID from it.
        terms = metadata.findtext("{*}licenseUrl", "").strip()
    else:
        terms = (license_node.text or "").strip()
        if license_node.get("type") == "file" and terms:
            terms = f"{terms} in the dependency package"
        elif license_node.get("type") != "expression":
            raise ValueError(f"Invalid license metadata for {key}")
    if not terms:
        raise ValueError(f"Missing license for {key}")
    credit = metadata.findtext("{*}copyright") or metadata.findtext("{*}authors") or ""
    return " | ".join(" ".join(field.split()) for field in (name, version, terms, credit))


def library_texts(assets, resolved, bundled):
    """Return the licenses and notices of the libraries in a tool. Its users never see the packages of these."""
    texts, words = {}, " ".join(bundled.split())
    for key in resolved:
        folders = assets["packageFolders"]
        name, terms = license_row(key, folders).split(" | ")[0:3:2]
        files = sorted(manifest_path(key, folders).parent.iterdir())
        if not any(LICENSE_FILE.fullmatch(path.name) for path in files):
            if not re.search(rf"(?<![\w.]){re.escape(name)}(?![\w.])", bundled) or LICENSE_TEXTS.get(terms, "\0") not in words:
                raise ValueError(f"The package {key} has no license file. Add its name, its copyright notice and the text of {terms} to {BUNDLED}")
        for path in files:
            if LICENSE_FILE.fullmatch(path.name) or NOTICE_FILE.fullmatch(path.name):
                text = "\n".join(line.rstrip() for line in path.read_text(encoding="utf-8-sig").split("\n")).strip("\n")
                texts.setdefault(text, []).append(f"{path.name} of {key.replace('/', ' ')}")
    # Packages of one release often have the same notices.
    return "".join("\n{0}\n{1}\n{0}\n\n{2}\n".format("=" * 80, "\n".join(names), text) for text, names in texts.items())


def render(assets, resolved, tool=False):
    name = assets["project"]["restore"]["projectName"]
    frameworks = ", ".join(sorted(assets["project"]["frameworks"]))
    lines = [f"Third-party notices for {name}", ""]
    if resolved:
        lines.extend([
            f"Libraries in this tool for {frameworks}, including transitive packages.",
            "Their licenses and additional notices follow.",
        ] if tool else [
            f"Public NuGet runtime dependencies resolved for {frameworks}, including transitive",
            "packages and framework placeholders. The consumer may resolve different versions.",
            "See each dependency package for its own license and additional notices.",
        ])
        lines.extend(["", "Package | Version | Declared license or location | Attribution"])
        lines.extend(license_row(key, assets["packageFolders"]) for key in resolved)
        for package in (key.split("/")[0] for key in resolved if key.split("/")[0] in NATIVE):
            lines.extend(["", f"{package} contains more native libraries than its license file lists.", "",
                          "Library | License | Attribution", *NATIVE[package]])
    else:
        lines.append(f"No third-party NuGet runtime dependencies were resolved for {frameworks}.")
    lines.extend(["", "Host-provided references, build tools and sibling projects are excluded."])
    return "\n".join(lines) + "\n"


def verify_archive(path, projects):
    with ZipFile(path) as archive:
        manifest, = (name for name in archive.namelist() if name.endswith(".nuspec"))
        metadata = ET.fromstring(archive.read(manifest)).find("{*}metadata")
        if metadata is None:
            raise ValueError(f"Missing package metadata in {path.name}")
        name = metadata.findtext("{*}id", "").lower()
        public, expected = projects[name][:2]
        if archive.namelist().count(NOTICES) != 1 or archive.read(NOTICES) != expected:
            raise ValueError(f"{path.name} must contain exactly the checked {NOTICES} at its root")
        # Compare actual exported dependency IDs, excluding sibling projects
        # (each ships its own notices under its own release version).
        exported = [dep for dep in metadata.findall(".//{*}dependency") if runtime_reference(dep.attrib)]
        direct = {dep.attrib["id"].lower() for dep in exported if dep.attrib["id"].lower() not in projects}
        assembly = metadata.findtext("{*}id", "").removeprefix("M.")
        if assembly.endswith(".Activities"):
            dlls = [entry for entry in archive.namelist() if entry.lower().endswith(".dll")]
            if dlls != [f"lib/net6.0/{assembly}.dll"]:
                raise ValueError(f"{path.name} must ship only its activity assembly, found {dlls}")
        for tool in {"m.super.siem.activities": SIEM_TOOLS, "m.super.appinsights.activities": APPINSIGHTS_TOOLS}.get(name, ()):
            if tool not in archive.namelist():
                raise ValueError(f"{path.name} must contain {tool}")
        common = {"m.super.extensions", "system.activities.viewmodels", "system.text.json"}
        provider = {"m.super.messaging.activities", "system.activities.viewmodels"}
        approved = {"m.super.guardrails.activities": common | {"markdig", "anglesharp"},
                    "m.super.config.activities": common | {"m.super.json.activities", "yamldotnet"},
                    "m.super.http.activities": common | {"system.security.cryptography.protecteddata"},
                    "m.super.siem.activities": common,
                    # The MCP SDK needs a newer DiagnosticSource than executors load. See docs/mcp-client.md.
                    "m.super.mcp.activities": common,
                    # The agents are programs of the user, so no library of a vendor belongs here.
                    "m.super.codingagents.activities": common,
                    "m.super.diagnostics.activities": common,
                    # The recording is text, so the recorder package stays a choice of the project.
                    "m.super.testing.activities": common | {"m.super.json.activities"},
                    # Bank data stays in the job, so no library with a network belongs here.
                    "m.super.banking.activities": {"system.activities.viewmodels"},
                    "m.super.calendar.activities": {"system.activities.viewmodels", "cronos", "timezoneconverter"},
                    # Managed code only. See docs/target-frameworks.md.
                    "m.super.data.activities": {"system.activities.viewmodels", "newtonsoft.json", "snappier",
                                                "yamldotnet", "zstdsharp.port"},
                    # JSON is text, so the package needs no JSON library.
                    "m.super.edi.activities": {"system.activities.viewmodels"},
                    "m.super.dataprotection.activities": {"m.super.extensions.abstractions", "system.activities.viewmodels"},
                    # Each project adds its own database driver. See docs/coordination-stores.md.
                    "m.super.coordination.activities": {"system.activities.viewmodels", "stackexchange.redis"},
                    # Governance rules also load from a folder or a policy. Every dependency makes that harder.
                    "m.super.governance.activities": common,
                    # The activities work without a network, so nothing else belongs here.
                    "m.super.secops.activities": {"system.activities.viewmodels"},
                    # The OpenTelemetry SDK needs a newer DiagnosticSource than executors load.
                    "m.super.opentelemetry.activities": {"m.super.extensions", "system.activities.viewmodels"},
                    "m.super.messaging.activities": {"system.activities.viewmodels", "newtonsoft.json"},
                    "m.super.messaging.kafka.activities": provider | {"confluent.kafka"},
                    "m.super.messaging.rabbitmq.activities": provider | {"rabbitmq.client"},
                    "m.super.messaging.servicebus.activities": provider | {"azure.messaging.servicebus", "azure.core"}}
        if name in approved:
            allowed = approved[name]
            declared = {dep.attrib["id"].lower() for dep in metadata.findall(".//{*}dependency")}
            runtime = {dep.attrib["id"].lower() for dep in exported}
            if declared != allowed or runtime != allowed:
                feature = assembly.removeprefix("Super.").removesuffix(".Activities")
                mismatch = (declared ^ allowed) | (runtime ^ allowed)
                raise ValueError(f"{path.name} unexpected {feature} dependency set {sorted(mismatch)}")
        if name == "m.super.json.activities":
            ranges = [dep.get("version", "").replace(" ", "") for dep in exported
                      if dep.attrib["id"].lower() == "corvus.text.json"]
            if len(ranges) != 1 or ranges[0] not in (f"[{CORVUS_VERSION}]", f"[{CORVUS_VERSION},{CORVUS_VERSION}]"):
                raise ValueError(f"{path.name} must pin Corvus.Text.Json to exactly [{CORVUS_VERSION}]")
            alternatives = {"jsonschema.net", "newtonsoft.json.schema", "corvus.json.validator"}
            if "newtonsoft.json" not in direct or direct & alternatives:
                raise ValueError(f"{path.name} must ship Newtonsoft.Json and only the Corvus.Text.Json evaluator")
        if name == "m.super.cli":
            # A tool ships its dependencies instead of declaring them, so each needs its row in the notices.
            shipped = {Path(entry).stem.lower() for entry in archive.namelist() if entry.lower().endswith(".dll")}
            public = {key.split("/")[0].lower() for key in projects[name][2]}
            direct |= {library for library in shipped if not library.startswith("super.")}
        if direct != public:
            raise ValueError(f"{path.name} dependency mismatch {sorted(direct ^ public)}")


def check(root, *, write=False, packages=None):
    projects = {}
    for project in sorted((root / "src").glob("*/*.csproj")):
        path = project.parent / "obj/project.assets.json"
        assets = json.loads(path.read_text(encoding="utf-8-sig"))
        public, resolved = dependencies(assets)
        name = assets["project"]["restore"]["projectName"]
        notice = project.with_name(NOTICES)
        tool = "<PackAsTool>true</PackAsTool>" in project.read_text(encoding="utf-8")
        text = render(assets, resolved, tool)
        bundled = project.with_name(BUNDLED)
        extra = bundled.read_text(encoding="utf-8") if bundled.is_file() else ""
        if extra:
            text += "\n" + extra
        if tool:
            text += library_texts(assets, resolved, extra)
        if write:
            notice.write_bytes(text.encode("utf-8"))
        if not notice.is_file() or notice.read_text(encoding="utf-8") != text:
            raise ValueError(f"Run python tools/release-checks/notices.py --write after restore to refresh {notice}")
        projects[name.lower()] = (public, notice.read_bytes(), resolved)
        print(f"Checked {name} ({len(resolved)} third-party packages)")
    if not projects:
        raise ValueError("No package projects found")
    if packages is not None:
        archives = sorted(packages.glob("*.nupkg"))
        if not archives:
            raise ValueError(f"No packages found in {packages}")
        for path in archives:
            verify_archive(path, projects)
            print(f"Checked {NOTICES} in {path.name}")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--write", action="store_true", help="Update the checked-in notices.")
    mode.add_argument("--packages", type=Path, help="Also verify archives in this directory.")
    args = parser.parse_args()
    try:
        check(ROOT, write=args.write, packages=args.packages)
    except (OSError, KeyError, ValueError, ET.ParseError, BadZipFile) as error:
        sys.exit(f"Cannot verify {NOTICES}. {error}")
