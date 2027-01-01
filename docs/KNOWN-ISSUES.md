# Known Issues And Scope

Keep this list short. An item belongs here only when it is active, intentionally
deferred, or important for support diagnosis.

## Deferred

- U1LX-entered distances are not part of U1U/U1F statistics. This is an
  explicit scope decision, not an accidental omission.
- Xauto pairs labels geometrically by proximity: a horizontal millimetre text
  in the D-043 reserve-marker form (`^\d+0mm$`) that sits near a cable segment
  can be taken as that segment's U1L label and moved with it by a re-layout.
  Since 3.8.0.16 the hop relink no longer writes a `UNCAD_U1LX` association
  onto such a text — that promotion made the D-043 reader skip the marker
  forever (field report: "Xauto 之后横着的毫米标识别不到（设备预留）"). The
  pairing itself is not filtered: excluding the reserve-marker shape would
  also drop legitimate horizontal U1L labels of legacy drawings, so that
  filtering stays deferred.

## Intentional Behavior

- XSTS frame details use one row per physical frame, with machine ID, circuit
  and current frame handle, then separate model/quantity pairs for cable,
  tray, hose and conduit. Other drawn items add pairs; absent items stay blank.
  Original item numbers, names, features, units, quantities and codes remain
  in UI tooltips and Excel comments. No item is filtered out by category or
  catalog code. Empty or unreadable frames retain a row; duplicates stay separate.
  Near-name hints and the whole-drawing "not drawn" list were removed at the
  user's request on 2026-11-19, including their extra scan and analysis.
- XLAYOUT can still place a managed machine-ID label beside an unmarked one.
  Legacy and manual text has no reliable ownership and is retained (D-066).
- Same-name circuits of one machine (D-056, D-057) are only paired with their
  workbook rows by the identity key. A frame of such a machine that has no
  recorded upstream number (frame older than the v2 record, or a copied frame
  whose source JSON was rejected) is reported as pending (待确认) by XSTS,
  XLAYOUT and the whole-machine gate. It does not count as a verified pair.
  Resolve the identity in U1F/U1U before submitting a complete BOQ. A forced
  DWG export includes the selected geometry and leaves the identity pending.
  U1PDF lists the skipped frame and reason in its result window.
- Route recognition (D-058) is read-only and reports instead of guessing: only
  segments with a millimetre label join by the gap tolerance; a tray/conduit
  text without ownership metadata binds to one nearest labelled segment (that
  segment only) and is reported as a proximity binding; a labelled tray output
  whose host line is gone is reported as orphan, not attached; the preview's
  hose is schematic (it continues the last segment from the device end) and
  writes nothing. U1UL can also align legacy text that meets the position
  and angle tests described below. It never creates a new association.
- Shared trays (text carrying `共用`, e.g. `共用桥架200*100 3000mm`) are
  deliberately left alone (user, 2026-11-25: "共用桥架不用管"). The
  single-line annotation rule of 3.8.0.3 skips them: a metadata-owned shared
  tray keeps its pre-3.8.0.3 behaviour — the run length is not read (the
  summary counts it as 未标长度) and the width falls back to the 200 mm
  default. Do not "fix" this without a new instruction; a unit test locks it.
- BOQ files written before 3.6.0 may hold one merged column for a machine's
  same-name circuits. The first 3.6.0 write renames that column to the first
  circuit (`回路名（上游 X）`) and rewrites its quantities from that frame; run
  U1F/U1U (or U1S) on all same-name circuits of the machine once so the other
  circuit gets its own column.
- U1F/U1U do not write automatic upstream connection geometry to the drawing.
  The U1U 3D preview may show a schematic cabinet connection from its inferred
  upstream endpoint; that line exists only inside the read-only preview.
- A missing online license response fails closed (no offline grace path); the
  customer can enter a new authorization code in the login dialog.
- HTTP/HTTPS machine-workbook sources are download-only (D-041). U1DATA and
  the explicit U1SET refresh share an in-progress task for the same source.
  The U1SET button saves the source immediately. Other edits remain pending
  until the user saves settings. Drawing commands never access the network.
- The whole-machine circuit gate: U1S aborts with the missing circuit list
  when a machine's circuits are not all drawn (D-033). U1DWG (D-047) is
  per machine. Verified machines are always included on confirmation. The
  user can opt in to incomplete machines or cancel the entire batch.
  Since D-044, U1F/U1U
  keep updating the selected frames and only skip that machine's BOQ, and
  since D-048 U1U shows a confirmation window where incomplete machines can be
  force-given a partial BOQ (drawn circuits only). Disable
  `UNC_FILL_REQUIRE_ALL_CIRCUITS` in U1SET if a project really needs partial
  output everywhere.
- A Base64 config share code never contains licence/account values, so a shared
  profile does not transfer authorization.
- Legacy parallel-annotation outputs (U1Q/U1C generated before the metadata
  era, pre-D-018/D-050) carry no `UNCAD_PARALLEL` metadata. They are plain
  offset lines and cannot be distinguished from hand-drawn cable lines without
  guessing from colour/text — which D-054 forbids. Consequences on such
  drawings: the scanner treats those offset lines as cable segments, so the
  layer governor (3.3.0+) moves them to `U_CABLE` (colour unchanged), they
  join connectivity reporting, and re-running U1Q/U1C on the base line cannot
  collect the old curves. Even an exact overlap with a newly generated
  offset does not authorize deleting a hand-drawn curve. Review stale
  curves manually. D-018 still covers equivalent legacy text at the same anchor.
- Without a machine snapshot (no machine source configured, or no successful
  refresh yet), the whole-machine circuit gate for U1S/U1DWG cannot know the
  expected circuit set. Both commands report the skipped check as 未校验.
  D-073 blocks U1S output until this process has explicitly refreshed the
  configured source and the operator has reviewed the batch. The same
  prerequisite applies to automatic BOQ output even with coverage disabled.

## Support Notes

- The old XFRAME self-test assertion about deleting an existing BOQ table
  was retired in [the XFRAME fixture update](archive/XFRAME-SELFTEST.md). Migration
  preserves user tables. Use the bundled template for repeatable CAD tests.

- 3.0.0.13–3.0.0.16, U1F on a copied frame with a **different** machine
  picked: the source machine's device reserve leaked into the new machine
  (review-window prefill from the copied CABLE_INFO hint, or the whole
  record on moved-rebind frames), so the cable formula included e.g.
  "3000（设备内）" from a machine that was never on this frame. Fixed in
  3.0.0.17 (machine-redefine guard). Redo U1F on the affected frames,
  picking the intended machine — the reserve now starts from 0.
- 3.0.0.13–3.0.0.15, batch U1U: when *every* selected machine failed the
  whole-machine circuit gate and none was force-generated, the command ended
  with a false "BOQ 输出失败，请重跑 U1S" error dialog. The drawings were
  updated correctly and no BOQ files were touched — rerunning U1S was never
  the right advice (its circuit gate would abort). Fixed in 3.0.0.16 (the
  BOQ stage is skipped entirely, matching single-frame behavior). No drawing
  repair is needed.
- 3.0.0.9–3.0.0.13: on any frame detected as a copy (foreign JSON rejected),
  the freshly written CABLE_INFO/CONDUIT_INFO was wiped by the cleanup step
  that ran *after* the write — the frame's cable info ended up empty even
  with measured labels. Fixed in 3.0.0.14 (clear-before-write order; the
  same release also stops same-numbered unrelated entities from being
  misread as "source frame still present" in the moved-frame rebind check).
  Redo U1F/U1U on the affected frames to regenerate the info.
- U1PDF always plots with `DWG To PDF.pc3`. If a workstation reports
  "PDF 不带颜色", check for third-party plot devices (e.g. `M_PDF.PC3`) or a
  non-colour plot style table; the built-in exporter asserts colour in
  `UNCAD_U1PDF_SELFTEST`.
- Outputs from the pre-2.10.0 flat layout stay in their old folder; moving them
  into the new layout is manual (see [2.10.0 release notes](releases/RELEASE-2.10.0.md)).

## Xauto Scope Limits (3.2.0)

The next bullets describe the **3.2.0** limits. For later work apply D-053
(including the 2026-12-04 frameless selection amendment) and D-054. Open
holed polylines now enter the scan as single chords. Components containing
them are excluded from proportion relay. Do not use the old LINE-only
description below as a cleanup instruction.

- Hopped Polylines (lines a manual U1R already converted) take part in
  neither the proportion relay nor the crossing detection: the scanner
  reads LINE entities only. After a relay their hop positions no longer
  match the moved geometry — erase the old hops and rerun Xauto (it lays
  its own hops at the final crossings).
- Crossing detection covers the U1L lines of the box-selected frames only;
  a line crossing *into* the selection from a frame outside it is not
  examined. Crossings between two selected frames are detected.
- The relay does not de-collide mm labels: densely clamped short segments
  can end up with labels close together; adjust by hand if needed.
- Unconfirmed placeholder labels (trailing 00mm without a completion
  marker) relay by their current drawn length — their mm value is neither
  guessed nor rewritten; run U1LX to confirm them, then rerun Xauto.

## Environment Limits

- U1U route ends come from the upstream/device blocks when those blocks can be
  located (D-058): the end nearest each block is that end; when both ends are
  equally near, or both blocks point at the same end, direction stays
  unresolved and the reason is shown. Only when neither block can be located
  does the workbook-axis rule apply, and then direction is resolved only for
  an unbranched route with exactly two topological endpoints and parseable
  workbook axes whose 4800 mm regions match exactly one endpoint assignment.
  Route-vector angular alignment is not required. Branches, disconnected route
  groups, invalid axes, and zero or multiple region matches leave cabinet and
  endpoint-axis markers hidden and report why; they do not block fill or BOQ
  work.
- U1U preview (D-059) draws the workbook's upstream/device floors only. A frame
  whose workbook floors cannot be read falls back to the U1SET "本层=" line;
  with neither, no floor plane is drawn (the route still shows). Floor
  elevations come from the U1SET level list, unknown floors are extrapolated at
  the 7.8 m floor height — a project with a different floor height must list
  its grounds in U1SET before the cross-floor check (7.6–7.8 m per storey) is
  meaningful. Since 3.8.0.3 the check measures from the upstream floor ground
  to the device end (a socket panel's 1 m above the ground is added; a riser
  end is measured from the riser bottom), and the warning names the two
  level-list entries behind the band. The shipped list encodes one building
  (2F ground 7800, 3F ground 15000, 3F raised floor 15600 — the device stands
  on the raised floor); another storey height is a U1SET edit, not a code
  change. The preview is read-only: it never writes geometry and never
  feeds BOQ or statistics.
- U1U preview floors are wireframe by design: WPF's transparent fill still
  writes depth and hides routes on the far side. Legacy tray/conduit text with
  no ownership metadata is matched to a nearby red line by the text's extents
  (parallel text/line is not required), but the red line must still be within
  600 mm of a parallel labelled cable (≤15°) to resolve a host; otherwise the
  annotation is reported as an orphan. A linear dimension with no real line at
  its witness points is a segment only in the fill/U1U scan; U1LX still needs
  a real Line, polyline (open, or closed-collinear), 3D polyline, or spline.
  Likewise bent-polyline legs (fill/U1U scan only) are identified as
  `handle/seq` in the issue lists; U1LX and U1UL still see the whole polyline
  as one chord, and U1UL does not reposition the labels of its legs.
- U1U preview (3.8.0.5) runs WebView2 + three.js with the WPF renderer as
  fallback. The WebView2 controller can take 6–33 s to become ready on a cold
  profile; the pane shows the WPF scene from the first moment and swaps only
  after the page reports its first frame, so the wait is invisible. If the
  runtime is missing or the controller times out, the pane stays on WPF and
  shows the reason — preview data and BOQ work are unaffected. The page fits
  the camera to the route. For the 3.8.0.8 grid-intersection coordinates and
  density filtering, see D-059. Line labels follow the segment rules below.
- U1U axis grid (3.8.0.4) is pitch-true: one axis number/letter per 4800 mm
  grid line, no interpolation between the endpoint labels. Both route ends are
  placed within half a bay of their own axis lines by splitting the drift. When
  the drawing's plan distance cannot host the workbook axis difference (the
  route is drawn not to scale, or the workbook axis belongs to another face of
  the fab), the grid is anchored at the upstream and the frame reports
  `轴位与图面距离对不上` with the expected bays/distance and the measured span;
  a bay is never stretched to hide the mismatch. Direction resolution itself
  is unchanged (connection blocks first; the fixed-convention axis-region
  match only as the no-block fallback — a sign derived from the geometry
  cannot decide upstream/device).
- "Millimetre label without a segment" still fires for genuine orphans: a
  duplicate label (two texts on one line), a label whose line is inside a block
  or at another elevation, or a label more than 6× its text height from the
  nearest line. On 18 customer drawings (whole-space scan) 83 such labels
  remain after 3.8.0.2, down from 379; they are reported, not guessed. Use the
  read-only `UNCAD_DUMP_HANDLES` command (handles in `UNCAD_DUMP_HANDLES`,
  output path in `UNCAD_DUMP_OUT`) to dump the geometry of a named handle and
  the nearest scanned lines.
- U1U line labels (millimetres, tray/conduit runs, hose) are attached to their
  segment and rotated along it; they deliberately skip collision avoidance, so
  two long labels on short neighbouring segments can overlap when seen
  end-on. They only flip to the other side of the same line, never slide.
- U1UL claims a label by position only inside the tolerance box (along the
  segment, within max(4× text height, 300) off-line, ≤10° skew). A label moved
  farther away is left untouched and counted; if the line was redrawn shorter
  than the label's position, the label is outside the along-range and is not
  claimed either.
- CAD integration tests and real command acceptance require AutoCAD 2022 and
  its .NET assemblies. Core tests should remain runnable without AutoCAD loaded.
- User drawings, customer workbooks, logs, `bin`, `obj`, and `artifacts` are
  local inputs/outputs and are not source-of-truth project files.

## Quarterly Review — Suspended Decisions

Deferred is not rejected. Walk this list roughly once a quarter and either
keep deferring (with the current reason) or open the decision again.

- D-006 (deferred by request): U1LX-entered distances stay out of U1U/U1F
  statistics; do not silently add them to cable, bridge, or conduit totals.
- D-049: number stays reserved for the pending ghost-frame proposal
  (预留号待定；see the D-050 status note in `docs/DECISIONS.md`).
- D-052 appendix: a `lastRun` snapshot JSON expansion (rows added through
  "手动添加" and replacements of already-matched rows surviving the next U1U)
  — still deferred to a separate decision. The other half, full-catalog
  substitution persistence (`substitutions[]` for every category), was
  decided by D-060 (2026-11-29) and is implemented.

## Premise Risk — Batch U1U Chain And FrameRedefineGuard

- `FrameRedefineGuard` runs on the shared fill path but is a no-op for the
  batch U1U chain: the premise is that a U1U machine always comes from the
  frame's own identity, so it can never differ from the recorded machine
  (see `FrameRedefineGuard.Apply` in [FillFeature](../src/UNCAD/Features/Fill/FillFeature.cs)).
- Any future feature that lets batch U1U re-pick machines or renumber them
  breaks that premise and must amend D-052 first; otherwise the
  "source machine's reserve leaks into the new machine" defect fixed in
  3.0.0.17 revives in the batch chain.

## Resolved In 2.3.0

- QuickLine text-only helpers no longer eagerly resolve AutoCAD RX classes.
- Batch U1U no longer opens the comparison dialog twice.
- The U1U comparison window reserves its left selector area before laying out
  the two comparison tables.
