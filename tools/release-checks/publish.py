"""Publish a verified plan in dependency order with one trusted publishing grant."""

import argparse
from functools import lru_cache
import gzip
import json
import os
from pathlib import Path
import subprocess
import time
from urllib.error import HTTPError
from urllib.request import urlopen

from manifest import PACKAGE, VERSION, distinct


SOURCE = "https://api.nuget.org/v3/index.json"
RECOVERY = ("Verify previous package and symbol uploads. Keep the existing tags and prepare "
            "only the remaining packages on a new commit with fresh versions.")


def fetch(url):
    if not url.startswith("https://api.nuget.org/"):
        raise ValueError(f"Unexpected NuGet registration URL {url}")
    with urlopen(url, timeout=15) as response:
        body = response.read()
        if response.headers.get("Content-Encoding", "").lower() == "gzip":
            body = gzip.decompress(body)
        return json.loads(body)


@lru_cache(maxsize=1)
def registrations():
    # SemVer 2 includes versions with multiple prerelease identifiers.
    for resource in fetch(SOURCE)["resources"]:
        if resource["@type"] == "RegistrationsBaseUrl/3.6.0":
            return resource["@id"]
    raise ValueError("Missing NuGet SemVer 2 registration service")


def items(document):
    results = document["items"]
    if not isinstance(results, list) or not results or document["count"] != len(results):
        raise ValueError("Incomplete NuGet registration data")
    return results


def registration(package, version):
    """Return True for listed, False for unlisted, or None for absent."""
    url = f"{registrations().rstrip('/')}/{package.lower()}/index.json"
    try:
        index = fetch(url)
    except HTTPError as error:
        if error.code == 404:
            return None
        raise
    for page in items(index):
        # Larger histories link out to separate pages. A failed page fetch must
        # fail the job, since it could hide a duplicate version.
        for leaf in items(page if "items" in page else fetch(page["@id"])):
            entry = leaf["catalogEntry"]
            if entry["id"].lower() != package.lower():
                raise ValueError(f"Wrong package in the registration index for {package}")
            if entry["version"].lower() == version.lower():
                listed = entry.get("listed", True)
                if not isinstance(listed, bool):
                    raise ValueError(f"Invalid listed flag for {package} {version}")
                return listed and not entry.get("published", "").startswith("1900-")
    return None


def require_listed(package, version, deadline, *, uploaded=False):
    while True:
        listed = registration(package, version)
        if listed:
            return
        remaining = deadline - time.monotonic()
        if listed is False or remaining <= 0:
            reason = "unlisted" if listed is False else "missing after waiting for indexing"
            advice = RECOVERY if uploaded else f"Release {package} first."
            raise RuntimeError(f"{package} {version} is {reason} on nuget.org. {advice}")
        print(f"Waiting for nuget.org to index {package} {version}.", flush=True)
        time.sleep(min(15, remaining))


def validate_identity(package, version):
    if not PACKAGE.fullmatch(package) or not VERSION.fullmatch(version):
        raise ValueError(f"Invalid package or version {package} {version}")


def read_plan(root):
    plan = json.loads((root / "plan.json").read_text(encoding="utf-8"), object_pairs_hook=distinct)
    if not isinstance(plan, list) or not plan:
        raise ValueError("Expected a non-empty package plan")
    members = {item["id"].lower() for item in plan}
    if len(members) != len(plan):
        raise ValueError("Duplicate package in release plan")
    earlier = {}
    for item in plan:
        package, version = item["id"], item["version"]
        validate_identity(package, version)
        for dependency, pin in item["dependencies"].items():
            validate_identity(dependency, pin)
            if dependency.lower() in members and earlier.get(dependency.lower()) != pin:
                raise ValueError(f"{dependency} {pin} must precede {package} in the release plan")
        for extension in ("nupkg", "snupkg"):
            path = root / package / f"{package}.{version}.{extension}"
            if not path.is_file() or not path.stat().st_size:
                raise ValueError(f"Missing or empty artifact {path}")
        earlier[package.lower()] = version
    return plan


def push(path, key):
    # dotnet sends the adjacent symbol package too. Never log the command line
    # (including via CalledProcessError) or treat a conflict as success.
    result = subprocess.run(["dotnet", "nuget", "push", str(path), "--source", SOURCE, "--api-key", key])
    if result.returncode:
        raise RuntimeError(f"Push failed for {path.name} (exit {result.returncode}). {RECOVERY}")


def publish(root):
    plan = read_plan(root)
    key = os.environ.get("NUGET_API_KEY")
    if not key:
        raise ValueError("NUGET_API_KEY is required for publishing")
    # Leave headroom for uploads within the one-hour trusted publishing grant.
    deadline = time.monotonic() + 40 * 60
    members = {item["id"].lower() for item in plan}
    external = set()
    for item in plan:
        package, version = item["id"], item["version"]
        if registration(package, version) is not None:
            raise RuntimeError(f"{package} {version} already exists on nuget.org. {RECOVERY}")
        external.update((dep, pin) for dep, pin in item["dependencies"].items() if dep.lower() not in members)

    # Catch missing external pins anywhere in the plan before the first upload.
    # A long wait here could block the queued release of that dependency.
    short_wait = min(deadline, time.monotonic() + 30)
    for dependency, pin in sorted(external):
        require_listed(dependency, pin, short_wait)
    for position, item in enumerate(plan):
        package, version = item["id"], item["version"]
        for dependency, pin in item["dependencies"].items():
            if dependency.lower() in members:
                require_listed(dependency, pin, min(deadline, time.monotonic() + 600), uploaded=True)
        if position:
            # Earlier uploads and indexing can take several minutes. Recheck
            # external pins in case one was unlisted after preflight.
            for dependency, pin in item["dependencies"].items():
                if dependency.lower() not in members:
                    require_listed(dependency, pin, time.monotonic())
        if time.monotonic() >= deadline:
            raise RuntimeError(f"Release train time budget exhausted before {package}. {RECOVERY}")
        print(f"Publishing {package} {version}.", flush=True)
        push(root / package / f"{package}.{version}.nupkg", key)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("artifacts", type=Path)
    publish(parser.parse_args().artifacts)
