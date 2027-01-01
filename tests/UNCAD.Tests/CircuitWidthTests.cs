using System.IO;
using System.Linq;
using UNCAD.Core.Excel;
using UNCAD.Core.Fill;
using UNCAD.Core.Submission;
using Xunit;

namespace UNCAD.Tests
{
    public sealed class CircuitWidthTests
    {
        private static MachineRow Row(string name, string feeder)
            => new MachineRow { MachineId = "M01", CircuitName = name, Fr = feeder };

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void SameNameAcrossWidths_RequiresKeyRegardlessOfOrder(bool reverse)
        {
            var a = Row("ABC", "P1");
            var b = Row("ＡＢＣ", "P2");
            var rows = reverse ? new[] { b, a } : new[] { a, b };
            var exact = rows.Select(CircuitSelection.Of).ToArray();
            var legacy = rows.Select(row => new CircuitSelection {
                MachineId = row.MachineId, CircuitName = row.CircuitName }).ToArray();
            Assert.True(CircuitCoverage.Evaluate("M01", exact, exact).Complete);
            Assert.False(CircuitCoverage.Evaluate("M01", exact, legacy).Complete);
            Assert.Collection(CircuitMatcher.Pair("M01", exact, legacy, true).Unresolved,
                first => Assert.Same(legacy[0], first), second => Assert.Same(legacy[1], second));

            var old = new FrameInfoJsonRecord { MachineId = "M01", DeviceName = "ＡＢＣ", Fr = "P0" };
            var identity = new ExistingFillIdentity { MachineId = old.MachineId,
                DeviceName = old.DeviceName, CircuitKey = old.CircuitKey, UpstreamId = old.Fr };
            Assert.Null(ExistingFillIdentityResolver.MatchMachine(identity, rows, true,
                out var pending, out _, confirmChangedUpstream: true));
            Assert.Equal(rows, pending.ToArray());
            double? hint = 100;
            Assert.Null(FrameRedefineGuard.Apply(identity, old, a, ref hint, out var note, rows));
            Assert.NotEmpty(note);
            Assert.Null(hint);
            Assert.False(FillCatalogSubstitution.CanReuseRecord(old, a, rows));
            Assert.True(FillCatalogSubstitution.CanReuseRecord(old, a, new[] { a }));
            Assert.Same(old, FrameRedefineGuard.Apply(identity, old, a, ref hint, out _, new[] { a }));
            old.Fr = "Ｐ１";
            Assert.True(FillCatalogSubstitution.CanReuseRecord(old, a, rows));
            old.MachineId = "Ｍ０１";
            Assert.False(FillCatalogSubstitution.CanReuseRecord(old, a, rows));
        }

        [Theory]
        [InlineData("M02-ＡＢＣ", false)]
        [InlineData("Ｍ01-ＡＢＣ", false)]
        [InlineData("M02-ABC", false)]
        [InlineData("M01-X-ＡＢＣ", false)]
        [InlineData("M 01-ＡＢＣ", true)]
        public void LegacyMachineSourcesMustAgree(string composite, bool expected)
        {
            foreach (bool allowUpdate in new[] { false, true })
            {
                Assert.Equal(expected, ExistingFillIdentityResolver.TryResolve(new[] { "M01-POWER" },
                    new[] { composite }, new[] { "ABC" }, allowUpdate, out var identity, out _));
                if (!expected) Assert.Null(identity);
            }
            var source = new SubmissionSourceData();
            source.AddAttribute(FrameBlockFiller.TagPower, "M01-POWER");
            source.AddAttribute(FrameBlockFiller.TagDevice, composite);
            source.AddAttribute(DeviceBlockFiller.TagDeviceName, "ABC");
            if (expected) Assert.Equal("M01", SubmissionRecordExtractor.Extract(source).MachineId);
            else Assert.Throws<InvalidDataException>(() => SubmissionRecordExtractor.Extract(source));
        }

        [Fact]
        public void DuplicateFeeder_CannotBePairedOrRestored()
        {
            var rows = new[] { Row("ABC", "P1"), Row("ＡＢＣ", "Ｐ１") };
            var exact = rows.Select(CircuitSelection.Of).ToArray();
            Assert.False(CircuitCoverage.Evaluate("M01", exact, exact).Complete);
            var identity = new ExistingFillIdentity { MachineId = "M01", DeviceName = "ABC" };
            Assert.Null(ExistingFillIdentityResolver.MatchMachine(identity, rows,
                out var pending, out var error));
            Assert.Empty(pending);
            Assert.Contains("重复", error);
            var old = new FrameInfoJsonRecord { MachineId = "M01", DeviceName = "ABC", Fr = "P1" };
            Assert.False(FillCatalogSubstitution.CanReuseRecord(old, rows[0], rows));
        }

        [Fact]
        public void ForcedScope_UsesMachineWhitespaceButNeverFoldsMachineWidth()
        {
            var rows = new[] { Row("ABC", "P1"), Row("ＡＢＣ", "P2") };
            var frames = new[] { new SubmissionRecord { MachineId = "M01", DeviceName = "ABC",
                Fr = "P1", CircuitKey = CircuitIdentityKey.Of(rows[0]) } };
            BoqDeviceLabels.Apply(frames, rows, true,
                new System.Collections.Generic.HashSet<string> { "M 01" });
            Assert.Equal(BoqWriteMode.ForcedPartial, BoqWriteScope.Check(frames).Mode);
            frames[0].MachineId = "Ｍ０１";
            Assert.Throws<InvalidDataException>(() => BoqWriteScope.Check(frames));
        }

        [Fact]
        public void QualifiedDisplayNameCollision_BlocksDistinctKeys()
        {
            var rows = new[] { Row("ABC", "P1"), Row("ＡＢＣ", "P2"), Row("ＡＢＣ(上游Ｐ１)", "P3") };
            var frames = rows.Select(row => new SubmissionRecord {
                MachineId = row.MachineId, DeviceName = row.CircuitName, Fr = row.Fr,
                CircuitKey = CircuitIdentityKey.Of(row) }).ToList();
            Assert.Throws<InvalidDataException>(() => BoqDeviceLabels.Apply(frames, rows, true, null));
        }
    }
}
