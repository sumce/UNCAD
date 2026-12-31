"""Exercise the checker in a disposable Git tree. No installed CAD or repository mutation."""
from pathlib import Path
import subprocess
import tempfile
import unittest

from check_docs import check, CONTEXT, DECISIONS, INDEX, RELEASES, RESERVED


class DocsTest(unittest.TestCase):
    def write(self, path, content):
        file = self.root / path
        file.parent.mkdir(parents=True, exist_ok=True)
        file.write_text(content, encoding="utf-8")

    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name).resolve()
        subprocess.run(["git", "init", "-q", str(self.root)], check=True)
        home = "[state](docs/PROJECT_CONTEXT.md#status) [guide](docs/RELEASE-1.0.0.md)"
        for name in ("AGENTS.md", "CLAUDE.md", "README.md", "CHANGELOG.md"):
            self.write(name, home)
        self.write(CONTEXT, "## Status\n- 源码版本 `1.0.0`（DLL `1.0.0.1`）\n[guide](RELEASE-1.0.0.md)")
        self.write(DECISIONS, "\n".join(f"## D-{i:03d}: title" for i in range(1, 73)
                                        if f"D-{i:03d}" not in RESERVED))
        for name in ("DEVELOPMENT", "KNOWN-ISSUES", "COMMAND-AUDIT", "RELEASE-RUNBOOK", "ENGINEERING-RULES", "RELEASE-1.0.0"):
            self.write(f"docs/{name}.md", "# Intro")
        self.write(RELEASES, "# Past")
        self.write(INDEX, "[past](../releases/README.md) [plan](plan.md)")
        self.write("docs/archive/plan.md", "当前版本 0.0.1\n## D-056: obsolete")
        self.write("src/UNCAD.Version.props", "<Project><Version>1.0.0</Version>"
                   "<AssemblyVersion>1.0.0.1</AssemblyVersion><FileVersion>$(AssemblyVersion)</FileVersion></Project>")
        self.write("src/UNCAD/Infra/ProductMetadata.cs", 'public const string VersionLabel = "1.0.0";')
        self.write("bundle/UNCAD.bundle/PackageContents.xml", '<ApplicationPackage AppVersion="1.0.0.1"/>')
        for file in ("bundle/UNCAD.bundle/Plotters/README.md", "vendor/la-batchplot/README.md",
                     "vendor/la-batchplot/resources/acad/Plotters/README.md", "快速上手.html"):
            self.write(file, "fixture")
        common = ["AGENTS.md", CONTEXT, DECISIONS, "docs/DEVELOPMENT.md", "docs/ENGINEERING-RULES.md",
                  "docs/KNOWN-ISSUES.md"]
        self.write("scripts/context.ps1", "\n".join(f'"{name}"' for name in common))
        with (self.root / CONTEXT).open("a", encoding="utf-8") as target:
            target.write("\n发布包版本 `0.9.0.0` [v0.9.0](https://github.com/sumce/UNCAD/releases/tag/v0.9.0)\n"
                         "[zip](https://github.com/sumce/UNCAD/releases/download/v0.9.0/UNCAD-v0.9.0.0.zip)")

    def test_history_is_not_an_active_rule(self):
        self.assertEqual(check(self.root)[0], [])

    def test_links_also_apply_to_archives(self):
        self.write("docs/archive/plan.md", '[x](../missing.md)\n![img](gone.png)\n'
                   '<source srcset="a.png 1x, b.png 2x">\n[x](../PROJECT_CONTEXT.md#typo)\n'
                   '[x][missing]\n[y]: ../none.md\n[ref][y]\n[x](../PROJECT_CONTEXT.md#L300)\n'
                   '```\n[example](example.md)\n```')
        messages, counts = check(self.root)
        self.assertEqual(counts["error"], 8, messages)
        for kind in ("anchor", "line", "undefined-ref", "link"):
            self.assertIn(f"[{kind}]", "\n".join(messages))

    def test_decisions_and_status(self):
        with (self.root / DECISIONS).open("a", encoding="utf-8") as target:
            target.write("\n## D-056: duplicate\n## D-049: reserved\nD-999")
        self.write("extra.md", "Current version: 2.0.0")
        self.write(CONTEXT, "## Status\n- 源码版本 `1.0.0`（DLL `1.0.0.2`）")
        self.write("bundle/UNCAD.bundle/PackageContents.xml", '<ApplicationPackage AppVersion="1.0.0.2"/>')
        messages = "\n".join(check(self.root)[0])
        self.assertEqual(messages.count("[decision-id]"), 2)
        for kind in ("current", "source-status", "versions", "release-link", "unknown-decision"):
            self.assertIn(f"[{kind}]", messages)

    def test_comments_formatting_and_publication(self):
        self.write(INDEX, "<!-- [plan](plan.md) -->\n[past](../releases/README.md)")
        self.write("docs/archive/plan.md", "<!-- empty -->")
        self.write("extra.md", "**当前版本**：`2.0.0`")
        with (self.root / DECISIONS).open("a", encoding="utf-8") as target:
            target.write("\n### **D-056**\n## D-057冲突")
        self.write(CONTEXT, (self.root / CONTEXT).read_text(encoding="utf-8").replace("v0.9.0.0.zip", "v0.8.0.0.zip"))
        self.write("scripts/context.ps1", 'Add-SourceDirectory "AGENTS.md"\nAdd-TestMatches @("*MissingTests.cs")')
        self.write("快速上手.html", '<img src="docs/missing.png">')
        messages = "\n".join(check(self.root)[0])
        for kind in ("current", "empty-archive", "unindexed", "release-asset", "context-common",
                     "context-input", "test-pattern", "guide-image"):
            self.assertIn(f"[{kind}]", messages)
        self.assertEqual(messages.count("[decision-id]"), 2)

    def test_report_outputs_and_audit_sources(self):
        self.write("scripts/write.ps1", "Join-Path $dir 'report.md'\n# Join-Path $dir 'fake.md'")
        url = "https://github.com/sumce/UNCAD-Server/blob/" + "a" * 40 + "/docs/API.md"
        self.write("docs/BENCHMARKS.md", "[report.md](../scripts/write.ps1#L1)\n[API.md](" + url + ")")
        self.assertEqual(check(self.root)[0], [])
        self.write("docs/BENCHMARKS.md", "[wrong.md](../scripts/write.ps1#L1)\n"
                   "[fake.md](../scripts/write.ps1#L2)\n[API.md](" + url.replace("a" * 40, "main") +
                   ")\n[other.md](" + url + ")\n`still-missing.md`")
        issues, counts = check(self.root)
        self.assertEqual((counts["error"], counts["review"]), (4, 1), issues)

    def test_each_archived_release_needs_its_own_link(self):
        self.write("docs/releases/history-0.9.md", '<a id="v0-9-0"></a>\n# UNCAD v0.9.0\n'
                   '<a id="v0-9-1"></a>\n# UNCAD v0.9.1')
        self.write(RELEASES, "[first](history-0.9.md#v0-9-0)")
        self.write("docs/releases/RELEASE-0.8.0.md", "# Old")
        with (self.root / RELEASES).open("a", encoding="utf-8") as target:
            target.write("\n[old](RELEASE-0.8.0.md)")
        with (self.root / CONTEXT).open("a", encoding="utf-8") as target:
            target.write("\n[old](releases/RELEASE-0.8.0.md)")
        issues, counts = check(self.root)
        self.assertEqual(counts["error"], 2, issues)
        for rule in ("release-section", "stale-guide"):
            self.assertIn(f"[{rule}]", "\n".join(issues))

    def test_hidden_status_and_inconsistent_package(self):
        original = (self.root / CONTEXT).read_text(encoding="utf-8")
        hidden = original.replace("- 源码版本", "<!--\n- 源码版本").replace("\n[guide]", "\n-->\n[guide]")
        self.write(CONTEXT, hidden.replace("UNCAD-v0.9.0.0.zip", "UNCAD-v0.9.0.7.zip") +
                   "\n| 来源 | 字节 | SHA-256 |\n| 本地 | 1 | `bad` |")
        issues = "\n".join(check(self.root)[0])
        for name in ("source-status", "release-asset", "package-hash"):
            self.assertIn(f"[{name}]", issues)

    def test_rendered_index_references(self):
        self.write(INDEX, "[past](../releases/README.md)\n\n[unused]: plan.md\n")
        self.assertIn("[unindexed]", "\n".join(check(self.root)[0]))
        self.write(INDEX, "[past](../releases/README.md)\n[reader][a]\n\n[a]: plan.md\n")
        self.assertEqual(check(self.root)[0], [])
        volume = "docs/releases/history-0.9.md"
        self.write(volume, '<a id="v0-9-0"></a>\n# UNCAD v0.9.0\n<a id="v0-9-1"></a>\n# UNCAD v0.9.1')
        self.write(RELEASES, "[0.9.0](history-0.9.md#v0-9-1) [0.9.1](history-0.9.md#v0-9-0)")
        self.assertEqual("\n".join(check(self.root)[0]).count("[release-label]"), 2)
        self.write(volume, '<a id="v0-9-0"></a>\nmissing\n<a id="v0-9-1"></a>\n# UNCAD v0.9.1')
        self.assertIn("[release-entries]", "\n".join(check(self.root)[0]))

    def test_history_typo_and_tree_type(self):
        self.write("docs/archive/SERVER-CLIENT-AUDIT.md",
                   "[API.md](https://github.com/sumce/UNCAD-ServerTypo/blob/" + "a"*40 + "/docs/API.md)\n"
                   "[API.md](https://github.com/sumce/UNCAD-Server/blob/" + "0"*40 + "/docs/API.md)")
        git = ["git", "-C", str(self.root)]
        subprocess.check_call(git + ["add", "docs"])
        tree = subprocess.check_output(git + ["write-tree"], text=True).strip()
        url = "https://github.com/sumce/UNCAD/"
        self.write("docs/archive/plan.md", f"[broken]({url}blob/deadbeef/a.md)\n"
                   f"[file is not a tree]({url}tree/{tree}/{DECISIONS})")
        issues = "\n".join(check(self.root, history=True)[0])
        self.assertEqual(issues.count("[server-source]"), 2)
        self.assertIn("[history-pin]", issues)
        self.assertIn("[historical-tree]", issues)

    def test_variants(self):
        self.write("docs/archive/plan.md", '<a href = "missing.md">bad</a>\n[x](\n  bad.md\n)')
        with (self.root / DECISIONS).open("a", encoding="utf-8") as stream:
            stream.write("\nD-056 again\n---\n")
        with (self.root / "scripts/context.ps1").open("a", encoding="utf-8") as stream:
            stream.write("\nAdd-RelativeFile 'bad.cs'")
        issues = "\n".join(check(self.root)[0])
        self.assertEqual(issues.count("[link]"), 2)
        self.assertIn("[decision-id]", issues)
        self.assertIn("[context-input]", issues)

    def test_orphan_and_deleted_inputs(self):
        self.write("docs/archive/extra.md", "# Plan")
        self.write("scripts/context.ps1", 'Add-RelativeFile "missing.cs"')
        (self.root / RELEASES).unlink()
        messages = "\n".join(check(self.root)[0])
        for kind in ("required", "unindexed", "context-input", "link"):
            self.assertIn(f"[{kind}]", messages)


if __name__ == "__main__":
    unittest.main()
