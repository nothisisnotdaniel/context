#!/usr/bin/env python3
"""Collect the waiting changelog entries into CHANGELOG.md, and check a release pull request.

Usage, at the repo root (Python 3.9+, standard library only):
- `python3 .github/scripts/changelog.py collect X.Y.Z` moves every entry file in `changelog/` into the
  `## X.Y.Z` section of `CHANGELOG.md` and deletes the entry files. It creates the file and the section
  when they are missing and keeps the sections ordered by number, newest on top.
- `python3 .github/scripts/changelog.py check` (the changelog job of .github/workflows/ci.yml) reads the
  pull request title from the environment variable `PR_TITLE` and passes only when the title is exactly
  `release vX.Y.Z` and that section holds at least one entry. Entries still waiting only give a warning.

An entry is `changelog/<job number>-<slug>.md`: one or two plain sentences, at most 300 characters, no
heading or bullet; a byte order mark at its start is ignored. An entry file over 4 KB or a CHANGELOG.md over
1 MB is refused. A missing `changelog/` means nothing is waiting; names starting with a dot are ignored.

`collect` checks everything before it writes, so a refused run changes no file. It writes CHANGELOG.md
first and deletes the entries after that, and never adds a line the section already has, so a run that
stopped in between can be repeated. Exit codes: 0 done, 1 refused, 2 wrong usage. Messages name a file but
never show an entry's text, and the title is only matched as a whole, never evaluated or echoed.
"""
import os
import re
import stat
import sys
import unicodedata

FOLDER = "changelog"
CHANGELOG = "CHANGELOG.md"
TITLE = "# Changelog"
MAX_LENGTH = 300
MAX_ENTRY_BYTES = 4 * 1024
MAX_CHANGELOG_BYTES = 1024 * 1024
NUMBER = r"(?:0|[1-9][0-9]*)"
VERSION = re.compile(rf"{NUMBER}\.{NUMBER}\.{NUMBER}")
RELEASE_TITLE = re.compile(rf"release v({VERSION.pattern})")
ENTRY_NAME = re.compile(r"[0-9]+-[a-z0-9-]+\.md")
SECTION = re.compile(rf"## ({VERSION.pattern})\s*")
HEADING = re.compile(r"#{1,2}\s")
ZERO_WIDTH_JOINER = "\u200d"  # part of many emoji


class Refused(Exception):
    """The command cannot go on; the message is what the user sees."""


def version_key(version):
    """The version as numbers, so that 0.10.0 is above 0.9.0."""
    return tuple(int(part) for part in version.split("."))


def shown(name):
    """A file name as plain ASCII, so that no odd name can break up the output."""
    return f"{FOLDER}/" + name.encode("unicode_escape").decode("ascii")


def is_control(char):
    """True for a control or invisible character other than the line feed."""
    return char not in ("\n", ZERO_WIDTH_JOINER) and unicodedata.category(char) in ("Cc", "Cf", "Zl", "Zp")


def read_bytes(path, limit, name):
    """The file's bytes; a file over the limit is refused without being read further."""
    with open(path, "rb") as f:
        data = f.read(limit + 1)
    if len(data) > limit:
        raise Refused(f"{name}: the file is over {limit} bytes")
    return data


def waiting_names():
    """The names of everything in changelog/ that has no leading dot; none when the folder is missing."""
    if not os.path.lexists(FOLDER):
        return []
    if os.path.islink(FOLDER) or not os.path.isdir(FOLDER):
        raise Refused(f"{FOLDER} is not a folder")
    return [name for name in os.listdir(FOLDER) if not name.startswith(".")]


def read_entry(name):
    """The entry file as one line of text."""
    if not ENTRY_NAME.fullmatch(name):
        raise Refused(f"{shown(name)}: the name must be <job number>-<slug>.md (a-z, 0-9 and -)")
    path = os.path.join(FOLDER, name)
    if not stat.S_ISREG(os.lstat(path).st_mode):
        raise Refused(f"{shown(name)}: not a regular file")
    data = read_bytes(path, MAX_ENTRY_BYTES, shown(name))
    try:
        text = data.decode("utf-8-sig").replace("\r\n", "\n")
    except UnicodeDecodeError:
        raise Refused(f"{shown(name)}: not UTF-8") from None
    if any(is_control(char) for char in text):
        raise Refused(f"{shown(name)}: holds a control or invisible character")
    lines = [line.strip() for line in text.split("\n") if line.strip()]
    if not lines:
        raise Refused(f"{shown(name)}: empty")
    if any(line.startswith(("#", "-", "*")) for line in lines):
        raise Refused(f"{shown(name)}: a line starts with #, - or *; write plain sentences")
    entry = " ".join(lines)
    if len(entry) > MAX_LENGTH:
        raise Refused(f"{shown(name)}: longer than {MAX_LENGTH} characters")
    return entry


def read_changelog():
    """The lines of CHANGELOG.md (split at line feeds only, so joining gives the same text), or None."""
    if not os.path.lexists(CHANGELOG):
        return None
    if not stat.S_ISREG(os.lstat(CHANGELOG).st_mode):
        raise Refused(f"{CHANGELOG} is not a regular file")
    data = read_bytes(CHANGELOG, MAX_CHANGELOG_BYTES, CHANGELOG)
    try:
        return data.decode("utf-8").split("\n")
    except UnicodeDecodeError:
        raise Refused(f"{CHANGELOG} is not UTF-8") from None


def find_section(lines, version):
    """(start, end) of the version's section, heading included, or None."""
    for start, line in enumerate(lines):
        match = SECTION.fullmatch(line)
        if match and match.group(1) == version:
            return start, section_end(lines, start)
    return None


def section_end(lines, start):
    """The index of the next heading of level 1 or 2 after start, or the end of the file."""
    return next((i for i in range(start + 1, len(lines)) if HEADING.match(lines[i])), len(lines))


def insert(lines, at, block, blank_before):
    """Insert block after the last line with text before index at, keeping blank lines around headings."""
    while at > 0 and not lines[at - 1].strip():
        at -= 1
    if at > 0 and blank_before:
        block = ["", *block]
    if at < len(lines) and lines[at].strip():
        block = [*block, ""]
    lines[at:at] = block
    if lines[-1]:
        lines.append("")


def add_entries(lines, version, entries):
    """Add the entries the version's section does not have yet; create the section when it is missing."""
    section = find_section(lines, version)
    present = {line.rstrip() for line in lines[section[0]:section[1]]} if section else set()
    # dict.fromkeys drops equal entries and keeps their order.
    new = [line for line in dict.fromkeys(f"- {entry}" for entry in entries) if line not in present]
    if section:
        if new:
            only_heading = not any(line.strip() for line in lines[section[0] + 1:section[1]])
            insert(lines, section[1], new, blank_before=only_heading)
        return
    versions = [(i, match.group(1)) for i, match in enumerate(map(SECTION.fullmatch, lines)) if match]
    at = next((i for i, other in versions if version_key(other) < version_key(version)), None)
    if at is None:
        at = section_end(lines, versions[-1][0]) if versions else len(lines)
    insert(lines, at, [f"## {version}", "", *new], blank_before=True)


def collect(version):
    """Move the waiting entries into the version's section."""
    if not VERSION.fullmatch(version):
        raise Refused("the version must be a plain X.Y.Z, for example 1.4.0")
    names = sorted(waiting_names(), key=lambda name: (int(re.match(r"[0-9]*", name).group() or 0), name))
    entries = [read_entry(name) for name in names]
    lines = read_changelog()
    if not names:
        if lines is None or not find_section(lines, version):
            raise Refused(f"nothing is waiting in {FOLDER}/ and {CHANGELOG} has no section '## {version}'. "
                          "If the version changed, rename the heading of the unreleased version by hand.")
        print(f"Nothing is waiting; {CHANGELOG} already has '## {version}'.")
        return
    if lines is None or not any(line.strip() for line in lines):
        lines = [TITLE, ""]
    add_entries(lines, version, entries)
    with open(CHANGELOG, "wb") as f:
        f.write("\n".join(lines).encode("utf-8"))
    for name in names:
        os.remove(os.path.join(FOLDER, name))
    print(f"Changelog entries moved into '## {version}' of {CHANGELOG}: {len(names)}.")


def check(title):
    """Pass only when the title is a release title and its version has at least one entry."""
    match = RELEASE_TITLE.fullmatch(title)
    if not match:
        raise Refused("the pull request title must be exactly 'release vX.Y.Z'")
    version = match.group(1)
    lines = read_changelog() or []
    section = find_section(lines, version)
    if not section or not any(re.match(r"- \s*\S", line) for line in lines[section[0]:section[1]]):
        raise Refused(f"{CHANGELOG} has no entries under '## {version}'. If the version changed, first rename "
                      "the unreleased version's heading by hand. Run this on develop and commit the result: "
                      f"python3 .github/scripts/changelog.py collect {version}")
    waiting = len(waiting_names())
    if waiting:
        # The form GitHub shows as a warning on the run.
        print(f"::warning::Changelog entries still waiting in {FOLDER}/: {waiting}. "
              f"To add them, run python3 .github/scripts/changelog.py collect {version}")
    print(f"{CHANGELOG} has entries for {version}.")


def main(args):
    """Run the command; return the exit code."""
    # The form GitHub shows as an error on the run; only check runs there.
    prefix = "::error::" if args == ["check"] else ""
    try:
        if len(args) == 2 and args[0] == "collect":
            collect(args[1])
        elif args == ["check"]:
            check(os.environ.get("PR_TITLE", ""))
        else:
            print("Usage: changelog.py collect X.Y.Z | changelog.py check", file=sys.stderr)
            return 2
    except Refused as e:
        print(f"{prefix}changelog: {e}", file=sys.stderr)
        return 1
    except OSError as e:
        # The path is made plain ASCII, as in shown().
        path = str(e.filename or "a file").encode("unicode_escape").decode("ascii")
        print(f"{prefix}changelog: cannot read or write {path}: {e.strerror}", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    raise SystemExit(main(sys.argv[1:]))
