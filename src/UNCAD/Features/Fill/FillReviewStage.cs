using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;
using UNCAD.Cad;
using UNCAD.Cad.Frame;
using UNCAD.Core.Excel;
using UNCAD.Core.Fill;
using UNCAD.Core.Text;
using UNCAD.Infra;
using UNCAD.UI;

namespace UNCAD.Features.Fill
{
    /// <summary>
    /// 阶段5「评审」：清单确认窗的展示与确认后校验——U1U 身份锁定（不允许在
    /// 更新时改机台 ID/设备名）、空清单二次确认、表格可写容量核对，以及
    /// 更新对比条目的构造。从 FillFeature 拆出：单框与批量 U1U 的对比/校验
    /// 口径必须一致（BatchFillUpdateCoordinator 复用 BuildCompareItem）。
    /// </summary>
    internal static class FillReviewStage
    {
        /// <summary>展示非模态清单评审；窗口关闭并确认后，由会话在 CAD 命令上下文继续。</summary>
        internal static void ShowReview(CadContext ctx, FillReviewData review,
            BoqCatalogIndex catalog, FillPlanningOptions planning, bool updateMode,
            string path, FillWorkbookSnapshot workbook,
            Func<FillReviewData, bool> commit, FillRouteInspection routeInspection = null,
            bool hasReserveMarker = false, string frameHandle = "")
        {
            var window = new FillReviewWindow(review, catalog, planning, updateMode,
                routeInspection?.LayerCorrectionText, hasReserveMarker,
                updateMode ? routeInspection?.Location : null, routeInspection?.Preview?.DirectionResolved == true);
            if (updateMode) FillRouteWeb.Attach(window, review, routeInspection, frameHandle);
            FillReviewSession.Show(ctx, window, window.ReviewStatus, () => window.Confirmed,
                () =>
                {
                    if (updateMode && routeInspection != null)
                        routeInspection.AvoidAnnotations = window.AvoidAnnotations;
                    return commit(window.Data);
                }, path, workbook,
                updateMode ? CommandIds.FillUpdate : CommandIds.Fill);
        }

        /// <summary>
        /// U1U 身份锁定：更新模式下不允许在确认窗改机台 ID 或设备名称，
        /// 且确认后的身份必须仍匹配评审前所选的快照行。
        /// </summary>
        internal static bool ValidateIdentityAfterReview(CadContext ctx, bool updateMode,
            string updateMachineId, string updateDeviceName, string updateCircuitKey,
            FillReviewData review, FillWorkbookSnapshot workbook)
        {
            if (updateMode && (!IdentityTextNormalizer.Equals(updateMachineId,
                    review.Machine?.MachineId)
                || !IdentityTextNormalizer.Equals(updateDeviceName,
                    review.Machine?.CircuitName)))
            {
                MessageBox.Show(new WindowWrapper(
                        Autodesk.AutoCAD.ApplicationServices.Application.MainWindow.Handle),
                    "U1U 不允许在更新清单时修改机台 ID 或设备名称。请使用 U1F 为新身份建立清单。",
                    "U1U 身份锁定", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
            if (updateMode && !ExistingFillIdentityResolver.ValidateReviewedCircuit(
                    updateCircuitKey, review.Machine, workbook.FindRows(review.Machine?.MachineId),
                    out string identityError))
            {
                ctx.Write("\n[U1U] " + identityError);
                return false;
            }
            return true;
        }

        internal static bool ConfirmChangedBoqTarget(string path)
            => MessageBox.Show(new WindowWrapper(
                    Autodesk.AutoCAD.ApplicationServices.Application.MainWindow.Handle),
                "评审后需要写入新的 BOQ 目标，请核对文件路径：\r\n" + path
                    + "\r\n\r\n确认后将更新这份清单。选择“否”将取消本次图纸和清单写入。",
                "U1F 确认清单目标", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2) == DialogResult.Yes;

        /// <summary>
        /// 写入前的最后两道确认：空清单必须明确同意“只清空模板数据区”，
        /// 清单行数不得超过所选表格实际可写容量。返回 false 表示用户中止
        /// 或容量不足（此时已弹窗说明）。
        /// </summary>
        internal static bool ConfirmRowsAndCapacity(CadContext ctx,
            List<TableFillRow> tableRows, FillSelection selection,
            FillRuntimeOptions options, out int tableCapacity)
        {
            if (tableRows.Count == 0
                && MessageBox.Show(new WindowWrapper(
                        Autodesk.AutoCAD.ApplicationServices.Application.MainWindow.Handle),
                    "当前没有要生成的清单项。继续将只清空模板数据区，不写入新清单。",
                    "清单空清单确认", MessageBoxButtons.YesNo,
                    MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2)
                != DialogResult.Yes)
            {
                tableCapacity = 0;
                ctx.Operation?.Cancel("已取消清空模板数据区，图纸与清单均未修改。");
                return false;
            }
            tableCapacity = FillPlanningStage.ResolveWriteCapacity(ctx,
                selection.TableIds, options.StartRow, options.ClearRows);
            if (tableRows.Count > tableCapacity)
            {
                MessageBox.Show(new WindowWrapper(
                        Autodesk.AutoCAD.ApplicationServices.Application.MainWindow.Handle),
                    "清单共 " + tableRows.Count + " 项，所选表格实际可写范围只有 "
                    + tableCapacity + " 行。请删除部分清单项，或在 U1SET 中调整起始行和清除行数。",
                    "清单表格容量不足", MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
                ctx.Operation?.Fail("清单表格容量不足，图纸与清单均未修改。");
                return false;
            }
            return true;
        }

        internal static FillUpdateCompareItem BuildCompareItem(MachineRow machine,
            List<TableFillRow> plannedRows, List<TableFillRow> existingRows,
            FrameInfoJsonRecord previous, string selectedHandle,
            string legacyLastUpdated = "", CableReserveInfo reserve = null,
            FillReviewData finalReview = null,
            double cableLengthDiffThresholdMeters = CableLengthReferencePolicy.DefaultDiffThresholdMeters,
            string currentDeviceBlockName = "")
        {
            bool hasHistory = previous != null
                && (!string.IsNullOrWhiteSpace(previous.LastModifiedUtc)
                    || !string.IsNullOrWhiteSpace(previous.LastModifiedUser)
                    || !string.IsNullOrWhiteSpace(previous.MachineId));
            string lastUpdated = "";
            if (hasHistory
                && DateTime.TryParse(previous.LastModifiedUtc,
                    System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.RoundtripKind,
                    out DateTime parsed))
                lastUpdated = parsed.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
            if (lastUpdated.Length == 0) lastUpdated = legacyLastUpdated ?? "";
            var rowDiffs = FillRowDiffBuilder.Build(existingRows, plannedRows);
            Tuple<List<FillRowDiff>, List<FillRowDiff>> sides =
                FillRowDiffBuilder.BuildSides(existingRows, plannedRows);
            List<FrameInfoJsonChange> fieldChanges = new List<FrameInfoJsonChange>();
            if (finalReview != null)
            {
                FrameInfoJsonRecord projected = FrameInfoJsonRecordUpdater.Update(
                    previous, machine, finalReview, CommandIds.FillUpdate,
                    DateTime.UtcNow, null, reserve);
                fieldChanges = (projected.Changes ?? new List<FrameInfoJsonChange>())
                    .Where(change => change != null
                        && string.Equals(change.TimestampUtc,
                            projected.LastModifiedUtc, StringComparison.Ordinal)
                        && string.Equals(change.Command, CommandIds.FillUpdate,
                            StringComparison.Ordinal))
                    .ToList();
            }
            string trimmedDeviceBlock = (currentDeviceBlockName ?? "").Trim();
            string targetCircuit = (machine?.CircuitName ?? "").Trim();
            if (trimmedDeviceBlock.Length > 0 && targetCircuit.Length > 0
                && !string.Equals(trimmedDeviceBlock, targetCircuit, StringComparison.Ordinal))
            {
                fieldChanges.Add(new FrameInfoJsonChange
                {
                    Command = CommandIds.FillUpdate,
                    Field = "DeviceBlockName",
                    Before = trimmedDeviceBlock,
                    After = targetCircuit,
                    Note = "自动更新设备块 DEVICENAME 为表格名称"
                });
            }
            return new FillUpdateCompareItem
            {
                MachineId = machine.MachineId ?? "",
                DeviceName = machine.CircuitName ?? "",
                // D-056：密排帧行直接展示上游编号/厂务开关，同名回路一眼可辨。
                UpstreamId = machine.Fr ?? "",
                FacilitySwitch = machine.FacilitySwitch ?? "",
                FrameHandle = selectedHandle ?? "",
                LastUpdatedText = lastUpdated,
                LastUpdatedUser = hasHistory ? previous.LastModifiedUser ?? "" : "",
                HasHistory = hasHistory || !string.IsNullOrWhiteSpace(lastUpdated),
                AddedCount = rowDiffs.Count(diff =>
                    diff.Status == FillRowDiff.StatusAdded),
                RemovedCount = rowDiffs.Count(diff =>
                    diff.Status == FillRowDiff.StatusRemoved),
                QuantityChangedCount = rowDiffs.Count(diff =>
                    diff.Status == FillRowDiff.StatusQuantity),
                PreviousRows = sides.Item1,
                PlannedRows = sides.Item2,
                FieldChanges = fieldChanges,
                CableCard = BuildCableCard(previous, reserve, machine?.CableLength,
                    finalReview?.CableMeters, cableLengthDiffThresholdMeters)
            };
        }

        /// <summary>
        /// 电缆长度卡片（2026-11-04 用户要求）：本次构成 = 实测 + 盘内（箱内）
        /// 预留 + 设备内预留 + 业主预留 = 总长，附上次总长与差值。reserve 为
        /// null（无实测长度等）时返回 null，卡片隐藏。上次总长来自
        /// frameinfo_json 的 TotalCableM；复制框记录已被句柄校验拒掉，不会
        /// 显示别的图框的旧总长。
        /// </summary>
        internal static CableLengthCard BuildCableCard(FrameInfoJsonRecord previous,
            CableReserveInfo reserve, string referenceCableMeters = null,
            string reviewCableMeters = null,
            double diffThresholdMeters = CableLengthReferencePolicy.DefaultDiffThresholdMeters)
        {
            if (reserve == null) return null;
            var card = new CableLengthCard
            {
                NewTotal = TextFormatter.FormatNum(reserve.TotalMeters) + " m"
            };
            CableLengthReferenceEvaluation refEval = CableLengthReferencePolicy.Evaluate(
                referenceCableMeters,
                !string.IsNullOrWhiteSpace(reviewCableMeters)
                    ? reviewCableMeters : TextFormatter.FormatNum(reserve.TotalMeters),
                diffThresholdMeters);
            if (refEval.HasReference)
            {
                card.ReferenceCableMeters = refEval.ReferenceMeters.HasValue
                    ? refEval.ReferenceText + " m" : refEval.ReferenceText;
                card.ReferenceDiffExceeded = refEval.ExceedsThreshold;
                card.ReferenceDiffText = refEval.ExceedsThreshold
                    ? "领线偏差 " + refEval.DeltaText + "（>"
                        + TextFormatter.FormatNum(refEval.ThresholdMeters) + "m）"
                    : "";
            }
            string previousTotal = ((previous?.TotalCableM) ?? "").Trim()
                .TrimEnd('m', 'M').Trim();
            if (previousTotal.Length > 0 && double.TryParse(previousTotal,
                    System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out double previousMeters))
            {
                card.PreviousTotal = TextFormatter.FormatNum(previousMeters) + " m";
                double delta = reserve.TotalMeters - previousMeters;
                card.DeltaChanged = Math.Abs(delta) >= 0.05;
                card.Delta = card.DeltaChanged
                    ? (delta > 0 ? "+" : "−")
                        + TextFormatter.FormatNum(Math.Abs(delta)) + " m"
                    : "无变化";
            }
            string panelLabel = string.IsNullOrWhiteSpace(reserve.PanelReserveLabel)
                ? "盘内/箱内" : reserve.PanelReserveLabel;
            card.Components.Add(new CableComponentRow("实测",
                TextFormatter.FormatNum(reserve.MeasuredMeters) + " m", false));
            card.Components.Add(new CableComponentRow(panelLabel + "预留",
                "+" + TextFormatter.FormatNum(reserve.PanelReserveMillimeters / 1000d)
                    + " m", false));
            card.Components.Add(new CableComponentRow("设备内预留",
                "+" + TextFormatter.FormatNum(reserve.DeviceReserveMillimeters / 1000d)
                    + " m", false));
            card.Components.Add(new CableComponentRow("业主预留",
                "+" + TextFormatter.FormatNum(reserve.OwnerReserveMillimeters / 1000d)
                    + " m", false));
            card.Components.Add(new CableComponentRow("总长", card.NewTotal, true));
            return card;
        }
    }
}
