"""Choose each package's baseline before restore and use the same release notes everywhere."""

import argparse
import os
from pathlib import Path
import re
import subprocess
from xml.etree import ElementTree
from zipfile import ZipFile

import manifest


ROOT = Path(__file__).resolve().parents[2]
REPO = "https://github.com/marius-bughiu/super-activities"
STABLE = re.compile(r"(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)")


def git(directory, *args):
    return subprocess.check_output(["git", *args], cwd=directory, encoding="utf-8").strip()


def baseline(project, prefix, current):
    versions = []
    # Solution restore includes siblings that may be tagged together but not yet published.
    pending = set(git(project, "tag", "--points-at", "HEAD").splitlines())
    pending.add(current)
    for tag in git(project, "tag", "--merged=HEAD", "--list", prefix + "*").splitlines():
        if tag not in pending and (match := STABLE.fullmatch(tag.removeprefix(prefix))):
            versions.append(tuple(map(int, match.groups())))
    return ".".join(map(str, max(versions))) if versions else ""


def prepare(project, current):
    props = ElementTree.parse(project / f"{project.name}.csproj")
    package = props.findtext(".//PackageId")
    prefix = props.findtext(".//MinVerTagPrefix")
    if package != "M." + project.name or prefix != package + "-v":
        raise ValueError(f"Invalid package identity for {project.name}")
    version = baseline(project, prefix, current)
    if not version and props.findtext(".//PackageValidationBaselineVersion"):
        raise ValueError(f"Missing reachable stable tag for {package}. Fetch full history and tags.")
    if current.startswith(prefix):
        release = current.removeprefix(prefix)
        floor = props.findtext(".//MinVerMinimumMajorMinor", "0.0")
        if tuple(map(int, release.split(".")[:2])) < tuple(map(int, floor.split("."))):
            raise ValueError(f"{package} has breaking changes. Release {floor}.0 or later.")

    notes = (project / "CHANGELOG.md").read_text(encoding="utf-8").strip()
    if not notes.startswith(f"# {package}\n"):
        raise ValueError(f"Missing changelog for {package}")
    revisions = prefix + version + "..HEAD" if version else "HEAD"
    # Restrict history to the project's own files. Describe shared changes in its curated notes.
    log = git(project, "log", "--no-merges", "--format=%H %s", revisions, "--", ".")
    if log:
        heading = f"Changes since {version}" if version else "Initial changes"
        notes += f"\n\n## {heading}\n"
        for row in log.splitlines():
            commit, _, subject = row.partition(" ")
            notes += f"\n- {subject or 'Untitled change'} ({commit[:10]})"
    folder = project / "obj/package-history"
    folder.mkdir(exist_ok=True, parents=True)
    (folder / "baseline.txt").write_text(version, encoding="utf-8")
    (folder / "CHANGELOG.md").write_text(notes + "\n", encoding="utf-8")
    print(f"{package} baseline {version or 'first release'}, {len(log.splitlines())} commits")


def check(archive, root, commit):
    with ZipFile(archive) as package:
        spec, = (name for name in package.namelist() if name.endswith(".nuspec"))
        metadata = ElementTree.fromstring(package.read(spec)).find("{*}metadata")
        name = metadata.findtext("{*}id")
        if not re.fullmatch(r"M\.Super\.[\w.]+", name):
            raise ValueError(f"Unexpected package ID {name}")
        repo = metadata.find("{*}repository")
        if (metadata.findtext("{*}authors") != "Marius Bughiu" or not metadata.findtext("{*}copyright")
                or metadata.findtext("{*}projectUrl") != REPO or repo is None
                or repo.get("type") != "git" or repo.get("url") != REPO or repo.get("commit") != commit):
            raise ValueError(f"Incomplete or inconsistent package metadata for {name}")
        assembly = name.removeprefix("M.")
        directory = "tools/net10.0/any" if name == manifest.CLI else "lib/net6.0"
        shipped = (name, *manifest.CLI_BUNDLE) if name == manifest.CLI else (name,)
        for project in shipped:
            library = project.removeprefix("M.")
            path = f"{directory}/{library}.xml"
            if package.namelist().count(path) != 1 or (
                    ElementTree.fromstring(package.read(path)).findtext("assembly/name") != library):
                raise ValueError(f"Wrong XML documentation for {library} in {name}")
        changelog = root / "src" / assembly / "obj/package-history/CHANGELOG.md"
        expected = changelog.read_text(encoding="utf-8").strip()
        packed = package.read("CHANGELOG.md").decode().replace("\r\n", "\n").strip()
        if packed != expected or metadata.findtext("{*}releaseNotes", "").strip() != expected:
            raise ValueError(f"Inconsistent release notes for {name}")
        print(f"Checked package identity, XML documentation and changelog in {archive.name}")
        return packed


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--check", type=Path, help="Verify packs instead of preparing for restore")
    parser.add_argument("--notes-file", type=Path, help="Export the single release package's notes")
    args = parser.parse_args()
    if args.check:
        packages = sorted(args.check.glob("*.nupkg"))
        if not packages or (args.notes_file and len(packages) != 1):
            parser.error("Expected packages to check, or exactly one for --notes-file")
        for path in packages:
            notes = check(path, ROOT, git(ROOT, "rev-parse", "HEAD"))
            if args.notes_file:
                args.notes_file.write_text(notes + "\n", encoding="utf-8")
        return
    if git(ROOT, "rev-parse", "--is-shallow-repository") != "false":
        parser.error("Package validation needs full history and release tags")
    current = os.environ.get("GITHUB_REF", "").removeprefix("refs/tags/")
    for path in sorted((ROOT / "src").glob("*/*.csproj")):
        prepare(path.parent, current)


if __name__ == "__main__":
    main()
