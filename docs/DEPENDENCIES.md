# Build and dependency baseline

The supported product remains AutoCAD 2022 / .NET Framework 4.8 / x64 (D-062).
The SDK is a build tool, not the runtime installed into AutoCAD.

## SDK and reference profiles

- `global.json`: minimum stable .NET 10 SDK (10.0.100) with `rollForward: latestMajor`. This allows newer stable SDKs on developer machines (for example a .NET 11 SDK) while hosted CI keeps its setup-dotnet 10.0.x; it is **not** an exact SDK build pin. Install a compatible SDK before running build scripts and keep the language version explicit (see below) so the SDK choice cannot change the compiled language level.
- `Directory.Build.props`: shared AutoCAD API version, path and x64/C# defaults for the named solution projects **and for the `*_wpftmp` temporary projects that WPF XAML compilation generates** (their names do not match the exact project-name conditions, so the suffix is matched explicitly); the preview receives the shared path only. BatchPlot explicitly uses C# 14 (the stable .NET 10 default formerly selected by latest); vendored PianNoCN and standalone tools retain their own framework/language settings.
- Local production / CAD integration: real AutoCAD DLLs with Private=False; Hosted production / CAD integration: Autodesk reference packages with runtime excluded and PrivateAssets=all. AdWindows remains an explicit local-only reference in the two production projects. Unit tests retain copy-local/runtime references and the explicit CopyAutoCadAssemblies target; UI preview remains local-only.
- Docnet.Core declares GeneratePathProperty; the resolved win-x64 pdfium.dll is copied to the plugin output root. Missing payload fails a normal build. The existing bundle/installer allowlist remains authoritative.

## Direct package inventory (declared versions, not a resolved SBOM)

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

Vendored sources/assets:
- LA BatchPlot / PianNoCN: upstream Edwardhehe/batchPrintZWCAD v1.15.14, commit `225e699c3c2d8feb1099222b390938e7a50e2944`, MIT; see vendor/la-batchplot/README.md and LICENSE. Plotters templates are part of that payload.
- three.js and OrbitControls: shipped under src/UNCAD/Web/QuickLineOrbit/vendor/three with MIT license. Exact upstream commit/revision must be recorded after provenance verification; do not guess it.
- SQLite and other platform-provided native components must be inventoried separately from NuGet packages; see #23.

The bundle also contains transitive assemblies (e.g. BouncyCastle, System.Memory, System.Buffers, System.Numerics.Vectors, System.Runtime.CompilerServices.Unsafe); build.ps1 and installer.ps1 own the exact payload allowlist. This document does not assert resolved versions, complete license compliance, or absence of vulnerabilities.

## Verification and next phase of #22

Run on Windows from the repository root with a compatible SDK:

```powershell
dotnet --version
dotnet restore UNCAD.slnx -p:UseAutoCadNuGet=true
dotnet build UNCAD.slnx -c Release --no-restore -p:UseAutoCadNuGet=true
dotnet test UNCAD.slnx -c Release --no-build -p:UseAutoCadNuGet=true --filter FullyQualifiedName~DependencyBundleLoadingTests
dotnet list UNCAD.slnx package --include-transitive
dotnet list UNCAD.slnx package --vulnerable --include-transitive
```

Repeat restore/build/test without UseAutoCadNuGet on the real AutoCAD 2022 runner (restore again before switching profile; use separate clean worktrees where possible). Build the standalone demo projects, run the complete release gate, verify the package allowlist and load in AutoCAD. Check both production outputs exclude Autodesk DLLs and the native payload is x64.

Central Package Management and lock files are deliberately deferred until real restore results are available: first capture each conditional graph (local vs Hosted, plus multi-target PianNoCN), then use profile-specific lock paths or an equivalent validated strategy and commit actual generated files. Enable locked restore in CI/release only after both graphs pass. Evaluate central versions in a separate change, with explicit vendor overrides if required. Do not hand-author transitive versions or hashes. Generate and retain an SBOM and dependency-scan results from a verified release build; review all dependency licenses and upstream provenance before any package upgrade. No packages are upgraded by this phase.
