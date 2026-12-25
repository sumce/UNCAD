using System;
using System.Collections.Generic;
using System.Linq;
using UNCAD.Infra;

namespace UNCAD.UI
{
    /// <summary>AutoCAD-independent description of one Ribbon action or option menu.</summary>
    public sealed class RibbonItemDefinition
    {
        private RibbonItemDefinition(string text, string command, string iconCommand,
            string toolTip, IReadOnlyList<RibbonItemDefinition> children)
        {
            Text = text;
            Command = command;
            IconCommand = iconCommand;
            ToolTip = toolTip;
            Children = children;
        }

        public string Text { get; }
        public string Command { get; }
        public string IconCommand { get; }
        public string ToolTip { get; }
        public IReadOnlyList<RibbonItemDefinition> Children { get; }
        public bool IsMenu => Children.Count > 0;

        public static RibbonItemDefinition Button(string text, string command, string toolTip)
            => new RibbonItemDefinition(text, command, command, toolTip,
                Array.Empty<RibbonItemDefinition>());

        public static RibbonItemDefinition Menu(string text, string iconCommand, string toolTip,
            params RibbonItemDefinition[] children)
            => new RibbonItemDefinition(text, null, iconCommand, toolTip, children);
    }

    /// <summary>AutoCAD-independent description of one Ribbon panel.</summary>
    public sealed class RibbonPanelDefinition
    {
        public RibbonPanelDefinition(string title, params RibbonItemDefinition[] items)
        {
            Title = title;
            Items = items;
        }

        public string Title { get; }
        public IReadOnlyList<RibbonItemDefinition> Items { get; }
    }

    /// <summary>Single source of truth for the task-oriented UNCAD Ribbon layout.</summary>
    public static class RibbonCatalog
    {
        public static IReadOnlyList<RibbonPanelDefinition> Panels { get; } =
            new RibbonPanelDefinition[]
            {
                new RibbonPanelDefinition("清单",
                    RibbonItemDefinition.Button("U1F 新建 / 重定义", CommandIds.Fill,
                        "重新指定机台和回路，清除旧记录和过期属性，符合条件的预留标记会被吸收并删除"),
                    RibbonItemDefinition.Button("U1U 沿用记录更新", CommandIds.FillUpdate,
                        "沿用图框记录和已确认的有效替代项，核对后更新一个或多个图框"),
                    RibbonItemDefinition.Button("U1S 仅提交 BOQ", CommandIds.Submit,
                        "只读图框清单，将数量和米数写入 BOQ，不修改 CAD"),
                    RibbonItemDefinition.Button("U1DWG 导出", CommandIds.DwgExport,
                        "按机台 ID 导出图框内容，并将同机台图框横向排列"),
                    RibbonItemDefinition.Button("U1PDF 导出 PDF", CommandIds.PdfExport,
                        "核对图框、纸张和比例，按机台、整批合并或逐框输出彩色 PDF"),
                    RibbonItemDefinition.Button("U1BP 批量打印", CommandIds.BatchPlot,
                        "图框库/矩形框/单张批量打印：PDF、PNG、JPG、DWF、DWG，支持跨文件与图框库识别"),
                    RibbonItemDefinition.Button("XLAYOUT 排版", CommandIds.XLayout,
                        "按机台完整性、机台 ID 或上游编号排版。多框时可筛选，所有已勾选框都参与排版"),
                    RibbonItemDefinition.Button("Xmerge 合并 DWG", CommandIds.Merge,
                        "拖入 DWG 或文件夹，按 XLAYOUT 规则合并到当前图纸")),
                new RibbonPanelDefinition("标注",
                    RibbonItemDefinition.Menu("线管规格", CommandIds.Conduit,
                        "选择默认或固定线管型号，每趟初始长度为 2000 mm 占位值",
                        RibbonItemDefinition.Button("线管 默认", CommandIds.Conduit,
                            "使用 U1SET 默认管径，2000 mm 为占位长度，请核对修改"),
                        RibbonItemDefinition.Button("线管 20", CommandIds.Conduit20,
                            "使用 20 mm 镀锌穿线管型号"),
                        RibbonItemDefinition.Button("线管 25", CommandIds.Conduit25,
                            "使用 25 mm 镀锌穿线管型号"),
                        RibbonItemDefinition.Button("线管 38", CommandIds.Conduit38,
                            "使用 38 mm 镀锌穿线管型号"),
                        RibbonItemDefinition.Button("线管 51", CommandIds.Conduit51,
                            "使用 51 mm 镀锌穿线管型号")),
                    RibbonItemDefinition.Menu("桥架规格", CommandIds.Tray200,
                        "选择 100、200 或 400 mm 桥架规格",
                        RibbonItemDefinition.Button("桥架 100", CommandIds.Tray100,
                            "使用 100 mm 桥架规格"),
                        RibbonItemDefinition.Button("桥架 200", CommandIds.Tray200,
                            "使用 200 mm 桥架规格"),
                        RibbonItemDefinition.Button("桥架 400", CommandIds.Tray400,
                            "使用 400 mm 桥架规格")),
                    RibbonItemDefinition.Button("绘制线条", CommandIds.Line,
                        "连续绘制线段并自动生成长度文字"),
                    RibbonItemDefinition.Button("绘制软管", CommandIds.Hose,
                        "连续取点绘制软管，可跳过标注。文字默认长度 1500 mm，统计取 Ruanguan 块"),
                    RibbonItemDefinition.Button("快速标注距离", CommandIds.LineQuick,
                        "逐段填写毫米标注。回车保留旧值或按图长新建，Esc 结束并保留已填写段（兼容 UNLX）"),
                    RibbonItemDefinition.Button("毫米标归位", CommandIds.LineLabelAlign,
                        "选线段或图框时，符合位置条件的旧标也会归位。保留所在侧与沿线位置，不补写关联"),
                    RibbonItemDefinition.Button("U13D 多图框预览", CommandIds.Line3dBatchPreview,
                        "框选多个图框，按轴位统一对齐并展示路由、电缆和桥架米数"),
                    RibbonItemDefinition.Button("标注转文字", CommandIds.DimensionText,
                        "将对齐标注的文字转换为可编辑单行文字，保留原尺寸线"),
                    RibbonItemDefinition.Button("开拱桥", CommandIds.Arch,
                        "在线段交叉位置生成拱桥开洞"),
                    RibbonItemDefinition.Button("自动优化", CommandIds.XAuto,
                        "选择图框或线路，确认前查看提示，按毫米标重排草图并开拱桥")),
                new RibbonPanelDefinition("统计",
                    RibbonItemDefinition.Button("XWORK 机台工作台", CommandIds.Work,
                        "选择图框，核对同机台回路，补选后继续更新清单或出图"),
                    RibbonItemDefinition.Menu("工程量核对", CommandIds.Trace,
                        "查标注来源、比较上次记录或集中检查图框",
                        RibbonItemDefinition.Button("XTRACE 工程量溯源", CommandIds.Trace, "点选图框、单根线或标注，核对工程量来源"),
                        RibbonItemDefinition.Button("XDIFF 图框变化", CommandIds.Diff, "核对实测、含预留合计与本地台账字段差异"),
                        RibbonItemDefinition.Button("XCHECK 图框核对", CommandIds.Check, "核对多张图框，逐项定位需要检查的标注、线路和身份")),
                    RibbonItemDefinition.Button("XSEARCH 图内搜索", CommandIds.Search,
                        "查找当前空间或选区中的文字、块属性、表格、标注、块名和图层，按 Enter 连续定位"),
                    RibbonItemDefinition.Button("图纸统计", CommandIds.LegacyStatistics,
                        "统计所选对象并生成汇总文字"),
                    RibbonItemDefinition.Button("XSTS 回路统计", CommandIds.Statistics,
                        "框选多张图纸，统计回路数量与缺少回路并导出 Excel")),
                new RibbonPanelDefinition("系统",
                    RibbonItemDefinition.Button("U1SET 设置", CommandIds.Settings,
                        "集中设置数据源、文字、绘图和输出参数"),
                    RibbonItemDefinition.Button("U1DATA 刷新", CommandIds.DataRefresh,
                        "后台刷新配置的机台数据；完成前继续使用上一次成功快照"),
                    RibbonItemDefinition.Button("在线登录", CommandIds.ClientLogin,
                        "使用 UNCAD 账号登录并在本机上线（其它设备登录会顶掉本机）"),
                    RibbonItemDefinition.Button("关于与授权", CommandIds.About,
                        "查看版本、授权状态、使用条款和 UNSIAO.Ltd 信息"),
                    RibbonItemDefinition.Button("U1HELP 命令帮助", CommandIds.Help,
                        "查看全部命令的使用方法、功能和注意事项"))
            };

        public static IEnumerable<RibbonItemDefinition> CommandItems =>
            Panels.SelectMany(panel => panel.Items).SelectMany(Flatten).Where(item => item.Command != null);

        private static IEnumerable<RibbonItemDefinition> Flatten(RibbonItemDefinition item)
        {
            yield return item;
            foreach (RibbonItemDefinition child in item.Children.SelectMany(Flatten))
                yield return child;
        }
    }
}
