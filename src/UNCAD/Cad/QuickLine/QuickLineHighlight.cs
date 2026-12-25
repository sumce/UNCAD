using System;
using Autodesk.AutoCAD.DatabaseServices;

namespace UNCAD.Cad.QuickLine
{
    /// <summary>仅在等待用户输入时显示当前段。交互期间不持有 CAD 实体或事务。</summary>
    internal sealed class QuickLineHighlight : IDisposable
    {
        private readonly CadContext _ctx;
        private readonly ObjectId _id;
        private bool _shown;

        internal QuickLineHighlight(CadContext ctx, ObjectId lineId)
        {
            _ctx = ctx;
            _id = lineId;
            _shown = Show(true);
        }

        private bool Show(bool highlight)
        {
            try
            {
                if (_id.IsNull || !_id.IsValid || _id.IsErased) return false;
                using (var tr = _ctx.Db.TransactionManager.StartOpenCloseTransaction())
                {
                    if (!(tr.GetObject(_id, OpenMode.ForRead) is Entity entity)) return false;
                    if (highlight) entity.Highlight();
                    else entity.Unhighlight();
                    tr.Commit();
                    return true;
                }
            }
            catch (Autodesk.AutoCAD.Runtime.Exception) { return false; }
        }

        public void Dispose()
        {
            if (!_shown) return;
            _shown = false;
            Show(false);
        }
    }
}
