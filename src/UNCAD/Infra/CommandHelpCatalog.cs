using System;
using System.Collections.Generic;
using System.Linq;

namespace UNCAD.Infra
{
    /// <summary>Describes one public AutoCAD command for the help page.</summary>
    public sealed class CommandHelpEntry
    {
        public CommandHelpEntry(string command, string name, string usage,
            string function, string notes)
        {
            Command = command ?? "";
            Name = name ?? "";
            Usage = usage ?? "";
            Function = function ?? "";
            Notes = notes ?? "";
        }

        public string Command { get; }
        public string Name { get; }
        public string Usage { get; }
        public string Function { get; }
        public string Notes { get; }
    }

    /// <summary>Single source of truth for all registered command documentation.</summary>
    public static class CommandHelpCatalog
    {
        private static readonly IReadOnlyList<CommandHelpEntry> Entries =
            new List<CommandHelpEntry>
            {
                E(CommandIds.Line, "带标注线段", "U1L", "连续绘制独立 Line 并生成长度文字", "正式命令；长度设置必须为正数毫米，非法值回退 2000mm。新生成的线+毫米标落在法定图层 U_CABLE（缺层自动按色号 7 创建）。"),
                E(CommandIds.Line3dBatchPreview, "U13D 多图框三维预览", "U13D", "框选多个完整图框，按工作簿轴位统一对齐并展示 U1L 路由、电缆米数和桥架米数", "桥架仅在 U1Q 元数据能唯一关联到源线时绑定；旧图纸无法确认时显示未关联，不猜测。"),
                E(CommandIds.LineQuick, "快速标注距离", "U1LX", "点选一根 LINE 线段,从点击端起沿连通路线逐段填写毫米标注", "输入距离回车即写入并自动跳到下一段;直接回车保留原值,Esc 结束;点击在段中部时会询问向哪端走。"),
                E(CommandIds.LineLabelAlign, "毫米标归位", "U1UL", "把毫米标离线的距离和角度归到线段上：距离取 U1SET 的毫米标偏移，角度与线段平行", "毫米标在哪一侧就留在哪一侧（手动挪到另一侧的不挪回去），沿线位置也保持；选图框＝处理整框，选线段或毫米标＝只处理它们。只动带 U1L/U1LX 关联的毫米标，旧图纸里只靠位置匹配的不动；一个事务，一次 U 整体撤销。"),
                E(CommandIds.DimensionText, "对齐标注转文字", "U1DT", "将选中的对齐标注文字转换为可编辑单行文字", "文字高度使用 U1SET 的电缆文字高度，位置和角度跟随原标注；原尺寸线保留。"),
                E(CommandIds.LegacyLineQuick, "快速标注距离", "UNLX", "调用 U1LX 的快速标注功能", "兼容旧键盘命令名。"),
                E(CommandIds.LegacyLine, "带标注线段", "UNL", "调用 U1L 的连续线段绘制功能", "兼容旧命令名。"),
                E(CommandIds.Arch, "拱桥开洞", "U1R", "在线段交叉位置生成拱桥开洞", "生成后将两侧直线和半圆弧合并为一条 Polyline；直径使用 U1SET 设置；连续点击逐个开洞，Esc 退出且已完成洞口保留，长度/位置不合法的线段会提示并跳过。开洞后的开放 Polyline 会作为一个段进入 U1LX/U1U 的扫描（起点=首顶点、终点=末顶点，毫米标经元数据关联取得）。"),
                E(CommandIds.Hose, "绘制软管", "U1B", "像 LINE 一样连续取点，回车后生成平面软管（双线轮廓+拐弯圆弧+半圆端帽）并标注", "绘制前输入软管直径（mm），默认取 U1SET 设置；回车使用默认值，输入新数值仅覆盖本次，Esc 取消且不保存覆盖值。绿色，落在法定图层 U_HOSE；取点阶段 U 回退上一点；生成管子后点取标注位置，从路径长度中点拉引线并生成文字（默认“100mm软管:xxxxmm”格式，可改，与软管链路既有写法一致）；整个命令一个事务，一次 U 连同管子/引线/文字整体撤销。标注文字不参与电缆/桥架/线管求和统计，软管米数统计仍以 Ruanguan 软管块为准。"),
                E(CommandIds.XAuto, "自动优化", "Xauto", "框选完整图框，按毫米标注自动重排等测草图比例并自动开拱桥", "重排后每段图上长度正比于其真实毫米值，极短段拉到最小可读长度，整体大小保持在原图范围内；交叉处靠近相机的一侧开半圆洞（直径沿用 U1R 设置），无法判定深度的交叉跳过并点名；分量内含未标注或不可分类线段时整分量跳过并点名；整个命令一个写事务，一次 U 可整体撤销；不修改标注文字，不影响 U1F/U1U 统计。"),
                E(CommandIds.LegacyArch, "拱桥开洞", "UNR", "调用 U1R 的拱桥开洞功能", "兼容旧命令名。"),
                E(CommandIds.Tray100, "桥架 100", "U1Q1", "为选中曲线生成 100 mm 桥架平行标注", "正式命令；连续段自动合并为一趟（一条连续红线+一个标注），长度初值按线上 U1L 毫米标合计推算、可手改。"),
                E(CommandIds.LegacyTray100, "桥架 100", "UNQ1", "调用 U1Q1 的桥架标注功能", "兼容旧命令名。"),
                E(CommandIds.Tray200, "桥架 200", "U1Q2", "为选中曲线生成 200 mm 桥架平行标注", "正式命令；连续段自动合并为一趟（一条连续红线+一个标注），长度初值按线上 U1L 毫米标合计推算、可手改。"),
                E(CommandIds.LegacyTray200, "桥架 200", "UNQ2", "调用 U1Q2 的桥架标注功能", "兼容旧命令名。"),
                E(CommandIds.Tray400, "桥架 400", "U1Q4", "为选中曲线生成 400 mm 桥架平行标注", "正式命令；连续段自动合并为一趟（一条连续红线+一个标注），长度初值按线上 U1L 毫米标合计推算、可手改。"),
                E(CommandIds.LegacyTray400, "桥架 400", "UNQ4", "调用 U1Q4 的桥架标注功能", "兼容旧命令名。"),
                E(CommandIds.Fill, "清单生成", "U1F", "读取机台数据和图纸统计，生成 CAD 清单并同步 BOQ", "写入前执行字段、容量和清单预检。确认窗列出图层矫正报告（电缆/桥架/线管移正计数），矫正随写事务执行（一次 U 可回退，U1SET 开关 UNC_FILL_LAYER_GOVERNOR）；命令行输出图框内 U1L 路由连通性诊断（报告级，不拦截）。"),
                E(CommandIds.FillUpdate, "清单更新", "U1U", "按当前图框和图纸统计更新已有清单", "设备内预留为 0 或留空时，单框可点「去核对」直接修改，批量在写入前集中核对。可保留 0，下次更新会再次提醒。多图框统一预检后使用一个 CAD 事务。未匹配固定清单的项目（任意类别）在写入前集中选择替代；复制图框的设备内预留按源框值预填、核对后确认；跨文件复制/移动的图框自动收下原有预留与替代。回路不全的机台默认不生成其 BOQ，可按提示逐台确认强制生成（仅含已画回路）。确认窗左侧带图框 3D 路由预览（按毫米标重建线路：带毫米标的线段断口按 U1SET 容差接上，桥架/线管/软管随段显示，上游端/设备端取离上游块/设备块最近的路线末端；拖动旋转/滚轮缩放/双击复位，批量窗选中行切换图框），预览底部点名识别出的问题（没有毫米标的线段、被容差接上的断口、找不到宿主的桥架标注）；列表含「连通性」列（✔ 一条链 / ⚠ 孤立段，报告级不拦截）；图层矫正（U_CABLE/U_TRAY/U_CONDUIT）随写事务执行。"),
                E(CommandIds.Submit, "当前图框提交", "U1S", "只读当前图框清单并提交项目数量到 BOQ", "不修改 CAD；支持多个 frame_20260812/frame/xframe/xframe_v2/FRAME_20261102/FRAME_20261119 图框；BOQ 只写本地输出目录，不上传、不联网。"),
                E(CommandIds.Conduit, "线管标注", "U1C", "为选中曲线生成线管平行标注", "使用 U1SET 中保存的默认管径；连续段自动合并为一趟，标注位置独立配置（默认与桥架同车道：上侧 15——有线管的线不会有桥架，不会重叠）；预选 Ruanguan/图框时同步写入软管型号和长度。"),
                E(CommandIds.Conduit20, "20 mm 线管标注", "U1C20", "按固定清单 20 mm 型号生成线管平行标注", "固定生成 2000mm 占位长度；不改变 U1SET 默认管径。"),
                E(CommandIds.Conduit25, "25 mm 线管标注", "U1C25", "按固定清单 25 mm 型号生成线管平行标注", "固定生成 2000mm 占位长度；不改变 U1SET 默认管径。"),
                E(CommandIds.Conduit38, "38 mm 线管标注", "U1C38", "按固定清单 38 mm 型号生成线管平行标注", "固定生成 2000mm 占位长度；不改变 U1SET 默认管径。"),
                E(CommandIds.Conduit51, "51 mm 线管标注", "U1C51", "按固定清单 51 mm 型号生成线管平行标注", "固定生成 2000mm 占位长度；不改变 U1SET 默认管径。"),
                E(CommandIds.About, "关于与授权", "U1A", "查看版本、授权、开发者和使用条款", "只读操作。"),
                E(CommandIds.Settings, "配置中心", "U1SET", "集中设置绘图、统计、清单、图框与排版、输出、日志与操作记录参数", "保存前验证路径和数值范围；支持导出/导入 Base64 配置分享码（包含变更预览，只含可分享配置项）。「图框与排版」页可设置图框内制图信息表（专业/楼层/制图/审核/日期/版本）每一列写什么——固定文字或占位符（如 (楼层)、(U1F创建时间)、(U1U更新时间)），留空不改该格；另有清单标题模板与 XLAYOUT 的图框间距、标签字高、标签离图框距离、标签净距、黄色提示框开关。"),
                E(CommandIds.DataRefresh, "刷新机台数据", "U1DATA", "在后台刷新 U1SET 配置的机台工作簿（本地/UNC 文件或网络地址）", "支持本地/UNC 与 HTTP/HTTPS 地址；网络下载只在刷新时进行，其余命令不联网。刷新完成前各命令继续读取上一次成功的 SQLite 快照，失败不会替换旧数据。"),
                E(CommandIds.DwgExportShort, "DWG 自动导出快捷命令", "U1D", "调用 U1DWG 导出选中的图框", "与 U1DWG 功能完全相同。"),
                E(CommandIds.DwgExport, "DWG 自动导出", "U1DWG", "按机台导出选中的 frame_20260812/frame/xframe/xframe_v2/FRAME_20261102/FRAME_20261119 图框", "同机台图框在独立 DWG 中横向排列；文件写到输出目录的机台文件夹（与 BOQ/PDF 同夹）。回路不全的机台默认跳过，可在选择窗勾选强制导出；不上传、不联网。"),
                E(CommandIds.XLayout, "图框自动排版", "XLAYOUT", "选择图框后点击排版基准点，按机台 ID 分行排版并统计回路", "选择窗里可选排列方案：按机台完整性（完整在前，默认）/按机台ID顺序/按上游编号（同上游一行），行内回路按机台 Excel 行序；直接回车使用原点；每行首框左侧生成行标签文字（机台 ID 或上游编号）；整行移走后，原位保留原色行首文字，便于查找图框的原位置。原地重排或排回原位会复用同一行的标签。黄色提示框随参与图框更新。手工文字和黄线按原样保留。目标位置与未参与图框重叠时先报冲突并允许重新选点/取消，不写入图形；跨框图元不随框移动并报告句柄/类型。筛选框支持区间词（如 M603-M612，按编号精确锚定）、前缀词（MS*）、排除词（!MS*，可与正向词组合），普通词仍为子串包含、任一命中即保留。选择窗打开时默认不勾选任何回路：搜索只过滤列表显示，勾选状态跨搜索保留，点「开始排版」以全部已勾选回路为准（不因当前搜索词丢弃已勾选回路）；「全选/全不选/反选」只作用于当前列表可见项。「导入清单…」可从 Excel/CSV 导入机台ID/回路名称/上游编号（表头自动认列），按清单预勾选并提示找不到的条目（导入是显式动作，再次导入按新清单重设勾选）；排版完成后统计窗可「导出 Excel」，以清单为纲逐条给出执行结果（已参与排版/未参与排版/不在本次范围/图纸中不存在——仅全图核查确证时才记“图纸中不存在”）与业务完整性（完整/不全/待确认/未核实；整台 Done=该机台应有回路全部参与并核实无缺/无多/无重复/无待确认/无上游冲突）；同名回路指定上游的条目只核对被指定那一条，重复/错误/过期身份键不凑数。同机台同名回路（上游编号不同）按回路身份区分：不再当成重复图框，按上游排版时各归各的上游行；图框没记录上游编号的同名回路归「同名回路待确认」行，对其执行 U1F 或 U1U 指认后消除。图框记录的上游与台账要求不一致时按图框记录分组并显式提示“上游冲突”（台账要求值同时列出），不静默覆盖；台账不可用或未登记时保留图框记录的上游并标明来源。统计窗点机台行可看全量回路名单，图框明细双击可定位到图框。"),
                E(CommandIds.Statistics, "机台回路统计", "XSTS", "统计框选机台的已选、应有和缺少回路，附一框一行的清单汇总并导出 xlsx", "结果窗和 Excel 的「图框明细」每个图框只占一行，前四列为机台ID、回路名称、上游编号、图框ID（当前CAD句柄），后面依次为电缆型号/米数、桥架型号/米数、软管型号/米数、线管型号/米数，其他实际清单继续追加型号/数量列。缺项留空，不拼接型号与数量。悬浮详情和 Excel 批注保留原始项目名称、项目特征、清单序号、单位、数量和编码；空清单、重复及读取失败的图框保留定位信息。同机台同名回路（上游编号不同）各算一条回路，靠图框记录的上游编号区分；图框没记录上游编号的同名回路列入「待确认」，对其执行 U1F 或 U1U 指认后消除。仅比较本次框选机台的回路，基准读取 U1DATA/U1SET 刷新后的 SQLite 快照，不读取源 Excel、不联网。"),
                E(CommandIds.Merge, "DWG 批量合并", "Xmerge", "通过 GUI 拖入 DWG 或文件夹，递归收集并按 XLAYOUT 规则合并到当前图纸", "文件夹会遍历所有子目录；源文件只读，不会被修改。无法读取的文件（需要修复/损坏/被占用）会逐一点名，确认后跳过并继续合并其余文件（D-051）。"),
                E(CommandIds.LegacyStatistics, "文字统计汇总", "UNADD", "统计 TEXT/MTEXT 中的电缆、桥架和线管长度", "多行文字和统计分类可在 U1SET 独立开关。"),
                E(CommandIds.Help, "命令帮助", "U1HELP", "显示全部公开命令的功能、用法和注意事项", "只读操作。"),
                E(CommandIds.ClientLogin, "在线登录", "UNC_LOGIN", "使用 UNCAD 账号登录并在本机上线；一个账号同时只有一台设备在线", "授权缺失、过期或被其它设备顶掉时仍可运行，是在线授权的恢复入口；重新登录即在本机抢回授权（服务端不支持免密抢回），成功后立即做一次心跳校验。"),
                E(CommandIds.PdfExport, "PDF 出图", "U1PDF", "框选图框，每个图框（一个回路）导出一份彩色 PDF 到本地输出目录", "一台机台有多个回路时会有多份 PDF；文件写到输出目录的机台文件夹（与 BOQ/DWG 同夹）；机台内有同名回路时文件名带上上游编号（<机台>_<回路>_<上游>.pdf），其余情况为 <机台>_<回路>.pdf，同名自动去重；不上传、不联网；回路名取自图框已填充身份，与 U1F/U1U 生成口径一致。需要 AutoCAD 自带的“DWG To PDF.pc3”打印设备；出图较慢时命令行会逐份显示进度。"),
                E(CommandIds.BatchPlot, "批量打印", "U1BP", "打开批量打印面板：图框库识别、矩形框扫描、单张打印；输出 PDF/PNG/JPG/DWF 或按图框拆 DWG", "D-062：内嵌 LA 批量打印（MIT 许可）。支持图框信息库（图名/图号/图幅/比例）、跨文件批量扫描与批打、PDF 合并、图纸目录和拆图；首次加载时把随包 PIA2/PIA3 绘图仪模板安装到当前 CAD 的 Plotters 目录。兼容命令 ZBP_* 仍可用但不在 UNCAD 帮助/审计内；自动加载与自建 Ribbon 的安装命令在 UNCAD 中自动跳过（安装包/Ribbon 已由 UNCAD 统一管理）。")
            };

        public static IReadOnlyList<CommandHelpEntry> All => Entries;

        public static CommandHelpEntry Find(string command)
            => Entries.FirstOrDefault(entry => string.Equals(entry.Command, command,
                StringComparison.OrdinalIgnoreCase));

        private static CommandHelpEntry E(string command, string name, string usage,
            string function, string notes)
            => new CommandHelpEntry(command, name, usage, function, notes);
    }
}
