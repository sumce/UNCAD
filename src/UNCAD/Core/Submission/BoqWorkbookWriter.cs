using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using UNCAD.Core.Excel;
using UNCAD.Core.Fill;
using UNCAD.Core.IO;
using UNCAD.Core.Text;
using NPOI.SS.UserModel;
using NPOI.XSSF.UserModel;

namespace UNCAD.Core.Submission
{
    internal sealed class BoqExternalModificationException : IOException
    {
        public BoqExternalModificationException(string message) : base(message) { }
        public BoqExternalModificationException(string message, Exception innerException)
            : base(message, innerException) { }
    }

    internal sealed class BoqWorkbookRevision
    {
        public BoqWorkbookRevision(string fullPath, bool exists, byte[] fingerprint)
        {
            FullPath = fullPath;
            Exists = exists;
            Fingerprint = fingerprint;
        }

        public string FullPath { get; }
        public bool Exists { get; }
        public byte[] Fingerprint { get; }
    }

    internal enum BoqWorkbookWriteState
    {
        Untouched,
        Replaced,
        Restored
    }

    /// <summary>Reports whether a failed BOQ write still needs batch-level recovery.</summary>
    internal sealed class BoqWorkbookWriteProgress
    {
        internal Action<byte[]> BeforePublish { get; set; }
        public BoqWorkbookWriteState State { get; private set; }
        public byte[] WrittenFingerprint { get; private set; }

        internal void MarkReplaced(byte[] fingerprint)
        {
            State = BoqWorkbookWriteState.Replaced;
            WrittenFingerprint = fingerprint;
        }

        internal void MarkRestored()
        {
            State = BoqWorkbookWriteState.Restored;
            WrittenFingerprint = null;
        }
    }

    /// <summary>将已绘制清单写入固定 BOQ 模板，每个项目编码只更新工程量列。</summary>
    public static class BoqWorkbookWriter
    {
        public const string SheetName = "Sheet1";
        public const string OutputPrefix = "[BOQ]";
        private const int FirstDeviceColumn = 11;
        private const int PanelNoteColumn = 12; // 官方模板 M 列
        private const int DeviceHeaderGroupRow = 3;
        private const int DeviceHeaderNamesRow = 4;
        public const string TemplateFileName = "BOQ模板.xlsx";
        private static readonly Regex ItemCodePattern = new Regex(
            @"^\d+\.\d+$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        public static string ResolveTemplatePath()
        {
            string assemblyPath = typeof(BoqWorkbookWriter).Assembly.Location;
            return ResolveTemplatePath(Path.GetDirectoryName(assemblyPath));
        }

        public static string ResolveTemplatePath(string pluginDirectory)
        {
            if (string.IsNullOrWhiteSpace(pluginDirectory))
                throw new DirectoryNotFoundException("无法确定 UNCAD 插件目录，不能定位 BOQ 模板。");
            string directory = Path.GetFullPath(pluginDirectory);
            string[] candidates =
            {
                Path.Combine(directory, "BOQ_Template.xlsx"),
                Path.Combine(directory, TemplateFileName)
            };
            string path = candidates.FirstOrDefault(File.Exists);
            if (string.IsNullOrWhiteSpace(path))
                throw new FileNotFoundException(
                    "找不到固定 BOQ 模板。已搜索插件目录：" + directory
                    + "。请确认其中存在 BOQ_Template.xlsx 或 BOQ模板.xlsx。",
                    candidates[0]);
            return Path.GetFullPath(path);
        }

        public static string BuildFileName(string machineId)
        {
            string value = MachineOutputPath.Key(machineId);
            return OutputPrefix + value + ".xlsx";
        }

        public static string BuildTargetPath(string outputRoot, string machineId)
        {
            string path = ComposeTargetPath(outputRoot, machineId);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            return path;
        }

        /// <summary>
        /// 解析唯一现有路径、不建目录。给"预期文件集"用（批次备份与指纹快照）：
        /// 预期路径未必真的会被写入，提前建目录会在客户输出目录里留下空的机台文件夹。
        /// </summary>
        public static string ComposeTargetPath(string outputRoot, string machineId)
        {
            if (string.IsNullOrWhiteSpace(outputRoot))
                throw new ArgumentException("BOQ 输出文件夹不能为空。", nameof(outputRoot));
            string folder = OutputLayout.ResolveMachineDirectory(outputRoot, machineId);
            return OutputLayout.CombineChild(folder, MachineOutputPath.WorkbookName(folder, machineId));
        }

        /// <summary>
        /// 解析路径、不建目录的批量版本（#34 失败点名/批次保护共用的预期文件集）：
        /// 机台 ID 去空白、按规范化键去重后逐个生成目标路径。
        /// </summary>
        public static IReadOnlyList<string> ComposeTargetPaths(string outputRoot,
            IEnumerable<string> machineIds)
        {
            var ids = (machineIds ?? Enumerable.Empty<string>()).ToList();
            MachineOutputPath.CheckBatch(ids);
            return ids.Distinct(IdentityTextNormalizer.Comparer)
                .Select(id => ComposeTargetPath(outputRoot, id)).ToList();
        }

        public static void ValidateTargetForUpdate(string targetPath, string templatePath)
        {
            if (string.IsNullOrWhiteSpace(targetPath))
                throw new ArgumentException("BOQ 输出文件路径为空。", nameof(targetPath));
            if (!File.Exists(targetPath) && (string.IsNullOrWhiteSpace(templatePath)
                || !File.Exists(templatePath)))
                throw new FileNotFoundException("BOQ 模板不存在。", templatePath);
            string folder = Path.GetDirectoryName(Path.GetFullPath(targetPath));
            if (string.IsNullOrWhiteSpace(folder))
                throw new DirectoryNotFoundException("BOQ 输出文件夹不存在。");
            Directory.CreateDirectory(folder);
            string probe = Path.Combine(folder, ".boq-probe-" + Guid.NewGuid().ToString("N"));
            try
            {
                using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
            }
            finally
            {
                try { if (File.Exists(probe)) File.Delete(probe); } catch { }
            }
            IWorkbook workbook = Load(targetPath, templatePath);
            try
            {
                if (File.Exists(targetPath))
                    BoqDataSheet.ValidateOwner(workbook.GetSheet(BoqDataSheet.SheetName),
                        Path.GetFileName(folder), targetPath);
            }
            finally { workbook.Close(); }
        }

        internal static BoqWorkbookRevision CaptureRevision(string targetPath)
        {
            string fullPath = Path.GetFullPath(targetPath);
            bool exists = File.Exists(fullPath);
            return new BoqWorkbookRevision(fullPath, exists,
                exists ? ComputeFingerprint(fullPath) : null);
        }

        internal static void ValidateRevision(BoqWorkbookRevision revision,
            string phase = "确认期间")
        {
            if (revision == null) throw new ArgumentNullException(nameof(revision));
            MachineOutputPath.ValidateDestination(revision.FullPath);
            bool exists = File.Exists(revision.FullPath);
            if (revision.Exists && !exists)
                throw new BoqExternalModificationException(
                    "BOQ 文件在" + phase + "被删除，图纸和清单均未修改。");
            if (!revision.Exists && exists)
                throw new BoqExternalModificationException(
                    "BOQ 文件在" + phase + "被其他程序创建，未覆盖该文件。");
            if (revision.Exists
                && !SameFingerprint(revision.Fingerprint,
                    ComputeFingerprint(revision.FullPath)))
                throw new BoqExternalModificationException(
                    "BOQ 文件在" + phase + "发生外部修改，未覆盖最新内容。");
        }

        public static void Write(string targetPath, string templatePath,
            IEnumerable<SubmissionRecord> records)
            => Write(targetPath, templatePath, records, false);

        /// <summary>
        /// Writes one machine's quantities. U1F/U1U pass allowEmptyMaterials=true so
        /// clearing a CAD table also clears the existing BOQ device column.
        /// </summary>
        public static void Write(string targetPath, string templatePath,
            IEnumerable<SubmissionRecord> records, bool allowEmptyMaterials)
            => WriteCore(targetPath, templatePath, records, allowEmptyMaterials,
                null, null, null);

        // Keeps the read/replace race deterministic in unit tests without changing public callers.
        internal static void Write(string targetPath, string templatePath,
            IEnumerable<SubmissionRecord> records, bool allowEmptyMaterials,
            Action beforeReplace)
            => WriteCore(targetPath, templatePath, records, allowEmptyMaterials,
                beforeReplace, null, null);

        internal static void Write(string targetPath, string templatePath,
            IEnumerable<SubmissionRecord> records, bool allowEmptyMaterials,
            Action beforeReplace, Action afterReplace)
            => WriteCore(targetPath, templatePath, records, allowEmptyMaterials,
                beforeReplace, afterReplace, null);

        internal static void WriteTracked(string targetPath, string templatePath,
            IEnumerable<SubmissionRecord> records, bool allowEmptyMaterials,
            BoqWorkbookWriteProgress progress, Action beforeReplace = null,
            Action afterReplace = null, UNCAD.Core.Fill.BoqTitleTemplates titles = null)
        {
            if (progress == null) throw new ArgumentNullException(nameof(progress));
            WriteCore(targetPath, templatePath, records, allowEmptyMaterials,
                beforeReplace, afterReplace, progress, titles);
        }

        private static void WriteCore(string targetPath, string templatePath,
            IEnumerable<SubmissionRecord> records, bool allowEmptyMaterials,
            Action beforeReplace, Action afterReplace, BoqWorkbookWriteProgress progress,
            UNCAD.Core.Fill.BoqTitleTemplates titles = null)
        {
            if (string.IsNullOrWhiteSpace(targetPath))
                throw new ArgumentException("BOQ 输出文件路径为空。", nameof(targetPath));
            List<SubmissionRecord> sourceRecords = (records ?? Enumerable.Empty<SubmissionRecord>())
                .Where(record => record != null).ToList();
            string[] machineIds = sourceRecords.Select(record => (record.MachineId ?? "").Trim())
                .Where(value => value.Length > 0)
                .Distinct(IdentityTextNormalizer.Comparer).ToArray();
            if (machineIds.Length > 1)
                throw new InvalidDataException("一个 BOQ 工作簿不能混入多个机台ID，本次未写入。");
            if (sourceRecords.Count == 0 || sourceRecords.Any(record => string.IsNullOrWhiteSpace(record.MachineId)))
                throw new InvalidDataException("BOQ 材料行缺少机台ID，无法归属工程量。");
            if (sourceRecords.Any(record => string.IsNullOrWhiteSpace(record.DeviceName)))
                throw new InvalidDataException("BOQ 材料行缺少设备名称，无法创建设备列。");
            if (!allowEmptyMaterials
                && !sourceRecords.Any(record => record.Materials != null
                    && record.Materials.Count > 0))
                throw new InvalidDataException("没有可写入 BOQ 的清单材料。");
            BoqDeviceLabels.ValidateUnique(sourceRecords);
            BoqWriteScope scope = BoqWriteScope.Check(sourceRecords);
            // D-057: distinct identities must never resolve to the same visible
            // column, even when the workbook snapshot is missing or ambiguous.
            var deviceGroups = sourceRecords.GroupBy(BoqDeviceLabels.ColumnKey,
                StringComparer.OrdinalIgnoreCase).ToList();
            var labels = new HashSet<string>(CircuitIdentityKey.NameComparer);
            foreach (var group in deviceGroups)
            {
                string label = BoqDeviceLabels.LabelOf(group.First());
                if (!labels.Add(label))
                    throw new InvalidDataException("BOQ 不同回路对应同一设备列：" + label
                        + "。请刷新机台数据并核对回路及上游编号，未写入清单。");
            }

            string fullPath = Path.GetFullPath(targetPath);
            string folder = Path.GetDirectoryName(fullPath);
            Directory.CreateDirectory(folder);
            string temporary = fullPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            bool existedBeforeWrite = false;
            byte[] originalFingerprint = null;
            string verificationBackup = null;
            IWorkbook workbook = null;
            IDisposable updateLock = null;
            bool replacementApplied = false;
            bool keepVerificationBackup = false;
            byte[] writtenFingerprint = null;
            try
            {
                updateLock = FileUpdateLock.Acquire(fullPath,
                    "BOQ 正在被另一个 UNCAD 用户更新，请稍后重试。");
                // Retain the actual displaced file until post-write readback succeeds.
                // Unlike a pre-read copy, it reveals an external rename at publication.
                existedBeforeWrite = File.Exists(fullPath);
                originalFingerprint = existedBeforeWrite ? ComputeFingerprint(fullPath) : null;
                verificationBackup = existedBeforeWrite
                    ? fullPath + ".uncad-verify-" + Guid.NewGuid().ToString("N") + ".bak"
                    : null;
                workbook = Load(fullPath, templatePath);
                if (existedBeforeWrite)
                    BoqDataSheet.ValidateOwner(workbook.GetSheet(BoqDataSheet.SheetName),
                        machineIds[0], fullPath);
                // D-057：清单标题三行按 U1SET 模板重写（留空的行用模板 xlsx/文件里现有的文字）。
                ApplyTitles(workbook, titles, machineIds[0], DateTime.Now,
                    Environment.UserName);
                ISheet sheet = workbook.GetSheet(SheetName) ?? workbook.GetSheetAt(0);
                Dictionary<string, int> rows = FindItemRows(sheet);
                Dictionary<string, int> deviceColumns = FindDeviceColumns(sheet);
                var expected = new Dictionary<string, Dictionary<string, decimal>>(
                    CircuitIdentityKey.NameComparer);
                // D-057：设备列按回路身份分组（有键用键，无键退回回路名）——同机台
                // 同名回路（上游编号不同）不再并成一列。列名在机台内有重名时
                // 带“（上游 X）”后缀，由 BoqDeviceLabels 在写入前补到记录上。
                var expectedKeys = new HashSet<string>(sourceRecords.Select(frame =>
                    CircuitIdentityKey.Of(frame.MachineId, frame.DeviceName, frame.UpstreamId)));
                var activeColumns = ReconcileDeviceColumns(workbook, sheet, rows, deviceColumns,
                    sourceRecords, scope, expectedKeys);
                // 无快照允许保留的模板注记列不能被下一台设备占用或写入 SUM。
                bool keepNotes = scope == null && !deviceColumns.ContainsValue(PanelNoteColumn)
                    && rows.Values.Any(row => IsTemplatePanelNote(sheet.GetRow(row)?.GetCell(PanelNoteColumn)));
                var usedColumns = new HashSet<int>();
                foreach (IGrouping<string, SubmissionRecord> deviceGroup in deviceGroups)
                {
                    SubmissionRecord lead = deviceGroup.First();
                    string deviceLabel = BoqDeviceLabels.LabelOf(lead);
                    if (deviceLabel.Length == 0)
                        throw new InvalidDataException("BOQ 设备名称不能为空，不能创建设备列。");
                    int deviceColumn = GetOrCreateDeviceColumn(sheet, deviceColumns,
                        deviceLabel, lead.DeviceName.Trim(), keepNotes);
                    // Legacy column migration can also alias two distinct labels.
                    if (!usedColumns.Add(deviceColumn))
                        throw new InvalidDataException("BOQ 不同回路对应同一设备列：" + deviceLabel
                            + "。请核对旧版清单列名，未写入清单。");
                    Dictionary<string, decimal> deviceQuantities = ReadQuantities(
                        deviceGroup, rows, allowEmptyMaterials);
                    expected.Add(deviceLabel, deviceQuantities);
                    activeColumns.Add(deviceColumn);
                    foreach (KeyValuePair<string, int> item in rows)
                        SetNumber(GetOrCreateCell(sheet.GetRow(item.Value), deviceColumn), 0m);
                    foreach (KeyValuePair<string, decimal> item in deviceQuantities)
                        SetNumber(GetOrCreateCell(sheet.GetRow(rows[item.Key]), deviceColumn), item.Value);
                }
                foreach (KeyValuePair<string, int> item in rows)
                {
                    IRow row = GetOrCreateRow(sheet, item.Value);
                    ICell totalCell = GetOrCreateCell(row, 4);
                    totalCell.SetCellFormula(SumFormula(activeColumns, item.Value + 1));
                    // NPOI only writes the formula text.  SetCellValue on a formula cell
                    // stores its pre-calculated result, so viewers that do not recalculate
                    // (including WPS preview/data_only readers) still see the real total.
                    totalCell.SetCellValue((double)ReadDeviceTotal(row, activeColumns));
                }
                // DATA 工作表：一行一个回路（电缆/软管/桥架/线管/轴位/更新时间）。
                // 与 BOQ 设备列相同的更新语义：按「机台ID+回路」定位，有则更新、无则追加。
                BoqDataSheet.Write(workbook, sourceRecords, DateTime.Now);
                if (activeColumns.Count != expectedKeys.Count)
                    throw new InvalidDataException("BOQ 有无法核对的设备列。请刷新台账并核对历史清单。");
                VerifyDataIdentities(workbook, machineIds[0], expectedKeys);
                ((XSSFWorkbook)workbook).SetForceFormulaRecalculation(true);
                XlsxSheetDimensions.Update(workbook);

                using (var stream = new FileStream(temporary, FileMode.CreateNew,
                    FileAccess.Write, FileShare.None))
                    workbook.Write(stream);
                workbook.Close();
                workbook = null;
                beforeReplace?.Invoke();
                MachineOutputPath.ValidateDestination(fullPath, machineIds[0]);
                if (existedBeforeWrite)
                {
                    if (!File.Exists(fullPath))
                        throw new BoqExternalModificationException(
                            "BOQ 文件在读取期间被删除，未覆盖原文件。");
                    if (!SameFingerprint(originalFingerprint, ComputeFingerprint(fullPath)))
                        throw new BoqExternalModificationException(
                            "BOQ 文件在读取期间发生外部修改，未覆盖最新内容。");
                }
                else if (File.Exists(fullPath))
                {
                    throw new BoqExternalModificationException(
                        "BOQ 文件在写入期间被其他程序创建，未覆盖该文件。");
                }
                // Fingerprint our staged bytes, never adopt an external edit made immediately
                // after publication as our own write (including at batch handoff).
                writtenFingerprint = ComputeFingerprint(temporary);
                progress?.BeforePublish?.Invoke(writtenFingerprint);
                Replace(fullPath, temporary, originalFingerprint, verificationBackup);
                replacementApplied = true;
                temporary = null;
                progress?.MarkReplaced(writtenFingerprint);
                afterReplace?.Invoke();
                // 写后回读硬对账:逐设备列核对非零工程量与内存聚合一致,
                // 不一致(写入失败/外部改动)立即报错并回滚整个批次。
                VerifyWrittenWorkbook(fullPath, templatePath, expected, machineIds[0], expectedKeys,
                    rows, activeColumns);
                if (!File.Exists(fullPath)
                    || !SameFingerprint(writtenFingerprint, ComputeFingerprint(fullPath)))
                    throw new BoqExternalModificationException(
                        "BOQ 文件在写后校验期间发生外部修改，未覆盖最新内容。");
            }
            catch (Exception error)
            {
                if (!replacementApplied)
                {
                    // ReplaceFile can fail after moving a file. Do not erase any backup
                    // left by the OS, including a displaced external revision.
                    if (verificationBackup != null && File.Exists(verificationBackup))
                    {
                        keepVerificationBackup = true;
                        throw new BoqExternalModificationException(
                            "BOQ 替换未正常完成，已保留备份，请核对目标文件：" + verificationBackup, error);
                    }
                    throw;
                }
                if (replacementApplied)
                {
                    try
                    {
                        if (!File.Exists(fullPath)
                            || !SameFingerprint(writtenFingerprint,
                                ComputeFingerprint(fullPath)))
                            throw new BoqExternalModificationException(
                                "BOQ 文件在写后校验期间发生外部修改，未使用旧备份覆盖最新版。");
                        if (existedBeforeWrite)
                        {
                            if (!File.Exists(verificationBackup))
                                throw new FileNotFoundException(
                                    "BOQ 写后校验失败且恢复备份已丢失。", verificationBackup);
                            // Restore from a staged copy; never truncate the published file
                            // in place. Keep the original backup until recovery succeeds.
                            string restore = fullPath + ".uncad-restore-" + Guid.NewGuid().ToString("N") + ".tmp";
                            string displaced = restore + ".bak";
                            try
                            {
                                File.Copy(verificationBackup, restore, false);
                                Replace(fullPath, restore, writtenFingerprint, displaced);
                                FileCleanup.TryDelete(displaced);
                            }
                            finally { FileCleanup.TryDelete(restore); }
                        }
                        else if (!existedBeforeWrite && File.Exists(fullPath))
                            File.Delete(fullPath);
                        progress?.MarkRestored();
                    }
                    catch (BoqExternalModificationException conflict)
                    {
                        keepVerificationBackup = true;
                        throw new BoqExternalModificationException(
                            "BOQ 写后校验失败，且文件已被外部修改；已保留外部最新版。"
                            + (verificationBackup == null ? "" : " 原版备份：" + verificationBackup)
                            + " " + conflict.Message, new AggregateException(error, conflict));
                    }
                    catch (Exception restoreError)
                    {
                        keepVerificationBackup = true;
                        throw new AggregateException(
                            "BOQ 写入校验失败且原文件恢复失败。"
                            + (verificationBackup == null ? "" : " 原版备份：" + verificationBackup),
                            error, restoreError);
                    }
                }
                throw;
            }
            finally
            {
                try { workbook?.Close(); }
                finally
                {
                    try
                    {
                        FileCleanup.TryDelete(temporary);
                        if (!keepVerificationBackup) FileCleanup.TryDelete(verificationBackup);
                    }
                    finally { updateLock?.Dispose(); }
                }
            }
        }

        private static void VerifyDataIdentities(IWorkbook workbook, string machine,
            HashSet<string> expectedKeys)
        {
            var keys = BoqDataSheet.History(workbook.GetSheet(BoqDataSheet.SheetName), machine)
                .Select(record => record.CircuitKey).ToList();
            if (keys.Count != expectedKeys.Count || !expectedKeys.SetEquals(keys))
                throw new InvalidDataException("BOQ 设备列与 DATA 回路身份不一致：" + machine
                    + "。请核对回路、上游及历史清单。");
        }

        /// <summary>写后回读:重新打开目标文件,逐设备列核对每个项目编码的工程量。</summary>
        private static void VerifyWrittenWorkbook(string fullPath, string templatePath,
            Dictionary<string, Dictionary<string, decimal>> expected, string machine,
            HashSet<string> expectedKeys, Dictionary<string, int> expectedRows,
            HashSet<int> activeColumns)
        {
            IWorkbook workbook = Load(fullPath, templatePath);
            try
            {
                BoqDataSheet.ValidateOwner(workbook.GetSheet(BoqDataSheet.SheetName), machine, fullPath);
                VerifyDataIdentities(workbook, machine, expectedKeys);
                MachineOutputPath.ValidateDestination(fullPath, machine);
                ISheet sheet = workbook.GetSheet(SheetName) ?? workbook.GetSheetAt(0);
                Dictionary<string, int> rows = FindItemRows(sheet);
                if (rows.Count != expectedRows.Count || expectedRows.Any(item =>
                    !rows.TryGetValue(item.Key, out int index) || index != item.Value))
                    throw new InvalidDataException("BOQ 写后校验失败：项目编码或明细行位置已变化。");
                foreach (int index in rows.Values)
                {
                    IRow row = sheet.GetRow(index);
                    ICell total = row.GetCell(4);
                    if (total?.CellType != CellType.Formula
                        || total.CellFormula != SumFormula(activeColumns, index + 1)
                        || total.CachedFormulaResultType != CellType.Numeric
                        || Math.Abs((decimal)total.NumericCellValue - ReadDeviceTotal(row, activeColumns)) > 0.000001m)
                        throw new InvalidDataException("BOQ 写后校验失败：E" + (index + 1)
                            + " 工程量合计公式或缓存与设备列不一致。");
                }
                Dictionary<string, int> deviceColumns = FindDeviceColumns(sheet);
                foreach (KeyValuePair<string, Dictionary<string, decimal>> device in expected)
                {
                    if (!deviceColumns.TryGetValue(device.Key, out int column))
                        throw new InvalidDataException(
                            "BOQ 写后校验失败：设备列不存在 " + device.Key);
                    foreach (KeyValuePair<string, int> item in rows)
                    {
                        decimal expectedValue = device.Value.TryGetValue(item.Key,
                            out decimal quantity) ? quantity : 0m;
                        decimal actualValue = ReadNumeric(sheet.GetRow(item.Value)
                            ?.GetCell(column));
                        if (Math.Abs(actualValue - expectedValue) > 0.000001m)
                            throw new InvalidDataException(
                                "BOQ 写后校验失败：文件与图框内容不一致。设备 "
                                + device.Key + "，项目编码 " + item.Key
                                + "，期望 " + expectedValue + "，实际 " + actualValue
                                + "。导出已回滚。");
                    }
                }
            }
            finally
            {
                workbook.Close();
            }
        }

        private static decimal ReadNumeric(ICell cell)
        {
            if (cell == null) return 0m;
            if (cell.CellType == CellType.Numeric) return (decimal)cell.NumericCellValue;
            if (cell.CellType == CellType.String
                && TryParseQuantity(cell.StringCellValue, out decimal parsed)) return parsed;
            return 0m;
        }

        /// <summary>
        /// D-057：把标题模板写进 A1/A2/A3。模板为 null 或三行全空时不动——清单
        /// 文件里现有的标题（模板 xlsx 的默认文字，或用户手改过的）原样保留。
        /// </summary>
        private static void ApplyTitles(IWorkbook workbook,
            UNCAD.Core.Fill.BoqTitleTemplates titles, string machineId, DateTime now,
            string user)
        {
            if (titles == null || !titles.IsSet) return;
            ISheet sheet = workbook.GetSheet(SheetName) ?? workbook.GetSheetAt(0);
            for (int line = 0; line < titles.Lines.Count; line++)
            {
                if (titles.Lines[line].Length == 0) continue;
                string text = titles.Render(line, machineId, now, user);
                IRow row = sheet.GetRow(line) ?? sheet.CreateRow(line);
                ICell cell = row.GetCell(0) ?? row.CreateCell(0);
                cell.SetCellValue(text);
            }
        }

        private static IWorkbook Load(string targetPath, string templatePath)
        {
            string source = File.Exists(targetPath) ? targetPath : templatePath;
            if (string.IsNullOrWhiteSpace(source) || !File.Exists(source))
                throw new FileNotFoundException("BOQ 模板不存在。", source);
            using (var stream = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read))
                return new XSSFWorkbook(stream);
        }

        // 完整、强制部分提交只计算本批。增量还允许同一快照内、可由 DATA
        // 一一确认的未选回路。没有归属证据的手工列不改写，也不进入交付合计。
        private static HashSet<int> ReconcileDeviceColumns(IWorkbook workbook, ISheet sheet,
            Dictionary<string, int> items, Dictionary<string, int> columns,
            IReadOnlyList<SubmissionRecord> frames, BoqWriteScope scope, HashSet<string> expectedKeys)
        {
            if (scope == null)
                return WithoutSnapshot(workbook, sheet, items, columns, frames, expectedKeys);
            var selected = new HashSet<string>(expectedKeys);
            var selectedLabels = new HashSet<string>(frames.Select(BoqDeviceLabels.LabelOf),
                CircuitIdentityKey.NameComparer);
            var history = BoqDataSheet.History(workbook.GetSheet(BoqDataSheet.SheetName),
                scope.MachineId).ToList();
            scope.ValidateIncrementalHistory(history, selected, columns);
            var owned = new HashSet<string>(CircuitIdentityKey.NameComparer);
            var retained = new HashSet<int>();
            IRow header = sheet.GetRow(DeviceHeaderNamesRow);
            foreach (var group in history.GroupBy(record => record.DeviceName,
                CircuitIdentityKey.NameComparer))
            {
                owned.Add(group.Key);
                foreach (SubmissionRecord old in group)
                {
                    string qualified = BoqWriteScope.Qualified(old.DeviceName, old.UpstreamId);
                    owned.Add(qualified);
                    if (scope.Mode != BoqWriteMode.Incremental || selected.Contains(old.CircuitKey)
                        || !scope.TryGetLabel(old.CircuitKey, out string current)) continue;
                    // 名称由唯一变成同名（或反向）时，随同一实体改列名，不能转交给另一上游。
                    string prior = columns.ContainsKey(qualified) ? qualified : old.DeviceName;
                    if (!columns.TryGetValue(prior, out int column)
                        || (prior == old.DeviceName && group.Count() > 1)
                        || !retained.Add(column)
                        || (columns.TryGetValue(current, out int other) && other != column))
                        throw new InvalidDataException("BOQ 增量列无法唯一对应 DATA：" + current
                            + "。请核对后重新提交整机。");
                    expectedKeys.Add(old.CircuitKey);
                    columns.Remove(prior);
                    columns.Add(current, column);
                    header.GetCell(column).SetCellValue(current);
                }
            }
            foreach (string name in owned)
            {
                if (selectedLabels.Contains(name) || !columns.TryGetValue(name, out int column)
                    || retained.Contains(column)) continue;
                columns.Remove(name);
                header.RemoveCell(header.GetCell(column));
                foreach (int item in items.Values)
                {
                    IRow row = sheet.GetRow(item);
                    ICell cell = row.GetCell(column);
                    if (cell != null) row.RemoveCell(cell);
                }
            }
            return retained;
        }

        // 无快照不能证明未选上游仍在台账内。只允许核对到同一身份的原位重写，
        // 或没有历史数据的新表。旧版直接写入 API 仍支持无键、纯名称的单列更新。
        private static HashSet<int> WithoutSnapshot(IWorkbook workbook, ISheet sheet,
            Dictionary<string, int> items, Dictionary<string, int> columns,
            IReadOnlyList<SubmissionRecord> frames, HashSet<string> expectedKeys)
        {
            InvalidDataException Unverified(string name) => new InvalidDataException(
                "BOQ 缺少台账快照，无法确认是否为同一设备列：" + name
                + "。请刷新台账，核对上游及扩展列后重试。");
            var legacy = frames.All(frame => string.IsNullOrWhiteSpace(frame.CircuitKey)
                && string.IsNullOrWhiteSpace(frame.UpstreamId) && string.IsNullOrWhiteSpace(frame.Fr));
            if (!legacy)
                foreach (var frame in frames)
                    if (string.IsNullOrWhiteSpace(frame.UpstreamId)
                        || frame.CircuitKey != CircuitIdentityKey.Of(frame.MachineId, frame.DeviceName, frame.UpstreamId)
                        || frame.CircuitKey != CircuitIdentityKey.Of(frame.MachineId, frame.DeviceName, frame.Fr))
                        throw Unverified(frame.DeviceName);

            var known = new HashSet<int>();
            var retained = new HashSet<int>();
            foreach (var old in BoqDataSheet.History(workbook.GetSheet(BoqDataSheet.SheetName),
                frames[0].MachineId))
            {
                if (!columns.TryGetValue(old.DeviceName, out int column) || !known.Add(column))
                    throw Unverified(old.DeviceName);
                if (expectedKeys.Contains(old.CircuitKey)) continue;
                if (!legacy || old.UpstreamId.Length != 0) throw Unverified(old.DeviceName);
                expectedKeys.Add(old.CircuitKey);
                retained.Add(column);
            }
            if (legacy)
                foreach (var frame in frames)
                    if (columns.TryGetValue(BoqDeviceLabels.LabelOf(frame), out int column))
                        known.Add(column);
            foreach (var pair in columns)
                if (!known.Contains(pair.Value)) throw Unverified(pair.Key);
            foreach (int item in items.Values)
                foreach (var cell in sheet.GetRow(item).Cells)
                    if (cell.ColumnIndex >= FirstDeviceColumn && !known.Contains(cell.ColumnIndex)
                        && CellText(cell).Length != 0 && !IsTemplatePanelNote(cell))
                        throw Unverified(cell.Address.ToString());
            return retained;
        }

        // 已有文件更新时 templatePath 可为空。只认原装模板的插座盘注记位置，
        // 且额定电流须在内嵌清单中精确命中本行 A:D。不能用待写工作簿自证。
        private static bool IsTemplatePanelNote(ICell cell)
        {
            if (cell == null || cell.ColumnIndex != PanelNoteColumn || cell.CellType != CellType.String
                || cell.Sheet.SheetName != SheetName) return false;
            string code = cell.RowIndex == 88 ? "4.11" : cell.RowIndex == 89 ? "4.12" : null;
            if (code == null) return false;
            string text = cell.StringCellValue;
            if (!text.EndsWith("A", StringComparison.Ordinal)
                || !int.TryParse(text.Substring(0, text.Length - 1), NumberStyles.None,
                    CultureInfo.InvariantCulture, out int amps)
                || text != amps.ToString(CultureInfo.InvariantCulture) + "A") return false;

            ListItem panel = ListItemReader.EmbeddedCatalogIndex.FindOutletPanel(amps);
            bool Matches(int index, string value)
            {
                ICell field = cell.Row.GetCell(index);
                return field?.CellType == CellType.String && field.StringCellValue == value;
            }
            return panel != null && panel.Code == code && Matches(0, code)
                && Matches(1, panel.Name) && Matches(2, panel.Feature) && Matches(3, panel.Unit);
        }

        private static string SumFormula(IEnumerable<int> active, int row)
        {
            // 公式和预计算缓存使用完全相同的列集合，不跨过人工列或表头空洞。
            var ranges = active.OrderBy(column => column)
                .Select((column, index) => new { column, run = column - index })
                .GroupBy(item => item.run)
                .Select(run => ColumnName(run.First().column) + row + ":"
                    + ColumnName(run.Last().column) + row);
            return "SUM(" + string.Join(",", ranges) + ")";
        }

        private static Dictionary<string, int> FindDeviceColumns(ISheet sheet)
        {
            var result = new Dictionary<string, int>(CircuitIdentityKey.NameComparer);
            IRow header = GetOrCreateRow(sheet, DeviceHeaderNamesRow);
            int lastCell = Math.Max(FirstDeviceColumn, (int)header.LastCellNum);
            for (int column = FirstDeviceColumn; column < lastCell; column++)
            {
                string device = CellText(header.GetCell(column));
                if (device.Length == 0) continue;
                if (result.ContainsKey(device))
                    throw new InvalidDataException("BOQ 模板存在重复设备列：" + device);
                result[device] = column;
            }
            return result;
        }

        /// <summary>
        /// legacyName（可空）：列名带上游后缀时传回路名——旧版把同名回路并进了
        /// 以回路名命名的列（数量相加）。第一条带上游的回路接管那一列：改列名，
        /// 数量随后按本回路清零重写；第二条同名回路另起一列。
        /// </summary>
        private static int GetOrCreateDeviceColumn(ISheet sheet,
            Dictionary<string, int> deviceColumns, string deviceName, string legacyName, bool keepNotes)
        {
            if (deviceColumns.TryGetValue(deviceName, out int existing)) return existing;
            if (!string.IsNullOrEmpty(legacyName)
                && deviceColumns.TryGetValue(legacyName, out int legacyColumn))
            {
                GetOrCreateRow(sheet, DeviceHeaderNamesRow).GetCell(legacyColumn)
                    .SetCellValue(deviceName);
                deviceColumns.Remove(legacyName);
                deviceColumns[deviceName] = legacyColumn;
                return legacyColumn;
            }
            int column = FirstDeviceColumn;
            while (deviceColumns.ContainsValue(column) || (keepNotes && column == PanelNoteColumn)) column++;
            IRow groupHeader = GetOrCreateRow(sheet, DeviceHeaderGroupRow);
            IRow namesHeader = GetOrCreateRow(sheet, DeviceHeaderNamesRow);
            ICell groupCell = groupHeader.GetCell(column) ?? groupHeader.CreateCell(column);
            ICell nameCell = namesHeader.GetCell(column) ?? namesHeader.CreateCell(column);
            ICell groupStyle = groupHeader.GetCell(10);
            ICell nameStyle = namesHeader.GetCell(10);
            if (groupStyle != null) groupCell.CellStyle = groupStyle.CellStyle;
            if (nameStyle != null) nameCell.CellStyle = nameStyle.CellStyle;
            nameCell.SetCellValue(deviceName);
            groupCell.SetCellValue("各设备工程量");
            sheet.SetColumnWidth(column, Math.Max((int)sheet.GetColumnWidth(10), 18 * 256));
            deviceColumns[deviceName] = column;
            int lastColumn = deviceColumns.Values.Max();
            for (int mergeIndex = sheet.NumMergedRegions - 1; mergeIndex >= 0; mergeIndex--)
            {
                NPOI.SS.Util.CellRangeAddress range = sheet.GetMergedRegion(mergeIndex);
                if (range.FirstRow == DeviceHeaderGroupRow
                    && range.LastRow == DeviceHeaderGroupRow
                    && range.FirstColumn >= FirstDeviceColumn)
                    sheet.RemoveMergedRegion(mergeIndex);
            }
            if (lastColumn > FirstDeviceColumn)
                sheet.AddMergedRegion(new NPOI.SS.Util.CellRangeAddress(
                    DeviceHeaderGroupRow, DeviceHeaderGroupRow,
                    FirstDeviceColumn, lastColumn));
            return column;
        }

        private static Dictionary<string, decimal> ReadQuantities(
            IEnumerable<SubmissionRecord> records, Dictionary<string, int> rows,
            bool allowEmptyMaterials)
        {
            var quantities = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
            foreach (SubmissionRecord record in records)
            {
                foreach (SubmissionMaterial material in record.Materials
                    ?? new List<SubmissionMaterial>())
                {
                    // Legacy CAD tables sometimes store the fixed code in NO. and leave
                    // 项次编码 empty. Prefer the explicit code, but fall back on a
                    // non-empty number rather than rejecting an otherwise valid row.
                    string code = (material.Code ?? "").Trim();
                    if (code.Length == 0) code = (material.Number ?? "").Trim();
                    if (code.Length == 0)
                        throw new InvalidDataException("BOQ 材料缺少项目编码，不能猜测固定清单项目。");
                    if (!rows.ContainsKey(code))
                        throw new InvalidDataException("固定 BOQ 模板不存在项目编码：" + code);
                    if (!TryParseQuantity(material.Quantity, out decimal quantity))
                        throw new InvalidDataException("BOQ 项目 " + code + " 的工程量不是有效数字："
                            + (material.Quantity ?? ""));
                    if (quantity < 0m)
                        throw new InvalidDataException("BOQ 项目 " + code
                            + " 的工程量不能为负数：" + material.Quantity
                            + "。请先在图框清单中改正数量。");
                    quantities[code] = quantities.TryGetValue(code, out decimal old)
                        ? old + quantity : quantity;
                }
            }
            if (quantities.Count == 0 && !allowEmptyMaterials)
                throw new InvalidDataException("设备没有可写入 BOQ 的清单材料。");
            return quantities;
        }

        private static IRow GetOrCreateRow(ISheet sheet, int rowIndex)
            => sheet.GetRow(rowIndex) ?? sheet.CreateRow(rowIndex);

        private static ICell GetOrCreateCell(IRow row, int column)
            => row.GetCell(column) ?? row.CreateCell(column);

        private static decimal ReadDeviceTotal(IRow row, IEnumerable<int> columns)
        {
            decimal total = 0m;
            foreach (int column in columns ?? Enumerable.Empty<int>())
            {
                ICell cell = row?.GetCell(column);
                if (cell == null) continue;
                if (cell.CellType == CellType.Numeric)
                {
                    total += (decimal)cell.NumericCellValue;
                    continue;
                }
                // Device columns are normally numeric, but retain cached numeric values if
                // a workbook was edited by another spreadsheet application.
                if (cell.CellType == CellType.Formula
                    && cell.CachedFormulaResultType == CellType.Numeric)
                    total += (decimal)cell.NumericCellValue;
            }
            return total;
        }

        private static string ColumnName(int column)
        {
            string result = "";
            int value = column + 1;
            while (value > 0)
            {
                int remainder = (value - 1) % 26;
                result = (char)('A' + remainder) + result;
                value = (value - 1) / 26;
            }
            return result;
        }

        private static Dictionary<string, int> FindItemRows(ISheet sheet)
        {
            var result = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int rowIndex = 0; rowIndex <= sheet.LastRowNum; rowIndex++)
            {
                IRow row = sheet.GetRow(rowIndex);
                if (row == null) continue;
                ICell field = row.GetCell(0);
                string code = CellText(field);
                if (field?.CellType == CellType.Formula || !ItemCodePattern.IsMatch(code)
                    || ListItemReader.EmbeddedCatalogIndex.FindByCode(code) == null)
                {
                    // 不依赖本批材料或已建索引。撤回的项目也可能留有设备量或合计缓存。
                    if (!IsNonItemRow(row, code))
                        throw new InvalidDataException("BOQ " + sheet.SheetName + "!A" + (rowIndex + 1)
                            + " 项目编码缺失或无效，无法核对工程量。请按固定清单核实并修复原表后重试。");
                    continue;
                }
                if (result.ContainsKey(code))
                    throw new InvalidDataException("BOQ 模板存在重复项目编码：" + code);
                result[code] = rowIndex;
            }
            if (result.Count == 0)
                throw new InvalidDataException("BOQ 模板没有找到项目编码明细行。");
            return result;
        }

        private static bool IsNonItemRow(IRow row, string code)
        {
            bool HasValue(ICell cell) => cell != null && cell.CellType != CellType.Blank
                && (cell.CellType != CellType.String || !string.IsNullOrWhiteSpace(cell.StringCellValue));

            // 仅表头允许设备列标题。无编码时连无标题的设备列也要检查，不能把零、
            // 数字文本、无缓存的公式或失去明细依据的模板注记当作空白。
            bool header = row.RowNum == DeviceHeaderGroupRow || row.RowNum == DeviceHeaderNamesRow;
            if (row.Cells.Any(cell => cell.ColumnIndex >= FirstDeviceColumn && HasValue(cell)
                && !(header && cell.CellType == CellType.String))) return false;
            ICell total = row.GetCell(4);
            if (header) return !HasValue(total)
                || (total.CellType == CellType.String && CellText(total) == "工程量");
            string name = CellText(row.GetCell(1));
            if (HasValue(row.GetCell(3)) || (name.Length > 0 && HasValue(row.GetCell(2))))
                return false;
            if (!HasValue(total)) return true;

            // 分类标题可以带零占位，或落在上一条已核验小计的 E 列数组区域内。
            if (name.Length > 0 && int.TryParse(code, NumberStyles.None,
                CultureInfo.InvariantCulture, out int group) && group > 0)
            {
                if (total.CellType == CellType.Numeric) return total.NumericCellValue == 0;
                if (!total.IsPartOfArrayFormulaGroup) return false;
                var area = total.ArrayFormulaRange;
                IRow anchor = row.Sheet.GetRow(area.FirstRow);
                return area.FirstColumn == 4 && area.LastColumn == 4 && area.FirstRow < row.RowNum
                    && CellText(anchor?.GetCell(0)).Length == 0 && CellText(anchor?.GetCell(1)) == "小计";
            }
            // 小计只汇总上方 E 列，绝不能把指向设备列的公式当成小计。
            if (code.Length != 0 || name != "小计" || total.CellType != CellType.Formula) return false;
            string range = total.CellFormula;
            if (range.StartsWith("SUM(", StringComparison.OrdinalIgnoreCase) && range.EndsWith(")"))
                range = range.Substring(4, range.Length - 5);
            Match match = Regex.Match(range, @"^E([0-9]+):E([0-9]+)$", RegexOptions.IgnoreCase);
            return match.Success && int.TryParse(match.Groups[1].Value, out int first)
                && int.TryParse(match.Groups[2].Value, out int last)
                && first > 0 && first <= last && last <= row.RowNum;
        }

        private static bool TryParseQuantity(string value, out decimal quantity)
        {
            string text = (value ?? "").Trim();
            return decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out quantity)
                || decimal.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out quantity);
        }

        private static void SetNumber(ICell cell, decimal value)
        {
            if (cell == null) return;
            // 这里只写本次选中设备的固定项目数量。不能只改旧公式的缓存值。
            if (cell.CellType == CellType.Formula) cell.SetCellFormula(null);
            cell.SetCellValue((double)value);
        }

        private static string CellText(ICell cell)
            => cell == null ? "" : (cell.ToString() ?? "").Trim();

        private static byte[] ComputeFingerprint(string path)
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete))
            using (SHA256 sha256 = SHA256.Create())
                return sha256.ComputeHash(stream);
        }

        private static bool SameFingerprint(byte[] left, byte[] right)
        {
            if (left == null || right == null || left.Length != right.Length) return false;
            for (int index = 0; index < left.Length; index++)
                if (left[index] != right[index]) return false;
            return true;
        }

        // Exposed internally for deterministic file-level regression tests.
        internal static void Replace(string target, string temporary,
            byte[] expectedFingerprint, string backup)
        {
            if (expectedFingerprint == null)
            {
                // No File.Exists -> overwrite branch: File.Move on .NET Framework
                // fails if another program creates the destination before the move.
                try { AtomicFileWriter.PublishNew(target, temporary); }
                catch (IOException ex) when (File.Exists(target))
                {
                    throw new BoqExternalModificationException(
                        "BOQ 文件在替换期间被其他程序创建，未覆盖该文件。", ex);
                }
                return;
            }

            if (!File.Exists(target))
                throw new BoqExternalModificationException(
                    "BOQ 文件在替换期间被删除，未覆盖原文件。");

            // Deny in-place writes from other processes from final fingerprint check
            // through ReplaceFile. Delete sharing is needed for Windows atomic replace;
            // an uncooperative rename can still race, so check the actual displaced file.
            using (var guard = new FileStream(target, FileMode.Open, FileAccess.Read,
                FileShare.Read | FileShare.Delete))
            using (SHA256 sha = SHA256.Create())
            {
                if (!SameFingerprint(expectedFingerprint, sha.ComputeHash(guard)))
                    throw new BoqExternalModificationException(
                        "BOQ 文件在替换期间发生外部修改，未覆盖最新内容。");
                AtomicFileWriter.ReplaceExisting(target, temporary, backup);
            }

            try
            {
                if (SameFingerprint(expectedFingerprint, ComputeFingerprint(backup))) return;
            }
            catch (Exception ex)
            {
                throw new BoqExternalModificationException(
                    "BOQ 无法核实实际被替换的版本，已保留备份，请核对：" + backup, ex);
            }
            // No atomic compare-and-swap by content exists for non-cooperating writers.
            // Retain the displaced external version instead of silently deleting it or
            // performing a second unchecked overwrite during automatic rollback.
            throw new BoqExternalModificationException(
                "BOQ 替换时发生外部修改，实际被替换版本已保留，请核对恢复：" + backup);
        }

    }
}
