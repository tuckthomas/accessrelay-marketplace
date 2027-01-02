"""Select jobs for the whole push or the PR's tested merge tree. No third-party dependencies."""
import json
import os
from pathlib import Path
import re
import subprocess


def git(*args):
    return subprocess.check_output(["git", *args])


def comment_only(base, path):
    # Recognize edits to ordinary standalone comments only. Keep directives,
    # new/deleted files, mode changes, and ambiguous edits on their normal paths.
    token = {".py": "# ", ".ps1": "# ", ".rs": "// ", ".cs": "// ",
             ".ts": "// ", ".tsx": "// ", ".js": "// ", ".mjs": "// "}.get(Path(path).suffix)
    if not token:
        return False
    patch = git("diff", "--no-ext-diff", "--no-textconv", "--no-renames", "-U0",
                base, "HEAD", "--", ":(literal)" + path).decode(errors="replace")
    if "\nold mode " in patch or "\nnew file " in patch or "\ndeleted file " in patch:
        return False
    lines = [line[1:].lstrip() for line in patch.partition("\n@@ ")[2].split("\n")[1:]
             if line.startswith(("+", "-"))]
    return bool(lines) and all(line.startswith(token) and not re.search(
        r"@|eslint|prettier|ignore|noqa|pragma|requires|sourceMappingURL|coverage|build:|rustfmt",
        line, re.I) for line in lines)


def changes(event, payload):
    if event == "push":
        base = payload.get("before")
    elif event == "pull_request":
        base = payload["pull_request"]["base"]["sha"]
    elif event == "merge_group":
        base = payload["merge_group"]["base_sha"]
    else:
        return None  # Manual verification and releases.
    if not base or not re.fullmatch("[0-9a-f]{40}", base) or base == "0" * 40:
        return None
    try:
        git("fetch", "--no-tags", "--depth=1", "--filter=blob:none", "origin", base)
        # Include both sides of renames and all commits in a multi-commit push.
        names = git("diff", "--no-renames", "--name-only", "-z", base, "HEAD")
        paths = [os.fsdecode(p) for p in names.split(b"\0") if p]
        return [p for p in paths if len(paths) > 12 or not comment_only(base, p)]
    except subprocess.CalledProcessError:
        print("Could not compare revisions. Using full checks.")
        return None


def docs(path):
    return path.lower().endswith((".md", ".rst", ".adoc")) or path.startswith("docs/")


def select(paths):
    checks, addons = set(), {}
    if paths is None:
        return {"full"}, []
    for path in paths:
        if docs(path):
            continue
        if path.startswith(".github/"):
            checks.add("ci")
        elif path == "pnpm-lock.yaml":
            checks.add("audit")
        elif path in ("catalog.json", "changelogs.json") or path.startswith("themes/"):
            checks.add("catalog")
        elif match := re.fullmatch(r"packages/([a-z0-9-]+)/.+", path):
            addons.setdefault(match[1], set()).add("package")
        elif match := re.fullmatch(r"plugins/([a-z0-9-]+/[a-z0-9-]+)/(.+)", path):
            folder, file = match.groups()
            name = folder.split("/")[1]
            if name == "youtube-audio":
                checks.add("youtube")
                continue
            parts = addons.setdefault(name, set())
            if file.startswith(("ui/", "tests/ui/", "dist/ui/")) or file in ("build-ui.mjs", "package.json", "tsconfig.json"):
                parts.add("ui")
            elif file.startswith("native/"):
                parts.add("native")
            elif file.endswith((".cs", ".csproj")):
                parts.add("managed")
            elif file.endswith(".py"):
                parts.add("python")
            else:
                parts.add("all")
        elif path == "tools/package_youtube_audio.py":
            checks.add("youtube")
        else:
            checks.add("full")
    if "full" in checks:
        return checks, []
    matrix = []
    for name, parts in sorted(addons.items()):
        folders = list(Path("plugins").glob("*/" + name))
        if len(folders) != 1 or not re.fullmatch(r"plugins/[a-z0-9-]+/[a-z0-9-]+", folders[0].as_posix()):
            return checks | {"full"}, []  # Deleted or moved plug-in.
        folder = folders[0]
        matrix.append({"id": name, "folder": folder.as_posix(), "parts": sorted(parts)})
    if matrix:
        checks.add("addon")
    return checks, matrix


if __name__ == "__main__":
    payload = json.loads(Path(os.environ["GITHUB_EVENT_PATH"]).read_text(encoding="utf-8"))
    checks, addons = select(changes(os.environ["GITHUB_EVENT_NAME"], payload))
    print("Selected checks", sorted(checks), addons)
    with open(os.environ["GITHUB_OUTPUT"], "a", encoding="utf-8") as output:
        print("checks=" + json.dumps(sorted(checks)), file=output)
        print("addons=" + json.dumps(addons), file=output)
