# Hosted test tiers

Issue #21, phase 1. The Windows-hosted `build-hosted / build` check compiles
with official Autodesk NuGet reference assemblies, then runs two reviewed
subsets of the existing net48 xUnit project. The full tests are unchanged.

| Tier | Test classes | Source cases at baseline |
| --- | --- | ---: |
| SourceContract | LayerGuardTests, BundleLoadingTests, VersionBumpBundleLoadingTests, CommandAuditTests, ConfigKeysTests, FillFeatureStageContractTests, ArchitectureHealthReportTests, DependencyBundleLoadingTests | 60 |
| PureBehavior | BlockNameNormalizerTests, CircuitIdentityKeyTests, BoqFeatureNameTests, StatCalculatorTests, TextParserTests, CableReservePolicyTests | 117 |

Counts above are static Fact/InlineData counts at the implementation baseline,
not executed results. The script recomputes them each run. PureBehavior covers
block-family matching, circuit identity, BOQ feature parsing, engineering
quantity aggregation, text parsing and cable reserves. The test project still
references UNCAD.dll and Autodesk reference assemblies; admission requires
review of the test and its transitive runtime paths, plus a successful hosted run.

## Execution and evidence

After building Release with `-p:UseAutoCadNuGet=true`, run:

```powershell
.\scripts\test-ci-trx-gate.ps1
.\scripts\ci-local.ps1 -HostedTier SourceContract
.\scripts\ci-local.ps1 -HostedTier PureBehavior
```

The existing executor selects exact class-name prefixes, counts cases in their
source files (the existing Fact/InlineData convention), runs the filter and
checks exit status, console summary, TRX counters and individual result
outcomes. Missing or zero results, skips, failures and count mismatches fail
the job. The artifact `hosted-test-evidence` contains logs and TRX, including
available evidence on failure. TRX total is the test adapter's reported result
count, not a coverage metric or an independent discovery count.

Do not add a class to the allowlist just because it is under Core. Review its
runtime dependencies and test-data requirements. If using MemberData/ClassData
or other discovery patterns, extend the counting strategy first.

## Remaining work

Inventory other tests into PureBehavior, SourceContract, WindowsIO/WPF,
CADRuntime and real integration. In particular, BOQ writing/rollback, cache and
concurrency tests need dependency and filesystem review before admission.
Evaluate coverage tooling and a baseline after the first successful hosted
run. This phase does not claim coverage or runtime compatibility for the
unreviewed suites.

The full self-hosted workflow stays manually triggered on a trusted Windows
AutoCAD 2022 environment. Never run an untrusted fork on that machine.
A hosted pass is not proof of AutoCAD integration or release readiness.
