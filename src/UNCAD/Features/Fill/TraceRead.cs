using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using UNCAD.Cad;
using UNCAD.Cad.Frame;
using UNCAD.Core.Excel;
using UNCAD.Core.Fill;
using UNCAD.Core.Report;
using UNCAD.Core.Stat;
using UNCAD.Core.Trace;
using UNCAD.Core.Work;
using UNCAD.Features.Shared;
using UNCAD.Infra;

namespace UNCAD.Features.Fill
{
    /// <summary>单次只读快照。命令线程内读取 CAD，关闭事务后仅保留值、定位 ID 和台账代次。</summary>
    internal sealed class TraceRead
    {
        private readonly TraceTargets _targets;
        private readonly List<TraceFrame> _frames = new List<TraceFrame>();
        private readonly FillRuntimeOptions _fill;
        private readonly StatisticsSettingsSnapshot _stats;

        internal TraceRead(CadContext ctx, ObjectId[] selection, ReviewSettings settings,
            FillRuntimeOptions fill, StatisticsSettingsSnapshot stats,
            Action<int, int> progress = null, MachineWorkbookSnapshotStore store = null)
        {
            Settings = settings;
            _targets = new TraceTargets(_frames);
            _fill = fill;
            _stats = stats;
            ReportContext = new TraceReportContext(ctx.Doc.Name, DateTimeOffset.Now,
                stats.SelectionFilter, stats.Calculation, fill.MmPerGrid, fill.DeviceReserveAutoDetect);
            Scope = new WorkScope(ctx, selection, fill.MachineWorkbookPath, allowSource: true, store: store);
            var ids = Scope.Drawing.Resolve(ctx.Db, Scope.Drawing.InitialHandles);
            var regions = FrameRegionCollector.Collect(ctx, ids);
            if (regions.Errors.Count > 0) throw new InvalidOperationException(regions.Errors[0]);
            if (regions.Groups.Count != ids.Length)
                throw new InvalidOperationException("图框范围有变化，请重新选择。");
            var rows = Scope.Machines.SelectMany(m => m.Rows).Where(r => r.HasFrame)
                .ToDictionary(r => r.Handle, StringComparer.OrdinalIgnoreCase);
            progress?.Invoke(0, ids.Length);
            var routes = Settings.Trace.CheckRoutes
                ? new TraceRoutes(ctx, regions.Groups, region => _fill.DeviceReserveAutoDetect
                    || rows[region.Handle].Frame.Warning.Length > 0) : null;
            foreach (var region in regions.Groups)
            {
                var row = rows[region.Handle];
                try
                {
                    TraceFrame frame;
                    using (var tr = ctx.Db.TransactionManager.StartTransaction())
                    {
                        frame = ReadFrame(ctx, tr, region, row, new CadBlockDefinitionReader(tr), routes);
                        tr.Commit();
                    }
                    _frames.Add(frame);
                }
                catch (Exception ex) when (!Cancelled(ex))
                {
                    Log.Warn("图框 " + region.Handle + " 核对失败 " + ex.GetType().Name);
                    _frames.Add(TraceFrame.Failed(row, Settings.Trace, ex.Message));
                }
                // 只在图框的只读事务完全关闭后处理窗口输入，取消时旧快照继续有效。
                progress?.Invoke(_frames.Count, ids.Length);
            }
            if (Scope.Ledger != null && !Scope.Ledger.IsCurrent(fill.MachineWorkbookPath))
                throw new InvalidOperationException("核对期间台账已更新，请重新核对。");
        }

        internal WorkScope Scope { get; }
        internal TraceReportContext ReportContext { get; }
        internal ReviewSettings Settings { get; }
        internal IReadOnlyList<TraceFrame> Frames => _frames;
        internal TraceTargets Targets => _targets;

        internal static bool Cancelled(Exception ex) => ex is OperationCanceledException
            || ex is Autodesk.AutoCAD.Runtime.Exception cad
            && cad.ErrorStatus == Autodesk.AutoCAD.Runtime.ErrorStatus.UserBreak;

        private TraceFrame ReadFrame(CadContext ctx, Transaction tr, FrameRegionGroup region, WorkRow row,
            CadBlockDefinitionReader definitions, TraceRoutes routes)
        {
            var selection = FillSelectionCollector.Split(tr, region.EntityIds.ToArray(), true, definitions);
            selection.Region = region;
            if (selection.FrameBlockIds.Length != 1)
                throw new InvalidOperationException("没有读取到唯一图框，请检查图框重叠。");
            var parts = new List<TraceEvidence>();
            if (selection.TableIds.Length != 1)
                parts.Add(new TraceEvidence(TraceKind.Issue, "清单表数量异常",
                    $"框内有 {selection.TableIds.Length} 个清单表，更新需要一个。", handle: region.Handle));
            var markers = routes?.Markers(region) ?? DeviceReserveMarkerReader.Collect(tr, selection.TextIds);
            string cableInfo = string.IsNullOrWhiteSpace(row.Frame.Record?.DeviceReserveMm)
                && row.Frame.Warning.Length == 0
                ? CadBlockAttributeWriter.ReadFirstTagged(tr, selection.FrameBlockIds, FrameBlockFiller.TagCable)
                : "";
            var plan = TraceReservePlan.Read(row, cableInfo, markers.Hits, _fill.DeviceReserveAutoDetect);
            var excluded = plan.Marker.Length == 0 ? null : markers.EntityIds;
            if (excluded != null) foreach (var id in excluded) _targets.Register(id);

            var lines = routes?.Inspect(ctx, tr, selection, _targets, parts, excluded);
            void Record(ObjectId source, string text, StatContribution hit)
            {
                TraceRouteLink link = default;
                lines?.TryGetValue((source, hit.Kind), out link);
                parts.Add(TraceEvidence.From(hit, _targets.Register(source), text, link));
            }
            var result = FillStatisticsModule.Execute(ctx, tr, selection.TextIds, _fill.MmPerGrid,
                selection.StatisticsScopeComplete, _stats, excluded, Record);

            foreach (ObjectId block in selection.RuanguanBlockIds.Distinct())
            {
                var handle = _targets.Register(block);
                try
                {
                    var lengths = FillSelectionCollector.ReadRuanguanLengthMillimeters(tr, new[] { block });
                    if (lengths.Length == 0)
                        parts.Add(new TraceEvidence(TraceKind.Issue, "软管长度缺失", "请检查 Ruanguan 块属性。", handle: handle));
                    else parts.Add(new TraceEvidence(TraceKind.Hose, "软管长度", "Ruanguan 块属性", lengths[0], handle));
                }
                catch (Exception ex) when (!Cancelled(ex))
                {
                    // 多个属性长度冲突时不任选一个，也不能丢弃同框已取得的电缆和其它软管依据。
                    Log.Warn("软管块 " + handle + " 读取失败 " + ex.GetType().Name);
                    parts.Add(new TraceEvidence(TraceKind.Issue, "软管长度异常",
                        ex is InvalidDataException ? ex.Message : "请核对 Ruanguan 块中的长度属性。",
                        handle: handle));
                }
            }
            return TraceFrame.Create(row, Settings.Trace, parts, result.Statistics, plan, _fill);
        }
    }
}
