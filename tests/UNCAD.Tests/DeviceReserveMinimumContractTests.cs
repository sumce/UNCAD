using System;
using System.IO;
using System.Linq;
using Xunit;

namespace UNCAD.Tests
{
    /// <summary>
    /// 2026-12-08 用户口径“设备内预留最少 100mm”的接线契约：U1U 单框与批量都
    /// 在清单确认窗 / 设备内预留窗 / 结果备注里提醒；U1F 保持原口径不提醒。
    /// 行为细节由 DeviceReserveMinimumTests 与两个窗口测试覆盖。
    /// </summary>
    public sealed class DeviceReserveMinimumContractTests
    {
        [Fact]
        public void SingleFrameU1u_WiresTheReminderIntoTheReviewWindow()
        {
            string windowXaml = Read("src", "UNCAD", "UI", "Wpf",
                "FillReviewWindow.xaml");
            string windowCode = Read("src", "UNCAD", "UI", "Wpf",
                "FillReviewWindow.xaml.cs");
            string planning = Read("src", "UNCAD", "Features", "Fill",
                "FillPlanningStage.cs");
            string feature = Read("src", "UNCAD", "Features", "Fill",
                "FillFeature.cs");

            Assert.Contains("DeviceReserveMinHint", windowXaml);
            Assert.Contains("DeviceReserveMinimum.BuildReminderFromText", windowCode);
            Assert.Contains("UpdateDeviceReserveMinHint();", windowCode);
            // U1U（updateMode）才要求最少值；U1F 重新定义口径不变。
            Assert.Contains("RequireDeviceReserveMinimum = updateMode", planning);
            Assert.Contains("BuildReminderFromText(review.DeviceReserveMm)", feature);
            Assert.Contains("reserveReminder", feature);
        }

        [Fact]
        public void BatchU1u_WiresTheReminderIntoTheReserveWindowAndNotes()
        {
            string preflight = Read("src", "UNCAD", "Features", "Fill",
                "BatchFillUpdatePreflight.cs");
            string coordinator = Read("src", "UNCAD", "Features", "Fill",
                "BatchFillUpdateCoordinator.cs");
            string reminderStage = Read("src", "UNCAD", "Features", "Fill",
                "BatchReserveReminderStage.cs");
            string reserveXaml = Read("src", "UNCAD", "UI", "Wpf",
                "DeviceReserveWindow.xaml");
            string reserveCode = Read("src", "UNCAD", "UI", "Wpf",
                "DeviceReserveWindow.xaml.cs");

            Assert.Contains("RequireDeviceReserveMinimum = true", preflight);
            Assert.Contains("BatchReserveReminderStage.Append(plans)", coordinator);
            Assert.Contains("DeviceReserveMinimum.BuildReminder(value)", reminderStage);
            Assert.Contains("plan.Review.DeviceReserveMm", reminderStage);
            Assert.Contains("plan.ReserveIssue = Create(", reminderStage);
            Assert.Contains("machineRow.ReserveIssues.Add(plan.ReserveIssue)", coordinator);
            Assert.Contains("MinReserveBar", reserveXaml);
            Assert.Contains("设备内预留最少 100mm", reserveXaml);
            Assert.Contains("DeviceReserveMinimum.Millimeters", reserveCode);
            Assert.Contains("UpdateMinReserveWarning()", reserveCode);
        }

        private static string Read(params string[] parts)
        {
            string root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
                "..", "..", "..", "..", ".."));
            return File.ReadAllText(parts.Aggregate(root, Path.Combine));
        }
    }
}
