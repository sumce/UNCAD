using System;
using System.IO;
using System.Threading.Tasks;
using UNCAD.Core.Excel;
using UNCAD.Infra;
using Xunit;

namespace UNCAD.Tests
{
    // D-073. Real SQLite and synthetic XLSX only, no AutoCAD or profile settings.
    public sealed class MachineDeliveryTests : IDisposable
    {
        private readonly string _root;
        private readonly string _source;
        private readonly MachineWorkbookSnapshotStore _store;
        private string Intent => _store.DatabasePath + ".delivery-" +
            MachineWorkbookSnapshotStore.SourceKey(_source);

        public MachineDeliveryTests()
        {
            _root = Path.Combine(Path.GetTempPath(), "delivery_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
            _source = Path.Combine(_root, "data.xlsx");
            File.WriteAllBytes(_source, MachineWorkbookSourceTests.WorkbookBytes());
            _store = new MachineWorkbookSnapshotStore(Path.Combine(_root, "snapshot.db"));
        }

        public void Dispose() => Directory.Delete(_root, true);

        private FillWorkbookSnapshot Refresh()
        {
            Assert.True(MachineWorkbookSource.Refresh(_source, _store).Updated);
            return FillWorkbookSnapshot.Load(_source, _store);
        }

        private MachineDataRefreshCoordinator Coordinator(Action<Action> queue)
            => new MachineDataRefreshCoordinator(_ => throw new Exception("Unexpected fallback"),
                queue, name => _store.TryGetSnapshot(name, out var info) ? info : null,
                name => MachineRefreshAdmission.Start(_store, name));

        [Fact]
        public void ReadOnlyCacheAndLowLevelImportCannotAuthorizeDelivery()
        {
            _store.RefreshFromFile(_source, _source);
            var imported = FillWorkbookSnapshot.Load(_source, _store);
            Assert.Throws<InvalidOperationException>(() => imported.BeginDelivery(() => true));
            var fresh = Refresh();
            var reader = new MachineWorkbookSnapshotStore(_store.DatabasePath);
            var old = FillWorkbookSnapshot.Load(_source, reader);
            Assert.Single(old.FindRows("NET01"));
            Assert.Throws<InvalidOperationException>(() => old.RequireDeliveryRefresh());
            fresh.RequireDeliveryRefresh();
            Assert.Throws<InvalidOperationException>(() => old.BeginDelivery(() => true));
            using (var job = fresh.BeginDelivery(() => true))
            {
                job.StartBatch();
                job.BeforeReplace();
                Assert.Throws<InvalidOperationException>(() => job.StartBatch());
            }
            Assert.Throws<InvalidOperationException>(() => fresh.RequireDeliveryRefresh());
            Assert.Throws<InvalidOperationException>(() => fresh.BeginDelivery(() => true));
        }

        [Fact]
        public async Task QueuedRefreshSuspendsEarlierReviewBeforeSourceRead()
        {
            var before = Refresh();
            Action pending = null;
            var coordinator = Coordinator(run => pending = run);
            Assert.Equal(MachineDataRefreshStartStatus.Started,
                coordinator.TryStartManualRefresh(_source, out var task));
            Assert.NotNull(pending);
            Assert.False(task.IsCompleted);
            Assert.ThrowsAny<IOException>(() => File.OpenRead(Intent));
            Assert.Throws<MachineWorkbookSnapshotChangedException>(() => before.ValidateCurrent());
            Assert.Single(_store.ReadAllRows(_source));
            pending();
            Assert.True((await task).Updated);
            Assert.Throws<MachineWorkbookSnapshotChangedException>(() => before.BeginDelivery(() => true));
            using (var job = FillWorkbookSnapshot.Load(_source, _store).BeginDelivery(() => true))
                job.StartBatch();
        }

        [Fact]
        public async Task AdmissionFailureNeverQueuesOrTouchesSource()
        {
            var before = Refresh();
            bool queued = false, touched = false;
            using (File.Open(Intent, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                Assert.Equal(MachineDataRefreshStartStatus.Rejected,
                    Coordinator(_ => queued = true).TryStartManualRefresh(_source, out var task,
                        beforeQueue: () => touched = true));
                Assert.Contains("未受理", (await task).Summary);
            }
            Assert.False(queued || touched);
            Assert.Single(_store.ReadAllRows(_source));
            Assert.Throws<InvalidOperationException>(() => before.BeginDelivery(() => true));
            using (var recovered = Refresh().BeginDelivery(() => true))
                recovered.StartBatch();
        }

        [Fact]
        public void FailedQueueSurvivesReopenWithoutDeletingOldRows()
        {
            var before = Refresh();
            var coordinator = Coordinator(_ => throw new IOException("busy"));
            Assert.Equal(MachineDataRefreshStartStatus.Rejected, coordinator.TryStartManualRefresh(_source));
            var other = new MachineWorkbookSnapshotStore(_store.DatabasePath);
            Assert.Single(other.ReadAllRows(_source));
            Assert.Throws<InvalidDataException>(() => FillWorkbookSnapshot.Load(_source, other));
            Assert.Throws<MachineWorkbookSnapshotChangedException>(() => before.ValidateCurrent());
            using (var job = Refresh().BeginDelivery(() => true))
                job.StartBatch();
        }

        [Fact]
        public void SameBytesNewGenerationBlocksStagedOutput()
        {
            using (var job = Refresh().BeginDelivery(() => true))
            {
                job.StartBatch();
                var other = new MachineWorkbookSnapshotStore(_store.DatabasePath);
                Assert.True(MachineWorkbookSource.Refresh(_source, other).Updated);
                Assert.Throws<MachineWorkbookSnapshotChangedException>(() => job.BeforeReplace());
            }
        }

        [Fact]
        public void ConfigurationChangeBetweenFilesRetainsLockUntilRollbackScopeEnds()
        {
            bool current = true;
            using (var job = Refresh().BeginDelivery(() => current))
            {
                job.StartBatch();
                job.BeforeReplace();
                current = false;
                Assert.Throws<InvalidOperationException>(() => job.BeforeReplace());
                current = true;
                Assert.ThrowsAny<IOException>(() => File.OpenRead(Intent));
                Assert.Throws<InvalidOperationException>(() => job.BeforeReplace());
            }
            using (var next = Refresh().BeginDelivery(() => true))
            {
                next.StartBatch();
                next.BeforeReplace();
            }
        }

        [Fact]
        public void FailedInputCheckConsumesApproval()
        {
            var plan = Refresh();
            Assert.Throws<InvalidOperationException>(() => plan.BeginDelivery(() => false));
            Assert.Throws<InvalidOperationException>(() => plan.BeginDelivery(() => true));
        }

        [Fact]
        public void DrawingPathUsesOnlyExplicitSnapshotEvenIfSourceIsInaccessible()
        {
            var plan = Refresh();
            Assert.True(plan.IsSource(_source));
            Assert.False(plan.IsSource(_source + ".other"));
            using (File.Open(_source, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            using (var job = plan.BeginDelivery(() => true))
            {
                job.StartBatch();
                job.BeforeReplace();
            }
        }

        [Fact]
        public void LostMarkerIsNeverRebuiltByOldApproval()
        {
            using (var job = Refresh().BeginDelivery(() => true))
            {
                job.StartBatch();
                File.Delete(Intent);
                Assert.Throws<FileNotFoundException>(() => job.BeforeReplace());
                Assert.False(File.Exists(Intent));
            }
        }

        [Theory]
        [InlineData("preflight")]
        [InlineData("review")]
        [InlineData("rows")]
        [InlineData("search")]
        [InlineData("approval")]
        public void ObservedIsolationReadFailureRequiresNewRefresh(string phase)
        {
            var plan = Refresh();
            var slot = _store.DatabasePath + ".review-" + MachineWorkbookSnapshotStore.SourceKey(_source);
            byte[] original = File.ReadAllBytes(slot);
            File.WriteAllBytes(slot, new byte[] { 0 });
            try
            {
                Assert.Throws<InvalidDataException>(() =>
                {
                    switch (phase)
                    {
                        case "preflight": FillWorkbookSnapshot.Load(_source, _store); break;
                        case "review": plan.ValidateCurrent(); break;
                        case "rows": plan.CaptureRowsForMachines(new[] { "NET01" }); break;
                        case "search": plan.FindRows("NET01"); break;
                        default: plan.BeginDelivery(() => true).Dispose(); break;
                    }
                });
            }
            finally { File.WriteAllBytes(slot, original); }

            var reopened = FillWorkbookSnapshot.Load(_source, _store);
            Assert.Single(reopened.FindRows("NET01"));
            Assert.Throws<InvalidOperationException>(() => reopened.RequireDeliveryRefresh());
            Assert.Throws<InvalidOperationException>(() => plan.BeginDelivery(() => true));
            Assert.Throws<InvalidOperationException>(() => reopened.BeginDelivery(() => true));
            using (var job = Refresh().BeginDelivery(() => true))
            {
                job.StartBatch();
                job.BeforeReplace();
            }
        }

        [Fact]
        public void OlderReviewFailingAfterRefreshCannotRevokeNewGeneration()
        {
            var old = Refresh();
            var current = Refresh();
            Assert.Throws<MachineWorkbookSnapshotChangedException>(() => old.ValidateCurrent());
            Assert.Throws<MachineWorkbookSnapshotChangedException>(() => old.FindRows("NET01"));
            Assert.Throws<MachineWorkbookSnapshotChangedException>(() => old.BeginDelivery(() => true));
            using (var job = current.BeginDelivery(() => true)) job.StartBatch();
        }
    }
}
