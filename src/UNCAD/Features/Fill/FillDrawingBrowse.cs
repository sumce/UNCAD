using System;
using System.Windows;
using System.Windows.Controls.Primitives;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using UNCAD.Cad;
using UNCAD.Infra;
using UNCAD.UI;
using AcApplication = Autodesk.AutoCAD.ApplicationServices.Application;

namespace UNCAD.Features.Fill
{
    /// <summary>
    /// 在现有模态评审/命令上下文内短暂让出 CAD 编辑器，仅供浏览。
    /// 不启动新命令、不写数据库、不跨事务等待；点选结果不参与工程量。
    /// </summary>
    internal static class FillDrawingBrowse
    {
        internal static void Attach(CadContext ctx, Window window, ButtonBase button)
        {
            if (ctx == null) throw new ArgumentNullException(nameof(ctx));
            ReviewBrowseButton.Bind(window, button, () => Browse(ctx, window));
        }

        private static bool Browse(CadContext ctx, Window window)
        {
            try
            {
                if (!ReferenceEquals(AcApplication.DocumentManager.MdiActiveDocument, ctx.Doc)
                    || ctx.Db.TransactionManager.NumberOfActiveTransactions != 0)
                {
                    ctx.Write("\n[UNCAD] 当前文档或事务状态已变化，本次核对已取消，请重新执行命令。");
                    return false;
                }

                Database database = ctx.Db;
                ObjectId space = ctx.CurrentSpaceId;
                bool changed = false;
                // 防御透明命令/第三方回调引发的工程对象变化。
                // 普通视图平移缩放不应因视口状态变化而被当成线路修改。
                ObjectEventHandler objectChanged = (sender, args) =>
                {
                    if (AffectsReview(args.DBObject)) changed = true;
                };
                ObjectErasedEventHandler objectErased = (sender, args) =>
                {
                    if (AffectsReview(args.DBObject)) changed = true;
                };

                database.ObjectModified += objectChanged;
                database.ObjectAppended += objectChanged;
                database.ObjectErased += objectErased;
                try
                {
                    using (ctx.Ed.StartUserInteraction(window))
                    {
                        var prompt = new PromptPointOptions(
                            "\n[UNCAD] 查看图纸：滚轮缩放、中键平移；按 Enter/Esc 或单击一点返回核对（勿修改图纸）: ")
                        {
                            AllowNone = true
                        };
                        // 仅利用 CAD 原生输入循环进行导航，绝不使用拾取坐标。
                        PromptPointResult result = ctx.Ed.GetPoint(prompt);
                        if (result.Status != PromptStatus.OK
                            && result.Status != PromptStatus.None
                            && result.Status != PromptStatus.Cancel)
                            changed = true;
                    }
                }
                catch (Autodesk.AutoCAD.Runtime.Exception ex)
                    when (ex.ErrorStatus == Autodesk.AutoCAD.Runtime.ErrorStatus.UserBreak)
                {
                    // 浏览期间 Esc 仅返回原窗口，不代表取消整次填充。
                }
                finally
                {
                    database.ObjectErased -= objectErased;
                    database.ObjectAppended -= objectChanged;
                    database.ObjectModified -= objectChanged;
                }

                if (changed
                    || !ReferenceEquals(AcApplication.DocumentManager.MdiActiveDocument, ctx.Doc)
                    || ctx.CurrentSpaceId != space)
                {
                    ctx.Write("\n[UNCAD] 浏览期间检测到图纸或空间变化，本次核对已取消，请重新扫描。");
                    return false;
                }
                return true;
            }
            catch (System.Exception ex)
            {
                Log.Error("清单评审 CAD 浏览失败，取消原核对", ex);
                try { ctx.Write("\n[UNCAD] 查看图纸失败，本次核对已取消，请重新执行命令：" + ex.Message); }
                catch { /* 文档可能已关闭；不继续使用原评审结果。 */ }
                return false;
            }
        }

        private static bool AffectsReview(DBObject obj)
        {
            return (obj is Entity && !(obj is Viewport))
                || obj is BlockTableRecord || obj is LayerTableRecord;
        }
    }
}
