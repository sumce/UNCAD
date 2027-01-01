using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using UNCAD.Cad;
using UNCAD.Cad.Frame;
using UNCAD.Core.Fill;
using UNCAD.Core.Excel;
using UNCAD.Core.Submission;
using UNCAD.Core.Text;
using UNCAD.Infra;

namespace UNCAD.Features.Submit
{
#pragma warning disable 618 // AutoCAD 2022 direct table reads avoid stale Cell wrappers.
    /// <summary>多机台 BOQ 批次写入的计数（#34 可测试的批处理接缝返回值）。</summary>
    internal sealed class BoqBatchWriteCounts
    {
        public int Added { get; set; }
        public int Replaced { get; set; }
    }

    /// <summary>
    /// Synchronizes current CAD frame state into one BOQ workbook per machine.
    /// U1F/U1U call this after updates; U1S calls it directly without changing CAD.
    /// </summary>
    internal static class AutomaticSubmissionService
    {
        /// <summary>
        /// 预热并校验 BOQ 输出目录（在 CAD 事务/写盘之前调用）。
        ///
        /// 返回的是 BOQ 写盘根目录：默认 <c>&lt;输出根&gt;\&lt;图纸&gt;\BOQ</c>
        /// （见 <see cref="OutputLayout"/>）；调用方把它继续传给
        /// <see cref="TargetPaths"/> / <see cref="Write(CadContext, string, IEnumerable{ObjectId[]})"/>，
        /// 得到 <c>&lt;输出根&gt;\&lt;图纸&gt;\BOQ\&lt;机台&gt;\[BOQ]&lt;机台&gt;.xlsx</c>。
        ///
        /// 输出根为空时使用默认 <c>&lt;我的文档&gt;\UNCAD输出</c> 并写回
        /// <see cref="ConfigKeys.SubmitFolder"/>，保证下次 U1S/U1F/U1U 与 U1DWG/U1PDF 落到同一处。
        /// </summary>
        public static string PrepareTargetPath(IEnumerable<string> machineIds = null)
        {
            string configured = Settings.Get(ConfigKeys.SubmitFolder, "").Trim();
            string root = OutputLayout.NormalizeRoot(configured);
            try
            {
                Directory.CreateDirectory(root);
            }
            catch (System.Exception ex)
            {
                throw new DirectoryNotFoundException(
                    "无法创建输出文件夹：" + root + "（" + ex.Message + "）", ex);
            }
            if (!Directory.Exists(root))
                throw new DirectoryNotFoundException("输出文件夹不存在：" + root);
            if (!string.Equals(configured, root, StringComparison.OrdinalIgnoreCase))
                Settings.Set(ConfigKeys.SubmitFolder, root);

            string template = null;
            var targets = TargetPaths(root, machineIds);
            foreach (string target in targets)
            {
                if (!File.Exists(target) && template == null)
                    template = BoqWorkbookWriter.ResolveTemplatePath();
                BoqWorkbookWriter.ValidateTargetForUpdate(target, template);
            }
            // 写占用预检：BOQ 文件可能正被 Excel 打开。必须在 CAD 事务之前中止并给中文提示。
            OutputLayout.ValidateNotLocked(targets);
            return root;
        }

        public static void ValidateIdentityKeys(
            IEnumerable<KeyValuePair<string, string>> identities)
        {
            foreach (KeyValuePair<string, string> identity in identities
                ?? Enumerable.Empty<KeyValuePair<string, string>>())
            {
                string machineId = (identity.Key ?? "").Trim();
                string deviceName = (identity.Value ?? "").Trim();
                if (machineId.Length == 0 || deviceName.Length == 0)
                    throw new InvalidDataException("机台ID和设备名称不能为空。");
            }
        }

        /// <summary>D-056：带回路身份键的身份校验（U1S 用）。</summary>
        public static void ValidateIdentityKeys(
            IEnumerable<UNCAD.Core.Fill.CircuitSelection> identities)
        {
            var selections = (identities ?? Enumerable.Empty<CircuitSelection>()).ToList();
            foreach (CircuitSelection identity in selections)
            {
                string machineId = (identity?.MachineId ?? "").Trim();
                string deviceName = (identity?.CircuitName ?? "").Trim();
                if (machineId.Length == 0 || deviceName.Length == 0)
                    throw new InvalidDataException("机台ID和设备名称不能为空。");
            }
            BoqDeviceLabels.ValidateUnique(selections);
        }

        public static AutomaticSubmissionWriteResult Write(CadContext ctx, string filePath,
            IEnumerable<ObjectId[]> sourceGroups, bool requireComplete, List<MachineRow> pinnedWorkbookRows,
            MachineDelivery delivery, IReadOnlyList<SubmissionRecord> reviewedRecords,
            IReadOnlyList<BoqWorkbookRevision> revisions)
            // Only U1S may infer legacy socket-panel material.
            => WriteCore(ctx, null, filePath, sourceGroups, null, true, false,
                delivery, pinnedWorkbookRows, requireComplete, null, reviewedRecords, revisions);

        public static AutomaticSubmissionWriteResult Write(CadContext ctx, Transaction transaction,
            string filePath, IEnumerable<ObjectId[]> sourceGroups, FileBatchRollback batch,
            MachineDelivery delivery, List<MachineRow> pinnedWorkbookRows, bool requireComplete = false,
            ISet<string> forcedMachines = null)
            // U1F/U1U have just applied the user's editable table. Preserve deletions.
            => WriteCore(ctx, transaction, filePath, sourceGroups, batch, false, true,
                delivery, pinnedWorkbookRows, requireComplete, forcedMachines);

        public static IReadOnlyList<string> TargetPaths(string outputRoot,
            IEnumerable<string> machineIds)
            // 解析唯一交付路径：这是"预期文件集"（供批次备份与指纹快照），真正写盘时才建目录，
            // 否则机台号写法变化会在客户输出目录里留下一个空的机台文件夹。
            // 路径规则统一在 Core（BoqWorkbookWriter.ComposeTargetPaths），Features 失败
            // 点名/批次保护也复用同一实现，避免跨 Feature 依赖。
            => BoqWorkbookWriter.ComposeTargetPaths(outputRoot, machineIds);

        public static IReadOnlyList<BoqWorkbookRevision> CaptureTargetRevisions(
            string outputRoot, IEnumerable<string> machineIds)
            => TargetPaths(outputRoot, machineIds)
                .Select(BoqWorkbookWriter.CaptureRevision).ToList();

        // U1F allows editing the machine. Never replace a pre-review fingerprint
        // with a later one just because the user has finished the review.
        internal static IReadOnlyList<BoqWorkbookRevision> ResolveReviewedTarget(
            string outputRoot, string machineId, IReadOnlyList<BoqWorkbookRevision> original,
            Func<string, bool> confirmNewTarget)
        {
            string path = Path.GetFullPath(BoqWorkbookWriter.ComposeTargetPath(outputRoot, machineId));
            if (original?.Count == 1 && string.Equals(original[0].FullPath, path,
                    StringComparison.OrdinalIgnoreCase))
                return original;

            // A different destination needs its own review. Pin it BEFORE confirmation.
            var proposed = BoqWorkbookWriter.CaptureRevision(path);
            return confirmNewTarget(path) ? new[] { proposed } : null;
        }

        public static void ValidateTargetRevisions(
            IEnumerable<BoqWorkbookRevision> revisions, bool requireWritable = false)
        {
            foreach (BoqWorkbookRevision revision in revisions
                ?? Enumerable.Empty<BoqWorkbookRevision>())
            {
                BoqWorkbookWriter.ValidateRevision(revision);
                // Excel can hold an unchanged file open for shared reading only.
                if (requireWritable)
                    OutputLayout.ValidateNotLocked(new[] { revision.FullPath });
            }
        }

        // U1S confirms an ordered read-only preview. Re-read the actual drawing,
        // including legacy panel inference, before deriving any BOQ-only fields.
        private static bool SameFrame(SubmissionRecord a, SubmissionRecord b)
        {
            string[] Fields(SubmissionRecord r) => new[] { r.MachineId, r.DeviceName, r.CircuitKey,
                r.UpstreamId, r.PanelType, r.OriginalCable, r.Cable, r.CableMeters, r.Fr, r.Detail,
                r.Diameter, r.FlexibleConduitMeters, r.BridgeInfo, r.BridgeMeters, r.ConduitInfo,
                r.ConduitMeters, r.DownstreamAxis, r.UpstreamAxis };
            return Fields(a).SequenceEqual(Fields(b)) && a.DroppedRows.SequenceEqual(b.DroppedRows)
                && a.Materials.Select(m => (m.Number, m.Name, m.Description, m.Unit, m.Quantity, m.Code))
                    .SequenceEqual(b.Materials.Select(m =>
                        (m.Number, m.Name, m.Description, m.Unit, m.Quantity, m.Code)));
        }

        private static void ApplyReferenceCableLengths(IReadOnlyList<SubmissionRecord> records,
            IReadOnlyList<UNCAD.Core.Excel.MachineRow> workbookRows)
        {
            if (records == null || workbookRows == null || workbookRows.Count == 0) return;
            CableLengthReferencePolicy.Lookup lookup = CableLengthReferencePolicy.BuildLookup(workbookRows);
            foreach (SubmissionRecord record in records)
            {
                if (record == null) continue;
                record.ReferenceCableMeters = lookup.Resolve(record.MachineId,
                    record.DeviceName, record.UpstreamId, record.CircuitKey);
            }
        }

        private static AutomaticSubmissionWriteResult WriteCore(CadContext ctx,
            Transaction transaction, string filePath, IEnumerable<ObjectId[]> sourceGroups,
            FileBatchRollback externalBatch, bool inferLegacySocketPanels,
            bool allowEmptyMaterials, MachineDelivery delivery, List<MachineRow> workbookRows,
            bool requireComplete, ISet<string> forcedMachines,
            IReadOnlyList<SubmissionRecord> reviewedRecords = null,
            IReadOnlyList<BoqWorkbookRevision> revisions = null)
        {
            if (ctx == null) throw new ArgumentNullException(nameof(ctx));
            if (string.IsNullOrWhiteSpace(filePath))
                throw new ArgumentException("Excel 自动记录文件路径为空。", nameof(filePath));

            if (delivery == null || workbookRows == null || workbookRows.Count == 0 ||
                (inferLegacySocketPanels ? reviewedRecords == null || revisions == null : externalBatch == null))
                throw new InvalidDataException("缺少本次交付的台账、复核或批次保护，禁止输出 BOQ。");
            delivery.StartBatch();
            FileBatchRollback.RequireBoqClear(filePath);

            List<SubmissionRecord> records = ModuleRunner.Run(BoqOutputModule.Descriptor,
                "读取图框记录", () => ReadRecords(ctx, transaction, sourceGroups,
                    inferLegacySocketPanels));
            if (records.Count == 0)
                throw new InvalidDataException("没有可写入 Excel 的图框记录。");

            if (inferLegacySocketPanels && (records.Count != reviewedRecords.Count ||
                !records.Zip(reviewedRecords, SameFrame).All(match => match)))
                throw new InvalidDataException("图框与 U1S 确认内容不同，请刷新后重新核对。");
            BoqDeviceLabels.ValidateUnique(records);
            BoqDeviceLabels.Apply(records, workbookRows, requireComplete, forcedMachines);
            ApplyReferenceCableLengths(records, workbookRows);

            // 硬对账:图框内存在无法匹配固定清单的材料行时,生成的 xlsx 必然
            // 与图框实际内容不一致。报错中止,列出每一行,让用户先在 CAD 表中解决。
            var dropped = records.Where(record =>
                record.DroppedRows != null && record.DroppedRows.Count > 0).ToList();
            if (dropped.Count > 0)
            {
                string detail = string.Join("\n", dropped.Select(record =>
                    "  机台 " + record.MachineId.Trim() + " / " + record.DeviceName.Trim()
                    + ":\n" + string.Join("\n", record.DroppedRows
                        .Select(row => "    · " + row))));
                throw new InvalidDataException(
                    "图框内存在无法匹配固定清单的手动材料行,BOQ 导出已中止"
                    + "（xlsx 将与图框内容不一致）:\n" + detail
                    + "\n请删除这些行或在 U1F/U1U 中替换为固定清单项目后重试。");
            }

            // PrepareTargetPath returns the selected root directory, not a file path.
            string outputRoot = Path.GetFullPath(filePath);
            string template = null;
            var outputPaths = TargetPaths(outputRoot, records.Select(record => record.MachineId));
            if (inferLegacySocketPanels && !new HashSet<string>(outputPaths,
                StringComparer.OrdinalIgnoreCase).SetEquals(revisions.Select(item => item.FullPath)))
                throw new InvalidDataException("U1S 输出目标已变化，请刷新后重新核对。");
            if (outputPaths.Any(path => !File.Exists(path)))
                template = BoqWorkbookWriter.ResolveTemplatePath();
            var result = new AutomaticSubmissionWriteResult
            {
                FilePath = string.Join("; ", outputPaths),
                RecordCount = records.Count,
                MaterialCount = records.Sum(record => record.Materials.Count)
            };
            // U1F/U1U must also synchronize an intentionally empty CAD table. Filtering
            // such records out leaves stale quantities in the per-machine BOQ column.
            // U1S keeps its historical strict behavior and still refuses an empty submit.
            List<SubmissionRecord> recordsToWrite = allowEmptyMaterials
                ? records.ToList()
                : records.Where(record => record.Materials != null
                    && record.Materials.Count > 0).ToList();
            if (recordsToWrite.Count == 0)
            {
                result.FilePath = "";
                return result;
            }
            Action<FileBatchRollback> writeRecords = batch =>
            {
                List<IGrouping<string, SubmissionRecord>> machineGroups = recordsToWrite
                    .GroupBy(record => record.MachineId.Trim(),
                        IdentityTextNormalizer.Comparer)
                    .ToList();
                // D-057：清单标题模板一次读取（U1SET「图框与排版」）。
                BoqTitleTemplates titles = FillSettings.BoqTitles();
                BoqBatchWriteCounts counts = WriteMachineGroups(outputRoot, machineGroups,
                    template, allowEmptyMaterials, batch, titles,
                    (done, total) => ReportBoqProgress(ctx, done, total), () =>
                    {
                        delivery.BeforeReplace();
                        batch.RegisterBoq(outputRoot, delivery.BatchId, delivery.ReviewId,
                            delivery.SourceKey, delivery.WorkbookHash, outputPaths);
                    });
                result.AddedCount += counts.Added;
                result.ReplacedCount += counts.Replaced;
            };
            if (externalBatch != null)
            {
                ModuleRunner.Run(BoqOutputModule.Descriptor, "写入 BOQ 工作簿",
                    () => writeRecords(externalBatch));
            }
            else
            {
                // Snapshot every destination before the first write. A later machine failure must
                // restore earlier workbooks instead of leaving a partial batch.
                using (var batch = new FileBatchRollback(outputPaths))
                {
                    try
                    {
                        ValidateTargetRevisions(revisions, requireWritable: true);
                        ModuleRunner.Run(BoqOutputModule.Descriptor, "写入 BOQ 工作簿",
                            () => writeRecords(batch));
                        batch.Complete();
                    }
                    catch
                    {
                        batch.Rollback();
                        throw;
                    }
                }
            }
            return result;
        }

        /// <summary>
        /// 多机台 BOQ 批次写入核心（#34 故障注入接缝）：逐机台建目标、重做占用预检、
        /// BeginWrite → WriteTracked → MarkWritten/CancelWrite；任何一台失败都向上抛出，
        /// 由调用方用同一个 <paramref name="batch"/> 回滚此前已写入的机台（外部修订不被覆盖）。
        /// 与 CAD 无关，可在临时目录用真实文件做多机台故障注入测试。
        /// </summary>
        internal static BoqBatchWriteCounts WriteMachineGroups(string outputRoot,
            IEnumerable<IGrouping<string, SubmissionRecord>> machineGroups,
            string template, bool allowEmptyMaterials, FileBatchRollback batch,
            BoqTitleTemplates titles, Action<int, int> reportProgress = null,
            Action beforeReplace = null)
        {
            List<IGrouping<string, SubmissionRecord>> groups = (machineGroups
                    ?? Enumerable.Empty<IGrouping<string, SubmissionRecord>>())
                .Where(group => group != null).ToList();
            BoqDeviceLabels.ValidateUnique(groups.SelectMany(group => group));
            MachineOutputPath.CheckBatch(groups.Select(group => group.Key));
            var owners = new HashSet<string>(IdentityTextNormalizer.Comparer);
            foreach (var group in groups)
            {
                if (!owners.Add(group.Key)
                    || group.Any(frame => !IdentityTextNormalizer.Equals(frame.MachineId, group.Key)))
                    throw new InvalidDataException("BOQ 机台分组重复或与图框不符：" + group.Key);
                BoqWriteScope.Check(group.ToList());
            }
            var counts = new BoqBatchWriteCounts();
            int machineDone = 0;
            foreach (IGrouping<string, SubmissionRecord> machineGroup in groups)
            {
                machineDone++;
                // 上千个机台时逐个重写工作簿很慢，必须有进度输出。
                if (groups.Count > 50
                    && (machineDone % 50 == 0 || machineDone == groups.Count))
                    reportProgress?.Invoke(machineDone, groups.Count);
                string target = BoqWorkbookWriter.BuildTargetPath(outputRoot, machineGroup.Key);
                // 长事务之后重新预检一次：用户可能在 CAD 编辑期间用 Excel 打开了目标文件。
                OutputLayout.ValidateNotLocked(new[] { target });
                bool existed = File.Exists(target);
                var progress = new BoqWorkbookWriteProgress();
                if (beforeReplace != null && batch != null)
                    progress.BeforePublish = fingerprint => batch.RecordBoqStage(target, fingerprint);
                batch?.BeginPlannedWrite(target);
                try
                {
                    BoqWorkbookWriter.WriteTracked(target, template, machineGroup,
                        allowEmptyMaterials, progress, beforeReplace, null, titles);
                    batch?.MarkWritten(target, progress.WrittenFingerprint);
                }
                catch (BoqExternalModificationException)
                {
                    batch?.CancelWrite(target);
                    throw;
                }
                catch
                {
                    if (progress.State == BoqWorkbookWriteState.Replaced)
                        batch?.MarkWritten(target, progress.WrittenFingerprint);
                    else
                        batch?.CancelWrite(target);
                    throw;
                }
                counts.Added += machineGroup.Count();
                if (existed) counts.Replaced++;
            }
            return counts;
        }

        /// <summary>BOQ 逐机台写入的进度提示（大批量 U1U 时避免误以为卡死）。</summary>
        private static void ReportBoqProgress(CadContext ctx, int done, int total)
        {
            try
            {
                ctx.Write("\n[BOQ] 清单输出 " + done + "/" + total + " 个机台…");
                ctx.Ed.UpdateScreen();
            }
            catch (System.Exception ex)
            {
                Log.Warn("BOQ 进度提示失败: " + ex.Message);
            }
        }

        private static List<SubmissionRecord> ReadRecords(CadContext ctx,
            Transaction transaction, IEnumerable<ObjectId[]> sourceGroups,
            bool inferLegacySocketPanels)
        {
            var records = new List<SubmissionRecord>();
            Action<Transaction> read = current =>
            {
                var definitions = new CadBlockDefinitionReader(current);
                int index = 0;
                foreach (ObjectId[] ids in sourceGroups ?? Enumerable.Empty<ObjectId[]>())
                {
                    index++;
                    if (ids == null || ids.Length == 0) continue;
                    SubmissionRecord record = FrameIdentityReader.Read(ctx, current, ids,
                        inferLegacySocketPanels, definitions);
                    if (string.IsNullOrWhiteSpace(record.MachineId)
                        || string.IsNullOrWhiteSpace(record.DeviceName))
                        throw new InvalidDataException("第 " + index
                            + " 个图框缺少机台编号或设备名称，Excel 未更新。");
                    records.Add(record);
                }
            };
            if (transaction != null)
            {
                read(transaction);
                return records;
            }

            using (Transaction readTransaction = ctx.Db.TransactionManager.StartTransaction())
            {
                read(readTransaction);
                readTransaction.Commit();
            }
            return records;
        }
    }

#pragma warning restore 618
}
