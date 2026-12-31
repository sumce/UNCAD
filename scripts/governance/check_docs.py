"""Offline, repository-specific Markdown checks. Use --strict to fail on reviews too."""
import argparse
from collections import Counter, defaultdict
from fnmatch import fnmatchcase
from pathlib import Path
import os
import posixpath
import tempfile
import re
import subprocess
import sys
from urllib.parse import unquote, urlsplit
import xml.etree.ElementTree as ET

CONTEXT = "docs/PROJECT_CONTEXT.md"
DECISIONS = "docs/DECISIONS.md"
INDEX = "docs/archive/README.md"
RELEASES = "docs/releases/README.md"
RESERVED = {"D-031", "D-049"}
NOTE = re.compile(r"docs/(?:releases/)?RELEASE-\d+(?:\.\d+)+\.md$")
# Also recognize legacy snapshots before their move to docs/archive/.
SNAPSHOT = re.compile(r"docs/(?:PRODUCT-UX-(?:FIXES|REVIEW)-[\d-]+|SERVER-CLIENT-AUDIT|"
                      r"CODE-HEALTH-AUDIT-[\d-]+|XFRAME-SELFTEST|XWORK-TRIAL)\.md$")
CLAIM = re.compile(r"(?:当前(?:发布)?版本|源码版本|最新版本|现行发布线|current (?:version|build|release)|"
                   r"latest (?:site )?release)\s*(?:is|为|是|[：:])?\s*[(（*` ]*v?(\d+(?:\.\d+){1,3})(-dev)?", re.I)


def archive_index(path, current_note):
    if path in (INDEX, RELEASES, current_note):
        return None
    if path.startswith("docs/releases/"):
        return RELEASES
    if path.startswith(("docs/archive/", ".zcode/plans/")) or SNAPSHOT.fullmatch(path) or NOTE.fullmatch(path):
        return INDEX
    return None


def prose(content):
    """Preserve line numbers. Fenced examples do not define links or rules."""
    fence = ""
    content = re.sub(r"<!--.*?(?:-->|\Z)", lambda m: "\n" * m[0].count("\n"), content, flags=re.S)
    for number, line in enumerate(content.splitlines(), 1):
        marker = re.match(r"^ {0,3}(`{3,}|~{3,})", line)
        if marker:
            if not fence:
                fence = marker[1]
            elif marker[1].startswith(fence):
                fence = ""
        elif not fence:
            yield number, line


def anchors(lines):
    result = set()
    for _, line in lines:
        result.update(re.findall(r'<a\s+(?:id|name)=["\']([^"\']+)', line, re.I))
        heading = re.match(r"^#{1,6}\s+(.+)", line)
        if heading:
            name = re.sub(r"[^\w -]", "", heading[1].strip().lower()).replace(" ", "-")
            slug, n = name, 0
            while slug in result:
                n += 1
                slug = f"{name}-{n}"
            result.add(slug)
    return result


def destinations(line):
    # The repo uses single-line Markdown, HTML <a>/<img>/<source> and definitions.
    for match in re.finditer(r'\]\(\s*(<[^>]+>|(?:[^\s()]|\([^)]*\))+)(?=\s|\))|'
                             r'^\s{0,3}\[[^]]+\]:\s*(<[^>]+>|\S+)', line):
        yield (match[1] or match[2]).strip("<>")
    for attr, value in re.findall(r'\b(href|src|srcset)\s*=\s*["\']([^"\']+)["\']', line, re.I):
        if attr.lower() == "srcset":
            for part in value.split(","):
                if part.strip():
                    yield part.split()[0]
        else:
            yield value


def versions(root, report):
    props = ET.parse(root / "src/UNCAD.Version.props").getroot()
    assembly = props.findtext(".//AssemblyVersion", "")
    feature = props.findtext(".//Version", "")
    file_version = props.findtext(".//FileVersion", "")
    app = ET.parse(root / "bundle/UNCAD.bundle/PackageContents.xml").getroot().get("AppVersion")
    metadata = (root / "src/UNCAD/Infra/ProductMetadata.cs").read_text(encoding="utf-8-sig")
    labels = re.findall(r'\bconst string VersionLabel\s*=\s*"([^"]+)"', metadata)
    if (not re.fullmatch(r"\d+\.\d+\.\d+\.\d+", assembly) or assembly.rpartition(".")[0] != feature
            or file_version not in (assembly, "$(AssemblyVersion)") or app != assembly
            or len(labels) != 1 or labels[0] not in (feature, feature + "-dev")):
        report("versions", "src/UNCAD.Version.props", 1, f"{feature} {labels} {assembly} {file_version} {app}")
    return labels[0] if labels else feature, assembly


def context_inputs(source, files, directories, counts, report):
    # context.ps1 silently skips absent inputs. Check its current literal syntax.
    path = "scripts/context.ps1"
    common = set()
    tests = [f.split("/")[-1] for f in files if posixpath.dirname(f) == "tests/UNCAD.Tests"]
    for n, line in enumerate(source.splitlines(), 1):
        literal = re.match(r"""\s*(?:(Add-RelativeFile|Add-SourceDirectory)\s+["']([^"']+)["']|["']([^"']+\.md)["'])""", line)
        if literal:
            target = (literal[2] or literal[3]).replace("\\", "/")
            if literal[3]:
                common.add(target)
            counts["context"] += 1
            destinations = directories if literal[1] == "Add-SourceDirectory" else files
            if target not in destinations:
                report("context-input", path, n, target)
        for pattern in re.findall(r"""["']([^"'\\/]+Tests\.cs)["']""", line):
            counts["test_patterns"] += 1
            if not any(fnmatchcase(name, pattern) for name in tests):
                report("test-pattern", path, n, pattern)
    for target in sorted({"AGENTS.md", CONTEXT, DECISIONS, "docs/DEVELOPMENT.md",
                          "docs/KNOWN-ISSUES.md", "docs/ENGINEERING-RULES.md"} - common):
        report("context-common", path, 1, target)


def publication(content, report):
    # Published version can legitimately trail the source version.
    tags = re.findall(r"/sumce/UNCAD/releases/tag/v([\d.]+)", content)
    assets = re.findall(r"/sumce/UNCAD/releases/download/v([^/]+)/([^\s)]+)", content)
    if len(tags) != 1 or len(assets) != 1:
        report("publication", CONTEXT, 1, "expected a single release record and ZIP link")
        return
    tag, name = assets[0]
    packages = re.findall(r"发布包版本 `(\d+(?:\.\d+){3})`", content)
    versions = re.fullmatch(r"UNCAD(?:-Pro)?-v(\d+(?:\.\d+){3})\.zip", name)
    if (tag != tags[0] or not versions or packages != [versions[1]]
            or tag not in (versions[1], versions[1].rsplit(".", 1)[0])):
        report("release-asset", CONTEXT, 1, f"tag v{tags[0]} / download v{tag} / {name}")
    if "| SHA-256 |" in content:
        rows = [row for row in content.splitlines() if row.startswith(("| [GitHub", "| 本地"))]
        if len(rows) != 2 or any(not re.search(r"`[A-Fa-f0-9]{64}`\s*\|\s*$", row) for row in rows):
            report("package-hash", CONTEXT, 1, "check both displayed ZIP digests")
    if f"[v{tag}](https://github.com/sumce/UNCAD/releases/tag/v{tag})" not in content:
        report("release-tag", CONTEXT, 1, f"check displayed v{tag}")


def source_links(root, files, path, n, line, counts, report):
    # A report is a build output. Validate the cited assignment, not a placeholder file.
    for label, href in re.findall(r"\[([^]\[]+\.md)\]\(([^()\s]+)\)", line):
        url = urlsplit(href)
        if url.path.endswith(".ps1") and not url.netloc and not url.scheme:
            target = posixpath.normpath(posixpath.join(posixpath.dirname(path), url.path))
            position = re.fullmatch(r"L([1-9]\d*)", url.fragment)
            lines = (root / target).read_text(encoding="utf-8-sig").splitlines() if target in files else []
            number = int(position[1]) if position else 0
            statement = lines[number-1].strip() if 0 < number <= len(lines) else ""
            if statement.startswith("#") or not re.search(
                    r"""\bJoin-Path\s+\$\w+\s+['"]""" + re.escape(label) + r"""['"]""", statement):
                report("generator", path, n, f"{label} -> {href}")
            else:
                counts["generated"] += 1
        audit = path.endswith("/SERVER-CLIENT-AUDIT.md")
        if url.path.startswith("/sumce/UNCAD-Server/") or audit:
            rev = "d46e79bad8fdf7722fca87f0c19aa4c1c13ad903" if audit else "[a-f0-9]{40}"
            # File existence is verified separately by the reviewer, never with a network call here.
            if (url.scheme != "https" or url.netloc != "github.com" or
                    not re.fullmatch(r"/sumce/UNCAD-Server/blob/" + rev + "/docs/" +
                                     re.escape(posixpath.basename(label)), url.path)):
                report("server-source", path, n, href)
            else:
                counts["server_refs"] += 1


REVIEW = "docs/archive/PRODUCT-UX-REVIEW-2026-12-20.md"
SOURCE = "7ebf66507d63e2a61e58c38727f562501ba70f0f"
BASE = "2729206764936d40bbe8c2ea498cfc42ad17b4d0"
PROOF = "docs/archive/ux-review-7ebf665.patch"
MERGED = "9959dc849e73c282e04353e61664d1c1ff9b23a7"


def review_snapshot(root, git):
    """Verify the original commit and tree without writing to the user's Git database."""
    raw = (root / PROOF).read_bytes().replace(b"\r\n", b"\n")
    header, body = raw.split(b"\n\n", 1)
    commit, body = body.split(b"\nOther changed entries (metadata only)\n", 1)
    index, delta = body.split(b"\n\nReview-only delta (apply to the base in a temporary index)\n", 1)
    if (header != f"UNCAD review source {SOURCE}\nBase {BASE}".encode()
            or git("hash-object", "-t", "commit", "--stdin", input=commit).strip() != SOURCE.encode()):
        raise ValueError("wrong source commit")
    tree = commit.splitlines()[0].removeprefix(b"tree ").decode()
    # No checkout, commit, ref, local hooks or shared writable index. The base is on main.
    objects = git("rev-parse", "--git-path", "objects").decode().strip()
    with tempfile.TemporaryDirectory() as scratch:
        env = {k: v for k, v in os.environ.items() if not k.startswith("GIT_")}
        env.update(GIT_ALTERNATE_OBJECT_DIRECTORIES=str((root / objects).resolve()),
                   GIT_NO_LAZY_FETCH="1", GIT_CONFIG_GLOBAL=os.devnull, GIT_CONFIG_NOSYSTEM="1")

        def temp_git(*args, input=None):
            return subprocess.check_output(["git", *args], cwd=scratch, env=env, input=input)

        temp_git("init", "-q", "--bare", "--template=")
        temp_git("read-tree", BASE)
        temp_git("apply", "--cached", "--unidiff-zero", "-", input=delta)
        changed = temp_git("diff", "--cached", "--name-only", BASE).decode().splitlines()
        if len(changed) != 16 or set(changed).intersection(
                row.rpartition(b"\t")[2].decode() for row in index.splitlines()):
            raise ValueError("incomplete or overridden review delta")
        # Outside the delta, only path/mode/ID metadata is needed to authenticate the tree.
        temp_git("update-index", "--info-only", "--index-info", input=index + b"\n")
        if temp_git("write-tree", "--missing-ok").decode().strip() != tree:
            raise ValueError("source tree does not match original commit")
        ids = {name.decode(): meta.split()[2] for row in temp_git("ls-tree", "-rz", tree).split(b"\0")
               if row for meta, name in [row.split(b"\t", 1)]}
        blobs = {p: temp_git("cat-file", "blob", f"{tree}:{p}") for p in changed}
        return ids, blobs


def check(root, history=False):
    issues, links, counts = [], defaultdict(set), Counter()

    def report(kind, path, line, detail, review=False):
        level = "review" if review else "error"
        issues.append(f"{level} {path}:{line} [{kind}] {detail}")
        counts[level] += 1

    def git(*args, input=None):
        return subprocess.check_output(["git", "--no-replace-objects", "-C", str(root), *args],
                                       input=input, env={**os.environ, "GIT_NO_LAZY_FETCH": "1"})

    files = {p for p in git("ls-files", "-co", "--exclude-standard", "-z").decode().split("\0")
             if p and (root / p).is_file() and (root / p).resolve().is_relative_to(root)}
    directories = {str(p) for f in files for p in Path(f).parents}
    directories = {d.replace("\\", "/") for d in directories}
    docs = {p: (root / p).read_text(encoding="utf-8-sig") for p in sorted(files) if p.lower().endswith(".md")}
    original_ids, restored, recorded, cited = {}, {}, [], []
    if history and REVIEW in docs:
        try:
            original_ids, restored = review_snapshot(root, git)
            original = git("cat-file", "blob", f"{MERGED}:docs/{posixpath.basename(REVIEW)}")
            recorded = [(posixpath.normpath("docs/" + path), line)
                        for path, line in re.findall(r"\]\(([^()]+)#(L\d+)\)", original.decode())]
        except (OSError, ValueError, subprocess.CalledProcessError) as exc:
            report("review-evidence", PROOF, 1, str(exc))
    headings = {p: anchors(prose(content)) for p, content in docs.items()}
    label, assembly = versions(root, report)
    note = f"docs/RELEASE-{label}.md"
    required = {"AGENTS.md", CONTEXT, DECISIONS, "docs/DEVELOPMENT.md", "docs/KNOWN-ISSUES.md",
                "docs/COMMAND-AUDIT.md", "docs/RELEASE-RUNBOOK.md", "docs/ENGINEERING-RULES.md",
                "bundle/UNCAD.bundle/Plotters/README.md", "vendor/la-batchplot/resources/acad/Plotters/README.md",
                "vendor/la-batchplot/README.md", "README.md", "CHANGELOG.md", INDEX, RELEASES}
    if not label.endswith("-dev"):
        required.add(note)
    elif note in docs:
        report("dev-note", note, 1, "D-039")
    for path in sorted(required):
        if not docs.get(path, "").strip():
            report("required", path, 1, "missing or empty")
    context_inputs((root / "scripts/context.ps1").read_text(encoding="utf-8-sig"),
                   files, directories, counts, report)
    visible_status = "\n".join(row for _, row in prose(docs.get(CONTEXT, "")))
    publication(visible_status, report)
    indexed_sections = set()
    numbers = Counter()
    decision_rows = dict(prose(docs.get(DECISIONS, "")))
    for n, line in decision_rows.items():
        if re.fullmatch(r" {0,3}(?:=+|-+)\s*", decision_rows.get(n + 1, "")):
            line = "## " + line
        match = re.match(r"^ {0,3}#{1,6}\s+[*_`]*(D-\d{3})(?![0-9A-Za-z])", line)
        if match:
            key = match[1]
            numbers[key] += 1
            if numbers[key] > 1 or key in RESERVED:
                report("decision-id", DECISIONS, n, key)
    counts["decisions"] = len(numbers)
    # The initial corpus ends at D-072. A later append must not invalidate reserved numbers.
    for i in range(1, 73):
        key = f"D-{i:03d}"
        if key not in numbers and key not in RESERVED:
            report("decision-missing", DECISIONS, 1, key)

    guide = "快速上手.html"
    if guide not in files:
        report("required", guide, 1, "offline guide")
    else:
        for n, row in enumerate((root / guide).read_text(encoding="utf-8-sig").splitlines(), 1):
            for item in destinations(row):
                if item.startswith("docs/"):
                    counts["guide"] += 1
                    if item not in files:
                        report("guide-image", guide, n, item)
    for path, content in docs.items():
        archived = archive_index(path, note)
        counts["archive" if archived else "active"] += 1
        if archived and not any(line.strip() for _, line in prose(content)):
            report("empty-archive", path, 1, "missing text")
        visible = dict(prose(content))
        refs = {m[1].casefold(): m[2].strip("<>") for row in visible.values()
                if (m := re.match(r"^ {0,3}\[([^]]+)\]:\s*(<[^>]+>|\S+)", row))}
        uses = {(key or name).casefold() for row in visible.values()
                for name, key in re.findall(r"\[([^]]+)\]\[([^]]*)\]", re.sub(r"`+[^`]*`+", "", row))}
        for n, line in visible.items():
            if not archived:
                for key in re.findall(r"(?<![A-Za-z])D-\d{3}(?![0-9A-Za-z])", line):
                    if key not in numbers and key not in RESERVED:
                        report("unknown-decision", path, n, key)
                for claim in CLAIM.finditer(re.sub(r"[*_`]", "", line)):
                    version = claim[1] + (claim[2] or "")
                    if path != CONTEXT or version not in (label, assembly):
                        report("current", path, n, claim[0])
            for literal in re.findall(r"`((?:[\w.-]+[/\\])*[\w.-]+\.md)`", line):
                literal = literal.replace("\\", "/")
                if "X.Y.Z" in literal:
                    continue  # release template; the concrete note is required above
                counts["literals"] += 1
                if literal not in files and posixpath.join(posixpath.dirname(path), literal) not in files:
                    report("literal", path, n, literal, review=bool(archived) or "/" not in literal)
            plain = re.sub(r"`+[^`]*`+", "", line)
            if plain.rstrip().endswith("]("):
                follow = visible.get(n + 1, "").strip()
                if follow.endswith(")") or visible.get(n + 2, "").strip() == ")":
                    plain += follow if follow.endswith(")") else follow + ")"
            source_links(root, files, path, n, plain, counts, report)
            # Check even unused definitions for broken targets. Only displayed links grant navigation.
            definition = re.match(r"^ {0,3}\[([^]]+)\]:", plain)
            targets = list(destinations(plain))
            for name, key in re.findall(r"\[([^]]+)\]\[([^]]*)\]", plain):
                if (key or name).casefold() not in refs:
                    report("undefined-ref", path, n, key or name)
            if path == RELEASES:
                for title, href in re.findall(r"\[(\d+(?:\.\d+){2,3})\]\(([^)]+)\)", plain):
                    volume = ".".join(title.split(".")[:2])
                    if href not in (f"RELEASE-{title}.md", f"history-{volume}.md#v" + title.replace(".", "-")):
                        report("release-label", path, n, f"{title} -> {href}")
            for raw in targets:
                url = urlsplit(raw)
                fragment = unquote(url.fragment)
                target = unquote(url.path).replace("\\", "/")
                blob = None
                if url.netloc or url.scheme:
                    if url.netloc != "github.com" or not target.startswith(("/sumce/UNCAD/blob/", "/sumce/UNCAD/tree/")):
                        counts["external"] += 1
                        continue
                    match = re.fullmatch(r"/sumce/UNCAD/(blob|tree)/(main|[a-f0-9]{40})/(.+)", target)
                    if not match or (archived and match[2] == "main"):
                        report("history-pin", path, n, raw)
                        continue
                    kind, rev, target = match.groups()
                    if rev != "main":
                        counts["pinned"] += 1
                        if not history:
                            continue
                        try:
                            if kind == "tree":
                                if git("cat-file", "-t", f"{rev}:{target}").strip() != b"tree":
                                    report("historical-tree", path, n, raw)
                                else:
                                    counts["verified"] += 1
                                continue
                            if path == REVIEW and fragment.startswith("L"):
                                cited.append((target, fragment))
                            if rev == SOURCE and path == REVIEW:
                                blob = restored[target]
                                counts["restored"] += 1
                            else:
                                blob = git("cat-file", "blob", f"{rev}:{target}")
                            if path == REVIEW and original_ids.get(target) != git("hash-object", "--stdin", input=blob).strip():
                                report("review-source", path, n, raw)
                                continue
                        except (KeyError, subprocess.CalledProcessError):
                            report("historical-" + kind, path, n, raw)
                            continue
                        counts["verified"] += 1
                else:
                    target = posixpath.normpath(posixpath.join(posixpath.dirname(path), target)) if target else path
                if blob is None:
                    if not definition or definition[1].casefold() in uses:
                        if path == RELEASES:
                            indexed_sections.add((target, fragment))
                        links[path].add(target)
                    counts["local"] += 1
                    if target not in files and target not in directories:
                        report("link", path, n, raw)
                        continue
                if not fragment:
                    continue
                counts["anchors"] += 1
                span = re.fullmatch(r"L(\d+)(?:-L?(\d+))?", fragment)
                if span and (target in files or blob is not None):
                    length = len((blob if blob is not None else (root / target).read_bytes()).splitlines())
                    if not 1 <= int(span[1]) <= int(span[2] or span[1]) <= length:
                        report("line", path, n, raw)
                    if blob is None and archived:
                        counts["floating"] += 1
                elif target.endswith(".md"):
                    ids = headings.get(target, set()) if blob is None else anchors(prose(blob.decode("utf-8-sig")))
                    if fragment not in ids:
                        report("anchor", path, n, raw)
    if recorded and cited != recorded:
        report("review-links", REVIEW, 1, "compare original review paths, order and line numbers")
    if REVIEW in docs and PROOF not in links[INDEX]:
        report("review-index", INDEX, 1, PROOF)
    if counts["floating"]:
        report("floating", INDEX, 1, f"{counts['floating']} unpinned historical line links", review=True)
    for path in docs:
        index = archive_index(path, note)
        if index and index in docs and path not in links[index]:
            report("unindexed", path, 1, index)
        if re.fullmatch(r"docs/releases/history-[\d.]+\.md", path):
            entries = [m[1] for _, line in prose(docs[path])
                       if (m := re.match(r"^# .+?\bv?(\d+(?:\.\d+){2,3})\b", line))]
            markers = [m[1] for _, row in prose(docs[path])
                       if (m := re.match(r'<a id="(v\d+(?:-\d+){2,3})"></a>', row))]
            if (not entries or len(entries) != len(set(entries))
                    or markers != ["v" + v.replace(".", "-") for v in entries]):
                report("release-entries", path, 1, "compare version headings with ordered anchors")
            for version in entries:
                fragment = "v" + version.replace(".", "-")
                if fragment not in headings[path] or (path, fragment) not in indexed_sections:
                    report("release-section", path, 1, version)
    if not label.endswith("-dev"):
        for path in ("README.md", CONTEXT):
            for target in sorted(links[path]):
                if (NOTE.fullmatch(target) and target != note) or target.startswith("docs/releases/history-"):
                    report("stale-guide", path, 1, target)
    if RELEASES not in links[INDEX]:
        report("archive-index", INDEX, 1, RELEASES)
    if "status" not in headings.get(CONTEXT, set()):
        report("status", CONTEXT, 1, "missing #status")
    fields = re.findall(r"^- 源码版本 `([^`]+)`（DLL `([^`]+)`）", visible_status, re.M)
    if fields != [(label, assembly)]:
        report("source-status", CONTEXT, 1, f"expected one source/DLL pair {label} / {assembly}")
    for path in ("README.md", "AGENTS.md", "CLAUDE.md", "CHANGELOG.md"):
        if CONTEXT not in links[path]:
            report("status-link", path, 1, CONTEXT)
    if not label.endswith("-dev"):
        for path in ("README.md", CONTEXT, "CHANGELOG.md"):
            if note not in links[path]:
                report("release-link", path, 1, note)
    return issues, counts


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--root", type=Path, default=Path(__file__).resolve().parents[2])
    parser.add_argument("--history", action="store_true", help="verify local Git history, archive trees and PR 67 evidence")
    parser.add_argument("--strict", action="store_true")
    args = parser.parse_args()
    try:
        issues, counts = check(args.root.resolve(), args.history)
    except (ValueError, OSError, ET.ParseError, subprocess.CalledProcessError) as error:
        print(f"cannot check docs: {error}", file=sys.stderr)
        return 2
    for issue in issues:
        print(issue)
    print(" ".join(f"{k}={counts[k]}" for k in
                   "active archive decisions context test_patterns guide local anchors literals external pinned verified "
                   "floating restored generated server_refs error review".split()))
    return int(bool(counts["error"] or (args.strict and counts["review"])))


if __name__ == "__main__":
    sys.exit(main())
