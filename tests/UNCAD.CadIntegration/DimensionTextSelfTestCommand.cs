using System;
using System.IO;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using UNCAD.Cad;
using UNCAD.Core.Text;

namespace UNCAD.CadIntegration
{
    public sealed class DimensionTextSelfTestCommand
    {
        [CommandMethod("UNCAD_U1DT_SELFTEST")]
        public void Run()
        {
            Document document = Application.DocumentManager.MdiActiveDocument;
            Database database = document.Database;
            var context = new CadContext(document);
            using (Transaction transaction = database.TransactionManager.StartTransaction())
            {
                var space = transaction.GetObject(database.CurrentSpaceId,
                    OpenMode.ForWrite) as BlockTableRecord;
                var dimension = new AlignedDimension(
                    new Point3d(0, 0, 0), new Point3d(3000, 0, 0),
                    new Point3d(0, 500, 0), @"{\fSimSun;3000mm}",
                    database.Dimstyle)
                {
                    TextPosition = new Point3d(1500, 500, 0),
                    TextRotation = Math.PI / 6.0
                };
                ObjectId dimensionId = space.AppendEntity(dimension);
                transaction.AddNewlyCreatedDBObject(dimension, true);

                DimensionTextConversionResult result =
                    AlignedDimensionTextConverter.Convert(context, transaction,
                        new[] { dimensionId }, 222.0);
                if (result.ConvertedCount != 1 || dimension.IsErased
                    || dimension.DimensionText != DimensionTextFormatter.SuppressedDimensionText)
                    throw new InvalidOperationException("U1DT did not preserve and suppress the source dimension.");

                var text = transaction.GetObject(result.TextIds[0], OpenMode.ForRead) as DBText;
                if (text == null || text.TextString != "3000mm"
                    || Math.Abs(text.Height - 222.0) > 0.0001
                    || Math.Abs(text.Rotation - Math.PI / 6.0) > 0.0001
                    || text.AlignmentPoint.DistanceTo(new Point3d(1500, 500, 0)) > 0.0001)
                    throw new InvalidOperationException("U1DT text value, height, angle or position is incorrect.");

                DimensionTextConversionResult repeated =
                    AlignedDimensionTextConverter.Convert(context, transaction,
                        new[] { dimensionId }, 222.0);
                if (repeated.ConvertedCount != 0 || repeated.AlreadyConvertedCount != 1)
                    throw new InvalidOperationException("Repeated U1DT created duplicate text.");

                foreach (double scale in new[] { 2.0, -2.0 })
                {
                    var slanted = new AlignedDimension(Point3d.Origin, new Point3d(3000, 4000, 0),
                        new Point3d(-1000, 3500, 0), "实测<>", database.Dimstyle);
                    ObjectId id = space.AppendEntity(slanted);
                    transaction.AddNewlyCreatedDBObject(slanted, true);
                    slanted.Dimlfac = scale;
                    slanted.Dimpost = "<>mm";
                    slanted.Dimdec = 0;
                    slanted.Dimtih = false;
                    slanted.Dimtoh = false;
                    slanted.RecomputeDimensionBlock(true);
                    var converted = AlignedDimensionTextConverter.Convert(context, transaction,
                        new[] { id, id }, 222.0);
                    var actual = (DBText)transaction.GetObject(converted.TextIds[0], OpenMode.ForRead);
                    if (converted.ConvertedCount != 1 || actual.TextString != (scale > 0 ? "实测10000mm" : "实测5000mm")
                        || Math.Abs(actual.Rotation - Math.Atan2(4, 3)) > 1e-6)
                        throw new InvalidOperationException("U1DT display mismatch: "
                            + actual.TextString + ", angle " + actual.Rotation);
                }
            }

            document.Editor.WriteMessage("\nUNCAD_U1DT_SELFTEST:PASS\n");
            string resultPath = Environment.GetEnvironmentVariable(
                "UNCAD_CAD_INTEGRATION_RESULT");
            if (!string.IsNullOrWhiteSpace(resultPath))
                File.WriteAllText(resultPath, "PASS");
        }
    }
}
