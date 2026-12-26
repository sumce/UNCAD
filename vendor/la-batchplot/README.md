# LA 批量打印（vendored）

Vendored from <https://github.com/Edwardhehe/batchPrintZWCAD> at commit
`225e699c3c2d8feb1099222b390938e7a50e2944` (tag `v1.15.14`, 2026-12-05), MIT.

This folder is the **AutoCAD (net48, AutoCAD 2015–2024)** flavour of the
upstream product, embedded into UNCAD Pro as the batch-print module
(`U1BP`, D-062). Only the files needed by `src/UNCAD.BatchPlot` are kept:

- `src/Common` — platform-neutral UI, models, geometry, paper/plotting services
- `src/AutoCAD` — AutoCAD adapter (`AUTOCAD` define), plotter installer
- `src/PianNoCN` — PIA/PC3/PC5 parsing library (vendored project)
- `resources/acad/Plotters` — bundled PIA2/PIA3 plotter templates (deployed to
  AutoCAD's plotter folder by `AcadPlotterInstaller` at startup)
- `LICENSE` — upstream MIT license; keep it in sync with any redistribution

Upstream folders not vendored: `src/ZWCAD*`, `src/BatchPlotter*`,
`src/AcadBatchPlot*` project files, `installer*`, `scripts`, `tests`, `docs`.

## Local modifications (keep this list current)

- `src/Common/Services/Plotting/PdfRasterExport.cs` exposes the existing
  plugin-local PDFium loader for U1PDF page checks.

- `src/Common/Infrastructure/BatchPlotHost.cs` (new): UNCAD host detection,
  license gate (`EnsureAllowed`), and the "hosted by UNCAD" switches that keep
  the upstream autoload/menu installers from running inside the UNCAD bundle.
- `src/Common/Commands/BatchPlotCommands.cs`, `SignatureCommands.cs`,
  `ThreePointCommands.cs`, `RectangleBatchVerifyCommands.cs`,
  `RectangleScanProfileCommands.cs`: every `[CommandMethod]` entry calls
  `BatchPlotHost.EnsureAllowed(...)`; hosted mode replaces the upstream
  autoload/ribbon-install commands with an explanatory message.
- `src/Common/Commands/BatchPlotCommands.cs` `Initialize()`: skips
  `CadMenuInstaller.Install()` and PGP alias restore when hosted by UNCAD
  (UNCAD's bundle and Ribbon own startup).

- UNCAD 4.0.1 stages plotted pages, merged PDFs and raster images before
  replacing the destination. The single-page dialog confirms replacement
  and the rectangle panel resolves collisions against final destinations.
- The modeless panels reserve one preview at a time. Preview and directory
  insertion verify the original document. Scan verification uses an isolated
  database. Text updates verify the original block, owner and text, and
  advance the scan baseline after the write transaction commits.
- Signature imports and slot capture honor cancellation. Signature images
  live in the user data directory with compatibility reads for archived
  installations. The manual shortcut dialog previews PGP conflicts, protects
  the first backup and refuses malformed management blocks.

Do not rename namespaces or the project layout without updating every
`#if AUTOCAD` / partial-class assumption; upstream code is kept close to the
tag to make future upstream merges cheap.
