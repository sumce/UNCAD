# Hosted test tiers

Issue #21, phase 2. The Windows-hosted `build-hosted / build` check compiles
with official Autodesk NuGet reference assemblies, then runs the two reviewed
tiers registered in `tests/test-tiers.json`. The full suite on the trusted
Windows/AutoCAD runner is unchanged.

## Inventory and tiers

`tests/test-tiers.json` classifies every `tests/UNCAD.Tests/*Tests.cs` class
exactly once. `scripts/ci-local.ps1 -HostedTier <tier>` reads the manifest:
only classes whose `tier` is listed in `hostedTiers` (`SourceContract`,
`PureBehavior`) run on the hosted runner. `TestTierManifestTests` fails if a
test class is missing from the manifest, appears twice, or a hosted tier uses
unsupported discovery or loses a reviewed behavior area. The counts below
describe the 2026-12-16 inventory on top of `47a1336`. The current manifest
and the TRX files determine the count for each subsequent run.

| Tier | Hosted | Classes | Cases | What it covers |
| --- | --- | ---: | ---: | --- |
| SourceContract | yes | 39 | 260 | Layer rules, bundle and installer payloads, command registration, config keys, feature wiring, output and rollback safety, dependency locks, SBOM provenance and test inventory |
| PureBehavior | yes | 142 | 1633 | Behavior that can run with Autodesk references on Windows, including temporary files, SQLite snapshot cache and local locks |
| WindowsIO-WPF | no | 41 | 283 | WPF windows/controls, STA/desktop rendering, screenshots, AutoCAD Ribbon UI |
| CADRuntime | no | 1 | 12 | `QuickLineCadServiceTests`: exercises AutoCAD runtime API (`ObjectId.Null` throws `InvalidProgramException` under reference assemblies) |
| RealIntegration | no | 2 | 10 | `RealWorkbookSanitizedFixtureTests` (real sanitized ledger fixture) and `PerformanceBaselineTests` (large-workload measurements) |
| **Total** | | **225** | **2198** | |

Cases are static `[Fact]` + `[InlineData]` counts from the test sources, not
coverage. The script recomputes them each run. `tests/UNCAD.CadIntegration`
self-test commands are not part of `dotnet test`; they stay on the trusted
AutoCAD runner through `tests/UNCAD.CadIntegration/run.ps1`.

## Required behavior areas

The hosted `PureBehavior` tier adds real behavior coverage for the areas
called out by #21. `area` in the manifest is used by `TestTierManifestTests`
to keep each area represented. Each row lists a subset of the behavior tier.

| Area | Classes | Cases | Representative classes |
| --- | ---: | ---: | --- |
| BOQ | 15 | 182 | `BoqWorkbookWriterTests`, `BoqDataSheetTests`, `BoqSameNameCircuitTests`, `TableFillPlannerTests`, `XstsReportTests` |
| Identity | 18 | 216 | `CircuitMatcherTests`, `ExistingFillIdentityResolverTests`, `FrameIdentityArbiterTests`, `FrameInfoJson*Tests`, `XLayoutUpstreamResolutionTests` |
| Rollback | 6 | 73 | `FileBatchRollbackTests`, `AtomicFileWriterTests`, `OutputLayoutTests`, `PdfPlotCommitPolicyTests`, `PdfPlotPipelineTests` |
| Cache | 5 | 26 | `MachineWorkbookSnapshotStoreTests`, `MachineWorkbookSourceCacheTests`, `FillWorkbookSnapshotTests`, `MachineWorkbookSourceTests` |
| Concurrency | 3 | 15 | `OperationLogTests` (40 parallel writes), `FileUpdateLockTests`, `MachineDataRefreshCoordinatorTests` (single-flight refresh) |

The six baseline behavior classes (block-name matching, circuit identity, BOQ
feature parsing, statistics, text parsing and cable reserves) remain in
`PureBehavior`; the eight baseline contract classes remain in
`SourceContract`. The manifest preserves them and extends the same tiers.

`FrameRegionCollectorTests` is classified `PureBehavior` because the cases
exercise static frame-name/geometry helpers that were verified reference-only
compatible; it is not evidence of AutoCAD runtime coverage. `CADRuntime` stays
outside the hosted gate and no CAD-runtime behavior is claimed for hosted.

## Execution and evidence

After building Release with `-p:UseAutoCadNuGet=true`, run:

```powershell
.\scripts\test-ci-trx-gate.ps1
.\scripts\ci-local.ps1 -HostedTier SourceContract
.\scripts\ci-local.ps1 -HostedTier PureBehavior
```

The existing executor builds an exact class-prefix filter from the manifest,
counts cases in their source files (the existing Fact/InlineData convention),
runs `dotnet test`, and checks exit status, console summary, TRX counters and
individual result outcomes. Missing or zero results, skips, failures and count
mismatches fail the job. The artifact `hosted-test-evidence` contains logs and
TRX, including available evidence on failure. TRX total is the test adapter's
reported result count, not a coverage metric or an independent discovery
count.

The hosted workflow (`.github/workflows/build-hosted.yml`) checks both
profiles using `--locked-mode` and builds with the hosted assets. Local
verification on 2026-12-16 with SDK 11.0.100 and
`-p:UseAutoCadNuGet=true` passed 260/260 source contracts and 1633/1633
behavior tests. TRX counts matched with no skips. The GitHub runner and
the AutoCAD release checks provide separate evidence.

## Adding or admitting a test

Add the class (and its `file`) to `tests/test-tiers.json` with its tier; use
`area` when it covers one of the required behavior areas. A hosted class must
use only `[Fact]` / `[InlineData]` (the source-count gate rejects MemberData,
ClassData and parameterized Fact/Theory); `TestTierManifestTests` checks the
same rule. Review runtime dependencies and test-data requirements first.
Classes that instantiate WPF windows, need STA/desktop rendering, call AutoCAD
runtime APIs, or depend on real fixtures/performance measurement belong to the
non-hosted tiers.

Every PR that adds or renames a `tests/UNCAD.Tests/*Tests.cs` class — and every
PR merged after this inventory — must add that class to `tests/test-tiers.json`
(or update its `file`); otherwise `TestTierManifestTests` fails the hosted
`SourceContract` tier with the list of unclassified classes. The failure is
intentional: no test class stays silently outside the inventory.

## Remaining work and limits

- No coverage tooling or percentage baseline is claimed here; executed case
  counts are not line/branch coverage.
- WPF UI tests, CAD-runtime tests, real-fixture/performance checks and
  `UNCAD.CadIntegration` remain outside the hosted gate. The full self-hosted
  workflow stays manually triggered on a trusted Windows AutoCAD 2022
  environment; never run an untrusted fork on that machine.
- A hosted pass proves compile-time compatibility and reference-only behavior,
  not AutoCAD loading, interactive UI behavior, or release readiness. Release
  evidence must name the exact commit and still include the real-machine
  gates. Gate names `build` and `semantic-guard` remain the required check
  contexts for #12.
