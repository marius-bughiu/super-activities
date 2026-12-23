"""Verify the pinned activity classes using official NuGet package metadata."""
import argparse
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import tempfile

HERE = Path(__file__).resolve().parent
FEED = "https://pkgs.uipath.com/official/flatcontainer"


def download(manifest, folder):
    packages = {(item["id"].lower(), item["version"]) for item in json.loads(manifest.read_bytes())}
    for name, version in sorted(packages):
        if not re.fullmatch(r"uipath(?:\.[a-z0-9]+)+", name) or not re.fullmatch(r"[0-9]+(?:\.[0-9]+){2}", version):
            raise ValueError("Expected a UiPath package ID and a pinned release version")
        filename = f"{name}.{version}.nupkg"
        subprocess.run(["curl", "-fsS", "--proto", "=https", "--retry", "3", "--max-filesize", "67108864",
                        "-o", str(folder / filename), f"{FEED}/{name}/{version}/{filename}"], check=True, timeout=120)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--packages", type=Path, help="Read only local .nupkg files from a directory or NuGet cache")
    args = parser.parse_args()
    manifest = HERE / "packages.json"
    with tempfile.TemporaryDirectory() as work:
        folder = Path(work)
        if args.packages is None:
            download(manifest, folder)
        # Keep repository build targets and external package sources out of the file-based app.
        for name in ("Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props"):
            (folder / name).write_text("<Project />", encoding="utf-8")
        (folder / "NuGet.Config").write_text(
            "<configuration><packageSources><clear/></packageSources></configuration>", encoding="utf-8")
        script = shutil.copyfile(HERE / "ValidateActivities.cs", folder / "ValidateActivities.cs")
        env = dict(os.environ, HOME=work, DOTNET_CLI_HOME=work, DOTNET_NOLOGO="1",
                   DOTNET_GENERATE_ASPNET_CERTIFICATE="false", DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE="true",
                   DOTNET_CLI_TELEMETRY_OPTOUT="1")
        subprocess.run(["dotnet", "run", "--file", str(script), "--", str(manifest),
                        str((args.packages or folder).resolve())], cwd=folder, env=env, check=True, timeout=180)


if __name__ == "__main__":
    main()
