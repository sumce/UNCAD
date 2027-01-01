using System;
using System.IO;
using System.Threading;

namespace UNCAD.Core.Excel
{
    // D-073. One source in one local cache. The file lock serializes admission
    // with publication, not the operator's review. Only a live process that
    // explicitly refreshed can claim its receipt. Never reconstruct it from disk.
    internal sealed class MachineRefreshAdmission : IDisposable
    {
        private const byte Pending = 1, Ready = 2, Claimed = 3;
        private readonly MachineWorkbookSnapshotStore _store;
        private readonly string _key;
        private FileStream _file;
        private EventWaitHandle _stop;
        private MachineWorkbookSnapshotInfo _success;

        private MachineRefreshAdmission(MachineWorkbookSnapshotStore store, string key)
        {
            _store = store;
            _key = key;
        }

        private static string PathFor(string db, string key) => db + ".delivery-" + key;

        internal static MachineRefreshAdmission Start(MachineWorkbookSnapshotStore store, string source)
        {
            string key = MachineWorkbookSnapshotStore.SourceKey(source);
            store.ForgetReceipt(key);
            var request = new MachineRefreshAdmission(store, key);
            try
            {
                // Also signal a live Windows reviewer if even the admission
                // record cannot be opened. Never use this signal to grant access.
                if (Environment.OSVersion.Platform == PlatformID.Win32NT)
                    request._stop = new EventWaitHandle(false, EventResetMode.ManualReset,
                        @"Global\UNCAD-Delivery-" + MachineWorkbookSnapshotStore.SourceKey(
                            PathFor(store.DatabasePath, key)));
                Directory.CreateDirectory(Path.GetDirectoryName(store.DatabasePath));
                request._file = Open(store, key, FileMode.OpenOrCreate);
                Write(request._file, Pending, Guid.NewGuid());
                request._stop?.Reset();
                return request;
            }
            catch (Exception ex)
            {
                try
                {
                    request._stop?.Set();
                    // A read-only intent slot can still be exclusively locked.
                    // Revoke through a legacy slot if safe. Never race a writer.
                    if (ex is UnauthorizedAccessException)
                    {
                        using (File.Open(PathFor(store.DatabasePath, key), FileMode.Open,
                            FileAccess.Read, FileShare.None))
                            new MachineReviewEpoch(store.DatabasePath, key).Revoke(Guid.NewGuid().ToString("N"));
                    }
                }
                catch (Exception stopFailure)
                {
                    throw new IOException("刷新未受理且无法传递停用信号。请停止所有进程的交付，排障后显式刷新并复核。",
                        new AggregateException(ex, stopFailure));
                }
                finally { request.Dispose(); }
                throw new IOException("刷新未受理：无法独占并持久记录刷新请求。暂停所有进程的 BOQ 交付，排障后显式刷新并重新核对。", ex);
            }
        }

        internal MachineWorkbookSourceResult Run(string source, string cacheDirectory)
        {
            if (_file == null || _success != null || MachineWorkbookSnapshotStore.SourceKey(source) != _key)
                throw new InvalidOperationException("刷新请求与来源不一致或已经结束。");
            var result = MachineWorkbookSource.Import(source, _store, cacheDirectory);
            var info = result.Snapshot;
            if (result.Updated && !result.UsedCachedFallback && info?.RowCount > 0 &&
                info.SourceKey == _key && !info.EmptyRefreshRejected && !string.IsNullOrEmpty(info.WorkbookHash))
            {
                Write(_file, Ready, Guid.ParseExact(info.ReviewId, "N"));
                _success = info;
            }
            return result;
        }

        public void Dispose()
        {
            try
            {
                if (_file != null && _success != null)
                {
                    _store.PublishReceipt(_success, _stop);
                    _stop = null;
                }
            }
            finally
            {
                _stop?.Dispose();
                _file?.Dispose();
                _file = null;
            }
        }

        private static FileStream Open(MachineWorkbookSnapshotStore store, string key, FileMode mode)
            => new FileStream(PathFor(store.DatabasePath, key), mode, FileAccess.ReadWrite, FileShare.None);

        private static void Write(FileStream file, byte phase, Guid id)
        {
            file.Position = 0;
            file.WriteByte(phase);
            file.Write(id.ToByteArray(), 0, 16);
            file.SetLength(17);
            file.Flush(true);
        }

        private static Guid Read(FileStream file, out int phase)
        {
            file.Position = 0;
            phase = file.ReadByte();
            byte[] bytes = new byte[16];
            if (file.Length != 17 || file.Read(bytes, 0, 16) != 16)
                throw new InvalidDataException("台账交付记录损坏，请重新刷新并核对。");
            return new Guid(bytes);
        }

        // Pending survives an empty import even when the two old revocation
        // slots and SQLite cannot be updated. Legacy caches remain readable.
        internal static bool Suspended(string db, string key, out string readyReview)
        {
            readyReview = null;
            try
            {
                using (var file = File.Open(PathFor(db, key), FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    Guid id = Read(file, out int state);
                    if (state == Ready) readyReview = id.ToString("N");
                    return state != Ready && state != Claimed;
                }
            }
            catch (FileNotFoundException) { return false; }
            catch (DirectoryNotFoundException) { return false; }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is InvalidDataException)
            { return true; }
        }

        internal static void Claim(MachineWorkbookSnapshotStore store, MachineWorkbookSnapshotInfo info, Guid id)
        {
            using (var file = Open(store, info.SourceKey, FileMode.Open))
            {
                if (Read(file, out int state).ToString("N") != info.ReviewId || state != Ready)
                    throw new MachineWorkbookSnapshotChangedException();
                Write(file, Claimed, id);
            }
        }

        internal static FileStream Protect(MachineWorkbookSnapshotStore store, string key, Guid id)
        {
            var file = Open(store, key, FileMode.Open);
            try
            {
                if (Read(file, out int state) != id || state != Claimed)
                    throw new MachineWorkbookSnapshotChangedException();
                // Verify actual writable storage, not just the ability to read an old marker.
                Write(file, Claimed, id);
                return file;
            }
            catch { file.Dispose(); throw; }
        }
    }

    // Scoped outside FileBatchRollback. No lock while the user reviews or
    // NPOI stages the first file. Hold both barriers through rollback as well.
    internal sealed class MachineDelivery : IDisposable
    {
        private readonly MachineWorkbookSnapshotStore _store;
        private readonly MachineWorkbookSnapshotInfo _info;
        private readonly Func<bool> _inputsCurrent;
        private readonly Guid _id = Guid.NewGuid();
        private readonly EventWaitHandle _stop;
        private FileStream _file;
        private WindowsSqliteConnection _writer;
        private int _started;
        private bool _closed;

        internal MachineDelivery(MachineWorkbookSnapshotStore store, MachineWorkbookSnapshotInfo info,
            Func<bool> inputsCurrent)
        {
            _store = store;
            _info = info;
            _inputsCurrent = inputsCurrent ?? throw new ArgumentNullException(nameof(inputsCurrent));
            _stop = store.ClaimReceipt(info);
            try
            {
                CheckInputs();
                MachineRefreshAdmission.Claim(store, info, _id);
            }
            catch { Dispose(); throw; }
        }

        private void CheckInputs(bool beforeProtection = true)
        {
            if (_closed || !_inputsCurrent() || (beforeProtection && (_stop?.WaitOne(0) ?? false)))
                throw new InvalidOperationException("已取消或交付配置、台账状态已变化。请显式刷新后重新核对。");
        }

        internal Guid BatchId => _id;
        internal string ReviewId => _info.ReviewId;
        internal string SourceKey => _info.SourceKey;
        internal string WorkbookHash => _info.WorkbookHash;

        internal void StartBatch()
        {
            if (Interlocked.Exchange(ref _started, 1) != 0)
                throw new InvalidOperationException("本次 BOQ 复核已经使用。");
            CheckInputs();
        }

        internal void BeforeReplace()
        {
            if (_started == 0 || _closed) throw new InvalidOperationException("缺少本次 BOQ 复核。");
            try
            {
                bool first = _file == null;
                if (first)
                {
                    _file = MachineRefreshAdmission.Protect(_store, _info.SourceKey, _id);
                    _writer = _store.ProtectDelivery(_info);
                }
                // Once protected, a refused concurrent request cannot
                // retroactively cancel the already exclusive publication.
                CheckInputs(first);
                _store.VerifyDelivery(_writer, _info);
            }
            catch
            {
                // Do not release either lock here. Earlier targets may need restoration.
                _closed = true;
                throw;
            }
        }

        public void Dispose()
        {
            _closed = true;
            try { _writer?.Dispose(); } // Closing rolls back the read-only reservation.
            finally { _file?.Dispose(); _stop?.Dispose(); }
        }
    }
}
