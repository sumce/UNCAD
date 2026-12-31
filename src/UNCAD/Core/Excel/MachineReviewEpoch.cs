using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;

namespace UNCAD.Core.Excel
{
    /// <summary>
    /// Per-source revocation record in the private snapshot cache. A successful
    /// import acknowledges its value in SQLite. Empty imports rotate the value
    /// before trying SQLite, so a blocked UPDATE cannot revive a stale review.
    /// Never delete or reset the record on success (a concurrent rejection wins).
    /// </summary>
    internal sealed class MachineReviewEpoch
    {
        private readonly string _path;
        // Last resort only. With neither durable write available, notify the
        // operator explicitly: other processes cannot see this in-memory stop.
        private static readonly ConcurrentDictionary<string, string> LocalStops =
            new ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        internal MachineReviewEpoch(string database, string sourceKey)
        {
            _path = database + ".review-" + sourceKey;
        }

        // A fixed-size slot is provisioned on import. Revocation needs neither
        // creation of a new file nor write access to the SQLite journal.
        private void Write(FileMode mode, bool rejected, string id)
        {
            using (var file = new FileStream(_path, mode, FileAccess.Write, FileShare.Read))
            {
                var bytes = new byte[17];
                bytes[0] = rejected ? (byte)1 : (byte)0;
                Guid.ParseExact(id, "N").ToByteArray().CopyTo(bytes, 1);
                file.Write(bytes, 0, bytes.Length);
                file.SetLength(bytes.Length);
                file.Flush(true);
            }
        }

        internal void Revoke(string id) => Write(FileMode.OpenOrCreate, true, id);

        internal string Read(out bool rejected)
        {
            rejected = false;
            try
            {
                using (var file = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var reader = new BinaryReader(file))
                {
                    int kind = file.ReadByte();
                    byte[] id = reader.ReadBytes(16);
                    if ((kind != 0 && kind != 1) || id.Length != 16 || file.Length != 17)
                        throw new InvalidDataException("台账隔离记录损坏，暂停核对。");
                    rejected = kind == 1;
                    return new Guid(id).ToString("N");
                }
            }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }
        }

        internal string Prepare(string observed)
        {
            if (observed != null) return observed;
            string id = Guid.NewGuid().ToString("N");
            try { Write(FileMode.CreateNew, false, id); }
            catch (IOException)
            {
                // A concurrent initial import may already have provisioned it.
                string current = Read(out bool rejected);
                if (current == null || current == id || rejected) throw;
                return current;
            }
            return id;
        }

        internal string LocalStop => LocalStops.TryGetValue(_path, out var id) ? id : null;
        internal void Pause(string id) => LocalStops[_path] = id;
        internal void Recover(string previous)
        {
            if (previous != null)
                ((ICollection<KeyValuePair<string, string>>)LocalStops).Remove(
                    new KeyValuePair<string, string>(_path, previous));
        }

        internal void Check(MachineWorkbookSnapshotInfo info, string acknowledged)
        {
            string current = Read(out bool rejected);
            string local = LocalStop;
            // Before the migration an absent or initial record is compatible.
            // After migration even a missing record must block the old plan.
            if (local != null || (acknowledged.Length == 0 ? rejected : current != acknowledged))
            {
                info.EmptyRefreshRejected = true;
                info.ReviewId = local ?? current ?? info.ReviewId;
            }
        }
    }
}
