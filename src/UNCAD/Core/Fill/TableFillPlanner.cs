using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using UNCAD.Core.Excel;
using UNCAD.Core.Stat;
using UNCAD.Core.Text;

namespace UNCAD.Core.Fill
{
    public enum TableFillCategory
    {
        Cable,
        Bridge,
        RigidConduit,
        FlexibleConduit,
        BusPlugBox,
        Breaker,
        Outlet,
        Manual,
        // Appended to preserve the numeric values of the existing public categories.
        OutletPanel,
        Panel
    }

    public sealed class TableFillRow
    {
        public TableFillCategory Category { get; set; }
        public int SortOrder { get; set; }
        public string Name { get; set; }
        public string Description { get; set; }
        public string Unit { get; set; }
        public string Quantity { get; set; }
        public string Code { get; set; }
        public bool CatalogMatched { get; set; }
        // 规划器生成的接地行沿用 Manual 类别，但承担电缆长度。手工追加 8.5 不联动。
        internal bool IsAutomaticGrounding { get; set; }
    }

    /// <summary>根据 Excel 回路、框选统计和 BOQ 清单生成有序表格行。</summary>
    public static class TableFillPlanner
    {
        private static readonly Regex DetailRatingRegex = new Regex(
            @"(\d+)\s*P\s*(\d+)\s*A", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex BreakerSpecRegex = new Regex(
            @"^(\d+)P(\d+)\s*[~～-]\s*(\d+)A$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex RangeRegex = new Regex(
            @"(\d+)\s*[~～-]\s*(\d+)A", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex NumberRegex = new Regex(
            @"([0-9]+(?:\.[0-9]+)?)", RegexOptions.Compiled);

        public static List<TableFillRow> Build(
            MachineRow machine, List<ListItem> items, CableStatResult stat)
            => Build(machine, new BoqCatalogIndex(items), stat,
                FillPlanningOptions.Default, FillAutoFillOptions.Default);

        public static List<TableFillRow> Build(MachineRow machine,
            BoqCatalogIndex catalog, CableStatResult stat, FillPlanningOptions options)
            => Build(machine, catalog, stat, options, FillAutoFillOptions.Default);

        public static List<TableFillRow> Build(MachineRow machine,
            BoqCatalogIndex catalog, CableStatResult stat, FillPlanningOptions options,
            FillAutoFillOptions autoFill)
        {
            machine = machine ?? new MachineRow();
            // Keep every planner caller on the same cable-only hose diameter contract.
            FlexibleConduitCableMap.ApplyTo(machine);
            catalog = catalog ?? new BoqCatalogIndex(null);
            stat = stat ?? new CableStatResult();
            options = options ?? FillPlanningOptions.Default;
            autoFill = autoFill ?? FillAutoFillOptions.Default;
            var rows = new List<TableFillRow>();

            if (autoFill.Cable) AddCable(rows, machine, catalog, stat);
            if (autoFill.Bridge) AddBridges(rows, catalog, stat);
            if (autoFill.RigidConduit) AddRigidConduits(rows, catalog, stat);
            if (autoFill.FlexibleConduit) AddFlexibleConduit(rows, machine, catalog, options);
            // 插座行由设备/上游状态决定，不属于可关闭的自动填充类别。
            AddNextEquipment(rows, machine, catalog, autoFill);

            return rows.OrderBy(r => r.SortOrder)
                .ThenBy(r => r.Code ?? "", StringComparer.Ordinal)
                .ToList();
        }

        private static void AddCable(List<TableFillRow> rows, MachineRow machine,
            BoqCatalogIndex catalog, CableStatResult stat)
        {
            string model = (machine.Cable ?? "").Trim();
            if (model.Length == 0 && stat.CableSum <= 0) return;
            // 特殊清单 8.5「设备接地独立连接」:电缆型号为裸单芯(1*N,如 1*16、
            // 1*6 的设备接地线)时不走电缆类,固定映射到 8.5。
            if (IsGroundingCableModel(model))
            {
                ListItem grounding = catalog.FindByCode(GroundingCatalogCode);
                TableFillRow row = FromItem(TableFillCategory.Manual, 100, grounding,
                    "设备接地独立连接",
                    grounding?.Feature ?? "1.名称:设备独立接地连接",
                    string.IsNullOrWhiteSpace(grounding?.Unit) ? "m" : grounding.Unit,
                    TableFillFormatter.CableQuantity(stat));
                row.IsAutomaticGrounding = true;
                rows.Add(row);
                return;
            }
            ListItem item = catalog.FindCable(model);
            rows.Add(FromItem(TableFillCategory.Cable, 100, item,
                "电缆",
                model.Length > 0 ? string.Format(FillTemplates.CableDesc, model) : "1.名称:电缆",
                "M", TableFillFormatter.CableQuantity(stat)));
        }

        /// <summary>
        /// 裸单芯电缆(1*N,如 1*16、1*6、1*10;含 1x16 / 1*16mm2 及 "ZB-YJVR-1*16"、
        /// "BVR-1*6" 等完整型号写法)= 设备接地独立连接专用接地线,不属于电缆类清单。
        /// 固定清单里没有单芯电缆项目,单芯型号不走这条规则就只能落到“未匹配”,
        /// 而且 8.5 没有类别、在电缆行的待选页里也选不到。带 “+” 的多芯组合
        /// (1*16+1*16、3*120+1*70)不是接地线。此前只认 1*16 一种截面——现场改用
        /// 1*6 接地线后报“找不到”。
        /// </summary>
        internal static bool IsGroundingCableModel(string model)
        {
            string text = (model ?? "").Trim().ToLowerInvariant()
                .Replace(" ", "").Replace("×", "*").Replace("x", "*")
                .Replace("mm2", "").Replace("mm²", "");
            if (text.Length == 0) return false;
            if (GroundingCableRegex.IsMatch(text)) return true;
            // 完整型号前缀(ZB-YJVR-1*16、BVR-1*6 等)按固定清单同款规则剥前缀。
            return GroundingCableRegex.IsMatch(BoqCatalogIndex.NormalizeCable(text));
        }

        private static readonly Regex GroundingCableRegex = new Regex(
            @"^1\*[0-9]+(?:\.[0-9]+)?$", RegexOptions.Compiled);

        /// <summary>固定清单里的设备接地项：8.5「设备接地独立连接」——没有类别、
        /// 没有别名，所以按电缆型号查不到它，电缆行的待选页按类别筛也会把它筛掉。</summary>
        internal const string GroundingCatalogCode = "8.5";

        /// <summary>该清单项是否就是设备接地项（8.5）。</summary>
        internal static bool IsGroundingCatalogItem(ListItem item)
            => item != null && string.Equals((item.Code ?? "").Trim(),
                GroundingCatalogCode, StringComparison.OrdinalIgnoreCase);

        private static void AddBridges(List<TableFillRow> rows, BoqCatalogIndex catalog,
            CableStatResult stat)
        {
            int index = 0;
            foreach (BridgeStat bridge in stat.Bridges)
            {
                ListItem item = ResolveBridgeCatalogItem(catalog, bridge);
                // D-016：未匹配的桥架没有固定清单编码，不得写出一行无编码的清单。
                // 在 CAD 事务之前失败，由调用方整体中止本次操作。
                if (item == null)
                {
                    throw new System.IO.InvalidDataException(
                        "固定清单中没有桥架规格“" + bridge.Spec
                            + "”。请在固定清单中补充对应项目后重试。");
                }
                rows.Add(FromItem(TableFillCategory.Bridge, 200 + index++, item,
                    bridge.Spec, "1.名称:" + bridge.Spec, "M",
                    TextFormatter.FormatNum(bridge.TotalM)));
            }
        }

        internal static void ApplyBridgeCatalogModels(BoqCatalogIndex catalog,
            CableStatResult stat)
        {
            if (stat == null) return;
            catalog = catalog ?? new BoqCatalogIndex(null);
            foreach (BridgeStat bridge in stat.Bridges)
                ResolveBridgeCatalogItem(catalog, bridge);
            foreach (ConduitStat conduit in stat.Conduits)
            {
                ListItem item = catalog.FindRigidConduit(ExtractNumber(conduit.Spec));
                conduit.CatalogModel = item == null
                    ? "" : BoqFeatureName.Extract(item.Feature);
            }
        }

        private static ListItem ResolveBridgeCatalogItem(BoqCatalogIndex catalog,
            BridgeStat bridge)
        {
            ListItem item = catalog.FindBridge(NormalizeBridgeSpec(bridge.Spec));
            bridge.CatalogModel = item == null ? "" : BoqFeatureName.Extract(item.Feature);
            return item;
        }

        private static void AddRigidConduits(List<TableFillRow> rows,
            BoqCatalogIndex catalog, CableStatResult stat)
        {
            int index = 0;
            foreach (ConduitStat conduit in stat.Conduits)
            {
                string diameter = ExtractNumber(conduit.Spec);
                ListItem item = catalog.FindRigidConduit(diameter);
                conduit.CatalogModel = item == null
                    ? "" : BoqFeatureName.Extract(item.Feature);
                rows.Add(FromItem(TableFillCategory.RigidConduit, 300 + index++, item,
                    conduit.Spec, "1.名称:" + conduit.Spec, "M",
                    TextFormatter.FormatNum(conduit.TotalM)));
            }
        }

        private static void AddFlexibleConduit(List<TableFillRow> rows, MachineRow machine,
            BoqCatalogIndex catalog, FillPlanningOptions options)
        {
            // Hose diameter is derived exclusively from the cable specification.
            // Never reuse the workbook hose column or infer it from rigid-conduit statistics.
            string diameter = ConduitDiameter.NormalizeOrEmpty(machine?.Dia);
            if (diameter.Length == 0) return;
            rows.Add(BuildFlexibleConduitRow(diameter, catalog, options));
        }

        public static TableFillRow BuildFlexibleConduitRow(
            string diameter, List<ListItem> items)
            => BuildFlexibleConduitRow(diameter, new BoqCatalogIndex(items),
                FillPlanningOptions.Default);

        public static TableFillRow BuildFlexibleConduitRow(string diameter,
            BoqCatalogIndex catalog, FillPlanningOptions options)
        {
            string sourceDiameter = (diameter ?? "").Trim();
            string normalized = ConduitDiameter.NormalizeOrEmpty(sourceDiameter);
            diameter = normalized.Length > 0 ? normalized : sourceDiameter;
            catalog = catalog ?? new BoqCatalogIndex(null);
            options = options ?? FillPlanningOptions.Default;
            ListItem item = catalog.FindFlexibleConduit(diameter);
            string description = diameter.Length > 0
                ? string.Format(FillTemplates.ConduitDesc, diameter)
                : "1.名称:包塑金属软管";
            return FromItem(TableFillCategory.FlexibleConduit, 400, item,
                "包塑金属软管", description, "M",
                TableFillFormatter.FlexibleConduitQuantity(
                    options.FlexibleConduitMeters));
        }

        private static void AddNextEquipment(List<TableFillRow> rows,
            MachineRow machine, BoqCatalogIndex catalog,
            FillAutoFillOptions autoFill)
        {
            string next = (machine.Next ?? "").Trim();
            TryExtractRating(machine.Detail, out int poles, out int amps);

            if (DynamicBlockStatePolicy.IsILinePanel(next))
            {
                if (autoFill.Panel)
                {
                    TableFillRow panel = BuildPanelRow(machine.Detail, catalog);
                    if (panel != null) rows.Add(panel);
                }
                if (autoFill.Breaker)
                {
                    ListItem item = catalog.Breakers.FirstOrDefault(i =>
                        BreakerRangeContains(i.Spec, poles, amps));
                    string model = poles > 0 && amps > 0 ? poles + "P" + amps + "A" : "";
                    rows.Add(FromItem(TableFillCategory.Breaker, 600, item,
                        "断路器", "1.名称:断路器 " + model + "(I-LINE)", "个", "1"));
                }
                return;
            }

            if (string.Equals(next, "插座盘", StringComparison.OrdinalIgnoreCase))
            {
                // NEXT identifies the upstream physical panel as well as the
                // downstream outlet state.  Keep the two material rows separate:
                // 4.11/4.12 is the panel, while 8.2/8.3 is the outlet itself.
                if (autoFill.OutletPanel)
                {
                    TableFillRow panel = BuildOutletPanelRow(machine.Detail, catalog);
                    if (panel != null) rows.Add(panel);
                }
                rows.Add(BuildOutletRow(machine.Detail, catalog));
                return;
            }

            if (string.Equals(next, "母线插接口", StringComparison.OrdinalIgnoreCase))
            {
                if (!autoFill.BusPlugBox) return;
                string model = amps > 0 ? amps + "A" : "";
                ListItem item = catalog.FindBusPlugBox(model);
                string description = "1.名称:SQ-D PLUG-IN " + model + " 母线插接开关箱";
                rows.Add(FromItem(TableFillCategory.BusPlugBox, 500, item,
                    "母线插接箱", description, "个", "1"));
            }
        }

        public static TableFillRow BuildOutletRow(string detail, BoqCatalogIndex catalog)
        {
            catalog = catalog ?? new BoqCatalogIndex(null);
            TryExtractRating(detail, out _, out int amps);
            ListItem item = catalog.Outlets.FirstOrDefault(candidate =>
                RangeContains(candidate.Spec, amps));
            string description = "1.名称:插座"
                + (amps > 0 ? @"\P2.额定电流:" + amps + "A" : "");
            return FromItem(TableFillCategory.Outlet, 800, item,
                "插座", description, "个", "1");
        }

        /// <summary>Builds the I-Line electrical-panel row independently from its breaker.</summary>
        public static TableFillRow BuildPanelRow(string detail, BoqCatalogIndex catalog)
        {
            TryExtractRating(detail, out _, out int amps);
            return BuildPanelRow((double)amps, catalog);
        }

        /// <summary>
        /// 按**显式额定电流**构造电盘行（Downstream=I-line_Panel 用固定电流，
        /// 默认 1000A，可在 U1SET 改）。匹配不到时仍返回未匹配行交给用户确认（D-016）。
        /// </summary>
        public static TableFillRow BuildPanelRow(double amps, BoqCatalogIndex catalog)
        {
            catalog = catalog ?? new BoqCatalogIndex(null);
            if (catalog.Panels.Count == 0) return null;

            int rating = amps > 0 && !double.IsNaN(amps) && !double.IsInfinity(amps)
                ? (int)Math.Round(amps) : 0;
            ListItem item = rating > 0 ? catalog.FindPanel(rating) : null;
            string model = rating > 0 ? rating + "A" : "";
            return FromItem(TableFillCategory.Panel, 450, item,
                "电盘", "1.名称:电盘PANEL-" + model + "(I-LINE)", "个", "1");
        }

        /// <summary>
        /// Builds the upstream socket-panel row for NEXT=插座盘.  A panel row is
        /// emitted only when the catalog has panel entries; with a partial/legacy
        /// test catalog there is no safe material identity to write.  When panel
        /// entries exist but the rating is unsupported, an unmatched row is kept
        /// for explicit review rather than guessing 4.11 or 4.12.
        /// </summary>
        public static TableFillRow BuildOutletPanelRow(string detail,
            BoqCatalogIndex catalog)
        {
            TryExtractRating(detail, out _, out int amps);
            return BuildOutletPanelRow((double)amps, catalog);
        }

        /// <summary>
        /// 按**显式额定电流**构造 4.x 插座盘行（Downstream socket box 用固定电流）。
        ///
        /// 刻意不从 U_配电信息 提取：那是盘柜主开关电流，与插座箱本身无关，拿它去匹配
        /// 4.x 会匹配不到、整行变成未匹配（现场已复现：Detail 100A vs 4.x 无 100A 条目）。
        /// 匹配不到时仍返回未匹配行交给用户确认，不猜型号（D-016）。
        /// </summary>
        public static TableFillRow BuildOutletPanelRow(double amps, BoqCatalogIndex catalog)
        {
            catalog = catalog ?? new BoqCatalogIndex(null);
            if (catalog.OutletPanels.Count == 0) return null;

            int rating = amps > 0 && !double.IsNaN(amps) && !double.IsInfinity(amps)
                ? (int)Math.Round(amps) : 0;
            ListItem item = rating > 0 ? catalog.FindOutletPanel(rating) : null;
            string description = "1.名称:插座盘"
                + (rating > 0 ? @"\P2.额定电流:" + rating + "A" : "");
            return FromItem(TableFillCategory.OutletPanel, 450, item,
                "插座盘", description, "个", "1");
        }

        private static TableFillRow FromItem(TableFillCategory category, int order,
            ListItem item, string fallbackName, string fallbackDescription,
            string fallbackUnit, string quantity)
        {
            return new TableFillRow
            {
                Category = category,
                SortOrder = order,
                Name = ValueOrFallback(item?.Name, fallbackName),
                Description = ToCadText(ValueOrFallback(item?.Feature, fallbackDescription)),
                Unit = NormalizeUnit(ValueOrFallback(item?.Unit, fallbackUnit)),
                Quantity = quantity ?? "",
                Code = item?.Code ?? "",
                CatalogMatched = item != null
            };
        }

        private static string NormalizeBridgeSpec(string value)
            => BoqCatalogIndex.NormalizeBridgeSpec(value);

        private static string ExtractNumber(string value)
        {
            var match = NumberRegex.Match(value ?? "");
            return match.Success ? match.Groups[1].Value : "";
        }

        private static bool TryExtractRating(string detail, out int poles, out int amps)
        {
            MatchCollection matches = DetailRatingRegex.Matches(detail ?? "");
            if (matches.Count == 0)
            {
                poles = 0;
                amps = 0;
                return false;
            }
            Match match = matches[matches.Count - 1];
            bool hasPoles = int.TryParse(match.Groups[1].Value, out poles);
            bool hasAmps = int.TryParse(match.Groups[2].Value, out amps);
            return hasPoles && hasAmps;
        }

        private static bool BreakerRangeContains(string spec, int poles, int amps)
        {
            if (poles <= 0 || amps <= 0) return false;
            Match match = BreakerSpecRegex.Match(BoqCatalogIndex.NormalizeSpec(spec));
            if (!match.Success) return false;
            if (!int.TryParse(match.Groups[1].Value, out int itemPoles)
                || !int.TryParse(match.Groups[2].Value, out int min)
                || !int.TryParse(match.Groups[3].Value, out int max)) return false;
            return itemPoles == poles && amps >= min && amps <= max;
        }

        private static bool RangeContains(string spec, int amps)
        {
            if (amps <= 0) return false;
            Match match = RangeRegex.Match(spec ?? "");
            if (!match.Success) return false;
            if (!int.TryParse(match.Groups[1].Value, out int min)
                || !int.TryParse(match.Groups[2].Value, out int max)) return false;
            return amps >= min && amps <= max;
        }

        private static string ValueOrFallback(string value, string fallback)
        {
            return string.IsNullOrWhiteSpace(value) ? fallback ?? "" : value.Trim();
        }

        private static string NormalizeUnit(string value)
        {
            string unit = (value ?? "").Trim();
            return unit.Equals("m", StringComparison.OrdinalIgnoreCase) ? "M" : unit;
        }

        private static string ToCadText(string value)
        {
            return (value ?? "").Replace("\r\n", "\n").Replace("\r", "\n")
                .Replace("\n", "\\P");
        }
    }
}
