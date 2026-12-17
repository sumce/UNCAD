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
using UNCAD.Core.Fill;

namespace UNCAD.CadIntegration
{
    /// <summary>
    /// UNCAD_XLAYOUT_BENCHMARK（Issue #45 / 与 #37 共享基准）：非阻断的 XLAYOUT
    /// 100/1000/5000/10000 框分阶段计时。每次运行按 %UNCAD_XLAYOUT_BENCHMARK_FRAMES%
    /// 构造 N 个带机器/回路身份属性的合成图框（默认 100），阶段：
    ///   xlayout.scan         FrameRegionCollector.CollectForLayout（全图收集）
    ///   xlayout.identity     FrameIdentityReader.ReadLayoutIdentity（逐框身份读取）
    ///   xlayout.pair         CircuitMatcher.Pair（逐机台配对，纯 Core）
    ///   xlayout.filter       XLayoutSelectionFilter 逐回路关键词过滤（纯 Core）
    ///   xlayout.arrange      XLayoutLayout.Arrange（纯 Core 编排）
    ///   xlayout.write_commit 按 placement 平移图框及框内实体并提交事务
    ///                        （CAD 写入成本；完整 XLayoutFeature 写路径含 UI/标签/黄框，
    ///                        当前 main 无法在 Core Console 无头驱动，见 docs/BENCHMARKS.md）
    /// 结果写 %UNCAD_XLAYOUT_BENCHMARK_REPORT%（JSON），非发布门禁。
    /// </summary>
    public sealed class XLayoutBenchmarkCommand
    {
        private const string CommandName = "UNCAD_XLAYOUT_BENCHMARK";
        private const string ResultVariable = "UNCAD_CAD_INTEGRATION_RESULT";
        private const string ReportVariable = "UNCAD_XLAYOUT_BENCHMARK_REPORT";
        private const double LayoutOriginX = 5000;
        private const double LayoutOriginY = 5000;
        private const double Spacing = 1000;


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
                reportPath = Path.Combine(Path.GetTempPath(),
                    "uncad-xlayout-benchmark.json");
            int frames = BenchmarkRun.ReadInt("UNCAD_XLAYOUT_BENCHMARK_FRAMES", 100, 1, 30000);
            int machines = BenchmarkRun.ReadInt("UNCAD_XLAYOUT_BENCHMARK_MACHINES",
                Math.Max(1, Math.Min(100, frames)), 1, 1000);
            int repeats = BenchmarkRun.ReadInt("UNCAD_XLAYOUT_BENCHMARK_REPEATS", 3, 1, 20);
            var benchmark = new BenchmarkRun(repeats);
            // 0 = 不测；1 = 冷启动 + 重复；2 = 仅冷启动（超大图框数时控制耗时）。
            int writeMode = BenchmarkRun.ReadInt("UNCAD_XLAYOUT_BENCHMARK_WRITE", 1, 0, 2);
            string filterText = (Environment.GetEnvironmentVariable(
                "UNCAD_XLAYOUT_BENCHMARK_FILTER") ?? "C00*").Trim();
            if (filterText.Length == 0) filterText = "C00*";

            Info("=== " + CommandName + " XLAYOUT 性能基线（非门禁） ===");
            Info("OS: " + Environment.OSVersion
                + "；AutoCAD: " + Application.Version + "；图框=" + frames
                + "；机台=" + machines + "；重复=" + repeats + "；过滤词=" + filterText
                + "；写入模式=" + writeMode);

            var fixtureWatch = Stopwatch.StartNew();
            List<ObjectId> frameIds;
            using (Transaction transaction = ctx.Db.TransactionManager.StartTransaction())
            {
                frameIds = XLayoutFixtureBuilder.BuildGrid(ctx, transaction, frames,
                    machines);
                transaction.Commit();
            }
            fixtureWatch.Stop();
            Info("夹具生成: " + fixtureWatch.ElapsedMilliseconds + " ms（不计入阶段耗时）");

            FrameRegionCollection regions = null;
            benchmark.Measure("xlayout.scan", "CAD+Core", new Dictionary<string, object>
            {
                ["frames"] = frames,
                ["machines"] = machines
            }, () =>
            {
                regions = FrameRegionCollector.CollectForLayout(ctx, frameIds.ToArray());
                if (regions.Errors.Count > 0)
                    throw new InvalidOperationException("图框分区报错: "
                        + string.Join("; ", regions.Errors));
                if (regions.Groups.Count != frames)
                    throw new InvalidOperationException("图框分组数异常: "
                        + regions.Groups.Count + " / " + frames);
            });
            FrameRegionGroup[] groups = regions.Groups.ToArray();

            // Identity read (same call XLAYOUT uses per frame).
            var identities = new List<ExistingFillIdentity>();
            benchmark.Measure("xlayout.identity", "CAD+Features", new Dictionary<string, object>
            {
                ["frames"] = frames
            }, () =>
            {
                identities = new List<ExistingFillIdentity>(groups.Length);
                using (Transaction transaction = ctx.Db.TransactionManager.StartTransaction())
                {
                    var definitions = new CadBlockDefinitionReader(transaction);
                    foreach (FrameRegionGroup group in groups)
                    {
                        ExistingFillIdentity identity = FrameIdentityReader
                            .ReadLayoutIdentity(transaction, group, definitions);
                        identities.Add(identity);
                    }
                    transaction.Commit();
                }
                if (identities.Count != frames || identities.Any(identity =>
                        string.IsNullOrWhiteSpace(identity.MachineId)
                        || string.IsNullOrWhiteSpace(identity.DeviceName)))
                    throw new InvalidOperationException("身份读取异常: " + identities.Count);
            });

            // Pairing per machine (CircuitMatcher, pure Core).
            var byMachine = identities.GroupBy(identity => identity.MachineId,
                StringComparer.OrdinalIgnoreCase).ToDictionary(group => group.Key,
                group => group.ToList(), StringComparer.OrdinalIgnoreCase);
            var expectedByMachine = byMachine.ToDictionary(pair => pair.Key,
                pair => pair.Value.Select(identity => new CircuitSelection
                {
                    MachineId = identity.MachineId,
                    CircuitName = identity.DeviceName,
                    CircuitKey = identity.CircuitKey ?? "",
                    UpstreamId = identity.UpstreamId ?? ""
                }).ToList(), StringComparer.OrdinalIgnoreCase);
            var drawnByMachine = byMachine.ToDictionary(pair => pair.Key,
                pair => pair.Value.Select(identity => new CircuitSelection
                {
                    MachineId = identity.MachineId,
                    CircuitName = identity.DeviceName,
                    CircuitKey = identity.CircuitKey ?? "",
                    UpstreamId = identity.UpstreamId ?? ""
                }).ToList(), StringComparer.OrdinalIgnoreCase);
            int pairCount = 0;
            benchmark.Measure("xlayout.pair", "Core", new Dictionary<string, object>
            {
                ["machines"] = byMachine.Count,
                ["frames"] = frames
            }, () =>
            {
                int pairs = 0;
                foreach (KeyValuePair<string, List<CircuitSelection>> machine in
                    expectedByMachine)
                {
                    CircuitMatchResult match = CircuitMatcher.Pair(machine.Key,
                        machine.Value, drawnByMachine[machine.Key], true);
                    if (!match.Complete)
                        throw new InvalidOperationException("配对不完整: " + machine.Key
                            + " missing=" + match.Missing.Count + " unresolved="
                            + match.Unresolved.Count);
                    pairs += match.Pairs.Count;
                }
                if (pairs != frames)
                    throw new InvalidOperationException("回路配对数异常: " + pairs);
                pairCount = pairs;
            });
            benchmark.LastCounts["pairs"] = pairCount;

            // Filter (XLayoutSelectionFilter, pure Core).
            var items = new List<XLayoutFrameItem>(groups.Length);
            for (int index = 0; index < groups.Length; index++)
            {
                ExistingFillIdentity identity = identities[index];
                items.Add(new XLayoutFrameItem(identity.MachineId, identity.DeviceName,
                    groups[index].Boundary, groups[index].Handle,
                    identity.UpstreamId ?? "", identity.CircuitKey ?? ""));
            }
            IReadOnlyList<string> terms = XLayoutSelectionFilter.SplitTerms(filterText);
            IReadOnlyList<string> knownMachines = byMachine.Keys.ToList();
            int filterMatches = 0;
            benchmark.Measure("xlayout.filter", "Core", new Dictionary<string, object>
            {
                ["items"] = items.Count,
                ["terms"] = filterText
            }, () =>
            {
                int matches = 0;
                foreach (XLayoutFrameItem item in items)
                    if (XLayoutSelectionFilter.MatchesCircuit(item.MachineId,
                            item.DeviceName, item.UpstreamId ?? "", terms, knownMachines))
                        matches++;
                filterMatches = matches;
            });
            benchmark.LastCounts["matches"] = filterMatches;

            // Arrange (XLayoutLayout.Arrange, pure Core).
            IReadOnlyList<XLayoutPlacement> placements = null;
            benchmark.Measure("xlayout.arrange", "Core", new Dictionary<string, object>
            {
                ["frames"] = items.Count,
                ["machines"] = byMachine.Count
            }, () =>
            {
                placements = XLayoutLayout.Arrange(items, XLayoutArrangeContext.Empty,
                    XLayoutArrangeMode.MachineReadiness, Spacing);
                if (placements.Count != items.Count)
                    throw new InvalidOperationException("placement 数异常: "
                        + placements.Count);
            });
            benchmark.LastCounts["placements"] =
                placements.Count;

            if (writeMode > 0)
            {
                var groupByHandle = groups.ToDictionary(group => group.Handle,
                    group => group, StringComparer.OrdinalIgnoreCase);
                IReadOnlyList<XLayoutPlacement> fixedPlacements = placements;
                int movedEntities = 0;
                Action write = () =>
                {
                    using (Transaction transaction = ctx.Db.TransactionManager
                        .StartTransaction())
                    {
                        int moved = 0;
                        foreach (XLayoutPlacement placement in fixedPlacements)
                        {
                            FrameRegionGroup group = groupByHandle[placement.Item.Handle];
                            var displacement = new Vector3d(
                                placement.TranslationX + LayoutOriginX,
                                placement.TranslationY + LayoutOriginY, 0);
                            foreach (ObjectId id in group.EntityIds)
                            {
                                Entity entity = transaction.GetObject(id,
                                    OpenMode.ForWrite, true) as Entity;
                                if (entity == null) continue;
                                entity.TransformBy(Matrix3d.Displacement(displacement));
                                moved++;
                            }
                        }
                        if (moved < frames)
                            throw new InvalidOperationException("写入图元数量不足: " + moved);
                        transaction.Commit();
                        movedEntities = moved;
                    }
                };
                // Reset is deliberately outside the write + Commit stopwatch.
                Action reset = () =>
                {
                    using (Transaction transaction = ctx.Db.TransactionManager
                        .StartTransaction())
                    {
                        foreach (XLayoutPlacement placement in fixedPlacements)
                        {
                            FrameRegionGroup group = groupByHandle[placement.Item.Handle];
                            var displacement = new Vector3d(
                                -(placement.TranslationX + LayoutOriginX),
                                -(placement.TranslationY + LayoutOriginY), 0);
                            foreach (ObjectId id in group.EntityIds)
                            {
                                Entity entity = transaction.GetObject(id,
                                    OpenMode.ForWrite, true) as Entity;
                                if (entity == null) continue;
                                entity.TransformBy(Matrix3d.Displacement(displacement));
                            }
                        }
                        transaction.Commit();
                    }
                };
                benchmark.Measure("xlayout.write_commit", "CAD",
                    new Dictionary<string, object>
                    {
                        ["frames"] = frames,
                        ["origin"] = LayoutOriginX + "," + LayoutOriginY
                    }, write, writeMode == 2 ? 0 : repeats, reset);
                benchmark.LastCounts["movedEntities"] =
                    movedEntities;
            }

            benchmark.WriteReport(reportPath, "uncad-xlayout-benchmark", CommandName,
                Application.Version.ToString(), typeof(CadContext).Assembly.GetName().Version.ToString(),
                new { frames, machines = byMachine.Count, fixtureBuildMs = fixtureWatch.ElapsedMilliseconds });
            Info("报告: " + reportPath);
            Info(CommandName + ":PASS");
            return "PASS";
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
