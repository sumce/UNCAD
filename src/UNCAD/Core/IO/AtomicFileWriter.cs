using System;
using System.IO;

namespace UNCAD.Core.IO
{
    /// <summary>
    /// Shared atomic replacement for a file that has already been written to a
    /// temporary path.  The helper owns only the mechanical part: unique backup,
    /// File.Replace, move fallback, restore on failure.  Callers keep their own
    /// fingerprint checks and exception types.
    /// </summary>
    public static class AtomicFileWriter
    {
        /// <summary>
        /// AutoCAD 2022 和 .NET Framework 的部分文件 API 仍受 MAX_PATH 限制。
        /// 通常保留可诊断的原名，长路径则使用同目录短名，给后续 .bak 再留四个字符。
        /// </summary>
        internal static string TemporarySibling(string preferred)
        {
            if (preferred.Length < 256) return preferred;
            return Path.Combine(Path.GetDirectoryName(preferred),
                Path.GetRandomFileName() + Path.GetExtension(preferred));
        }

        /// <summary>Publish a first-time output without ever replacing an existing destination.</summary>
        internal static void PublishNew(string target, string temporary)
            => File.Move(temporary, target);

        /// <summary>
        /// 撤销首次发布。预检之后目标仍可能被另存替换，先将实际版本移到同目录，
        /// 只删除经调用方复核确属本次发布的文件。校验失败时原位恢复，绝不覆盖新来件。
        /// </summary>
        internal static void UndoPublishNew(string target, Action<Stream> verifyPublished)
        {
            if (verifyPublished == null) throw new ArgumentNullException(nameof(verifyPublished));
            string detached = TemporarySibling(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(target)),
                ".uncad-undo-" + Guid.NewGuid().ToString("N") + ".bak"));
            File.Move(target, detached);
            try
            {
                // 复核到删除之间拒绝原地写入。此时目标路径已释放，后续保存不会被删除。
                using (var guard = new FileStream(detached, FileMode.Open, FileAccess.Read,
                    FileShare.Read | FileShare.Delete))
                {
                    verifyPublished(guard);
                    File.Delete(detached);
                }
            }
            catch (Exception failure)
            {
                try { PublishNew(target, detached); }
                catch (Exception restore)
                {
                    throw new IOException("撤销输出时无法安全还原，已保留待核对文件：" + detached,
                        new AggregateException(failure, restore));
                }
                throw;
            }
        }

        /// <summary>
        /// Replace an existing output only. The caller owns the displaced-file backup and
        /// must retain it on conflict or failed recovery. No non-atomic fallback.
        /// </summary>
        internal static void ReplaceExisting(string target, string temporary, string backup)
            => File.Replace(temporary, target, backup, true);

        /// <summary>
        /// Replaces <paramref name="target"/> with <paramref name="temporary"/>.
        /// If the target disappeared, <paramref name="onTargetMissing"/> may throw
        /// the caller's conflict exception; otherwise the temporary is moved into
        /// place.  <paramref name="verifyBeforeFallback"/> runs only after
        /// File.Replace reports an unsupported/locked filesystem, immediately
        /// before the non-atomic move fallback. Set <paramref name="allowMoveFallback"/>
        /// to false to fail rather than move the original out of place.
        /// </summary>
        public static void Replace(string target, string temporary,
            Action onTargetMissing = null, Action verifyBeforeFallback = null,
            bool allowMoveFallback = true)
        {
            if (string.IsNullOrWhiteSpace(target))
                throw new ArgumentException("目标文件路径为空。", nameof(target));
            if (string.IsNullOrWhiteSpace(temporary))
                throw new ArgumentException("临时文件路径为空。", nameof(temporary));

            if (!File.Exists(target))
            {
                onTargetMissing?.Invoke();
                File.Move(temporary, target);
                return;
            }

            // Unique backup: never overwrite a user's own .bak, and never make the
            // move fallback fail just because a fixed backup name already exists.
            string backup = target + ".uncad-replace-"
                + Guid.NewGuid().ToString("N") + ".bak";
            try
            {
                File.Replace(temporary, target, backup, true);
                // Best-effort cleanup: antivirus/indexers may briefly hold the
                // backup.  A successful replace must not be turned into a batch
                // rollback just because the backup could not be deleted.
                FileCleanup.TryDelete(backup);
                return;
            }
            catch (PlatformNotSupportedException) when (allowMoveFallback) { }
            catch (NotSupportedException) when (allowMoveFallback) { }
            catch (IOException) when (allowMoveFallback) { }

            verifyBeforeFallback?.Invoke();

            bool movedOriginal = false;
            try
            {
                File.Move(target, backup);
                movedOriginal = true;
                File.Move(temporary, target);
                FileCleanup.TryDelete(backup);
            }
            catch
            {
                if (movedOriginal && !File.Exists(target) && File.Exists(backup))
                    File.Move(backup, target);
                throw;
            }
        }
    }
}
