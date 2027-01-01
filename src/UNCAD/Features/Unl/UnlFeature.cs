using System.Collections.Generic;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using UNCAD.Cad;
using UNCAD.Cad.QuickLine;
using UNCAD.Core.Contracts;
using UNCAD.Core.QuickLine;
using UNCAD.Core.Stat;
using UNCAD.Core.Text;
using UNCAD.Infra;

namespace UNCAD.Features.Unl
{
    /// <summary>
    /// U1L：连续绘制线段（交互同 AutoCAD L 命令），每段中心靠边立即生成占位文字（默认 "2000mm"）。
    /// U1SET：打开统一配置中心（线段页签）。
    /// </summary>
    [Feature("unl", "带标注线段",
        Commands = CommandIds.LineFeatureCommands,
        Description = "同 L 命令画线，每段中心靠边立即生成占位文字")]
    public class UnlFeature : CommandBase
    {
        // ===== 规范命令 =====

        [CommandMethod(CommandIds.Line)]
        public void UncadLine() => Run();

        // ===== 旧名兼容（仅注册在 CommandIds.Legacy 中的键盘别名） =====

        [CommandMethod(CommandIds.LegacyLine)]
        public void Unl() => UncadLine();

        // ===== 主逻辑 =====

        protected override void Execute(CadContext ctx)
        {
            ProductMetadata.EnsureCommandAllowed(CommandIds.Line);
            string configuredText = Settings.Get(ConfigKeys.UnlText, "2000mm");
            string txt;
            if (!QuickLineMillimeterText.TryParseCad(configuredText,
                out double configuredMillimetres) || configuredMillimetres <= 0)
            {
                txt = QuickLineMillimeterText.Format(2000.0);
                ctx.Write("\n[U1L] 线段长度设置无效，已回退为 2000mm。请在 U1SET 中输入正数毫米值。");
            }
            else
            {
                txt = QuickLineMillimeterText.Format(configuredMillimetres);
            }
            double hgt = Settings.GetDouble(ConfigKeys.UnlHeight, 180.0);
            string pos = Settings.Get(ConfigKeys.UnlPos, "1"); // 0=居中 1=靠边下 2=靠边上
            double offset = Settings.GetDouble(ConfigKeys.UnlOffset, 0.0);
            if (offset < 0) offset = 0;

            // 防御性钳制：偏移不应超过 2 倍字高
            if (offset > hgt * 2)
            {
                ctx.Write("\n[U1L] 警告：偏移设置异常（>2 倍字高），已按贴线处理。请用 U1SET 重新设置。");
                offset = 0.0;
            }

            string posName = pos == "0" ? "居中" : pos == "2" ? "靠边上" : "靠边下";
            ConfigPrinter.Print(ctx, "U1L",
                ("文字", "\"" + txt + "\""),
                ("高度", TextFormatter.FormatNum(hgt)),
                ("位置", posName),
                ("偏移", TextFormatter.FormatNum(offset)));

            string warning = CableLabelExclusion.WriteWarning(txt);
            var labels = warning.Length > 0 ? new List<ObjectId>() : null;
            InteractiveDrawer.Run(ctx, "指定第一点: ", "指定下一点或 [放弃(U)] <结束>:",
                (p1, p2, tx, segIds) =>
                {
                    // 3.3.0（D-054 特性①）：U1L 新生成的线+毫米标直接落在
                    // 法定图层 U_CABLE（缺层则建，色号 7；建层失败回退当前图层，
                    // 不阻断绘制）。每段事务里调一次幂等检查。
                    ObjectId cableLayerId = LayerGovernorService.EnsureLayer(ctx, tx,
                        UNCAD.Core.Dwg.UncadLayerStandard.CableLayerName);

                    // 线段（U_CABLE；回退=当前图层）
                    var line = EntityFactory.Line(ctx, p1, p2);
                    if (!cableLayerId.IsNull) line.LayerId = cableLayerId;
                    ctx.AddToCurrentSpace(tx, line);
                    segIds.Add(line.Id);

                    // 跟随图纸 Standard 样式，不再套用 UNC 专属字体/宽度设置
                    ObjectId styleId = StyleManager.GetDrawingStandardStyle(ctx, tx);

                    // 中心点 + 角度（保持文字正向阅读）
                    Point3d mid = GeoMath.Mid(p1, p2);
                    double ang = GeoMath.ReadableAngle(p1, p2);

                    // 占位文字位置：居中 / 靠边下 / 靠边上（单行文字，锚点即定位点）
                    Point3d txtpt;
                    AttachmentPoint align;
                    if (pos == "2")
                    {
                        txtpt = GeoMath.Polar(mid, GeoMath.SideDirection(ang, true), offset);
                        align = AttachmentPoint.BottomCenter;
                    }
                    else if (pos == "0")
                    {
                        txtpt = mid;
                        align = AttachmentPoint.MiddleCenter;
                    }
                    else
                    {
                        txtpt = GeoMath.Polar(mid, GeoMath.SideDirection(ang, false), offset);
                        align = AttachmentPoint.TopCenter;
                    }

                    var t = EntityFactory.DBText(ctx, txt, txtpt, hgt, ang, align,
                        textStyleId: styleId);
                    if (!cableLayerId.IsNull) t.LayerId = cableLayerId;
                    ctx.AddToCurrentSpace(tx, t);
                    // Persist the line/label relationship so U1LX does not
                    // have to guess when labels overlap or have been moved.
                    QuickLineCadService.TryLinkLineAndLabel(ctx, tx, line.Id, t.Id);
                    segIds.Add(t.Id);
                    labels?.Add(t.Id);
                });
            // 每段使用同一设置。结束时只提醒一次，未绘制或已全部放弃则不提示。
            if (labels != null && labels.Exists(id => id.IsValid && !id.IsErased))
                ctx.Write("\n[U1L] " + warning);
        }
    }
}
