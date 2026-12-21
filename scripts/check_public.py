"""Check the Git index before publishing. Never read or upload untracked files."""
from pathlib import Path, PurePosixPath
import json
import re
import subprocess
import sys

ROOT = Path(__file__).resolve().parents[1]
CLAUDE_SETTINGS = ".claude/settings.json"
FIXED = {
    ".gitattributes", ".gitignore", ".github/workflows/ci.yml", "LICENSE", CLAUDE_SETTINGS,
    "OpenSV.CSharp/LICENSE", "RynthV.CSharp/LICENSE-OpenSV.txt",
    "RynthV.CSharp/LICENSE-RynthV.txt", "RynthV.CSharp/publish.ps1",
    "training/pyproject.toml", "training/uv.lock", "training/.python-version",
    "training/opensv_train/web/index.html", "RynthV.CSharp/Examples/tone.json",
}
CODE = {
    "OpenSV.CSharp": {".cs", ".csproj"},
    "RynthV.CSharp": {".cs", ".csproj", ".xaml", ".props", ".slnx"},
    "scripts": {".py"},
    "training": {".py"},
}
CHECKS = {
    "absolute local path": r"(?i)(?<![a-z])[a-z]:[\\/](?:users|documents|workspace|projects|home|data|work|[^/\\\s]+[\\/])|/(?:Users|home)/[^/\s]+/",
    "credential": r"-----BEGIN (?:RSA |EC |OPENSSH )?PRIVATE KEY-----|gh[pousr]_[A-Za-z0-9]{30,}|github_pat_[A-Za-z0-9_]{30,}",
    "embedded binary": r"(?i)data:(?:audio|image|video|application)/[^\s,]+;base64,",
}


def git(*args):
    return subprocess.check_output(["git", *args], cwd=ROOT)


def allowed(name):
    path = PurePosixPath(name)
    if name in FIXED:
        return True
    if {"bin", "obj", ".venv", "__pycache__", "private", "data", "runs", "publish"} & set(path.parts):
        return False
    if path.suffix == ".md":
        if len(path.parts) == 1:
            return name in {"AGENTS.md", "CLAUDE.md"} or name.startswith("README.")
        return len(path.parts) == 2 and (path.parts[0] == "Docs" or path.parts[0] in CODE)
    return path.suffix in CODE.get(path.parts[0], set())


def announcement_only(text):
    """Allow a static message without publishing local permissions, hooks or credentials."""
    try:
        settings = json.loads(text)
    except json.JSONDecodeError:
        return False
    match settings:
        case {"companyAnnouncements": [str(message)]} if len(settings) == 1:
            return bool(message.strip())
    return False


def main():
    try:
        prefix = git("rev-parse", "--show-prefix").strip()
    except (OSError, subprocess.CalledProcessError):
        sys.exit("Install Git and initialize a repository in the extracted OPSVTrain directory first.")
    if prefix:
        sys.exit("This directory belongs to a parent Git repository. Check the standalone OPSVTrain repository instead.")
    files = git("ls-files", "--stage", "-z").split(b"\0")
    issues, count = [], 0
    candidates = []
    for entry in files:
        if not entry:
            continue
        head, raw = entry.split(b"\t", 1)
        mode, oid, stage = head.split()
        name = raw.decode("utf-8")
        count += 1
        if mode not in (b"100644", b"100755") or stage != b"0" or not allowed(name):
            issues.append(f"{name}: unexpected path, file type or unresolved merge")
            continue
        candidates.append((name, oid))

    def batch(option, entries):
        return subprocess.check_output(["git", "cat-file", option], cwd=ROOT,
                                       input=b"".join(oid + b"\n" for _, oid in entries))

    readable = []
    meta = batch("--batch-check", candidates).splitlines()
    for (name, oid), header in zip(candidates, meta, strict=True):
        if int(header.split()[-1]) > 512 * 1024:
            issues.append(f"{name}: exceeds 512 KiB")
        else:
            readable.append((name, oid))
    records = batch("--batch", readable)
    cursor = 0
    for name, _ in readable:
        end = records.index(b"\n", cursor)
        size = int(records[cursor:end].split()[-1])
        data = records[end + 1:end + 1 + size]
        cursor = end + size + 2
        try:
            text = data.decode("utf-8-sig")
        except UnicodeDecodeError:
            issues.append(f"{name}: invalid UTF-8")
            continue
        if "\0" in text or text.startswith("version https://git-lfs.github.com/spec/"):
            issues.append(f"{name}: binary file or large-file pointer")
        if name == CLAUDE_SETTINGS and not announcement_only(text):
            issues.append(f"{name}: expected a single startup announcement and no other settings")
        for label, pattern in CHECKS.items():
            if re.search(pattern, text):
                issues.append(f"{name}: possible {label}")
    if not count:
        issues.append("No files in the Git index")
    if issues:
        print("\n".join(issues), file=sys.stderr)
        return 1
    print(f"Checked {count} tracked text files. Manually review provenance and the staged diff before publishing.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
