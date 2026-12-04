using UNCAD.Core.Fill;

namespace UNCAD.Infra
{
    public static class FillSettings
    {
        public static FillRuntimeOptions Current()
        {
            FillAutoFillOptions defaults = FillAutoFillOptions.Default;
            FillPlanningOptions planning = FillPlanningOptions.Create(
                Settings.GetDouble(ConfigKeys.FillFlexibleConduitMeters,
                    FillPlanningOptions.DefaultFlexibleConduitMeters), false);
            FillAutoFillOptions autoFill = FillAutoFillOptions.Create(
                Settings.GetBool(ConfigKeys.FillAutofillCable, defaults.Cable),
                Settings.GetBool(ConfigKeys.FillAutofillBreaker, defaults.Breaker),
                Settings.GetBool(ConfigKeys.FillAutofillPanel, defaults.Panel),
                Settings.GetBool(ConfigKeys.FillAutofillFlexibleConduit,
                    defaults.FlexibleConduit),
                Settings.GetBool(ConfigKeys.FillAutofillRigidConduit,
                    defaults.RigidConduit),
                Settings.GetBool(ConfigKeys.FillAutofillBridge, defaults.Bridge),
                Settings.GetBool(ConfigKeys.FillAutofillOutletPanel,
                    defaults.OutletPanel),
                Settings.GetBool(ConfigKeys.FillAutofillBusPlugBox,
                    defaults.BusPlugBox));
            // 机台/设备表是用户唯一需要提供的 Excel；固定清单随插件内嵌发布。
            return FillRuntimeOptions.Create(
                Settings.Get(ConfigKeys.FillExcelPath, ""),
                SafeInt(Settings.GetDouble(ConfigKeys.FillTableRow,
                    FillRuntimeOptions.DefaultStartRow), FillRuntimeOptions.DefaultStartRow),
                SafeInt(Settings.GetDouble(ConfigKeys.FillClearRows,
                    TableClearPolicy.DefaultRows), TableClearPolicy.DefaultRows),
                Settings.GetDouble(ConfigKeys.FillTextHeight,
                    TableFillFormatter.DefaultTextHeight),
                Settings.GetDouble(ConfigKeys.UnaddMmPerGrid, 250.0),
                planning, autoFill,
                Settings.GetDouble(ConfigKeys.FillDownstreamSocketAmps,
                    FillRuntimeOptions.DefaultDownstreamSocketAmps),
                Settings.GetDouble(ConfigKeys.FillDownstreamPanelAmps,
                    FillRuntimeOptions.DefaultDownstreamPanelAmps),
                // Downstream 自动添加的独立开关（默认开）；与上面的通用类别开关互不影响。
                Settings.GetBool(ConfigKeys.FillDownstreamSocketEnabled,
                    FillRuntimeOptions.DefaultDownstreamEnabled),
                Settings.GetBool(ConfigKeys.FillDownstreamPanelEnabled,
                    FillRuntimeOptions.DefaultDownstreamEnabled),
                Settings.GetDouble(ConfigKeys.FillCableOwnerReserve,
                    FillRuntimeOptions.DefaultCableOwnerReserveMillimeters),
                new CableReserveSettings(
                    Settings.GetDouble(ConfigKeys.CableReserveILine,
                        CableReserveSettings.DefaultILinePanelMillimeters),
                    Settings.GetDouble(ConfigKeys.CableReserveSocket,
                        CableReserveSettings.DefaultSocketPanelMillimeters),
                    Settings.GetDouble(ConfigKeys.CableReserveBusbar,
                        CableReserveSettings.DefaultBusbarConnectorMillimeters)),
                // 老版设备内预留横排毫米标自动识别（D-043，默认开，U1SET 可关）。
                Settings.GetBool(ConfigKeys.FillDeviceReserveAutoDetect, true),
                // D-057：制图信息表六列模板 + 清单标题模板（U1SET「图框与排版」）。
                DrawingInfoTemplates.Create(
                    Settings.Get(ConfigKeys.FillInfoProfession,
                        DrawingInfoTemplates.DefaultProfession),
                    Settings.Get(ConfigKeys.FillInfoFloor, DrawingInfoTemplates.DefaultFloor),
                    Settings.Get(ConfigKeys.FillInfoDrafter,
                        DrawingInfoTemplates.DefaultDrafter),
                    Settings.Get(ConfigKeys.FillInfoReviewer,
                        DrawingInfoTemplates.DefaultReviewer),
                    Settings.Get(ConfigKeys.FillInfoDate, DrawingInfoTemplates.DefaultDate),
                    Settings.Get(ConfigKeys.FillInfoVersion,
                        DrawingInfoTemplates.DefaultVersion)),
                BoqTitles(),
                Settings.GetNonNegativeDouble(ConfigKeys.CableLengthDiffThresholdMeters,
                    FillRuntimeOptions.DefaultCableLengthDiffThresholdMeters));
        }

        /// <summary>
        /// D-057：清单（BOQ）标题三行模板（U1SET「图框与排版」）。三个键都留空时
        /// <see cref="BoqTitleTemplates.IsSet"/> 为假，清单标题沿用模板 xlsx 里的文字。
        /// </summary>
        public static BoqTitleTemplates BoqTitles() => BoqTitleTemplates.Create(
            Settings.Get(ConfigKeys.BoqTitleLine1, BoqTitleTemplates.DefaultLine1),
            Settings.Get(ConfigKeys.BoqTitleLine2, BoqTitleTemplates.DefaultLine2),
            Settings.Get(ConfigKeys.BoqTitleLine3, BoqTitleTemplates.DefaultLine3));

        private static int SafeInt(double value, int fallback)
        {
            if (double.IsNaN(value) || double.IsInfinity(value)
                || value < int.MinValue || value > int.MaxValue) return fallback;
            return (int)value;
        }
    }
}
