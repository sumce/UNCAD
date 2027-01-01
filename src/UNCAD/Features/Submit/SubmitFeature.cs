using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;
using Autodesk.AutoCAD.EditorInput;
using UNCAD.Cad;
using UNCAD.Cad.Frame;
using UNCAD.Core.Contracts;
using UNCAD.Core.Fill;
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
                ctx.Operation?.Cancel("未选择图框，未提交 Excel");
                return;
            }

            FrameRegionCollection regions = FrameRegionCollector.Collect(ctx, selected);
            if (regions.Errors.Count > 0)
            {
                foreach (string error in regions.Errors)
                    ctx.Write("\n[U1S] 图框识别失败: " + error);
                ctx.Operation?.Fail("U1S 图框识别失败，Excel 未写入："
                    + string.Join("；", regions.Errors));
                return;
            }
            if (regions.Groups.Count == 0)
            {
                ctx.Write("\n[U1S] 未找到有效图框（" + FrameRegionCollector.SupportedFrameDescription + "）。");
                ctx.Operation?.Fail("U1S 未找到有效图框，Excel 未写入");
                return;
            }

            var deliveryInputs = new DeliveryInputs();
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
                    UpstreamId = record.Fr,
                    Handle = region.Handle
                });
                ctx.Write("\n[U1S] 预检图框 " + region.Handle + "："
                    + record.MachineId + " / " + record.DeviceName + "，清单 "
                    + record.Materials.Count + " 项（含当前 M 数量）。");
            }
            AutomaticSubmissionWriteResult result;
            string outputRoot;
            CircuitCoverageReport coverage;
            try
            {
                AutomaticSubmissionService.ValidateIdentityKeys(identities);
                // 整机校验与输出固定在同一代台账；快照变化时在写盘前中止。
                bool allowed = CircuitCoverageGuard.Ensure(ctx, CommandIds.Submit, identities,
                    out var pinnedWorkbookRows, out coverage, out var workbook);
                CircuitCoverageGuard.RecordSelection(ctx.Operation, identities, coverage);
                if (!allowed)
                {
                    // #32/#34：校验阻止时不得把未提交记成成功；报告里带状态/来源/原因。
                    ctx.Write("\n[U1S] 整机回路校验未通过，提交已中止，Excel 未修改。");
                    ctx.Operation?.Fail(coverage.LogDetail
                        + "；提交边界=CAD 图纸未修改，Excel 未写入（" + coverage.StateLabel + "）");
                    return;
                }
                deliveryInputs.RequireRefresh(workbook);
                // Resolve the preview with exactly the BOQ identity policy. Leave
                // the raw CAD records intact for the post-confirmation comparison.
                var preview = records.Select(frame => new SubmissionRecord
                {
                    MachineId = frame.MachineId, DeviceName = frame.DeviceName,
                    CircuitKey = frame.CircuitKey, Fr = frame.Fr
                }).ToList();
                BoqDeviceLabels.Apply(preview, pinnedWorkbookRows, coverage.IsVerifiedPass, null);
                outputRoot = AutomaticSubmissionService.PrepareTargetPath(
                    records.Select(record => record.MachineId));
                var revisions = AutomaticSubmissionService.CaptureTargetRevisions(outputRoot,
                    records.Select(record => record.MachineId));
                for (int i = 0; i < records.Count; i++)
                {
                    var frame = records[i];
                    ctx.Write("\n[U1S] " + regions.Groups[i].Handle + " / " + frame.MachineId
                        + " / " + frame.DeviceName + " / 上游 " + preview[i].UpstreamId);
                    foreach (var item in frame.Materials)
                        ctx.Write("\n  " + item.Number + " " + item.Code + " " + item.Name
                            + " " + item.Description + " × " + item.Quantity + " " + item.Unit);
                }
                foreach (var revision in revisions)
                    ctx.Write("\n[U1S] 目标 " + revision.FullPath);
                var prompt = new PromptKeywordOptions("\n[U1S] 台账刷新 UTC " + workbook.LastRefreshUtc
                    + "，整机校验" + coverage.StateLabel + "。已核对本次 " + records.Count
                    + " 个图框、数量和目标，确认提交 BOQ？") { AllowNone = true };
                prompt.Keywords.Add("Submit", "Submit", "提交(S)");
                prompt.Keywords.Add("Cancel", "Cancel", "取消(C)");
                prompt.Keywords.Default = "Cancel";
                var choice = ctx.Ed.GetKeywords(prompt);
                if (choice.Status != PromptStatus.OK || choice.StringResult != "Submit")
                {
                    ctx.Write("\n[U1S] 未确认，Excel 未修改。");
                    ctx.Operation?.Cancel("未确认本次 BOQ 交付");
                    return;
                }
                using (var delivery = deliveryInputs.Begin(workbook, outputRoot))
                    result = AutomaticSubmissionService.Write(ctx, outputRoot,
                        regions.Groups.Select(region => region.EntityIds.ToArray()),
                        coverage.IsVerifiedPass, pinnedWorkbookRows, delivery, records, revisions);
            }
            catch (System.Exception ex)
            {
                Log.Error("U1S 提交失败", ex);
                ctx.Write("\n[U1S] 提交已中止，CAD 图纸未修改：\n[U1S]   " + ex.Message);
                // #34：异常被本方法吞掉后 CommandBase 仍会补记 SUCCESS——这里先落 FAILED。
                ctx.Operation?.Fail("U1S 提交失败，CAD 图纸未修改，Excel 输出失败，请核对输出目录", ex);
                return;
            }
            foreach (string path in (result.FilePath ?? "").Split(
                new[] { "; " }, System.StringSplitOptions.RemoveEmptyEntries))
                ctx.Operation?.Output("BOQ", path);
            // #32/#34：成功只在 Excel 实际写入后记录；覆盖状态与校验结果一并落盘
            // （关闭整机校验时明确写"未校验"，不冒充"已通过"）。
            ctx.Operation?.Complete(coverage.LogDetail
                + "；提交边界=CAD 图纸未修改，Excel 已写入（图框 " + result.RecordCount
                + " 个，清单 " + result.MaterialCount + " 项）");
            ctx.Write("\n[U1S] 提交完成：图框 " + result.RecordCount + " 个，清单 "
                + result.MaterialCount + " 项；输出目录: " + outputRoot
                + "；Excel: " + result.FilePath + "。CAD 图纸未修改。");
        }
    }
}
