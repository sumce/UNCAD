using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;
using UNCAD.Cad;
using UNCAD.Core.Contracts;
using UNCAD.Core.Trace;
using UNCAD.Infra;

namespace UNCAD.Features.Fill
{
    /// <summary>三个只读入口共享一次核对流程，仅初始筛选不同。授权与日志按调用命令执行。</summary>
    [Feature("trace", "工程量核对", Commands = CommandIds.TraceFeatureCommands,
        Description = "溯源图面工程量、对比电缆记录、核对所选图框")]
    public sealed class XTraceFeature : CommandBase
    {
        [CommandMethod(CommandIds.Trace, CommandFlags.UsePickSet)]
        public void Trace() => Run(CommandIds.Trace);

        [CommandMethod(CommandIds.Diff, CommandFlags.UsePickSet)]
        public void Diff() => Run(CommandIds.Diff);

        [CommandMethod(CommandIds.Check, CommandFlags.UsePickSet)]
        public void Check() => Run(CommandIds.Check);

        internal const string Prompt = "\n选择已填图框，可多选。也可点选一条线或标注反查所在图框，回车核对：";
        internal static TypedValue Filter => new TypedValue(0,
            "INSERT,TEXT,MTEXT,DIMENSION,LINE,LWPOLYLINE,POLYLINE,SPLINE");

        protected override void Execute(CadContext ctx) => Execute(ctx, CommandIds.Trace);

        protected override void Execute(CadContext ctx, object state)
        {
            string command = (string)state;
            ProductMetadata.EnsureCommandAllowed(command);
            var ids = SelectionService.PickFirstOrPrompt(ctx, Prompt, Filter);
            if (ids == null || ids.Length == 0)
            {
                ctx.Operation?.Cancel("已取消核对。");
                return;
            }
            var mode = command == CommandIds.Diff ? TraceMode.Changes :
                command == CommandIds.Check ? TraceMode.Issues : TraceMode.All;
            try { XTraceSession.Open(ctx, ids, command, mode); }
            catch (System.Exception ex) when (TraceRead.Cancelled(ex))
            {
                ctx.Write("\n已取消核对，图纸未修改。");
                ctx.Operation?.Cancel("已取消核对。");
            }
        }
    }
}
