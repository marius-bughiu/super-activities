"""Compare the command table of super guard with the commands that UiPath ships.

--installed walks the help of the uip command on PATH. It runs uip with --help only.
--published reads the catalog that UiPath generates from the help of all its tools.

A command that is missing from the table is denied by super guard until someone adds it with a class.
Some commands have no readable help, in the catalog of UiPath or on one operating system. withoutHelp in the table
lists the ones that somebody reviewed. Groups there have no class, so super guard denies them with all their subcommands.
"""
import argparse
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import urllib.request

ROOT = Path(__file__).resolve().parents[2]
TABLE = ROOT / "src/Super.Cli/Guard/uip-commands.json"
CATALOG = "https://raw.githubusercontent.com/UiPath/skills/main/assets/uip-catalog-snapshot.json"
MAX_BYTES = 10 * 1024 * 1024
NAME = re.compile(r"[a-z][a-z0-9-]*")
CLASSES = {"local", "read", "credentialRead", "tenantWrite", "publish", "destructive", "control"}
# The help walk contacts nobody: no telemetry, no update and no download of further tools.
OFFLINE = {
    "UIPATH_TELEMETRY_DISABLED": "1",
    "UIPATH_CLI_DISABLE_AUTOINSTALL": "true",
    "UIPATH_CLI_DISABLE_VERSION_SYNC": "1",
}


def load_table(path=TABLE):
    table = json.loads(Path(path).read_text(encoding="utf-8"))
    commands = [command for names in table["classes"].values() for command in names]
    if set(table["classes"]) != CLASSES:
        raise ValueError("The table must hold exactly the known classes.")
    if len(commands) != len(set(commands)):
        raise ValueError("A command has two classes.")
    for names in table["classes"].values():
        if names != sorted(names):
            raise ValueError("The commands of each class must be sorted.")
    reviewed = table["withoutHelp"]
    if set(reviewed["groups"]) & set(commands) or not set(reviewed["commands"]) <= set(commands):
        raise ValueError("withoutHelp must hold groups without a class and commands with one.")
    return set(commands), table["aliases"], reviewed


def groups_of(commands):
    return {" ".join(words[:count]) for words in map(str.split, commands) for count in range(1, len(words))}


def missing(found, commands, aliases, reviewed):
    """Names that the table holds neither as a command nor as a group of commands."""
    groups = groups_of(commands) | set(reviewed["groups"])
    return sorted(name for name in found if name not in commands and name not in groups and name not in aliases)


def value(data, name):
    # The CLI changed the case of its JSON keys before.
    return next((item for key, item in data.items() if key.lower() == name.lower()), None) if isinstance(data, dict) else None


def subcommands(text):
    """Names and aliases of the subcommands in one help document, or None if it is not one."""
    try:
        document, _ = json.JSONDecoder().raw_decode(text.lstrip())
    except ValueError:
        return None
    data = value(document, "Data")
    if not isinstance(data, dict):
        return None
    names = []
    for entry in value(data, "Subcommands") or []:
        # For example "or|orchestrator [options]".
        parts = re.sub(r"\s*[<\[].*", "", str(value(entry, "Name") or "")).strip().split("|")
        if not all(NAME.fullmatch(part) for part in parts):
            raise ValueError("The help has a command name in a new format.")
        if parts[0] != "help":
            names.append(parts)
    return names


def run_help(path):
    """The help text, or None if the command failed."""
    program = shutil.which("uip")
    if program is None:
        raise ValueError("uip is not on PATH.")
    result = subprocess.run([program, *path.split(), "--help", "--output", "json"], capture_output=True, text=True,
                            encoding="utf-8", timeout=120, env={**os.environ, **OFFLINE}, stdin=subprocess.DEVNULL)
    return result.stdout if result.returncode == 0 else None


def walk(commands, help_text=run_help):
    """All names, and those whose help cannot be read. Such a name can hide subcommands."""
    groups = groups_of(commands)
    top = subcommands(help_text("") or "")
    if not top:
        raise ValueError("uip --help has no list of commands.")
    found, unread, pending = set(), set(), [("", names) for names in top]
    while pending:
        parent, names = pending.pop()
        found.update(f"{parent} {name}".strip() for name in names)
        path = f"{parent} {names[0]}".strip()
        if path.count(" ") > 6:
            raise ValueError("The help does not end.")
        text = help_text(path)
        children = subcommands(text) if text is not None else None
        # Only a known command without subcommands can answer with other text.
        if text is None or path in groups and not children or children is None and path not in commands:
            unread.add(path)
        pending.extend((path, child) for child in children or [])
    return found, unread


def download(url=CATALOG):
    with urllib.request.urlopen(url, timeout=60) as response:
        content = response.read(MAX_BYTES + 1)
    if len(content) > MAX_BYTES:
        raise ValueError("The catalog is too large.")
    return read_catalog(json.loads(content))


def read_catalog(catalog):
    """All names, and those whose help UiPath could not read. Such a name can hide subcommands."""
    lists = [catalog.get("verbs"), catalog.get("unwalkable_groups")]
    for names in lists:
        if not isinstance(names, list) or not all(isinstance(name, str) and all(map(NAME.fullmatch, name.split(" "))) for name in names):
            raise ValueError("The catalog has a new format.")
    return tuple(map(set, lists))


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    source = parser.add_mutually_exclusive_group(required=True)
    source.add_argument("--installed", action="store_true")
    source.add_argument("--published", action="store_true")
    options = parser.parse_args()
    try:
        commands, aliases, reviewed = load_table()
        found, unread = walk(commands) if options.installed else download()
    except (ValueError, OSError, subprocess.TimeoutExpired) as error:
        print(f"Cannot compare the commands. {error}", file=sys.stderr)
        return 2
    # A walk that reads almost nothing must not pass.
    if not {"login", "rpa analyze", "rpa publish"} <= found:
        print("Cannot compare the commands. Well-known names are missing from the source.", file=sys.stderr)
        return 2
    names = missing(found, commands, aliases, reviewed)
    for name in names:
        print(f"Missing from {TABLE.relative_to(ROOT)}: uip {name}")
    unread = sorted(unread - set(reviewed["groups"]) - set(reviewed["commands"]))
    for name in unread:
        print(f"Not reviewed in withoutHelp of {TABLE.relative_to(ROOT)}: uip {name}")
    print(f"Compared {len(found)} names. {len(names)} are missing. {len(unread)} without readable help are not reviewed.")
    return 1 if names or unread else 0


if __name__ == "__main__":
    sys.exit(main())
