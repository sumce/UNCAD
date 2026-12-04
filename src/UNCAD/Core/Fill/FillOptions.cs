using System;
using UNCAD.Core.Excel;

namespace UNCAD.Core.Fill
{
    public sealed class FillPlanningOptions
    {
        public const double DefaultFlexibleConduitMeters = 1.5;
        public const double MaximumFlexibleConduitMeters = 100.0;

        private FillPlanningOptions(double flexibleConduitMeters,
            bool includeUnmatchedConduitsByDefault)
        {
            FlexibleConduitMeters = flexibleConduitMeters;
            // Parameter retained for source compatibility; unmatched output is forbidden.
            IncludeUnmatchedConduitsByDefault = false;
        }

        public double FlexibleConduitMeters { get; }
        public bool IncludeUnmatchedConduitsByDefault { get; }

        public static FillPlanningOptions Default { get; } =
            new FillPlanningOptions(DefaultFlexibleConduitMeters, false);

        public static FillPlanningOptions Create(double flexibleConduitMeters,
            bool includeUnmatchedConduitsByDefault)
        {
            double meters = IsFinitePositive(flexibleConduitMeters)
                && flexibleConduitMeters <= MaximumFlexibleConduitMeters
                ? flexibleConduitMeters
                : DefaultFlexibleConduitMeters;
            return new FillPlanningOptions(meters, includeUnmatchedConduitsByDefault);
        }

        private static bool IsFinitePositive(double value)
            => value > 0 && !double.IsNaN(value) && !double.IsInfinity(value);
    }

    /// <summary>
    /// BOQ 自动填充类别开关。U1F/U1U 规划清单行时跳过关闭的类别，
    /// 用户仍可在审阅窗口手动加入固定清单项目；所有最终行继续受 D-016 校验。
    /// </summary>
    public sealed class FillAutoFillOptions
    {
        private FillAutoFillOptions(bool cable, bool breaker, bool panel,
            bool flexibleConduit, bool rigidConduit, bool bridge,
            bool outletPanel, bool busPlugBox)
        {
            Cable = cable;
            Breaker = breaker;
            Panel = panel;
            FlexibleConduit = flexibleConduit;
            RigidConduit = rigidConduit;
            Bridge = bridge;
            OutletPanel = outletPanel;
            BusPlugBox = busPlugBox;
        }

        /// <summary>默认：插座盘关闭，其余自动填充类别开启。</summary>
        public static FillAutoFillOptions Default { get; } =
            new FillAutoFillOptions(true, true, true, true, true, true, false, true);

        public bool Cable { get; }
        public bool Breaker { get; }
        public bool Panel { get; }
        public bool FlexibleConduit { get; }
        public bool RigidConduit { get; }
        public bool Bridge { get; }
        public bool OutletPanel { get; }
        public bool BusPlugBox { get; }

        public static FillAutoFillOptions Create(bool cable, bool breaker, bool panel,
            bool flexibleConduit, bool rigidConduit, bool bridge,
            bool outletPanel, bool busPlugBox)
        {
            return new FillAutoFillOptions(cable, breaker, panel,
                flexibleConduit, rigidConduit, bridge, outletPanel, busPlugBox);
        }
    }

    public sealed class FillRuntimeOptions
    {
        public const int DefaultStartRow = 1;
        public const int MaximumStartRow = 1000;
        public const int MaximumClearRows = 100;
        public const double MaximumTextHeight = 100000.0;
        public const double MaximumMmPerGrid = 100000.0;
        /// <summary>Downstream=socket box 生成的 4.x 插座盘默认额定电流（A）。</summary>
        public const double DefaultDownstreamSocketAmps = 20.0;
        public const double MaximumDownstreamSocketAmps = 1000.0;
        /// <summary>Downstream=I-line_Panel 生成的电盘默认额定电流（A）。</summary>
        public const double DefaultDownstreamPanelAmps = 1000.0;
        public const double MaximumDownstreamPanelAmps = 10000.0;
        /// <summary>Downstream 自动添加默认开启（用户可单独关闭，不影响上游规则）。</summary>
        public const bool DefaultDownstreamEnabled = true;

        /// <summary>业主统一预留（毫米）：所有回路的电缆总长默认加 3000。</summary>
        public const double DefaultCableOwnerReserveMillimeters = 3000.0;
        public const double MaximumCableOwnerReserveMillimeters = 100000.0;
        /// <summary>U_电缆长度（领线长度）与图算总长偏差超过此阈值（m）才在 GUI 高亮提醒。</summary>
        public const double DefaultCableLengthDiffThresholdMeters =
            CableLengthReferencePolicy.DefaultDiffThresholdMeters;
        public const double MaximumCableLengthDiffThresholdMeters = 1000.0;

        private FillRuntimeOptions(string machineWorkbookPath,
            int startRow, int clearRows,
            double textHeight, double mmPerGrid,
            FillPlanningOptions planning, FillAutoFillOptions autoFill,
            double downstreamSocketAmps, double downstreamPanelAmps,
            bool downstreamSocketEnabled, bool downstreamPanelEnabled,
            double cableOwnerReserveMillimeters, CableReserveSettings cableReserve,
            bool deviceReserveAutoDetect = true,
            DrawingInfoTemplates drawingInfo = null, BoqTitleTemplates boqTitles = null,
            double cableLengthDiffThresholdMeters = DefaultCableLengthDiffThresholdMeters)
        {
            MachineWorkbookPath = machineWorkbookPath;
            StartRow = startRow;
            ClearRows = clearRows;
            TextHeight = textHeight;
            MmPerGrid = mmPerGrid;
            Planning = planning;
            AutoFill = autoFill;
            DownstreamSocketAmps = downstreamSocketAmps;
            DownstreamPanelAmps = downstreamPanelAmps;
            DownstreamSocketEnabled = downstreamSocketEnabled;
            DownstreamPanelEnabled = downstreamPanelEnabled;
            CableOwnerReserveMillimeters = cableOwnerReserveMillimeters;
            CableReserve = cableReserve ?? CableReserveSettings.Default;
            DeviceReserveAutoDetect = deviceReserveAutoDetect;
            DrawingInfo = drawingInfo ?? DrawingInfoTemplates.Default;
            BoqTitles = boqTitles ?? BoqTitleTemplates.Default;
            CableLengthDiffThresholdMeters = cableLengthDiffThresholdMeters;
        }

        public string MachineWorkbookPath { get; }
        public int StartRow { get; }
        public int ClearRows { get; }
        public double TextHeight { get; }
        public double MmPerGrid { get; }
        public FillPlanningOptions Planning { get; }
        public FillAutoFillOptions AutoFill { get; }
        /// <summary>
        /// Downstream 块状态为 socket box 时，额外那一行 4.x 插座盘使用的额定电流（A）。
        ///
        /// 为什么不用 U_配电信息 里的电流：那是盘柜主开关电流（例如 100A），
        /// 和"插座箱"本身不是一回事，拿它去匹配 4.x 会匹配不到、整行变成未匹配。
        /// </summary>
        public double DownstreamSocketAmps { get; }

        /// <summary>
        /// Downstream 块状态为 I-line_Panel 时，额外那一行电盘使用的额定电流（A）。
        /// **不会**因为这一行而生成断路器（断路器只由上游 U_上游类型=I-Line盘 产生）。
        /// </summary>
        public double DownstreamPanelAmps { get; }

        /// <summary>
        /// Downstream=socket box 时是否额外加一行 4.x 插座箱/盘。
        /// **独立于**「BOQ 自动填充类别」里的插座盘开关：那条只管上游规则。
        /// </summary>
        public bool DownstreamSocketEnabled { get; }

        /// <summary>
        /// Downstream=I-line_Panel 时是否是否额外加一行电盘。
        /// **独立于**「BOQ 自动填充类别」里的电盘开关：那条只管上游规则。
        /// </summary>
        public bool DownstreamPanelEnabled { get; }

        /// <summary>业主统一预留（毫米）：所有回路电缆总长默认加 3000，U1SET 可改。</summary>
        public double CableOwnerReserveMillimeters { get; }

        /// <summary>盘内/箱内预留（I-Line 电盘 / 插座盘 / 母线插接箱），U1SET 可改。</summary>
        public CableReserveSettings CableReserve { get; }

        /// <summary>
        /// 老版设备内预留横排毫米标的自动识别（D-043，默认开）：开启后 U1F/U1U
        /// 在本次框选范围内识别唯一的横排毫米数文字，吸收为设备内预留并删除标注。
        /// </summary>
        public bool DeviceReserveAutoDetect { get; }

        /// <summary>
        /// D-057：制图信息表（图框内小表）六列的内容模板（U1SET「图框与排版」）。
        /// 留空的列不写——图框里现有的内容保留。默认与 3.5.0 行为一致。
        /// </summary>
        public DrawingInfoTemplates DrawingInfo { get; }

        /// <summary>D-057：清单（BOQ）工作簿标题三行模板；留空用模板 xlsx 里的文字。</summary>
        public BoqTitleTemplates BoqTitles { get; }

        /// <summary>U_电缆长度（领线长度）与图算总长偏差高亮提醒阈值（米）。</summary>
        public double CableLengthDiffThresholdMeters { get; }

        public static FillRuntimeOptions Create(string machineWorkbookPath,
            int startRow, int clearRows, double textHeight, double mmPerGrid,
            FillPlanningOptions planning,
            FillAutoFillOptions autoFill = null,
            double downstreamSocketAmps = DefaultDownstreamSocketAmps,
            double downstreamPanelAmps = DefaultDownstreamPanelAmps,
            bool downstreamSocketEnabled = DefaultDownstreamEnabled,
            bool downstreamPanelEnabled = DefaultDownstreamEnabled,
            double cableOwnerReserveMillimeters = DefaultCableOwnerReserveMillimeters,
            CableReserveSettings cableReserve = null,
            bool deviceReserveAutoDetect = true,
            DrawingInfoTemplates drawingInfo = null,
            BoqTitleTemplates boqTitles = null,
            double cableLengthDiffThresholdMeters = DefaultCableLengthDiffThresholdMeters)
        {
            return new FillRuntimeOptions(
                (machineWorkbookPath ?? "").Trim(),
                Clamp(startRow, 1, MaximumStartRow, DefaultStartRow),
                Clamp(clearRows, 1, MaximumClearRows, TableClearPolicy.DefaultRows),
                PositiveWithin(textHeight, MaximumTextHeight,
                    TableFillFormatter.DefaultTextHeight),
                PositiveWithin(mmPerGrid, MaximumMmPerGrid, 250.0),
                planning ?? FillPlanningOptions.Default,
                autoFill ?? FillAutoFillOptions.Default,
                PositiveWithin(downstreamSocketAmps, MaximumDownstreamSocketAmps,
                    DefaultDownstreamSocketAmps),
                PositiveWithin(downstreamPanelAmps, MaximumDownstreamPanelAmps,
                    DefaultDownstreamPanelAmps),
                downstreamSocketEnabled, downstreamPanelEnabled,
                ReserveWithin(cableOwnerReserveMillimeters),
                cableReserve ?? CableReserveSettings.Default,
                deviceReserveAutoDetect,
                drawingInfo ?? DrawingInfoTemplates.Default,
                boqTitles ?? BoqTitleTemplates.Default,
                ThresholdWithin(cableLengthDiffThresholdMeters));
        }

        private static double ThresholdWithin(double value)
            => value >= 0 && value <= MaximumCableLengthDiffThresholdMeters
                && !double.IsNaN(value) && !double.IsInfinity(value)
                ? value : DefaultCableLengthDiffThresholdMeters;

        private static int Clamp(int value, int minimum, int maximum, int fallback)
            => value >= minimum && value <= maximum ? value : fallback;

        private static double PositiveWithin(double value, double maximum, double fallback)
            => value > 0 && value <= maximum && !double.IsNaN(value)
                && !double.IsInfinity(value) ? value : fallback;

        // 预留允许为 0（不额外预留），负值/NaN/超大值回退默认 3000。
        private static double ReserveWithin(double value)
            => value >= 0 && value <= MaximumCableOwnerReserveMillimeters
                && !double.IsNaN(value) && !double.IsInfinity(value)
                ? value : DefaultCableOwnerReserveMillimeters;
    }
}
