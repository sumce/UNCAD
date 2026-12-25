using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;
using UNCAD.Cad;
using UNCAD.Core.Contracts;
using UNCAD.Infra;

namespace UNCAD.Features.Work
{
    [Feature("xwork", "机台工作台", Commands = CommandIds.WorkFeatureCommands,
        Description = "选图框核对整机回路、补选遗漏并定位或交给更新与出图命令")]
    public sealed class XWorkFeature : CommandBase
    {
        [CommandMethod(CommandIds.Work, CommandFlags.UsePickSet)]
        public void Work() => Run();

        internal const string Prompt = "\n[XWORK] 点选一个或多个已填的图框外框，回车核对机台：";

        protected override void Execute(CadContext ctx)
        {
            ProductMetadata.EnsureCommandAllowed(CommandIds.Work);
            var selection = SelectionService.PickFirstOrPrompt(ctx, Prompt, new TypedValue(0, "INSERT"));
            if (selection == null || selection.Length == 0)
            {
                ctx.Operation?.Cancel("已取消选择图框");
                return;
            }
            XWorkSession.Open(ctx, selection);
        }
    }
}
