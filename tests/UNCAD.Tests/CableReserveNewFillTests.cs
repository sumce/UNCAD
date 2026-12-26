using UNCAD.Core.Excel;
using UNCAD.Core.Fill;
using UNCAD.Core.Stat;
using UNCAD.Core.Text;
using UNCAD.Features.Fill;
using Xunit;

namespace UNCAD.Tests
{
    /// <summary>
    /// U1F（新建填充）与 U1U 共用电缆预留：2.9.1 只在 U1U 路径接入了预留，
    /// U1F 既不按上游类型加盘内预留、也不复用/填写设备内预留。
    /// </summary>
    public sealed class CableReserveNewFillTests
    {
        [Theory]
        [InlineData("盘内", 1000d, 14d, "盘内 1000 mm")]
        [InlineData("箱内", 500d, 13.5d, "箱内 500 mm")]
        [InlineData("", 0d, 13d, "上游 0 mm")]
        public void CompletionNamesAllReservesAndDoesNotMisstateAnOverride(string label,
            double upstream, double total, string expected)
        {
            var reserve = new CableReserveInfo { MeasuredMeters = 10, PanelReserveLabel = label,
                PanelReserveMillimeters = upstream, OwnerReserveMillimeters = 3000, TotalMeters = total };
            string text = CableReserveReview.CompletionText(reserve);
            Assert.Contains(expected, text);
            Assert.Contains("业主 3000 mm", text);
            Assert.Contains("不含预留 10 m", text);
            Assert.Contains("电缆总长 " + TextFormatter.FormatNum(total) + " m", text);
            CableReserveReview.SyncCableReserveTotal(reserve, "2");
            Assert.Contains("手工确认", CableReserveReview.CompletionText(reserve));
            Assert.Empty(CableReserveReview.CompletionText(null));
        }

        private static CableStatResult Stats(double meters)
        {
            var statistics = new CableStatResult { CableSum = meters };
            statistics.CableFormatted.Add(TextFormatter.FormatNum(meters));
            return statistics;
        }

        [Theory]
        [InlineData("100001")]
        [InlineData("1E6")]
        [InlineData("NaN")]
        [InlineData("Infinity")]
        [InlineData("-80")]
        [InlineData("bad")]
        public void InvalidHistoricalReserveIsExcludedAndSentForReview(string recorded)
        {
            var statistics = Stats(23d);
            var previous = new FrameInfoJsonRecord { DeviceReserveMm = recorded };
            Assert.Null(FillFeature.ParseJsonReserve(previous));
            var reserve = FillFeature.ResolveCableReserve(previous,
                new MachineRow { Next = "I-Line盘" }, statistics, 3000d);
            Assert.Equal(29.4d, statistics.CableSum, 6);
            Assert.Equal(29.4d, reserve.TotalMeters, 6);
            Assert.Equal(0d, statistics.DeviceReserveMillimeters);
            Assert.True(reserve.InvalidDeviceReserveHistory);
            Assert.True(DeviceReserveMinimum.NeedsBatchReview(reserve));
            var review = new FillReviewData { RequireDeviceReserveMinimum = true };
            CableReserveReview.InitializeReserveReview(review, reserve);
            Assert.Equal("0", review.DeviceReserveMm);
            Assert.Equal("29.4", review.CableMeters);
            Assert.NotEmpty(DeviceReserveMinimum.BuildReminderFromText(review.DeviceReserveMm));
            Assert.Equal(recorded, previous.DeviceReserveMm);

            review.DeviceReserveMm = "100";
            CableReserveReview.ApplyReviewReserve(statistics, reserve, review);
            Assert.Equal(29.5d, statistics.CableSum, 6);
            Assert.False(DeviceReserveMinimum.NeedsBatchReview(reserve));
        }

        [Theory]
        [InlineData("0", 0d)]
        [InlineData(" 80.5 ", 80.5d)]
        [InlineData("1e3", 1000d)]
        [InlineData("100000", 100000d)]
        public void ValidHistoricalReserveIsRestoredByBothPaths(string recorded, double expected)
        {
            var previous = new FrameInfoJsonRecord { DeviceReserveMm = recorded };
            var statistics = Stats(23d);
            var reserve = FillFeature.ResolveCableReserve(previous,
                new MachineRow { Next = "I-Line盘" }, statistics, 3000d);
            Assert.Equal(expected, FillFeature.ParseJsonReserve(previous));
            Assert.Equal(expected, reserve.DeviceReserveMillimeters);
            Assert.False(reserve.InvalidDeviceReserveHistory);
            Assert.Equal(29.4d + expected / 1000d, statistics.CableSum, 6);
        }

        [Fact]
        public void ResolveCableReserve_AppliesForNewFill_WithSavedDeviceReserve()
        {
            CableStatResult statistics = Stats(10d);
            var machine = new MachineRow
            {
                MachineId = "M1", CircuitName = "C1", Next = "I-Line盘"
            };
            var previous = new FrameInfoJsonRecord { DeviceReserveMm = "500" };

            CableReserveInfo reserve = FillFeature.ResolveCableReserve(previous, machine,
                statistics);

            Assert.NotNull(reserve);
            Assert.Equal(3400d, reserve.PanelReserveMillimeters);
            Assert.Equal(500d, reserve.DeviceReserveMillimeters);
            Assert.Equal(3000d, reserve.OwnerReserveMillimeters);
            Assert.Equal(16.9d, reserve.TotalMeters, 3);
            Assert.True(statistics.CableReserveApplied);
        }

        [Fact]
        public void ResolveCableReserve_NewFillWithoutHistory_PrefillsZeroDeviceReserve()
        {
            CableReserveInfo reserve = FillFeature.ResolveCableReserve(null,
                new MachineRow { MachineId = "M1", CircuitName = "C1", Next = "插座盘" },
                Stats(2d));

            Assert.NotNull(reserve);
            Assert.Equal(1000d, reserve.PanelReserveMillimeters);
            Assert.Equal(0d, reserve.DeviceReserveMillimeters);
            Assert.Equal(6d, reserve.TotalMeters, 3);
        }

        [Fact]
        public void ResolveCableReserve_NoMeasuredCable_ReturnsNull()
        {
            Assert.Null(FillFeature.ResolveCableReserve(null,
                new MachineRow { Next = "I-Line盘" }, new CableStatResult()));
        }

        [Theory]
        [InlineData(true, "15", MeasurementState.Unknown, 0d)]
        [InlineData(true, "18", MeasurementState.Measured, 18d)]
        [InlineData(false, "15", MeasurementState.Measured, 15d)]
        public void UnmeasuredCable_OnlyUntouchedUpdatePreservesFrameDetails(
            bool updateMode, string confirmed, MeasurementState expectedState, double expectedTotal)
        {
            var statistics = new CableStatResult { CableState = MeasurementState.Unknown };
            var rows = new System.Collections.Generic.List<TableFillRow>();
            if (updateMode)
                rows = FillUpdateRowMerger.MergeRows(rows,
                    new[] { new TableFillRow { Category = TableFillCategory.Cable,
                        Code = "1.1", CatalogMatched = true, Quantity = "15" } }, statistics);
            var table = new TableGenerationOutput(rows, "");
            var review = table.CreateReview(new MachineRow(), FillPlanningOptions.Default);
            Assert.Equal(updateMode ? "15" : "", review.CableMeters);
            var plan = new FillPlanResult(table, review, updateMode);
            review.SetCableMeters(confirmed);
            Assert.True(plan.ApplyCableLengthOverride(statistics, review.CableMeters));
            Assert.Equal(expectedState, statistics.CableState);
            Assert.Equal(expectedTotal, statistics.CableSum);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void ConfirmingOriginalTotalAfterReserveEdit_KeepsFrameAndTableInSync(bool updateMode)
        {
            var statistics = Stats(10);
            var machine = new MachineRow { Next = "插座盘" };
            var reserve = FillFeature.ResolveCableReserve(null, machine, statistics);
            var table = new TableGenerationOutput(new[] { new TableFillRow
            {
                Category = TableFillCategory.Cable, Code = "1.1",
                CatalogMatched = true, Quantity = "14"
            } }, "14");
            var review = table.CreateReview(machine, FillPlanningOptions.Default);
            FillFeature.InitializeReserveReview(review, reserve);
            var plan = new FillPlanResult(table, review, updateMode);
            review.DeviceReserveMm = "500";
            review.SyncCableReserveMeters();
            Assert.Equal("14.5", review.CableMeters);
            review.SetCableMeters("14");
            FillFeature.ApplyReviewReserve(statistics, reserve, review);
            Assert.True(plan.ApplyCableLengthOverride(statistics, review.CableMeters));
            FillFeature.SyncCableReserveTotal(reserve, review.CableMeters);
            Assert.Equal("14", Assert.Single(review.SelectedRows()).Quantity);
            Assert.Equal(14d, statistics.CableSum);
            Assert.Equal(reserve.MeasuredMeters, statistics.MeasuredCableSum);
            Assert.Contains("9500 +1000（盘内） +500（设备内） +3000（预留）=14000mm",
                FrameBlockFiller.BuildValues(machine, statistics)[FrameBlockFiller.TagCable]);
        }

        [Fact]
        public void NewFillReview_MarksReserveEditableAndSyncsTotal()
        {
            var review = new FillReviewData();
            var reserve = new CableReserveInfo
            {
                MeasuredMeters = 10d,
                PanelReserveMillimeters = 3400d,
                PanelReserveLabel = "盘内",
                DeviceReserveMillimeters = 500d,
                OwnerReserveMillimeters = 3000d,
                TotalMeters = 16.9d
            };

            FillFeature.InitializeReserveReview(review, reserve);

            Assert.True(review.CableReserveEditable);
            Assert.Equal("16.9", review.CableMeters);
            Assert.Equal("3400", review.PanelReserveMm);
            Assert.Equal("500", review.DeviceReserveMm);
            Assert.Equal("3000", review.OwnerReserveMm);
        }

        [Fact]
        public void NewFillCableInfo_ShowsReserveBreakdownInMillimetres()
        {
            CableStatResult statistics = Stats(10d);
            CableReservePolicy.Apply(statistics, "插座盘", 500d);
            var machine = new MachineRow
            {
                MachineId = "M1", CircuitName = "C1",
                Cable = "ZB-YJV-3*70+1*35", Dia = "51"
            };

            System.Collections.Generic.Dictionary<string, string> values =
                FrameBlockFiller.BuildValues(machine, statistics);
            string info = values[FrameBlockFiller.TagCable];

            Assert.Contains("1000（盘内）", info);
            Assert.Contains("500（设备内）", info);
            Assert.Contains("3000（预留）", info);
            Assert.Contains("=14500mm", info);
        }

        [Fact]
        public void CableLengthOverride_ReserveSyncedTotal_KeepsMeasuredDetail()
        {
            // 图上实测两段 1000mm + 700mm；预留联动（改设备内预留）把新总长
            // 13.1 写回电缆米数框。该输入不是长度覆盖，明细不得塌缩成总数。
            var statistics = new CableStatResult
            {
                CableSum = 1.7d,
                MeasuredCableSum = 1.7d
            };
            statistics.CableFormatted.Add("1");
            statistics.CableFormatted.Add("0.7");
            CableReserveInfo reserve = CableReservePolicy.Apply(statistics,
                "I-Line盘", 2000d);
            FillFeature.ApplyDeviceReserve(statistics, reserve, 5000d);
            Assert.Equal(13.1d, statistics.CableSum, 3);

            Assert.True(FillFeature.ApplyCableLengthOverride(statistics, "13.1"));

            Assert.Equal(2, statistics.CableFormatted.Count);
            Assert.Equal("1", statistics.CableFormatted[0]);
            Assert.Equal("0.7", statistics.CableFormatted[1]);
            var machine = new MachineRow
            {
                MachineId = "M1", CircuitName = "C1", Cable = "ZB-YJV-3*70+1*35"
            };
            string info = FrameBlockFiller.BuildValues(
                machine, statistics)[FrameBlockFiller.TagCable];
            Assert.Contains("1000 +700", info);
            Assert.Contains("3400（盘内）", info);
            Assert.Contains("5000（设备内）", info);
            Assert.Contains("3000（预留）", info);
            Assert.Contains("=13100mm", info);
        }

        [Fact]
        public void CableLengthOverride_NewMetersWithReserve_RecomputesMeasuredSegment()
        {
            // 用户把电缆米数改成与预留联动值不同的新总长：左侧实测段必须
            // 同步扣掉预留，不能继续用旧实测，否则公式左右不闭合。
            var statistics = new CableStatResult
            {
                CableSum = 1.7d,
                MeasuredCableSum = 1.7d
            };
            statistics.CableFormatted.Add("1");
            statistics.CableFormatted.Add("0.7");
            CableReserveInfo reserve = CableReservePolicy.Apply(statistics,
                "I-Line盘", 2000d);

            Assert.True(FillFeature.ApplyCableLengthOverride(statistics, "20"));

            Assert.Equal(20d, statistics.CableSum, 3);
            Assert.Equal(11.6d, statistics.MeasuredCableSum, 3);
            Assert.Single(statistics.CableFormatted);
            Assert.Equal("11.6", statistics.CableFormatted[0]);
            var machine = new MachineRow
            {
                MachineId = "M1", CircuitName = "C1", Cable = "ZB-YJV-3*70+1*35"
            };
            string info = FrameBlockFiller.BuildValues(
                machine, statistics)[FrameBlockFiller.TagCable];
            Assert.Contains("11600", info);
            Assert.DoesNotContain("1000+700", info);
            Assert.Contains("=20000mm", info);
            FillFeature.SyncCableReserveTotal(reserve, "20");
            Assert.Equal(11.6d, reserve.MeasuredMeters, 3);
        }
    }
}
