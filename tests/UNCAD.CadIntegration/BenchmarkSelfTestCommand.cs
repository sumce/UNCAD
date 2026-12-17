using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using UNCAD.Cad;
using UNCAD.Cad.Frame;
using UNCAD.Core.Dwg;
using UNCAD.Core.Excel;
using UNCAD.Core.Fill;
using UNCAD.Core.Geometry;
using UNCAD.Core.Stat;
using UNCAD.Core.Submission;
using UNCAD.Features.Fill;
using UNCAD.Infra;

namespace UNCAD.CadIntegration
{
    /// <summary>
    /// UNCAD_BENCHMARK_SELFTEST（Issue #37）：可重复的性能基线采集，**非阻断**
    /// （不是发布门禁；PERF_SMOKE 仍是唯一性能门禁）。在临时图纸副本里构造合成
    /// 图框/统计文字/随机线，按阶段计时并写 JSON 报告（%UNCAD_BENCHMARK_REPORT%）：
    ///   u1u.scan             FrameRegionCollector.Collect（整图图框收集）
    ///   u1u.split_statistics Split + FillStatisticsModule.Execute（按图框统计）
    ///   u1f.plan             TableFillPlanner.Build + FillReviewData.Create（纯 Core 规划）
    ///   u1s.boq_write        BoqWorkbookWriter.Write（真实 BOQ+DATA 写盘/更新）
    ///   xsts.build           XstsReportBuilder.Build（1000 机台 × 20 回路纯 Core）
    ///   xlayout.arrange      XLayoutLayout.Arrange（1000 图框纯 Core）
    /// 每个阶段记录冷启动 1 次 + 重复 N 次的样本、中位数、p95、峰值工作集与托管内存。
    /// 规模/重复次数由环境变量覆盖：
    ///   UNCAD_BENCHMARK_FRAMES（默认 36） UNCAD_BENCHMARK_TEXTS（35）
    ///   UNCAD_BENCHMARK_LINES（3600）    UNCAD_BENCHMARK_CIRCUITS（max(100,FRAMES)）
    ///   UNCAD_BENCHMARK_REPEATS（3）     UNCAD_BENCHMARK_BOQ_TEMPLATE（可选）
    /// 真实 U1DWG/U1PDF、身份读取与 XLAYOUT 100..10000 框计时由 scripts/benchmark.ps1
    /// 调用现有真机自检与 UNCAD_XLAYOUT_BENCHMARK 采集（见 docs/BENCHMARKS.md）。
    /// </summary>
    public sealed class BenchmarkSelfTestCommand
    {
        private const string CommandName = "UNCAD_BENCHMARK_SELFTEST";
        private const string ResultVariable = "UNCAD_CAD_INTEGRATION_RESULT";
        private const string ReportVariable = "UNCAD_BENCHMARK_REPORT";


        [CommandMethod(CommandName)]
        public void Run()
        {
            string outcome;
            try
            {
                outcome = RunCore();
            }
            catch (System.Exception ex)
            {
                outcome = "FAIL\r\n" + CommandName + " " + ex;
                Info(outcome);
            }
            WriteResult(outcome);
        }

        private static string RunCore()
        {
            Document document = Application.DocumentManager.MdiActiveDocument;
            var ctx = new CadContext(document);
            string reportPath = (Environment.GetEnvironmentVariable(ReportVariable) ?? "").Trim();
            if (reportPath.Length == 0)
                reportPath = Path.Combine(Path.GetTempPath(), "uncad-benchmark-report.json");

            int frames = BenchmarkRun.ReadInt("UNCAD_BENCHMARK_FRAMES", 36, 1, 500);
            int textsPerFrame = BenchmarkRun.ReadInt("UNCAD_BENCHMARK_TEXTS", 35, 1, 200);
            int lineCount = BenchmarkRun.ReadInt("UNCAD_BENCHMARK_LINES", 3600, 0, 200000);
            int circuits = BenchmarkRun.ReadInt("UNCAD_BENCHMARK_CIRCUITS",
                Math.Max(100, frames), 1, 2000);
            int repeats = BenchmarkRun.ReadInt("UNCAD_BENCHMARK_REPEATS", 3, 1, 50);
            var benchmark = new BenchmarkRun(repeats);

            Info("=== " + CommandName + " 性能基线（非门禁） ===");
            Info("OS: " + Environment.OSVersion
                + "；逻辑处理器: " + Environment.ProcessorCount + "；AutoCAD: "
                + Application.Version);
            Info("规模: 图框=" + frames + "，每框统计文字=" + textsPerFrame
                + "，随机线=" + lineCount + "，规划回路=" + circuits
                + "，重复=" + repeats);

            var fixtureWatch = Stopwatch.StartNew();
            BenchFixture fixture;
            using (Transaction transaction = ctx.Db.TransactionManager.StartTransaction())
            {
                fixture = BuildFixture(ctx, transaction, frames, textsPerFrame, lineCount);
                transaction.Commit();
            }
            fixtureWatch.Stop();
            Info("夹具生成: " + fixtureWatch.ElapsedMilliseconds + " ms（不计入阶段耗时）");

            string benchRoot = Path.Combine(Path.GetTempPath(),
                "uncad-bench-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(benchRoot);
            try
            {
                // 1) U1U/U1F 读路径：整图收集。
                FrameRegionCollection regions = null;
                benchmark.Measure("u1u.scan", "CAD+Core", new Dictionary<string, object>
                {
                    ["frames"] = frames,
                    ["fixtureLines"] = lineCount,
                    ["fixtureTexts"] = frames * textsPerFrame
                }, () =>
                {
                    regions = FrameRegionCollector.Collect(ctx,
                        fixture.FrameIds.ToArray());
                });
                if (regions == null || regions.Groups.Count != frames)
                    throw new InvalidOperationException("u1u.scan 图框分组数异常: "
                        + (regions == null ? "<null>" : regions.Groups.Count.ToString()));

                // 2) U1U/U1F：按图框 Split + 统计文字求和（与批量 U1U preflight 同链）。
                long sourceLines = 0;
                long matches = 0;
                benchmark.Measure("u1u.split_statistics", "CAD+Features+Core",
                    new Dictionary<string, object>
                    {
                        ["frames"] = frames,
                        ["textsPerFrame"] = textsPerFrame,
                        ["fixtureLines"] = lineCount
                    }, () =>
                    {
                        SummationTotals totals = RunPerFrameStatistics(ctx, regions,
                            textsPerFrame);
                        sourceLines = totals.SourceLines;
                        matches = totals.Matches;
                    });
                benchmark.LastCounts["sourceLines"] = sourceLines;
                benchmark.LastCounts["matches"] = matches;

                // 3) U1F/U1U 规划（纯 Core）：catalog + TableFillPlanner + FillReviewData。
                List<PlanCircuit> plans = BuildPlans(circuits);
                int plannedMaterials = 0;
                benchmark.Measure("u1f.plan", "Core", new Dictionary<string, object>
                {
                    ["circuits"] = circuits
                }, () =>
                {
                    int materialCount = 0;
                    foreach (PlanCircuit plan in plans)
                    {
                        List<TableFillRow> rows = TableFillPlanner.Build(plan.Machine,
                            plan.Catalog, plan.Stat, FillPlanningOptions.Default,
                            FillAutoFillOptions.Default);
                        FillReviewData review = FillReviewData.Create(plan.Machine, rows);
                        materialCount += review.SelectedRows().Count;
                    }
                    if (materialCount < circuits)
                        throw new InvalidOperationException("规划清单行数不足: " + materialCount);
                    plannedMaterials = materialCount;
                });
                benchmark.LastCounts["materials"] = plannedMaterials;

                // 4) U1S/BOQ 输出路径：真实 BOQ_Template 写盘（含 DATA 工作表），
                //    冷启动为新建，样本为对同一文件再次更新。
                string templatePath = ResolveBoqTemplate();
                List<SubmissionRecord> records = BuildRecords(circuits);
                string boqPath = BoqWorkbookWriter.BuildTargetPath(
                    Path.Combine(benchRoot, "out"), "BENCH-M");
                int materialRows = records.Sum(record => record.Materials.Count);
                long fileBytes = 0;
                benchmark.Measure("u1s.boq_write", "Core+IO", new Dictionary<string, object>
                {
                    ["circuits"] = circuits,
                    ["materialRows"] = materialRows
                }, () =>
                {
                    BoqWorkbookWriter.Write(boqPath, templatePath, records);
                    fileBytes = new FileInfo(boqPath).Length;
                    if (fileBytes == 0) throw new InvalidDataException("BOQ 输出为空");
                });
                benchmark.LastCounts["boqBytes"] = fileBytes;

                // 5) XSTS 报告（纯 Core，1000 机台 × 20 回路）。
                var selected = new List<XstsCircuitRecord>();
                var expected = new List<XstsCircuitRecord>();
                for (int machine = 0; machine < 1000; machine++)
                {
                    string machineId = "B-" + machine.ToString("D4");
                    for (int index = 0; index < 20; index++)
                    {
                        selected.Add(new XstsCircuitRecord(machineId,
                            "回路-" + index, "B-2026", "1"));
                        expected.Add(new XstsCircuitRecord(machineId,
                            "回路-" + index, "B-2026", "1"));
                    }
                }
                benchmark.Measure("xsts.build", "Core", new Dictionary<string, object>
                {
                    ["machines"] = 1000,
                    ["circuits"] = 20000
                }, () =>
                {
                    XstsReport report = XstsReportBuilder.Build(selected, expected);
                    if (report.Machines.Count != 1000)
                        throw new InvalidOperationException("XSTS 机台数异常");
                });

                // 6) XLAYOUT 编排（纯 Core，1000 图框）。
                var items = new List<XLayoutFrameItem>(1000);
                for (int index = 0; index < 1000; index++)
                    items.Add(new XLayoutFrameItem("M-" + (index % 100).ToString("D3"),
                        "C" + index, new FrameRectangle("d" + index, index * 2000, 0,
                            index * 2000 + 1000, 500), "d" + index));
                benchmark.Measure("xlayout.arrange", "Core", new Dictionary<string, object>
                {
                    ["frames"] = 1000,
                    ["machines"] = 100
                }, () =>
                {
                    IReadOnlyList<XLayoutPlacement> placements = XLayoutLayout.Arrange(items);
                    if (placements.Count != items.Count)
                        throw new InvalidOperationException("XLAYOUT placement 数异常");
                });

                benchmark.WriteReport(reportPath, "uncad-benchmark", CommandName,
                    Application.Version.ToString(), typeof(CadContext).Assembly.GetName().Version.ToString(),
                    new
                    {
                        frames, textsPerFrame, lines = lineCount, plannedCircuits = circuits,
                        frameSource = fixture.FrameSource, fixtureBuildMs = fixtureWatch.ElapsedMilliseconds
                    });
            }
            finally
            {
                try { Directory.Delete(benchRoot, true); } catch { }
            }

            Info("报告: " + reportPath);
            Info(CommandName + ":PASS");
            return "PASS";
        }

        // ------------------------------------------------------------------ fixture

        private sealed class BenchFixture
        {
            public readonly List<ObjectId> FrameIds = new List<ObjectId>();
            public string FrameSource = "";
        }

        private static BenchFixture BuildFixture(CadContext ctx, Transaction transaction,
            int frames, int textsPerFrame, int lineCount)
        {
            Database db = ctx.Db;
            var blocks = (BlockTable)transaction.GetObject(db.BlockTableId, OpenMode.ForWrite);
            var space = (BlockTableRecord)transaction.GetObject(db.CurrentSpaceId,
                OpenMode.ForWrite);
            var fixture = new BenchFixture();
            ObjectId definitionId;
            if (blocks.Has(FrameRegionCollector.CurrentFrameName))
            {
                definitionId = blocks[FrameRegionCollector.CurrentFrameName];
                fixture.FrameSource = FrameRegionCollector.CurrentFrameName;
            }
            else
            {
                definitionId = CreateSyntheticFrameDefinition(transaction, blocks);
                fixture.FrameSource = FrameRegionCollector.XFrameV2Name + " (synthetic)";
            }

            const double gridBaseX = 5000000;
            const double gridBaseY = 5000000;
            const double frameGap = 12000;
            var probe = new BlockReference(new Point3d(gridBaseX, gridBaseY, 0),
                definitionId);
            space.AppendEntity(probe);
            transaction.AddNewlyCreatedDBObject(probe, true);
            fixture.FrameIds.Add(probe.Id);
            FrameRectangle boundary = FrameRegionCollector.ReadBoundary(transaction, probe);
            double width = boundary.Width;
            double height = boundary.Height;
            int columns = Math.Max(1, (int)Math.Ceiling(Math.Sqrt(frames)));
            double stepX = width + frameGap;
            double stepY = height + frameGap;
            for (int index = 1; index < frames; index++)
            {
                var offset = new Vector3d((index % columns) * stepX,
                    -(index / columns) * stepY, 0);
                var reference = new BlockReference(probe.Position.Add(offset),
                    definitionId);
                space.AppendEntity(reference);
                transaction.AddNewlyCreatedDBObject(reference, true);
                fixture.FrameIds.Add(reference.Id);
            }

            var random = new Random(20261102);
            double marginX = width * 0.06;
            double marginY = height * 0.10;
            const int textColumns = 5;
            int textRows = Math.Max(1, (int)Math.Ceiling(textsPerFrame / (double)textColumns));
            double textStepX = (width - 2 * marginX) / Math.Max(1, textColumns - 1);
            double textStepY = (height - 2 * marginY) / Math.Max(1, textRows - 1);
            double textHeight = Math.Max(1, height * 0.012);
            for (int frame = 0; frame < frames; frame++)
            {
                double minX = boundary.MinX + (frame % columns) * stepX;
                double maxY = boundary.MaxY - (frame / columns) * stepY;
                for (int slot = 0; slot < textsPerFrame; slot++)
                {
                    double x = minX + marginX + (slot % textColumns) * textStepX;
                    double y = maxY - marginY - (slot / textColumns) * textStepY;
                    string content = StatisticsContent(random, slot);
                    Entity entity = slot % 10 == 9
                        ? new MText
                        {
                            Location = new Point3d(x, y, 0),
                            TextHeight = textHeight,
                            Contents = content
                        }
                        : (Entity)new DBText
                        {
                            Position = new Point3d(x, y, 0),
                            Height = textHeight,
                            TextString = content
                        };
                    space.AppendEntity(entity);
                    transaction.AddNewlyCreatedDBObject(entity, true);
                }
            }

            double outerBaseX = boundary.MinX + columns * stepX + width * 0.6;
            double outerMinY = boundary.MinY - (frames / columns) * stepY;
            double outerSpanY = height * (frames / Math.Max(1, columns) + 2);
            for (int index = 0; index < lineCount; index++)
            {
                Point3d start;
                if (index % 100 < 85)
                {
                    int frame = random.Next(frames);
                    double minX = boundary.MinX + (frame % columns) * stepX;
                    double minY = boundary.MinY - (frame / columns) * stepY;
                    start = new Point3d(
                        minX + width * (0.03 + random.NextDouble() * 0.94),
                        minY + height * (0.03 + random.NextDouble() * 0.94), 0);
                }
                else
                {
                    start = new Point3d(outerBaseX + random.NextDouble() * width * 3,
                        outerMinY + random.NextDouble() * outerSpanY, 0);
                }
                double angle = random.NextDouble() * Math.PI * 2;
                double length = width * (0.05 + random.NextDouble() * 0.4);
                var line = new Line(start, new Point3d(
                    start.X + Math.Cos(angle) * length,
                    start.Y + Math.Sin(angle) * length, 0));
                space.AppendEntity(line);
                transaction.AddNewlyCreatedDBObject(line, true);
            }
            return fixture;
        }

        private static ObjectId CreateSyntheticFrameDefinition(Transaction transaction,
            BlockTable blocks)
        {
            var definition = new BlockTableRecord
            {
                Name = FrameRegionCollector.XFrameV2Name
            };
            ObjectId id = blocks.Add(definition);
            transaction.AddNewlyCreatedDBObject(definition, true);
            var border = new Polyline();
            border.AddVertexAt(0, new Point2d(0, 0), 0, 0, 0);
            border.AddVertexAt(1, new Point2d(84000, 0), 0, 0, 0);
            border.AddVertexAt(2, new Point2d(84000, 59400), 0, 0, 0);
            border.AddVertexAt(3, new Point2d(0, 59400), 0, 0, 0);
            border.Closed = true;
            definition.AppendEntity(border);
            transaction.AddNewlyCreatedDBObject(border, true);
            return id;
        }

        private static string StatisticsContent(Random random, int slot)
        {
            int length = (60 + random.Next(420)) * 10;
            switch (slot % 10)
            {
                case 0:
                case 1:
                    return "YJV-4*2.5 " + length + "mm";
                case 2:
                    return "\u230020\u7ebf\u7ba1 " + length + "mm";
                default:
                    return length + "mm";
            }
        }

        private sealed class SummationTotals
        {
            public long SourceLines;
            public long Matches;
        }

        private static SummationTotals RunPerFrameStatistics(CadContext ctx,
            FrameRegionCollection regions, int textsPerFrame)
        {
            var settings = new StatisticsSettingsSnapshot
            {
                IncludeText = true,
                IncludeMText = true,
                IncludeDimension = true,
                Calculation = new StatCalculationOptions
                {
                    MmPerGrid = 250.0,
                    IncludeCable = true,
                    IncludeBridge = true,
                    IncludeConduit = true
                }
            };
            var totals = new SummationTotals();
            using (Transaction transaction = ctx.Db.TransactionManager.StartTransaction())
            {
                var definitions = new CadBlockDefinitionReader(transaction);
                foreach (FrameRegionGroup region in regions.Groups)
                {
                    FillSelection selection = FillSelectionCollector.Split(transaction,
                        region.EntityIds.ToArray(), true, definitions);
                    if (selection.TextIds.Length != textsPerFrame)
                        throw new InvalidOperationException("图框 " + region.Handle
                            + " 统计文字数异常: " + selection.TextIds.Length);
                    SummationOutput output = FillStatisticsModule.Execute(ctx, transaction,
                        selection.TextIds, settings.Calculation.MmPerGrid,
                        selection.StatisticsScopeComplete, settings);
                    totals.SourceLines += output.SourceLineCount;
                    totals.Matches += output.TotalMatchCount;
                }
                transaction.Commit();
            }
            return totals;
        }

        // ------------------------------------------------------------- plan / records

        private sealed class PlanCircuit
        {
            public MachineRow Machine;
            public BoqCatalogIndex Catalog;
            public CableStatResult Stat;
        }

        private static List<PlanCircuit> BuildPlans(int circuits)
        {
            BoqCatalogIndex catalog = ListItemReader.EmbeddedCatalogIndex;
            var plans = new List<PlanCircuit>(circuits);
            for (int index = 0; index < circuits; index++)
            {
                var machine = new MachineRow
                {
                    Region = "BENCH",
                    MachineId = "BENCH-M",
                    CircuitName = "BENCH-C-" + index.ToString("D4"),
                    Batch = "B1",
                    Seq = "01",
                    Cable = index % 4 == 0 ? "ZB-YJV-4*16" : "ZB-YJV-4*2.5",
                    Fr = "3N-11B1A-PP-02",
                    Detail = "N480 3P4W 3P200A",
                    Next = index % 3 == 0 ? "I-Line盘" : "配电盘",
                    DeviceFloor = "3F",
                    PanelFloor = "2F",
                    FacilitySwitch = "QF-01"
                };
                var stat = new CableStatResult { CableSum = 12.5 + index % 7 };
                var item = new BridgeStat { Spec = "200*100", MmPerGrid = 1000d };
                item.Grids.Add(4.2);
                stat.Bridges.Add(item);
                var conduit = new ConduitStat { Spec = "38mm" };
                conduit.LengthsMm.Add(12000);
                stat.Conduits.Add(conduit);
                plans.Add(new PlanCircuit { Machine = machine, Catalog = catalog, Stat = stat });
            }
            return plans;
        }

        private static List<SubmissionRecord> BuildRecords(int circuits)
        {
            var records = new List<SubmissionRecord>(circuits);
            string[] codes = { "1.2", "2.6", "3.3", "3.5", "4.8", "6.6" };
            for (int index = 0; index < circuits; index++)
            {
                var record = new SubmissionRecord
                {
                    MachineId = "BENCH-M",
                    DeviceName = "BENCH-C-" + index.ToString("D4"),
                    CircuitKey = "ck1:bench" + index.ToString("D4"),
                    PanelType = "未指定",
                    OriginalCable = "ZB-YJV-4*2.5",
                    Cable = "ZB-YJV-4*2.5",
                    CableMeters = "20.9",
                    UpstreamAxis = "2/T",
                    DownstreamAxis = "3/T"
                };
                foreach (string code in codes)
                {
                    record.Materials.Add(new SubmissionMaterial
                    {
                        Code = code,
                        Name = "bench-" + code,
                        Description = "1.名称:bench-" + code,
                        Unit = code.StartsWith("4.", StringComparison.Ordinal)
                            || code.StartsWith("6.", StringComparison.Ordinal)
                            ? "个" : "M",
                        Quantity = "1"
                    });
                }
                records.Add(record);
            }
            return records;
        }

        private static string ResolveBoqTemplate()
        {
            string configured = (Environment.GetEnvironmentVariable(
                "UNCAD_BENCHMARK_BOQ_TEMPLATE") ?? "").Trim();
            foreach (string candidate in new[]
            {
                configured,
                Path.Combine(Environment.CurrentDirectory, "BOQ_Template.xlsx"),
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "BOQ_Template.xlsx")
            })
            {
                if (!string.IsNullOrWhiteSpace(candidate) && File.Exists(candidate))
                    return Path.GetFullPath(candidate);
            }
            throw new FileNotFoundException(
                "找不到 BOQ_Template.xlsx；设置 UNCAD_BENCHMARK_BOQ_TEMPLATE 指向模板。");
        }

        private static void Info(string line)
        {
            try
            {
                Application.DocumentManager.MdiActiveDocument.Editor
                    .WriteMessage("\n" + line + "\n");
            }
            catch
            {
                // Console may be unavailable; the JSON report is authoritative.
            }
        }

        private static void WriteResult(string text)
        {
            string path = Environment.GetEnvironmentVariable(ResultVariable);
            if (string.IsNullOrWhiteSpace(path)) return;
            File.WriteAllText(path, text, new UTF8Encoding(true));
        }
    }
}
