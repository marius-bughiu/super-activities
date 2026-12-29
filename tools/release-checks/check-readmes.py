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


def check_cli_readme(package, markdown, prose):
    # Keep options on the command they belong to, including inline examples and POSIX continuations.
    examples = re.sub(r"\\\r?\n", " ", markdown)

    def commands(name):
        prefix = name.replace(" ", r"[ \t]+")
        return re.findall(rf"\b{prefix}[ \t]+[^`\r\n#;&|]+", examples, re.IGNORECASE)

    def option(command, flag):
        match = re.search(rf"\s{flag}(?:=|\s+)(\S+)", command)
        return match[1] if match else ""

    installs = [line for line in commands("dotnet tool install") if "m.super.cli" in line.lower().split()]
    pins = [option(line, "--version") for line in installs]
    if not pins or any(not re.fullmatch(r"\d+\.\d+\.\d+(?:-[\w.-]+)?", pin) for pin in pins):
        raise SystemExit(f"{package.name} README must pin --version on each M.Super.Cli tool install")

    # This local build supplies both packages. Later public installs can use other versions.
    preview = pins[0]
    if ("-preview." not in preview or {"--global", "-g"}.intersection(installs[0].split())
            or option(installs[0], "--source").removeprefix("./") != "artifacts/cli-feed"
            or option(installs[0], "--tool-path").removeprefix("./") != "artifacts/cli-tools"):
        raise SystemExit(f"{package.name} README must install the locally built preview from artifacts/cli-feed first")
    packs = commands("dotnet pack")
    if (not packs or f"-p:MinVerVersionOverride={preview}" not in packs[0].split()
            or option(packs[0], r"(?:-o|--output)").removeprefix("./") != "artifacts/cli-feed"):
        raise SystemExit(f"{package.name} README must pack {preview} into artifacts/cli-feed")
    inject = commands("super inject")
    if not inject or "--dry-run" not in inject[0].split() or option(inject[0], "--version") != preview:
        raise SystemExit(f"{package.name} README must show super inject --version {preview} --dry-run")
    guide = f"{REPO}/blob/main/docs/cli.md"
    if f"]({guide})" not in prose:
        raise SystemExit(f"{package.name} README must link to {guide}")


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
        if package_id == "M.Super.Cli":
            check_cli_readme(package, markdown, prose)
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
