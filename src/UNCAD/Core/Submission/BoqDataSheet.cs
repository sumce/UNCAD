using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using NPOI.SS.UserModel;
using UNCAD.Core.Fill;
using UNCAD.Core.Text;

namespace UNCAD.Core.Submission
{
    /// <summary>
    /// BOQ 工作簿里的 DATA 工作表：一行一个回路（= 一个图框/设备），记录电缆、软管、
    /// 桥架、线管、上下游轴位与更新时间，便于按回路追溯数据来源。
    ///
    /// 更新语义与 BOQ 设备列保持一致：按「机台ID + 回路名 + 上游编号」定位——
    /// 有则更新、无则追加，同机台其它回路的行保留不动。因此重复执行 U1F/U1U
    /// 只刷新那一行，不会累积重复行。
    ///
    /// D-057：行键加上游编号。旧版只按「机台ID + 回路名」，同机台同名回路
    /// （上游编号不同）互相覆盖、只留最后一行。旧工作簿里没有上游编号的行
    /// （该回路名在表里只有一行）首次遇到带上游的记录时沿用并补上上游编号。
    /// </summary>
    internal static class BoqDataSheet
    {
        public const string SheetName = "DATA";

        private const int HeaderRowIndex = 0;
        private const int ColumnCount = 17;
        private const int UpdatedAtIndex = 0;
        private const int MachineIdIndex = 1;
        private const int DeviceNameIndex = 2;
        private const int PanelTypeIndex = 3;
        private const int CableIndex = 4;
        private const int CableMetersIndex = 5;
        private const int DiameterIndex = 6;
        private const int FlexibleMetersIndex = 7;
        private const int BridgeInfoIndex = 8;
        private const int BridgeMetersIndex = 9;
        private const int ConduitInfoIndex = 10;
        private const int ConduitMetersIndex = 11;
        private const int UpstreamAxisIndex = 12;
        private const int DownstreamAxisIndex = 13;
        private const int MaterialCountIndex = 14;
        /// <summary>D-057：上游编号（追加在末尾，老工作簿的列位不变）。</summary>
        internal const int UpstreamIdIndex = 15;
        /// <summary>表格可选列 U_电缆长度（领线长度，m），追加在末尾供参考。</summary>
        internal const int ReferenceCableMetersIndex = 16;

        internal static readonly string[] Headers =
        {
            "更新时间", "机台ID", "回路", "盘类型",
            "电缆型号", "电缆长度(m)",
            "软管管径", "软管长度(m)",
            "桥架信息", "桥架长度(m)",
            "线管信息", "线管长度(m)",
            "上游轴位", "下游轴位", "材料行数",
            "上游编号", "领线长度(m)"
        };

        /// <summary>表里现有行的索引：完整行键 → 行号；机台+回路名 → 行数。</summary>
        private sealed class SheetIndex
        {
            public Dictionary<string, int> Rows =
                new Dictionary<string, int>(IdentityTextNormalizer.Comparer);

            public Dictionary<string, int> NameCounts =
                new Dictionary<string, int>(IdentityTextNormalizer.Comparer);
        }

        // 先验证归属，再按本机过滤历史。右侧手工注释不能单独构成一条 DATA 记录。
        internal static void ValidateOwner(ISheet sheet, string machine, string path)
        {
            bool identified = false;
            if (sheet != null)
            {
                foreach (IRow row in sheet)
                {
                    if (!row.Cells.Any(c => c.ColumnIndex < ColumnCount
                        && (c.CellType == CellType.Formula || CellText(c).Length != 0))) continue;
                    if (row.RowNum == HeaderRowIndex)
                    {
                        if (CellText(row.GetCell(MachineIdIndex)) != Headers[MachineIdIndex]
                            || row.GetCell(MachineIdIndex).CellType == CellType.Formula)
                            throw new InvalidDataException("BOQ 的 DATA 第 1 行已有内容但无法识别机台表头，请先核对。");
                        continue;
                    }
                    ICell id = row.GetCell(MachineIdIndex);
                    if (id == null || id.CellType == CellType.Formula
                        || !IdentityTextNormalizer.Equals(CellText(id), machine))
                        throw new InvalidDataException("BOQ 的 DATA 第 " + (row.RowNum + 1)
                            + " 行机台归属不符或缺失，预期 " + machine + "。请核对原清单。");
                    identified = true;
                }
            }
            // 历史无 DATA 的原位清单继续遵循旧版迁移规则，不能借别名认领它。
            if (!identified && MachineOutputPath.IsLegacyAlias(path, machine))
                throw new InvalidDataException("旧清单没有可核实机台的 DATA，不能按别名接管：" + path);
        }

        // 旧表的上游只从 DATA 明文读取。绝不从带括号的列标题反推身份。
        internal static IEnumerable<SubmissionRecord> History(ISheet sheet, string machine)
        {
            if (sheet == null) yield break;
            for (int i = HeaderRowIndex + 1; i <= sheet.LastRowNum; i++)
            {
                IRow row = sheet.GetRow(i);
                if (row == null || !IdentityTextNormalizer.Equals(
                    CellText(row.GetCell(MachineIdIndex)), machine)) continue;
                string name = CellText(row.GetCell(DeviceNameIndex));
                if (name.Length == 0) continue;
                string upstream = CircuitIdentityKey.UpstreamDisplay(CellText(row.GetCell(UpstreamIdIndex)));
                yield return new SubmissionRecord
                {
                    MachineId = machine, DeviceName = name, UpstreamId = upstream,
                    CircuitKey = CircuitIdentityKey.Of(machine, name, upstream)
                };
            }
        }

        private static void Reconcile(ISheet sheet, BoqWriteScope scope,
            IReadOnlyList<SubmissionRecord> source)
        {
            if (scope == null) return;
            var selected = new HashSet<string>(source.Select(frame =>
                CircuitIdentityKey.Of(frame.MachineId, frame.DeviceName, frame.UpstreamId)));
            var retained = new HashSet<string>();
            for (int i = sheet.LastRowNum; i > HeaderRowIndex; i--)
            {
                IRow row = sheet.GetRow(i);
                if (row == null || !IdentityTextNormalizer.Equals(
                    CellText(row.GetCell(MachineIdIndex)), scope.MachineId)) continue;
                string name = CellText(row.GetCell(DeviceNameIndex));
                if (name.Length == 0) continue;
                string key = CircuitIdentityKey.Of(scope.MachineId, name,
                    CellText(row.GetCell(UpstreamIdIndex)));
                if (selected.Contains(key) && retained.Add(key)) continue;
                if (!selected.Contains(key) && scope.Mode == BoqWriteMode.Incremental
                    && scope.TryGetLabel(key, out _))
                {
                    if (!retained.Add(key))
                        throw new InvalidDataException("BOQ 增量写入遇到重复 DATA 身份：" + name);
                    continue;
                }
                // 只移除 UNCAD 管理的字段，保留用户在右侧追加的注释列。
                foreach (ICell cell in row.Cells.Where(c => c.ColumnIndex < ColumnCount).ToList())
                    row.RemoveCell(cell);
                if (row.PhysicalNumberOfCells == 0) sheet.RemoveRow(row);
            }
        }

        private const string PartialNotice = "UNCAD 部分清单（仅含已画回路）";

        private static void MarkPartial(IRow header, BoqWriteScope scope)
        {
            if (scope == null) return;
            ICell notice = header.Cells.FirstOrDefault(cell => cell.ColumnIndex >= ColumnCount
                && CellText(cell) == PartialNotice);
            if (scope.Mode == BoqWriteMode.ForcedPartial && notice == null)
                SetText(header, Math.Max(ColumnCount, (int)header.LastCellNum), PartialNotice);
            if (scope.Mode == BoqWriteMode.Complete && notice != null)
                header.RemoveCell(notice);
        }

        internal static void Write(IWorkbook workbook, IEnumerable<SubmissionRecord> records,
            DateTime updatedAt)
        {
            if (workbook == null) throw new ArgumentNullException(nameof(workbook));
            List<SubmissionRecord> source = (records ?? Enumerable.Empty<SubmissionRecord>())
                .Where(record => record != null).ToList();
            if (source.Count == 0) return;

            // 本批的空上游不是可被同名回路认领的旧占位行。先检查整批，避免顺序依赖。
            foreach (var group in source.GroupBy(r => NameKey(r.MachineId, r.DeviceName)))
                if (group.Count() > 1 && group.Any(r => CircuitIdentityKey.UpstreamKey(r.UpstreamId).Length == 0))
                    throw new InvalidDataException("DATA 同名回路缺少上游：" + group.First().DeviceName
                        + "。请核实上游后再提交。");

            ISheet sheet = workbook.GetSheet(SheetName);
            bool created = sheet == null;
            if (created) sheet = workbook.CreateSheet(SheetName);
            IRow header = sheet.GetRow(HeaderRowIndex);
            bool headerMissing = header == null;
            WriteHeader(sheet);
            if (created || headerMissing) StyleNewSheet(workbook, sheet);

            BoqWriteScope scope = BoqWriteScope.Check(source);
            MarkPartial(sheet.GetRow(HeaderRowIndex), scope);
            Reconcile(sheet, scope, source);
            SheetIndex index = FindRows(sheet);
            string timestamp = updatedAt.ToString("yyyy-MM-dd HH:mm:ss",
                CultureInfo.InvariantCulture);
            foreach (SubmissionRecord record in source)
            {
                string machineId = (record.MachineId ?? "").Trim();
                string deviceName = (record.DeviceName ?? "").Trim();
                if (deviceName.Length == 0) continue;
                string upstream = (record.UpstreamId ?? "").Trim();
                string upstreamKey = CircuitIdentityKey.UpstreamKey(upstream);
                string key = RowKey(machineId, deviceName, upstreamKey);
                if (!index.Rows.TryGetValue(key, out int rowIndex))
                {
                    string nameKey = NameKey(machineId, deviceName);
                    index.NameCounts.TryGetValue(nameKey, out int named);
                    if (upstreamKey.Length > 0 && named == 1
                        && index.Rows.TryGetValue(RowKey(machineId, deviceName, ""),
                            out int legacyRow))
                    {
                        // 旧版留下的“无上游”行，且这个回路名在表里只有这一行：
                        // 沿用它并补上上游编号（不留两行）。
                        index.Rows.Remove(RowKey(machineId, deviceName, ""));
                        rowIndex = legacyRow;
                    }
                    else
                    {
                        // NameCounts 只统计写入前存在的行。
                        rowIndex = NextRowIndex(sheet);
                    }
                    index.Rows[key] = rowIndex;
                }
                IRow row = sheet.GetRow(rowIndex) ?? sheet.CreateRow(rowIndex);
                SetText(row, UpdatedAtIndex, timestamp);
                SetText(row, MachineIdIndex, machineId);
                SetText(row, DeviceNameIndex, deviceName);
                SetText(row, PanelTypeIndex, record.PanelType);
                SetText(row, CableIndex, record.Cable);
                SetNumber(row, CableMetersIndex, record.CableMeters);
                SetText(row, DiameterIndex, record.Diameter);
                SetNumber(row, FlexibleMetersIndex, record.FlexibleConduitMeters);
                SetText(row, BridgeInfoIndex, record.BridgeInfo);
                SetNumber(row, BridgeMetersIndex, record.BridgeMeters);
                SetText(row, ConduitInfoIndex, record.ConduitInfo);
                SetNumber(row, ConduitMetersIndex, record.ConduitMeters);
                SetText(row, UpstreamAxisIndex, record.UpstreamAxis);
                SetText(row, DownstreamAxisIndex, record.DownstreamAxis);
                SetNumber(row, MaterialCountIndex,
                    (record.Materials == null ? 0 : record.Materials.Count)
                        .ToString(CultureInfo.InvariantCulture));
                SetText(row, UpstreamIdIndex, upstream);
                SetNumber(row, ReferenceCableMetersIndex, record.ReferenceCableMeters);
            }
        }

        private static void WriteHeader(ISheet sheet)
        {
            IRow row = sheet.GetRow(HeaderRowIndex) ?? sheet.CreateRow(HeaderRowIndex);
            for (int column = 0; column < ColumnCount; column++)
            {
                if (row.GetCell(column) == null) row.CreateCell(column);
            }
            for (int column = 0; column < Headers.Length; column++)
                row.GetCell(column).SetCellValue(Headers[column]);
        }

        private static void StyleNewSheet(IWorkbook workbook, ISheet sheet)
        {
            try
            {
                IFont font = workbook.CreateFont();
                font.IsBold = true;
                ICellStyle style = workbook.CreateCellStyle();
                style.SetFont(font);
                IRow header = sheet.GetRow(HeaderRowIndex);
                for (int column = 0; column < ColumnCount; column++)
                {
                    ICell cell = header?.GetCell(column);
                    if (cell != null) cell.CellStyle = style;
                }
                sheet.CreateFreezePane(0, 1);
                int[] widths = { 19, 14, 18, 12, 26, 14, 10, 13, 22, 13, 22, 13, 12, 12, 10, 18, 14 };
                for (int column = 0; column < widths.Length; column++)
                    sheet.SetColumnWidth(column, widths[column] * 256);
            }
            catch
            {
                // 样式只是锦上添花：失败不影响数据写入。
            }
        }

        private static SheetIndex FindRows(ISheet sheet)
        {
            var index = new SheetIndex();
            for (int rowIndex = HeaderRowIndex + 1; rowIndex <= sheet.LastRowNum; rowIndex++)
            {
                IRow row = sheet.GetRow(rowIndex);
                if (row == null) continue;
                string machineId = CellText(row.GetCell(MachineIdIndex));
                string deviceName = CellText(row.GetCell(DeviceNameIndex));
                if (deviceName.Length == 0) continue;
                string upstreamKey = CircuitIdentityKey.UpstreamKey(
                    CellText(row.GetCell(UpstreamIdIndex)));
                index.Rows[RowKey(machineId, deviceName, upstreamKey)] = rowIndex;
                string nameKey = NameKey(machineId, deviceName);
                index.NameCounts[nameKey] = index.NameCounts.TryGetValue(nameKey,
                    out int named) ? named + 1 : 1;
            }
            return index;
        }

        private static int NextRowIndex(ISheet sheet)
        {
            int rowIndex = HeaderRowIndex + 1;
            while (sheet.GetRow(rowIndex) != null) rowIndex++;
            return rowIndex;
        }

        // 与快照和图框共用 D-056 全半角、空白和上游标注归一化规则。
        private static string RowKey(string machineId, string deviceName, string upstreamKey)
            => CircuitIdentityKey.Of(machineId, deviceName, upstreamKey);

        private static string NameKey(string machineId, string deviceName)
            => CircuitIdentityKey.Of(machineId, deviceName, "");

        private static string CellText(ICell cell)
            => cell == null ? "" : (cell.ToString() ?? "").Trim();

        private static void SetText(IRow row, int column, string value)
        {
            ICell cell = row.GetCell(column) ?? row.CreateCell(column);
            cell.SetCellType(CellType.String);
            cell.SetCellValue((value ?? "").Trim());
        }

        private static void SetNumber(IRow row, int column, string value)
        {
            ICell cell = row.GetCell(column) ?? row.CreateCell(column);
            if (TryParseNumber(value, out decimal number))
            {
                if (cell.CellType == CellType.Formula) cell.SetCellFormula(null);
                cell.SetCellValue((double)number);
                return;
            }
            SetText(row, column, value);
        }

        private static bool TryParseNumber(string value, out decimal number)
        {
            string text = (value ?? "").Trim();
            number = 0m;
            if (text.Length == 0) return false;
            return decimal.TryParse(text, NumberStyles.Float,
                       CultureInfo.InvariantCulture, out number)
                   || decimal.TryParse(text, NumberStyles.Float,
                       CultureInfo.CurrentCulture, out number);
        }
    }
}
