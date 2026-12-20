using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.Geometry;
using UNCAD.Cad;
using UNCAD.Cad.QuickLine;
using UNCAD.Core.Fill;
using UNCAD.Infra;
using UNCAD.UI;

namespace UNCAD.Features.Fill
{
    /// <summary>
    /// 批量 U1U 的“设备内预留最少 100mm”提醒（2026-12-08 用户口径，D-061）：
    /// 在设备内预留窗确认之后，把 0（没有记录/留空）或低于最少值的图框点名进
    /// 批量结果窗备注与操作日志；只提醒，不自动填值、不阻止写入。
    /// 独立成阶段类，使预留提醒与批量写入协调器的职责保持清晰。
    /// </summary>
    internal static class BatchReserveReminderStage
    {
        // 只用本批图框的已知边界定位，不能靠机台或同名回路猜测目标。
        internal static bool TryLocate(CadContext ctx, IEnumerable<BatchFillUpdatePlan> plans, string handle)
        {
            if (ctx?.Doc == null || string.IsNullOrWhiteSpace(handle)
                || ctx.Doc != Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument)
                return false;
            FrameRegionGroup region = plans.FirstOrDefault(plan => string.Equals(
                plan.ReserveIssue?.FrameHandle, handle, StringComparison.OrdinalIgnoreCase))?.Region;
            var box = region?.Boundary;
            if (box == null || region.FrameId.IsNull || !region.FrameId.IsValid || region.FrameId.IsErased)
                return false;
            return QuickLineCadService.TryCenterView(ctx, new Point3d(
                (box.MinX + box.MaxX) / 2, (box.MinY + box.MaxY) / 2, region.Elevation));
        }

        internal static void Append(IEnumerable<BatchFillUpdatePlan> plans)
        {
            foreach (BatchFillUpdatePlan plan in plans
                ?? Array.Empty<BatchFillUpdatePlan>())
            {
                if (plan?.Reserve == null || plan.Review == null
                    || !plan.Review.RequireDeviceReserveMinimum) continue;
                plan.ReserveIssue = Create(plan.Machine?.MachineId, plan.Machine?.CircuitName,
                    plan.Machine?.Fr, plan.Region?.Handle, plan.Review.DeviceReserveMm);
                if (plan.ReserveIssue != null)
                    Log.Info("[U1U] " + plan.ReserveIssue.Detail);
            }
        }

        internal static BatchReserveIssue Create(string machine, string circuit, string upstream,
            string handle, string text)
        {
            if (!(DeviceReserveMinimum.TryParseReserve(text) is double value))
                return new BatchReserveIssue(machine, circuit, CircuitIdentityKey.UpstreamDisplay(upstream),
                    handle, null, "设备内预留无效，请核对 0 至 100000 mm 的预留值。");
            if (!DeviceReserveMinimum.IsBelowMinimum(value)) return null;
            return new BatchReserveIssue(machine, circuit, CircuitIdentityKey.UpstreamDisplay(upstream), handle, value,
                DeviceReserveMinimum.BuildReminder(value));
        }
    }
}
