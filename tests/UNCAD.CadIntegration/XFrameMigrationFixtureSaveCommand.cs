using System;
using System.IO;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using UNCAD.Cad;
using UNCAD.Cad.Frame;
using UNCAD.Core.Fill;

namespace UNCAD.CadIntegration
{
    /// <summary>
    /// UNCAD_XFRAME_FIXTURE_SAVE —— 把"旧图框 + 既有用户 BOQ 表"的合成夹具另存为 DWG，
    /// 用于复现旧版 UNCAD_XFRAME_SELFTEST 的过时断言（Issue #38）或后续回归。
    /// 输出路径来自 %UNCAD_XFRAME_FIXTURE_OUT%；只用于测试工具链，不是生产命令。
    /// </summary>
    public sealed class XFrameMigrationFixtureSaveCommand
    {
        private const string CommandName = "UNCAD_XFRAME_FIXTURE_SAVE";
        private const string OutputVariable = "UNCAD_XFRAME_FIXTURE_OUT";
        private const string ResultVariable = "UNCAD_CAD_INTEGRATION_RESULT";

        [CommandMethod(CommandName)]
        public void Run()
        {
            string outcome;
            try
            {
                outcome = RunCore();
            }
            catch (System.Exception ex)
            {
                outcome = "FAIL\r\n" + CommandName + " " + ex;
                WriteConsole(outcome);
            }
            WriteResult(outcome);
        }

        private static string RunCore()
        {
            Document document = Application.DocumentManager.MdiActiveDocument;
            var ctx = new CadContext(document);
            string output = (Environment.GetEnvironmentVariable(OutputVariable) ?? "").Trim();
            if (output.Length == 0)
                throw new InvalidOperationException("未设置 " + OutputVariable);
            if (File.Exists(output)) File.Delete(output);

            using (Transaction transaction = ctx.Db.TransactionManager.StartTransaction())
            {
                // 清空模板自带内容，夹具图纸只保留确定性构造的旧图框与既有用户表。
                XFrameMigrationFixture.EraseCurrentSpace(ctx, transaction);
                Point3d position = new Point3d(XFrameMigrationFixture.BaseX,
                    XFrameMigrationFixture.BaseY, 0);
                ObjectId frame = XFrameMigrationFixture.InsertLegacyFrame(ctx, transaction,
                    FrameRegionCollector.SupportedFrameName, position, new[]
                    {
                        new System.Collections.Generic.KeyValuePair<string, string>(
                            FrameBlockFiller.TagDevice, "OLD-FIXTURE-DEVICE"),
                        new System.Collections.Generic.KeyValuePair<string, string>(
                            FrameBlockFiller.TagPower, "OLD-FIXTURE-POWER"),
                        new System.Collections.Generic.KeyValuePair<string, string>(
                            FrameBlockFiller.TagCable, "电缆ZB-YJV-4*2.5mm²: 1234mm"),
                        new System.Collections.Generic.KeyValuePair<string, string>(
                            "BRIDGE_FRAME_INFO", "桥架200Wx100H 4.2M"),
                        new System.Collections.Generic.KeyValuePair<string, string>(
                            "PROJECT_NAME", "CUSTOM PROJECT")
                    });
                XFrameMigrationFixture.InsertBoqTable(ctx, transaction,
                    new Point3d(position.X + 12000, position.Y + 8000, 0));
                transaction.Commit();
                WriteConsole("夹具: 旧图框 " + frame.Handle + " + 既有 13×6 BOQ 表；输出 " + output);
            }

            ctx.Db.SaveAs(output, DwgVersion.Current);
            if (!File.Exists(output))
                throw new InvalidOperationException("夹具 DWG 未写出: " + output);
            WriteConsole(CommandName + ":PASS");
            return "PASS";
        }

        private static void WriteConsole(string message)
        {
            try
            {
                Application.DocumentManager.MdiActiveDocument?.Editor
                    .WriteMessage("\n" + message);
            }
            catch
            {
            }
        }

        private static void WriteResult(string outcome)
        {
            string path = Environment.GetEnvironmentVariable(ResultVariable);
            try
            {
                if (!string.IsNullOrWhiteSpace(path)) File.WriteAllText(path, outcome);
            }
            catch
            {
            }
        }
    }
}
