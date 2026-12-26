using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using UNCAD.Core.IO;

namespace UNCAD.Infra
{
    /// <summary>Snapshots output files so a multi-file operation can restore its prior state.</summary>
    internal sealed class FileBatchRollback : IDisposable
    {
        private sealed class Entry
        {
            public string Target { get; set; }
            public string Backup { get; set; }
            public bool Existed { get; set; }
            public IDisposable UpdateLock { get; set; }
            public byte[] InitialFingerprint { get; set; }
            public bool WriteStarted { get; set; }
            public bool WriteCompleted { get; set; }
            public bool WrittenFileExists { get; set; }
            public byte[] WrittenFingerprint { get; set; }
        }

        private readonly List<Entry> _entries = new List<Entry>();
        private bool _completed;

        public FileBatchRollback(IEnumerable<string> paths)
        {
            string[] targets = (paths ?? Enumerable.Empty<string>())
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Select(value => Path.GetFullPath(value))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(value => value, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            try
            {
                foreach (string path in targets) _entries.Add(CreateEntry(path));
            }
            catch
            {
                DeleteBackups();
                ReleaseLocks();
                throw;
            }
        }

        public void Complete()
        {
            _completed = true;
            try { DeleteBackups(); }
            finally { ReleaseLocks(); }
        }

        /// <summary>
        /// 生成同目录临时文件并发布。临时文件创建或发布失败时，目标不属于本次写入，
        /// 回滚不得触碰它。发布成功后以临时文件指纹登记，避免认领别人后写的版本。
        /// </summary>
        internal void WriteStaged(string path, Action<string> saveTemporary)
            => TryWriteStaged(path, temporary =>
            {
                saveTemporary(temporary);
                return true;
            });

        /// <summary>生成器报告未完成时清理临时文件，不发布，也不在回滚时认领目标。</summary>
        internal bool TryWriteStaged(string path, Func<string, bool> saveTemporary)
        {
            Entry entry = Find(path);
            string temporary = AtomicFileWriter.TemporarySibling(entry.Target + "." + Guid.NewGuid().ToString("N")
                + Path.GetExtension(entry.Target));
            try
            {
                if (!saveTemporary(temporary)) return false;
                byte[] written = ComputeFingerprint(temporary);
                if (!entry.Existed)
                {
                    // 批次准备后由外部创建的目标必须保留。PublishNew 不允许覆盖。
                    AtomicFileWriter.PublishNew(entry.Target, temporary);
                    MarkWritten(path, written);
                    return true;
                }

                // 原文件的最终指纹校验与替换期间拒绝原地写入。允许删除共享才能做
                // 原子替换，因此还须核实真正被换出的版本，保留并发改名产生的备份。
                string displaced = temporary + ".bak";
                try
                {
                    using (var guard = new FileStream(entry.Target, FileMode.Open,
                        FileAccess.Read, FileShare.Read | FileShare.Delete))
                    using (SHA256 sha = SHA256.Create())
                    {
                        if (!SameFingerprint(entry.InitialFingerprint, sha.ComputeHash(guard)))
                            throw new IOException("输出文件已被外部修改，未覆盖：" + entry.Target);
                        AtomicFileWriter.ReplaceExisting(entry.Target, temporary, displaced);
                        MarkWritten(path, written);
                    }
                    if (!SameFingerprint(entry.InitialFingerprint, ComputeFingerprint(displaced)))
                        throw new IOException("替换期间输出文件被外部修改：" + entry.Target);
                }
                catch (Exception ex) when (File.Exists(displaced))
                {
                    throw new IOException("发布未正常完成，请核对实际被替换的备份：" + displaced, ex);
                }
                FileCleanup.TryDelete(displaced);
                return true;
            }
            finally { FileCleanup.TryDelete(temporary); }
        }

        public void BeginWrite(string path)
        {
            // 待写路径可能来自与建批次时不同的来源：U1U 批量用计划侧机台号建集合，
            // 实际写盘路径却来自 CAD 读出的机台号（D-021 允许两者只差内部空白）。
            // 这种文件必须按需纳入批次——否则它既没有备份也没有锁，回滚保护会漏掉它，
            // 用户还会先看到一句没法照着做的"文件不属于当前回滚批次"。
            Entry entry = FindOrAdd(path);
            ValidateInitialSnapshot(entry);
            entry.WriteStarted = true;
            entry.WriteCompleted = false;
            entry.WrittenFileExists = false;
            entry.WrittenFingerprint = null;
        }

        public void MarkWritten(string path)
        {
            Entry entry = Find(path);
            entry.WriteStarted = true;
            entry.WriteCompleted = true;
            entry.WrittenFileExists = File.Exists(entry.Target);
            entry.WrittenFingerprint = entry.WrittenFileExists
                ? ComputeFingerprint(entry.Target) : null;
        }

        public void MarkWritten(string path, byte[] writtenFingerprint)
        {
            if (writtenFingerprint == null || writtenFingerprint.Length == 0)
                throw new ArgumentException("写入文件指纹为空。", nameof(writtenFingerprint));
            Entry entry = Find(path);
            entry.WriteStarted = true;
            entry.WriteCompleted = true;
            entry.WrittenFileExists = true;
            entry.WrittenFingerprint = (byte[])writtenFingerprint.Clone();
        }

        public void CancelWrite(string path)
        {
            Entry entry = Find(path);
            entry.WriteStarted = false;
            entry.WriteCompleted = false;
            entry.WrittenFileExists = false;
            entry.WrittenFingerprint = null;
        }

        public void Rollback() => Rollback(null);

        // 文件级故障注入：在初次核对后模拟另一程序另存替换，无需依赖线程时序。
        internal void Rollback(Action<string> beforeRestore)
        {
            // Complete() 已经删除了备份并释放了锁；此时再回滚只会拿已删除的备份
            // 去覆盖输出文件，产生一条假的"无法完整恢复"失败，把完好的现场报成
            // 损坏。Rollback 因此必须是幂等的：批次一旦收尾就什么都不做。
            if (_completed) return;
            var failures = new List<Exception>();
            var failedTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int index = _entries.Count - 1; index >= 0; index--)
            {
                Entry entry = _entries[index];
                if (!entry.WriteStarted) continue;
                try
                {
                    // BeginWrite 并不证明目标来自本批。没有发布指纹时只能核对原状，
                    // 若有变化则保留现场及原始快照，不能直接删除或用备份覆盖。
                    if (!entry.WriteCompleted)
                    {
                        ValidateInitialSnapshot(entry);
                        continue;
                    }
                    if (!StillMatchesWrittenFile(entry))
                        throw new IOException("输出文件在 UNCAD 写入后又被外部修改，"
                            + "未使用旧备份覆盖最新版：" + entry.Target);
                    beforeRestore?.Invoke(entry.Target);
                    if (entry.Existed)
                    {
                        RestoreExisting(entry);
                    }
                    else if (entry.WrittenFileExists)
                    {
                        AtomicFileWriter.UndoPublishNew(entry.Target, stream =>
                        {
                            using (SHA256 sha = SHA256.Create())
                                if (!SameFingerprint(entry.WrittenFingerprint, sha.ComputeHash(stream)))
                                    throw new IOException("回滚期间输出文件被外部修改，已保留最新版：" + entry.Target);
                        });
                    }
                }
                catch (Exception ex)
                {
                    failures.Add(new IOException("无法恢复输出文件：" + entry.Target + "。" + ex.Message, ex));
                    failedTargets.Add(entry.Target);
                }
            }
            // 3.2.0.6（审计修复）：恢复失败的条目保留备份——备份的全部意义就是
            // 恢复失败时的最后防线；此前无论恢复成败一律删除备份，恰在"无法
            // 完整恢复"这一刻把旧版唯一副本销毁（写入后被外部短暂锁定的窄窗口
            // 下，用户手里只剩已写入新内容的输出文件，旧数据不可找回）。
            try { DeleteBackups(failedTargets); }
            finally
            {
                _completed = true;
                ReleaseLocks();
            }
            if (failures.Count > 0)
            {
                var retained = new List<string>();
                foreach (Entry entry in _entries)
                    if (failedTargets.Contains(entry.Target)
                        && !string.IsNullOrEmpty(entry.Backup))
                        retained.Add(entry.Backup);
                // .NET Framework 的 AggregateException.Message 不展开内部异常。
                // 命令窗口只取 Message，也必须让操作者找到冲突时另存的实际版本。
                throw new AggregateException(
                    "批次输出失败后无法完整恢复原文件。"
                    + string.Join("；", failures.Select(failure => failure.Message))
                    + (retained.Count > 0
                        ? "。以下旧版备份已保留，可用其手工恢复："
                        + string.Join("；", retained)
                        : ""), failures);
            }
        }

        private static void RestoreExisting(Entry entry)
        {
            // Never truncate the current output in place. Keep the original snapshot
            // until the staged restore has succeeded; keep the actually displaced
            // file as well if an external rename raced the restoration.
            string temporary = AtomicFileWriter.TemporarySibling(entry.Target + ".uncad-batch-restore-"
                + Guid.NewGuid().ToString("N") + ".tmp");
            string displaced = temporary + ".bak";
            try
            {
                File.Copy(entry.Backup, temporary, false);
                if (!File.Exists(entry.Target))
                {
                    if (entry.WrittenFileExists)
                        throw new IOException("回滚前输出文件被外部删除：" + entry.Target);
                    AtomicFileWriter.PublishNew(entry.Target, temporary);
                    return;
                }

                using (var guard = new FileStream(entry.Target, FileMode.Open, FileAccess.Read,
                    FileShare.Read | FileShare.Delete))
                using (SHA256 sha = SHA256.Create())
                {
                    if (!entry.WrittenFileExists
                        || !SameFingerprint(entry.WrittenFingerprint, sha.ComputeHash(guard)))
                        throw new IOException("回滚前输出文件被外部修改：" + entry.Target);
                    AtomicFileWriter.ReplaceExisting(entry.Target, temporary, displaced);
                }
                if (!SameFingerprint(entry.WrittenFingerprint,
                    ComputeFingerprint(displaced)))
                    throw new IOException("回滚替换期间发生外部修改，已保留实际被替换版本：" + displaced);
                FileCleanup.TryDelete(displaced);
            }
            catch (Exception ex) when (File.Exists(displaced))
            {
                throw new IOException("回滚未正常完成，已保留被替换文件：" + displaced, ex);
            }
            finally { FileCleanup.TryDelete(temporary); }
        }

        public void Dispose()
        {
            if (_completed) return;
            try
            {
                Rollback();
            }
            catch (Exception ex)
            {
                Log.Error("批次失败后自动恢复输出文件失败", ex);
            }
        }

        private void DeleteBackups(HashSet<string> keepTargets = null)
        {
            foreach (Entry entry in _entries)
            {
                // keepTargets（3.2.0.6）：恢复失败的条目不删备份——它是旧版的
                // 最后一份副本，留给用户手工恢复（见 Rollback）。
                if (keepTargets != null && keepTargets.Contains(entry.Target)) continue;
                try
                {
                    if (!string.IsNullOrEmpty(entry.Backup) && File.Exists(entry.Backup))
                        File.Delete(entry.Backup);
                }
                catch
                {
                    Log.Warn("无法删除批次备份文件：" + entry.Backup);
                }
            }
        }

        private void ReleaseLocks()
        {
            for (int index = _entries.Count - 1; index >= 0; index--)
            {
                try { _entries[index].UpdateLock?.Dispose(); }
                catch (Exception ex) { Log.Warn("无法释放输出文件锁：" + ex.Message); }
                _entries[index].UpdateLock = null;
            }
        }

        /// <summary>把批次之外的输出路径按需纳入保护（备份 + 锁），返回批次内条目。</summary>
        private Entry FindOrAdd(string path)
        {
            Entry entry = TryFind(path);
            if (entry != null) return entry;
            entry = CreateEntry(path);
            _entries.Add(entry);
            return entry;
        }

        private static Entry CreateEntry(string path)
        {
            string fullPath = Path.GetFullPath(path);
            string folder = Path.GetDirectoryName(fullPath);
            // 批次负责为条目建目录：调用方不必先建，按需纳入的路径也不会因为目录
            // 不存在而拿不到锁侧车文件。
            if (!string.IsNullOrWhiteSpace(folder)) Directory.CreateDirectory(folder);
            var entry = new Entry
            {
                Target = fullPath,
                UpdateLock = FileUpdateLock.Acquire(fullPath),
                Existed = File.Exists(fullPath)
            };
            try
            {
                if (entry.Existed)
                {
                    entry.Backup = AtomicFileWriter.TemporarySibling(fullPath + ".uncad-batch-"
                        + Guid.NewGuid().ToString("N") + ".bak");
                    File.Copy(fullPath, entry.Backup, false);
                    entry.InitialFingerprint = ComputeFingerprint(entry.Backup);
                }
                return entry;
            }
            catch
            {
                // The caller has not added this entry yet; its outer cleanup cannot
                // release this lease or remove a partially copied snapshot.
                try { FileCleanup.TryDelete(entry.Backup); }
                finally { entry.UpdateLock.Dispose(); }
                throw;
            }
        }

        private Entry TryFind(string path)
        {
            string fullPath = Path.GetFullPath(path);
            return _entries.FirstOrDefault(item => string.Equals(item.Target,
                fullPath, StringComparison.OrdinalIgnoreCase));
        }

        private Entry Find(string path)
        {
            Entry entry = TryFind(path);
            if (entry == null)
                throw new InvalidOperationException("文件不属于当前回滚批次："
                    + Path.GetFullPath(path) + "。批次内已知文件："
                    + string.Join("、", _entries.Select(item => item.Target)));
            return entry;
        }

        private static bool StillMatchesWrittenFile(Entry entry)
        {
            bool exists = File.Exists(entry.Target);
            if (exists != entry.WrittenFileExists) return false;
            return !exists || SameFingerprint(entry.WrittenFingerprint,
                ComputeFingerprint(entry.Target));
        }

        private static void ValidateInitialSnapshot(Entry entry)
        {
            bool exists = File.Exists(entry.Target);
            if (exists != entry.Existed)
                throw new IOException("输出文件在批次准备后被外部创建或删除，未开始写入："
                    + entry.Target);
            if (exists && !SameFingerprint(entry.InitialFingerprint,
                ComputeFingerprint(entry.Target)))
                throw new IOException("输出文件在批次准备后被外部修改，未开始写入："
                    + entry.Target);
        }

        private static byte[] ComputeFingerprint(string path)
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete))
            using (SHA256 sha256 = SHA256.Create())
                return sha256.ComputeHash(stream);
        }

        private static bool SameFingerprint(byte[] left, byte[] right)
        {
            if (left == null || right == null || left.Length != right.Length) return false;
            for (int index = 0; index < left.Length; index++)
                if (left[index] != right[index]) return false;
            return true;
        }
    }
}
