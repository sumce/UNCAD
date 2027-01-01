using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace UNCAD.Infra
{
    internal sealed partial class FileBatchRollback
    {
        // One local output root, independent of the selected ledger and drawing.
        // Presence alone blocks delivery. Never execute paths from a stale record.
        private const string Pending = ".uncad-boq.pending";
        private FileStream _journal;
        private string _pendingPath;
        private bool _registered;

        private static IOException Unfinished(string path, Exception inner = null)
            => new IOException("BOQ 批次未完成、正在写入或无法核实。请停止该目录的交付，"
                + "保留清单和备份，人工核对后再显式刷新、复核。记录：" + path, inner);

        internal static void RequireBoqClear(string root)
        {
            string path = Path.Combine(Path.GetFullPath(root), Pending);
            try { File.GetAttributes(path); }
            catch (FileNotFoundException) { return; }
            catch (DirectoryNotFoundException) { return; } // First use, before directory creation.
            catch (Exception ex) when (ex is UnauthorizedAccessException || ex is IOException)
            { throw Unfinished(path, ex); }
            throw Unfinished(path);
        }

        private static string Hex(byte[] bytes)
            => BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();

        // Called under the ledger guard AND all destination leases, after
        // staging the first file. CreateNew arbitrates concurrent publishers
        // even for different sources or disjoint sets of machines.
        internal void RegisterBoq(string root, Guid batchId, string reviewId,
            string sourceKey, string workbookHash, IReadOnlyList<string> targets)
        {
            if (_registered) return;
            if (_completed || _journal != null || _entries.Count == 0 ||
                targets.Count != _entries.Count || !new HashSet<string>(
                    _entries.Select(e => e.Target), StringComparer.Ordinal)
                    .SetEquals(targets.Select(Path.GetFullPath)))
                throw new IOException("BOQ 实际目标与复核批次不一致，请重新刷新、核对。");

            var intent = new StringBuilder("UNCAD-BOQ-v1\t")
                .Append(batchId.ToString("N")).Append('\t').Append(reviewId).Append('\t')
                .Append(sourceKey).Append('\t').Append(workbookHash).Append('\t')
                .Append(_entries.Count).AppendLine();
            foreach (Entry entry in _entries)
            {
                ValidateInitialSnapshot(entry);
                if (entry.Target.IndexOfAny(new[] { '\t', '\r', '\n' }) >= 0)
                    throw new IOException("BOQ 路径包含无法记录的控制字符。");
                if (entry.Existed)
                {
                    using (var file = new FileStream(entry.Backup, FileMode.Open,
                        FileAccess.ReadWrite, FileShare.Read))
                    using (var sha = SHA256.Create())
                    {
                        file.Flush(true);
                        if (!SameFingerprint(sha.ComputeHash(file), entry.InitialFingerprint))
                            throw new IOException("BOQ 原件备份校验失败：" + entry.Backup);
                    }
                }
                intent.Append("original\t").Append(entry.Target).Append('\t')
                    .Append(entry.Existed ? Hex(entry.InitialFingerprint) : "ABSENT")
                    .Append('\t').AppendLine(entry.Backup ?? "-");
            }

            string path = Path.Combine(Path.GetFullPath(root), Pending);
            try
            {
                _journal = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read);
                _pendingPath = path;
                AppendRecord(intent.ToString());
                _registered = true;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            { throw Unfinished(path, ex); }
        }

        private void AppendRecord(string text)
        {
            byte[] bytes = new UTF8Encoding(false, true).GetBytes(text);
            _journal.Write(bytes, 0, bytes.Length);
            _journal.Flush(true);
        }

        // The hash is of the actual staged bytes, before the atomic replace.
        // A staged row alone never proves that a target has been replaced.
        internal void RecordBoqStage(string target, byte[] fingerprint)
        {
            if (!_registered) throw new IOException("尚未登记 BOQ 批次，禁止替换。");
            Entry entry = Find(target);
            ValidateInitialSnapshot(entry);
            if (entry.Existed && !SameFingerprint(entry.InitialFingerprint, ComputeFingerprint(entry.Backup)))
                throw new IOException("BOQ 替换前备份已变化，禁止写入：" + entry.Backup);
            AppendRecord("staged\t" + entry.Target + "\t" + Hex(fingerprint) + Environment.NewLine);
            if (new FileInfo(_pendingPath).Length != _journal.Position)
                throw Unfinished(_pendingPath);
        }

        private void FinishBoq(bool restored)
        {
            if (_pendingPath == null) return;
            if (!_registered || _journal == null) throw Unfinished(_pendingPath);
            foreach (Entry entry in _entries)
            {
                if (restored || !entry.WriteStarted) ValidateInitialSnapshot(entry);
                else if (!entry.WriteCompleted || !StillMatchesWrittenFile(entry))
                    throw new IOException("BOQ 完成前目标不再匹配，停止交付：" + entry.Target);
            }

            // Only the creating batch can retire this record, after every
            // readback or byte-verified rollback. A crash earlier leaves it.
            _journal.Position = 0;
            using (var sha = SHA256.Create())
                if (!SameFingerprint(sha.ComputeHash(_journal), ComputeFingerprint(_pendingPath)))
                    throw Unfinished(_pendingPath);
            _journal.Dispose();
            _journal = null;
            File.Delete(_pendingPath);
            _pendingPath = null;
        }
    }
}
