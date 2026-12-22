"""Check the packed logo, README and telemetry support links selected by each manifest."""

import re
import sys
from pathlib import Path
from xml.etree import ElementTree
from zipfile import ZipFile


ROOT = Path(__file__).resolve().parents[2]
RAW = "https://raw.githubusercontent.com/marius-bughiu/super-activities/main/"
REPO = "https://github.com/marius-bughiu/super-activities"
SUPPORT = (REPO + "/security/advisories", REPO + "/blob/main/docs/telemetry-remediation.md")


def check(package):
    with ZipFile(package) as archive:
        manifest, = (name for name in archive.namelist() if name.endswith(".nuspec"))
        metadata = ElementTree.fromstring(archive.read(manifest)).find("{*}metadata")
        readme = metadata.findtext("{*}readme")
        icon = metadata.findtext("{*}icon")
        if not readme or not icon:
            raise SystemExit(f"{package.name} needs a readme and icon in its manifest")
        asset = "assets/" + Path(icon).name
        if archive.read(icon) != (ROOT / asset).read_bytes():
            raise SystemExit(f"{package.name} icon differs from {asset}")
        markdown = archive.read(readme).decode("utf-8-sig")
        # NuGet Gallery disables HTML and requires an absolute URL on an allowed host.
        # Check the first line so an example inside a code fence cannot satisfy this test.
        logo = r"!\[([^\]\r\n]+)\]\(" + re.escape(RAW + asset) + r"\)"
        match = re.fullmatch(logo, markdown.partition("\n")[0].rstrip())
        if not match or not match[1].strip():
            raise SystemExit(f"{package.name} must start with a Markdown logo pointing to {RAW + asset}")
        if metadata.findtext("{*}id") == "M.Super.Activities":
            expected = (ROOT / "src/Super.Activities/README.md").read_bytes()
            if archive.read(readme) != expected:
                raise SystemExit(f"{package.name} needs its own standalone activity README")
        if metadata.findtext("{*}id") in ("M.Super.Extensions", "M.Super.AppInsights.Activities"):
            notes = (metadata.findtext("{*}releaseNotes") or "").split()
            for url in SUPPORT:
                if f"]({url})" not in markdown:
                    raise SystemExit(f"{package.name} README must link to {url}")
                if url not in notes:
                    raise SystemExit(f"{package.name} release notes must link to {url}")
        print(f"Checked {readme} in {package.name}")


if __name__ == "__main__":
    packages = sorted(Path(sys.argv[1]).glob("*.nupkg"))
    if not packages:
        raise SystemExit("No packages to check")
    for package in packages:
        check(package)
