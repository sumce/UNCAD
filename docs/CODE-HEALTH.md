# Code health report

Related: #13. This is a non-blocking advisory, not an automatic cleanup tool.
The 2026-12-15 audit record with evidence, removals and non-actions is
[CODE-HEALTH-AUDIT-2026-12-15.md](archive/CODE-HEALTH-AUDIT-2026-12-15.md).

Run from a Windows checkout with PowerShell 7, .NET SDK 10+ and access to NuGet:

```powershell
pwsh -NoProfile -File scripts/check-code-health.ps1
```

The separate `code-health` workflow uses the same script on a hosted Windows runner.
Read `tmp/code-health/report.txt` and `build.log` (CI artifact: `code-health`).
The opt-in `CodeHealthAudit` MSBuild property enables selected compiler and IDE
diagnostics in the production UNCAD project. Ordinary builds do not enable it.
Compiler warnings from referenced projects may also appear in the log.
Findings do not fail the job; build or tool failures make the audit incomplete
and fail this separate job. Do not require this advisory check for merges.

The report contains:

- exact duplicate Git blobs under the resource roots, including intentional
  bundle/vendor copies. It does not imply that a copy can be removed. In a dirty
  local checkout the resource scan represents HEAD and the build represents the
  working tree;
- unique selected diagnostics (`IDE0005`, `IDE0051`, `IDE0052`, `IDE0059`,
  `IDE0060`, `CS0162`, `CS0169`, `CS0414`), deduplicated across the repeated
  WPF/compiler passes, with per-rule counts and repository-relative paths;
- for every `IDE0051`/`IDE0052`/`CS0169`/`CS0414` candidate, the declared
  identifier and a text cross-check of the same name outside the declaration
  file (tests, XAML, JS, scripts, docs, vendor, other production C#), as a
  review aid — it is not proof of deletion safety;
- context counts for dynamic entry surfaces (`[CommandMethod]`, XAML
  event/binding attributes, reflection/activation, serialization). These counts
  are never deletion instructions.

## Historical measurement (2026-12-15, baseline `01f68dd`)

- Initial advisory run: 116 unique selected diagnostics — 70 IDE0005, 7 IDE0051,
  4 IDE0052, 11 IDE0059, 24 IDE0060. After removing proven-dead private members
  and Roslyn-confirmed unused `using` directives (fixed point, two passes for
  hidden unused usings), the final report is 35 unique diagnostics (11 IDE0059 +
  24 IDE0060) with **0 IDE0005 / 0 IDE0051 / 0 IDE0052**, build exit 0.
- 18 dead private declarations and 73 unused `using` directives were removed;
  full xUnit: 2126 passed, 0 failed, 0 skipped. Details, cross-checks and the
  24 kept parameters / 11 kept assignments are listed in the audit record.
- The 12 exact resource duplicate groups are all intentional LA-BatchPlot
  vendor-vs-bundle copies (plotter templates, README, MIT licence); none was
  removed.
- The throw-only `release-temp.ps1` / `release-jswy.ps1` stubs are kept on
  purpose; the reasons and references are in the audit record.

## Review rules

- Record path, line, member, references, why obsolete, deletion risk and validation.
- Check XAML events/bindings, CAD attributes and command strings, reflection,
  serialized payloads, JS, configuration and tests before removing a member.
- Preserve migration paths for existing DWG/BOQ files until supported versions
  and fixtures demonstrate that removal is safe.
- Compare installer/build packaging and MIT notice requirements before resource
  deduplication.
- Submit small independent PRs. No automatic fixes or deletion.
- Hosted compile uses AutoCAD NuGet reference assemblies; it is not a substitute
  for full xUnit and AutoCAD runtime tests on a properly provisioned machine.
- The dynamic surface counts and exact-name cross-check are review aids. A
  compiler finding is a candidate; a clean run is not proof that public APIs,
  configurations, commands, packages or JS fields are unused.

## Limitations

This report covers a full Roslyn/compiler analysis of `src/UNCAD` plus exact
resource blob identity and scripted dynamic-reference cross-checks. It is not
an interprocedural call-graph or public-API usage proof, and it does not score
tests, `UNCAD.BatchPlot`, `vendor/la-batchplot`, JS/three.js assets or runtime
XAML/reflection behavior. Those need separate analysis and, for migration or
removal, runtime evidence.
