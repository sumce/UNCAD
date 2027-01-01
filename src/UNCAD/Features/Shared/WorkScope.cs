using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.DatabaseServices;
using UNCAD.Cad;
using UNCAD.Cad.Frame;
using UNCAD.Core.Excel;
using UNCAD.Core.Work;
using UNCAD.Infra;

namespace UNCAD.Features.Shared
{
    /// <summary>机台工作台和只读核对命令的共同入口。只从本地快照读取选中机台。</summary>
    internal sealed class WorkScope
    {
        internal static string Source => Settings.Get(ConfigKeys.FillExcelPath, "").Trim();

        internal WorkScope(CadContext ctx, ObjectId[] ids, string source, bool allowSource = false,
            MachineWorkbookSnapshotStore store = null)
        {
            Drawing = WorkDrawing.Read(ctx.Db, ctx.CurrentSpaceId, ids, allowSource);
            try
            {
                Ledger = new WorkLedger(source, Drawing.MachineIds, store ?? MachineWorkbookSnapshotStore.Default);
            }
            catch (Exception ex)
            {
                Log.Warn("无法读取机台快照 " + ex.GetType().Name);
            }
            Machines = WorkMachine.Create(Drawing.Frames, Drawing.InitialHandles,
                Ledger?.Rows ?? Array.Empty<MachineRow>(), Drawing.Issues.Count == 0);
            var notes = new List<string>();
            if (Drawing.Issues.Count > 0)
                notes.Add($"有 {Drawing.Issues.Count} 项无法核实。{Drawing.Issues[0]}");
            if (Ledger == null) notes.Add("无法读取本地台账，请用 U1DATA 刷新。");
            else if (!Ledger.HasSnapshot) notes.Add("本地没有台账快照。");
            else if (Ledger.EmptyRefreshRejected)
                notes.Add("旧快照已保留，暂停台账核对。" + MachineWorkbookSnapshotInfo.EmptyRefreshHint);
            else if (Ledger.RefreshIncomplete)
                notes.Add("刷新未确认完成，现有台账仅供查看。交付前请执行 U1DATA 并重新核对。");
            if (Drawing.BlankFrames != 0) notes.Add($"当前空间有 {Drawing.BlankFrames} 张空模板。");
            Notice = string.Join(" ", notes);
        }

        internal WorkDrawing Drawing { get; }
        internal WorkLedger Ledger { get; }
        internal IReadOnlyList<WorkMachine> Machines { get; }
        internal string Notice { get; }
    }
}
