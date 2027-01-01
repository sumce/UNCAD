using System;
using System.IO;
using System.Security.Cryptography;
using UNCAD.Infra;
using Xunit;

namespace UNCAD.Tests
{
    public sealed class BoqRecoveryTests : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "boq-" + Guid.NewGuid().ToString("N"));
        private string Target => Path.Combine(_root, "first.xlsx");
        private string NewTarget => Path.Combine(_root, "second.xlsx");
        private string Pending => Path.Combine(_root, ".uncad-boq.pending");
        private string Backup => Assert.Single(Directory.GetFiles(_root, "*.bak"));
        private string[] Targets => new[] { Target, NewTarget };

        public BoqRecoveryTests()
        {
            Directory.CreateDirectory(_root);
            File.WriteAllText(Target, "original");
        }

        public void Dispose() => Directory.Delete(_root, true);

        private void Register(FileBatchRollback batch)
        {
            batch.RegisterBoq(_root, Guid.NewGuid(), "review", "source", "hash", Targets);
        }

        private static byte[] Hash(string value)
        {
            using (var sha = SHA256.Create())
                return sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(value));
        }

        private static void Replace(FileBatchRollback batch, string path)
        {
            batch.BeginPlannedWrite(path);
            byte[] bytes = Hash("published");
            batch.RecordBoqStage(path, bytes);
            File.WriteAllText(path, "published");
            batch.MarkWritten(path, bytes);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void AllTargetsHeldUntilCheckedCompletionOrRestoration(bool commit)
        {
            using (var batch = new FileBatchRollback(Targets))
            {
                Register(batch);
                string record = File.ReadAllText(Pending);
                Assert.Contains(Backup, record);
                Assert.Contains("ABSENT", record);
                Assert.Contains(NewTarget, record);
                Assert.Contains("review", record);
                Assert.Contains(BitConverter.ToString(Hash("original")).Replace("-", "").ToLowerInvariant(), record);
                Replace(batch, Target);
                Assert.Throws<IOException>(() => FileBatchRollback.RequireBoqClear(_root));
                Replace(batch, NewTarget);
                Assert.Contains("staged", File.ReadAllText(Pending));
                if (commit) batch.Complete();
                else batch.Rollback();
                batch.Rollback();
            }
            FileBatchRollback.RequireBoqClear(_root);
            Assert.Empty(Directory.GetFiles(_root, "*.bak"));
            Assert.Equal(commit ? "published" : "original", File.ReadAllText(Target));
            Assert.Equal(commit, File.Exists(NewTarget));
        }

        [Fact]
        public void PriorUnknownTransactionIsNeverReplacedOrParsed()
        {
            using (var batch = new FileBatchRollback(Targets))
            {
                File.WriteAllText(Pending, "other");
                Assert.Throws<IOException>(() => Register(batch));
            }
            Assert.Equal("other", File.ReadAllText(Pending));
            Assert.Equal("original", File.ReadAllText(Target));
            Assert.Throws<IOException>(() => FileBatchRollback.RequireBoqClear(_root));
        }

        [Fact]
        public void DisagreementOrDamagedBackupPreventsFirstReplace()
        {
            using (var batch = new FileBatchRollback(Targets))
            {
                Assert.Throws<IOException>(() => batch.RegisterBoq(_root, Guid.NewGuid(),
                    "review", "source", "hash", new[] { Target }));
                File.WriteAllText(Backup, "wrong");
                Assert.Throws<IOException>(() => Register(batch));
                Assert.False(File.Exists(Pending));
            }
            Assert.Equal("original", File.ReadAllText(Target));
        }

        [Fact]
        public void BackupChangedAfterRegistrationStopsPublication()
        {
            using (var batch = new FileBatchRollback(Targets))
            {
                Register(batch);
                File.WriteAllText(Backup, "damaged");
                Assert.Throws<IOException>(() => batch.RecordBoqStage(Target, Hash("published")));
                Assert.Equal("original", File.ReadAllText(Target));
                batch.Rollback();
            }
            FileBatchRollback.RequireBoqClear(_root);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void UnverifiableRollbackKeepsJournalAndNeverOverwritesEdits(bool manual)
        {
            using (var batch = new FileBatchRollback(Targets))
            {
                Register(batch);
                Replace(batch, Target);
                if (manual) File.WriteAllText(Target, "manual");
                else File.WriteAllText(Backup, "damaged");
                Assert.Throws<AggregateException>(() => batch.Rollback());
                batch.Rollback();
            }
            Assert.Equal(manual ? "manual" : "published", File.ReadAllText(Target));
            Assert.Equal(manual ? "original" : "damaged", File.ReadAllText(Backup));
            Assert.Throws<IOException>(() => FileBatchRollback.RequireBoqClear(_root));
        }
    }
}
