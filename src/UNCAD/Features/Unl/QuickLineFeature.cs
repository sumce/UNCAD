using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using UNCAD.Cad;
using UNCAD.Cad.QuickLine;
using UNCAD.Cad.Search;
using UNCAD.Core.Contracts;
using UNCAD.Core.QuickLine;
using UNCAD.Infra;

namespace UNCAD.Features.Unl
{
    /// <summary>
    /// U1LX 快速标注:无 GUI、纯命令行。点选一根 LINE,自动从点击端起
    /// 沿连通路线逐段填写毫米标注;每输入一段,视角中心跳到下一段,
    /// 直到走完。点击落在段中部时询问向哪端走。
    /// </summary>
    [Feature("unl-quick", "快速标注距离",
        Commands = CommandIds.QuickLineFeatureCommands,
        Description = "点选线段后逐段快速填写毫米标注(兼容命令 UNLX)。")]
    public sealed class QuickLineFeature : CommandBase
    {
        [CommandMethod(CommandIds.LineQuick)]
        public void QuickLine() => Run();

        protected override void Execute(CadContext ctx) => FastAnnotate(ctx);

        private static void FastAnnotate(CadContext ctx)
        {
            ProductMetadata.EnsureCommandAllowed(CommandIds.LineQuick);
            PromptEntityResult selected;
            try
            {
                var options = new PromptEntityOptions(
                    "\n[U1LX] 选择开始填写的 LINE 线段(点选位置靠近哪端就从哪端开始): ");
                options.SetRejectMessage("\n[U1LX] 只能选择 LINE 线段。");
                options.AddAllowedClass(typeof(Autodesk.AutoCAD.DatabaseServices.Line), false);
                selected = ctx.Ed.GetEntity(options);
            }
            catch (Autodesk.AutoCAD.Runtime.Exception ex)
                when (ex.ErrorStatus == ErrorStatus.UserBreak)
            {
                ctx.Operation?.Cancel("已取消选择起始线段");
                return;
            }
            if (selected == null || selected.Status != PromptStatus.OK)
            {
                ctx.Operation?.Cancel("未选择起始线段");
                return;
            }
            IReadOnlyList<QuickLineCadSegment> scanned = QuickLineCadService.Scan(ctx,
                new QuickLineScanOptions
                {
                    IncludeUnlabelled = true,
                    RootLineId = selected.ObjectId,
                    FrameBoundaries = FrameRegionCollector.RouteBoundaries(ctx),
                    KeepUnframedSegments = true,
                    EndpointTolerance = 1.0
                });
            if (scanned.Count == 0)
            {
                ctx.Write("\n[U1LX] 选中的线段无效或不在当前空间。");
                ctx.Operation?.Fail("选中的线段无效或不在当前空间");
                return;
            }
            QuickLineCadSegment start = scanned.FirstOrDefault(item =>
                item.LineId == selected.ObjectId);
            if (start == null)
            {
                ctx.Write("\n[U1LX] 该线段不在扫描结果中,请重试。");
                ctx.Operation?.Fail("未扫描到起始线段");
                return;
            }

            var coreSegments = scanned.Select(item =>
                new UNCAD.Core.QuickLine.QuickLineSegment(
                    item.LineId.Handle.ToString(),
                    new QuickLinePoint(item.StartPoint.X, item.StartPoint.Y),
                    new QuickLinePoint(item.EndPoint.X, item.EndPoint.Y))).ToList();
            QuickLineGraph graph = QuickLineGraph.Build(coreSegments, 1.0);
            string startId = start.LineId.Handle.ToString();

            QuickLineTraversalPlan plan = BuildPlan(graph, startId, start,
                selected.PickedPoint.TransformBy(ctx.Ed.CurrentUserCoordinateSystem), ctx);
            if (plan == null || plan.Steps.Count == 0)
            {
                ctx.Operation?.Cancel("未选择填写方向");
                return;
            }

            var byId = scanned.ToDictionary(
                item => item.LineId.Handle.ToString(), StringComparer.OrdinalIgnoreCase);
            Annotate(ctx, plan.Steps.Select(step => byId[step.SegmentId]).ToArray(),
                Settings.GetBool(ConfigKeys.QuickLineFollow, true),
                Settings.GetBool(ConfigKeys.QuickLineHighlight, true),
                Settings.GetBool(ConfigKeys.QuickLineRestore, false));
        }

        internal static QuickLineEntry Annotate(CadContext ctx, IReadOnlyList<QuickLineCadSegment> segments,
            bool follow, bool highlight, bool restore)
        {
            ctx.Write($"\n[U1LX] 共 {segments.Count} 段。S 跳过，R 重复上次成功手填值，Z 定位。"
                + "Esc 结束，已填写段保留。");
            var entry = new QuickLineEntry();
            DrawingSearchView original = null;
            bool moved = false;
            if (restore)
            {
                try { original = DrawingSearchView.Capture(ctx); }
                catch (Autodesk.AutoCAD.Runtime.Exception) { }
            }
            try
            {
                for (int i = 0; i < segments.Count; ++i)
                {
                    var segment = segments[i];
                    if (segment.HasAmbiguousLabel)
                    {
                        entry.Skip();
                        ctx.Write($"\n[U1LX] 第 {i + 1} 段 #{segment.Key} 的毫米标归属不明确，已跳过。请用 XTRACE 核对。");
                        continue;
                    }
                    double? entered;
                    bool skip;
                    using (highlight ? new QuickLineHighlight(ctx, segment.LineId) : null)
                    {
                        if (!TryPromptMillimetres(ctx, segment, i + 1, segments.Count, entry, ref moved,
                                out entered, out skip)) break;
                    }
                    if (skip) entry.Skip();
                    else if (QuickLineCadService.TryWriteSegmentMillimetre(ctx, segment, entered,
                            out bool keptDimension))
                    {
                        entry.Accept(entered, keptDimension);
                        if (!keptDimension) ctx.Operation?.Transaction(OperationTransactionResult.Committed);
                    }
                    else
                    {
                        ctx.Write("\n[U1LX] " + QuickLineCadService.DescribeWriteFailure(ctx, segment)
                            + " 本段未写入。");
                        bool? retry = PromptRetry(ctx);
                        if (!retry.HasValue) break;
                        if (retry.Value)
                        {
                            --i;
                            continue;
                        }
                        entry.Skip();
                    }
                    if (follow && i + 1 < segments.Count)
                        moved |= QuickLineCadService.TryCenterView(ctx, segments[i + 1]);
                }
            }
            catch (Autodesk.AutoCAD.Runtime.Exception ex) when (ex.ErrorStatus == ErrorStatus.UserBreak) { }
            finally
            {
                if (moved && original != null)
                {
                    try { if (original.IsCurrent(ctx)) original.Restore(ctx); }
                    catch (Autodesk.AutoCAD.Runtime.Exception)
                    { ctx.Write("\n[U1LX] 无法返回原视图，已填写内容保留。"); }
                }
            }
            string summary = CompletionMessage(entry.Written, entry.KeptDimensions, segments.Count, entry.Skipped);
            ctx.Write(summary);
            if (entry.Written + entry.KeptDimensions + entry.Skipped < segments.Count)
                ctx.Operation?.Cancel(summary.Trim());
            else ctx.Operation?.Complete(summary.Trim());
            return entry;
        }

        internal static string CompletionMessage(int written, int keptDimensions, int total, int skipped = 0)
            => "\n[U1LX] 已填写 " + written + " / " + total + " 段"
                + (keptDimensions > 0 ? "，另有 " + keptDimensions + " 段保留原尺寸" : "")
                + (skipped > 0 ? "，跳过 " + skipped + " 段" : "") + "。";

        private static QuickLineTraversalPlan BuildPlan(QuickLineGraph graph,
            string startId, QuickLineCadSegment start, Point3d pickedPoint, CadContext ctx)
        {
            var click = new QuickLinePoint(pickedPoint.X, pickedPoint.Y);
            QuickLineTraversalPlan plan = QuickLineTraversal.CreatePlan(graph, startId, click);
            if (plan.ClickRegion != QuickLineClickRegion.Interior) return plan;

            var options = new PromptKeywordOptions(
                "\n[U1LX] 点击位置在线段中部,向哪端开始填写? ");
            options.Keywords.Add("Start", "Start", "起点端(Start)");
            options.Keywords.Add("End", "End", "终点端(End)");
            PromptResult choice = ctx.Ed.GetKeywords(options);
            if (choice == null || choice.Status != PromptStatus.OK)
                return null;
            var anchor = choice != null
                    && string.Equals(choice.StringResult, "End", StringComparison.OrdinalIgnoreCase)
                ? new QuickLinePoint(start.EndPoint.X, start.EndPoint.Y)
                : new QuickLinePoint(start.StartPoint.X, start.StartPoint.Y);
            return QuickLineTraversal.CreatePlan(graph, startId, anchor);
        }

        /// <summary>
        /// 回车返回空值，按原标注或图长处理。Esc 返回 false 结束遍历。
        /// 格式输错(Error)只重试本段,不再退出整个遍历——否则用户一次
        /// 手滑就要重新扫描整张图。
        /// </summary>
        private static bool TryPromptMillimetres(CadContext ctx,
            QuickLineCadSegment segment, int index, int total, QuickLineEntry entry, ref bool moved,
            out double? entered, out bool skip)
        {
            entered = null;
            skip = false;
            double current = segment.LabelMillimetres ?? segment.Length;
            var options = new PromptDoubleOptions(
                $"\n[U1LX] ({index}/{total}) 线段 "
                + segment.LineId.Handle + " 距离(mm) <"
                + DefaultAction(segment.LabelMillimetres.HasValue, current) + ">")
            {
                AllowNegative = false, AllowZero = false, AllowNone = true, UseDefaultValue = false
            };
            options.Keywords.Add("S", "S", "跳过(S)");
            if (entry.LastInput.HasValue) options.Keywords.Add("R", "R", entry.RepeatLabel);
            options.Keywords.Add("Z", "Z", "定位(Z)");
            while (true)
            {
                PromptDoubleResult result = ctx.Ed.GetDouble(options);
                if (result == null) return false;
                if (result.Status == PromptStatus.None) return true;
                if (result.Status == PromptStatus.Keyword)
                {
                    switch ((result.StringResult ?? "").ToUpperInvariant())
                    {
                        case "S":
                            skip = true;
                            return true;
                        case "R" when entry.LastInput.HasValue:
                            entered = entry.LastInput.Value;
                            return true;
                        case "Z":
                            if (QuickLineCadService.TryCenterView(ctx, segment)) moved = true;
                            else ctx.Write("\n[U1LX] 当前视口无法定位，请继续填写或跳过。");
                            continue;
                    }
                }
                if (result.Status == PromptStatus.OK && result.Value > 0 && !double.IsInfinity(result.Value))
                {
                    entered = result.Value;
                    return true;
                }
                if (result.Status != PromptStatus.Error && result.Status != PromptStatus.OK
                    && result.Status != PromptStatus.Keyword) return false;
                ctx.Write("\n[U1LX] 请输入大于 0 的距离(mm)，S 跳过，Esc 结束。");
            }
        }

        internal static string DefaultAction(bool hasLabel, double current)
            => hasLabel ? "回车保留 " + QuickLineMillimeterText.Format(current)
                : "回车按图长 " + QuickLineMillimeterText.Format(current) + " 新建";

        // true 重试当前段，false 跳过，null 结束遍历。失败段绝不计入已填写数。
        private static bool? PromptRetry(CadContext ctx)
        {
            var action = new PromptKeywordOptions("\n[U1LX] 处理本段（Esc 结束）")
                { AllowNone = true };
            action.Keywords.Add("Skip", "Skip", "跳过(S)");
            action.Keywords.Add("Retry", "Retry", "重新输入(R)");
            action.Keywords.Default = "Skip";
            PromptResult choice = ctx.Ed.GetKeywords(action);
            if (choice.Status == PromptStatus.None) return false;
            if (choice.Status != PromptStatus.OK) return null;
            return string.Equals(choice.StringResult, "Retry", StringComparison.OrdinalIgnoreCase);
        }
    }
}
