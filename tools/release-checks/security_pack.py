"""Check that the security review pack has a complete page for every package.

This compares headings, names and versions. A reviewer still has to check that the text is true.
"""

from pathlib import Path
import json
import re
import sys
from xml.etree import ElementTree

from crypto import PAGE as INVENTORY, ROOT, contains, read_table, strip_text


FOLDER = "docs/security"
OVERVIEW = f"{FOLDER}/README.md"
FILES = f"{FOLDER}/local-artifacts.md"
SECTIONS = ("Destinations", "Data", "Local files", "Secrets", "Permissions", "Cryptography", "When it fails")
# These hosts only name a file format or a schema. The code never connects to them.
FORMATS = {"cyclonedx.org", "docs.oasis-open.org", "json-schema.org", "raw.githubusercontent.com",
           "purl.oclc.org", "schemas.microsoft.com", "schemas.openxmlformats.org", "schemas.uipath.com", "www.w3.org"}
# The overview explains these patterns under "Keep this pack current".
VARIABLE = r"(?:APPLICATIONINSIGHTS|AZURE|IDENTITY|MSI|OTEL|SUPER)_\w+"
STORE = r"super-[\w-]*-|\w[\w.-]*\.(?:bin|cache|db|jsonl|log)"
FILE = r"\w[\w.-]*\.(?:csv|json|txt)"


def outline(package):
    return "\n\n".join([f"# {package}", *(f"## {section}" for section in SECTIONS)])


def read_sources(root, project):
    """Return the text of each C# file that a project compiles, including the shared files that it names."""
    folder = root / project
    paths = [*folder.rglob("*.cs")]
    for file in folder.glob("*.csproj"):
        for item in ElementTree.parse(file).iter("Compile"):
            # One item can name several patterns.
            for shared in item.get("Include", "").replace("\\", "/").split(";"):
                if shared.strip().startswith("../"):
                    paths += folder.parent.glob(shared.strip().removeprefix("../"))
    return {path.relative_to(root).as_posix(): path.read_text(encoding="utf-8")
            for path in sorted(paths) if not re.search("/(?:bin|obj)/", path.as_posix())}


def read_names(text):
    """Return the environment variables, file names and hosts that a C# file spells out."""
    source = re.sub(r"^\s*//.*", "", text, flags=re.M)
    names = set(re.findall(f'"({VARIABLE})"', strip_text(source)[0]))
    names.update(re.findall(f'"({STORE}|{FILE})"', source))
    names.update(set(re.findall(r'"https?://([\w.-]+)', source)) - FORMATS)
    return sorted(names)


def check_page(root, package, pages, algorithms):
    """Describe what one page leaves out, compared with the code of its package."""
    name = f"{FOLDER}/{package}.md"
    project = f"src/{package.removeprefix('M.')}"
    page = pages[name]
    sections = dict(re.findall(r"^## (.+)\n([\s\S]*?)(?=^## |\Z)", page, re.M))
    for section in SECTIONS:
        if not sections.get(section, "").strip():
            yield f"{name} needs text under '## {section}'. Write \"None.\" and the reason if nothing applies."
    if f"]({package}.md)" not in pages[OVERVIEW]:
        yield f"{OVERVIEW} does not link to {package}.md. Add the package to its table."
    sources = read_sources(root, project)
    for word, file in {word: file for file, text in sources.items() for word in read_names(text)}.items():
        for target in (name, FILES) if re.fullmatch(STORE, word) else (name,):
            if not contains(re.escape(word), pages[target]):
                yield f"{target} does not mention {word}, which {file} uses."
    cryptography = " ".join(sections.get("Cryptography", "").split())
    for file, algorithm in sorted(algorithms):
        if file in sources and not contains(re.escape(algorithm), cryptography):
            yield f"{name} does not mention {algorithm} under '## Cryptography'. {INVENTORY} lists it for {file}."
    lock = json.loads((root / project / "packages.lock.json").read_text(encoding="utf-8"))
    locked = {(dependency, entry.get("resolved")) for group in lock["dependencies"].values()
              for dependency, entry in group.items()}
    for dependency, version in re.findall(r"`([\w.]+)` (\d+(?:\.\d+)+(?:-\w+(?:[.-]\w+)*)?)", page):
        if (dependency, version) not in locked:
            yield (f"{name} describes {dependency} {version}, but {project} restores another version."
                   " Check what the new version sends, stores and calls. Then update the page.")


def check_links(root, name, page):
    """Describe each link to a missing file, and to a test or method that the file no longer has."""
    for label, target in re.findall(r"\[([^\]]+)\]\((?!https?:|#)([^)#]+)", page):
        path = root / FOLDER / target
        if not path.exists():
            yield f"{name} links to {target}, which does not exist."
        elif path.suffix in (".cs", ".py") and (code := re.fullmatch(r"`(\w+)`", label)):
            if not contains(code[1], path.read_text(encoding="utf-8")):
                yield f"{name} names {code[1]}, which is no longer in {target}."


def problems(root):
    """Describe each gap in the pack, with the edit that closes it."""
    packages = json.loads((root / ".github/release.json").read_text(encoding="utf-8"))["packages"]
    pages = {OVERVIEW: "", FILES: ""} | {path.relative_to(root).as_posix(): path.read_text(encoding="utf-8")
                                         for path in sorted((root / FOLDER).glob("*.md"))}
    algorithms, _ = read_table(root)
    errors = []
    for package in packages:
        name = f"{FOLDER}/{package}.md"
        if name in pages:
            errors += check_page(root, package, pages, algorithms)
        else:
            errors.append(f"{package} has no page in the security review pack. Create {name} from the outline"
                          f" below, answer each heading from the code and link the page from {OVERVIEW}.\n\n"
                          f"{outline(package)}")
    for name, page in pages.items():
        if Path(name).name.startswith("M.") and Path(name).stem not in packages:
            errors.append(f"{name} belongs to no package in .github/release.json. Rename or delete it.")
        errors += check_links(root, name, page)
    return errors


if __name__ == "__main__":
    if errors := problems(ROOT):
        sys.exit("\n\n".join(errors))
    print(f"{FOLDER} covers every package in .github/release.json.")
