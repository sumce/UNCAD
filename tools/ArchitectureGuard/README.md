# Semantic architecture guard (Issue #19)

This is an opt-in development/CI tool, not a plugin runtime dependency.
The separate `architecture-semantic` hosted workflow (job `semantic-guard`)
runs its synthetic tests and builds the real UNCAD project with the official
AutoCAD NuGet references. It injects a Roslyn analyzer at CoreCompile and
collects SARIF diagnostics. Vendor and BatchPlot projects are built as required
references, not scanned; their boundaries need a separate audit.

- UA000: analyzer execution marker; missing report/marker or analyzer failures fail closed. UA000 requires at least one eligible production source tree.
- UA001: forbidden source/module/symbol dependency at a source location.
- UA002: graph edge, one per source file and target module (including legal edges).
- The gate compares occurrence counts by repository-relative path and diagnostic
  message (including the enclosing source symbol) with the PR base SHA, using the **same analyzer** on both checkouts.
  It prints baseline/current findings, dependency edges and mutually reachable
  module groups. Line-only changes are not new debt; renames can be reported
  as new debt and should be reviewed, not silently exempted.
- Main push/manual runs report current debt without comparing a PR baseline.
  A failed baseline build is a gate failure, not an empty baseline.
- Rules migrate the existing LayerGuardTests policy (NPOI in Core, Core/Cad
  isolation, UI-to-Features, Infra isolation and cross-feature references);
  known RibbonBuilder exception stays. Additional Core internal dependency
  and desktop UI namespace checks follow docs/ARCHITECTURE.md.
  Cad-to-Infra edges are reported but logging-only enforcement is deferred until
  the actual symbol inventory is reviewed. The analysis uses symbols and source
  locations, not string matching of using lines.

## Verified state (2026-12-15, baseline `01f68dd`)

`dotnet test tools/ArchitectureGuard.Tests/ArchitectureGuard.Tests.csproj -c Release`
passes **19** tests. The real UNCAD build + gate on clean main reported:

- **72 UA001 occurrences**, **110 UA002 edges**, **no module cycles**.
- `UI -> Core`, `UI -> Infra`, `Cad -> Core`, `Features.* -> Core/Cad/Infra/UI`
  and `Features.Shared` are legal and are not reported as UA001; they appear
  only as edges.
- Current debt, by rule:

| Rule | Occurrences | Location | Status |
|---|---:|---|---|
| `cross-feature` | 70 | `Features.Fill -> Features.Submit` 58 (`FillFeature.cs` 32, `BatchFillUpdateCoordinator.cs` 26); `Features.Conduit -> Features.Fill` 12 (`ConduitFeature.cs`) | Known debt; exactly the three file/module pairs in `LayerGuardTests.CrossFeatureWhitelist` (existing structure debt; not introduced here). |
| `ui-no-autocad` | 2 | `UI/Wpf/ModalWindowHost.cs` `Show(Window)` (both occurrences point at `Autodesk.AutoCAD.ApplicationServices.Application` / `...Core.Application`) | **Real debt newly surfaced by the semantic guard.** The old `using Autodesk` checks missed it because the call is fully qualified and the file has no `using Autodesk`. |

No false positives were found in the current report: the 70 cross-feature
occurrences are the known three pairs (`ConduitFeature`, `FillFeature`,
`BatchFillUpdateCoordinator`) and the 2 `ModalWindowHost` occurrences are real
UI-to-AutoCAD dependencies, not metadata/reference artefacts.

Gate-failure check (2026-12-15, local): with the current report as base and one
synthetic `UA001` occurrence injected for `UI/Wpf/SomeNewWindow.cs`, the gate
reported `Baseline: 72; added occurrence(s): 1`, printed `NEW
src/UNCAD/UI/Wpf/SomeNewWindow.cs:1: ... [ui-no-autocad]` and exited **1**.
`BaselineIgnoresLineMovesButRejectsExtraOccurrencesAndNewTargets` covers the
count/line-move/new-path semantics.

Merge gate (verified 2026-12-15 on PR #52): the `main-protection` repository
ruleset (created 2026-12-15 by #35; `gh api repos/sumce/UNCAD/rulesets/29536371`)
is active for `refs/heads/main` and requires the status checks **`build`** and
**`semantic-guard`**, plus PR/linear-history/squash-only rules. The classic
`branches/main/protection` endpoint returns 404 because protection is a ruleset.
On PR #52 both required checks passed; the semantic gate printed
`Semantic architecture: 72 occurrence(s).` and `Baseline: 72; added
occurrence(s): 0.`

`Cad -> Infra` is edge-only (no rule). Symbol inventory reviewed here:
`Log`/`OperationLog` plus `Settings`/`ConfigKeys` in
`Cad/QuickLine/QuickLineCadService.cs` and `Cad/StyleManager.cs` (and `Log` in
several other Cad files). Because the setting reads are not logging, a
logging-only rule cannot be enabled as-is; this stays recorded debt until those
reads move to Features/Core or the maintainer accepts an exception.

`scripts/check-architecture.ps1` still reports the three legacy using-based
cross-feature lines plus two D-063 size advisories (`XmergeService.cs` 1037
lines, `QuickLine3dPreviewFeature.cs` 874 lines); it is advisory and
non-blocking in `build-hosted`.

## Ownership: semantic guard vs LayerGuardTests vs check-architecture

| Policy | Semantic guard (`semantic-guard`) | `LayerGuardTests` (in hosted `build` SourceContract tier) | `scripts/check-architecture.ps1` |
|---|---|---|---|
| NPOI outside Core | `excel-in-core`, symbol-based | `Npoi_StaysConfinedToCore` (using) | text report |
| Core isolation (AutoCAD/desktop UI/upper layers) | `core-isolation` | `Core_StaysFreeOfAutoCadAndWinFormsAndWpf` (using) | text report |
| Cad isolation (Features/UI/desktop UI/Core.Excel) | `cad-isolation`, `cad-no-excel` | `Cad_DoesNotReferenceFeaturesOrUi`, `Cad_StaysFreeOfExcelAndDesktopUi` (using) | text report |
| Infra isolation | `infra-isolation` | `Infra_DoesNotReferenceCadFeaturesOrUi` (using) | text report |
| UI -> Features | `ui-no-feature` | `UiDoesNotReferenceFeatures_ExceptKnownResultWindows` (using) | text report |
| UI -> AutoCAD (RibbonBuilder only) | `ui-no-autocad` | `Ui_StaysFreeOfAutoCadExceptRibbonBuilder` (using only) | text report |
| Cross-feature | `cross-feature` (FQN/alias/static/nested supported) | `FeatureToFeatureReferences_DoNotGrow` + 3-entry whitelist (plain `using` only) | text report |
| Cad -> Infra | UA002 edge only (deferred) | none | none |
| Frame block names | none | `FrameBlockNames_AreFrozenForLegacyDrawings` | none |
| Source size (D-063) | none | none | non-blocking advisory |

The semantic guard is the authoritative symbol-level dependency gate and is a
required check. The legacy checks currently duplicate its policy for plain
`using` lines and add no semantic coverage. They are kept in this PR as
transition debt because the required-check ruleset was only enabled during this
audit and has not yet had a full green cycle on `main`; deleting both gates in
the same change that first relies on the new one would leave no fallback if the
ruleset were adjusted. `LayerGuardTests.FrameBlockNames_AreFrozenForLegacyDrawings`
is not a dependency rule and stays permanently.

Retirement condition for the duplicate legacy dependency checks: `semantic-guard`
is now required by the `main-protection` ruleset; after one green cycle on
`main` (and confirmation that the ruleset stays in place), remove
`CrossFeatureWhitelist`/`UiFeatureWhitelist`, the using-prefix dependency tests
and the corresponding advisory dependency lines from
`scripts/check-architecture.ps1` (keep D-063 size advisories), then update this
file and `docs/ARCHITECTURE.md`. The `CircuitKey`/compatibility tests and
`FrameBlockNames` stay.

## Rules and regression tests

`SemanticGuardTests` covers: ordinary `using`, fully qualified `global::` and
nested namespaces, `using` alias, `using static`, `new`/inferred types, base
types, extension methods, local functions (attributed to the enclosing member),
`[CommandMethod]`-free pure symbol analysis, cross-feature cycles (both edges),
legal `Core`/`Features.Shared`/`UI -> Core`/`Cad -> Core`, comments not counted,
the RibbonBuilder AutoCAD exception, UI-to-AutoCAD detection outside
RibbonBuilder, NPOI confinement, nested namespaces within one feature, baseline
count/line-move/replacement semantics and SARIF marker/failure handling.

## Scope limits

Static C# symbols, not XAML bindings, reflection, dynamic dispatch,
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
