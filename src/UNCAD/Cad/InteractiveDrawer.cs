using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using UNCAD.Infra;

namespace UNCAD.Cad
{
    /// <summary>
    /// 交互式连续绘制：
    /// 点选连续绘制、回车/空格结束、U 撤销上一段、Esc 保留已画段（D-036，
    /// 2026-11-01 裁定——不要为对齐 L 命令语义而恢复“Esc 全部清除”）。
    /// 每段独立事务立即提交——点一下立即生成；真正的异常路径仍整体清除，
    /// 不留半成品。
    /// segmentBuilder：在当前事务内绘制本段，把实体 ObjectId 加入 segIds。
    /// </summary>
    public static class InteractiveDrawer
    {
        public static void Run(CadContext ctx, string firstPrompt, string nextPrompt,
            Action<Point3d, Point3d, Transaction, List<ObjectId>> segmentBuilder)
        {
            var p1res = ctx.Ed.GetPoint("\n" + firstPrompt);
            if (p1res.Status != PromptStatus.OK)
            {
                ctx.Operation?.Cancel("未指定第一点");
                return;
            }

            var drawn = new List<List<ObjectId>>(); // 每段的实体
            var allIds = new List<ObjectId>();      // 全部实体（U 逐段撤销；Esc 保留）
            // GetPoint 输入和橡皮筋基点是 UCS，数据库及撤销后读回的端点是 WCS。
            Point3d first = p1res.Value.TransformBy(ctx.Ed.CurrentUserCoordinateSystem);
            Point3d pPrev = first;
            bool cancelled = false;

            try
            {
                while (true)
                {
                    var opts = new PromptPointOptions("\n" + nextPrompt)
                    {
                        AllowNone = true,          // 回车/空格结束
                        BasePoint = pPrev.TransformBy(ctx.Ed.CurrentUserCoordinateSystem.Inverse()),
                        UseBasePoint = true
                    };
                    opts.Keywords.Add("U");        // 放弃上一段

                    var pr = ctx.Ed.GetPoint(opts);

                    if (pr.Status == PromptStatus.Keyword)
                    {
                        if (drawn.Count > 0)
                        {
                            var seg = drawn[drawn.Count - 1];
                            Erase(ctx, seg);
                            foreach (var id in seg) allIds.Remove(id);
                            drawn.RemoveAt(drawn.Count - 1);
                            pPrev = drawn.Count > 0
                                ? GetLineEnd(ctx, drawn[drawn.Count - 1][0])
                                : first;
                            ctx.Write("\n已放弃上一段操作。");
                        }
                        else
                        {
                            ctx.Write("\n没有可放弃的操作。");
                        }
                        continue;
                    }
                    if (pr.Status == PromptStatus.None) break; // 回车/空格：结束并保留
                    if (pr.Status != PromptStatus.OK)
                    {
                        cancelled = true;
                        break;
                    }

                    Point3d p2 = pr.Value.TransformBy(ctx.Ed.CurrentUserCoordinateSystem);
                    if (pPrev.DistanceTo(p2) <= 1e-9)
                    {
                        ctx.Write("\n[U1L] 两点重合，请指定不同的下一点。");
                        continue;
                    }

                    // 每段独立事务：立即提交显示
                    var segIds = new List<ObjectId>();
                    using (var tx = ctx.Db.TransactionManager.StartTransaction())
                    {
                        segmentBuilder(pPrev, p2, tx, segIds);
                        tx.Commit();
                    }

                    drawn.Add(segIds);
                    allIds.AddRange(segIds);
                    pPrev = p2;
                }
            }
            catch (Autodesk.AutoCAD.Runtime.Exception ex) when (ex.ErrorStatus == ErrorStatus.UserBreak)
            {
                cancelled = true;
                // ESC：保留已画段（D-036，2026-11-01 裁定）。每段已独立提交，
                // 直接结束即可；allIds 仍可用于后续 U 撤销。真正的异常路径
                // 仍整体清除，不留半成品。
                ctx.Write("\n[U1L] Esc 结束，已保留本次绘制的 "
                    + drawn.Count + " 段。");
            }
            catch
            {
                Erase(ctx, allIds);
                throw;
            }
            if (drawn.Count > 0) ctx.Operation?.Transaction(OperationTransactionResult.Committed);
            string summary = "保留已绘制的 " + drawn.Count + " 段";
            if (cancelled || drawn.Count == 0) ctx.Operation?.Cancel(summary);
            else ctx.Operation?.Complete(summary);
        }

        private static void Erase(CadContext ctx, List<ObjectId> ids)
        {
            if (ids == null || ids.Count == 0) return;
            try
            {
                using (var tx = ctx.Db.TransactionManager.StartTransaction())
                {
                    foreach (var id in ids)
                    {
                        if (id.IsNull || !id.IsValid) continue;
                        var e = tx.GetObject(id, OpenMode.ForWrite, true) as Entity;
                        if (e != null && !e.IsErased) e.Erase();
                    }
                    tx.Commit();
                }
            }
            catch (System.Exception ex)
            {
                Log.Error("清除失败，图纸可能保留了部分已绘制实体", ex);
                throw new InvalidOperationException("取消操作时清理已绘制实体失败，请检查图纸。", ex);
            }
        }

        private static Point3d GetLineEnd(CadContext ctx, ObjectId id)
        {
            try
            {
                using (var tx = ctx.Db.TransactionManager.StartTransaction())
                {
                    var l = tx.GetObject(id, OpenMode.ForRead) as Line;
                    return l?.EndPoint ?? Point3d.Origin;
                }
            }
            catch (System.Exception ex)
            {
                // 实体可能已被删除/回滚；继续绘制会改变用户指定的连接点，必须停止。
                Log.Error("读取线段端点失败", ex);
                throw new InvalidOperationException("撤销后无法确定下一段起点，绘制已停止。", ex);
            }
        }
    }
}
