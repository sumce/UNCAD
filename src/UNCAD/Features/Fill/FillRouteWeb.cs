using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using UNCAD.Core.Fill;
using UNCAD.Infra.RouteWeb;
using UNCAD.UI;
using UNCAD.UI.Controls;

namespace UNCAD.Features.Fill
{
    /// <summary>Project the review into a read-only snapshot. No selection, transaction or CAD API is exposed.</summary>
    internal static class FillRouteWeb
    {
        internal static void Attach(FillReviewWindow window, FillReviewData data,
            FillRouteInspection inspection, string handle)
        {
            var machine = data.Machine;
            var row = new RouteWebEntry(machine?.MachineId, machine?.CircuitName, machine?.Fr, handle,
                inspection?.Preview, inspection?.Location, inspection?.RouteIssues);
            window.RouteStateChanged += Bind(window, window.OpenRouteWeb, window.ReviewStatus, new[] { row },
                () => 0, () => window.RouteInputsChanged);
        }

        internal static void Attach(BatchFillConfirmationWindow window, IList<BatchFillConfirmationRow> rows,
            IReadOnlyList<BatchFillUpdatePlan> plans)
        {
            var snapshots = rows.Select((row, index) =>
            {
                var inspection = plans[index].RouteInspection;
                return new RouteWebEntry(row.MachineId, row.DeviceName, row.UpstreamId, row.FrameHandle,
                    inspection?.Preview, inspection?.Location, inspection?.RouteIssues);
            }).ToArray();
            // The grid can be sorted or filtered. Resolve its item to the original row, never by circuit name.
            window.RouteSelectionChanged += Bind(window, window.OpenRouteWeb, window.ReviewStatus, snapshots,
                () => rows.IndexOf(window.SelectedFrame), () => false);
        }

        internal static Action Bind(Window window, Button button, ReviewStatusStrip status,
            RouteWebEntry[] rows, Func<int> selected, Func<bool> edited)
        {
            string session = null;
            void Refresh()
            {
                if (session != null)
                    RouteWebService.Feed.Update(session, selected(), status.RequiresRebuild || edited());
            }
            window.Loaded += (_, __) =>
            {
                if (session != null) return;
                session = RouteWebService.Feed.Begin(rows, selected());
                Refresh();
            };
            status.Invalidated += Refresh;
            window.Closed += (_, __) =>
            {
                status.Invalidated -= Refresh;
                if (session != null) RouteWebService.Feed.End(session);
                session = null;
            };
            button.Click += (_, __) =>
            {
                Refresh();
                string error = RouteWebService.OpenBrowser();
                if (error != null) MessageBox.Show(window, error, "UNCAD · Web 3D");
            };
            return Refresh;
        }
    }
}
