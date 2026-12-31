# Code-health audit record — 2026-12-15 (#13 P1–P5)

- Audit baseline: `01f68dd` (`main` when the audit started). The later
  docs-only `main` commit `04da4d8` does not touch source or tooling.
- Environment: Windows 10.0.26300 x64, .NET SDK 11.0.100, PowerShell 7.7.1,
  AutoCAD 2022 installed; full xUnit suite executed locally.
- Scope: production `src/UNCAD` code, tracked resources, root release scripts,
  and the evidence tooling that produces the advisory report. No product
  behavior or user-facing flow is changed.

## 1. Method

1. Run `pwsh -NoProfile -File scripts/check-code-health.ps1`: exact Git blob
   resource scan plus the opt-in Roslyn/compiler diagnostic build of
   `src/UNCAD/UNCAD.csproj` (`CodeHealthAudit=true`; rules IDE0005, IDE0051,
   IDE0052, IDE0059, IDE0060, CS0162, CS0169, CS0414).
2. Collapse repeated WPF/compiler passes and count unique
   `(path, line, rule, message)` diagnostics. The old report listed each
   diagnostic once per compiler pass and project tag, so its "232 lines" was
   not 232 distinct findings.
3. For each IDE0051/IDE0052 candidate, read the declared identifier from the
   diagnostic column and search every tracked file outside the declaration file
   (tests, XAML, JS, scripts, docs, vendor, other C#) for that name. Inspect
   XAML events/bindings, `[CommandMethod]`, reflection/activation sites,
   serialization, scripts, and surrounding call sites before deleting anything.
4. Delete only private members the compiler proves unreferenced after those
   cross-checks. Re-run the diagnostic build to a fixed point: private helpers
   that were reachable only from a deleted entry point surface as new IDE0051
   diagnostics and are then judged the same way.
5. Delete Roslyn-confirmed unused `using` directives and re-run the audit until
   no IDE0005 remains. Comments that belonged to deleted members were removed
   with them; no general comment rewrite was done.
6. Run build and the full test suite; record non-actions and their reasons.

This is a project-wide Roslyn/compiler analysis plus scripted text cross-checks.
It is **not** an interprocedural call-graph proof for public/internal APIs,
XAML bindings, reflection targets or serialized fields. Those remain explicit
non-actions rather than claims of proof.

## 2. Diagnostic counts

Initial run at `01f68dd` before any edit: 464 selected warning lines matched in
`build.log`; collapsed to **116 unique diagnostics**.

| Rule | Initial | Final |
|---|---:|---:|
| IDE0005 unused using | 70 | 0 |
| IDE0051 unused private member | 7 | 0 |
| IDE0052 unread private member | 4 | 0 |
| IDE0059 unnecessary assignment | 11 | 11 |
| IDE0060 unused parameter | 24 | 24 |
| CS0162 / CS0169 / CS0414 | 0 | 0 |
| **Total** | **116** | **35** |

After removing the first 70 unused directives, a second pass surfaced 3 more
IDE0005 directives (one unused `using` can hide behind another in the same
file); all 3 were removed. The final audit reports **0 IDE0005, 0 IDE0051,
0 IDE0052**, 35 unique diagnostics from 140 raw warning lines, and
`Build exit code: 0`.

Final report inventory (context only, never deletion instructions):
38 `[CommandMethod]` declarations, 141 XAML event/binding attribute lines,
16 reflection/activation call-site lines, 14 serialization call-site lines.
The script now prints these counts plus an exact per-candidate text cross-check
in `tmp/code-health/report.txt` (CI artifact `code-health`).

## 3. Removed members (18 declarations)

All removals are private members with no remaining caller; only the listed
member was removed (sibling live overloads/constants are called out).

| # | Member(s) | File | Evidence and cross-check | Validation |
|---:|---|---|---|---|
| 1 | `IsFinite(Point3d)` | `Cad/QuickLine/QuickLineCadService.cs` | IDE0051. The sibling `IsFinite(double)` is used for `height`/`offset`; this overload had no caller in source, tests, XAML, scripts or reflection; no same-signature reflection lookup exists. | build + tests |
| 2 | `PositionMatchHeightFactor`, `PositionMatchMinimumDistance` | `Cad/QuickLine/QuickLineLabelAlignService.cs` | IDE0051. Both values live as public constants in `Core/QuickLine/QuickLineLabelPlacement.cs` and are used there; the CAD copies had no reader. Only the private duplicates were removed. | build + tests |
| 3 | `GetOrCreateDeviceColumn(ISheet, Dictionary, string)` (3-arg wrapper) | `Core/Submission/BoqWorkbookWriter.cs` | IDE0051. The 4-arg overload (with `legacyName`) is the one called at the BOQ write site; the wrapper only forwarded `""`. | build + tests |
| 4 | `EnsureJsonAttributeDefinition`, `AddJsonAttributeDefinition`, `EnsureJsonAttributeReference` | `Features/Fill/FrameInfoJsonBlockWriter.cs` | IDE0051 for the two `Ensure*` methods; `AddJsonAttributeDefinition` was reachable only from `EnsureJsonAttributeDefinition`. `IsFrameInfoJsonBlock`, `IsJsonTag`, `Attributes`, `Definitions` and `AddJsonAttributeDefinition`'s neighbours remain live and used; no test, XAML, script or reflection reference. | build + tests |
| 5 | `BuildRegionEnvelope` (3 overloads), `BuildEnvelope`, `BuildSceneRouteGroupIds`, `AddSceneSegment` | `Features/Unl/QuickLine3dPreviewFeature.cs` | IDE0051 flagged the `(ctx, region, out issue)` entry; the other two `BuildRegionEnvelope` overloads were called only from it, and `BuildEnvelope`/`BuildSceneRouteGroupIds`/`AddSceneSegment` only from that chain. The live batch path is `ExecuteBatch` → `BuildBatchEnvelope`; `BuildDirectionMarkers` stays live (batch call). Release note [RELEASE-2.9.0.md](../releases/RELEASE-2.9.0.md) mentions the old name as history only. | build + tests |
| 6 | `PaperSize` property and its capture assignment | `Features/PdfExport/PdfPlotSettingsSnapshot.cs` | IDE0052. The getter was never read; `Restore` restores device/media (from which paper size derives) and the other captured fields; `UNCAD_U1PDF_SELFTEST` reads `PlotSettings.PlotPaperSize`, not this snapshot; no reflection/serialization. | build + tests |
| 7 | `_lastActivationKey`, `_pendingActivationKey` | `Infra/OnlineLicenseMonitor.cs` | IDE0052 for `_lastActivationKey` (assigned, never read). `_pendingActivationKey` was only read to assign `_lastActivationKey`, so it became write-only and was removed in the same change. Both were the dead remains of the removed login-dedupe path; `_pendingActivationReason` and `_lastNoticeKey` stay live, and `TryTakeActivationRequest` output is unchanged. Comment updated from "去重痕迹" to "待处理的登录提示". | build + tests |
| 8 | `_scene` field and assignment | `UI/Wpf/QuickLine3dWindow.xaml.cs` | IDE0052. Only assigned; rendering/info use the local `batch` (`Viewport.SetScene(batch.Scene, ...)`, `FillInfoPanel(batch)`). XAML handlers were not touched; no reflection/test reference. | build + tests |
| 9 | `_entries` field and assignment | `UI/Wpf/VersionNotesView.xaml.cs` | IDE0052. Only assigned; `VersionList.ItemsSource = entries` and `ShowVersion(entries[0])` use the parameter. No reflection/test reference. | build + tests |

Total deleted source lines: 393 removed, including 73 unused `using` directives
in 62 files (plus the 1 `using (Transaction ...)` statement inside the deleted
`BuildRegionEnvelope` body). Leading blank lines left by removed usings were
cleaned in 5 files and one file's missing trailing newline was restored so the
diff stays limited to real deletions.

The `using` cleanup was driven by the Roslyn diagnostic list, not by a guess:
`using Autodesk...`, `using System.Windows.Forms`, `using UNCAD.Features...`,
etc. that were reported unused are removed only after the full build confirms no
type/member still needs them. No `using` needed by a dynamic surface is
affected (XAML binding resolution is not driven by C# using directives; the
compiled assembly and XAML unchanged).

## 4. Non-actions (reviewed, kept on purpose)

### 4.1 IDE0059 — unnecessary assignments (11, unchanged)

Not dead members; they are local-variable/out-parameter shapes. Removing all of
them is a broad cosmetic refactor with no user-visible gain and higher overlap
with active feature branches, so they stay as follow-up style debt.

- `Cad/Frame/FillSelectionCollector.cs:198` `physicalIdentity`;
  `:199` `physicalError`
- `Cad/QuickLine/ArchBridgePolyline.cs:113` `radius`
- `Cad/QuickLine/XAutoEndpointBlockMigrator.cs:108` `cadSeg`
- `Core/Fill/FillReviewData.cs:104` `options`
- `Core/Geometry/OffsetPolylineBuilder.cs:106` `nearest`
- `Features/Fill/FillPlanningStage.cs:72` `downstreamStateKnown`
- `Features/PdfExport/PdfPlotPolicy.cs:172` `width`; `:173` `height`
- `UI/Wpf/QuickLine3dViewportControl.cs:1262` `depthScale`
- `UI/Wpf/QuickLineOrbitPreviewControl.cs:162` `scene`

### 4.2 IDE0060 — unused parameters (24, unchanged)

One is a public API signature (`Core/Fill/CircuitMatcher.cs:429`,
`DuplicateFrameNote`) and one is a constructor kept for source compatibility
(`Core/Fill/FillOptions.cs:9`). Most others are stage/helper callbacks whose
`ctx`/context or paired parameters are part of a shared call shape, or private
helpers where changing the signature would churn call sites without a behavior
change. Removing parameters is not dead-code removal and was deferred.

- `Cad/Frame/FillSelectionCollector.cs:508` `tr`;
  `Cad/LayerGovernorService.cs:285` `ctx`;
  `Core/Dwg/XLayoutSelectionFilter.cs:128` `singleMachineTarget`;
  `Core/Fill/CircuitMatcher.cs:429` `result`;
  `Core/Fill/FillOptions.cs:9` `includeUnmatchedConduitsByDefault`;
  `Core/Geometry/OffsetPolylineBuilder.cs:78` `sign`;
  `Features/Fill/CadDynamicBlockStateService.cs:187` `ctx`;
  `Features/Fill/FillModules.cs:28` `ctx`;
  `Features/Fill/FillPlanningStage.cs:148` `ctx`;
  `Features/Fill/FillRouteInspectionStage.cs:197` `ctx`;
  `Features/Fill/FrameInfoJsonBlockWriter.cs:279` `ctx`, `:400` `id`,
  `:459` `ctx`, `:460` `transaction`;
  `Features/Shared/FillCoverageGate.cs:166` `ctx`;
  `Features/Stat/XstsFeature.cs:48` `ctx`;
  `Features/Unl/QuickLine3dPreviewFeature.cs:267` `labelled`;
  `Infra/OnlineLicenseMonitor.cs:257` `account`;
  `UI/Wpf/QuickLine3dBatchScene.cs:251` `result`, `:253` `nodes`,
  `:254` `markerPoints`, `:329` `routeGroups`, `:330` `markers`;
  `UI/Wpf/QuickLineOrbitSceneBuilder.cs:325` `radius`.

### 4.3 Public/internal API reachability (not claimed)

The compiler's unused-member diagnostics only cover private members. No
public/internal API, configuration key, XAML field, JS field, serialized field
or old-DWG migration layer was proven obsolete in this round, so none was
removed. The earlier #13 baseline already deferred these without evidence; that
remains the honest status.

### 4.4 Configuration keys (82)

All 82 `ConfigKeys` constants are referenced in `src/UNCAD` outside
`ConfigKeys.cs` (checked with `git grep`); none is referenced only from tests.
No key was removed. Removing a key is a settings-compatibility change and needs
its own decision, not a dead-code sweep.

### 4.5 Commands (38 `[CommandMethod]` declarations)

No command was removed or changed. The registration/help/Ribbon/bundle contract
tests (`CommandRegistrationTests`, `CommandHelpCatalogTests`, bundle tests) pass
in the full suite. Command entries are dynamic (`[CommandMethod]` + registration
tables), so text-reference counts were not used as deletion evidence.

### 4.6 Dependencies and resources

- No package is proven unused: `Microsoft.Web.WebView2`, `NPOI`, `WPF-UI` and
  their transitive graph are referenced by code; dependency inventory/SBOM is
  #22/#23 scope. Nothing changed in csproj/package references for production.
- Resource scan: 55 tracked files in the scanned roots, **12 exact blob
  duplicate groups (24 paths)**. Every group is one of 10 LA-BatchPlot PC3/PMP
  plotter files, the Plotters README, or the MIT LICENSE, duplicated between
  `vendor/la-batchplot/...` (D-062 source compiled into `UNCAD.BatchPlot` and
  copied to the bundle by `build.ps1`) and `bundle/UNCAD.bundle/...` (the
  shipped payload verified by `installer.ps1` and the bundle/integration
  tests). MIT requires the notice in distributions. Both copies are required;
  no deduplication. See also `tools/LibraryReusePoc/fixtures/README.md` for the
  separate #23 historical fixtures (not resources).

### 4.7 Root disabled release scripts

`release-temp.ps1` and `release-jswy.ps1` are four-line throw-only stubs.
Tracked references: `tests/UNCAD.Tests/BundleLoadingTests.cs`
(`LegacyReleaseScripts_AreDisabled` asserts the exact "…releases are disabled"
messages and the `release.ps1` pointer) and the historical release note
[docs/releases/RELEASE-1.9.7.14.md](../releases/history-1.9.md#v1-9-7-14) (which introduced `release-temp.ps1`). No
build/release/CI script calls them. They were kept as fail-closed entry points:
deleting them would remove the clear message for old instructions and require
changing a contract test, with no cleanup benefit. Nothing outside the
repository can be proven not to reference them.

### 4.8 Historical compatibility and runtime verification

Frame names (`FrameBlockNames_AreFrozenForLegacyDrawings`), v1/v2
`frameinfo_json`, legacy snapshot migration
(`MachineWorkbookSnapshotStoreTests.RefreshRows_MigratesLegacySnapshotWithoutBatchColumn`),
XFrame migration and old-DWG read paths were not narrowed; all remained and the
full suite passes. This audit did **not** run the AutoCAD accoreconsole
self-tests; the change set touches no command, transaction, calculation or file
format, only private dead members and unused directives. The normal
`release.ps1` gate (and #33 golden/runtime work) remains the runtime evidence.

## 5. Evidence run

| Check | Command | Result |
|---|---|---|
| Advisory report (final) | `pwsh -NoProfile -File scripts/check-code-health.ps1` | build exit 0; 35 unique selected diagnostics (11 IDE0059 + 24 IDE0060); 0 unused-member candidates; 12 resource duplicate groups; report + log in `tmp/code-health/` |
| Full xUnit | `dotnet test UNCAD.slnx --no-restore` | **2126 passed, 0 failed, 0 skipped** (4 m 24 s, `UNCAD.Tests`, net48, Debug, real AutoCAD references) |
| Hosted-style build | `dotnet build UNCAD.slnx -c Release -p:UseAutoCadNuGet=true` | 0 errors; 6 pre-existing xUnit analyzer warnings in tests |
| Targeted historical fixtures | `dotnet test tests/UNCAD.Tests/UNCAD.Tests.csproj --no-restore --filter "FullyQualifiedName~LibraryReuseHistoricalFixturesTests"` | 5 passed |
| Guard tool tests | `dotnet test tools/ArchitectureGuard.Tests/ArchitectureGuard.Tests.csproj -c Release` | 19 passed (see #19 audit record in `docs/ARCHITECTURE.md`) |
| Hosted checks | PR #52: `build`, `semantic-guard`, `code-health` | all pass: `build` 0 errors + 60/60 SourceContract + 117/117 PureBehavior; `semantic-guard` 19 tests + baseline 72/added 0; `code-health` 35 unique diagnostics |

## 6. Limitations

- Report-only by design: findings are review candidates, not deletion
  instructions. Zero findings is not proof of reachability.
- The resource scan identifies committed `HEAD` blobs while the diagnostic build
  represents the working tree; a dirty local checkout can differ from CI.
- Dynamic cross-checks are exact-name text searches plus manual review of the
  finding's call site; they do not evaluate reflection strings constructed at
  runtime or XAML/binding behavior.
- The audit covers `src/UNCAD` C#. It does not score tests, `UNCAD.BatchPlot`,
  `vendor/la-batchplot` or the JS/three.js assets as dead code.
- The full `release.ps1` packaging gate (bundle rebuild, installer verify,
  AutoCAD runtime self-tests) was not re-run; it remains the release authority
  and is required before shipping a package. This change set does not alter
  package contents.
