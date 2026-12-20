using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Runtime;
using UNCAD.Cad;
using UNCAD.Core.Contracts;
using UNCAD.Infra;

namespace UNCAD.Features.Search
{
    /// <summary>在 CAD 命令线程读取预选并启动图内搜索。无预选时使用当前空间，失败由 CommandBase 报告。</summary>
    [Feature("xsearch", "图内搜索", Commands = CommandIds.SearchFeatureCommands,
        Description = "在当前空间或选区搜索图面内容并连续定位")]
    public sealed class XSearchFeature : CommandBase
    {
        [CommandMethod(CommandIds.Search, CommandFlags.UsePickSet)]
        public void Search() => Run();

        protected override void Execute(CadContext ctx)
        {
            ProductMetadata.EnsureCommandAllowed(CommandIds.Search);
            XSearchSession.Open(ctx, Preselection(ctx));
        }

        internal static ObjectId[] Preselection(CadContext ctx)
        {
            var result = ctx.Ed.SelectImplied();
            return result.Status == PromptStatus.OK && result.Value?.Count > 0
                ? result.Value.GetObjectIds() : null;
        }
    }
}
