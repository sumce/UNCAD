using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using NPOI.SS.UserModel;
using NPOI.XSSF.UserModel;
using UNCAD.Core.Excel;
using UNCAD.Core.Fill;
using UNCAD.Core.Stat;
using UNCAD.Core.Submission;
using UNCAD.Core.Text;
using UNCAD.Features.PdfExport;
using Xunit;

namespace UNCAD.Tests
{
    /// <summary>
    /// Issue #33: synthetic golden fixture library (tests/Fixtures/Golden) with
    /// per-circuit reconciliation of identity, BOQ materials, cable length/reserve,
    /// DATA row fields, output manifest and whole-machine coverage, plus a real
    /// BOQ_Template write/read-back round trip and mutation checks proving the
    /// reconciliation fails on an injected deviation, missing circuit or wrong identity.
    ///
    /// Fixture facts (measured lengths, reserves) are the synthetic "CAD facts" a
    /// frame would provide; workbook rows come from the committed ledger. Pure Core
    /// + file I/O only (no AutoCAD host): real DWG recognition/migration/write paths
    /// stay in the AutoCAD Core Console self-tests (UNCAD_XFRAME_SELFTEST,
    /// UNCAD_MIGRATION_SELFTEST, UNCAD_U1DWG_SELFTEST, UNCAD_U1PDF_SELFTEST).
    /// </summary>
    public sealed class GoldenFixtureTests
    {
        private static readonly string GoldenRoot = Path.Combine(
            AppDomain.CurrentDomain.BaseDirectory, "Fixtures", "Golden");
        private static readonly string WorkbookPath = Path.Combine(
            GoldenRoot, "workbooks", "machine-ledger.xlsx");
        private static readonly string LibraryPath = Path.Combine(
            GoldenRoot, "golden-library.json");
        private static readonly string BoqTemplatePath = Path.Combine(
            AppDomain.CurrentDomain.BaseDirectory, "Fixtures", "BOQ_Template.xlsx");
        private static readonly DateTime GoldenNowUtc =
            new DateTime(2026, 9, 3, 6, 0, 0, DateTimeKind.Utc);

        private static readonly string[] RequiredScenarios =
        {
            "standard-machine", "multi-floor", "same-name-circuits",
            "copied-frame-rebound", "copied-stale-identity", "ambiguous-label",
            "missing-circuit", "reserve-and-minimum", "old-frame-v1",
            "repeated-u1u", "manual-table", "batch"
        };

        [Fact]
        public void GoldenWorkbook_IsSyntheticAndParsesExpectedRows()
        {
            GoldenLibraryDto library = LoadLibrary();
            Assert.True(File.Exists(WorkbookPath), "缺少 Golden 工作簿: " + WorkbookPath);
            List<MachineRow> rows = ExcelMachineReader.ReadRows(WorkbookPath);
            GoldenWorkbookExpectationDto expectation = library.WorkbookExpectation;

            Assert.Equal(expectation.ParsedRowCount, rows.Count);
            foreach (string excluded in expectation.ExcludedStrikethroughCircuits)
                Assert.DoesNotContain(rows, row => string.Equals(row.CircuitName,
                    excluded, StringComparison.Ordinal));
            // Synthetic namespace only: no customer machine IDs can slip into the fixture.
            Assert.All(rows, row => Assert.Matches(@"^G-[A-Z]+$", row.MachineId));
            Assert.All(rows, row => Assert.DoesNotContain("C-STRUCK", row.CircuitName));

            var expectedTriples = expectation.Rows
                .Select(row => CircuitId(row.MachineId, row.CircuitName, row.UpstreamNumber))
                .ToList();
            var actualTriples = rows
                .Select(row => CircuitId(row.MachineId, row.CircuitName, row.Fr))
                .ToList();
            Assert.Equal(expectedTriples, actualTriples);

            foreach (KeyValuePair<string, int> pair in expectation.MachineRowCounts)
                Assert.Equal(pair.Value, rows.Count(row =>
                    string.Equals(row.MachineId, pair.Key, StringComparison.Ordinal)));

            // Identity keys are unique per row and deterministic across reads.
            List<string> keys = rows.Select(CircuitIdentityKey.Of).ToList();
            Assert.Equal(rows.Count, keys.Distinct(StringComparer.Ordinal).Count());
            Assert.Equal(keys, ExcelMachineReader.ReadRows(WorkbookPath)
                .Select(CircuitIdentityKey.Of).ToList());
        }

        [Fact]
        public void GoldenLibrary_CoversRequiredScenarios()
        {
            GoldenLibraryDto library = LoadLibrary();
            var ids = new HashSet<string>(library.Scenarios.Select(s => s.Id), StringComparer.Ordinal);
            foreach (string required in RequiredScenarios)
                Assert.True(ids.Contains(required), "Golden 场景库缺少: " + required);
            Assert.All(library.Scenarios, scenario =>
            {
                Assert.False(string.IsNullOrWhiteSpace(scenario.Title),
                    scenario.Id + " 缺少说明");
                Assert.NotEmpty(scenario.Circuits);
            });
            // Each scenario must exercise at least one contract beyond the baseline.
            Assert.Contains(library.Scenarios, s => s.LegacyFrame != null);
            Assert.Contains(library.Scenarios, s => s.RecordUpdate != null);
            Assert.Contains(library.Scenarios, s => s.TableDiff != null);
            Assert.Contains(library.Scenarios, s => s.ExpectedOutputs != null
                && s.ExpectedOutputs.Any(p => p.EndsWith(".pdf", StringComparison.Ordinal)));
        }

        [Fact]
        public void GoldenScenarios_ReconcilePerCircuit()
        {
            GoldenLibraryDto library = LoadLibrary();
            Assert.True(File.Exists(BoqTemplatePath), "缺少 BOQ 模板: " + BoqTemplatePath);
            string root = TempRoot("reconcile");
            var failures = new List<string>();
            try
            {
                foreach (GoldenScenarioDto scenario in library.Scenarios)
                {
                    GoldenOutcome outcome = RunScenario(scenario, root);
                    List<string> diffs = CompareScenario(scenario, outcome);
                    diffs.AddRange(outcome.ContractDiffs);
                    diffs.AddRange(outcome.ReadbackDiffs);
                    if (diffs.Count > 0)
                        failures.Add("[" + scenario.Id + "]\n  - "
                            + string.Join("\n  - ", diffs));
                }
            }
            finally
            {
                Cleanup(root);
            }
            Assert.True(failures.Count == 0,
                "Golden 对账失败:\n" + string.Join("\n\n", failures));
        }

        [Fact]
        public void GoldenRun_RepeatingTheSameInputsIsStable()
        {
            GoldenLibraryDto library = LoadLibrary();
            var scenarios = library.Scenarios.Where(s =>
                s.Id == "standard-machine" || s.Id == "same-name-circuits"
                || s.Id == "batch").ToList();
            Assert.Equal(3, scenarios.Count);
            string rootA = TempRoot("determinism_a");
            string rootB = TempRoot("determinism_b");
            try
            {
                foreach (GoldenScenarioDto scenario in scenarios)
                {
                    string first = SerializeOutcome(RunScenario(scenario, rootA));
                    string second = SerializeOutcome(RunScenario(scenario, rootB));
                    Assert.Equal(first, second);
                }
            }
            finally
            {
                Cleanup(rootA);
                Cleanup(rootB);
            }
        }

        [Fact]
        public void GoldenMutations_AreDetectedByReconciliation()
        {
            GoldenLibraryDto library = LoadLibrary();
            GoldenScenarioDto scenario = library.Scenarios.Single(s =>
                s.Id == "standard-machine");
            string root = TempRoot("mutations");
            try
            {
                GoldenOutcome baseline = RunScenario(scenario, root);
                Assert.Empty(CompareScenario(scenario, baseline));

                // 1) Quantity deviation (cable 20.9 -> 21.9 m).
                GoldenOutcome quantity = Clone(baseline);
                quantity.Circuits.Single(c => c.CircuitName == "C-01 主电源")
                    .Boq.Single(row => row.Code == "1.2").Quantity = "21.9";
                List<string> diffs = CompareScenario(scenario, quantity);
                Assert.Contains(diffs, d => d.Contains("C-01 主电源")
                    && d.Contains("1.2") && d.Contains("21.9"));

                // 2) Wrong unit.
                GoldenOutcome unit = Clone(baseline);
                unit.Circuits.Single(c => c.CircuitName == "C-02 插座箱")
                    .Boq.Single(row => row.Code == "8.3").Unit = "套";
                diffs = CompareScenario(scenario, unit);
                Assert.Contains(diffs, d => d.Contains("C-02 插座箱")
                    && d.Contains("unit"));

                // 3) Missing circuit.
                GoldenOutcome missing = Clone(baseline);
                missing.Circuits.RemoveAll(c => c.CircuitName == "C-03 母线回路");
                diffs = CompareScenario(scenario, missing);
                Assert.Contains(diffs, d => d.Contains("缺少回路")
                    && d.Contains("C-03 母线回路"));

                // 4) Wrong identity: the frame/persisted key points at another upstream.
                GoldenOutcome identity = Clone(baseline);
                CircuitOutcome first = identity.Circuits.Single(c =>
                    c.CircuitName == "C-01 主电源");
                first.CircuitKey = CircuitIdentityKey.Of("G-STD", "C-01 主电源",
                    "WRONG-UPSTREAM");
                diffs = CompareScenario(scenario, identity);
                Assert.Contains(diffs, d => d.Contains("C-01 主电源")
                    && d.Contains("身份键"));

                // 5) Missing output manifest entry (PDF).
                GoldenOutcome output = Clone(baseline);
                output.Outputs.Remove("G-STD/G-STD_C-01 主电源.pdf");
                diffs = CompareScenario(scenario, output);
                Assert.Contains(diffs, d => d.Contains("输出")
                    && d.Contains("G-STD_C-01 主电源.pdf"));

                // 6) DATA row drift (cable length written to DATA differs from BOQ/plan).
                GoldenOutcome data = Clone(baseline);
                data.Circuits.Single(c => c.CircuitName == "C-01 主电源")
                    .Data.CableMeters = "99.9";
                diffs = CompareScenario(scenario, data);
                Assert.Contains(diffs, d => d.Contains("C-01 主电源")
                    && d.Contains("cableMeters"));

                // 7) Wrong device label (same-name column/PDF identity).
                GoldenOutcome label = Clone(baseline);
                label.Circuits.Single(c => c.CircuitName == "C-01 主电源")
                    .DeviceLabel = "C-01 主电源（上游 错）";
                diffs = CompareScenario(scenario, label);
                Assert.Contains(diffs, d => d.Contains("C-01 主电源")
                    && d.Contains("设备列名"));

                // 8) Whole-machine status flipped to complete.
                GoldenOutcome status = Clone(baseline);
                status.Status["G-STD"].Complete = false;
                diffs = CompareScenario(scenario, status);
                Assert.Contains(diffs, d => d.Contains("G-STD") && d.Contains("complete"));
            }
            finally
            {
                Cleanup(root);
            }
        }

        [Fact]
        public void GoldenSameName_KeepsSeparateColumnsAndPdfNames()
        {
            GoldenLibraryDto library = LoadLibrary();
            GoldenScenarioDto scenario = library.Scenarios.Single(s =>
                s.Id == "same-name-circuits");
            string root = TempRoot("same_name");
            try
            {
                GoldenOutcome outcome = RunScenario(scenario, root);
                Assert.Empty(CompareScenario(scenario, outcome));
                string[] labels = outcome.Circuits.Select(c => c.DeviceLabel).ToArray();
                Assert.Equal(new[]
                {
                    "AC Rack（上游 3N-11B1A-PP-02）",
                    "AC Rack（上游 3N-31D2A-PP-03）",
                    "LP"
                }, labels);

                List<string> pdfs = outcome.Outputs
                    .Where(p => p.EndsWith(".pdf", StringComparison.Ordinal))
                    .OrderBy(p => p, StringComparer.Ordinal).ToList();
                Assert.Equal(new[]
                {
                    "G-SAME/G-SAME_AC Rack_3N-11B1A-PP-02.pdf",
                    "G-SAME/G-SAME_AC Rack_3N-31D2A-PP-03.pdf",
                    "G-SAME/G-SAME_LP.pdf"
                }, pdfs);
                // Each PDF name is unique and under the machine folder (D-042/D-057).
                Assert.Equal(pdfs.Count, pdfs.Distinct(StringComparer.OrdinalIgnoreCase).Count());
                Assert.All(pdfs, p => Assert.True(p.StartsWith("G-SAME/",
                    StringComparison.Ordinal), "PDF 必须落在机台文件夹: " + p));

                // BOQ round trip keeps each same-name circuit in its own column.
                string boqPath = Path.Combine(root, "same-name-circuits", "G-SAME",
                    "[BOQ]G-SAME.xlsx");
                Assert.True(File.Exists(boqPath));
                ReadBackBoq(scenario, "G-SAME", boqPath, outcome.ReadbackDiffs);
                Assert.Empty(outcome.ReadbackDiffs);
            }
            finally
            {
                Cleanup(root);
            }
        }

        [Fact]
        public void GoldenAmbiguousSameName_IsPendingAndNeverCountedAsCovered()
        {
            GoldenLibraryDto library = LoadLibrary();
            GoldenScenarioDto scenario = library.Scenarios.Single(s =>
                s.Id == "ambiguous-label");
            string root = TempRoot("ambiguous");
            try
            {
                GoldenOutcome outcome = RunScenario(scenario, root);
                Assert.Empty(CompareScenario(scenario, outcome));
                StatusActual status = outcome.Status["G-SAME"];
                Assert.False(status.Complete);
                Assert.Equal(1, status.UnresolvedCount);
                Assert.Equal(1, status.Provisional);
                Assert.Equal(1, status.PairsByKey);
                Assert.Equal("LP", outcome.Circuits.Single(c =>
                    c.CircuitName == "LP").DeviceLabel);
                // The pending AC Rack frame must not be silently exported as a PDF.
                Assert.DoesNotContain(outcome.Outputs,
                    p => p.EndsWith(".pdf", StringComparison.Ordinal)
                        && p.IndexOf("AC Rack", StringComparison.Ordinal) >= 0);
            }
            finally
            {
                Cleanup(root);
            }
        }

        private static GoldenLibraryDto LoadLibrary()
        {
            var serializer = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            return serializer.Deserialize<GoldenLibraryDto>(
                File.ReadAllText(LibraryPath, Encoding.UTF8));
        }

        // ---------------------------------------------------------------- scenario run

        private static GoldenOutcome RunScenario(GoldenScenarioDto scenario, string root)
        {
            string scenarioRoot = Path.Combine(root, scenario.Id ?? "unnamed");
            var outcome = new GoldenOutcome { ScenarioId = scenario.Id ?? "" };
            List<MachineRow> rows = ExcelMachineReader.ReadRows(WorkbookPath);
            GoldenConfigDto config = scenario.Config ?? new GoldenConfigDto
            {
                OwnerReserveMillimeters = CableReservePolicy.DefaultOwnerReserveMillimeters,
                FlexibleConduitMeters = FillPlanningOptions.DefaultFlexibleConduitMeters
            };
            var planning = FillPlanningOptions.Create(config.FlexibleConduitMeters, false);
            var autoFill = FillAutoFillOptions.Default;
            BoqCatalogIndex catalog = ListItemReader.EmbeddedCatalogIndex;
            var selections = new Dictionary<string, List<TableFillRow>>(StringComparer.Ordinal);
            var records = new List<SubmissionRecord>();

            foreach (GoldenCircuitDto circuit in scenario.Circuits
                ?? new List<GoldenCircuitDto>())
            {
                string id = CircuitId(circuit.MachineId, circuit.CircuitName,
                    circuit.UpstreamNumber);
                MachineRow row = rows.FirstOrDefault(candidate =>
                    string.Equals(candidate.MachineId, circuit.MachineId, StringComparison.Ordinal)
                    && string.Equals(candidate.CircuitName, circuit.CircuitName,
                        StringComparison.Ordinal)
                    && string.Equals(candidate.Fr, circuit.UpstreamNumber,
                        StringComparison.Ordinal));
                if (row == null)
                {
                    outcome.MissingWorkbookRows.Add(id);
                    continue;
                }

                GoldenFactsDto facts = circuit.Facts ?? new GoldenFactsDto();
                CableStatResult stat = BuildStat(facts);
                CableReserveInfo reserve = CableReservePolicy.Apply(stat, row.Next,
                    facts.DeviceReserveMillimeters, config.OwnerReserveMillimeters);
                List<TableFillRow> planned = TableFillPlanner.Build(row, catalog, stat,
                    planning, autoFill);
                FillReviewData review = FillReviewData.Create(row, planned, planning,
                    null, autoFill);
                List<TableFillRow> selected = review.SelectedRows();
                selections[id] = selected;

                DrawingInfoContext infoContext = DrawingInfoContext.ForRun(row, null,
                    "U1F", GoldenNowUtc);
                IReadOnlyList<string> drawingInfo = DrawingInfoTemplateRenderer.Render(
                    DrawingInfoTemplates.Default, infoContext);
                var actual = new CircuitOutcome
                {
                    Id = id,
                    MachineId = row.MachineId,
                    CircuitName = row.CircuitName,
                    UpstreamNumber = row.Fr,
                    CircuitKey = CircuitIdentityKey.Of(row),
                    DeviceLabel = "",
                    Cable = new CableActual
                    {
                        MeasuredMeters = reserve.MeasuredMeters,
                        PanelReserveMillimeters = reserve.PanelReserveMillimeters,
                        PanelReserveLabel = reserve.PanelReserveLabel,
                        DeviceReserveMillimeters = reserve.DeviceReserveMillimeters,
                        OwnerReserveMillimeters = reserve.OwnerReserveMillimeters,
                        TotalMeters = TextFormatter.FormatNum(reserve.TotalMeters)
                    },
                    DeviceReserveReminder = DeviceReserveMinimum.BuildReminder(
                        facts.DeviceReserveMillimeters).Length > 0,
                    DrawingFloor = drawingInfo[1],
                    DrawingDate = drawingInfo[4],
                    UnmatchedPlannedRows = planned.Count(item => !item.CatalogMatched),
                    Boq = selected.Select(item => new BoqRowActual
                    {
                        Category = item.Category.ToString(),
                        Code = item.Code ?? "",
                        Name = item.Name ?? "",
                        Unit = item.Unit ?? "",
                        Quantity = item.Quantity ?? "",
                        Description = item.Description ?? "",
                        CatalogMatched = item.CatalogMatched
                    }).ToList()
                };
                outcome.Circuits.Add(actual);
                outcome.PlannedRows.AddRange(planned);

                string cableQuantity = selected.FirstOrDefault(item =>
                    item.Category == TableFillCategory.Cable
                    || string.Equals(item.Code, "8.5", StringComparison.Ordinal))
                    ?.Quantity ?? "";
                records.Add(new SubmissionRecord
                {
                    MachineId = row.MachineId,
                    DeviceName = row.CircuitName,
                    CircuitKey = actual.CircuitKey,
                    PanelType = "未指定",
                    OriginalCable = review.OriginalCableModel,
                    Cable = review.BoqCableModel,
                    CableMeters = cableQuantity,
                    ReferenceCableMeters = row.CableLength ?? "",
                    Diameter = review.Machine?.Dia ?? "",
                    FlexibleConduitMeters = selected.FirstOrDefault(item =>
                        item.Category == TableFillCategory.FlexibleConduit)?.Quantity ?? "",
                    UpstreamAxis = row.UpstreamAxis ?? "",
                    DownstreamAxis = row.DownstreamAxis ?? "",
                    Materials = selected.Select(item => new SubmissionMaterial
                    {
                        Code = item.Code ?? "",
                        Name = item.Name ?? "",
                        Description = item.Description ?? "",
                        Unit = item.Unit ?? "",
                        Quantity = item.Quantity ?? ""
                    }).ToList()
                });
            }

            BoqDeviceLabels.Apply(records, rows);
            outcome.Records = records;
            var recordByKey = new Dictionary<string, SubmissionRecord>(
                StringComparer.Ordinal);
            foreach (SubmissionRecord record in records)
            {
                string key = CircuitIdentityKey.Of(record.MachineId, record.DeviceName,
                    record.UpstreamId);
                if (!recordByKey.ContainsKey(key)) recordByKey[key] = record;
            }
            foreach (CircuitOutcome actual in outcome.Circuits)
            {
                if (!recordByKey.TryGetValue(actual.CircuitKey, out SubmissionRecord record))
                {
                    outcome.ContractDiffs.Add("对账记录缺失: " + actual.Id);
                    continue;
                }
                actual.DeviceLabel = record.DeviceLabel ?? "";
                actual.Data = new DataActual
                {
                    Cable = record.Cable ?? "",
                    CableMeters = record.CableMeters ?? "",
                    Diameter = record.Diameter ?? "",
                    FlexibleConduitMeters = record.FlexibleConduitMeters ?? "",
                    MaterialCount = record.Materials?.Count ?? 0,
                    UpstreamAxis = record.UpstreamAxis ?? "",
                    DownstreamAxis = record.DownstreamAxis ?? "",
                    UpstreamId = record.UpstreamId ?? "",
                    ReferenceCableMeters = record.ReferenceCableMeters ?? ""
                };
            }

            // Whole-machine coverage / pairing (same matcher as XSTS / XLAYOUT / gate).
            var machineIds = scenario.MachineIds
                ?? (scenario.Circuits ?? new List<GoldenCircuitDto>())
                    .Select(c => c.MachineId).Distinct(StringComparer.Ordinal).ToList();
            foreach (string machineId in machineIds)
            {
                List<CircuitSelection> baseline = rows
                    .Where(row => string.Equals(row.MachineId, machineId,
                        StringComparison.Ordinal))
                    .Select(CircuitSelection.Of).ToList();
                List<CircuitSelection> drawn = (scenario.Frames
                        ?? new List<GoldenFrameDto>())
                    .Where(frame => string.Equals(frame.MachineId, machineId,
                        StringComparison.Ordinal))
                    .Select(frame => new CircuitSelection
                    {
                        MachineId = frame.MachineId,
                        CircuitName = frame.CircuitName,
                        UpstreamId = frame.UpstreamNumber ?? "",
                        CircuitKey = FrameKey(frame),
                        Handle = frame.Handle ?? ""
                    }).ToList();
                CircuitMatchResult match = CircuitMatcher.Pair(machineId, baseline,
                    drawn, true);
                outcome.Status[machineId] = new StatusActual
                {
                    Complete = match.Complete,
                    PairsByKey = match.Pairs.Count(pair => pair.ByKey),
                    PairsByName = match.Pairs.Count(pair => !pair.ByKey),
                    MissingCount = CircuitMatchText.MissingCount(match),
                    UnresolvedCount = match.Unresolved.Count,
                    Provisional = match.ProvisionalCount,
                    DuplicateCount = match.Duplicates.Count,
                    ExtraCount = match.Extra.Count,
                    CertainMissing = match.CertainMissing
                        .Select(item => item.CircuitName)
                        .OrderBy(name => name, StringComparer.Ordinal).ToList()
                };
            }

            outcome.Outputs = BuildOutputs(scenario, rows, scenarioRoot);

            if (scenario.LegacyFrame != null)
                CheckLegacyFrame(scenario, rows, outcome);
            if (scenario.RecordUpdate != null)
                CheckRecordUpdate(scenario, rows, outcome);
            if (scenario.TableDiff != null)
                CheckTableDiff(scenario, selections, outcome);

            if (scenario.WriteOutputs)
                WriteAndReadOutputs(scenario, scenarioRoot, outcome, rows);

            return outcome;
        }

        private static CableStatResult BuildStat(GoldenFactsDto facts)
        {
            var stat = new CableStatResult { CableSum = facts.MeasuredCableMeters };
            foreach (GoldenBridgeFactDto bridge in facts.Bridges
                ?? new List<GoldenBridgeFactDto>())
            {
                var item = new BridgeStat { Spec = bridge.Spec, MmPerGrid = 1000d };
                item.Grids.Add(bridge.TotalMeters);
                stat.Bridges.Add(item);
            }
            foreach (GoldenConduitFactDto conduit in facts.Conduits
                ?? new List<GoldenConduitFactDto>())
            {
                var item = new ConduitStat { Spec = conduit.Spec };
                item.LengthsMm.Add(conduit.TotalMeters * 1000d);
                stat.Conduits.Add(item);
            }
            return stat;
        }

        private static string FrameKey(GoldenFrameDto frame)
        {
            if (frame.NoKey) return "";
            string upstream = frame.KeyUpstream ?? frame.UpstreamNumber ?? "";
            return CircuitIdentityKey.Of(frame.MachineId, frame.CircuitName, upstream);
        }

        private static List<string> BuildOutputs(GoldenScenarioDto scenario,
            List<MachineRow> rows, string scenarioRoot)
        {
            var outputs = new List<string>();
            string fullRoot = Path.GetFullPath(scenarioRoot)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            foreach (string machine in scenario.MachineIds ?? new List<string>())
            {
                if (!scenario.WriteOutputs) continue;
                outputs.Add(Relative(fullRoot, OutputLayout.ComposeBoqPath(scenarioRoot, machine)));
                outputs.Add(Relative(fullRoot, OutputLayout.ComposeDwgPath(scenarioRoot, machine)));
            }
            foreach (GoldenFrameDto frame in scenario.Frames
                ?? new List<GoldenFrameDto>())
            {
                string key = FrameKey(frame);
                bool sameName = rows.Count(row =>
                    string.Equals(row.MachineId, frame.MachineId, StringComparison.Ordinal)
                    && string.Equals(row.CircuitName, frame.CircuitName,
                        StringComparison.Ordinal)) > 1;
                bool identifiable = sameName
                    ? rows.Any(row => string.Equals(row.MachineId, frame.MachineId,
                            StringComparison.Ordinal)
                        && string.Equals(CircuitIdentityKey.Of(row), key,
                            StringComparison.Ordinal))
                    : rows.Any(row => string.Equals(row.MachineId, frame.MachineId,
                            StringComparison.Ordinal)
                        && string.Equals(row.CircuitName, frame.CircuitName,
                            StringComparison.Ordinal));
                if (!identifiable) continue;   // pending/ambiguous frame: U1PDF skips it
                string upstream = sameName
                    ? CircuitIdentityKey.UpstreamDisplay(frame.UpstreamNumber ?? "") : null;
                string fileName = PdfExportNaming.BuildFileName(frame.MachineId,
                    frame.CircuitName, upstream);
                outputs.Add(Relative(fullRoot,
                    OutputLayout.ComposePdfPath(scenarioRoot, frame.MachineId, fileName)));
            }
            return outputs;
        }

        private static void WriteAndReadOutputs(GoldenScenarioDto scenario,
            string scenarioRoot, GoldenOutcome outcome, List<MachineRow> rows)
        {
            foreach (IGrouping<string, SubmissionRecord> group in outcome.Records
                .GroupBy(record => record.MachineId, StringComparer.OrdinalIgnoreCase))
            {
                string target = OutputLayout.ComposeBoqPath(scenarioRoot, group.Key);
                Directory.CreateDirectory(Path.GetDirectoryName(target) ?? ".");
                BoqWorkbookWriter.Write(target, BoqTemplatePath, group.ToList(), false);
                if (!File.Exists(target))
                {
                    outcome.ReadbackDiffs.Add("BOQ 文件未生成: " + target);
                    continue;
                }
                outcome.WrittenFiles.Add(target);
                ReadBackBoq(scenario, group.Key, target, outcome.ReadbackDiffs);
            }
        }

        private static void ReadBackBoq(GoldenScenarioDto scenario, string machine,
            string path, List<string> diffs)
        {
            List<GoldenCircuitDto> expectedCircuits = (scenario.Circuits
                    ?? new List<GoldenCircuitDto>())
                .Where(circuit => string.Equals(circuit.MachineId, machine,
                    StringComparison.Ordinal)).ToList();
            try
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                    FileShare.Read))
                {
                    var workbook = new XSSFWorkbook(stream);
                    try
                    {
                    ISheet sheet = workbook.GetSheet("Sheet1") ?? workbook.GetSheetAt(0);
                    var columns = new Dictionary<string, int>(StringComparer.Ordinal);
                    IRow names = sheet.GetRow(4);
                    for (int column = 11; names != null && column < names.LastCellNum;
                        column++)
                    {
                        string label = CellText(names.GetCell(column));
                        if (label.Length > 0) columns[label] = column;
                    }
                    var itemRows = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                    for (int index = 0; index <= sheet.LastRowNum; index++)
                    {
                        string code = CellText(sheet.GetRow(index)?.GetCell(0));
                        if (Regex.IsMatch(code, @"^\d+\.\d+$")) itemRows[code] = index;
                    }
                    var expectedLabels = new HashSet<string>(StringComparer.Ordinal);
                    foreach (GoldenCircuitDto circuit in expectedCircuits)
                    {
                        string label = circuit.Expected?.DeviceLabel ?? "";
                        expectedLabels.Add(label);
                        if (!columns.TryGetValue(label, out int column))
                        {
                            diffs.Add("BOQ 缺少设备列 \"" + label + "\"（实际列: "
                                + string.Join(", ", columns.Keys) + "）");
                            continue;
                        }
                        foreach (GoldenBoqExpectationDto boq in circuit.Expected.Boq
                            ?? new List<GoldenBoqExpectationDto>())
                        {
                            if (!itemRows.TryGetValue(boq.Code, out int rowIndex))
                            {
                                diffs.Add("BOQ 模板缺少项目编码 " + boq.Code);
                                continue;
                            }
                            string actual = NumberText(
                                sheet.GetRow(rowIndex)?.GetCell(column));
                            if (!SameNumber(actual, boq.Quantity))
                                diffs.Add("BOQ 列 \"" + label + "\" 编码 " + boq.Code
                                    + " 工程量期望 " + boq.Quantity + " 实际 \"" + actual + "\"");
                        }
                    }
                    foreach (string actualLabel in columns.Keys)
                        if (!expectedLabels.Contains(actualLabel))
                            diffs.Add("BOQ 出现计划外设备列 \"" + actualLabel + "\"");

                    ISheet data = workbook.GetSheet("DATA");
                    if (data == null)
                    {
                        diffs.Add("BOQ 工作簿缺少 DATA 工作表");
                        return;
                    }
                    var dataRows = new Dictionary<string, IRow>(StringComparer.Ordinal);
                    for (int index = 1; index <= data.LastRowNum; index++)
                    {
                        IRow row = data.GetRow(index);
                        if (row == null) continue;
                        string id = CircuitId(CellText(row.GetCell(1)),
                            CellText(row.GetCell(2)), CellText(row.GetCell(15)));
                        if (id.Length > 0) dataRows[id] = row;
                    }
                    foreach (GoldenCircuitDto circuit in expectedCircuits)
                    {
                        string id = CircuitId(circuit.MachineId, circuit.CircuitName,
                            circuit.UpstreamNumber);
                        GoldenDataExpectationDto expected = circuit.Expected?.Data;
                        if (expected == null) continue;
                        if (!dataRows.TryGetValue(id, out IRow row))
                        {
                            diffs.Add("DATA 缺少回路行 " + id);
                            continue;
                        }
                        CompareDataText(diffs, id, "cable", expected.Cable,
                            CellText(row.GetCell(4)));
                        CompareDataNumber(diffs, id, "cableMeters", expected.CableMeters,
                            row.GetCell(5));
                        CompareDataText(diffs, id, "diameter", expected.Diameter,
                            CellText(row.GetCell(6)));
                        CompareDataNumber(diffs, id, "flexibleMeters",
                            expected.FlexibleMeters, row.GetCell(7));
                        CompareDataNumber(diffs, id, "materialCount",
                            expected.MaterialCount.ToString(CultureInfo.InvariantCulture),
                            row.GetCell(14));
                        CompareDataText(diffs, id, "upstreamAxis", expected.UpstreamAxis,
                            CellText(row.GetCell(12)));
                        CompareDataText(diffs, id, "downstreamAxis",
                            expected.DownstreamAxis, CellText(row.GetCell(13)));
                        CompareDataText(diffs, id, "upstreamId", expected.UpstreamId,
                            CellText(row.GetCell(15)));
                        CompareDataNumber(diffs, id, "referenceCableMeters",
                            expected.ReferenceCableMeters, row.GetCell(16));
                    }
                    if (dataRows.Count != expectedCircuits.Count)
                        diffs.Add("DATA 行数期望 " + expectedCircuits.Count + " 实际 "
                            + dataRows.Count);
                    }
                    finally
                    {
                        workbook.Close();
                    }
                }
            }
            catch (Exception ex)
            {
                diffs.Add("读取 BOQ 工作簿失败: " + ex.Message);
            }
        }

        private static void CheckLegacyFrame(GoldenScenarioDto scenario,
            List<MachineRow> rows, GoldenOutcome outcome)
        {
            GoldenLegacyFrameDto legacy = scenario.LegacyFrame;
            GoldenLegacyExpectationDto expected = legacy.Expected;
            FrameInfoJsonRecord record = FrameInfoJsonCodec.Parse(legacy.V1Json);
            string context = "legacyFrame";
            if (record == null)
            {
                outcome.ContractDiffs.Add(context + ": v1 JSON 无法解析");
                return;
            }
            CompareText(outcome.ContractDiffs, context, "schemaVersion",
                expected.SchemaVersion, record.SchemaVersion);
            CompareText(outcome.ContractDiffs, context, "machineId",
                expected.MachineId, record.MachineId);
            CompareText(outcome.ContractDiffs, context, "deviceName",
                expected.DeviceName, record.DeviceName);
            CompareText(outcome.ContractDiffs, context, "fr", expected.Fr, record.Fr);
            CompareText(outcome.ContractDiffs, context, "region",
                expected.Region, record.Region);
            CompareText(outcome.ContractDiffs, context, "originalCableModel",
                expected.OriginalCableModel, record.OriginalCableModel);
            CompareText(outcome.ContractDiffs, context, "boqCableModel",
                expected.BoqCableModel, record.BoqCableModel);
            CompareText(outcome.ContractDiffs, context, "measuredCableM",
                expected.MeasuredCableM, record.MeasuredCableM);
            CompareText(outcome.ContractDiffs, context, "panelReserveMm",
                expected.PanelReserveMm, record.PanelReserveMm);
            CompareText(outcome.ContractDiffs, context, "deviceReserveMm",
                expected.DeviceReserveMm, record.DeviceReserveMm);
            CompareText(outcome.ContractDiffs, context, "totalCableM",
                expected.TotalCableM, record.TotalCableM);
            CompareText(outcome.ContractDiffs, context, "hoseDiameter",
                expected.HoseDiameter, record.HoseDiameter);

            // The legacy record's identity key must equal the workbook row's key.
            MachineRow row = rows.FirstOrDefault(candidate =>
                string.Equals(candidate.MachineId, expected.MachineId,
                    StringComparison.Ordinal)
                && string.Equals(candidate.CircuitName, expected.DeviceName,
                    StringComparison.Ordinal)
                && string.Equals(candidate.Fr, expected.Fr, StringComparison.Ordinal));
            if (row == null)
                outcome.ContractDiffs.Add(context + ": 台账中没有对应回路行");
            else
                CompareText(outcome.ContractDiffs, context, "circuitKey",
                    CircuitIdentityKey.Of(row), record.CircuitKey);

            // Serialize/parse keeps the identity (v2 write path round trip).
            FrameInfoJsonRecord round = FrameInfoJsonCodec.Parse(
                FrameInfoJsonCodec.Serialize(record));
            if (round == null)
            {
                outcome.ContractDiffs.Add(context + ": v2 序列化后无法回读");
                return;
            }
            CompareText(outcome.ContractDiffs, context + "-roundtrip", "schemaVersion",
                "2", round.SchemaVersion);
            CompareText(outcome.ContractDiffs, context + "-roundtrip", "circuitKey",
                record.CircuitKey, round.CircuitKey);
            CompareText(outcome.ContractDiffs, context + "-roundtrip", "totalCableM",
                expected.TotalCableM, round.TotalCableM);
        }

        private static void CheckRecordUpdate(GoldenScenarioDto scenario,
            List<MachineRow> rows, GoldenOutcome outcome)
        {
            GoldenRecordUpdateDto update = scenario.RecordUpdate;
            GoldenCircuitDto circuit = scenario.Circuits[0];
            MachineRow row = rows.FirstOrDefault(candidate =>
                string.Equals(candidate.MachineId, circuit.MachineId,
                    StringComparison.Ordinal)
                && string.Equals(candidate.CircuitName, circuit.CircuitName,
                    StringComparison.Ordinal)
                && string.Equals(candidate.Fr, circuit.UpstreamNumber,
                    StringComparison.Ordinal));
            const string context = "recordUpdate";
            if (row == null)
            {
                outcome.ContractDiffs.Add(context + ": 台账中没有对应回路行");
                return;
            }
            GoldenPreviousRecordDto previousDto = update.Previous;
            var previous = new FrameInfoJsonRecord
            {
                MachineId = previousDto.MachineId,
                DeviceName = previousDto.DeviceName,
                Region = previousDto.Region,
                OriginalCableModel = previousDto.OriginalCableModel,
                BoqCableModel = previousDto.BoqCableModel,
                Fr = previousDto.Fr,
                Detail = previousDto.Detail,
                Seq = previousDto.Seq,
                HoseDiameter = previousDto.HoseDiameter,
                Next = previousDto.Next,
                UpstreamAxis = previousDto.UpstreamAxis,
                DownstreamAxis = previousDto.DownstreamAxis,
                DeviceFloor = previousDto.DeviceFloor,
                PanelFloor = previousDto.PanelFloor,
                FacilitySwitch = previousDto.FacilitySwitch,
                LastModifiedUtc = previousDto.LastModifiedUtc,
                LastModifiedUser = previousDto.LastModifiedUser,
                FilledUtc = previousDto.FilledUtc,
                LastCommand = previousDto.LastCommand,
                FrameHandle = previousDto.FrameHandle,
                MeasuredCableM = previousDto.MeasuredCableM,
                PanelReserveMm = previousDto.PanelReserveMm,
                DeviceReserveMm = previousDto.DeviceReserveMm,
                TotalCableM = previousDto.TotalCableM,
                Substitutions = (previousDto.Substitutions
                        ?? new List<GoldenPreviousSubstitutionDto>())
                    .Select(item => new FrameInfoJsonSubstitution
                    {
                        Category = item.Category,
                        Source = item.Source,
                        Code = item.Code
                    }).ToList()
            };
            GoldenFactsDto facts = circuit.Facts ?? new GoldenFactsDto();
            CableStatResult stat = BuildStat(facts);
            GoldenConfigDto config = scenario.Config ?? new GoldenConfigDto
            {
                OwnerReserveMillimeters = 3000,
                FlexibleConduitMeters = 1.5
            };
            CableReserveInfo reserve = CableReservePolicy.Apply(stat, row.Next,
                facts.DeviceReserveMillimeters, config.OwnerReserveMillimeters);
            DateTime utcNow = DateTime.Parse(update.UtcNow, CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind).ToUniversalTime();
            FrameInfoJsonRecord updated = FrameInfoJsonRecordUpdater.Update(previous,
                row, null, update.Command, utcNow, update.User, reserve);

            GoldenUpdatedRecordExpectationDto expected = update.Expected;
            CompareText(outcome.ContractDiffs, context, "schemaVersion",
                expected.SchemaVersion, updated.SchemaVersion);
            CompareText(outcome.ContractDiffs, context, "machineId",
                expected.MachineId, updated.MachineId);
            CompareText(outcome.ContractDiffs, context, "deviceName",
                expected.DeviceName, updated.DeviceName);
            CompareText(outcome.ContractDiffs, context, "fr", expected.Fr, updated.Fr);
            CompareText(outcome.ContractDiffs, context, "filledUtc",
                expected.FilledUtc, updated.FilledUtc);
            CompareText(outcome.ContractDiffs, context, "lastCommand",
                expected.LastCommand, updated.LastCommand);
            CompareText(outcome.ContractDiffs, context, "lastModifiedUtc",
                expected.LastModifiedUtc, updated.LastModifiedUtc);
            CompareText(outcome.ContractDiffs, context, "lastModifiedUser",
                expected.LastModifiedUser, updated.LastModifiedUser);
            CompareText(outcome.ContractDiffs, context, "measuredCableM",
                expected.MeasuredCableM, updated.MeasuredCableM);
            CompareText(outcome.ContractDiffs, context, "panelReserveMm",
                expected.PanelReserveMm, updated.PanelReserveMm);
            CompareText(outcome.ContractDiffs, context, "deviceReserveMm",
                expected.DeviceReserveMm, updated.DeviceReserveMm);
            CompareText(outcome.ContractDiffs, context, "totalCableM",
                expected.TotalCableM, updated.TotalCableM);
            CompareInt(outcome.ContractDiffs, context, "substitutionCount",
                expected.SubstitutionCount, updated.Substitutions?.Count ?? 0);
            CompareText(outcome.ContractDiffs, context, "substitutionCode",
                expected.SubstitutionCode,
                updated.Substitutions?.FirstOrDefault()?.Code ?? "");

            List<GoldenChangeExpectationDto> expectedChanges = update.ExpectedChanges
                ?? new List<GoldenChangeExpectationDto>();
            CompareInt(outcome.ContractDiffs, context, "changeCount",
                expectedChanges.Count, updated.Changes?.Count ?? 0);
            foreach (GoldenChangeExpectationDto expectedChange in expectedChanges)
            {
                FrameInfoJsonChange change = (updated.Changes
                        ?? new List<FrameInfoJsonChange>())
                    .FirstOrDefault(item => string.Equals(item.Field,
                        expectedChange.Field, StringComparison.Ordinal));
                if (change == null)
                {
                    outcome.ContractDiffs.Add(context + ": 变更历史缺少字段 "
                        + expectedChange.Field);
                    continue;
                }
                CompareText(outcome.ContractDiffs, context + ".change." + expectedChange.Field,
                    "before", expectedChange.Before, change.Before);
                CompareText(outcome.ContractDiffs, context + ".change." + expectedChange.Field,
                    "after", expectedChange.After, change.After);
                CompareText(outcome.ContractDiffs, context + ".change." + expectedChange.Field,
                    "command", expectedChange.Command, change.Command);
            }

            // Repeated U1U keeps the creation stamp and identity.
            FrameInfoJsonRecord again = FrameInfoJsonRecordUpdater.Update(updated, row,
                null, "U1U", utcNow.AddHours(1), update.User, reserve);
            CompareText(outcome.ContractDiffs, context + ".repeat", "filledUtc",
                expected.FilledUtc, again.FilledUtc);
            CompareText(outcome.ContractDiffs, context + ".repeat", "circuitKey",
                updated.CircuitKey, again.CircuitKey);
        }

        private static void CheckTableDiff(GoldenScenarioDto scenario,
            Dictionary<string, List<TableFillRow>> selections, GoldenOutcome outcome)
        {
            GoldenTableDiffDto tableDiff = scenario.TableDiff;
            GoldenCircuitDto circuit = scenario.Circuits[0];
            string id = CircuitId(circuit.MachineId, circuit.CircuitName,
                circuit.UpstreamNumber);
            if (!selections.TryGetValue(id, out List<TableFillRow> planned))
            {
                outcome.ContractDiffs.Add("tableDiff: 回路未规划: " + id);
                return;
            }
            List<TableFillRow> existing = (tableDiff.Existing
                    ?? new List<GoldenExistingRowDto>())
                .Select(item => new TableFillRow
                {
                    Name = item.Name,
                    Unit = item.Unit,
                    Quantity = item.Quantity,
                    Code = item.Code
                }).ToList();
            List<FillRowDiff> diffs = FillRowDiffBuilder.Build(existing, planned);
            var actual = diffs.Select(item => new DiffActual
            {
                Status = item.Status,
                Code = item.Code ?? "",
                OldQuantity = item.OldQuantity ?? "",
                NewQuantity = item.NewQuantity ?? ""
            }).ToList();
            List<GoldenDiffExpectationDto> expected = tableDiff.Expected
                ?? new List<GoldenDiffExpectationDto>();
            CompareInt(outcome.ContractDiffs, "tableDiff", "rowCount", expected.Count,
                actual.Count);
            for (int index = 0; index < Math.Min(expected.Count, actual.Count); index++)
            {
                string context = "tableDiff[" + index + "]";
                CompareText(outcome.ContractDiffs, context, "status",
                    expected[index].Status, actual[index].Status);
                CompareText(outcome.ContractDiffs, context, "code",
                    expected[index].Code, actual[index].Code);
                CompareText(outcome.ContractDiffs, context, "oldQuantity",
                    expected[index].OldQuantity, actual[index].OldQuantity);
                CompareText(outcome.ContractDiffs, context, "newQuantity",
                    expected[index].NewQuantity, actual[index].NewQuantity);
            }
        }

        // ------------------------------------------------------------- expected compare

        private static List<string> CompareScenario(GoldenScenarioDto scenario,
            GoldenOutcome actual)
        {
            var diffs = new List<string>();
            foreach (string missing in actual.MissingWorkbookRows)
                diffs.Add("台账缺少期望回路行: " + missing);
            var expectedIds = (scenario.Circuits ?? new List<GoldenCircuitDto>())
                .Select(c => CircuitId(c.MachineId, c.CircuitName, c.UpstreamNumber))
                .ToList();
            foreach (string extra in actual.Circuits.Select(c => c.Id)
                .Except(expectedIds, StringComparer.Ordinal))
                diffs.Add("出现计划外回路对账结果: " + extra);
            foreach (GoldenCircuitDto expected in scenario.Circuits
                ?? new List<GoldenCircuitDto>())
            {
                string id = CircuitId(expected.MachineId, expected.CircuitName,
                    expected.UpstreamNumber);
                CircuitOutcome outcome = actual.Circuits.FirstOrDefault(c =>
                    string.Equals(c.Id, id, StringComparison.Ordinal));
                if (outcome == null)
                {
                    diffs.Add("缺少回路对账结果: " + id);
                    continue;
                }
                CompareCircuit(id, expected, outcome, diffs);
            }

            foreach (KeyValuePair<string, GoldenStatusExpectationDto> pair in
                scenario.Status ?? new Dictionary<string, GoldenStatusExpectationDto>())
            {
                if (!actual.Status.TryGetValue(pair.Key, out StatusActual status))
                {
                    diffs.Add("缺少机台覆盖状态: " + pair.Key);
                    continue;
                }
                GoldenStatusExpectationDto expected = pair.Value;
                string context = "status[" + pair.Key + "]";
                CompareBool(diffs, context, "complete", expected.Complete, status.Complete);
                CompareInt(diffs, context, "pairsByKey", expected.PairsByKey,
                    status.PairsByKey);
                CompareInt(diffs, context, "pairsByName", expected.PairsByName,
                    status.PairsByName);
                CompareInt(diffs, context, "missingCount", expected.MissingCount,
                    status.MissingCount);
                CompareInt(diffs, context, "unresolvedCount", expected.UnresolvedCount,
                    status.UnresolvedCount);
                CompareInt(diffs, context, "provisional", expected.Provisional,
                    status.Provisional);
                CompareInt(diffs, context, "duplicateCount", expected.DuplicateCount,
                    status.DuplicateCount);
                CompareInt(diffs, context, "extraCount", expected.ExtraCount,
                    status.ExtraCount);
                string expectedMissing = string.Join(",", expected.CertainMissing
                    ?? new List<string>());
                string actualMissing = string.Join(",", status.CertainMissing);
                CompareText(diffs, context, "certainMissing", expectedMissing,
                    actualMissing);
            }

            var expectedOutputs = (scenario.ExpectedOutputs ?? new List<string>())
                .OrderBy(item => item, StringComparer.Ordinal).ToList();
            var actualOutputs = actual.Outputs
                .OrderBy(item => item, StringComparer.Ordinal).ToList();
            foreach (string missing in expectedOutputs.Except(actualOutputs,
                StringComparer.Ordinal))
                diffs.Add("输出清单缺少: " + missing);
            foreach (string extra in actualOutputs.Except(expectedOutputs,
                StringComparer.Ordinal))
                diffs.Add("输出清单多出: " + extra);
            return diffs;
        }

        private static void CompareCircuit(string id, GoldenCircuitDto expected,
            CircuitOutcome actual, List<string> diffs)
        {
            string expectedKey = CircuitIdentityKey.Of(expected.MachineId,
                expected.CircuitName, expected.UpstreamNumber);
            CompareText(diffs, id, "身份键", expectedKey, actual.CircuitKey);
            CompareText(diffs, id, "machineId", expected.MachineId, actual.MachineId);
            CompareText(diffs, id, "circuitName", expected.CircuitName,
                actual.CircuitName);
            CompareText(diffs, id, "upstreamNumber", expected.UpstreamNumber,
                actual.UpstreamNumber);

            GoldenCircuitExpectationDto want = expected.Expected;
            CompareText(diffs, id, "设备列名", want.DeviceLabel, actual.DeviceLabel);
            CompareBool(diffs, id, "设备内预留下限提醒", want.DeviceReserveReminder,
                actual.DeviceReserveReminder);
            CompareText(diffs, id, "制图信息楼层", want.DrawingInfo?.Floor ?? "",
                actual.DrawingFloor);
            CompareText(diffs, id, "制图信息日期", want.DrawingInfo?.Date ?? "",
                actual.DrawingDate);
            CompareInt(diffs, id, "未匹配计划行", 0, actual.UnmatchedPlannedRows);

            // Cable reserve breakdown (measured + panel + device + owner = total).
            GoldenCableExpectationDto cable = want.Cable ?? new GoldenCableExpectationDto();
            CompareDouble(diffs, id, "cable.measuredMeters", cable.MeasuredMeters,
                actual.Cable.MeasuredMeters);
            CompareDouble(diffs, id, "cable.panelReserveMillimeters",
                cable.PanelReserveMillimeters, actual.Cable.PanelReserveMillimeters);
            CompareText(diffs, id, "cable.panelReserveLabel",
                cable.PanelReserveLabel ?? "", actual.Cable.PanelReserveLabel ?? "");
            CompareDouble(diffs, id, "cable.deviceReserveMillimeters",
                cable.DeviceReserveMillimeters, actual.Cable.DeviceReserveMillimeters);
            CompareDouble(diffs, id, "cable.ownerReserveMillimeters",
                cable.OwnerReserveMillimeters, actual.Cable.OwnerReserveMillimeters);
            CompareText(diffs, id, "cable.totalMeters", cable.TotalMeters ?? "",
                actual.Cable.TotalMeters ?? "");

            List<GoldenBoqExpectationDto> expectedBoq = want.Boq
                ?? new List<GoldenBoqExpectationDto>();
            CompareInt(diffs, id, "BOQ 材料行数", expectedBoq.Count, actual.Boq.Count);
            for (int index = 0; index < Math.Min(expectedBoq.Count, actual.Boq.Count);
                index++)
            {
                GoldenBoqExpectationDto wantRow = expectedBoq[index];
                BoqRowActual haveRow = actual.Boq[index];
                string context = id + ".boq[" + index + ":" + (wantRow.Code ?? "") + "]";
                CompareText(diffs, context, "category", wantRow.Category,
                    haveRow.Category);
                CompareText(diffs, context, "code", wantRow.Code, haveRow.Code);
                CompareText(diffs, context, "name", wantRow.Name, haveRow.Name);
                CompareText(diffs, context, "unit", wantRow.Unit, haveRow.Unit);
                CompareText(diffs, context, "quantity", wantRow.Quantity,
                    haveRow.Quantity);
                if (!string.IsNullOrEmpty(wantRow.DescriptionContains)
                    && (haveRow.Description ?? "").IndexOf(wantRow.DescriptionContains,
                        StringComparison.OrdinalIgnoreCase) < 0)
                    diffs.Add(context + ": 特征描述期望包含 \""
                        + wantRow.DescriptionContains + "\" 实际 \""
                        + haveRow.Description + "\"");
                if (!haveRow.CatalogMatched)
                    diffs.Add(context + ": 材料行未匹配固定清单");
            }

            GoldenDataExpectationDto data = want.Data ?? new GoldenDataExpectationDto();
            CompareText(diffs, id, "data.cable", data.Cable ?? "", actual.Data.Cable ?? "");
            CompareText(diffs, id, "data.cableMeters", data.CableMeters ?? "",
                actual.Data.CableMeters ?? "");
            CompareText(diffs, id, "data.diameter", data.Diameter ?? "",
                actual.Data.Diameter ?? "");
            CompareText(diffs, id, "data.flexibleMeters", data.FlexibleMeters ?? "",
                actual.Data.FlexibleConduitMeters ?? "");
            CompareInt(diffs, id, "data.materialCount", data.MaterialCount,
                actual.Data.MaterialCount);
            CompareText(diffs, id, "data.upstreamAxis", data.UpstreamAxis ?? "",
                actual.Data.UpstreamAxis ?? "");
            CompareText(diffs, id, "data.downstreamAxis", data.DownstreamAxis ?? "",
                actual.Data.DownstreamAxis ?? "");
            CompareText(diffs, id, "data.upstreamId", data.UpstreamId ?? "",
                actual.Data.UpstreamId ?? "");
            CompareText(diffs, id, "data.referenceCableMeters",
                data.ReferenceCableMeters ?? "", actual.Data.ReferenceCableMeters ?? "");
        }

        // ------------------------------------------------------------------- helpers

        private static void CompareText(List<string> diffs, string context, string field,
            string expected, string actual)
        {
            if (string.Equals(expected ?? "", actual ?? "", StringComparison.Ordinal))
                return;
            diffs.Add(context + ": " + field + " 期望 \"" + (expected ?? "")
                + "\" 实际 \"" + (actual ?? "") + "\"");
        }

        private static void CompareInt(List<string> diffs, string context, string field,
            int expected, int actual)
        {
            if (expected == actual) return;
            diffs.Add(context + ": " + field + " 期望 " + expected + " 实际 " + actual);
        }

        private static void CompareBool(List<string> diffs, string context, string field,
            bool expected, bool actual)
        {
            if (expected == actual) return;
            diffs.Add(context + ": " + field + " 期望 " + expected + " 实际 " + actual);
        }

        private static void CompareDouble(List<string> diffs, string context,
            string field, double expected, double actual)
        {
            if (Math.Abs(expected - actual) <= 0.0001) return;
            diffs.Add(context + ": " + field + " 期望 "
                + expected.ToString("0.###", CultureInfo.InvariantCulture) + " 实际 "
                + actual.ToString("0.###", CultureInfo.InvariantCulture));
        }

        private static void CompareDataText(List<string> diffs, string id, string field,
            string expected, string actual)
        {
            if (string.Equals(expected ?? "", actual ?? "", StringComparison.Ordinal))
                return;
            diffs.Add("DATA[" + id + "] " + field + " 期望 \"" + (expected ?? "")
                + "\" 实际 \"" + (actual ?? "") + "\"");
        }

        private static void CompareDataNumber(List<string> diffs, string id, string field,
            string expected, ICell cell)
        {
            string actual = NumberText(cell);
            if (SameNumber(actual, expected)) return;
            diffs.Add("DATA[" + id + "] " + field + " 期望 \"" + (expected ?? "")
                + "\" 实际 \"" + actual + "\"");
        }

        private static bool SameNumber(string actual, string expected)
        {
            string left = (actual ?? "").Trim();
            string right = (expected ?? "").Trim();
            if (left.Length == 0 || right.Length == 0)
                return left.Length == 0 && right.Length == 0;
            if (decimal.TryParse(left, NumberStyles.Float, CultureInfo.InvariantCulture,
                    out decimal leftValue)
                && decimal.TryParse(right, NumberStyles.Float, CultureInfo.InvariantCulture,
                    out decimal rightValue))
                return Math.Abs(leftValue - rightValue) <= 0.0001m;
            return string.Equals(left, right, StringComparison.Ordinal);
        }

        private static string CellText(ICell cell)
        {
            if (cell == null) return "";
            try
            {
                return cell.CellType == CellType.String
                    ? (cell.StringCellValue ?? "").Trim()
                    : (cell.ToString() ?? "").Trim();
            }
            catch
            {
                return "";
            }
        }

        private static string NumberText(ICell cell)
        {
            if (cell == null) return "";
            if (cell.CellType == CellType.Numeric)
                return cell.NumericCellValue.ToString("0.##", CultureInfo.InvariantCulture);
            return CellText(cell);
        }

        private static string Relative(string fullRoot, string path)
        {
            string full = Path.GetFullPath(path);
            if (full.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
                full = full.Substring(fullRoot.Length);
            return full.TrimStart('\\', '/').Replace('\\', '/');
        }

        private static string CircuitId(string machineId, string circuitName,
            string upstreamNumber)
            => (machineId ?? "") + "|" + (circuitName ?? "") + "|" + (upstreamNumber ?? "");

        private static string TempRoot(string name)
        {
            string path = Path.Combine(Path.GetTempPath(), "uncad_golden_" + name + "_"
                + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(path);
            return path;
        }

        private static void Cleanup(string path)
        {
            try
            {
                if (Directory.Exists(path)) Directory.Delete(path, true);
            }
            catch
            {
                // Temp cleanup must not mask the reconciliation result.
            }
        }

        private static string SerializeOutcome(GoldenOutcome outcome)
        {
            var builder = new StringBuilder();
            foreach (CircuitOutcome circuit in outcome.Circuits)
            {
                builder.Append(circuit.Id).Append('|').Append(circuit.CircuitKey)
                    .Append('|').Append(circuit.DeviceLabel).Append('|')
                    .Append(circuit.Cable.MeasuredMeters.ToString("0.###",
                        CultureInfo.InvariantCulture)).Append('|')
                    .Append(circuit.Cable.TotalMeters).Append('|')
                    .Append(circuit.DeviceReserveReminder).Append('|')
                    .Append(circuit.DrawingFloor).Append('|').Append(circuit.DrawingDate);
                foreach (BoqRowActual row in circuit.Boq)
                    builder.Append(';').Append(row.Category).Append(',').Append(row.Code)
                        .Append(',').Append(row.Unit).Append(',').Append(row.Quantity);
                builder.Append(';').Append(circuit.Data.Cable).Append(',')
                    .Append(circuit.Data.CableMeters).Append(',')
                    .Append(circuit.Data.Diameter).Append(',')
                    .Append(circuit.Data.FlexibleConduitMeters).Append(',')
                    .Append(circuit.Data.MaterialCount).Append(',')
                    .Append(circuit.Data.UpstreamId).Append(',')
                    .Append(circuit.Data.ReferenceCableMeters);
                builder.AppendLine();
            }
            foreach (KeyValuePair<string, StatusActual> pair in outcome.Status
                .OrderBy(item => item.Key, StringComparer.Ordinal))
            {
                StatusActual status = pair.Value;
                builder.Append(pair.Key).Append(':').Append(status.Complete).Append(',')
                    .Append(status.PairsByKey).Append(',').Append(status.PairsByName)
                    .Append(',').Append(status.MissingCount).Append(',')
                    .Append(status.UnresolvedCount).Append(',').Append(status.Provisional)
                    .Append(',').Append(status.DuplicateCount).Append(',')
                    .Append(status.ExtraCount).Append(',')
                    .Append(string.Join("+", status.CertainMissing)).AppendLine();
            }
            foreach (string output in outcome.Outputs.OrderBy(item => item,
                StringComparer.Ordinal))
                builder.Append(output).AppendLine();
            return builder.ToString();
        }

        private static GoldenOutcome Clone(GoldenOutcome source)
        {
            var clone = new GoldenOutcome
            {
                ScenarioId = source.ScenarioId,
                Outputs = new List<string>(source.Outputs)
            };
            foreach (CircuitOutcome circuit in source.Circuits)
            {
                clone.Circuits.Add(new CircuitOutcome
                {
                    Id = circuit.Id,
                    MachineId = circuit.MachineId,
                    CircuitName = circuit.CircuitName,
                    UpstreamNumber = circuit.UpstreamNumber,
                    CircuitKey = circuit.CircuitKey,
                    DeviceLabel = circuit.DeviceLabel,
                    Cable = new CableActual
                    {
                        MeasuredMeters = circuit.Cable.MeasuredMeters,
                        PanelReserveMillimeters = circuit.Cable.PanelReserveMillimeters,
                        PanelReserveLabel = circuit.Cable.PanelReserveLabel,
                        DeviceReserveMillimeters = circuit.Cable.DeviceReserveMillimeters,
                        OwnerReserveMillimeters = circuit.Cable.OwnerReserveMillimeters,
                        TotalMeters = circuit.Cable.TotalMeters
                    },
                    DeviceReserveReminder = circuit.DeviceReserveReminder,
                    DrawingFloor = circuit.DrawingFloor,
                    DrawingDate = circuit.DrawingDate,
                    UnmatchedPlannedRows = circuit.UnmatchedPlannedRows,
                    Boq = circuit.Boq.Select(row => new BoqRowActual
                    {
                        Category = row.Category,
                        Code = row.Code,
                        Name = row.Name,
                        Unit = row.Unit,
                        Quantity = row.Quantity,
                        Description = row.Description,
                        CatalogMatched = row.CatalogMatched
                    }).ToList(),
                    Data = new DataActual
                    {
                        Cable = circuit.Data.Cable,
                        CableMeters = circuit.Data.CableMeters,
                        Diameter = circuit.Data.Diameter,
                        FlexibleConduitMeters = circuit.Data.FlexibleConduitMeters,
                        MaterialCount = circuit.Data.MaterialCount,
                        UpstreamAxis = circuit.Data.UpstreamAxis,
                        DownstreamAxis = circuit.Data.DownstreamAxis,
                        UpstreamId = circuit.Data.UpstreamId,
                        ReferenceCableMeters = circuit.Data.ReferenceCableMeters
                    }
                });
            }
            foreach (KeyValuePair<string, StatusActual> pair in source.Status)
            {
                StatusActual status = pair.Value;
                clone.Status[pair.Key] = new StatusActual
                {
                    Complete = status.Complete,
                    PairsByKey = status.PairsByKey,
                    PairsByName = status.PairsByName,
                    MissingCount = status.MissingCount,
                    UnresolvedCount = status.UnresolvedCount,
                    Provisional = status.Provisional,
                    DuplicateCount = status.DuplicateCount,
                    ExtraCount = status.ExtraCount,
                    CertainMissing = new List<string>(status.CertainMissing)
                };
            }
            return clone;
        }

        // ----------------------------------------------------------- actual structures

        private sealed class GoldenOutcome
        {
            public string ScenarioId;
            public List<CircuitOutcome> Circuits = new List<CircuitOutcome>();
            public List<TableFillRow> PlannedRows = new List<TableFillRow>();
            public List<SubmissionRecord> Records = new List<SubmissionRecord>();
            public Dictionary<string, StatusActual> Status =
                new Dictionary<string, StatusActual>(StringComparer.OrdinalIgnoreCase);
            public List<string> Outputs = new List<string>();
            public List<string> MissingWorkbookRows = new List<string>();
            public List<string> ContractDiffs = new List<string>();
            public List<string> ReadbackDiffs = new List<string>();
            public List<string> WrittenFiles = new List<string>();
        }

        private sealed class CircuitOutcome
        {
            public string Id;
            public string MachineId;
            public string CircuitName;
            public string UpstreamNumber;
            public string CircuitKey;
            public string DeviceLabel;
            public CableActual Cable = new CableActual();
            public bool DeviceReserveReminder;
            public string DrawingFloor = "";
            public string DrawingDate = "";
            public int UnmatchedPlannedRows;
            public List<BoqRowActual> Boq = new List<BoqRowActual>();
            public DataActual Data = new DataActual();
        }

        private sealed class CableActual
        {
            public double MeasuredMeters;
            public double PanelReserveMillimeters;
            public string PanelReserveLabel = "";
            public double DeviceReserveMillimeters;
            public double OwnerReserveMillimeters;
            public string TotalMeters = "";
        }

        private sealed class BoqRowActual
        {
            public string Category = "";
            public string Code = "";
            public string Name = "";
            public string Unit = "";
            public string Quantity = "";
            public string Description = "";
            public bool CatalogMatched;
        }

        private sealed class DataActual
        {
            public string Cable = "";
            public string CableMeters = "";
            public string Diameter = "";
            public string FlexibleConduitMeters = "";
            public int MaterialCount;
            public string UpstreamAxis = "";
            public string DownstreamAxis = "";
            public string UpstreamId = "";
            public string ReferenceCableMeters = "";
        }

        private sealed class StatusActual
        {
            public bool Complete;
            public int PairsByKey;
            public int PairsByName;
            public int MissingCount;
            public int UnresolvedCount;
            public int Provisional;
            public int DuplicateCount;
            public int ExtraCount;
            public List<string> CertainMissing = new List<string>();
        }

        private sealed class DiffActual
        {
            public string Status = "";
            public string Code = "";
            public string OldQuantity = "";
            public string NewQuantity = "";
        }
    }
}
