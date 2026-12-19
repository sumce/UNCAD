using UNCAD.Core.Fill;
using UNCAD.Core.Stat;
using Xunit;

namespace UNCAD.Tests
{
    /// <summary>
    /// 2026-12-08 用户口径：设备内预留最少 100mm。U1U 在预留为 0（没有记录/
    /// 留空）或低于 100mm 时提醒（不自动填值、不阻止写入）；达到 100mm 不提醒。
    /// </summary>
    public sealed class DeviceReserveMinimumTests
    {
        [Theory]
        [InlineData(0d)]
        [InlineData(50d)]
        [InlineData(99d)]
        [InlineData(99.9d)]
        public void BelowMinimum_ProducesReminderMentioning100(double millimeters)
        {
            string reminder = DeviceReserveMinimum.BuildReminder(millimeters);
            Assert.NotEmpty(reminder);
            Assert.Contains("100mm", reminder);
            Assert.Contains("设备内预留", reminder);
        }

        [Theory]
        [InlineData(100d)]
        [InlineData(150d)]
        [InlineData(3000d)]
        public void AtOrAboveMinimum_DoesNotRemind(double millimeters)
        {
            Assert.Equal(string.Empty, DeviceReserveMinimum.BuildReminder(millimeters));
            Assert.False(DeviceReserveMinimum.IsBelowMinimum(millimeters));
        }

        [Fact]
        public void Zero_SaysNotFilled()
        {
            string reminder = DeviceReserveMinimum.BuildReminder(0d);
            Assert.Contains("为 0", reminder);
            Assert.Contains("未填写", reminder);
        }

        [Theory]
        [InlineData(null, 10d, true)]
        [InlineData("", 10d, true)]
        [InlineData("0", 10d, true)]
        [InlineData("0.00", 10d, true)]
        [InlineData("50", 10d, false)]
        [InlineData("100", 10d, false)]
        [InlineData("0", 0d, false)]
        public void BatchReview_UsesResolvedReserveIncludingSavedZero(
            string recorded, double measured, bool expected)
        {
            var previous = recorded == null ? null : new FrameInfoJsonRecord { DeviceReserveMm = recorded };
            var statistics = new CableStatResult { CableSum = measured };
            var reserve = CableReserveReview.ResolveCableReserve(previous, null, statistics);

            Assert.Equal(expected, DeviceReserveMinimum.NeedsBatchReview(reserve));
        }

        [Fact]
        public void ClearedUpdateReserve_PreviewsAndCommitsTheSameZero()
        {
            var statistics = new CableStatResult { CableSum = 10d };
            var reserve = CableReservePolicy.Apply(statistics, "插座盘", 500d);
            var review = new FillReviewData { RequireDeviceReserveMinimum = true };
            CableReserveReview.InitializeReserveReview(review, reserve);
            Assert.Equal("14.5", review.CableMeters);

            review.DeviceReserveMm = " ";
            review.SyncCableReserveMeters();
            Assert.Equal("14", review.CableMeters);
            CableReserveReview.ApplyReviewReserve(statistics, reserve, review);
            Assert.Equal("0", review.DeviceReserveMm);
            Assert.Equal(0d, reserve.DeviceReserveMillimeters);
            Assert.Equal(14d, statistics.CableSum);
        }

        [Fact]
        public void TextParsing_TreatsBlankAsZeroAndIgnoresInvalid()
        {
            // 界面留空 = 没有填写 = 0，必须提醒。
            Assert.Contains("100mm", DeviceReserveMinimum.BuildReminderFromText(""));
            Assert.Contains("100mm", DeviceReserveMinimum.BuildReminderFromText("   "));
            Assert.Contains("100mm", DeviceReserveMinimum.BuildReminderFromText("0"));
            // 非数字不在这里报错（确认时的 0~100000 校验负责）。
            Assert.Equal(string.Empty, DeviceReserveMinimum.BuildReminderFromText("abc"));
            // 达到最基本要求不提醒。
            Assert.Equal(string.Empty, DeviceReserveMinimum.BuildReminderFromText("100"));
            Assert.Equal(string.Empty, DeviceReserveMinimum.BuildReminderFromText(" 2000 "));
        }

        [Fact]
        public void Snapshot_PreservesTheReminderRequirementFlag()
        {
            var data = new FillReviewData
            {
                RequireDeviceReserveMinimum = true
            };
            Assert.True(data.Snapshot().RequireDeviceReserveMinimum);
        }
    }
}
