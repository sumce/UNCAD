using System;
using System.Collections.Generic;
using System.IO;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using UNCAD.Cad;
using UNCAD.Cad.QuickLine;
using UNCAD.Features.Fill;
using UNCAD.Features.XAuto;

namespace UNCAD.CadIntegration
{
    /// <summary>
    /// UNCAD_XAUTO_RELINK_SELFTEST（3.8.0.16，Xauto 开洞重挂真机自检）：
    /// 现场报告“Xauto 之后横着的毫米标识别不到（设备预留）”——Xauto 的扫描把
    /// 几何靠近的毫米数文字配对成某段毫米标，开洞换线后旧实现无条件补写
    /// U1LX 关联；设备预留标（D-043，关联是复制残留的 "0"/悬空）一旦被补上
    /// 活线关联，U1F/U1U 的 D-043 排除口就再也不收它。断言——
    /// ①真正指向旧线的 U1L 标注：关联改挂到新实体（3.2.0.6 语义不回归）；
    /// ②垃圾关联 "0" 的横排毫米标：不改挂，仍是 D-043 候选（现场修复点）；
    /// ③无关联文字、关联指向别条活线的文字：都不补写关联。
    /// </summary>
    public sealed class XautoRelinkSelfTestCommand
    {
        private const double BaseX = 92006000;
        private const double BaseY = 92006000;

        [CommandMethod("UNCAD_XAUTO_RELINK_SELFTEST")]
        public void Run()
        {
            Document document = Application.DocumentManager.MdiActiveDocument;
            CadContext context = new CadContext(document);
            var created = new List<ObjectId>();
            try
            {
                ObjectId replacedLineId, otherLineId, newPolylineId;
                ObjectId realLabelId, garbageLabelId, plainLabelId, foreignLabelId;
                using (Transaction transaction = document.Database.TransactionManager
                    .StartTransaction())
                {
                    replacedLineId = context.AddToCurrentSpace(transaction, new Line(
                        new Point3d(BaseX, BaseY, 0),
                        new Point3d(BaseX + 3000, BaseY, 0)));
                    otherLineId = context.AddToCurrentSpace(transaction, new Line(
                        new Point3d(BaseX, BaseY + 5000, 0),
                        new Point3d(BaseX + 3000, BaseY + 5000, 0)));
                    var polyline = new Polyline();
                    polyline.AddVertexAt(0, new Point2d(BaseX, BaseY), 0.0, 0.0, 0.0);
                    polyline.AddVertexAt(1, new Point2d(BaseX + 1500, BaseY), 0.0, 0.0, 0.0);
                    polyline.AddVertexAt(2, new Point2d(BaseX + 1500, BaseY + 1500), 0.0, 0.0, 0.0);
                    newPolylineId = context.AddToCurrentSpace(transaction, polyline);

                    realLabelId = AddLabel(context, transaction, "3000mm",
                        BaseX + 1350, BaseY + 260);
                    garbageLabelId = AddLabel(context, transaction, "2000mm",
                        BaseX + 1500, BaseY + 5000 + 260);
                    plainLabelId = AddLabel(context, transaction, "1000mm",
                        BaseX + 500, BaseY + 260);
                    foreignLabelId = AddLabel(context, transaction, "4500mm",
                        BaseX + 1350, BaseY + 5000 + 600);

                    // ①真 U1L 标注：关联指向将被替换的线。
                    Require(QuickLineCadService.TryLinkLineAndLabel(context,
                            transaction, replacedLineId, realLabelId),
                        "U1LX association must be writable on fixture");
                    // ②复制残留的设备预留标：关联是句柄字面量 "0"（3.3.3.1 的
                    // “垃圾关联”现场形态）。
                    Require(QuickLineMetadataStore.EnsureApplication(
                            document.Database, transaction), "U1LX RegApp must be ensured");
                    var garbage = (Entity)transaction.GetObject(garbageLabelId,
                        OpenMode.ForWrite);
                    garbage.XData = QuickLineMetadataStore.Build(garbage, "0", false);
                    // ④关联指向另一条活线（扫描把文字配到错误线段时的形态）。
                    Require(QuickLineCadService.TryLinkLineAndLabel(context,
                            transaction, otherLineId, foreignLabelId),
                        "foreign association fixture must be writable");
                    transaction.Commit();
                }
                created.AddRange(new[]
                {
                    replacedLineId, otherLineId, newPolylineId, realLabelId,
                    garbageLabelId, plainLabelId, foreignLabelId
                });

                string replacedHandle = replacedLineId.Handle.ToString();
                string newHandle = newPolylineId.Handle.ToString();
                using (Transaction transaction = document.Database.TransactionManager
                    .StartTransaction())
                {
                    // ① 真标注：改挂到新实体。
                    Require(XAutoFeature.RelinkHopLabel(context, transaction,
                            replacedHandle, newPolylineId, realLabelId)
                        == XAutoFeature.HopLabelRelinkResult.Relinked,
                        "a real U1LX label must be relinked to the new entity");
                    Require(string.Equals(QuickLineMetadataStore
                            .ReadAssociatedLineHandle((Entity)transaction.GetObject(
                                realLabelId, OpenMode.ForRead)), newHandle,
                            StringComparison.OrdinalIgnoreCase),
                        "relinked label association must point at the new entity");

                    // ② 垃圾关联预留标：不补写、仍是 D-043 候选。
                    Require(XAutoFeature.RelinkHopLabel(context, transaction,
                            replacedHandle, newPolylineId, garbageLabelId)
                        == XAutoFeature.HopLabelRelinkResult.NotApplicable,
                        "a garbage-associated reserve marker must not be relinked");
                    Require(string.Equals(QuickLineMetadataStore
                            .ReadAssociatedLineHandle((Entity)transaction.GetObject(
                                garbageLabelId, OpenMode.ForRead)), "0",
                            StringComparison.Ordinal),
                        "the reserve marker association must stay untouched");
                    Require(DeviceReserveMarkerReader.Collect(transaction,
                            new[] { garbageLabelId }).Hits.Count == 1,
                        "after Xauto the horizontal reserve marker must remain a D-043 candidate");

                    // ③ 无关联文字：不补写。
                    Require(string.IsNullOrWhiteSpace(QuickLineMetadataStore
                            .ReadAssociatedLineHandle((Entity)transaction.GetObject(
                                plainLabelId, OpenMode.ForRead))),
                        "plain label fixture must start without association");
                    Require(XAutoFeature.RelinkHopLabel(context, transaction,
                            replacedHandle, newPolylineId, plainLabelId)
                        == XAutoFeature.HopLabelRelinkResult.NotApplicable,
                        "an unassociated geometric label must not be relinked");
                    Require(string.IsNullOrWhiteSpace(QuickLineMetadataStore
                            .ReadAssociatedLineHandle((Entity)transaction.GetObject(
                                plainLabelId, OpenMode.ForRead))),
                        "an unassociated label must stay unassociated");

                    // ④ 关联指向别的活线：不改挂，保留原关联。
                    Require(XAutoFeature.RelinkHopLabel(context, transaction,
                            replacedHandle, newPolylineId, foreignLabelId)
                        == XAutoFeature.HopLabelRelinkResult.NotApplicable,
                        "an association pointing at another line must not be relinked");
                    Require(string.Equals(QuickLineMetadataStore
                            .ReadAssociatedLineHandle((Entity)transaction.GetObject(
                                foreignLabelId, OpenMode.ForRead)),
                            otherLineId.Handle.ToString(),
                            StringComparison.OrdinalIgnoreCase),
                        "a foreign label association must stay on its own line");
                    transaction.Commit();
                }

                document.Editor.WriteMessage("\nUNCAD_XAUTO_RELINK_SELFTEST:PASS\n");
                WriteResult("PASS");
            }
            catch (System.Exception ex)
            {
                WriteResult("FAIL: " + ex.Message);
                try
                {
                    document.Editor.WriteMessage(
                        "\nUNCAD_XAUTO_RELINK_SELFTEST:FAIL " + ex.Message + "\n");
                }
                catch { /* 输出尽力而为 */ }
            }
            finally
            {
                Cleanup(document.Database, created);
            }
        }

        private static ObjectId AddLabel(CadContext context, Transaction transaction,
            string text, double x, double y)
            => context.AddToCurrentSpace(transaction, new DBText
            {
                TextString = text,
                Position = new Point3d(x, y, 0),
                Height = 180.0,
                Rotation = 0.0
            });

        private static void Require(bool condition, string message)
        {
            if (condition) return;
            WriteResult("FAIL: " + message);
            throw new InvalidOperationException("Xauto 重挂自检: " + message);
        }

        private static void WriteResult(string text)
        {
            string path = Environment.GetEnvironmentVariable(
                "UNCAD_CAD_INTEGRATION_RESULT");
            if (!string.IsNullOrWhiteSpace(path)) File.WriteAllText(path, text);
        }

        private static void Cleanup(Database database, IEnumerable<ObjectId> ids)
        {
            try
            {
                using (Transaction transaction = database.TransactionManager
                    .StartTransaction())
                {
                    foreach (ObjectId id in ids)
                    {
                        try
                        {
                            DBObject entity = transaction.GetObject(id,
                                OpenMode.ForWrite, true);
                            if (entity != null && !entity.IsErased) entity.Erase();
                        }
                        catch { /* 清理尽力而为 */ }
                    }
                    transaction.Commit();
                }
            }
            catch { /* 清理尽力而为 */ }
        }
    }
}
