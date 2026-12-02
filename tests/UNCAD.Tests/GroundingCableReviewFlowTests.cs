using System;
using System.Collections.Generic;
using System.Threading;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using UNCAD.Core.Excel;
using UNCAD.Core.Fill;
using UNCAD.Core.Stat;
using UNCAD.UI;
using Xunit;

namespace UNCAD.Tests
{
    /// <summary>
    /// 现场报告（2026-11-30）：“1*6 的接地为啥现在找不到了”。接地线的自动识别此前
    /// 只认 1*16 一种截面，1*6 落成未匹配电缆行——U1F 点确认被拦（“找不到对应型号
    /// 的电缆”）、弹出的电缆待选页里又没有 8.5。这里用真实内嵌清单 + 真实规划器 +
    /// 真实清单确认窗走一遍：1*6 回路点“确认填充”应直接通过，不拦、不弹待选页。
    /// </summary>
    [Collection("WpfUiSerial")]
    public sealed class GroundingCableReviewFlowTests
    {
        [Theory]
        [InlineData("1*6")]
        [InlineData("1*16")]
        public void U1F_OnAGroundingCable_ConfirmsWithoutAsking(string cable)
        {
            Exception failure = null;
            var thread = new Thread(() =>
            {
                FillReviewWindow window = null;
                try
                {
                    BoqCatalogIndex catalog = new BoqCatalogIndex(ListItemReader.ReadEmbedded());
                    var machine = new MachineRow
                    {
                        MachineId = "MECTT03",
                        CircuitName = "设备接地",
                        Cable = cable
                    };
                    List<TableFillRow> planned = TableFillPlanner.Build(machine, catalog,
                        new CableStatResult(), FillPlanningOptions.Default);
                    FillReviewData review = FillReviewData.Create(machine, planned,
                        FillPlanningOptions.Default);
                    FillReviewItem row = Assert.Single(review.Items);
                    Assert.Equal("8.5", row.Code);
                    Assert.True(row.CatalogMatched);

                    window = new FillReviewWindow(review, catalog, FillPlanningOptions.Default);
                    bool pickerOpened = false;
                    window.ShowNestedPicker = picker =>
                    {
                        pickerOpened = true;
                        picker.Close();
                    };
                    window.Show();
                    Pump(3);
                    Assert.False(window.CatalogWarningBar.IsOpen);

                    Click(window.ConfirmButton);
                    Pump(2);

                    Assert.True(window.Confirmed, cable + " 是接地线，不该被拦");
                    Assert.False(pickerOpened, "接地线自动映射到 8.5，不该弹待选页");
                    Assert.False(window.ErrorBar.IsOpen);
                    Assert.Equal("8.5", Assert.Single(window.Data.SelectedRows()).Code);
                    window.Close();
                }
                catch (Exception ex) { failure = ex; }
                finally { window?.Close(); }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            if (failure != null) throw failure;
        }

        private static void Click(ButtonBase button)
        {
            Assert.NotNull(button);
            button.RaiseEvent(new System.Windows.RoutedEventArgs(ButtonBase.ClickEvent, button));
        }

        private static void Pump(int rounds)
        {
            for (int round = 0; round < rounds; round++)
            {
                var frame = new DispatcherFrame();
                Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Loaded,
                    new Action(() => frame.Continue = false));
                Dispatcher.PushFrame(frame);
                Thread.Sleep(30);
            }
        }
    }
}
