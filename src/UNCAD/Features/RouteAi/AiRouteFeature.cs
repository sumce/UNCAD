using System;
using System.Threading;
using System.Threading.Tasks;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Runtime;
using UNCAD.Cad;
using UNCAD.Cad.RouteAi;
using UNCAD.Core.Contracts;
using UNCAD.Core.RouteAi;
using UNCAD.Infra;
using UNCAD.Infra.RouteAi;
using UNCAD.Infra.RouteWeb;
using UNCAD.UI;

namespace UNCAD.Features.RouteAi
{
    [Feature("xai", "视觉重构", Commands = CommandIds.AiRebuildFeatureCommands,
        Description = "从单个绘图区图片或 JSON 重构电缆、桥架与线管")]
    public sealed class AiRouteFeature : CommandBase
    {
        [CommandMethod(CommandIds.AiRebuild, CommandFlags.UsePickSet)]
        public void XAi() => Run();

        protected override void Execute(CadContext ctx)
        {
            ProductMetadata.EnsureCommandAllowed(CommandIds.AiRebuild);
            var implied = ctx.Ed.SelectImplied();
            ObjectId frame;
            if (implied.Status == PromptStatus.OK && implied.Value?.Count == 1)
                frame = implied.Value.GetObjectIds()[0];
            else
            {
                var prompt = new PromptEntityOptions("\n选择一个问题图框的边线，预览左侧绘图区：");
                prompt.SetRejectMessage("\n请选择 UNCAD 图框块。");
                prompt.AddAllowedClass(typeof(BlockReference), false);
                var pick = ctx.Ed.GetEntity(prompt);
                if (pick.Status != PromptStatus.OK) { ctx.Operation?.Cancel("未选择图框。"); return; }
                frame = pick.ObjectId;
            }

            AiDrawingCapture source = AiDrawingCapture.Read(ctx.Db, frame);
            Func<CancellationToken, Task<string>> request = null;
            string destination;
            try
            {
                var settings = AiSettings.Load();
                destination = settings.Model + "   ·   " + settings.Endpoint.AbsoluteUri;
                if (settings.Configured)
                    request = cancellation => AiResponsesClient.RecognizeAsync(settings, source.Png, cancellation);
            }
            catch (FormatException ex) { destination = ex.Message; }

            string session = null;
            void ClearPreview()
            {
                if (session != null) RouteWebService.Feed.End(session);
                session = null;
            }
            string Preview(AiRoutePlan plan)
            {
                if (!RouteWebService.Running) return RouteWebService.Status;
                if (session == null)
                    session = RouteWebService.Feed.Begin(new[]
                    {
                        new RouteWebEntry("XAI", "视觉重构", "C1 起点", source.Handle, plan.Model)
                    }, 0);
                return RouteWebService.OpenBrowser();
            }

            var window = new AiRouteWindow(source.Png, source.Handle, source.Skipped, destination,
                request, Preview, ClearPreview);
            try { ModalWindowHost.Show(window); }
            finally { ClearPreview(); }
            if (window.Accepted == null)
            {
                ctx.Operation?.Cancel("已关闭视觉重构，未绘制。");
                return;
            }

            while (true)
            {
                var point = ctx.Ed.GetPoint("\n请在原图框外的空白处指定新草图的上游起点，Esc 取消：");
                if (point.Status != PromptStatus.OK) { ctx.Operation?.Cancel("未指定新草图位置。"); return; }
                using var tr = ctx.Db.TransactionManager.StartTransaction();
                try
                {
                    int count = AiSketchWriter.Insert(ctx, tr, source, window.Accepted, point.Value);
                    tr.Commit();
                    ctx.Write($"\n[XAI] 已绘制 {count} 个对象。{window.Accepted.Summary}。原图框和清单未改动。");
                    return;
                }
                catch (AiSketchOverlapException ex)
                {
                    tr.Abort();
                    ctx.Write("\n[XAI] " + ex.Message);
                }
            }
        }
    }
}
