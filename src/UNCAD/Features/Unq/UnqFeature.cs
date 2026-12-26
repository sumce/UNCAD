using Autodesk.AutoCAD.Runtime;
using UNCAD.Cad;
using UNCAD.Core.Contracts;
using UNCAD.Core.Excel;
using UNCAD.Core.Fill;
using UNCAD.Core.Text;
using UNCAD.Infra;

namespace UNCAD.Features.Unq
{
    /// <summary>桥架标注：生成红色原生偏移曲线和规格文字。</summary>
    [Feature("unq", "桥架标注",
        Commands = CommandIds.TrayFeatureCommands,
        Description = "选中线段生成桥架标注（红色桥架线+规格文字）")]
    public class UnqFeature : CommandBase
    {
        [CommandMethod(CommandIds.Tray100, CommandFlags.UsePickSet)]
        public void UncadTray100() => Run("桥架100*100 2500mm");

        [CommandMethod(CommandIds.Tray200, CommandFlags.UsePickSet)]
        public void UncadTray200() => Run("桥架200*100 2500mm");

        [CommandMethod(CommandIds.Tray400, CommandFlags.UsePickSet)]
        public void UncadTray400() => Run("桥架400*100 2500mm");

        [CommandMethod(CommandIds.LegacyTray100, CommandFlags.UsePickSet)] public void Unq1() => UncadTray100();
        [CommandMethod(CommandIds.LegacyTray200, CommandFlags.UsePickSet)] public void Unq2() => UncadTray200();
        [CommandMethod(CommandIds.LegacyTray400, CommandFlags.UsePickSet)] public void Unq4() => UncadTray400();

        protected override void Execute(CadContext ctx) => Execute(ctx, null);

        protected override void Execute(CadContext ctx, object state)
        {
            // U1Q1/Q2/Q4 与兼容别名都经 Run(规格) 固定传入；空回退只保留
            // 历史默认值，UNQ_TEXT 死配置键已删除（2026-11-01）。
            string requestedContent = state as string ?? "桥架200*100 2500mm";
            double mmPerGrid = Settings.GetDouble(ConfigKeys.UnaddMmPerGrid, 250.0);
            if (double.IsNaN(mmPerGrid) || double.IsInfinity(mmPerGrid) || mmPerGrid <= 0)
                mmPerGrid = 250.0;
            // 用"统计读得出"的写法：12.5 格 × 250 = 3125mm 这类长度统计读不出来，
            // 写上去下一次 U1F/U1U 会静默丢掉这条桥架，此时保留原来的格数写法。
            string content = BridgeLabelFormatter.NormalizeForWriting(requestedContent,
                mmPerGrid, "桥架200*100 2500mm");
            if (!string.Equals((requestedContent ?? "").Trim(), content,
                System.StringComparison.Ordinal))
            {
                ctx.Write("\n[U1Q] 已将桥架标识规范为“" + content
                    + "”（长度统一使用毫米；旧格数按 " + TextFormatter.FormatNum(mmPerGrid)
                    + " mm/格换算）。");
            }
            // Legacy UNQ commands route through the same implementation, so diagnostics use
            // the corresponding current U1Q name determined from the selected specification.
            string commandName = content.IndexOf("100*", System.StringComparison.Ordinal) >= 0
                ? CommandIds.Tray100
                : content.IndexOf("400*", System.StringComparison.Ordinal) >= 0
                    ? CommandIds.Tray400 : CommandIds.Tray200;
            double hgt = Settings.GetDouble(ConfigKeys.UnqHeight, 180.0);
            double lineOff = Settings.GetDouble(ConfigKeys.UnqLineOff, 15.0);
            double textOff = Settings.GetNonNegativeDouble(ConfigKeys.UnqTextOff, 0.0);
            string side = Settings.Get(ConfigKeys.UnqSide, "1");
            ProductMetadata.EnsureCommandAllowed(commandName);

            // 标注第一行写固定清单的「1.名称」，所以规格必须先在清单里找到；
            // 找不到就没有可写的型号，按 D-016 直接中止，绝不写一行没有编码的标注。
            if (!BridgeLabelFormatter.TryParseMillimetreLabel(content, out string spec,
                out double millimetres))
            {
                ctx.Operation?.Fail("无法解析桥架规格 " + content);
                ctx.Write("\n[" + commandName + "] 无法解析桥架规格“" + content
                    + "”，已取消。");
                return;
            }
            ListItem catalogItem = ListItemReader.EmbeddedCatalogIndex
                .FindBridge(BoqCatalogIndex.NormalizeBridgeSpec(spec));
            string model = BoqFeatureName.Extract(catalogItem?.Feature);
            if (catalogItem == null || model.Length == 0)
            {
                ctx.Operation?.Fail("固定清单缺少可标注桥架规格 " + spec);
                ctx.Write("\n[" + commandName + "] 固定清单中没有桥架规格“" + spec
                    + "”的可标注项目，已取消。请在固定清单中补充对应项目后重试。");
                return;
            }
            var ids = SelectionService.PickCurvesWithOffset(ctx,
                "请选择基准线段或 [设置红线距离(D)]: ",
                "\n请输入红线距基线距离", ref lineOff, value =>
                    Settings.Set(ConfigKeys.UnqLineOff, value.ToString("0.##",
                        System.Globalization.CultureInfo.InvariantCulture)));
            if (ids == null || ids.Length == 0)
            {
                ctx.Operation?.Cancel("未选择可用的桥架基准线。");
                ctx.Write("\n[" + commandName
                    + "] 未找到可处理的独立直线/二维多段线，已取消（块内线段、三维多段线或无效预选不可直接偏移）。");
                return;
            }

            ConfigPrinter.Print(ctx, commandName,
                ("规格", "\"" + spec + "\""),
                ("清单型号", "\"" + model + "\""),
                ("高度", TextFormatter.FormatNum(hgt)),
                ("红线偏移", TextFormatter.FormatNum(lineOff)),
                ("文字偏移", TextFormatter.FormatNum(textOff)),
                ("侧", side == "0" ? "下方" : "上方"));

            // D-050（2026-11-09）：选集先按端点连通分"趟"，每趟一条连续偏移线
            // + 一个标注；长度初值 = 成员线上 U1L 毫米标合计（无标签段用几何
            // 长度兜底）取整到 10——统计契约要求长度结尾为 0。桥架通常比电缆
            // 略长，用户手改无妨；连续段红线与基线交叉的旧缺陷由解析式 miter
            // 偏移根治。
            int count = ParallelCurveAnnotator.AddRuns(ctx, ids,
                new ParallelAnnotationOptions
                {
                    CurveOffset = lineOff,
                    TextOffset = textOff,
                    TextHeight = hgt,
                    Above = side != "0",
                    ColorIndex = 1,
                    AnnotationKind = "U1Q",
                    // 旧图纸上的单行“桥架200*100 2500mm”要能被认出来替换掉。
                    LegacyLabelKey = AnnotationLabelPair.CollapseText
                },
                run =>
                {
                    double estimated = run.EstimatedLengthMm > 0
                        ? run.EstimatedLengthMm : millimetres;
                    return AnnotationLabelPair.Build(model,
                        BridgeLabelFormatter.FormatLengthText(estimated));
                });

            if (count == 0) ctx.Operation?.Fail("未生成桥架标注，图纸未修改。");
            ctx.Write(count > 0
                ? "\n[" + commandName + "] 桥架标注生成完成：" + count + " 趟。"
                : "\n[" + commandName + "] 未生成桥架标注，图纸未修改。");
        }
    }
}
