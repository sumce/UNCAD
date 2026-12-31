# Build and dependency baseline

The supported product remains AutoCAD 2022 / .NET Framework 4.8 / x64 (D-062).
The SDK is a build tool, not the runtime installed into AutoCAD.

Issue #22, phase 2. This change adds profile-specific NuGet lock files with
locked restore in CI/release, a generated dependency inventory and CycloneDX
SBOM, verified three.js / LA BatchPlot provenance, and a recorded NuGet audit
run. It does **not** upgrade any package and does **not** adopt Central Package
Management (see below).

## SDK and reference profiles

- `global.json`: minimum stable .NET 10 SDK (10.0.100) with `rollForward: latestMajor`. This allows newer stable SDKs on developer machines (for example a .NET 11 SDK) while hosted CI keeps its setup-dotnet 10.0.x; it is **not** an exact SDK build pin. Install a compatible SDK before running build scripts and keep the language version explicit (see below) so the SDK choice cannot change the compiled language level.
- `Directory.Build.props`: shared AutoCAD API version, path and x64/C# defaults for the named solution projects **and for the `*_wpftmp` temporary projects that WPF XAML compilation generates** (their names do not match the exact project-name conditions, so the suffix is matched explicitly); the preview receives the shared path only. BatchPlot explicitly uses C# 14 (the stable .NET 10 default formerly selected by latest); vendored PianNoCN and standalone tools retain their own framework/language settings.
- Local production / CAD integration: real AutoCAD DLLs with Private=False; Hosted production / CAD integration: Autodesk reference packages with runtime excluded and PrivateAssets=all. AdWindows remains an explicit local-only reference in the two production projects. Unit tests retain copy-local/runtime references and the explicit CopyAutoCadAssemblies target; UI preview remains local-only.
- Docnet.Core declares GeneratePathProperty; the resolved win-x64 pdfium.dll is copied to the plugin output root. Missing payload fails a normal build. The existing bundle/installer allowlist remains authoritative.
- **Central Package Management is not adopted in this change.** A root `Directory.Packages.props` would be discovered by every project under the repository, including vendored PianNoCN, `tools/*` and `demo/*`, which have independent package graphs and are not part of `UNCAD.slnx`. Scoping it to `src/` and `tests/` would add two more build files and still leave the conditional AutoCAD profile, `GeneratePathProperty`, and vendor overrides to express. The resolved graph is already pinned by the committed lock files below, and direct versions remain explicit next to the package that uses them. Revisit CPM only with an explicit rule for the standalone/vendor projects; it is not a prerequisite for reproducible restores.

## NuGet lock files

`Directory.Build.props` sets `RestorePackagesWithLockFile=true` for `UNCAD`,
`UNCAD.BatchPlot`, `UNCAD.Tests` and `UNCAD.CadIntegration`, and selects the
lock file by restore profile because the local real-AutoCAD and hosted
Autodesk-NuGet graphs differ:

| Profile | Command | Lock file |
| --- | --- | --- |
| Hosted (CI/release) | `dotnet restore UNCAD.slnx -p:UseAutoCadNuGet=true` | `packages.hosted.lock.json` in each project |
| Local (real AutoCAD 2022) | `dotnet restore UNCAD.slnx` | `packages.lock.json` in each project |
| Vendored PianNoCN (net45 + netstandard2.0) | either profile | `vendor/la-batchplot/src/PianNoCN/packages.lock.json` |

The hosted lock files contain the AutoCAD.NET / Core / Model 24.1.51000
reference packages; the local lock files do not. Non-AutoCAD direct packages
resolve to the same versions in both profiles. All lock files are real
`dotnet restore --force-evaluate` output (not hand-authored) and are committed;
`.gitignore` does not exclude them. The WPF `*_wpftmp` temporary projects and
the standalone `tools/*` / `demo/*` projects are not covered by these lock
files (the latter are outside `UNCAD.slnx` and keep their own explicit
PackageReferences).

Locked restore is enforced in:

- `.github/workflows/build-hosted.yml` checks the local graph with `dotnet restore UNCAD.slnx --locked-mode`, then restores the hosted graph with `dotnet restore UNCAD.slnx -p:UseAutoCadNuGet=true --locked-mode` for compilation and tests.
- `.github/workflows/release.yml`: `dotnet restore UNCAD.slnx -p:UseAutoCadNuGet=true --locked-mode` before `release.ps1 -PackageOnly -NoRestore`;
- `.github/workflows/tests.yml` (self-hosted real-AutoCAD runner): `dotnet restore UNCAD.slnx --locked-mode` before `ci-local.ps1 -NoRestore`;
- `.github/workflows/architecture-semantic.yml` uses `-p:RestoreLockedMode=true` for the head and for any base revision with a hosted lock.

`build.ps1` / `release.ps1` invoked locally still restore without locked mode,
so a developer who edits a PackageReference can regenerate the lock files; run
the explicit locked restore (or the tests/workflow) before tagging. Dependency
upgrades are expected in a dedicated PR: change the declared version, run
`dotnet restore UNCAD.slnx -p:UseAutoCadNuGet=true --force-evaluate` and
`dotnet restore UNCAD.slnx --force-evaluate`, commit the regenerated lock
files, then run the inventory/scan and the tests. Do not hand-edit lock files
or transitive versions.

## Dependency inventory, SBOM and provenance

`scripts/Get-DependencyInventory.ps1` reads the restored
`obj/project.assets.json` graph and writes to `artifacts/dependencies/`
(git-ignored; uploaded as the `dependency-inventory` artifact by
`build-hosted.yml`):

- `dependency-inventory.json`: resolved NuGet packages (direct/transitive,
  consumers, SHA-512, nuspec licence and repository metadata), native
  win-x64 payloads, Web assets, vendored components, platform dependencies,
  lock-file hashes, vulnerability-scan status and limitations;
- `sbom.cdx.json`: CycloneDX 1.5 SBOM (NuGet components with purl/hashes/licence,
  vendored three.js and LA BatchPlot components, native file components);
- [dependency-inventory.md](../scripts/Get-DependencyInventory.ps1#L862) is the human summary generated in `-OutputDirectory`.
- `vulnerable-packages.json` (only with `-VulnerabilityScan`): raw NuGet output.

```powershell
.\scripts\Get-DependencyInventory.ps1 -VulnerabilityScan -OutputDirectory artifacts/dependencies/hosted
.\scripts\Get-DependencyInventory.ps1 -Profile Local -VulnerabilityScan -OutputDirectory artifacts/dependencies/local
```

The inventory is generated for one restore profile at a time (`Hosted` by
default, `Local` for the AutoCAD installation). Both profiles share the same
assets paths. Use `-NoRestore` only after restoring the same profile. The
script compares package IDs, versions and SHA-512 hashes with the five
active locks, including `UNCAD.BatchPlot` and PianNoCN. It rejects a mismatch
before writing a new SBOM. The `tools/*` and `demo/*` projects are outside
this solution. Bundle membership stays with `build.ps1`, `release.ps1` and
the bundle tests. Licence values come from each package's nuspec and require
separate legal review.

### Vendored three.js (verified)

`docs/three-js-provenance.json` records the verification and is checked by
`DependencyReproducibilityTests`:

- upstream `https://github.com/mrdoob/three.js`, tag `r185`, commit
  `2431a09f46f34c560bc8e44b33be0e567723d5b9`, npm `three@0.185.1` (registry
  `gitHead` matches the tag commit), MIT;
- `three.core.min.js`, `three.module.min.js` and `LICENSE.txt` match upstream
  r185 after LF normalisation; `OrbitControls.js` matches upstream except for
  its import specifier (`'three'` → `'./three.module.min.js'`) so the vendored
  page loads without a bundler;
- the files live in `src/UNCAD/Web/QuickLineOrbit/vendor/three/`, are not
  network-loaded (CSP `default-src 'self'`), and are covered by the bundle
  payload allowlist;
- upgrade policy: replace all four files from one upstream tag, re-run the
  provenance comparison, update the commit/tag/npm version and LF-normalised
  hashes, and verify the preview page and bundle payload in a dedicated
  dependency PR.

### Vendored LA BatchPlot / PianNoCN (verified)

`vendor/la-batchplot` is from `https://github.com/Edwardhehe/batchPrintZWCAD`
at commit `225e699c3c2d8feb1099222b390938e7a50e2944` (tag `v1.15.14`), MIT;
`README.md` and `LICENSE` record this, and the inventory script re-checks both
before generating the SBOM. Plotter templates are part of that payload.

### Native payloads and platform components

- `pdfium.dll` comes from `Docnet.Core` 2.6.0 via the resolved
  `$(PkgDocnet_Core)` path (`GeneratePathProperty`); `CheckPdfiumNativePayload`
  fails a normal build when the win-x64 native file is missing. The inventory
  and `DependencyReproducibilityTests` verify the resolved file is an x64 PE
  DLL.
- `WebView2Loader.dll` (win-x64) is the other native payload copied into the
  plugin output/bundle; the same x64 check applies.
- `winsqlite3.dll` is loaded from Windows (System32) for the machine-data
  snapshot cache and is not redistributed. The WebView2 Runtime is an external
  Evergreen component, not redistributed. Both are recorded as platform
  dependencies in the inventory.

## Direct package inventory (declared versions)

| Package | Version | Consumers / purpose |
|---|---|---|
| AutoCAD.NET, AutoCAD.NET.Core, AutoCAD.NET.Model | 24.1.51000 | Hosted API reference profile; never ship Autodesk reference DLLs in the product |
| Microsoft.Web.WebView2 | 1.0.4191.47 | UNCAD local 3D renderer and login; native WebView2Loader x64, external browser runtime |
| NPOI | 2.5.6 | UNCAD and FixtureSanitizer Excel I/O |
| WPF-UI | 4.0.2 | UNCAD, unit tests, UiDemo |
| Newtonsoft.Json | 13.0.3 | BatchPlot JSON |
| PDFsharp | 1.50.5147 | BatchPlot PDF |
| QRCoder | 1.4.3 | BatchPlot QR generation |
| SharpZipLib | 1.3.3 | BatchPlot and PianNoCN ZIP handling |
| System.Resources.Extensions | 7.0.0 | BatchPlot resource loading |
| Docnet.Core | 2.6.0 | BatchPlot PDF rendering; native pdfium.dll win-x64 |
| Microsoft.NET.Test.Sdk | 17.11.1 | Unit tests only |
| xunit | 2.9.2 | Unit tests only |
| xunit.runner.visualstudio | 2.8.2 | Test discovery/runner only |

The generated `dependency-inventory.json` lists every direct and transitive
package with the resolved version and licence; this table stays a short map of
declared direct dependencies, not a resolved SBOM. The bundle also contains
transitive assemblies (e.g. BouncyCastle, System.Memory, System.Buffers,
System.Numerics.Vectors, System.Runtime.CompilerServices.Unsafe); `build.ps1`
and `installer.ps1` own the exact payload allowlist.

## NuGet vulnerability scan

NuGet audit (`dotnet list UNCAD.slnx package --vulnerable --include-transitive`)
ran on 2026-12-16 against `https://api.nuget.org/v3/index.json` and the local
SDK fallback folder. It reported zero vulnerable packages in the hosted
profile (35 resolved packages, 17 direct) and local profile (32 resolved
packages, 14 direct).

The raw output and scan status are recorded in
`artifacts/dependencies/vulnerable-packages.json` and in the inventory's
`vulnerabilityScan` object. `build-hosted.yml` runs the same scan as a
best-effort part of the inventory step; if the network/source fails, the
inventory records `performed=true, success=false` with the error and does not
claim an absence of vulnerabilities. This audit covers NuGet packages only
(direct and transitive); it does not scan the native payloads, Web assets,
vendored source (three.js, LA BatchPlot) or the AutoCAD runtime. A clean result
is a point-in-time audit against the configured sources, not proof that no
vulnerability exists.

## Verification

Run on Windows from the repository root with a compatible SDK:

```powershell
dotnet --version
dotnet restore UNCAD.slnx -p:UseAutoCadNuGet=true --locked-mode
dotnet build UNCAD.slnx -c Release --no-restore -p:UseAutoCadNuGet=true
dotnet test tests/UNCAD.Tests/UNCAD.Tests.csproj -c Release --no-build -p:UseAutoCadNuGet=true --filter "FullyQualifiedName~DependencyReproducibilityTests|FullyQualifiedName~DependencyBundleLoadingTests"
.\scripts\Get-DependencyInventory.ps1 -NoRestore -VulnerabilityScan
```

Then repeat without `UseAutoCadNuGet` on the real AutoCAD 2022 runner
(`dotnet restore UNCAD.slnx --locked-mode`, build/test and local inventory).
Check both production outputs exclude Autodesk DLLs and verify the native
payload is x64. Build the standalone demo projects. Before publishing, run
the complete release gate.

## Local verification on 2026-12-16

With SDK 11.0.100 on top of `47a1336`, both profiles passed locked restore and
Release builds. The two reference-only test tiers passed (see
`docs/HOSTED-TESTS.md`), as did all 2198 tests in the local Debug run. Both
demo projects built successfully. The inventory verified the x64 pdfium and
WebView2Loader DLLs, the four vendored three.js hashes and the LA BatchPlot
metadata. The local profile included no AutoCAD NuGet packages.

The inventory does not provide licence approval, native/Web/vendored CVE
scans or SBOM signing. The standalone tools and demo projects retain their
own package declarations. CPM remains deferred.
