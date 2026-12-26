using System;
using System.IO;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using ZwcadBatchPlot;

namespace UNCAD.CadIntegration
{
    /// <summary>使用内存图运行 LA 的扫描及图号写入。无需打印设备、用户图框库或签章文件。</summary>
    public sealed class BatchPlotSafetySelfTestCommand
    {
        [CommandMethod("UNCAD_BATCHPLOT_SAFETY_SELFTEST")]
        public void Check()
        {
            string output = Environment.GetEnvironmentVariable("UNCAD_CAD_INTEGRATION_RESULT");
            if (string.IsNullOrWhiteSpace(output)) return;
            var active = Application.DocumentManager.MdiActiveDocument.Database;
            int writes = 0;
            void Changed(object sender, ObjectEventArgs args) => writes++;
            void Erased(object sender, ObjectErasedEventArgs args) => writes++;
            active.ObjectModified += Changed;
            active.ObjectAppended += Changed;
            active.ObjectErased += Erased;
            try
            {
                int cases = 0;
                void Verify(string label, bool ok, string detail)
                {
                    if (!ok) throw new InvalidDataException(label + " " + detail);
                    cases++;
                }
                BatchPlotCommands.RunPaperDetectionCases(Verify);
                BatchPlotCommands.RunDrawingScanCases(Verify);
                if (cases < 16) throw new InvalidDataException("矩形或纸张断言被跳过。");
                CheckIdentity();
                if (writes != 0) throw new InvalidOperationException("验证命令修改了当前图纸。");
                File.WriteAllText(output, "PASS");
            }
            catch (System.Exception ex) { File.WriteAllText(output, ex.ToString()); }
            finally
            {
                active.ObjectModified -= Changed;
                active.ObjectAppended -= Changed;
                active.ObjectErased -= Erased;
            }
        }

        private static void CheckIdentity()
        {
            using var db = new Database(true, true);
            const string name = "TEST_TITLE_01";
            var definition = new TitleBlockDefinition
            {
                BlockName = name,
                DrawingNumberRegion = LocalRectangle.FromPoints(5, 5, 80, 45),
                TitleRegion = LocalRectangle.FromPoints(100, 0, 190, 45)
            };
            ObjectId model, block, removed, live, label;
            ObjectId Add(Transaction tr, double x)
            {
                var owner = (BlockTableRecord)tr.GetObject(model, OpenMode.ForWrite);
                var reference = new BlockReference(new Point3d(x, 0, 0), block);
                var id = owner.AppendEntity(reference);
                tr.AddNewlyCreatedDBObject(reference, true);
                var number = new DBText { TextString = "B-02", Position = new Point3d(x + 10, 10, 0), Height = 2 };
                number.SetDatabaseDefaults(db);
                label = owner.AppendEntity(number);
                tr.AddNewlyCreatedDBObject(number, true);
                return id;
            }
            using (var tr = db.TransactionManager.StartTransaction())
            {
                var table = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForWrite);
                model = table[BlockTableRecord.ModelSpace];
                var record = new BlockTableRecord { Name = name };
                block = table.Add(record);
                tr.AddNewlyCreatedDBObject(record, true);
                var diagonal = new Line(Point3d.Origin, new Point3d(200, 80, 0));
                record.AppendEntity(diagonal);
                tr.AddNewlyCreatedDBObject(diagonal, true);
                removed = Add(tr, 0);
                live = Add(tr, 500);
                tr.Commit();
            }
            string oldHandle = removed.Handle.ToString();
            using (var tr = db.TransactionManager.StartTransaction())
            {
                tr.GetObject(removed, OpenMode.ForWrite).Erase();
                tr.Commit();
            }
            void Attempt(string handle, string original, string space, bool expected)
            {
                using var tr = db.TransactionManager.StartTransaction();
                var job = new PlotJob { BlockName = name, BlockHandle = handle, SpaceName = space,
                    CadTitle = "", CadDrawingNumber = original, DrawingNumber = "NEW" };
                bool changed = CadTextUpdater.TryUpdateInTransaction(tr, db, definition, job, null,
                    job.DrawingNumber, out string reason);
                if (changed != expected)
                {
                    var reference = (BlockReference)tr.GetObject(live, OpenMode.ForRead);
                    var record = (BlockTableRecord)tr.GetObject(model, OpenMode.ForRead);
                    string n = CadTextExtractor.ExtractRegionText(tr, reference, record, definition.DrawingNumberRegion);
                    string title = CadTextExtractor.ExtractRegionText(tr, reference, record, definition.TitleRegion);
                    throw new InvalidOperationException($"图框反写 {handle}/{original}/{space} 应为 {expected}，实际 {reason} 库中图号=[{n}] 图名=[{title}]");
                }
                if (expected && ((DBText)tr.GetObject(label, OpenMode.ForRead)).TextString != job.DrawingNumber)
                    throw new InvalidDataException("正确图框的图号未更新。");
                // 非文档内存库默认未启用撤销记录。每个独立断言结束时显式恢复测试基准。
                if (expected) ((DBText)tr.GetObject(label, OpenMode.ForWrite)).TextString = original;
                tr.Commit();
            }
            Attempt(oldHandle, "B-02", BlockTableRecord.ModelSpace, false);
            Attempt(oldHandle, "A-01", BlockTableRecord.ModelSpace, false);
            Attempt("", "A-01", BlockTableRecord.ModelSpace, false);
            Attempt(live.Handle.ToString(), "B-02", BlockTableRecord.PaperSpace, false);
            Attempt(live.Handle.ToString(), "A-01", BlockTableRecord.ModelSpace, false);
            Attempt(live.Handle.ToString(), "B-02", BlockTableRecord.ModelSpace, true);
            Attempt("", "B-02", BlockTableRecord.ModelSpace, true);
            using (var tr = db.TransactionManager.StartTransaction())
            {
                Add(tr, 1000);
                tr.Commit();
            }
            Attempt("", "B-02", BlockTableRecord.ModelSpace, false);
        }
    }
}
