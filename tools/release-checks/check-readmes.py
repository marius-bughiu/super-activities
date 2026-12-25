"""Check each package's own README, Gallery image and security links."""

import json
import re
import sys
from pathlib import Path
from xml.etree import ElementTree
from zipfile import ZipFile


ROOT = Path(__file__).resolve().parents[2]
RAW = "https://raw.githubusercontent.com/marius-bughiu/super-activities/main/"
REPO = "https://github.com/marius-bughiu/super-activities"
SUPPORT = (REPO + "/security/advisories", REPO + "/blob/main/docs/telemetry-remediation.md")
EXTENSIONS = "M.Super.Extensions"
PACKAGES = json.loads((ROOT / ".github/release.json").read_text(encoding="utf-8"))["packages"]


def sends_telemetry(package):
    """Whether the package is the framework or brings it along."""
    return package == EXTENSIONS or any(map(sends_telemetry, PACKAGES[package]))


def check(package, root=ROOT):
    with ZipFile(package) as archive:
        manifest, = (name for name in archive.namelist() if name.endswith(".nuspec"))
        metadata = ElementTree.fromstring(archive.read(manifest)).find("{*}metadata")
        package_id = metadata.findtext("{*}id") or ""
        if not re.fullmatch(r"M\.Super\.[\w.]+", package_id):
            raise SystemExit(f"{package.name} has an unexpected package ID {package_id!r}")
        readme = metadata.findtext("{*}readme")
        icon = metadata.findtext("{*}icon")
        if readme != "README.md" or not icon or readme not in archive.namelist() or icon not in archive.namelist():
            raise SystemExit(f"{package.name} needs a packed README.md and icon matching its manifest")
        asset = "assets/" + Path(icon).name
        if archive.read(icon) != (root / asset).read_bytes():
            raise SystemExit(f"{package.name} icon differs from {asset}")
        expected = root / "src" / package_id.removeprefix("M.") / "README.md"
        content = archive.read(readme)
        if not expected.is_file() or content != expected.read_bytes():
            raise SystemExit(f"{package.name} needs its own README from {expected}")
        markdown = content.decode("utf-8-sig")
        # NuGet Gallery disables HTML and requires an absolute URL on an allowed host.
        # Check the first line so an example inside a code fence cannot satisfy this test.
        logo = r"!\[([^\]\r\n]+)\]\(" + re.escape(RAW + asset) + r"\)"
        match = re.fullmatch(logo, markdown.partition("\n")[0].rstrip())
        if not match or not match[1].strip():
            raise SystemExit(f"{package.name} must start with a Markdown logo pointing to {RAW + asset}")
        prose = re.sub(r"^ *```[^\n]*\n[\s\S]*?^ *```[ \t]*\r?$", "", markdown, flags=re.MULTILINE)
        if not re.search(r"^# " + re.escape(package_id) + r"\r?$", prose, re.MULTILINE):
            raise SystemExit(f"{package.name} README must include the package title '# {package_id}'")
        # A relative path on a Gallery page would resolve against nuget.org, not this repository.
        for target in re.findall(r"\]\(([^)]+)\)", prose):
            if not target.startswith(("https://", "#")):
                raise SystemExit(f"{package.name} README has a relative or unsupported link to {target}")
        review = f"{REPO}/blob/main/docs/security/{package_id}.md"
        if f"]({review})" not in prose:
            raise SystemExit(f"{package.name} README must link to its page in the security review pack: {review}")
        if sends_telemetry(package_id):
            notes = metadata.findtext("{*}releaseNotes") or ""
            for url in SUPPORT:
                if f"]({url})" not in prose:
                    raise SystemExit(f"{package.name} README must link to {url}")
                if url not in notes.split() and f"]({url})" not in notes:
                    raise SystemExit(f"{package.name} release notes must link to {url}")
        print(f"Checked {readme} in {package.name}")


if __name__ == "__main__":
    packages = sorted(Path(sys.argv[1]).glob("*.nupkg"))
    if not packages:
        raise SystemExit("No packages to check")
    for package in packages:
        check(package)
