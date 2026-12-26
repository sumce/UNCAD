using System;
using Autodesk.AutoCAD.DatabaseServices;
using UNCAD.Infra;

namespace UNCAD.Cad
{
    /// <summary>
    /// 从第一次读图前开始监听。进度窗口会处理宿主消息，即使旧结果已经失效，
    /// 每次改图也要递增版本，避免刷新把读到一半发生的修改误清掉。
    /// </summary>
    internal sealed class DrawingChanges : IDisposable
    {
        private readonly Database _db;
        private readonly Action _notify;
        private bool _disposed;

        internal DrawingChanges(Database db, Action notify)
        {
            _db = db;
            _notify = notify;
            try
            {
                db.ObjectModified += OnChange;
                db.ObjectAppended += OnChange;
                db.ObjectUnappended += OnChange;
                db.ObjectReappended += OnChange;
                db.ObjectErased += OnErase;
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        internal long Revision { get; private set; }
        internal bool Dirty { get; private set; }

        internal void Accept(long revision)
        {
            if (_disposed || revision != Revision)
                throw new InvalidOperationException("读取期间图纸已修改，请重新选择或按 F5 刷新。");
            Dirty = false;
        }

        private void OnChange(object sender, ObjectEventArgs e) => Invalidate(e.DBObject);
        private void OnErase(object sender, ObjectErasedEventArgs e) => Invalidate(e.DBObject);

        private void Invalidate(DBObject obj)
        {
            if (_disposed || obj is Viewport or ViewTableRecord or ViewportTableRecord) return;
            if (!(obj is Entity or LayerTableRecord or BlockTableRecord or DimStyleTableRecord or TextStyleTableRecord))
                return;
            Revision++;
            if (Dirty) return;
            Dirty = true;
            _notify();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            // 文档销毁时某个原生包装器可能已释放，仍须尝试注销其余事件。
            TryRemove(() => _db.ObjectModified -= OnChange);
            TryRemove(() => _db.ObjectAppended -= OnChange);
            TryRemove(() => _db.ObjectUnappended -= OnChange);
            TryRemove(() => _db.ObjectReappended -= OnChange);
            TryRemove(() => _db.ObjectErased -= OnErase);
        }

        private static void TryRemove(Action remove)
        {
            try { remove(); }
            catch (Exception ex) { Log.Warn("解除图纸事件订阅失败 " + ex.GetType().Name); }
        }
    }
}
