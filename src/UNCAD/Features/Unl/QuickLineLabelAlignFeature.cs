using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;
using UNCAD.Cad;
using UNCAD.Cad.QuickLine;
using UNCAD.Core.Contracts;
using UNCAD.Core.Geometry;
using UNCAD.Core.Text;
using UNCAD.Infra;

namespace UNCAD.Features.Unl
{
    /// <summary>
    /// D-058：U1UL 毫米标归位。把毫米标「离线的距离」和「角度」按 U1SET 的偏移
    /// 归到线段上：距离＝偏移值，角度＝与线段平行；毫米标现在在哪一侧就留在
    /// 哪一侧（用户手动挪到另一侧的不挪回去），沿线方向的位置也保持。
    /// D-059：带关联的毫米标直接处理。按位置匹配的旧标通过线段或图框选择，不补写关联。
    /// 选图框＝处理整框；选线段或毫米标＝只处理它们。一个事务，一次 U 整体撤销。
    /// </summary>
    [Feature("unl-label-align", "毫米标归位",
        Commands = CommandIds.LineLabelAlignFeatureCommands,
        Description = "毫米标离线的距离和角度随线段归位，所在侧保持不变")]
    public sealed class QuickLineLabelAlignFeature : CommandBase
    {
        private const int HandlesShown = 6;

        [CommandMethod(CommandIds.LineLabelAlign)]
        public void AlignLabels() => Run();

        protected override void Execute(CadContext ctx) => Align(ctx);

        private static void Align(CadContext ctx)
        {
            ProductMetadata.EnsureCommandAllowed(CommandIds.LineLabelAlign);
            FillDrawingStyleSettings settings = FillDrawingStyleSettings.Capture();
            bool centered = settings.CableTextPosition == "0";
            bool defaultAbove = settings.CableTextPosition == "2";
            ctx.Write("\n[U1UL] 无关联旧标请选相邻线段或图框。符合位置条件的旧标也会归位，不补写关联。");
            ObjectId[] selected;
            try
            {
                selected = SelectionService.PickFirstOrPrompt(ctx,
                    "\n[U1UL] 选择线段、已关联毫米标或图框（选图框将处理整框）: ",
                    new TypedValue(0, "LINE,LWPOLYLINE,TEXT,MTEXT,INSERT"));
            }
            catch (Autodesk.AutoCAD.Runtime.Exception ex)
                when (ex.ErrorStatus == ErrorStatus.UserBreak)
            {
                ctx.Operation?.Cancel("已取消选择毫米标");
                return;
            }
            if (selected == null || selected.Length == 0)
            {
                ctx.Write("\n[U1UL] 未选择对象，图纸未修改。");
                ctx.Operation?.Cancel("未选择对象");
                return;
            }

            // 选了图框就按图框边界取线段；否则按直接选中的线段、以及选中毫米标
            // 所关联的线段。预选集不过滤类型，这里逐个认。
            FrameRectangle[] boundaries = null;
            var selectedLines = new HashSet<ObjectId>();
            var selectedLabels = new Dictionary<ObjectId, string>();
            using (Transaction transaction = ctx.Db.TransactionManager.StartTransaction())
            {
                FrameRegionCollection regions = FrameRegionCollector.Collect(ctx, selected);
                if (regions.Groups.Count > 0)
                    boundaries = regions.Groups.Where(group => group.Boundary != null)
                        .Select(group => group.Boundary).ToArray();
                foreach (ObjectId id in selected)
                {
                    Entity entity;
                    try
                    {
                        entity = transaction.GetObject(id, OpenMode.ForRead, false) as Entity;
                    }
                    catch
                    {
                        continue;
                    }
                    if (entity == null || entity.IsErased) continue;
                    if (entity is Curve)
                        selectedLines.Add(id);
                    else if (entity is DBText || entity is MText)
                    {
                        string owner = QuickLineMetadataStore.ReadAssociatedLineHandle(entity);
                        selectedLabels[id] = owner;
                    }
                }
                transaction.Commit();
            }
            bool wholeFrames = boundaries != null && boundaries.Length > 0;

            IReadOnlyList<QuickLineCadSegment> scanned = QuickLineCadService.Scan(ctx,
                new QuickLineScanOptions
                {
                    IncludeUnlabelled = true,
                    FrameBoundaries = wholeFrames ? boundaries : FrameRegionCollector.RouteBoundaries(ctx),
                    KeepUnframedSegments = !wholeFrames
                });
            List<QuickLineCadSegment> targets = wholeFrames
                ? scanned.ToList()
                // 按实际选中的标签 ID 回查；无关联旧标仍须通过归位器的距离与角度复核。
                : scanned.Where(item => selectedLines.Contains(item.LineId)
                    || (selectedLabels.TryGetValue(item.LabelId, out string owner)
                        && (item.IsGeometricLabel
                            || string.Equals(owner, item.LineId.Handle.ToString(),
                                StringComparison.OrdinalIgnoreCase)))).ToList();
            int ambiguous = targets.RemoveAll(segment => segment.HasAmbiguousLabel);
            if (ambiguous > 0)
                ctx.Write($"\n[U1UL] 已跳过 {ambiguous} 段归属不明确的毫米标。请用 XTRACE 核对。");
            if (targets.Count == 0)
            {
                ctx.Write("\n[U1UL] 未找到可归位的线段，图纸未修改。旧标请改选相邻线段或所在图框。");
                ctx.Operation?.Fail("未找到可归位的线段");
                return;
            }

            ConfigPrinter.Print(ctx, "U1UL",
                ("离线距离", centered ? "居中压线"
                    : TextFormatter.FormatNum(settings.CableTextOffset)),
                ("角度", "与线段平行"),
                ("所在侧", "保持毫米标现状"));
            QuickLineLabelAlignResult result = QuickLineLabelAlignService.Apply(ctx,
                targets, settings.CableTextOffset, centered, defaultAbove);
            if (result == null)
            {
                ctx.Write("\n[U1UL] 毫米标定位或写入失败，图纸未修改。");
                ctx.Operation?.Fail("毫米标定位或写入失败，图纸未修改");
                return;
            }
            ctx.Operation?.Transaction(OperationTransactionResult.Committed);
            ctx.Write("\n[U1UL] 已归位 " + result.Moved + " 个毫米标（离线距离、角度随线段，"
                + "所在侧保持不变）；另有 " + result.Unchanged + " 个已在位未动。"
                + (result.MovedByPosition > 0
                    ? "其中 " + result.MovedByPosition
                        + " 个没有关联元数据，是按位置认领的（贴在线段旁、角度相近）。" : "")
                + "一次 U 可整体撤销。");
            if (result.PositionRejected > 0)
                ctx.Write("\n[U1UL] " + result.PositionRejected
                    + " 个毫米标只靠位置匹配、而且离线段太远或角度差太多，未动"
                    + "（须在沿线范围内，离线距离不超过 4 倍字高与 300 图形单位两者中的较大值，夹角不超过 10°）。");
            if (result.SkippedHandles.Count > 0)
            {
                ctx.Write("\n[U1UL] " + result.WithoutLabel + " 段线段没有毫米标，未处理：句柄 "
                    + string.Join("、", result.SkippedHandles.Take(HandlesShown))
                    + (result.SkippedHandles.Count > HandlesShown
                        ? " 等 " + result.SkippedHandles.Count + " 段" : string.Empty));
            }
            ctx.Operation?.Complete("归位 " + result.Moved + " 个，已在位 " + result.Unchanged
                + " 个，位置不符 " + result.PositionRejected + " 个，无标 " + result.WithoutLabel + " 段");
        }
    }
}
