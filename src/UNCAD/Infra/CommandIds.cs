using System;
using System.Collections.Generic;

namespace UNCAD.Infra
{
    /// <summary>UNCAD 主插件的 AutoCAD 命令与兼容名。</summary>
    public static class CommandIds
    {
        public const string Fill = "U1F";
        public const string FillUpdate = "U1U";
        public const string Submit = "U1S";
        public const string Settings = "U1SET";
        public const string DataRefresh = "U1DATA";
        public const string DwgExport = "U1DWG";
        public const string DwgExportShort = "U1D";
        /// <summary>按**回路**（一个图框一份）导出彩色 PDF 到本地输出目录（2.10.0 起不再上传）。</summary>
        public const string PdfExport = "U1PDF";
        /// <summary>批量打印（D-062：内嵌 LA 批量打印，图框库/矩形框/单张，PDF/PNG/JPG/DWF/DWG）。</summary>
        public const string BatchPlot = "U1BP";
        public const string XLayout = "XLAYOUT";
        public const string Search = "XSEARCH";
        public const string AiRebuild = "XAI";
        public const string Work = "XWORK";
        public const string Trace = "XTRACE";
        public const string Diff = "XDIFF";
        public const string Check = "XCHECK";
        public const string Statistics = "XSTS";
        public const string Merge = "Xmerge";
        /// <summary>Xauto：框选图框，按毫米标注自动重排等测草图比例并自动开拱桥。</summary>
        public const string XAuto = "Xauto";
        public const string Help = "U1HELP";
        /// <summary>
        /// 在线登录命令：授权缺失/过期时用户唯一的恢复入口，因此它绝不调用
        /// ProductMetadata.EnsureCommandAllowed。
        /// </summary>
        public const string ClientLogin = "UNC_LOGIN";
        public const string About = "U1A";
        public const string Conduit = "U1C";
        public const string Conduit20 = "U1C20";
        public const string Conduit25 = "U1C25";
        public const string Conduit38 = "U1C38";
        public const string Conduit51 = "U1C51";
        public const string Tray100 = "U1Q1";
        public const string Tray200 = "U1Q2";
        public const string Tray400 = "U1Q4";
        public const string Line = "U1L";
        public const string LineQuick = "U1LX";
        /// <summary>D-058：毫米标归位——离线距离和角度随线段，所在侧保持不变。</summary>
        public const string LineLabelAlign = "U1UL";
        public const string Line3dBatchPreview = "U13D";
        public const string DimensionText = "U1DT";
        public const string Arch = "U1R";
        /// <summary>绘制软管（3.3.3，D-054 Amendment）：LINE 式连线生成平面管子+标注。</summary>
        public const string Hose = "U1B";

        public const string LegacyLine = "UNL";
        public const string LegacyLineQuick = "UNLX";
        public const string LegacyArch = "UNR";
        public const string LegacyTray100 = "UNQ1";
        public const string LegacyTray200 = "UNQ2";
        public const string LegacyTray400 = "UNQ4";
        public const string LegacyStatistics = "UNADD";

        public const string AboutFeatureCommands = About;
        public const string FillFeatureCommands = Fill + ";" + FillUpdate;
        public const string SubmitFeatureCommands = Submit;
        public const string ConduitFeatureCommands = Conduit + ";" + Conduit20 + ";"
            + Conduit25 + ";" + Conduit38 + ";" + Conduit51;
        // 每个 Feature 的 Commands 必须覆盖它实际注册的全部命令名，包括兼容旧名：
        // 加载横幅（FeatureRegistry.Summary）直接拼接这些字符串，漏一个就等于对用户隐瞒一条命令。
        public const string TrayFeatureCommands = Tray100 + ";" + Tray200 + ";" + Tray400
            + ";" + LegacyTray100 + ";" + LegacyTray200 + ";" + LegacyTray400;
        public const string LineFeatureCommands = Line + ";" + LegacyLine;
        public const string QuickLineFeatureCommands = LineQuick + ";" + LegacyLineQuick;
        public const string LineLabelAlignFeatureCommands = LineLabelAlign;
        public const string QuickLine3dPreviewFeatureCommands = Line3dBatchPreview;
        public const string DimensionTextFeatureCommands = DimensionText;
        public const string DataRefreshFeatureCommands = DataRefresh;
        public const string DwgExportFeatureCommands = DwgExport + ";" + DwgExportShort;
        public const string PdfExportFeatureCommands = PdfExport;
        public const string BatchPlotFeatureCommands = BatchPlot;
        public const string ArchFeatureCommands = Arch + ";" + LegacyArch;
        public const string HoseFeatureCommands = Hose;
        public const string StatisticsFeatureCommands = LegacyStatistics;
        public const string XLayoutFeatureCommands = XLayout;
        public const string SearchFeatureCommands = Search;
        public const string AiRebuildFeatureCommands = AiRebuild;
        public const string WorkFeatureCommands = Work;
        public const string TraceFeatureCommands = Trace + ";" + Diff + ";" + Check;
        public const string XstsFeatureCommands = Statistics;
        public const string MergeFeatureCommands = Merge;
        public const string XAutoFeatureCommands = XAuto;
        public const string HelpFeatureCommands = Help;
        public const string ClientLoginFeatureCommands = ClientLogin;

        // 同一 Feature 可能有多种模式和兼容名。CMDNAMES 还能包含外层 CAD 命令；
        // 从内向外只匹配本 Feature 声明的入口，避免把别的功能写进操作记录。
        internal static string ActiveName(string running, string featureCommands)
        {
            var supported = (featureCommands ?? "").Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries);
            var stack = (running ?? "").Split(new[] { ';', '\'' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = stack.Length - 1; i >= 0; i--)
            {
                string candidate = stack[i].Trim().TrimStart('.', '_');
                foreach (string id in supported)
                    if (string.Equals(candidate, id.Trim(), StringComparison.OrdinalIgnoreCase))
                        return id.Trim().ToUpperInvariant();
            }
            return supported.Length > 0 ? supported[0].Trim().ToUpperInvariant() : "UNKNOWN";
        }

        public static IReadOnlyList<string> Canonical { get; } = new[]
        {
            Line, LineQuick, LineLabelAlign, Line3dBatchPreview, DimensionText, Arch, Hose, Tray100, Tray200, Tray400, Fill, FillUpdate, Submit,
            Conduit, About, Settings, DataRefresh, DwgExport, XLayout, Search, AiRebuild, Work, Trace, Diff, Check, Statistics, Merge, XAuto, Help, BatchPlot
        };

        public static IReadOnlyList<string> Aliases { get; } = new[]
        {
            DwgExportShort
        };

        public static IReadOnlyList<string> Legacy { get; } = new[]
        {
            LegacyLine, LegacyLineQuick, LegacyArch, LegacyTray100, LegacyTray200,
            LegacyTray400, LegacyStatistics
        };

        public static IReadOnlyList<string> Registered { get; } = new[]
        {
            Line, LineQuick, LineLabelAlign, Line3dBatchPreview, DimensionText, Arch, Hose, Tray100, Tray200, Tray400, Fill, FillUpdate, Submit,
            Conduit, Conduit20, Conduit25, Conduit38, Conduit51,
            About, Settings, DataRefresh, DwgExport, XLayout, Search, AiRebuild, Work, Trace, Diff, Check, Statistics, Merge, XAuto,
            Help, ClientLogin,
            BatchPlot,
            PdfExport,
            DwgExportShort,
            LegacyLine, LegacyLineQuick, LegacyArch, LegacyTray100, LegacyTray200,
            LegacyTray400, LegacyStatistics
        };
    }
}
