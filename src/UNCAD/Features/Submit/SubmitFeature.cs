using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Runtime;
using UNCAD.Cad;
using UNCAD.Cad.Frame;
using UNCAD.Core.Contracts;
using UNCAD.Core.Submission;
using UNCAD.Features.Shared;
using UNCAD.Infra;

namespace UNCAD.Features.Submit
{
    /// <summary>Submits current CAD frame tables to BOQ Excel without changing the drawing.</summary>
    [Feature("submit", "提交当前图框清单", Commands = CommandIds.SubmitFeatureCommands,
        Description = "只读取图框属性和当前清单，将项目编码、数量及米数提交到 BOQ")]
    public sealed class SubmitFeature : CommandBase
    {
        [CommandMethod(CommandIds.Submit, CommandFlags.UsePickSet)]
        public void SubmitCurrentFrames() => Run();

        protected override void Execute(CadContext ctx)
        {
            ProductMetadata.EnsureCommandAllowed(CommandIds.Submit);
            ObjectId[] selected = SelectionService.PickFirstOrPrompt(ctx,
                "\n请框选或点选需要提交的图框（" + FrameRegionCollector.SupportedFrameDescription + "）: ",
                new TypedValue(0, "INSERT"));
            if (selected == null || selected.Length == 0)
            {
                ctx.Write("\n[U1S] 未选择图框，未提交 Excel。");
                return;
            }

            FrameRegionCollection regions = FrameRegionCollector.Collect(ctx, selected);
            if (regions.Errors.Count > 0)
            {
                foreach (string error in regions.Errors)
                    ctx.Write("\n[U1S] 图框识别失败: " + error);
                return;
            }
            if (regions.Groups.Count == 0)
            {
                ctx.Write("\n[U1S] 未找到有效图框（" + FrameRegionCollector.SupportedFrameDescription + "）。");
                return;
            }

            var identities = new List<UNCAD.Core.Fill.CircuitSelection>();
            IReadOnlyList<SubmissionRecord> records = FrameIdentityReader.ReadAll(ctx,
                regions.Groups);
            for (int index = 0; index < regions.Groups.Count; index++)
            {
                FrameRegionGroup region = regions.Groups[index];
                SubmissionRecord record = records[index];
                if (record.Materials.Count == 0)
                    throw new InvalidDataException("图框 " + region.Handle
                        + " 的当前清单没有可提交项目，Excel 未修改。");
                // D-056：身份带上回路身份键，同名回路的整机校验不塌缩。
                identities.Add(new UNCAD.Core.Fill.CircuitSelection
                {
                    MachineId = record.MachineId,
                    CircuitName = record.DeviceName,
                    CircuitKey = record.CircuitKey,
                    UpstreamId = record.Fr
                });
                ctx.Write("\n[U1S] 预检图框 " + region.Handle + "："
                    + record.MachineId + " / " + record.DeviceName + "，清单 "
                    + record.Materials.Count + " 项（含当前 M 数量）。");
            }
            AutomaticSubmissionService.ValidateIdentityKeys(identities);
            AutomaticSubmissionWriteResult result;
            string outputRoot;
            try
            {
                // 整机校验与输出固定在同一代台账；快照变化时在写盘前中止。
                if (!CircuitCoverageGuard.Ensure(ctx, CommandIds.Submit, identities,
                    out var pinnedWorkbookRows)) return;
                outputRoot = AutomaticSubmissionService.PrepareTargetPath(
                    records.Select(record => record.MachineId));
                result = AutomaticSubmissionService.Write(ctx, outputRoot,
                    regions.Groups.Select(region => region.EntityIds.ToArray()),
                    pinnedWorkbookRows);
            }
            catch (System.Exception ex)
            {
                Log.Error("U1S 提交失败", ex);
                ctx.Write("\n[U1S] 提交已中止，CAD 图纸未修改：\n[U1S]   " + ex.Message);
                return;
            }
            foreach (UNCAD.Core.Fill.CircuitSelection identity in identities)
                ctx.Operation?.Machine(identity.MachineId, identity.CircuitName);
            foreach (string path in (result.FilePath ?? "").Split(
                new[] { "; " }, System.StringSplitOptions.RemoveEmptyEntries))
                ctx.Operation?.Output("BOQ", path);
            ctx.Write("\n[U1S] 提交完成：图框 " + result.RecordCount + " 个，清单 "
                + result.MaterialCount + " 项；输出目录: " + outputRoot
                + "；Excel: " + result.FilePath + "。CAD 图纸未修改。");
        }
    }
}
