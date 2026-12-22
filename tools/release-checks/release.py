"""Build the approved packages from one checkout. Publishing runs separately after approval."""

import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
from xml.etree import ElementTree
from zipfile import ZipFile

import manifest
from package_history import ROOT, git

CHECKS = ROOT / "tools/release-checks"
TOOLS = ["dotnet", ROOT / "tools/ReleaseTools/bin/Release/net10.0/ReleaseTools.dll"]


def tags(versions):
    return {f"{package}-v{version}" for package, version in versions.items()}


def preview(root, packages):
    """With no reviewed train, preview all projects changed since their previous stable tag."""
    changed = {}
    for package in packages:
        project = root / "src" / package.removeprefix("M.")
        previous = (project / "obj/package-history/baseline.txt").read_text(encoding="utf-8")
        if not previous or git(project, "diff", "--name-only", f"refs/tags/{package}-v{previous}", "HEAD", "--", "."):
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


def pack(package, version, pins, publish, target, commit):
    assembly = package.removeprefix("M.")
    project = ROOT / "src" / assembly / f"{assembly}.csproj"
    target.mkdir()
    with tempfile.TemporaryDirectory() as folder:
        overrides = pins.copy()
        if version and not publish:  # Rehearse planned versions before their tags exist.
            overrides[package] = version
        for name, value in overrides.items():
            (Path(folder) / f"{name}.txt").write_text(value, encoding="utf-8")
        subprocess.run(["dotnet", "pack", project, "--no-restore", "-c", "Release", "-o", target,
                        f"-p:SuperReleasePins={folder}"], check=True)

    archive, = target.glob("*.nupkg")
    with ZipFile(archive) as content:
        spec, = (name for name in content.namelist() if name.endswith(".nuspec"))
        metadata = ElementTree.fromstring(content.read(spec)).find("{*}metadata")
        actual = metadata.findtext("{*}version", "")
        if (metadata.findtext("{*}id") != package or not manifest.VERSION.fullmatch(actual)
                or (version and actual != version) or archive.name != f"{package}.{actual}.nupkg"):
            raise ValueError(f"Expected {package} {version or 'from MinVer'}, got {archive.name} ({actual})")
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
        built[package] = pack(package, version, pins, publish, output / package, commit)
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
