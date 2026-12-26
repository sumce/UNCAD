using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using UNCAD.Cad;
using UNCAD.Core.Contracts;
using UNCAD.Core.Geometry;
using UNCAD.Core.QuickLine;
using UNCAD.Core.Text;
using UNCAD.Infra;

namespace UNCAD.Features.Hose
{
    /// <summary>
    /// U1B：绘制软管（3.3.3，D-054 Amendment；用户原话："绘制软管 输入 U1B 然后
    /// 让用户 自己来用类似 LINE 的方案来连线(支持多段) 回车后 用线条绘制一个
    /// 平面的管子 管子直径默认100 绿色 然后要求用户鼠标点击一个位置 点击后
    /// 自动将这个多段线的中点连向这个位置并生成文本 软管xxxxxxx 注意需要
    /// 处理好拐弯处 和首尾端"）。
    /// 交互：LINE 式连续取点（U 回退上一点，回车/空格结束）→ 至少 2 点才画
    /// （不足礼貌退出）→ 立即在写事务里生成管子轮廓（双线+拐弯圆弧+端帽，
    /// 绿色 U_HOSE）→ 提示标注位置（橡皮筋自长度中点）→ 提示标注文字
    /// （默认"100mm软管:NNNNmm"，可改）→ 引线+文字。全程一个写事务，一次 U
    /// 连同管子/引线/文本全回退；取点阶段取消=未绘制任何实体。
    /// </summary>
    [Feature("hose", "绘制软管",
        Commands = CommandIds.HoseFeatureCommands,
        Description = "LINE 式连线绘制平面软管（默认直径100，可在命令中调整）并生成软管标注")]
    public class HoseFeature : CommandBase
    {
        [CommandMethod(CommandIds.Hose)]
        public void DrawHose() => Run();

        protected override void Execute(CadContext ctx)
        {
            ProductMetadata.EnsureCommandAllowed(CommandIds.Hose);
            if (!PromptDiameter(ctx, ReadDiameter(ctx), out double diameter))
            {
                ctx.Operation?.Cancel("已取消输入软管直径，未绘制。");
                ctx.Write("\n[U1B] 已取消，本次未绘制。");
                return;
            }
            double textHeight = Settings.GetDouble(ConfigKeys.UnlHeight, 180.0);
            if (double.IsNaN(textHeight) || double.IsInfinity(textHeight)
                || textHeight <= 0)
            {
                textHeight = 180.0;
                ctx.Write("\n[U1B] 文字高度设置无效，已回退为 180。请用 U1SET 重新设置。");
            }
            ConfigPrinter.Print(ctx, "U1B",
                ("直径", TextFormatter.FormatNum(diameter)),
                ("颜色", "绿（U_HOSE）"),
                ("文字高度", TextFormatter.FormatNum(textHeight)));

            List<Point3d> points = CollectPoints(ctx);
            if (points == null)
            {
                ctx.Operation?.Cancel("已取消软管取点，未绘制。");
                ctx.Write("\n[U1B] 已取消取点，本次未绘制。");
                return;
            }
            if (points.Count < 2)
            {
                ctx.Operation?.Cancel("软管取点不足两个，未绘制。");
                ctx.Write("\n[U1B] 至少需要两个点才能绘制软管，本次未绘制。");
                return;
            }
            // GetPoint 和橡皮筋基点均在 UCS。平面软管在首点所在的 UCS
            // 等高面上规划，轮廓、引线和文字入库时使用同一个平面变换。
            double elevation = points[0].Z;
            Matrix3d planeToWorld = ctx.Ed.CurrentUserCoordinateSystem
                * Matrix3d.Displacement(Vector3d.ZAxis * elevation);
            var path = points
                .Select(point => new QuickLinePoint(point.X, point.Y))
                .ToList();
            // 几何预检：退化路径（清理后不足 2 点等）礼貌退出，不开事务。
            if (!HoseOutlinePlanner.TryPlan(path, diameter, out _, out double length))
            {
                ctx.Operation?.Fail("软管路径退化，未绘制。");
                ctx.Write("\n[U1B] 路径退化（重复/共线点过多），本次未绘制。");
                return;
            }

            // 全程一个写事务：先画管子（用户随即能看到），再交互标注，最后提交。
            // 跳过标注仍提交轮廓。宿主抛 UserBreak 等异常时未提交的事务整体回滚。
            using (Transaction transaction =
                ctx.Db.TransactionManager.StartTransaction())
            {
                HoseDrawResult result = HoseCadService.DrawOutline(ctx, transaction,
                    path, diameter, planeToWorld);
                if (result == null)
                {
                    ctx.Operation?.Fail("软管轮廓规划失败，未绘制。");
                    ctx.Write("\n[U1B] 路径退化，本次未绘制。");
                    return; // using 释放未提交事务 = 回滚
                }

                Point3d? labelPoint = PromptLabelPoint(ctx, path, length, elevation);
                if (labelPoint.HasValue)
                {
                    string text = PromptLabelText(ctx,
                        HoseAnnotationDefaults.BuildDefaultFixedText(diameter));
                    if (text == null)
                    {
                        // 文字取消 → 引线一并省去（没有指向物的引线是孤儿线）。
                        labelPoint = null;
                        ctx.Write("\n[U1B] 已跳过文字和引线，保留软管轮廓。");
                    }
                    else
                    {
                        HoseCadService.DrawAnnotation(ctx, transaction, result,
                            path, labelPoint.Value, text, textHeight);
                    }
                }
                else
                {
                    ctx.Write("\n[U1B] 已跳过标注，保留软管轮廓。");
                }
                transaction.Commit();
            }
            ctx.Write("\n[U1B] 软管绘制完成（一次 U 可整体撤销）。");
        }

        /// <summary>读软管直径（UNC_HOSE_DIAMETER，默认 100）：非法/超域回退 100。
        /// 3.3.4：下界收紧到 1（与提示文案"应在 1–1000"一致；旧判只拒 ≤0，
        /// 0&lt;d&lt;1 的设置会照画细丝管）。</summary>
        private static double ReadDiameter(CadContext ctx)
        {
            double diameter = Settings.GetDouble(ConfigKeys.HoseDiameter, 100.0);
            if (double.IsNaN(diameter) || double.IsInfinity(diameter)
                || diameter < 1 || diameter > ConduitDiameter.MaximumMillimeters)
            {
                ctx.Write("\n[U1B] 软管直径设置无效（应在 1–"
                    + ConduitDiameter.MaximumMillimeters.ToString("0",
                        CultureInfo.InvariantCulture)
                    + "），已回退为 100。请用 U1SET 重新设置。");
                return 100.0;
            }
            return diameter;
        }

        private static bool PromptDiameter(CadContext ctx, double defaultDiameter,
            out double diameter)
        {
            while (true)
            {
                var options = new PromptDoubleOptions("\n输入本次软管直径（mm，Esc 取消绘制） <"
                    + TextFormatter.FormatNum(defaultDiameter) + ">:")
                {
                    AllowNone = true,
                    AllowNegative = false,
                    AllowZero = false,
                    DefaultValue = defaultDiameter,
                    UseDefaultValue = true
                };
                PromptDoubleResult result = ctx.Ed.GetDouble(options);
                if (result.Status == PromptStatus.OK)
                {
                    if (double.IsNaN(result.Value) || double.IsInfinity(result.Value)
                        || result.Value < 1.0
                        || result.Value > ConduitDiameter.MaximumMillimeters)
                    {
                        ctx.Write("\n[U1B] 直径必须在 1–"
                            + ConduitDiameter.MaximumMillimeters
                            + " mm 范围内，请重新输入。");
                        continue;
                    }
                    diameter = result.Value;
                    return true;
                }
                if (result.Status == PromptStatus.None)
                {
                    diameter = defaultDiameter;
                    return true;
                }
                diameter = defaultDiameter;
                return false;
            }
        }

        /// <summary>
        /// LINE 式连续取点：U 回退上一点（回退到空时重新要起点），回车/空格结束
        /// 取点并返回已取点（数量不足由调用方礼貌退出）。重复点静默忽略。
        /// 只有回车/空格确认已取的点，Esc 等非正常结束返回 null，放弃整条路径。
        /// </summary>
        private static List<Point3d> CollectPoints(CadContext ctx)
        {
            var points = new List<Point3d>();
            PromptPointResult first = ctx.Ed.GetPoint("\n指定软管起点: ");
            if (first.Status != PromptStatus.OK) return null;
            points.Add(first.Value);
            while (true)
            {
                var options = new PromptPointOptions(
                    "\n指定下一点或 [撤回上一点(U)] <回车结束取点>:")
                {
                    AllowNone = true, // 回车/空格 = 结束取点
                    BasePoint = points[points.Count - 1],
                    UseBasePoint = true
                };
                options.Keywords.Add("U");
                PromptPointResult result = ctx.Ed.GetPoint(options);
                if (result.Status == PromptStatus.Keyword)
                {
                    if (points.Count > 0)
                    {
                        points.RemoveAt(points.Count - 1);
                        ctx.Write(points.Count == 0
                            ? "\n已放弃起点。"
                            : "\n已放弃上一点。");
                    }
                    else
                    {
                        ctx.Write("\n没有可放弃的点。");
                    }
                    if (points.Count == 0)
                    {
                        PromptPointResult restart = ctx.Ed.GetPoint("\n指定软管起点: ");
                        if (restart.Status != PromptStatus.OK) return null;
                        points.Add(restart.Value);
                    }
                    continue;
                }
                if (result.Status == PromptStatus.None) return points;
                if (result.Status != PromptStatus.OK) return null;
                var next = new Point3d(result.Value.X, result.Value.Y, points[0].Z);
                if (next.DistanceTo(points[points.Count - 1]) < 1e-7)
                    continue; // 重复点：静默忽略，不结束取点。
                points.Add(next);
            }
        }

        /// <summary>标注位置取点（橡皮筋自路径长度中点）；取消/回车返回 null=跳过标注。</summary>
        private static Point3d? PromptLabelPoint(CadContext ctx,
            List<QuickLinePoint> path, double length, double elevation)
        {
            QuickLinePoint mid = HoseOutlinePlanner.PointAtDistance(path, length / 2.0);
            ctx.Write("\n[U1B] 标注文字默认长度为 "
                + TextFormatter.FormatNum(HoseAnnotationDefaults.DefaultFixedLengthMillimetres)
                + " mm，可修改。软管米数按 Ruanguan 块统计。");
            var options = new PromptPointOptions("\n指定软管标注位置 <回车跳过标注，保留软管>:")
            {
                AllowNone = true,
                BasePoint = new Point3d(mid.X, mid.Y, elevation),
                UseBasePoint = true
            };
            PromptPointResult result = ctx.Ed.GetPoint(options);
            if (result.Status == PromptStatus.OK)
                return new Point3d(result.Value.X, result.Value.Y, 0);
            if (result.Status == PromptStatus.None || result.Status == PromptStatus.Cancel)
                return null;
            throw new System.InvalidOperationException("软管标注位置读取失败，已放弃绘制。");
        }

        /// <summary>标注文字（默认值可改）；回车=默认（UseDefaultValue），取消返回 null。</summary>
        private static string PromptLabelText(CadContext ctx, string defaultText)
        {
            var options = new PromptStringOptions("\n输入软管标注文字（回车使用默认值） <"
                + defaultText + ">: ")
            {
                DefaultValue = defaultText,
                UseDefaultValue = true
            };
            PromptResult result = ctx.Ed.GetString(options);
            if (result.Status == PromptStatus.OK)
            {
                string value = (result.StringResult ?? "").Trim();
                return value.Length > 0 ? value : defaultText;
            }
            if (result.Status == PromptStatus.None) return defaultText;
            if (result.Status == PromptStatus.Cancel) return null;
            throw new System.InvalidOperationException("软管标注文字读取失败，已放弃绘制。");
        }
    }
}
