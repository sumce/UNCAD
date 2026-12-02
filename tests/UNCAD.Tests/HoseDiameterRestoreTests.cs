using System;
using System.IO;
using UNCAD.Core.Excel;
using UNCAD.Core.Fill;
using Xunit;

namespace UNCAD.Tests
{
    /// <summary>
    /// D-060 第 4 条：电缆没有软管直径映射时，U1U 沿用图框记录里手填的软管直径。
    /// 此前 drawing.hoseDiameter 只写不读——U1F 手填 DN25 写出的软管行，U1U 一跑
    /// 就被丢掉（批量里静默移除）。
    /// </summary>
    public sealed class HoseDiameterRestoreTests
    {
        [Fact]
        public void TryRestoreDiameter_UsesRecordedDiameterWhenCableHasNoMapping()
        {
            // 没有映射的电缆：规划入口 ApplyTo 已把 Dia 清空（U1U 规划后的状态）。
            MachineRow machine = Machine(cable: "UNKNOWN-3*6");
            Assert.False(FlexibleConduitCableMap.ApplyTo(machine));
            Assert.Equal("", machine.Dia);

            bool restored = FlexibleConduitCableMap.TryRestoreDiameter(machine,
                Record(hoseDiameter: "DN25"));

            Assert.True(restored);
            Assert.Equal("25", machine.Dia);
        }

        [Fact]
        public void TryRestoreDiameter_NeverOverridesTheCableMap()
        {
            MachineRow machine = Machine(cable: "3*4");
            Assert.True(FlexibleConduitCableMap.ApplyTo(machine));
            Assert.Equal("20", machine.Dia);

            bool restored = FlexibleConduitCableMap.TryRestoreDiameter(machine,
                Record(hoseDiameter: "25"));

            Assert.False(restored);
            Assert.Equal("20", machine.Dia);
        }

        [Fact]
        public void TryRestoreDiameter_IgnoresRecordOfAnotherMachineOrCircuit()
        {
            MachineRow otherMachine = Machine(cable: "UNKNOWN-3*6");
            Assert.False(FlexibleConduitCableMap.TryRestoreDiameter(otherMachine,
                Record(hoseDiameter: "25", machineId: "M02")));
            Assert.Equal("", otherMachine.Dia);

            MachineRow otherCircuit = Machine(cable: "UNKNOWN-3*6");
            Assert.False(FlexibleConduitCableMap.TryRestoreDiameter(otherCircuit,
                Record(hoseDiameter: "25", circuit: "ECS-02")));
            Assert.Equal("", otherCircuit.Dia);
        }

        [Theory]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("abc")]
        [InlineData("0")]
        [InlineData("5000")]
        public void TryRestoreDiameter_IgnoresBlankOrInvalidRecordedDiameter(
            string recorded)
        {
            MachineRow machine = Machine(cable: "UNKNOWN-3*6");

            Assert.False(FlexibleConduitCableMap.TryRestoreDiameter(machine,
                Record(hoseDiameter: recorded)));
            Assert.Equal("", machine.Dia);
        }

        [Fact]
        public void TryRestoreDiameter_WithoutMachineOrRecord_DoesNothing()
        {
            MachineRow machine = Machine(cable: "UNKNOWN-3*6");

            Assert.False(FlexibleConduitCableMap.TryRestoreDiameter(null,
                Record(hoseDiameter: "25")));
            Assert.False(FlexibleConduitCableMap.TryRestoreDiameter(machine, null));
            Assert.Equal("", machine.Dia);
        }

        private static MachineRow Machine(string cable)
            => new MachineRow
            {
                MachineId = "M01",
                CircuitName = "ECS-01",
                Cable = cable,
                Dia = ""
            };

        private static FrameInfoJsonRecord Record(string hoseDiameter,
            string machineId = "M01", string circuit = "ECS-01")
            => new FrameInfoJsonRecord
            {
                MachineId = machineId,
                DeviceName = circuit,
                HoseDiameter = hoseDiameter
            };
    }
}
