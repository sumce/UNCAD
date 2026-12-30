using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UNCAD.Core.Excel;
using UNCAD.Core.Fill;
using UNCAD.Core.Text;

namespace UNCAD.Core.Submission
{
    public static class SubmissionRecordExtractor
    {
        private static readonly Regex CableSuffix = new Regex(@"mm(?:²|2)\s*$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex Diameter = new Regex(
            @"[⌀ØΦφ]\s*([0-9]+(?:\.[0-9]+)?)", RegexOptions.Compiled);
        private static readonly Regex MillimeterValue = new Regex(
            @"([0-9]+(?:\.[0-9]+)?)\s*mm", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex CableModelInDescription = new Regex(
            @"名称\s*[:：]\s*(.+?)mm(?:²|2)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex EqualsMeters = new Regex(
            @"=\s*([0-9]+(?:\.[0-9]+)?)\s*[mM](?:\b|$)", RegexOptions.Compiled);
        private static readonly Regex EqualsMillimeters = new Regex(
            @"=\s*([0-9]+(?:\.[0-9]+)?)\s*mm", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex MeterValue = new Regex(
            @"([0-9]+(?:\.[0-9]+)?)\s*[mM](?:\b|$)", RegexOptions.Compiled);
        private static readonly Regex DetailRating = new Regex(
            @"(\d+)\s*P\s*(\d+)\s*A", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex CatalogCode = new Regex(
            @"^\d+\.\d+$", RegexOptions.Compiled);

        internal static bool IsCatalogCode(string value)
            => CatalogCode.IsMatch(TextParser.CleanMText(value ?? "").Trim());

        public static SubmissionRecord Extract(SubmissionSourceData source)
            => Extract(source, true);

        /// <summary>
        /// Extracts a record while applying the persisted frame identity when it is
        /// available.  The JSON record is the durable identity source; legacy CAD
        /// attributes remain a compatibility fallback for older drawings.
        /// </summary>
        public static SubmissionRecord Extract(SubmissionSourceData source,
            FrameInfoJsonRecord persistedIdentity)
            => Extract(source, true, persistedIdentity);

        /// <summary>
        /// Extracts one submission record. Legacy socket-panel inference is enabled for
        /// explicit U1S migration, but callers that have just applied the editable U1F/U1U
        /// table must disable it so a deliberate panel-row deletion remains durable.
        /// </summary>
        public static SubmissionRecord Extract(SubmissionSourceData source,
            bool inferLegacySocketPanels)
            => Extract(source, inferLegacySocketPanels, null);

        /// <summary>仅解析机台与回路。合并排版无须提取清单或选定上游、轴位和材料。</summary>
        internal static (string MachineId, string DeviceName) ExtractIdentity(
            SubmissionSourceData source, FrameInfoJsonRecord persistedIdentity)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            string persistedMachineId = (persistedIdentity?.MachineId ?? "").Trim();
            string persistedDeviceName = (persistedIdentity?.DeviceName ?? "").Trim();

            // Do not validate legacy identity attributes that a persisted JSON field will
            // replace.  Old drawings can retain duplicate/stale helper blocks; JSON is the
            // authoritative record once that field is present.
            string power = persistedMachineId.Length == 0
                ? NormalizeIdentity(Unique(source, FrameBlockFiller.TagPower)) : "";
            string deviceComposite = persistedMachineId.Length == 0
                || persistedDeviceName.Length == 0
                ? NormalizeIdentity(Unique(source, FrameBlockFiller.TagDevice)) : "";
            string machineId = MachineFromPower(power);
            string deviceName = persistedDeviceName.Length == 0
                ? NormalizeIdentity(Unique(source, DeviceBlockFiller.TagDeviceName)) : "";

            if (machineId.Length == 0 && deviceComposite.Length > 0)
                machineId = NormalizeIdentity(MachineFromComposite(deviceComposite, deviceName));
            if (deviceName.Length == 0 && deviceComposite.Length > 0)
                deviceName = NormalizeIdentity(DeviceFromComposite(deviceComposite, machineId));

            // U1U persists the selected identity in frameinfo_json.  Prefer each non-empty
            // JSON field independently so partially migrated legacy frames can still use the
            // remaining attribute fallback, while a complete record is authoritative over stale
            // DEVICENAME/MACHINEID-* values.
            if (persistedMachineId.Length > 0) machineId = persistedMachineId;
            if (persistedDeviceName.Length > 0) deviceName = persistedDeviceName;

            if (machineId.Length == 0)
                throw new InvalidDataException("框选内容中未读取到机台ID（MACHINEID-POWER/MACHINEID-DEVICE）。");
            if (deviceName.Length == 0)
                throw new InvalidDataException("框选内容中未读取到设备名称（DEVICENAME/MACHINEID-DEVICE）。");
            return (machineId, deviceName);
        }

        /// <summary>Core extraction overload used by CAD readers that found frame metadata.</summary>
        internal static SubmissionRecord Extract(SubmissionSourceData source,
            bool inferLegacySocketPanels, FrameInfoJsonRecord persistedIdentity)
        {
            var (machineId, deviceName) = ExtractIdentity(source, persistedIdentity);
            string upstreamInfo = Unique(source, ConnectionBlockFiller.TagUpstreamInfo);
            List<string> infoLines = TextParser.SplitMTextLines(upstreamInfo)
                .Select(TextParser.CleanMText).Where(v => !string.IsNullOrWhiteSpace(v)).ToList();
            string detail = infoLines.Count > 1 ? string.Join("\n", infoLines.Skip(1)) : "";
            string cableInfo = Unique(source, FrameBlockFiller.TagCable);
            // BRIDGE_FRAME_INFO 已随 xframe_v2 移除；这里只兜底读取**旧图框**
            // 迁移前可能残留的属性值，新图框返回空串，不影响 DATA 工作表。
            string bridgeInfo = Unique(source, "BRIDGE_FRAME_INFO");
            string conduitInfo = Unique(source, FrameBlockFiller.TagConduit);
            bool hasCableRows = HasTableRows(source, IsCableRow);
            bool hasBridgeRows = HasTableRows(source, IsBridgeRow);
            bool hasConduitRows = HasTableRows(source, IsRigidConduitRow);
            string tableCable = ExtractTableCableModel(source);
            string originalCable = ExtractCableModel(cableInfo);
            // The edited table is authoritative for procurement, while the frame attribute
            // preserves the device design value for traceability after a BOQ substitution.
            string cable = tableCable.Length > 0 ? tableCable : originalCable;

            string flexibleDiameter = ExtractTableDiameter(source, IsFlexibleConduitRow);
            string flexibleMeters = TableMeters(source, IsFlexibleConduitRow);
            string cableMeters = hasCableRows ? TableMeters(source, IsCableRow)
                : FormatMeters(ParseInfoMeters(cableInfo));
            string bridgeMeters = hasBridgeRows ? TableMeters(source, IsBridgeRow)
                : FormatMeters(ParseInfoMeters(bridgeInfo));
            string conduitMeters = hasConduitRows ? TableMeters(source, IsRigidConduitRow)
                : FormatMeters(ParseInfoMeters(conduitInfo));
            string currentBridgeInfo = hasBridgeRows
                ? BuildTableInfo(source, IsBridgeRow) : bridgeInfo;
            string currentConduitInfo = hasConduitRows
                ? BuildTableInfo(source, IsRigidConduitRow) : conduitInfo;
            var droppedRows = new List<string>();

            return new SubmissionRecord
            {
                DroppedRows = droppedRows,
                MachineId = machineId,
                DeviceName = deviceName,
                // D-056：把持久身份键带到提交侧（U1S/U1DWG 的整机回路校验用）。
                CircuitKey = (persistedIdentity?.CircuitKey ?? "").Trim(),
                PanelType = InferPanelType(source.DynamicValues)
                    ?? InferPanelType(source.TableValues) ?? "未指定",
                OriginalCable = originalCable,
                Cable = cable,
                CableMeters = cableMeters,
                Fr = infoLines.Count > 0 ? infoLines[0] : "",
                Detail = detail,
                Diameter = flexibleDiameter.Length > 0
                    ? flexibleDiameter : ExtractDiameter(conduitInfo),
                FlexibleConduitMeters = flexibleMeters,
                BridgeInfo = currentBridgeInfo,
                BridgeMeters = bridgeMeters,
                ConduitInfo = currentConduitInfo,
                ConduitMeters = conduitMeters,
                DownstreamAxis = Unique(source, ConnectionBlockFiller.TagDownstreamAxis),
                UpstreamAxis = Unique(source, ConnectionBlockFiller.TagUpstreamAxis),
                Materials = ExtractMaterials(source, detail, inferLegacySocketPanels,
                    droppedRows),
                TableRowsRead = source.TableRows.Count,
                TextEntityCount = source.TextEntityCount
            };
        }

        /// <summary>
        /// Extracts the model portion from the frame CABLE_INFO attribute.  U1U uses this
        /// before falling back to the currently rendered BOQ row, so a changed frame value
        /// can be matched against the embedded cable catalog without trusting a stale
        /// workbook row.
        /// </summary>
        public static string ExtractCableModel(string cableInfo)
        {
            string cable = cableInfo ?? "";
            int separator = cable.IndexOfAny(new[] { ':', '：' });
            if (separator >= 0) cable = cable.Substring(0, separator);
            cable = cable.Trim();
            // 图框显示格式以「电缆」开头（现场约定），反向解析必须剥掉后再匹配清单型号。
            if (cable.StartsWith("电缆", StringComparison.Ordinal))
                cable = cable.Substring(2).Trim();
            return CableSuffix.Replace(cable, "");
        }

        /// <summary>Reads the full cable project feature from the existing BOQ table.</summary>
        public static string ExtractTableCableFeature(SubmissionSourceData source)
        {
            foreach (List<string> row in (source?.TableRows ?? new List<List<string>>()).Where(IsCableRow))
            {
                string feature = NormalizeTableText(Cell(row, 2));
                if (feature.Length > 0) return feature;
            }
            return "";
        }

        /// <summary>Reads the currently drawn cable model from the existing BOQ table.</summary>
        public static string ExtractTableCableModel(SubmissionSourceData source)
        {
            foreach (List<string> row in source.TableRows.Where(IsCableRow))
            {
                string description = CleanCell(row, 2);
                Match match = CableModelInDescription.Match(description);
                if (match.Success) return match.Groups[1].Value.Trim();
                if (LooksLikeDirectCableModel(description))
                    return NormalizeTableText(description);
                string name = CleanCell(row, 1);
                if (CodeStarts(row, "1.") && LooksLikeDirectCableModel(name)) return name;
            }
            return "";
        }

        private static bool LooksLikeDirectCableModel(string value)
        {
            string text = (value ?? "").Trim();
            return text.Length > 0 && text.Length <= 80
                && text.IndexOf("电缆", StringComparison.OrdinalIgnoreCase) < 0
                && text.IndexOf(@"\P", StringComparison.OrdinalIgnoreCase) < 0
                && (Regex.IsMatch(text, "[A-Za-z].*[0-9]|[0-9].*[A-Za-z]")
                    || text.IndexOf('*') >= 0
                    || (text.IndexOf('-') >= 0 && Regex.IsMatch(text, "[A-Za-z]")));
        }

        private static string ExtractTableDiameter(SubmissionSourceData source,
            Func<List<string>, bool> predicate)
        {
            foreach (List<string> row in source.TableRows.Where(predicate))
            {
                string text = string.Join(" ", row.Select(value =>
                    TextParser.CleanMText(value ?? "")));
                Match symbol = Diameter.Match(text);
                if (symbol.Success) return symbol.Groups[1].Value;
                Match millimeter = MillimeterValue.Match(text);
                if (millimeter.Success) return millimeter.Groups[1].Value;
            }
            return "";
        }

        private static bool HasTableRows(SubmissionSourceData source,
            Func<List<string>, bool> predicate)
            => source.TableRows.Any(predicate);

        private static string BuildTableInfo(SubmissionSourceData source,
            Func<List<string>, bool> predicate)
        {
            var values = new List<string>();
            foreach (List<string> row in source.TableRows.Where(predicate))
            {
                string name = CleanCell(row, 1);
                if (name.Length == 0) name = NormalizeTableText(Cell(row, 2));
                string quantity = CleanCell(row, 4);
                string unit = CleanCell(row, 3);
                values.Add((name + (quantity.Length > 0
                    ? " " + quantity + (unit.Length > 0 ? unit : "M") : "")).Trim());
            }
            return string.Join("; ", values);
        }

        private static string TableMeters(SubmissionSourceData source,
            Func<List<string>, bool> predicate)
        {
            double total = 0;
            foreach (List<string> row in source.TableRows.Where(predicate))
            {
                if (row.Count <= 4) continue;
                total += ParseMeters(CleanCell(row, 4));
            }
            return FormatMeters(total);
        }

        private static double ParseInfoMeters(string value)
        {
            double total = 0;
            string[] parts = (value ?? "").Split(new[] { ';', '；', '，', ',', '\r', '\n' },
                StringSplitOptions.RemoveEmptyEntries);
            foreach (string part in parts)
            {
                // v2 CABLE_INFO 全部用 mm：优先取最后一个 =xxxmm（最终总长），
                // 其次兼容旧 =xx.xM 写法，最后才按 mm 分段兜底。
                MatchCollection millimetreEquals = EqualsMillimeters.Matches(part);
                if (millimetreEquals.Count > 0)
                {
                    total += ParseMillimeters(millimetreEquals[
                        millimetreEquals.Count - 1].Groups[1].Value) / 1000d;
                    continue;
                }
                MatchCollection meterEquals = EqualsMeters.Matches(part);
                if (meterEquals.Count > 0)
                {
                    total += ParseMeters(meterEquals[meterEquals.Count - 1]
                        .Groups[1].Value);
                    continue;
                }
                MatchCollection millimetres = MillimeterValue.Matches(part);
                if (millimetres.Count > 0 && part.IndexOf(':') >= 0)
                {
                    total += ParseMillimeters(millimetres[millimetres.Count - 1]
                        .Groups[1].Value) / 1000d;
                    continue;
                }
                MatchCollection meters = MeterValue.Matches(part);
                if (meters.Count > 0)
                    total += ParseMeters(meters[meters.Count - 1].Groups[1].Value);
            }
            return total;
        }

        private static double ParseMillimeters(string value)
        {
            string text = (value ?? "").Trim();
            if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture,
                out double invariant)) return invariant;
            return double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture,
                out double current) ? current : 0;
        }

        private static double ParseMeters(string value)
        {
            string text = (value ?? "").Trim().TrimEnd('M', 'm').Trim();
            if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture,
                out double invariant)) return invariant;
            return double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture,
                out double current) ? current : 0;
        }

        private static string FormatMeters(double value)
            => value > 0 ? TextFormatter.FormatNum(value) : "";

        private static List<SubmissionMaterial> ExtractMaterials(SubmissionSourceData source,
            string detail, bool inferLegacySocketPanels, List<string> droppedRows)
        {
            var materials = new List<SubmissionMaterial>();
            foreach (List<string> row in source.TableRows)
            {
                if (row.Count < 5) continue;
                string number = CleanCell(row, 0);
                string name = CleanCell(row, 1);
                string description = Cell(row, 2);
                string unit = CleanCell(row, 3);
                string quantity = CleanCell(row, 4);
                string code = CleanCell(row, 5);
                if (TableLayoutClassifier.IsHeaderLike(number, name, code)) continue;
                if (!TableLayoutClassifier.IsNumberedDataRow(number)
                    && quantity.Length == 0) continue;
                if (name.Length == 0 && description.Length == 0
                    && unit.Length == 0 && quantity.Length == 0 && code.Length == 0) continue;
                // A fixed BOQ row must carry a real catalog code.  Prefer the explicit
                // code column, but accept a legacy table that stored the code in NO.;
                // generated ordinals (1, 2, ...) and arbitrary manual text are not
                // safe identities and are omitted from automatic BOQ submission.
                string catalogCode = IsCatalogCode(code) ? code
                    : IsCatalogCode(number) ? number : "";
                if (catalogCode.Length == 0)
                {
                    droppedRows.Add(string.Join(" | ", new[]
                        { number, name, description, unit, quantity }
                        .Select(value => (value ?? "").Trim())
                        .Where(value => value.Length > 0)));
                    continue;
                }
                materials.Add(new SubmissionMaterial
                {
                    Number = number,
                    Name = name,
                    Description = NormalizeTableText(description),
                    Unit = unit,
                    Quantity = quantity,
                    Code = catalogCode
                });
            }
            if (inferLegacySocketPanels)
                AddInferredSocketPanel(source, detail, materials);
            return materials;
        }

        /// <summary>
        /// Older CAD tables were generated before socket-panel rows (4.11/4.12) were
        /// emitted, so a submit of those drawings would otherwise report zero panels.
        /// The upstream dynamic state is the only authoritative signal for this migration;
        /// a downstream Device socket state alone must not create a panel.  Existing panel
        /// rows are left untouched and unsupported ratings are deliberately not guessed.
        /// </summary>
        private static void AddInferredSocketPanel(SubmissionSourceData source, string detail,
            List<SubmissionMaterial> materials)
        {
            if (!HasSocketPanelState(source) || HasSocketPanelMaterial(materials)) return;

            MatchCollection matches = DetailRating.Matches(detail ?? "");
            if (matches.Count == 0) return;
            Match match = matches[matches.Count - 1];
            if (!int.TryParse(match.Groups[2].Value, out int amps)) return;
            string code = BoqCatalogIndex.OutletPanelCode(amps);
            if (code.Length == 0) return;

            var inferred = new SubmissionMaterial
            {
                Number = code,
                Name = "插座盘",
                Description = SocketPanelDescription(code, amps),
                Unit = "个",
                Quantity = "1",
                Code = code
            };
            // Keep the material order consistent with newly generated tables: panel (4.x)
            // precedes the downstream outlet (8.x), while preserving all user table rows.
            int outletIndex = materials.FindIndex(item => IsOutletCode(MaterialCode(item)));
            if (outletIndex < 0) materials.Add(inferred);
            else materials.Insert(outletIndex, inferred);
        }

        private static bool HasSocketPanelState(SubmissionSourceData source)
        {
            return (source?.DynamicValues ?? new List<string>()).Any(value =>
                string.Equals((value ?? "").Trim(), "socket box",
                    StringComparison.OrdinalIgnoreCase)
                || string.Equals((value ?? "").Trim(), "插座盘",
                    StringComparison.OrdinalIgnoreCase));
        }

        private static bool HasSocketPanelMaterial(IEnumerable<SubmissionMaterial> materials)
        {
            return (materials ?? Enumerable.Empty<SubmissionMaterial>()).Any(item =>
                IsSocketPanelCode(MaterialCode(item)) ||
                (item?.Name ?? "").IndexOf("插座盘",
                    StringComparison.OrdinalIgnoreCase) >= 0);
        }

        private static string MaterialCode(SubmissionMaterial item)
        {
            string code = (item?.Code ?? "").Trim();
            return code.Length > 0 ? code : (item?.Number ?? "").Trim();
        }

        private static bool IsOutletCode(string value)
            => (value ?? "").Trim().StartsWith("8.", StringComparison.OrdinalIgnoreCase);

        private static string SocketPanelDescription(string code, int amps)
        {
            string specification = code.Equals("4.11", StringComparison.OrdinalIgnoreCase)
                ? "MG breaker,100A+20A*40pcs"
                : code.Equals("4.12", StringComparison.OrdinalIgnoreCase)
                    ? "MG breaker,80A+16A*30pcs"
                    : amps + "A";
            return "1.名称:插座盘\\P2.规格:" + specification;
        }

        private static string Cell(List<string> row, int index)
            => index >= 0 && index < row.Count ? (row[index] ?? "").Trim() : "";

        private static string NormalizeTableText(string value)
        {
            return string.Join("\n", TextParser.SplitMTextLines(value ?? "")
                .Select(TextParser.CleanMText).Where(line => !string.IsNullOrWhiteSpace(line)));
        }

        private enum CableBridgeCategory
        {
            Unknown,
            Cable,
            Bridge
        }

        private static bool IsCableRow(List<string> row)
            => CableOrBridgeCategory(row) == CableBridgeCategory.Cable;

        private static bool IsBridgeRow(List<string> row)
            => CableOrBridgeCategory(row) == CableBridgeCategory.Bridge;

        private static CableBridgeCategory CableOrBridgeCategory(List<string> row)
        {
            string code = CatalogCodeFromRow(row);
            if (code.Length > 0)
            {
                if (code.StartsWith("1.", StringComparison.OrdinalIgnoreCase))
                    return CableBridgeCategory.Cable;
                if (code.StartsWith("2.", StringComparison.OrdinalIgnoreCase))
                    return CableBridgeCategory.Bridge;
                return CableBridgeCategory.Unknown;
            }

            string name = CleanCell(row, 1);
            if (Contains(name, "桥架")) return CableBridgeCategory.Bridge;
            return Contains(name, "电缆")
                ? CableBridgeCategory.Cable : CableBridgeCategory.Unknown;
        }

        private static string CatalogCodeFromRow(List<string> row)
        {
            string code = CleanCell(row, 5);
            if (IsCatalogCode(code)) return code;
            string legacyCode = CleanCell(row, 0);
            return IsCatalogCode(legacyCode) ? legacyCode : "";
        }

        private static bool IsFlexibleConduitRow(List<string> row)
            => CodeStarts(row, "3.8") || ((CodeStarts(row, "3.") || RowContains(row, "管"))
                && (RowContains(row, "软管") || RowContains(row, "波纹管")));

        private static bool IsRigidConduitRow(List<string> row)
            => (CodeStarts(row, "3.") || RowContains(row, "线管")
                || RowContains(row, "穿线管")) && !IsFlexibleConduitRow(row);

        private static bool CodeStarts(List<string> row, string prefix)
            => CleanCell(row, 5).StartsWith(prefix, StringComparison.OrdinalIgnoreCase);

        private static bool RowContains(List<string> row, string value)
            => row.Any(cell => Contains(cell, value));

        private static string Unique(SubmissionSourceData source, string tag)
        {
            if (!source.Attributes.TryGetValue(tag, out List<string> values)) return "";
            List<string> distinct = values.Select(v => (v ?? "").Trim())
                .Where(v => v.Length > 0)
                .GroupBy(IdentityTextNormalizer.Key, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.First()).ToList();
            if (distinct.Count > 1)
                throw new InvalidDataException("框选内容中存在多个不同的 " + tag + " 值，请每次只提交一台设备。");
            return distinct.Count == 1 ? distinct[0] : "";
        }

        private static string NormalizeIdentity(string value)
        {
            return string.Join(" ", TextParser.SplitMTextLines(
                TextParser.CleanMText(value ?? ""))).Trim();
        }

        private static string MachineFromPower(string value)
        {
            string text = (value ?? "").Trim();
            return IdentityTextNormalizer.TryGetPrefixBeforeSuffix(text, "POWER",
                out string machine) ? machine : "";
        }

        private static string MachineFromComposite(string value, string deviceName)
        {
            string text = (value ?? "").Trim();
            if (IdentityTextNormalizer.TryGetPrefixBeforeSuffix(text, deviceName,
                out string prefix)) return prefix;
            int dash = text.IndexOf('-');
            return dash > 0 ? text.Substring(0, dash).Trim() : "";
        }

        private static string DeviceFromComposite(string value, string machineId)
        {
            string text = (value ?? "").Trim();
            return IdentityTextNormalizer.TryGetSuffixAfterPrefix(text, machineId,
                out string suffix) ? suffix : "";
        }

        private static string ExtractDiameter(string conduitInfo)
        {
            Match match = Diameter.Match(conduitInfo ?? "");
            return match.Success ? match.Groups[1].Value : "";
        }

        private static string InferPanelType(IEnumerable<string> values)
        {
            string[] source = (values ?? Enumerable.Empty<string>())
                .Where(v => !string.IsNullOrWhiteSpace(v)).ToArray();
            if (source.Any(v => Contains(v, "I-Line") || Contains(v, "I_line")
                || Contains(v, "断路器") || IsCode(v, "6."))) return "I-Line盘";
            if (source.Any(v => Contains(v, "母线插接") || Contains(v, "PLUG-IN")
                || IsCode(v, "5."))) return "母线插接口";
            if (source.Any(v => Contains(v, "插座") || Contains(v, "socket")
                || IsCode(v, "8.") || IsSocketPanelCode(v))) return "插座盘";
            return null;
        }

        private static bool IsSocketPanelCode(string value)
        {
            string code = (value ?? "").Trim();
            return code.Equals("4.9", StringComparison.OrdinalIgnoreCase)
                || code.Equals("4.10", StringComparison.OrdinalIgnoreCase)
                || code.Equals("4.11", StringComparison.OrdinalIgnoreCase)
                || code.Equals("4.12", StringComparison.OrdinalIgnoreCase)
                || code.Equals("4.13", StringComparison.OrdinalIgnoreCase)
                || code.Equals("4.14", StringComparison.OrdinalIgnoreCase);
        }

        private static bool Contains(string value, string fragment)
            => TextParser.CleanMText(value ?? "")
                .IndexOf(fragment, StringComparison.OrdinalIgnoreCase) >= 0;

        private static bool IsCode(string value, string prefix)
            => TextParser.CleanMText(value ?? "").Trim()
                .StartsWith(prefix, StringComparison.OrdinalIgnoreCase);

        private static string CleanCell(List<string> row, int index)
            => TextParser.CleanMText(Cell(row, index)).Trim();
    }
}
