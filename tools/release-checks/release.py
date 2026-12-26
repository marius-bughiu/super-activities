"""Build the approved packages from one checkout. Publishing runs separately after approval."""

import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
from xml.etree import ElementTree
from zipfile import ZipFile

import manifest
import verify
from package_history import ROOT, git

CHECKS = ROOT / "tools/release-checks"
GOVERNANCE = "M.Super.Governance.Activities"
AUDIT = "M.Super.Audit.Activities"
BANKING = "M.Super.Banking.Activities"
CONFIG = "M.Super.Config.Activities"
COORDINATION = "M.Super.Coordination.Activities"
DATA = "M.Super.Data.Activities"
EDI = "M.Super.Edi.Activities"
HTTP = "M.Super.Http.Activities"
JSON = "M.Super.Json.Activities"
MCP = "M.Super.Mcp.Activities"
CODING_AGENTS = "M.Super.CodingAgents.Activities"
KAFKA = "M.Super.Messaging.Kafka.Activities"
MESSAGING = "M.Super.Messaging.Activities"
SIEM = "M.Super.Siem.Activities"
SHARED = {"OAuth": (HTTP, AUDIT, MCP, SIEM), "OAuthClient": (HTTP, AUDIT, SIEM), "Azure": (AUDIT, SIEM),
          "Chain": (AUDIT, manifest.CLI), "Cloud": (AUDIT,),
          "Scopes": (CODING_AGENTS, COORDINATION, MCP, MESSAGING), "Processes": (CODING_AGENTS, MCP),
          "Files": (BANKING, DATA, EDI, JSON), "Yaml": (CONFIG, DATA), "Native": (COORDINATION, KAFKA)}
BUSINESS = ("M.Super.Activities", COORDINATION, JSON, "M.Super.Testing.Activities")
TOOLS = ["dotnet", ROOT / "tools/ReleaseTools/bin/Release/net10.0/ReleaseTools.dll"]


def tags(versions):
    return {f"{package}-v{version}" for package, version in versions.items()}


def source_paths(package):
    paths = ["src/" + package.removeprefix("M.")]
    if package in ("M.Super.Extensions", GOVERNANCE, manifest.CLI):
        paths.append(":(glob)src/Shared/*.cs")
    if package in ("M.Super.Extensions", GOVERNANCE):
        paths.append(":(glob)src/Shared/Analyzer/*.cs")
    if package in ("M.Super.Extensions", manifest.CLI):
        paths.append(":(glob)src/Shared/Policy/*.cs")
    if package in (GOVERNANCE, manifest.CLI):
        paths.append(":(glob)src/Shared/Secrets/*.cs")
    if package == manifest.ABSTRACTIONS:
        paths.append("src/Shared/Secrets/SecretFormats.cs")
    if package in ("M.Super.Extensions", "M.Super.DataProtection.Activities"):
        paths.append(":(glob)src/Shared/Redaction/*.cs")
    if package == manifest.CLI:
        paths.append("src/Shared/Redaction/RedactedText.cs")
    if package == GOVERNANCE:
        paths.extend(("src/Shared/Processes/PackageLauncher.cs", "src/Shared/Policy/McpServerList.cs"))
    if package == HTTP:
        paths.append("src/Shared/Cloud/AwsSignature.cs")
    if package in ("M.Super.Guardrails.Activities", manifest.CLI):
        paths.append(":(glob)src/Shared/Guardrails/*.cs")
    if package in BUSINESS:
        paths.append(":(glob)src/Shared/Business/*.cs")
    for folder, packages in SHARED.items():
        if package in packages:
            paths.append(f":(glob)src/Shared/{folder}/*.cs")
    if package == manifest.CLI:
        paths.extend("src/" + sibling.removeprefix("M.") for sibling in manifest.CLI_BUNDLE)
    return paths


def preview(root, packages):
    """With no reviewed train, preview all projects changed since their previous stable tag."""
    changed = {}
    for package in packages:
        project = root / "src" / package.removeprefix("M.")
        previous = (project / "obj/package-history/baseline.txt").read_text(encoding="utf-8")
        if not previous or git(root, "diff", "--name-only", f"refs/tags/{package}-v{previous}",
                               "HEAD", "--", *source_paths(package)):
            changed[package] = ""
    if not changed:
        raise ValueError("No packages changed since their last stable tags.")
    return changed


def selection(root, data, package, version, publish, ref):
    train = data["train"]
    if package == "train":
        if not train and not publish:
            return preview(root, data["packages"])
        selected = train
    elif package in data["packages"]:
        selected = {package: version}
        if publish and ref in tags(train):
            raise ValueError("Reserved train tags require a train dispatch.")
    else:
        raise ValueError(f"Unknown package {package}")

    if publish:
        if ref not in tags(selected):
            raise ValueError("Publish from an exact tag in the reviewed release plan.")
        missing = tags(selected) - set(git(root, "tag", "--points-at", "HEAD").splitlines())
        if missing:
            raise ValueError(f"All release tags must point at this commit. Missing {sorted(missing)}")
    return selected


def pins_for(dependencies, version, built):
    pins = {}
    for dependency in dependencies:
        pin = built.get(dependency)
        if pin is None:
            pin = subprocess.check_output(
                [*TOOLS, "pin", dependency + "-v", version, "--check-source"], text=True).strip()
        if not manifest.VERSION.fullmatch(pin) or (version and "-" not in version and "-" in pin):
            raise ValueError(f"Ineligible {dependency} version {pin} for {version}")
        pins[dependency] = pin
    return pins


def subjects(archive, inventory):
    """Bind the attestation subjects to the same bytes as the validated SBOM."""
    data = json.loads(inventory.read_bytes())
    if not data.get("serialNumber") or inventory.stat().st_size > 16 * 1024 * 1024:
        raise ValueError(f"{inventory.name} cannot be attested")

    def digest(component):
        value, = (h["content"] for h in component["hashes"] if h["alg"] == "SHA-256")
        return value

    expected = {item["name"]: digest(item) for item in data["components"] if item["type"] == "file"}
    files = {archive.name: digest(data["metadata"]["component"])}
    with ZipFile(archive) as package:
        actual = {name: hashlib.sha256(package.read(name)).hexdigest() for name in package.namelist()
                  if name.lower().endswith(".dll")}
    if (not actual or actual != expected or len(actual) + 3 > 1024 or
            files[archive.name] != hashlib.sha256(archive.read_bytes()).hexdigest()):
        raise ValueError(f"Mismatch or unsupported subject count for {archive.name}")
    files.update(actual)
    for kind in ("sbom", "provenance"):
        if kind == "provenance":
            for path in (inventory, archive.with_suffix(".snupkg")):
                files[path.name] = hashlib.sha256(path.read_bytes()).hexdigest()
        checksums = "".join(f"{value}  {name}\n" for name, value in files.items())
        (archive.parent / f"{kind}.sha256").write_text(checksums, encoding="utf-8")


def package_metadata(archive, package, version):
    with ZipFile(archive) as content:
        spec, = (name for name in content.namelist() if name.endswith(".nuspec"))
        metadata = ElementTree.fromstring(content.read(spec)).find("{*}metadata")
    actual = metadata.findtext("{*}version", "")
    if (metadata.findtext("{*}id") != package or not manifest.VERSION.fullmatch(actual)
            or (version and actual != version) or archive.name != f"{package}.{actual}.nupkg"):
        raise ValueError(f"Expected {package} {version or 'from MinVer'}, got {archive.name} ({actual})")
    return metadata


def stage_siblings(packages, pins, output, folder):
    """Resolve indirect pins from the exact parent archives used by the SBOM."""
    resolved = pins.copy()
    for package in reversed(manifest.order(packages)):
        if package not in resolved or not packages[package]:
            continue
        version = resolved[package]
        archive = folder / f"{package}.{version}.nupkg"
        local = output / package / archive.name
        from_train = local.is_file()
        if from_train:
            shutil.copyfile(local, archive)
        else:
            verify.download(package, version, archive)
            subprocess.run(["dotnet", "nuget", "verify", "--all", archive], check=True)
        metadata = package_metadata(archive, package, version)
        children = manifest.distinct((dep.attrib["id"], dep.attrib["version"])
                                     for dep in metadata.findall(".//{*}dependency")
                                     if dep.attrib["id"].lower().startswith("m.super."))
        if children.keys() != set(packages[package]):
            raise ValueError(f"{archive.name} has unexpected sibling dependencies")
        for child, pin in children.items():
            if (not manifest.VERSION.fullmatch(pin) or ("-" not in version and "-" in pin)
                    or resolved.setdefault(child, pin) != pin):
                raise ValueError(f"Ineligible or conflicting {child} version {pin} in {archive.name}")
            if not from_train:
                tag = f"{child}-v{pin}"
                if git(ROOT, "tag", "--merged=HEAD", "--list", tag) != tag:
                    raise ValueError(f"Cannot resolve {tag} in the release history.")
                if git(ROOT, "diff", "--name-only", f"refs/tags/{tag}", "HEAD", "--", *source_paths(child)):
                    raise ValueError(f"{child} changed since {pin}. Release {package} with the updated dependency first.")
    return resolved


def pack(package, version, pins, publish, target, commit, folder):
    assembly = package.removeprefix("M.")
    project = ROOT / "src" / assembly / f"{assembly}.csproj"
    target.mkdir()
    subprocess.run(["dotnet", "pack", project, "--no-restore", "-c", "Release", "-o", target,
                    f"-p:SuperReleasePins={folder}"], check=True)
    archive, = target.glob("*.nupkg")
    actual = package_metadata(archive, package, version).findtext("{*}version")
    pairs = [value for pair in pins.items() for value in pair]
    subprocess.run([*TOOLS, "verify-pins", archive, *pairs], check=True)
    subprocess.run([*TOOLS, "verify-symbols", archive, commit], check=True)
    if package == "M.Super.Activities":
        args = ["--publish"] if publish else []
        subprocess.run([*TOOLS, "verify-activities", archive, *args], check=True)
    for check, args in [
        ("check-readmes.py", [target]),
        ("check-docs.py", [target]),
        ("notices.py", ["--packages", target]),
        ("package_history.py", ["--check", target, "--notes-file", target / "RELEASE-NOTES.md"]),
    ]:
        subprocess.run([sys.executable, "-B", CHECKS / check, *args], check=True)
    inventory = archive.with_suffix(".cdx.json")
    subprocess.run([*TOOLS, "sbom", archive, project.parent / "obj/project.assets.json", inventory,
                    "--siblings", folder], check=True)
    subjects(archive, inventory)
    return actual


def build(packages, selected, publish, output, commit):
    # Never reuse artifacts from an earlier release or mix package-specific notes.
    output.mkdir(parents=True, exist_ok=True)
    if any(output.iterdir()):
        raise ValueError(f"Expected an empty artifact directory at {output}")
    built, plan = {}, []
    for package in manifest.order(packages):
        if package not in selected:
            continue
        version = selected[package]
        pins = pins_for(packages[package], version, built)
        print(f"Packing {package} with sibling dependencies {pins}", flush=True)
        with tempfile.TemporaryDirectory() as temp:
            folder = Path(temp)
            overrides = stage_siblings(packages, pins, output, folder)
            if package == manifest.CLI and not publish:
                # Preview planned versions inside the tool without creating NuGet edges.
                overrides.update({name: selected[name] for name in manifest.CLI_BUNDLE if selected.get(name)})
            if version and not publish:  # Rehearse planned versions before their tags exist.
                overrides[package] = version
            for name, value in overrides.items():
                (folder / f"{name}.txt").write_text(value, encoding="utf-8")
            built[package] = pack(package, version, pins, publish, output / package, commit, folder)
        plan.append({"id": package, "version": built[package], "dependencies": pins})
    summary = json.dumps(plan, indent=2)
    print(summary)
    (output / "plan.json").write_text(summary + "\n", encoding="utf-8")


def main():
    data = manifest.load(ROOT)
    env = os.environ
    if sys.argv[1:] == ["deferred"]:
        print("deferred=" + str(env["GITHUB_REF_NAME"] in tags(data["train"])).lower())
    elif sys.argv[1:] == ["build"]:
        publish = env["PUBLISH"] == "true"
        if env["PUBLISH"] not in ("true", "false") or env["GITHUB_SHA"] != git(ROOT, "rev-parse", "HEAD"):
            raise ValueError("Expected the requested commit and an explicit publish mode.")
        selected = selection(ROOT, data, env["PACKAGE"], env["VERSION"], publish, env["GITHUB_REF_NAME"])
        build(data["packages"], selected, publish, Path(env["NuGetDirectory"]), env["GITHUB_SHA"])
    else:
        raise ValueError("Expected deferred or build")


if __name__ == "__main__":
    try:
        main()
    except (ValueError, subprocess.CalledProcessError) as error:
        sys.exit(f"Release failed. {error}")
