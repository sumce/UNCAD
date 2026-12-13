# Semantic architecture guard (Issue #19, stage 1)

This is an opt-in development/CI tool, not a plugin runtime dependency.
The separate `architecture-semantic` hosted workflow runs its synthetic tests
and builds the real UNCAD project with the official AutoCAD NuGet references.
It injects a Roslyn analyzer at CoreCompile and collects SARIF diagnostics.
Vendor and BatchPlot projects are built as required references, not scanned;
their boundaries need a separate audit.

- UA000: analyzer execution marker; missing report/marker or analyzer failures fail closed. UA000 requires at least one eligible production source tree.
- UA001: forbidden source/module/symbol dependency at a source location.
- UA002: graph edge, one per source file and target module (including legal edges).
- The gate compares occurrence counts by repository-relative path and diagnostic
  message (including the enclosing source symbol) with the PR base SHA, using the **same analyzer** on both checkouts.
  It prints baseline/current findings, dependency edges and mutually reachable
  module groups. Line-only changes are not new debt; renames can be reported
  as new debt and should be reviewed, not silently exempted.
- Main push/manual runs report current debt without comparing a PR baseline.
  Enable the semantic-guard check in the branch ruleset after hosted validation.
  A failed baseline build is a gate failure, not an empty baseline.

Rules migrate the existing LayerGuardTests policy (NPOI in Core, Core/Cad
isolation, UI-to-Features, Infra isolation and cross-feature references);
known RibbonBuilder exception stays. Additional Core internal dependency
and desktop UI namespace checks follow docs/ARCHITECTURE.md.
Cad-to-Infra edges are reported but logging-only enforcement is deferred until
the actual symbol inventory is reviewed. The analysis uses symbols and source
locations, not string matching of using lines.

Scope limits: static C# symbols, not XAML bindings, reflection, dynamic dispatch,
implicit compiler-generated operations, or native runtime behavior. Generated
and bin/obj sources are excluded. The comparison does not detect replacement
of one occurrence by another with the exact same file/source-symbol/rule/target-symbol key and
unchanged count. No new manual blanket exemptions or source-size gate.

Run locally (Windows, .NET 10 SDK):

```powershell
dotnet test tools/ArchitectureGuard.Tests/ArchitectureGuard.Tests.csproj -c Release
$tool = (Resolve-Path tools/ArchitectureGuard).Path
$report = Join-Path $PWD 'architecture.sarif'
dotnet build src/UNCAD/UNCAD.csproj -c Release --no-incremental -p:UseAutoCadNuGet=true "-p:CustomAfterMicrosoftCommonTargets=$tool/Inject.targets" "-p:ArchitectureGuardAnalyzer=$tool/bin/Release/netstandard2.0/ArchitectureGuard.dll" "-p:ArchitectureGuardLog=$report"
dotnet run --project tools/ArchitectureGuard.Gate -c Release --no-build -- $report
```

Migration: retain the existing textual PowerShell report and LayerGuardTests
during the first comparison (including D-063 size advisories and the frozen
frame-name contract). Inspect both SARIF artifacts and compare findings against
the old whitelist; record the verified baseline and debt owners, resolve
false positives, and only then remove redundant text dependency checks.
Full Windows/AutoCAD regression remains unchanged.
