using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UNCAD.Core.Excel;
using UNCAD.Core.Submission;

namespace UNCAD.Infra
{
    // Capture before planning. Never open the source Excel in a drawing command.
    internal sealed class DeliveryInputs
    {
        private readonly Dictionary<string, string> _settings = CaptureSettings();

        internal static Dictionary<string, string> CaptureSettings()
        {
            return typeof(ConfigKeys).GetFields(BindingFlags.Public | BindingFlags.Static)
                .Where(f => f.IsLiteral && f.FieldType == typeof(string))
                .Select(f => (string)f.GetRawConstantValue())
                // 复核仍监控本地路径、模板等所有原有输入，与允许跨机分享的字段无关。
                .Where(key => key != ConfigKeys.OnlineAuthorizationCode
                    && key != ConfigKeys.ClockWatermarkUtc
                    && key != ConfigKeys.UpdateNotesSeenVersion
                    && key != ConfigKeys.LicenseLastValidatedUtc
                    && key != ConfigKeys.FillRecentCatalogItems)
                .Distinct(StringComparer.Ordinal)
                .ToDictionary(k => k, k => Settings.Get(k, null), StringComparer.Ordinal);
        }

        internal MachineDelivery Begin(FillWorkbookSnapshot workbook, string outputRoot)
        {
            bool Current()
            {
                string source = Settings.Get(ConfigKeys.FillExcelPath, "");
                if (!workbook.IsSource(source) ||
                    MachineDataRefreshCoordinator.Default.Current(source)?.IsCompleted == false)
                    return false;
                // Preparing the target may persist an equivalent absolute/default root.
                return string.Equals(OutputLayout.NormalizeRoot(_settings[ConfigKeys.SubmitFolder]),
                        outputRoot, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(OutputLayout.NormalizeRoot(Settings.Get(ConfigKeys.SubmitFolder, "")),
                        outputRoot, StringComparison.OrdinalIgnoreCase)
                    && _settings.All(pair => pair.Key == ConfigKeys.SubmitFolder ||
                        string.Equals(pair.Value, Settings.Get(pair.Key, null), StringComparison.Ordinal));
            }
            RequireClear(workbook, outputRoot);
            return workbook.BeginDelivery(Current);
        }

        internal void RequireRefresh(FillWorkbookSnapshot workbook)
        {
            RequireClear(workbook, OutputLayout.NormalizeRoot(_settings[ConfigKeys.SubmitFolder]));
            workbook.RequireDeliveryRefresh();
        }

        private static void RequireClear(FillWorkbookSnapshot workbook, string root)
        {
            try { FileBatchRollback.RequireBoqClear(root); }
            catch
            {
                workbook.RevokeDelivery();
                throw;
            }
        }
    }
}
