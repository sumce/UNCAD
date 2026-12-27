# UNCAD Project Context

This is the compact map for day-to-day maintenance. It is intentionally much
shorter than the historical release notes.

## Status

- Local candidate [UNCAD 4.0.2](RELEASE-4.0.2.md) adds configurable plant
  axes in U1SET. U1U and U13D share centre distances and excluded letters
  under D-073. The existing installation and published version are unchanged.
  - Verified on 2026-12-27 (UTC+8) at `9846122`, DLL `4.0.2.0`.
    ZIP SHA-256
    `E9054AE644F4D8AEC5ED1B2D15F06B72D92DF1E5CC97C8002E2AC1A1FB7DB557`.
    Debug and Release each passed 2,955 tests. The extracted ZIP passed
    38 AutoCAD 2022 Core Console checks and retained all 79 command
    registrations. The release module passed 4,901 ordered centre-distance
    checks. Seven synthetic preview cases passed in headless Chromium.
    Desktop AutoCAD and customer drawings were outside this verification.
- Local patch `4.0.1.1` keeps the 4.0.1 command set. The Ribbon now uses
  vertical primary buttons and stacked tools. Route checks use the same
  per-frame reserve exclusions as statistics for labels whose original line
  association was lost. See D-043, D-059 and D-071.
  - Verified locally on 2026-12-26 (UTC+8) at `6ae2e6b`. This patch has
    not been installed or published. ZIP SHA-256
    `01055C4DBCDE6CAAE78E7CBB47ABB4012FABA07342F7E96267CC8864B3E2A11C`.
    Debug and Release each passed 2,900 tests. The ZIP passed 38 isolated
    AutoCAD 2022 Core Console checks. Its 79 command registrations match
    4.0.1.0. Seven offscreen Ribbon layouts matched the pre-package renders.
- Installed the local [UNCAD 4.0.1 candidate](RELEASE-4.0.1.md) for the
  current Windows user on 2026-12-26 (UTC+8). DLL `4.0.1.0` was built from
  `1f26efd` on `codex/uncad-4-0-1-review`. The public release remains 4.0.0.
  - Local ZIP SHA-256
    `74E2F32BEF03FA2AF1901986596213E441C4459AF2BB3C3C1936B317B7994AE1`.
    Debug and Release each passed 2,896 tests. The ZIP passed 38 isolated
    AutoCAD 2022 Core Console checks. See the [command review](COMMAND-LOGIC.md).
  - The previous 4.0.0.0 bundle and public ZIP were backed up and verified.
    `VerifyUser` passed and all 49 installed files matched the candidate.
    An isolated copy from the installation passed eight Core Console checks
    covering module loading, search, workbench, tracing, line entry, batch
    printing and layout. Desktop startup has not been checked interactively.
- Published [UNCAD 4.0](https://github.com/sumce/UNCAD/releases/tag/v4.0.0)
  on 2026-12-26 (UTC+8), DLL `4.0.0.0`, tag `v4.0.0`, commit `bc9b886`,
  [PR #74](https://github.com/sumce/UNCAD/pull/74). The [user guide](RELEASE-4.0.0.md)
  covers the multi-machine workbench, XTRACE, XDIFF, XCHECK, XSEARCH lists
  and U1LX entry controls. See D-070 through D-072.
  - [Public ZIP](https://github.com/sumce/UNCAD/releases/download/v4.0.0/UNCAD-v4.0.0.0.zip) from
    [GitHub Actions](https://github.com/sumce/UNCAD/actions/runs/51842205338),
    10,834,499 bytes, SHA-256
    `92DBD7051F9DF49F43AC2C5E49D14400A1B100B2ED44E6BB9F23615D65C7E6D5`.
    The release asset was downloaded and checked against GitHub's digest.
    The tagged workflow rebuilds with Autodesk reference assemblies.
  - The independently gated local ZIP is 11,035,940 bytes, SHA-256
    `D9C3FBF2C14694F51442E35388EE85C6D8BE00D3DC4D3F3616607184AF1D8D6B`.
    `release.ps1 -NoRestore` passed all gates before tag push. Debug, Release
    and the downloaded plugin each passed 2,729 tests with no skips.
    Both ZIPs passed the 37 isolated AutoCAD 2022 Core Console checks in
    `tests/UNCAD.CadIntegration/test-package.ps1`, including verification
    of the loaded module's path and hash.
  - Three isolated runs on the public ZIP had a median of 1,624 ms
    for tracing 150 frames (10 machines, 3,000 labelled
    segments) and 57 ms for finding 50 matches among 500 frames and 10,000
    lines in XWORK. Timings cover synthetic reads and exclude UI and startup.
  - Installed the public ZIP for the current Windows user on 2026-12-26,
    replacing the 3.10.4.2 evaluation build after verifying a separate backup.
    `VerifyUser` passed and all 49 files matched the public package. An
    isolated copy from the installed folder passed the AutoCAD 2022 Core
    Console module, XWORK, XTRACE, XSEARCH and line entry checks.
    Interruption recovery and rollback were tested in disposable folders
    with registry cleanup stubbed. No manual desktop AutoCAD or live
    customer drawing session was part of this verification.
- Earlier local development build [XWORK machine workbench](XWORK-TRIAL.md),
  `3.10.4-dev` (DLL `3.10.4.2`, UNCAD Beta20261223, D-069).
  Run `scripts/context.ps1 -Area Work -IncludeTests` for its code and tests.
  The acceptance package uses `release.ps1 -NoRestore -Dev`.
  - Installed for the current Windows user on 2026-12-23, replacing 3.10.0.0.
    `VerifyUser` passed and all 49 installed files matched the tested ZIP.
    The manifest declares 40 commands including XWORK. Desktop AutoCAD
    has not yet been opened for an interactive check of this installation.
  - Local ZIP SHA-256
    `554B906CA6343637A72B51D87F6913988142BF64F4E536B7A1F238BDC552F000`.
    Debug and Release each passed 2,667 tests. The package passed 30 AutoCAD
    2022 Core Console checks and eight repeat checks after extraction.
- Published [UNCAD Pro 3.10.3.0](https://github.com/sumce/UNCAD/releases/tag/v3.10.3)
  on 2026-12-21 (tag `v3.10.3`, commit `f0ec53e`,
  [PR #72](https://github.com/sumce/UNCAD/pull/72)).
  [XLAYOUT](RELEASE-3.10.3.md) marks all confirmed duplicate group members.
  Each frame gets one outline, with upstream conflicts (red) taking precedence
  over pending assignments (orange), then duplicates (yellow).
  - The [GitHub ZIP](https://github.com/sumce/UNCAD/releases/download/v3.10.3/UNCAD-Pro-v3.10.3.0.zip)
    came from the [tag build](https://github.com/sumce/UNCAD/actions/runs/50809485345)
    with Autodesk NuGet references. An anonymous download matched all
    10,580,680 bytes and SHA-256
    `D03E6301A1AFAB15F988D06B75402F63A80FE1F2B5D20318606DB680228BA80D`.
    Windows PowerShell 5.1 and PowerShell 7 verified all 49 bundle files.
    The downloaded plugin passed 2,648 tests and 29 AutoCAD 2022 Core Console
    checks. Three synthetic DWGs retained both yellow markers, the red and
    orange markers, and the cleaned state respectively after save and reopen.
    The manual line survived in all three drawings.
  - Debug and Release passed the same 2,648 tests. Before the tag push,
    `release.ps1 -NoRestore` also passed PERF_SMOKE, MIGRATION_SELFTEST and
    both VerifyPackage checks. The local ZIP is 10,777,841 bytes with SHA-256
    `986D6B8E657752394DEA8CEEA5451533AEDA9CF5B0428F6EA09FED6B44096B7E`.
    The installed copy at that time was 3.10.0.0. The WPF summary was
    checked offscreen in both themes. Desktop AutoCAD interaction was not
    tested manually.
- Published [UNCAD Pro 3.10.2.1](https://github.com/sumce/UNCAD/releases/tag/v3.10.2)
  on 2026-12-20 (tag `v3.10.2`, commit `1fbf109`,
  [PR #69](https://github.com/sumce/UNCAD/pull/69) and
  [PR #70](https://github.com/sumce/UNCAD/pull/70)).
  [XSEARCH](RELEASE-3.10.2.md) searches the current space or selection and
  locates text, attributes, cells, annotations, block names and layers.
  - The [GitHub ZIP](https://github.com/sumce/UNCAD/releases/download/v3.10.2/UNCAD-Pro-v3.10.2.1.zip)
    came from the [tag build](https://github.com/sumce/UNCAD/actions/runs/50659652197)
    with Autodesk NuGet references. An anonymous download matched all
    10,578,587 bytes and SHA-256
    `C66F2CD781729AB69F62C3318F705A7F1CE2ACCD1C2BED5463953C9F8CE45F9C`.
    Both Windows PowerShell 5.1 and PowerShell 7 verified the 49 bundle files.
    The downloaded plugin passed all 2,642 tests and 29 AutoCAD 2022 Core
    Console checks, including XSEARCH, migration, performance, DWG and PDF.
  - The local `release.ps1 -NoRestore` build of the same commit passed 2,642
    Release tests, PERF_SMOKE, MIGRATION_SELFTEST and both VerifyPackage gates
    before the tag was pushed. Debug passed the same 2,642 cases. The local ZIP
    is 10,776,275 bytes with SHA-256
    `DCD86FF4A28FF1BEBC0A55D809D02B39E9EF934E13BFE31FD8B1127B566D3C10`.
    The first candidate 3.10.2.0 was not released. The development machine
    retains its current-user 3.10.0.0 installation. Desktop focus and temporary
    corner markers still need hands-on feedback.
- Published [UNCAD Pro 3.10.1.1](https://github.com/sumce/UNCAD/releases/tag/v3.10.1)
  on 2026-12-20 (tag `v3.10.1`, commit `9959dc8`,
  [PR #67](https://github.com/sumce/UNCAD/pull/67)). See the
  [release notes](RELEASE-3.10.1.md) and the
  [18 product and workflow fixes](PRODUCT-UX-FIXES-2026-12-20.md).
  - [GitHub download](https://github.com/sumce/UNCAD/releases/download/v3.10.1/UNCAD-Pro-v3.10.1.1.zip)
    from the [tag build](https://github.com/sumce/UNCAD/actions/runs/50619078177)
    with Autodesk NuGet reference assemblies. The anonymous download matched
    all 10,561,464 bytes and SHA-256
    `C4BC16019CC1EEA217E9A5811CBE32041A9B3C714C46CAC1B2CA9FB6C855A954`.
    VerifyPackage passed on Windows PowerShell 5.1 and PowerShell 7.
    The downloaded binaries passed 28 AutoCAD 2022 Core Console checks,
    including migration, performance, XLAYOUT geometry, DWG and PDF output.
  - The local `release.ps1 -NoRestore` build at the same commit passed
    all 2,615 Release tests, PERF_SMOKE, MIGRATION_SELFTEST and both
    VerifyPackage checks before the tag was pushed. Debug passed the
    same 2,615 cases. The local ZIP is 10,758,667 bytes, SHA-256
    `DDA01C21EAA6ADEA1C0F6AFEE402602213998A8D47B9359D5575B9C9B029EE6A`,
    recorded in `artifacts/Pro/UNCAD-Pro-v3.10.1.1.manifest.json`.
  - The website still offers `3.9.0.0`. The development machine retains its
    current-user `3.10.0.0` installation. The earlier `3.10.1.0` ZIP was a
    local candidate only.
- Published [UNCAD Pro 3.10.0.0](https://github.com/sumce/UNCAD/releases/tag/v3.10.0)
  (tag `v3.10.0`, commit `bbd298e`) combines the workbench, modeless
  review, XLAYOUT safety, output protection and regression fixes. On 2026-12-17
  the maintainer retained the automated release gates and opted for user
  feedback in place of a full desktop walkthrough for this release.
  The earlier #7 candidate and the published build share the same version
  number. Reinstall the published package to use the integrated build.
  The hosted job returned exit code 1 after packaging. The published ZIP
  is the local full-gate build (2,380/2,380 tests, PERF_SMOKE, MIGRATION_SELFTEST,
  VerifyPackage). The downloaded ZIP matched all 10,703,495 bytes by SHA-256
  `A9A8226562DA99844E6BD1AF9F02F1008531BB4B59B14C990186523978261A4C`.
- Previously packaged local version: `3.9.0` (patch `3.9.0.2`, 2026-12-14; passed full
  `release.ps1 -NoRestore` gates — Release tests 2,121/2,121,
  `UNCAD_PERF_SMOKE`, `UNCAD_MIGRATION_SELFTEST`, and `VerifyPackage` (49 files,
  all SHA-256 matched) — packaged locally as
  `artifacts/Pro/UNCAD-Pro-v3.9.0.2.zip` (10,451,783 bytes, SHA-256
  `C9A94D35BB3EB7721B7C0B821BF6196397B2CDCC8A8ADC306F15614590D1AC46`); not
  published separately. This cumulative patch contains the Issue #1/#10 fixes, D-063 /
  D-064, the unified version tooling, build/CI/dependency baseline, the
  Excel/BOQ/result-page fixes and the startup splash refactor.
- Previous locally verified package: `3.9.0` (patch `3.9.0.1`, 2026-12-12; passed
  full `release.ps1 -NoRestore` gates — Release tests 2,070/2,070,
  `UNCAD_PERF_SMOKE`, `UNCAD_MIGRATION_SELFTEST`, and `VerifyPackage` —
  packaged locally as `artifacts/Pro/UNCAD-Pro-v3.9.0.1.zip` (10,450,879 bytes,
  SHA-256
  `B55D2CFCBAC53B52127753092FB937BC4834113DCDE20A218FD6C1ECE6AA8FD2`): the
  Issue #1 audit patch — U1PDF publishes through a validated temporary PDF so a
  failed re-export keeps the previous file, lossy/truncated names get a stable
  identity suffix, BOQ/DWG/PDF share one path validator, skipped U1PDF frames
  stay in the result window, and BOQ publication/batch rollback no longer
  overwrite external revisions (BUG-002/003/004/005/007). Earlier `3.9.0.0`
  (2026-12-08; passed full
  `release.ps1 -NoRestore` gates — Release tests 2,039/2,039,
  `UNCAD_PERF_SMOKE`, `UNCAD_MIGRATION_SELFTEST`, and `VerifyPackage` —
  packaged locally as `artifacts/Pro/UNCAD-Pro-v3.9.0.0.zip` (10,449,337 bytes,
  SHA-256
  `FCC00D136DD61570B2BB33D71734F4DD6942167A3A99086BDE7BA6A1A1067AFD`): embeds
  LA batch plot (MIT, v1.15.14) as `U1BP` (D-062) — the `U1BP` command and the
  Ribbon button open the batch-print panel (frame library / rectangle scan /
  single frame; PDF/PNG/JPG/DWF output and DWG split); the LA assembly loads as
  a second bundle component, its `ZBP_*` compatibility commands stay registered
  but are license-gated through `BatchPlotHost.EnsureAllowed` and undocumented,
  and its autoload/menu installers are skipped when hosted by UNCAD. Earlier
  `3.8.0.17` (2026-12-08; passed full
  `release.ps1 -NoRestore` gates — Release tests 2,033/2,033,
  `UNCAD_PERF_SMOKE`, `UNCAD_MIGRATION_SELFTEST`, and `VerifyPackage` —
  packaged locally as `artifacts/Pro/UNCAD-Pro-v3.8.0.17.zip` (6,618,302 bytes,
  SHA-256
  `F0BDAB71DC8F15BC919C7D8E0ED35A37B2F604821E051E69F312AE5AB246ACF0`): adds
  the D-061 device-reserve minimum reminder — U1U single-frame and batch warn
  (without auto-filling or blocking) when the device reserve is 0 (no record,
  no absorbed marker, or an empty box) or below the 100 mm site minimum; the
  single-frame review window shows the warning under 设备内预留 and the batch
  reserve window/result notes name each low row. Earlier `3.8.0.16` (2026-12-07;
  packaged locally as `artifacts/Pro/UNCAD-Pro-v3.8.0.16.zip`, 6,616,901 bytes,
  SHA-256
  `F3DFA302BF507763757039E765DA036299CAC4CEEA9FD67974CAB29A3B4CE30F`): fixes
  the Xauto hop relink creating a live `UNCAD_U1LX` association on a
  geometrically paired horizontal millimetre text (the D-043 device-reserve
  marker form), which made U1F/U1U stop recognising the marker after a
  re-layout (field report: "Xauto 之后横着的毫米标识别不到（设备预留）"); only
  associations that already pointed at the replaced line are retargeted.
  Earlier `3.8.0.15` (2026-12-05; packaged locally as
  `artifacts/Pro/UNCAD-Pro-v3.8.0.15.zip`, 6,616,001 bytes, SHA-256
  `BF17A8D05D8C6180C18EB275CEA96881B4AC4271B3A8E3E800E8CC2262EC448E`): adds
  U1U/U1F spatial + class pre-filtering on large drawings, U1U CAD
  `DEVICENAME` sync, optional Excel `U_电缆长度` reference + threshold-only
  warning, `U1B` fixed `1500mm` default + U1U/U1F diameter sync, Fluent 2 UI +
  double-click hit-testing guards, XLAYOUT multi-token/alias filtering, and
  Xauto non-linear short-segment compression (`0.88` fill ratio) + frameless
  selection + U1Q/U1C tray/conduit & endpoint block migration; earlier
  `3.8.0.14` (2026-11-29; `artifacts/Pro/UNCAD-Pro-v3.8.0.14.zip`, 6,564,796
  bytes, SHA-256
  `5C92E5AB27EBD6D8AE4E924C08AE6159167CFFE9C6A63EE640E01E159397796E`) makes U1U
  reuse what was confirmed in U1F (D-060): every fixed-catalog substitute
  picked for an unmatched row — any category except the bus plug box, which
  keeps its dedicated stricter rule — is persisted in `frameinfo_json`
  (`substitutions[]`) and restored by single-frame and batch U1U before any
  picker opens; a hose diameter typed in U1F survives U1U when the cable has
  no hose-diameter mapping; batch U1U no longer re-adopts a dropped foreign
  machine's device reserve from `CABLE_INFO`; a bare single-core cable
  (`1*N`, e.g. `1*6`, `BVR-1*6`) is the equipment grounding wire and maps to
  item 8.5 like `1*16` always did — the rule used to recognise `1*16` only,
  so other cross-sections fell to "not found" and 8.5 cannot be picked
  manually. When the ledger row has no cable model at all (field report:
  the grounding circuit of one machine), the cable row's picker — the
  review window and the batch selection window — now lists item 8.5, and
  choosing it designates the row as the equipment grounding connection;
  the designation is stored as a substitution and reused by U1U. It was
  packaged with
  `release.ps1 -PackageOnly` on a machine without AutoCAD, so the full test
  gate's AutoCAD-runtime case, PERF_SMOKE and MIGRATION_SELFTEST were not
  run — rerun `.\release.ps1 -NoRestore` on the AutoCAD machine before
  publishing; 3.8.0.13 fixes
  cross-file copied-frame JSON rebind: `HandleAliveInDatabase` now returns
  false when `TryGetObjectId` finds no handle or when an identically numbered
  frame handle in another drawing clearly belongs to a different machine/
  circuit/upstream, while `ResolveUpdateCableFromExistingTable` and `ReadOwn`
  pass frame identity so copied cross-file frames retain `CircuitKey`, device
  reserve, BOQ cable substitutes, and bus-plug choices; 3.8.0.12 fixes MText
  attribute clearing in `ClearStaleInfo`/`ClearStandaloneJson` + dynamic JSON
  property clearing, `IsForeignTo` inheritance guard in `FillOrMigrate`, MText
  attribute reading in `FillSelectionCollector.TryGetBlockValue`, and closed-window
  guards in `XmergeWindow`; 3.8.0.11 was the
  copied-frame same-name-circuit patch: the physical identity reads the
  upstream block's UPSTREAM_INFO and arbitration compares machine/circuit/
  upstream, dropping a copied frame's stale identity key; 3.8.0.10 was the
  true-white plot-colour patch: U1L/U1LX new entities pin ByLayer and the
  U1F/U1U governor normalises existing true-white/ACI-255 entities on governed
  layers, so routes no longer print white on white; D-059 + 3.8.0.1–3.8.0.8
  field fixes: U1U preview runs the local WebView2 + three.js page with the
  WPF Viewport3D renderer as automatic fallback (never a blank pane); it draws
  only the workbook floors' wireframe planes, the edge axis band, the routes
  and the upstream cabinet; reference building and WebV removed; tray/conduit
  run totals with red-line host recovery; cross-floor rise check measured from
  the upstream floor ground to the device end; pitch-true 4.8 m axis grid
  (both ends inside their bays, a mismatch is named); U1UL position match;
  legacy single-/multi-line tray text/red-line, dimension/curve and
  bent-polyline route recognition; `宽Wx高H` tray width; dead label
  associations re-matched; socket panel lifts the route 1 m; line labels sit
  on their line; confirmation windows 1440×900 / 1440×820 half-and-half;
  preview page camera fits the route, labels avoid each other, single bold cable,
  coordinate lattice at every grid intersection, endpoint axis chips at grid
  corners). Earlier tagged releases (package SHA-256):
  `v3.8.0.13` (cross-file copied-frame JSON rebind; package
  SHA-256
  `4A277B43B25567107B84EC9DABFF067445F9C2A70DAA85E071F40B05D9F59681`),
  `v3.8.0.12` (commit `2d399fe`; MText/inheritance/Xmerge fixes; SHA-256
  `728A864E631C8018263513F1C4A341C796F0236301C85CD3FE73B291192C3338`),
  `v3.8.0.11` (commit `e11c7f0`; copied-frame same-name-circuit patch; SHA-256
  `F2E3282E69C040045D76B60432A520497DF1217609903260AA746F44A845440B`),
  `v3.8.0.10` (GitHub Release, CI asset `UNCAD-Pro-v3.8.0.10.zip`, 6,580,117
  bytes, SHA-256
  `384A79B0349F848E30BD4E8EB85058576A2DBCDF7BF5015112E01BFDF58B7C55`);
  before that `v3.8.0.9` (structure/CI cleanup; CI asset SHA-256
  `6852A16D28A03C7F353DC405B5068E641317B72CD63E3D6F39C924B01C00226B`).
  Package/bundle `UNCAD.dll` SHA-256 is
  `5E7EC1FA0D2534AD00C21AEFA9FFDCDA33C6CC2049772896AAC23AC9D1C057A6`; the
  development machine's installed copy at that time was `3.8.0.14` (built from `973b5a5`).
  The previous tagged release was `3.9.0` (tag `v3.9.0`; D-062 embedded LA
  batch plot / `U1BP`); before that `3.8.0.17` (tag `v3.8.0.17`; D-061
  device-reserve minimum reminder), `3.8.0.16` (tag `v3.8.0.16`;
  Xauto reserve-marker relink fix), `3.8.0.13` (tag `v3.8.0.13`), then
  `3.8.0.12` (tag `v3.8.0.12`), `3.8.0.11` (tag `v3.8.0.11`), `3.8.0.10` (tag `v3.8.0.10`; true-white
  plot fix), `3.8.0.9` (tag `v3.8.0.9`; structure/CI cleanup), `3.8.0.0`
  (tag `v3.8.0`, commit `7157aa1`; D-059 preview redesign), then `3.7.0.0`
  (tag `v3.7.0`, commit `5a9b81a`).
  The earlier GitHub Release `3.9.0` (tag `v3.9.0`, CI asset
  `UNCAD-Pro-v3.9.0.0.zip`, 10,449,296 bytes, SHA-256
  `C489EFAA13E339C017B64DCA622ECEBA7E088DB2E4C2DD4F84FA736E22C06DF5`) used the hosted build.
  The latest site release is `3.9.0.0`
  (2026-12-08, tag `v3.9.0`; D-062 embedded LA batch plot / `U1BP`),
  `UNCAD-Pro-v3.9.0.0.zip` (10,449,337 bytes, SHA-256
  `FCC00D136DD61570B2BB33D71734F4DD6942167A3A99086BDE7BA6A1A1067AFD`),
  published on uncad.aosa.me and verified by anonymous download; the previous
  site release was `3.8.0.17`
  (2026-12-08, tag `v3.8.0.17`; D-061 device-reserve minimum reminder),
  `UNCAD-Pro-v3.8.0.17.zip` (6,618,302 bytes, SHA-256
  `F0BDAB71DC8F15BC919C7D8E0ED35A37B2F604821E051E69F312AE5AB246ACF0`).
  XSTS frame
  details use one row per frame, with separate model and quantity columns for
  all drawn BOQ items and blank cells for missing items. Near-name hints and
  the whole-drawing "not drawn" list are removed.
- Product: `UNCAD`, one distribution with online key validation. The existing
  protocol identifier, bundle slot and `artifacts/Pro` root remain compatible.
- Target host: AutoCAD 2022 / .NET Framework 4.8 / x64.
- Build and package: `build.ps1` and `release.ps1`.
- Detailed engineering rules: `docs/DEVELOPMENT.md`.

This block is the single source of the version/tag/hash status. `AGENTS.md`,
`README.md` and `CLAUDE.md` must link here instead of copying it — the previous
copy in `AGENTS.md` still claimed `3.4.1` while the product was `3.8.0.10`.


## Module Map

| Area | Main entry points | Responsibility |
| --- | --- | --- |
| Fill | `Features/Fill/FillFeature.cs` | U1F/U1U selection, planning, review, and one CAD transaction |
| Work | `Features/Work/`, `Core/Work/`, `Features/Shared/WorkScope.cs` | Current-space machine coverage, duplicate and conflict review, explicit handoff |
| Trace | `Features/Fill/XTraceFeature.cs`, `Core/Trace/`, `Core/Report/TraceExcelReporter.cs` | Read-only evidence, length and workbook changes, checks and filtered reports |
| Search | `Features/Search/`, `Core/Search/`, `Cad/Search/` | Text and list matching, read-only scope, shared view navigation |
| Excel/Core | `Core/Excel/ExcelMachineReader.cs`, `Core/Fill/` | U_ workbook parsing, BOQ matching, fill planning and diffing |
| QuickLine | `Features/Unl/`, `Core/QuickLine/`, `Cad/QuickLine/` | U1L/U1LX line creation, graph traversal, millimeter labels, and route connectivity (open polylines from U1R/Xauto hops enter the scan as single segments, D-054) |
| Marking | `Features/Unq/`, `Features/Conduit/`, `Features/Unr/`, `Features/Hose/` | U1Q1/U1Q2/U1Q4, U1C, U1R annotations, and the U1B hose outline (`Core/Geometry/HoseOutlinePlanner` + `Cad/HoseCadService`) |
| Layout | `Features/XLayout/`, `Core/Dwg/` | XLAYOUT arrangement, duplicate markers, and Xmerge |
| Statistics | `Features/Stat/`, `Features/Unadd/`, `Core/Stat/` | XSTS and legacy UNADD reports |
| Export/Submit | `Features/DwgExport/`, `Features/Submit/` | U1DWG and U1S outputs; `Core/Submission/OutputLayout` owns folder layout and write-occupancy precheck |
| PDF export | `Features/PdfExport/` | U1PDF reviews pages and plots locally by machine, as a single combined file or per frame (D-068) |
| Batch plot | `Features/BatchPlot/`, `src/UNCAD.BatchPlot/`, `vendor/la-batchplot/` | U1BP: embedded LA batch plot (MIT, D-062) — frame library / rectangle scan / single-frame plot; PDF/PNG/JPG/DWF output and DWG split; compatibility `ZBP_*` commands stay registered but are gated and undocumented |
| Host/Settings | `Infra/`, `Cad/`, `UI/` | registration, settings, licensing, dialogs, and AutoCAD adapters |

## Command Map

The authoritative IDs are in `src/UNCAD/Infra/CommandIds.cs`; the user-facing
descriptions are in `src/UNCAD/Infra/CommandHelpCatalog.cs`.

| Command family | Commands |
| --- | --- |
| Fill and output | `U1F`, `U1U`, `U1S`, `U1D`/`U1DWG`, `U1PDF` (grouped colour PDFs), `U1BP` (embedded LA batch plot, D-062), `U1SET`, `U1DATA` |
| Drawing helpers | `U1L`, `U1LX`, `U1UL` (millimetre-label alignment), `U13D`, `U1DT`, `U1C`/`U1C20`/`U1C25`/`U1C38`/`U1C51`, `U1R`, `U1B` (hose), `U1Q1`, `U1Q2`, `U1Q4` |
| Project tools | `Xauto`, `XLAYOUT`, `XSTS`, `Xmerge`, `U1HELP`, `U1A` |
| Review and navigation | `XWORK`, `XTRACE`, `XDIFF`, `XCHECK`, `XSEARCH` |
| Online account | `UNC_LOGIN` (WebView2 login; account + single-device online) |
| Compatibility aliases | `UNL`, `UNLX`, `UNR`, `UNQ1`, `UNQ2`, `UNQ4`, `UNADD` |

## Main Data Flows

```text
U1F/U1U
  select frames -> read CAD facts -> query manually refreshed SQLite snapshot
  -> plan BOQ rows -> user review/compare -> one transaction -> verify output

U1SET / U1DATA refresh
  selected local/UNC workbook -> parse unified U_ rows -> SQLite snapshot
  (commands query this snapshot; they do not re-read the source workbook)

U1F/U1U/U1S/U1DWG output gate
  before any CAD/BOQ write, check every circuit of each selected machine against
  the selection (UNC_FILL_REQUIRE_ALL_CIRCUITS) -> U1S aborts with the missing
  circuit list. U1DWG (D-047) includes all verified machines on confirmation
  and allows explicit opt-in for incomplete machines. U1U/U1F (D-034,
  D-044) keep updating the selected frames and only skip that machine's BOQ,
  and U1U adds a confirmation GUI (D-048) to force BOQ generation for
  incomplete machines from the circuits actually drawn
  -> the drawing is refreshed either way. An empty BOQ target list does not
  require an output folder. Clearing occupied rows in batch U1U requires
  separate acknowledgement in the review window.

U1L/U1LX
  select or create lines -> build endpoint graph -> read/write millimeter labels

U13D
  select multiple complete frames -> collect each frame's U1L routes and U1Q
  bridge metadata -> align frames by workbook downstream axis -> synchronously
  build a read-only WPF Viewport3D scene with route/bridge meters and diagnostics

U1PDF
  select frames -> resolve machine/circuit identity (same resolver as U1F/U1U)
  -> per frame: plot the frame window with the built-in engine (DWG To PDF.pc3,
  A3, colours preserved) -> verify %PDF- + %%EOF -> write one PDF per circuit under <root>\<machine>\
  (the plot engine writes to the layout's own plot settings, then the user's
  settings are restored field by field; no third-party batch-plot plugin)

XLAYOUT/XSTS
  collect frame regions -> resolve machine identity -> pair each machine's
  frames with its workbook rows (CircuitMatcher: identity key first, name only
  when unique in the machine, same-name frames without a usable key pending)
  -> arrange or compare. XLAYOUT outlines every confirmed duplicate group
  member in yellow, conflicts in red and pending frames in orange. Red takes
  precedence over orange, then yellow. The surplus count excludes the matched
  member. Only final participants are eligible for marker changes.

U1U route preview (D-058/D-059; read-only, U1F builds none)
  whole-space scan (segments + labels + unbound labels, parallel outputs,
  annotation texts — each once per command) -> per frame: segments whose
  midpoint is inside the boundary -> connectivity (strict 1.0, plus gap
  tolerance only between two labelled segments) -> tray/conduit runs
  (metadata ownership -> red-line pieces -> nearest segment; the annotation
  carries the run total) -> isometric scene from the labelled segments ->
  route ends from the upstream/device blocks (nearest open end) -> hose from
  the Ruanguan block -> floor planes from the workbook floors (own
  elevations), upstream cabinet by 盘柜类型, cross-floor rise check ->
  issues named (unlabelled lines, unbound labels, tolerated gaps, orphan
  runs, missing axis blocks, skipped directions) -> preview model handed to
  the confirmation window (floors + edge axis band + route + cabinet only)
```

## Data Contracts

- Only the unified `U_` columns and ordinary `回路名称` are input fields. A
  circuit row with strikethrough on `回路名称` is excluded.
- Optional `U_批次` and `U_序号` values are retained in the workbook snapshot;
  XSTS presents one batch and one sequence field per machine.
- Workbook refresh is explicit in `U1SET` or `U1DATA`. Both join the same
  in-flight request for a given snapshot key. The U1SET refresh button saves
  the source independently of other edits. The source may be a local/UNC
  file or an HTTP/HTTPS URL (download-only, D-041). Drawing commands
  never touch the network and nothing is uploaded — account/licence validation
  is the only other network feature.
- Outputs: one folder per machine — `<root>\<machine>\` holds that
  machine's BOQ, DWG and PDF together (D-042; no drawing-name or kind layer).
  (default root `Documents\UNCAD输出`).
  Occupied files are detected before the CAD transaction, never after.
- Every command writes one local operation record (JSONL, `%APPDATA%\UNCAD\history`),
  and file logs rotate per day; U1SET → 日志与记录 shows them.
- Config sharing is Base64 JSON limited to shareable `ConfigKeys`; licence,
  clock watermark, update-memory and recent-catalog keys are excluded.
- Parsed machine rows and refresh metadata live in the per-user SQLite snapshot;
  the last successful snapshot remains live until a later refresh succeeds.
- `frameinfo_json` stores machine ID, device/upstream identity, last update,
  cable reserve breakdown and replacement/change history. `meta` also carries
  `filledUtc` (latest U1F, the creation time) and `lastCommand` (D-057); the
  circuit identity key is derived from the stored plaintext, never persisted.
  The drawing-info table's six columns are filled from the U1SET templates
  (`UNC_FILL_INFO_*`, empty = leave the cell untouched). It is written to the
  frame block's own `FRAMEINFO` attribute (D-040); the standalone
  `frameinfo_json` block and legacy inline attributes stay as read-only legacy
  sources. Schema v2 is the
  nested `identity/upstream/downstream/cable/substitutions/drawing/meta/changes` document;
  history is capped and the payload has a hard length limit, so a write never
  persists truncated/invalid JSON. Legacy v1 payloads remain readable for
  migration. It is preferred over guessing from labels. `substitutions[]`
  (D-060) stores the fixed-catalog substitute the user confirmed for a row
  the planner produced as unmatched, for every category except the bus plug
  box (which keeps its dedicated `cable.busPlugBoxCode` field and stricter
  D-015 restore): category + the unmatched
  row's original name/description → code. U1U (single-frame and batch)
  restores them from the frame's own record before any picker opens and
  names what it reused; a changed spec, another machine's/circuit's record,
  or a code that no longer resolves to that category is asked again, never
  guessed. U1F is redefine mode and starts from an empty list. Likewise a
  hose diameter the user typed in U1F (`drawing.hoseDiameter`) is reused by
  U1U when the cable has no hose-diameter mapping (the map always wins).
- Old frames and `xframe`/`xframe_v2` are supported. `XFrameTemplate.dwg`
  contains `FRAME_20261119`; legacy frames, including `FRAME_20261102`, migrate
  on the next U1F/U1U write. Matching attribute values are preserved, new
  attributes are added, and attributes absent from the new definition are
  removed. The single-line `INFO2` attribute shows bridge and rigid-conduit
  models in millimetres, separated by a space (for example,
  `镀锌穿线管38mm 4000mm`); multiple lengths use
  `2000 +2500 = 4500mm`. Hose remains in its independent Ruanguan block.
  U1U preserves only unknown bridge/conduit measurements and removes stale hose
  entries. BOQ and statistics report units are unchanged.
- U1F/U1U cable total = measured + panel/box reserve (I-Line 3400 盘内 /
  socket panel 1000 盘内 / busbar box 500 箱内) + device reserve + owner reserve
  (3000 default, U1SET editable). Device reserve is entered in the review GUI,
  written to `frameinfo_json`, and prefilled later. Copied frames do not
  inherit the source machine's device reserve: the copied FRAMEINFO record is
  rejected by frame handle, and the copied CABLE_INFO text is then also
  excluded from reserve recovery (2026-11-06). Since 3.2.0.4 U1F is always a
  full redefine (D-052 appendix 7): the previous record, CABLE_INFO recovery
  and the copied-source prefill never run on U1F, and the sole horizontal
  `0mm` marker is absorbed unconditionally. CABLE_INFO uses millimetres only,
  writes every detail as value（label）, ends with =totalmm, and omits the
  redundant `电缆` prefix before the model; old prefixed values remain readable.
- Current CABLE_INFO output prefixes the displayed model with `电缆 ` as of
  patch .9; historical prefixed and unprefixed values remain readable.
- Existing socket quantities are preserved; an absent socket row may add one.
- U1LX values are display/annotation data only until the deferred decision is
  revisited.
- Governed layers (D-054, 3.3.0; hose added 3.3.3): `U_CABLE` (U1L lines + mm
  labels, colour 7), `U_TRAY` (U1Q output, colour 1), `U_CONDUIT` (U1C output,
  colour 4), `U_HOSE` (U1B output, colour 3 green). New U1L/U1LX output lands
  on `U_CABLE`; U1B output (outline/leader/label) lands on `U_HOSE` with
  `KIND="U1B"` metadata; U1U/U1F correct misplaced plugin entities inside the
  existing write transaction (`UNC_FILL_LAYER_GOVERNOR`, default on) and
  report counts. KIND on parallel annotations decides tray vs conduit vs
  hose; unknown or metadata-less outputs are never moved (no guessing). U1B
  label text follows the Ruanguan hose format and deliberately joins no
  statistics sum (hose metres still come from Ruanguan blocks only).
  The U1U confirmation windows show a 3D route preview (WPF Viewport3D
  perspective camera since 3.4.0) and a report-only connectivity column (isolated
  segments are named, never a block). Preview and list split 50/50 with a
  draggable GridSplitter (collapsed to zero when no preview). Each segment
  shows its millimetre label in a camera-facing overlay; the ground shows
  a two-way column grid (D-073 plant layout, toggleable, default on) with
  endpoint axis pins (verbatim workbook text). When workbook regions match,
  a single translation places the measured ends inside their respective bays;
  numeric marks increase east and letters increase north. Tray (red dual lines +
  translucent fill, width from the U1Q label, 200 default when unparsed) /
  conduit (cyan dual lines) channel overlays come from
  ParallelAnnotationOwnership host attribution.

## Performance Rules

- Read configuration and workbook snapshots once per command.
- Keep expensive scans in the relevant frame/connected component.
- Use one transaction for a logical CAD update and avoid opening UI dialogs in
  per-frame loops.
- XLAYOUT retains former row labels and reuses explicitly managed labels
  when the row returns (D-066). Preserve nonparticipants' labels and markers.

## Navigation

- Architecture, modules and shared-capability ownership: `docs/ARCHITECTURE.md`
- Engineering rules: `docs/DEVELOPMENT.md`
- Product decisions: `docs/DECISIONS.md`
- Deferred/intentional behavior: `docs/KNOWN-ISSUES.md`
- Release steps: `docs/RELEASE-RUNBOOK.md`
- Historical release notes (1.x / 2.x archive): `docs/releases/`
- Focused file list: `scripts/context.ps1`
