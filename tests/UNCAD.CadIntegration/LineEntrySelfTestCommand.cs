using System;
using System.IO;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using UNCAD.Cad;
using UNCAD.Cad.QuickLine;
using UNCAD.Core.QuickLine;
using UNCAD.Features.Unl;

namespace UNCAD.CadIntegration
{
    /// <summary>用 AutoCAD 的原生命令行驱动标注循环，复扫验证最终写到各线段的值。</summary>
    public sealed class LineEntrySelfTestCommand
    {
        private static QuickLineCadSegment[] _segments;
        private static QuickLineEntry _result;
        private static System.Exception _error;

        [CommandMethod("UNCAD_LINEENTRY_PROBE")]
        public void Probe()
        {
            if (_segments == null || string.IsNullOrWhiteSpace(
                Environment.GetEnvironmentVariable("UNCAD_CAD_INTEGRATION_RESULT"))) return;
            try
            {
                var ctx = new CadContext(Application.DocumentManager.MdiActiveDocument);
                _result = QuickLineFeature.Annotate(ctx, _segments, follow: true, highlight: true, restore: true);
            }
            catch (System.Exception ex) { _error = ex; }
        }

        [CommandMethod("UNCAD_LINEENTRY_SELFTEST")]
        public void Run()
        {
            string output = Environment.GetEnvironmentVariable("UNCAD_CAD_INTEGRATION_RESULT");
            if (string.IsNullOrWhiteSpace(output)) return;
            try
            {
                _result = null;
                _error = null;
                Verify(new CadContext(Application.DocumentManager.MdiActiveDocument));
                File.WriteAllText(output, "PASS");
            }
            catch (System.Exception ex) { File.WriteAllText(output, ex.ToString()); }
            finally { _segments = null; }
        }

        private static void Verify(CadContext ctx)
        {
            var ids = new ObjectId[4];
            using (var tr = ctx.Db.TransactionManager.StartTransaction())
            {
                for (int i = 0; i < ids.Length; ++i)
                {
                    var a = new Point3d(81000000 + i * 8400, 83000000, 0);
                    ids[i] = ctx.AddToCurrentSpace(tr, new Line(a, a + new Vector3d(8400, 0, 0)));
                }
                tr.Commit();
            }
            QuickLineCadSegment[] Scan()
            {
                var scan = QuickLineCadService.Scan(ctx,
                    new QuickLineScanOptions { RootLineId = ids[0], IncludeUnlabelled = true });
                return ids.Select(id => scan.Single(s => s.LineId == id)).ToArray();
            }
            _segments = Scan();
            Require(_segments.All(s => s.LabelId.IsNull), "Fixture already labelled");
            using (var start = ctx.Ed.GetCurrentView())
            {
                ctx.Ed.Command("UNCAD_LINEENTRY_PROBE", "Z", "S", 3700d, "", "R");
                if (_error != null) throw new InvalidOperationException("U1LX input failed", _error);
                Require(_result != null && _result.Written == 3 && _result.Skipped == 1
                    && _result.LastInput == 3700, $"U1LX totals {_result?.Written} / {_result?.Skipped}");
                using (var end = ctx.Ed.GetCurrentView())
                    Require(start.CenterPoint.GetDistanceTo(end.CenterPoint) <= 1e-4
                        && Math.Abs(start.Height - end.Height) <= 1e-4, "U1LX did not restore the view");
            }
            var final = Scan();
            Require(final[0].LabelId.IsNull, "Skip created a label");
            Require(final[1].LabelMillimetres == 3700 && final[2].LabelMillimetres == 8400
                && final[3].LabelMillimetres == 3700, "U1LX repeat did not preserve last manual entry");
            Require(final.Skip(1).Select(s => s.LabelId).Distinct().Count() == 3,
                "Sequential input reused a label on another line");
            Require(final.Skip(1).All(s => s.HasCompletionMarker),
                "New U1LX values ending in 00 must not become Xauto placeholders");
        }

        private static void Require(bool value, string reason)
        {
            if (!value) throw new InvalidOperationException(reason);
        }
    }
}
