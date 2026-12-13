using System;
using System.Collections.Generic;
using UNCAD.Core.Fill;
using UNCAD.Infra;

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
        internal static void Append(IEnumerable<BatchFillUpdatePlan> plans)
        {
            foreach (BatchFillUpdatePlan plan in plans
                ?? Array.Empty<BatchFillUpdatePlan>())
            {
                if (plan?.Reserve == null || plan.Review == null
                    || !plan.Review.RequireDeviceReserveMinimum) continue;
                string reminder = DeviceReserveMinimum.BuildReminderFromText(
                    plan.Review.DeviceReserveMm);
                if (reminder.Length == 0) continue;
                plan.Notes.Add(reminder);
                Log.Info("[U1U] " + (plan.Machine?.MachineId ?? "") + " "
                    + (plan.Machine?.CircuitName ?? "") + "：" + reminder);
            }
        }
    }
}
