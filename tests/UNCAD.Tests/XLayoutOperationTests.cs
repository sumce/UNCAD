using System;
using System.IO;
using UNCAD.Core.Dwg;
using UNCAD.Core.Excel;
using UNCAD.Core.Fill;
using UNCAD.Core.Geometry;
using UNCAD.Features.XLayout;
using UNCAD.Infra;
using Xunit;

namespace UNCAD.Tests
{
    [Collection("OperationLogDirectory")]
    public sealed class XLayoutOperationTests
    {
        [Fact]
        public void NoLedger_BothPendingHandlesAreLoggedWithoutAConfirmedCircuit()
        {
            XLayoutFrameItem Frame(string handle) => new XLayoutFrameItem("M1", "Fan",
                new FrameRectangle(handle, 0, 0, 800, 400), handle);
            var items = new[] { Frame("A1"), Frame("A2") };
            var context = XLayoutCircuitStatus.BuildArrangeContext(null,
                XLayoutCircuitStatus.Evaluate(items, null, null));
            string folder = Path.Combine(Path.GetTempPath(), "uncad-layout-" + Guid.NewGuid().ToString("N"));
            OperationLog.SetDirectoryForTests(folder);
            try
            {
                using (var operation = OperationLog.Begin("XLAYOUT"))
                {
                    XLayoutFeature.RegisterParticipants(operation, items, context);
                    operation.Complete();
                }
                var entry = Assert.Single(OperationLog.ReadRecent());
                Assert.Equal(0, entry.CircuitCount);
                Assert.Equal(new[] { "A1", "A2" }, entry.PendingFrameHandles);
            }
            finally
            {
                OperationLog.ResetDirectoryForTests();
                if (Directory.Exists(folder)) Directory.Delete(folder, true);
            }
        }

        [Fact]
        public void SameNameParticipantsUseResolvedUpstreamAndPendingHandles()
        {
            var context = new XLayoutArrangeContext();
            var first = new MachineRow { MachineId = "M001", CircuitName = "主电源", Fr = "DP-01" };
            var second = new MachineRow { MachineId = "M001", CircuitName = "主电源", Fr = "DP-02" };
            context.AddRow(first, 0);
            context.AddRow(second, 1);
            XLayoutFrameItem Frame(string handle, MachineRow row)
                => new XLayoutFrameItem("M001", "主电源",
                    new FrameRectangle(handle, 0, 0, 800, 400), handle, row?.Fr ?? "",
                    row == null ? "" : CircuitIdentityKey.Of(row));
            var items = new[] { Frame("A", first), Frame("B", second),
                Frame("C", second), Frame("D", null) };
            string folder = Path.Combine(Path.GetTempPath(), "uncad-layout-" + Guid.NewGuid().ToString("N"));
            OperationLog.SetDirectoryForTests(folder);
            try
            {
                using (var operation = OperationLog.Begin("XLAYOUT"))
                {
                    XLayoutFeature.RegisterParticipants(operation, items, context);
                    operation.Complete();
                }
                var entry = Assert.Single(OperationLog.ReadRecent());
                Assert.Equal(1, entry.MachineCount);
                Assert.Equal(2, entry.CircuitCount);
                Assert.Equal("D", Assert.Single(entry.PendingFrameHandles));
            }
            finally
            {
                OperationLog.ResetDirectoryForTests();
                if (Directory.Exists(folder)) Directory.Delete(folder, true);
            }
        }
    }
}
