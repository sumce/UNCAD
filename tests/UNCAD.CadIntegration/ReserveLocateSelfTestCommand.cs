using System;
using System.IO;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using UNCAD.Cad;
using UNCAD.Core.Geometry;
using UNCAD.Features.Fill;

namespace UNCAD.CadIntegration
{
    /// <summary>U1U 逐框提醒按句柄平移视图，同名回路不能定位到第一张图框。</summary>
    public sealed class ReserveLocateSelfTestCommand
    {
        [CommandMethod("UNCAD_RESERVE_LOCATE_SELFTEST")]
        public void Run()
        {
            string path = Environment.GetEnvironmentVariable("UNCAD_CAD_INTEGRATION_RESULT");
            if (string.IsNullOrWhiteSpace(path)) return;
            try
            {
                var ctx = new CadContext(Application.DocumentManager.MdiActiveDocument);
                var plans = new BatchFillUpdatePlan[2];
                using (var tr = ctx.Db.TransactionManager.StartTransaction())
                {
                    var blocks = (BlockTable)tr.GetObject(ctx.Db.BlockTableId, OpenMode.ForWrite);
                    var definition = new BlockTableRecord { Name = "UNCAD_TEST_" + Guid.NewGuid().ToString("N") };
                    ObjectId definitionId = blocks.Add(definition);
                    tr.AddNewlyCreatedDBObject(definition, true);
                    var edge = new Line(Point3d.Origin, new Point3d(3000, 2000, 0));
                    definition.AppendEntity(edge);
                    tr.AddNewlyCreatedDBObject(edge, true);
                    for (int i = 0; i < plans.Length; i++)
                    {
                        double x = 45000 * (i + 1), y = 12000 * (i + 1);
                        var frame = new BlockReference(new Point3d(x, y, 0), definitionId);
                        ObjectId id = ctx.AddToCurrentSpace(tr, frame);
                        string handle = id.Handle.ToString();
                        plans[i] = new BatchFillUpdatePlan
                        {
                            Region = new FrameRegionGroup
                            {
                                FrameId = id, Handle = handle,
                                Boundary = new FrameRectangle(handle, x, y, x + 3000, y + 2000)
                            },
                            ReserveIssue = BatchReserveReminderStage.Create("M1", "动力", "UP" + i,
                                handle, i == 0 ? "0" : "80")
                        };
                    }
                    tr.Commit();
                }

                bool Locate(string handle) => BatchReserveReminderStage.TryLocate(ctx, plans, handle);
                if (Locate("") || Locate("UNKNOWN"))
                    throw new InvalidOperationException("空句柄或批次外的句柄不应触发定位。");
                using (var original = ctx.Ed.GetCurrentView())
                {
                    try
                    {
                        foreach (var plan in new[] { plans[1], plans[0] })
                        {
                            FrameRegionGroup region = plan.Region;
                            var target = new Point3d(region.Boundary.MinX + 1500,
                                    region.Boundary.MinY + 1000, 0)
                                .TransformBy(CadDisplayCoordinates.WorldToDisplay(original));
                            if (!Locate(region.Handle.ToLowerInvariant()))
                                throw new InvalidOperationException("未定位到图框 " + region.Handle);
                            using (var current = ctx.Ed.GetCurrentView())
                            {
                                if (current.CenterPoint.GetDistanceTo(new Point2d(target.X, target.Y)) > 1e-4
                                    || Math.Abs(current.Height - original.Height) > 1e-4
                                    || Math.Abs(current.ViewTwist - original.ViewTwist) > 1e-6)
                                    throw new InvalidOperationException("定位错误或缩放、旋转改变 " + region.Handle);
                            }
                        }
                    }
                    finally { ctx.Ed.SetCurrentView(original); }
                }

                using (var tr = ctx.Db.TransactionManager.StartTransaction())
                {
                    var first = (BlockReference)tr.GetObject(plans[0].Region.FrameId, OpenMode.ForWrite);
                    first.Erase();
                    tr.Commit();
                }
                if (Locate(plans[0].Region.Handle))
                    throw new InvalidOperationException("已删除的图框不应再触发定位。");
                File.WriteAllText(path, "PASS");
            }
            catch (System.Exception ex)
            {
                File.WriteAllText(path, "FAIL " + ex);
            }
        }
    }
}
