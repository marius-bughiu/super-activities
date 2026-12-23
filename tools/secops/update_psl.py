#!/usr/bin/env python3
"""Replace the Public Suffix List in M.Super.SecOps.Activities with the current one. See README.md."""

from pathlib import Path
import re
import sys
import urllib.request


ROOT = Path(__file__).resolve().parents[2]
PROJECT = ROOT / "src/Super.SecOps.Activities"
LIST = PROJECT / "Data/public_suffix_list.dat"
NOTICE = PROJECT / "BUNDLED-NOTICES"
URL = "https://publicsuffix.org/list/public_suffix_list.dat"


def inspect(data):
    """Return the version and commit of a complete list. Raise ValueError for anything else."""
    text = data.decode("utf-8")
    marks = [f"// ==={edge} {section} DOMAINS===" for section in ("ICANN", "PRIVATE") for edge in ("BEGIN", "END")]
    places = [text.find(mark) for mark in marks]
    if -1 in places or places != sorted(places) or "https://mozilla.org/MPL/2.0/" not in text[:2000]:
        raise ValueError("The download is not a complete Public Suffix List.")
    rules = sum(1 for line in text.splitlines() if line.strip() and not line.startswith("//"))
    if rules < 9000:
        raise ValueError(f"The list has only {rules} rules.")
    version = re.search(r"^// VERSION: ([\w-]+)$", text, re.M)
    commit = re.search(r"^// COMMIT: ([0-9a-f]{40})$", text, re.M)
    if not version or not commit:
        raise ValueError("The list has no version or commit.")
    return version[1], commit[1]


def notice(version, commit):
    return f"""Data in Super.SecOps.Activities.dll

Public Suffix List {version}, unmodified
License: Mozilla Public License 2.0, https://mozilla.org/MPL/2.0/
Source: https://github.com/publicsuffix/list/blob/{commit}/public_suffix_list.dat
The complete source form is the embedded resource Super.SecOps.Activities.Data.public_suffix_list.dat.
"""


def main():
    with urllib.request.urlopen(URL, timeout=60) as response:
        data = response.read(10_000_001)
    version, commit = inspect(data)
    LIST.write_bytes(data)
    NOTICE.write_text(notice(version, commit), encoding="utf-8")
    print(f"Wrote version {version}. Run the commands in tools/secops/README.md next.")


if __name__ == "__main__":
    try:
        main()
    except (OSError, ValueError) as error:
        sys.exit(f"Cannot update the list. {error}")
