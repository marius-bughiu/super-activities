"""Verify release bundles against the CI archives and DLLs served by NuGet.org."""

import argparse
import json
from pathlib import Path
import shutil
import subprocess
import tempfile
import time
from urllib.error import HTTPError
from urllib.request import urlopen
from zipfile import ZipFile

from publish import read_plan


REPO = "marius-bughiu/super-activities"
CYCLONEDX = "https://cyclonedx.org/bom"


def attest(file, bundle, ref, commit, *, inventory=None):
    command = ["gh", "attestation", "verify", str(file), "--bundle", str(bundle), "--repo", REPO,
               "--signer-workflow", f"{REPO}/.github/workflows/release.yml", "--source-ref", ref,
               "--source-digest", commit, "--deny-self-hosted-runners", "--format", "json"]
    if inventory is not None:
        command.extend(["--predicate-type", CYCLONEDX])
    results = json.loads(subprocess.check_output(command))
    if not results:
        raise ValueError(f"No matching attestations for {file}")
    if inventory is not None and not any(
            result["verificationResult"]["statement"]["predicate"] == inventory for result in results):
        raise ValueError(f"Signed inventory differs from the release inventory for {file}")


def download(package, version, destination):
    # The last package in a train may still be indexing when the bundles are ready.
    name, normalized = package.lower(), version.lower()
    url = f"https://api.nuget.org/v3-flatcontainer/{name}/{normalized}/{name}.{normalized}.nupkg"
    deadline = time.monotonic() + 600
    while True:
        try:
            with urlopen(url, timeout=30) as response, destination.open("wb") as stream:
                shutil.copyfileobj(response, stream)
            return
        except HTTPError as error:
            if error.code != 404 or time.monotonic() >= deadline:
                raise
            time.sleep(15)


def verify(directory, bundles, package, version, ref, commit):
    base = f"{package}.{version}"
    archive = directory / (base + ".nupkg")
    inventory = directory / (base + ".cdx.json")
    provenance = bundles / (base + ".provenance.sigstore.json")
    sbom = bundles / (base + ".sbom.sigstore.json")
    for subject in (archive, archive.with_suffix(".snupkg"), inventory):
        attest(subject, provenance, ref, commit)
    report = json.loads(inventory.read_bytes())
    attest(archive, sbom, ref, commit, inventory=report)

    # NuGet.org signs the archive after upload. The DLLs retain their original bytes.
    with tempfile.TemporaryDirectory() as temp:
        signed = Path(temp) / archive.name
        download(package, version, signed)
        subprocess.run(["dotnet", "nuget", "verify", "--all", str(signed)], check=True)
        with ZipFile(archive) as built, ZipFile(signed) as gallery:
            def dlls(source):
                return sorted(n for n in source.namelist() if n.lower().endswith(".dll"))

            paths = dlls(built)
            if not paths or paths != dlls(gallery) or len(set(paths)) != len(paths):
                raise ValueError(f"NuGet.org DLL list differs for {base}")
            for index, name in enumerate(paths):
                # Write only a generated local path. Never load or execute the DLL.
                file = Path(temp) / f"{index}.dll"
                content = gallery.read(name)
                if content != built.read(name):
                    raise ValueError(f"NuGet.org DLL differs for {base} {name}")
                file.write_bytes(content)
                attest(file, provenance, ref, commit)
                attest(file, sbom, ref, commit, inventory=report)
                print(f"Verified {base} and {name} at {ref} ({commit})")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("artifacts", type=Path)
    parser.add_argument("bundles", type=Path)
    parser.add_argument("ref")
    parser.add_argument("commit")
    args = parser.parse_args()
    for entry in read_plan(args.artifacts):
        verify(args.artifacts / entry["id"], args.bundles, entry["id"], entry["version"], args.ref, args.commit)
