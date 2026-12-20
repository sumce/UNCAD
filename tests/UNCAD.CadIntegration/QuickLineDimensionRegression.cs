using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using UNCAD.Cad;
using UNCAD.Cad.QuickLine;
using UNCAD.Core.QuickLine;

namespace UNCAD.CadIntegration
{
    public sealed partial class U1QSelfTestCommand
    {
        private static void VerifyQuickLineDimensions(CadContext ctx)
        {
            // 真实对齐尺寸、带前后缀的转角尺寸，以及尺寸旁另有 U1L 占位文字。
            for (int i = 0; i < 3; i++)
            {
                var fixture = new List<ObjectId>();
                try
                {
                    var start = new Point3d(81000000, 83000000 + 20000 * i, 0);
                    var end = start + new Vector3d(3000, 0, 0);
                    var offset = start + new Vector3d(1500, 500, 0);
                    string original = i == 1 ? "L=<> mm" : "";
                    ObjectId lineId, dimensionId, textId = ObjectId.Null;
                    using (var tr = ctx.Db.TransactionManager.StartTransaction())
                    {
                        lineId = ctx.AddToCurrentSpace(tr, new Line(start, end));
                        fixture.Add(lineId);
                        Dimension dimension = i == 1
                            ? (Dimension)new RotatedDimension(0, start, end, offset,
                                original, ctx.Db.Dimstyle)
                            : new AlignedDimension(start, end, offset, original, ctx.Db.Dimstyle);
                        dimensionId = ctx.AddToCurrentSpace(tr, dimension);
                        fixture.Add(dimensionId);
                        if (i == 2)
                        {
                            textId = ctx.AddToCurrentSpace(tr, new DBText
                            {
                                Position = start + new Vector3d(1200, 50, 0),
                                Height = 130,
                                TextString = "2000mm"
                            });
                            fixture.Add(textId);
                            Require(QuickLineCadService.TryLinkLineAndLabel(ctx, tr,
                                lineId, textId), "U1LX link measured placeholder");
                        }
                        tr.Commit();
                    }

                    QuickLineCadSegment Scan() => QuickLineCadService.Scan(ctx,
                        new QuickLineScanOptions { IncludeUnlabelled = true,
                            RootLineId = lineId, EndpointTolerance = 1.0 })
                        .Single(segment => segment.LineId == lineId);
                    QuickLineCadSegment before = Scan();
                    Require(before.LabelId == (i == 2 ? textId : dimensionId)
                        && before.LabelKind == "Dimension" && before.LabelMillimetres == 3000,
                        "U1LX dimension observation and write target " + i);
                    Require(QuickLineCadService.TryWriteSegmentMillimetre(ctx, before,
                            null, out bool kept) && kept == (i != 2),
                        "U1LX Enter preserves only actual dimensions " + i);
                    using (var tr = ctx.Db.TransactionManager.StartTransaction())
                    {
                        var dimension = (Dimension)tr.GetObject(dimensionId, OpenMode.ForRead);
                        Require((dimension.DimensionText ?? "") == original
                            && !QuickLineMetadataStore.HasCompletionMarker(dimension),
                            "U1LX Enter leaves dynamic text and metadata intact " + i);
                        if (i == 2)
                        {
                            var text = (DBText)tr.GetObject(textId, OpenMode.ForRead);
                            Require(text.TextString == "3000mm"
                                && QuickLineMetadataStore.HasCompletionMarker(text),
                                "U1LX Enter writes observed value to linked text");
                        }
                        tr.Commit();
                    }

                    if (i == 2) continue;
                    double typed = i == 0 ? 3000 : 2400;
                    Require(QuickLineCadService.TryWriteSegmentMillimetre(ctx, before,
                            typed, out kept) && !kept,
                        "U1LX explicit input overrides dimension even at the same value " + i);
                    QuickLineCadSegment after = Scan();
                    Require(after.LabelId == dimensionId && after.LabelMillimetres == typed
                        && after.LabelText == QuickLineMillimeterText.Format(typed),
                        "U1LX explicit dimension override after rescan " + i);
                }
                finally { CleanupIds(ctx.Db, fixture); }
            }
        }
    }
}
