using System;
using UNCAD.Core.QuickLine;
using Xunit;

namespace UNCAD.Tests
{
    public sealed class QuickLineEntryTests
    {
        [Fact]
        public void RepeatIsLocalAndRemembersOnlyTheLastSuccessfulManualInput()
        {
            var inputs = new QuickLineEntry();
            inputs.Accept(null, false);
            inputs.Skip();
            inputs.Accept(null, true);
            Assert.Null(inputs.LastInput);
            Assert.Equal("", inputs.RepeatLabel);
            inputs.Accept(1234.5, false);
            inputs.Skip();
            inputs.Accept(null, false);
            inputs.Accept(null, true);
            Assert.Equal(1234.5, inputs.LastInput);
            Assert.Contains("1234.5mm", inputs.RepeatLabel);
            inputs.Accept(9000, false);
            Assert.Equal(9000, inputs.LastInput);
            Assert.Equal(4, inputs.Written);
            Assert.Equal(2, inputs.KeptDimensions);
            Assert.Equal(2, inputs.Skipped);
            Assert.Null(new QuickLineEntry().LastInput);
        }

        [Theory]
        [InlineData(0d)]
        [InlineData(-2d)]
        [InlineData(double.PositiveInfinity)]
        [InlineData(double.NaN)]
        public void InvalidValuesCannotPoisonTheNextStep(double number)
        {
            var session = new QuickLineEntry();
            session.Accept(800, false);
            Assert.Throws<ArgumentOutOfRangeException>(() => session.Accept(number, false));
            Assert.Equal(800, session.LastInput);
            Assert.Equal(1, session.Written);
        }
    }
}
