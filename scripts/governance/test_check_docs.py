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
        for name in ("DEVELOPMENT", "KNOWN-ISSUES", "COMMAND-AUDIT", "RELEASE-RUNBOOK", "RELEASE-1.0.0"):
            self.write(f"docs/{name}.md", "# Intro")
        self.write(RELEASES, "# Past")
        self.write(INDEX, "[past](../releases/README.md) [plan](plan.md)")
        self.write("docs/archive/plan.md", "当前版本 0.0.1\n## D-056: obsolete")
        self.write("src/UNCAD.Version.props", "<Project><Version>1.0.0</Version>"
                   "<AssemblyVersion>1.0.0.1</AssemblyVersion><FileVersion>$(AssemblyVersion)</FileVersion></Project>")
        self.write("src/UNCAD/Infra/ProductMetadata.cs", 'public const string VersionLabel = "1.0.0";')
        self.write("bundle/UNCAD.bundle/PackageContents.xml", '<ApplicationPackage AppVersion="1.0.0.1"/>')
        self.write("scripts/context.ps1", 'Add-RelativeFile "AGENTS.md"')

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

    def test_orphan_and_deleted_inputs(self):
        self.write("docs/archive/extra.md", "# Plan")
        self.write("scripts/context.ps1", 'Add-RelativeFile "missing.cs"')
        (self.root / RELEASES).unlink()
        messages = "\n".join(check(self.root)[0])
        for kind in ("required", "unindexed", "context-input", "link"):
            self.assertIn(f"[{kind}]", messages)


if __name__ == "__main__":
    unittest.main()
