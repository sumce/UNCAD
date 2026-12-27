using System;
using System.Collections.Generic;
using System.Linq;
using UNCAD.Core.QuickLine;
using UNCAD.Infra;
using Xunit;

namespace UNCAD.Tests
{
    public sealed class PlantAxisSettingsTests
    {
        [Fact]
        public void MissingKeysUseDefaultsAndEmptyOverridesReallyDisableExceptions()
        {
            var saved = new Dictionary<string, string>();
            AxisLayoutDraft Read() => PlantAxisSettings.Read((key, fallback) =>
                saved.TryGetValue(key, out string value) ? value : fallback);
            var initial = Read();
            Assert.Equal("4800", initial.NumberPitch);
            Assert.Equal("4800", initial.LetterPitch);
            Assert.Equal("IOZ", initial.Skipped);
            Assert.Equal("1-5=9600\r\n61-65=9600", initial.Zones);
            PlantAxisSettings.AddTo(saved, new AxisLayoutDraft("7200", "6000", "", ""));
            Assert.Equal(4, saved.Count);
            Assert.Equal("7200", saved["UNC_AXIS_NUMBER_PITCH"]);
            Assert.Equal("6000", saved["UNC_AXIS_LETTER_PITCH"]);
            Assert.Equal("", saved["UNC_AXIS_SKIPPED_LETTERS"]);
            Assert.Equal("", saved["UNC_AXIS_ZONES"]);
            Assert.True(Read().TryBuild(out var custom, out _, out string error), error);
            var grid = QuickLineAxisGridPlanner.Plan("5/AA", "1/Y", layout: custom);
            Assert.Equal(new[] { "Y", "Z", "AA" }, grid.AlphabeticMarks.Select(m => m.Label));
            Assert.Equal(28800, grid.NumericMarks.Last().OffsetMillimetres);
            Assert.Equal(12000, grid.AlphabeticMarks.Last().OffsetMillimetres);
            Assert.True(QuickLineAxisSpan.TryParse("1/I", out _, custom));
            Assert.True(QuickLineAxisSpan.TryParse("1/O", out _, custom));
            Assert.False(QuickLineAxisSpan.TryParse("1/I", out _));
        }

        [Theory]
        [InlineData("", "4800", "", "", "NumberPitch")]
        [InlineData("0", "4800", "", "", "NumberPitch")]
        [InlineData("NaN", "4800", "", "", "NumberPitch")]
        [InlineData("9.6", "4800", "", "", "NumberPitch")]
        [InlineData("4.8m", "-1", "", "", "LetterPitch")]
        [InlineData("4800", "2147483648", "", "", "LetterPitch")]
        [InlineData("4800", "4.8001m", "", "", "LetterPitch")]
        [InlineData("4800", "4800", "I,O,1", "", "Skipped")]
        [InlineData("4800", "4800", "ABCDEFGHIJKLMNOPQRSTUVWXYZ", "", "Skipped")]
        [InlineData("4800", "4800", "BCDEFGHIJKLMNOPQRSTUVWXYZ", "", "Skipped")]
        [InlineData("4800", "4800", "", "1-5=0", "Zones")]
        [InlineData("4800", "4800", "", "1-5=8m;4-7=9m", "Zones")]
        [InlineData("4800", "4800", "", "5-8=8800;1-9=800", "Zones")]
        [InlineData("4800", "4800", "", "1-5=4.2m;1-5=4.2m", "Zones")]
        [InlineData("4800", "4800", "", "7-5=9.6m", "Zones")]
        [InlineData("4800", "4800", "", "1-A=9000", "Zones")]
        [InlineData("4800", "4800", "", "A-A=4.8m", "Zones")]
        [InlineData("4800", "4800", "IOZ", "H-I=4900", "Zones")]
        [InlineData("4800", "4800", "IOZ", "Y-AZ=5000", "Zones")]
        [InlineData("4800", "4800", "IOZ", "X-AB=7m;Y-AD=8m", "Zones")]
        [InlineData("4800", "4800", "", "1-5=9600;2", "Zones")]
        public void InvalidFieldsAreActionableAndAllOrNothing(string number, string letter,
            string skip, string zones, string expectedField)
        {
            var draft = new AxisLayoutDraft(number, letter, skip, zones);
            Assert.False(draft.TryBuild(out var invalid, out var field, out string error));
            Assert.Null(invalid);
            Assert.Equal(expectedField, field.ToString());
            Assert.NotEmpty(error);
            var warnings = new List<string>();
            var layout = PlantAxisSettings.Resolve(draft, warnings.Add);
            Assert.Same(PlantAxisLayout.Default, layout);
            Assert.Contains(error, Assert.Single(warnings));
        }

        [Fact]
        public void CustomZonesAcceptUnitsReorderingAndSharedEndpointsInBothDirections()
        {
            var draft = new AxisLayoutDraft("5 m", "3800mm", "i, O、Z i",
                "5~7=7200毫米；1-5=9.6M\r\nh～j＝6000\nY至AB=5.5米");
            Assert.True(draft.TryBuild(out var layout, out _, out string error), error);
            Assert.Equal(23, layout.Alphabet.Length);
            var line = QuickLineAxisGridPlanner.Plan("8/AB", "4/H", layout: layout);
            Assert.Equal(new double[] { 0, 9600, 16800, 24000, 29000 },
                line.NumericMarks.Select(mark => mark.OffsetMillimetres));
            Assert.Equal("J", line.AlphabeticMarks[1].Label);
            Assert.Equal(6000, line.AlphabeticMarks[1].OffsetMillimetres);
            Assert.Equal(3800, layout.Letters.Distance(9, 10));
            Assert.Equal(11000, layout.Letters.Distance(23, 25));
            Assert.Equal(-29000, layout.Numbers.Distance(8, 4));
            Assert.Equal(7200, layout.Numbers.UniformPitch(7, 5));
            Assert.Null(layout.Numbers.UniformPitch(4, 7));
            Assert.Contains("Δ4 跨（分段轴距） ≈ 29m",
                QuickLineAxisSpan.Describe("8", "4", layout: layout));
        }

        [Fact]
        public void SkipsApplyToEveryDigitAndCanBeReconfigured()
        {
            var draft = new AxisLayoutDraft("4800", "4.8m", "B", "");
            Assert.True(draft.TryBuild(out var layout, out _, out string error), error);
            Assert.False(QuickLineAxisSpan.TryParse("45/ab", out _, layout));
            Assert.True(QuickLineAxisSpan.TryParse("45/Z", out _, layout));
            Assert.Equal("AC", layout.LetterAt(27));
            for (long index = 1; index < 1000; index++)
            {
                string text = layout.LetterAt(index);
                Assert.DoesNotContain("B", text);
                Assert.True(QuickLineAxisSpan.TryParse(text, out var axis, layout));
                Assert.Equal(index, axis.LetterIndex);
            }
        }

        [Fact]
        public void BothScalesRoundTripExactCentresAndOffsetsAcrossBoundaries()
        {
            var draft = new AxisLayoutDraft("4800", "3725", "IOZ",
                "61-65=9600;1-5=9600;6-7=3100;H-L=2.5m;Y-AC=6600");
            Assert.True(draft.TryBuild(out var layout, out _, out string error), error);
            foreach (var scale in new[] { layout.Numbers, layout.Letters })
            for (int i = -2; i <= 70; i++)
            {
                double position = scale.Position(i);
                Assert.Equal(i, scale.IndexAt(position), 8);
                Assert.Equal(i + .35, scale.IndexAt(position + .35 * scale.Distance(i, i + 1)), 8);
                Assert.Equal(-scale.Distance(i, 65), scale.Distance(65, i));
            }
        }
    }
}
