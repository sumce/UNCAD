# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

`AGENTS.md` is the canonical project contract and takes precedence over this
file. This file adds the commands and cross-file architecture that those
documents assume you already know.

## Required context before editing

1. `AGENTS.md` — hard constraints, layer rules, change protocol.
2. `docs/PROJECT_CONTEXT.md` — module and command map.
3. `docs/DECISIONS.md` — accepted decisions (D-001…D-060; D-031 is a void number
   and D-049 is reserved) that are not open for re-litigation. Check
   `docs/KNOWN-ISSUES.md` before "fixing" deferred behavior.
4. The relevant section of `docs/DEVELOPMENT.md` (bilingual, Chinese; the
   engineering rules live here).

Do not treat release notes, chat history, generated files, or the stray
customer `.log` / `.dwg` / `.xlsx` files in the repo root as project rules.
Version numbers and command IDs come from source and tests, never from docs.

## Commands

```powershell
# Focused context pack: prints git branch/status, recent commits, and the exact
# source + test files for an area. Prefer this over reading whole directories.
.\scripts\context.ps1 -Area Fill -IncludeTests
# Areas: All | Fill | QuickLine | Layout | Stats | Settings | Submit

dotnet build UNCAD.slnx                        # or .\build.ps1 (Release, refreshes bundle)
dotnet build UNCAD.slnx -p:UseAutoCadNuGet=true # compile-only, no AutoCAD install (hosted CI)
dotnet test UNCAD.slnx --no-restore            # full suite (xunit, net48)
dotnet test UNCAD.slnx --filter "FullyQualifiedName~FrameRegionCollectorTests"
dotnet test UNCAD.slnx --filter "FullyQualifiedName~BoqCatalogIndexTests.Category_IsAutomaticallyResolved"

.\release.ps1 -NoRestore                       # full release gate; output in artifacts\Pro
.\release.ps1 -PackageOnly -NoRestore          # CI packaging: skips AutoCAD runtime gates
```

`-PackageOnly` is used by `.github/workflows/release.yml` on a tag push. It
forces the Autodesk NuGet compile references and skips tests/PERF/MIGRATION;
run the full `release.ps1` before creating the tag.

- `build.ps1` / `release.ps1` accept only `-Configuration Release`.
- Both projects reference AutoCAD DLLs from `D:\Program Files\Autodesk\AutoCAD 2022`.
  Override with `-p:AutoCADDir="<path>"`. With no AutoCAD installed, pass
  `-p:UseAutoCadNuGet=true` to use the official Autodesk NuGet reference
  assemblies; that mode is **compile-only** and cannot run AutoCAD runtime
  tests. GitHub-hosted `build-hosted.yml` uses this for PR compile checks;
  the full test suite stays on the self-hosted `tests.yml` runner.
- `build.ps1` cleans first, then syncs `bundle\UNCAD.bundle\` — DLL set is
  replaced wholesale and `checksums.sha256` regenerated. Never hand-edit bundle
  contents; a mismatch fails `release.ps1`.
- `release.ps1 -NoBuild` refuses to run when any source, script, or manifest is
  newer than the built DLL, so a stale shortcut cannot ship.
- `release.ps1` gates on: build → bundle SHA-256 match → full test suite →
  `installer.ps1 -Mode VerifyPackage` → version-label agreement.

## Version numbering (D-032)

`X.Y.Z` is the **user-facing feature version**; the fourth component is the
**patch counter inside that version**. Never mix the two:

- **Adding a feature** → bump `X.Y.Z` (fourth component back to `0`), add a
  new `docs/RELEASE-X.Y.Z.md`, a `VersionChangeLog` entry, and a tag.
  Touches: `src/UNCAD.Version.props` (shared AssemblyVersion / FileVersion / Version),
  `src/UNCAD/Infra/ProductMetadata.cs` (`VersionLabel`, `ReleaseDateUtc`),
  `src/UNCAD/Infra/VersionChangeLog.cs`, `bundle/UNCAD.bundle/PackageContents.xml`,
  `docs/RELEASE-X.Y.Z.md`, `tests/UNCAD.Tests/ConfigKeysTests.cs`,
  `README.md` / `docs/PROJECT_CONTEXT.md` / `AGENTS.md`.
- **Everything else** (bug fix, test/infra, docs, cleanup) → **leave `X.Y.Z`
  alone** and bump only the fourth component (`AssemblyVersion`, `FileVersion`,
  `PackageContents.xml AppVersion`), e.g. `2.6.9.0` → `2.6.9.1`.
  No new tag, no new `RELEASE` document, no new change-log heading; reuse the
  release note of the current `X.Y.Z` and push the code.

`release.ps1`, `BundleLoadingTests`, and `installer.ps1` only require that the
first three components agree with `ProductMetadata.VersionLabel`; the fourth is
free to move. Use `scripts/Bump-Version.ps1` for the mechanical part.

`ProductMetadata.VersionSuffix` must stay empty while `ConfigKeysTests` asserts
the bare version label.

## Architecture

Layered plugin loaded into AutoCAD 2022 (`net48`, x64). Dependency direction is
one-way: `Core` ← `Cad`/`Infra` ← `Features` ← `UI`. `Core` is pure C# with no
AutoCAD, WinForms, registry, or process-global state — that is what makes it
unit-testable and what the test suite covers. Full layer/module/shared-capability
rules and the migration sequence live in `docs/ARCHITECTURE.md`.

- `src/UNCAD/Core/` — parsing, matching, BOQ planning, statistics, geometry,
  formatting. Sub-areas: `Excel`, `Fill`, `QuickLine`, `Stat`, `Text`, `Dwg`,
  `Geometry`, `Submission`, `IO`, `Report`, `Contracts`.
- `src/UNCAD/Cad/` — AutoCAD entities, transactions, selection, frame regions.
- `src/UNCAD/Infra/` — `CommandIds` (authoritative command contract),
  `CommandHelpCatalog`, `ConfigKeys`, settings, logging, metadata, licensing.
- `src/UNCAD/Features/<Name>/` — one directory per command; orchestration and
  the single transaction boundary.
- `src/UNCAD/UI/` — since 3.0 every dialog is WPF (`UI/Wpf`, WPF-UI / Fluent
  style, D-037/D-038) and edits a passed-in model only; the WinForms shells are
  gone. WebView2 has three consumers: the online login window
  (`ClientLoginWindow`), the license fallback window (`OnlineLicenseWindow`,
  opened from the login window's manual-verify entry), and the U1U batch
  confirmation preview (`QuickLineOrbitPreviewControl`, virtual host mapped to
  the packaged `Web/QuickLineOrbit` folder; the in-dialog WPF Viewport3D scene
  stays underneath as the automatic fallback — D-059 as amended by 3.8.0.5).
  `U13D` is pure WPF. The startup splash is pure WPF since 3.1.0.1
  (`StartupSplashWindow` single path — the WebView2 takeover switch was the
  cause of the every-launch flicker and unreliable click-to-skip). An HTML-based dialog
  framework was tried and removed — do not reintroduce one without a decision.

Adding a command means touching all of: `CommandIds`, the `CommandMethod`
attribute, `RibbonDefinition`, `CommandHelpCatalog`, the bundle, and
`CommandRegistrationTests` — the tests fail if these drift apart.

### Reuse points (do not reimplement per feature)

- `Cad/FrameRegionCollector` — frame detection.
- `Features/Submit/FrameIdentityReader` — frame identity.
- `Infra/FileBatchRollback` — multi-file batch backup/restore.
- `Infra/CommandHelpCatalog` — user-facing help text.
- `Core/IO/AtomicFileWriter` — atomic replace with unique backup and move fallback.

### Key data flows

```text
U1SET refresh:  user-selected workbook -> parse unified U_ rows -> SQLite snapshot
U1F/U1U:        select frames -> read CAD facts -> query snapshot -> plan BOQ rows
                -> user review -> ONE transaction -> verify -> write BOQ xlsx
U1L/U1LX:       create/select lines -> endpoint graph -> millimeter labels
XLAYOUT/XSTS:   collect frame regions -> resolve machine identity -> arrange/compare
```

- The SQLite snapshot is the only machine-data source at command runtime.
  Commands never read the source workbook, check its timestamp, or touch the
  network (D-003, D-012). Changes take effect only after an explicit `U1SET`
  refresh; a failed refresh keeps the previous snapshot.
- Workbook input is strictly the unified `U_` columns plus ordinary `回路名称`,
  read per physical row with merged regions ignored (D-002, D-011, D-013). Rows
  with a struck-through circuit name are excluded. Never reintroduce A1/A2 or
  backup-field guessing.
- `frameinfo_json` is the persisted frame identity / change-history record and is
  the source of user-confirmed catalog substitutions (D-005, D-015).
- The fixed catalog is the embedded resource `Resources/embedded_catalog.tsv`.
  After editing the source spreadsheet, run `scripts/GenerateEmbeddedCatalog.ps1`
  and bump the version; users never supply a catalog file.
- Every row written to CAD must carry the same fixed-catalog project code as the
  exported BOQ row; unmatched rows stop the batch instead of writing uncoded
  (D-016).

### Behavior that looks like a bug but is intentional

Decisions you must not "clean up": XLAYOUT duplicate labels (D-009), preserved
socket quantities (D-008), no automatic upstream connection geometry (D-007),
U1LX distances excluded from statistics (D-006), frame migration never resizing
an existing table (D-004).

## Testing

- `tests/UNCAD.Tests` (xunit) is the gate that runs in CI/release. Behavior and
  boundary tests live here; string-matching tests over source files only verify
  registration metadata.
- `tests/UNCAD.CadIntegration` is **not** run by `dotnet test` — it builds
  self-test commands (`*SelfTestCommand.cs`). They run headless through
  `tests/UNCAD.CadIntegration/run.ps1`, which copies a drawing to a temp folder and
  drives `accoreconsole.exe /i /s` with `SECURELOAD 0` + `NETLOAD` + the self-test
  command, asserting a `PASS`/`FAIL` result file. Interactive behaviour without a
  self-test command still needs a live AutoCAD 2022 session.
- Every non-trivial behavior change gets one focused regression test; per
  `docs/DEVELOPMENT.md`, each new command also needs a registration test, a Core
  rule test, and a failure-branch test.
- Test names encode the contract (e.g. `ExcelMachineReaderStrictTests`,
  `BatchFillUpdateContractTests`) — match the existing style when adding.

## Commits

Exclude `bin`, `obj`, `tmp`, logs, customer drawings, and user Excel files —
`.gitignore` already covers these, along with bundle DLLs, `artifacts/`, and
non-fixture `.xlsx`/`.dwg`.

Note that untracked files are not all junk (manuals, scripts, and fixtures can
be real content). Run `git status --short` before assuming anything untracked
is disposable.
