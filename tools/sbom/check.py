"""Compare the packed CLI with real uip rpa restore output and official schemas."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
from zipfile import ZipFile

FIXED = "2026-03-04T05:06:07Z"


def fetch_schema(path, repo, ref, directory):
    # Both endpoints serve the same tagged file. Leave all digest and schema
    # errors to ValidateSbom.cs, outside the transport retry.
    curl = ["curl", "-q", "-fsSL", "--proto", "=https", "--retry", "3", "-o", str(path)]
    try:
        subprocess.run([*curl, f"https://raw.githubusercontent.com/{repo}/{ref}/{directory}/{path.name}"],
                       check=True, timeout=45)
    except (subprocess.CalledProcessError, subprocess.TimeoutExpired):
        path.unlink(missing_ok=True)
        subprocess.run([*curl, "-H", "Accept: application/vnd.github.raw+json",
                        f"https://api.github.com/repos/{repo}/contents/{directory}/{path.name}?ref={ref}"],
                       check=True, timeout=45)


def validate_schemas(folder, reports):
    # The validator verifies all eight schema digests before using them.
    with tempfile.TemporaryDirectory() as work:
        script = Path(work) / "ValidateSbom.cs"
        shutil.copyfile(Path(__file__).with_name(script.name), script)
        # A caller's temp directory can itself be under the checkout.
        for project_file in ("Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props"):
            (Path(work) / project_file).write_text("<Project />", encoding="utf-8")
        if not folder:
            folder = Path(work) / "schema"
            for version in ("1.6", "1.7", "spdx"):
                if version == "spdx":
                    source = ("spdx/spdx-spec", "v2.3", "schemas")
                    files = ["spdx-schema.json"]
                else:
                    source = ("CycloneDX/specification", version, "schema")
                    files = [f"bom-{version}.schema.json", "jsf-0.82.schema.json", "spdx.schema.json"]
                    if version == "1.7":
                        files.append("cryptography-defs.schema.json")
                (folder / version).mkdir(parents=True)
                for name in files:
                    fetch_schema(folder / version / name, *source)
        subprocess.run(["dotnet", "run", "--file", str(script), "--", str(folder.resolve()), str(reports.resolve())],
                       cwd=work, check=True, timeout=180)


def dlls(owner, archive):
    with ZipFile(archive) as package:
        for entry in package.infolist():
            if entry.filename.lower().endswith(".dll"):
                yield owner, entry.filename.replace("\\", "/"), hashlib.sha256(package.read(entry)).hexdigest()


def compare(doc, libraries, cache, package=None):
    nodes = doc["components"]
    actual = {f"{p['name']}/{p['version']}" for p in nodes if p["type"] == "library"}
    if actual != libraries:
        raise ValueError(f"Different package closure from UiPath CLI {sorted(actual ^ libraries)}")
    expected = []
    for key in sorted(libraries):
        name, version = key.lower().split("/")
        expected.extend(dlls("pkg:nuget/" + key.replace("/", "@"),
                             cache / name / version / f"{name}.{version}.nupkg"))
    if package:
        expected.extend(dlls(doc["metadata"]["component"]["purl"], package))
    found = []
    for component in nodes:
        if component["type"] == "file":
            props = {p["name"]: p["value"] for p in component["properties"]}
            digest, = (h["content"] for h in component["hashes"] if h["alg"] == "SHA-256")
            found.append((props["super:package"], props["super:path"], digest))
    if not expected or sorted(found) != sorted(expected):
        raise ValueError("Incomplete embedded assembly inventory")
    print(f"Matched {len(actual)} packages and {len(found)} DLLs")


def verify_spdx(doc, cache, process):
    checked = 0
    for package in doc["packages"]:
        if not package["filesAnalyzed"]:
            if "packageVerificationCode" in package:
                raise ValueError("Unexpected verification code on metadata-only package")
            continue
        name, version = package["name"].lower(), package["versionInfo"].lower()
        archive = process if package["primaryPackagePurpose"] == "APPLICATION" else (
            cache / name / version / f"{name}.{version}.nupkg")
        code = package["packageVerificationCode"]
        with ZipFile(archive) as source:
            hashes = [hashlib.sha1(source.read(entry)).hexdigest() for entry in source.infolist()
                      if not entry.is_dir() and "./" + entry.filename.replace("\\", "/")
                      not in code.get("packageVerificationCodeExcludedFiles", [])]
        if hashlib.sha1("".join(sorted(hashes)).encode()).hexdigest() != code["packageVerificationCodeValue"]:
            raise ValueError("Incorrect package verification code")
        checked += 1
    if not checked:
        raise ValueError("Expected DLL-bearing packages in the SPDX report")
    print(f"Verified {checked} SPDX package verification codes")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--tools", type=Path, required=True)
    parser.add_argument("--robot", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--platform", choices=("Windows", "Portable"), required=True)
    parser.add_argument("--schemas", type=Path, help="Pre-fetched schema directory for local checks")
    args = parser.parse_args()
    tool = args.tools / ("super.exe" if os.name == "nt" else "super")
    reports = args.output / "reports"
    reports.mkdir(parents=True)
    cache = args.output / "packages"
    for major in (6, 8, 10):
        name = f"SuperProbe{args.platform}{major}"
        folder = args.robot / name
        archive, = (args.robot / "packages").glob(f"{name}.*.nupkg")
        assets = json.loads((folder / ".local/AllDependencies.json").read_text(encoding="utf-8-sig"))
        libraries = {k for k, v in assets["libraries"].items() if v["type"] == "package"}
        for label, source in (("project", folder), ("package", archive)):
            print(f"Checking {name} {label}", flush=True)
            command = [str(tool), "sbom", str(source), "--timestamp", FIXED, "--cache", str(cache),
                       "--configfile", str(args.robot / "nuget.config")]
            body = subprocess.check_output(command, timeout=120)
            compare(json.loads(body), libraries, cache, archive if label == "package" else None)
            (reports / f"cyclonedx-1.6-{name}-{label}.json").write_bytes(body)
            if major != 8:
                continue
            for fmt in ("cyclonedx-1.6", "cyclonedx-1.7", "spdx-2.3"):
                offline = [str(tool), "sbom", str(source), "--offline", str(cache), "--timestamp", FIXED, "--format", fmt]
                first = body if fmt == "cyclonedx-1.6" else subprocess.check_output(offline, timeout=120)
                if subprocess.check_output(offline, timeout=120) != first:
                    raise ValueError("Report bytes changed during isolated offline restore")
                if fmt == "spdx-2.3":
                    verify_spdx(json.loads(first), cache, archive if label == "package" else None)
                (reports / f"{fmt}-{name}-{label}.json").write_bytes(first)
    validate_schemas(args.schemas, reports)


if __name__ == "__main__":
    main()
