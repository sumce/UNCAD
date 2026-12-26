using System.Linq;
using Autodesk.AutoCAD.Runtime;
using UNCAD.Cad;
using UNCAD.Cad.Frame;
using UNCAD.Core.Contracts;
using UNCAD.Core.Excel;
using UNCAD.Core.Fill;
using UNCAD.Core.Text;
using UNCAD.Infra;

namespace UNCAD.Features.Conduit
{
    /// <summary>线管标注：生成紫色原生偏移曲线和固定 2000mm 占位文字。</summary>
    [Feature("conduit", "线管标注",
        Commands = CommandIds.ConduitFeatureCommands,
        Description = "选中线段生成紫色线管及固定 2000mm 占位文字")]
    public class ConduitFeature : CommandBase
    {
        [CommandMethod(CommandIds.Conduit, CommandFlags.UsePickSet)]
        public void UncadConduit() => Run(null);

        [CommandMethod(CommandIds.Conduit20, CommandFlags.UsePickSet)]
        public void UncadConduit20() => Run("20");

        [CommandMethod(CommandIds.Conduit25, CommandFlags.UsePickSet)]
        public void UncadConduit25() => Run("25");

        [CommandMethod(CommandIds.Conduit38, CommandFlags.UsePickSet)]
        public void UncadConduit38() => Run("38");

        [CommandMethod(CommandIds.Conduit51, CommandFlags.UsePickSet)]
        public void UncadConduit51() => Run("51");

        protected override void Execute(CadContext ctx) => Execute(ctx, null);

        protected override void Execute(CadContext ctx, object state)
        {
            ProductMetadata.EnsureCommandAllowed(CommandIds.Conduit);
            string diameter = NormalizeDiameter(state as string
                ?? Settings.Get(ConfigKeys.ConduitDiameter, "20"));
            double hgt = Settings.GetDouble(ConfigKeys.ConduitHeight, 180.0);
            // D-050 Amendment（2026-11-15）：线管与桥架互斥（有线管的线不会有
            // 桥架），独立配置键保留，但默认落桥架车道——上侧、偏移 15，与 U1Q
            // 默认完全一致；用户显式改过的 UNC_CONDUIT_* 配置仍原样生效。
            double lineOff = Settings.GetDouble(ConfigKeys.ConduitLineOff, 15.0);
            double textOff = Settings.GetNonNegativeDouble(ConfigKeys.ConduitTextOff, 0.0);
            string side = Settings.Get(ConfigKeys.ConduitSide, "1");

            // 标注第一行写固定清单的「1.名称」，管径必须先在清单里找到；
            // 找不到就没有可写的型号，按 D-016 直接中止。
            ListItem catalogItem = ListItemReader.EmbeddedCatalogIndex
                .FindRigidConduit(diameter);
            string model = BoqFeatureName.Extract(catalogItem?.Feature);
            if (catalogItem == null || model.Length == 0)
            {
                ctx.Operation?.Fail("固定清单缺少可标注线管型号，管径 " + diameter + " mm。");
                ctx.Write("\n[U1C] 固定清单中没有 ⌀" + diameter
                    + " 线管的可标注项目，已取消。请在固定清单中补充对应项目后重试。");
                return;
            }
            string label = AnnotationLabelPair.Build(model,
                ConduitLabelFormatter.LengthText);

            var ids = SelectionService.PickCurvesWithOffset(ctx,
                "请选择线管基准线或 [设置紫线距离(D)]: ",
                "\n请输入紫线距基线距离", ref lineOff, value =>
                    Settings.Set(ConfigKeys.ConduitLineOff, value.ToString("0.##",
                        System.Globalization.CultureInfo.InvariantCulture)),
                includeInserts: true);
            if (ids == null || ids.Length == 0)
            {
                ctx.Operation?.Cancel("未选择线管基准线、图框或软管块。");
                ctx.Write("\n[U1C] 未选择线段，已取消。");
                return;
            }

            // U1C also accepts a preselected frame/Ruanguan block. Keep the
            // existing curve annotation path, and update hose labels separately
            // so INSERT entities never reach the curve offsetter.
            FillSelection ruanguanSelection = FillSelectionCollector.Split(ctx, ids);
            var curveIds = ids.Except(ruanguanSelection.FrameBlockIds)
                .Except(ruanguanSelection.RuanguanBlockIds).ToArray();
            if (ruanguanSelection.RuanguanBlockIds.Length == 0
                && ruanguanSelection.FrameBlockIds.Length == 1)
            {
                FrameRegionCollection regions = FrameRegionCollector.Collect(ctx,
                    ruanguanSelection.FrameBlockIds);
                if (regions.Errors.Count == 0 && regions.Groups.Count == 1)
                    ruanguanSelection = FillSelectionCollector.Split(ctx,
                        regions.Groups[0].EntityIds.ToArray());
                else
                    ctx.Write("\n[U1C] 无法确认图框范围，已跳过框内软管。");
            }
            FillWriteResult ruanguanResult;

            ConfigPrinter.Print(ctx, "U1C",
                ("管径", "⌀" + diameter),
                ("清单型号", "\"" + model + "\""),
                ("高度", TextFormatter.FormatNum(hgt)),
                ("紫线偏移", TextFormatter.FormatNum(lineOff)),
                ("文字偏移", TextFormatter.FormatNum(textOff)),
                ("侧", side == "0" ? "下方" : "上方"));

            int count;
            using (var transaction = ctx.Db.TransactionManager.StartTransaction())
            {
                ruanguanResult = RuanguanBlockWriter.FillModelAndLength(ctx, transaction,
                    ruanguanSelection.RuanguanBlockIds, diameter);
                // D-050：与 U1Q 同一"趟"机制——连续段合并为一条连续偏移线 + 一个
                // 标注；长度仍为 2000mm 人工占位（业务约定：不带入实测距离）。
                count = curveIds.Length == 0 ? 0
                    : ParallelCurveAnnotator.AddRuns(ctx, transaction, curveIds,
                    new ParallelAnnotationOptions
                    {
                        CurveOffset = lineOff,
                        TextOffset = textOff,
                        TextHeight = hgt,
                        Above = side != "0",
                        ColorIndex = 6,
                        AnnotationKind = "U1C",
                        // 旧图纸上的单行“⌀20线管 2000mm”要能被认出来替换掉。
                        LegacyLabelKey = AnnotationLabelPair.CollapseText
                    },
                    run => label);
                if (count > 0 || ruanguanResult.Values > 0)
                    transaction.Commit();
            }
            if (ruanguanResult.Blocks > 0)
                ctx.Write("\n[U1C] Ruanguan 已核对 " + ruanguanResult.Blocks
                    + " 个块，更新 " + ruanguanResult.Values + " 项。");

            if (count > 0)
                ctx.Write("\n[U1C] 已生成 " + count + " 趟 ⌀" + diameter + " 线管标注。"
                    + "每趟初始长度 " + ConduitLabelFormatter.LengthText
                    + " 为占位值，请按实际长度核对修改。");
            else if (ruanguanResult.Blocks == 0)
            {
                const string reason = "未生成线管标注，也未找到可核对的软管块，图纸未修改。";
                ctx.Operation?.Fail(reason);
                ctx.Write("\n[U1C] " + reason);
            }
        }

        private static string NormalizeDiameter(string value)
            => ConduitDiameter.NormalizeOrDefault(value, "20");
    }
}
