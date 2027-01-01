using System;
using System.Collections.Generic;
using System.Linq;
using UNCAD.Core.Excel;
using UNCAD.Core.Text;

namespace UNCAD.Core.Fill
{
    /// <summary>Editable BOQ row shown during final fill review.</summary>
    public sealed class FillReviewItem
    {
        public bool Included { get; set; } = true;
        public TableFillCategory Category { get; set; }
        internal bool IsAutomaticGrounding { get; set; }
        public string Name { get; set; } = "";
        public string Description { get; set; } = "";
        public string Unit { get; set; } = "";
        public string Quantity { get; set; } = "";
        public string Code { get; set; } = "";
        public bool CatalogMatched { get; set; }
        // Every row, including a user-added row, must retain a fixed-catalog identity.
        public bool RequiresCatalogConfirmation => !CatalogMatched;
        /// <summary>
        /// D-060：本行是用户为「未匹配固定清单」的原始行确认的替代项。
        /// <see cref="SubstitutionSource"/> 记住被替代的原始行身份，写盘时进
        /// frameinfo_json 的 substitutions；U1U 重新规划出同一条未匹配行时沿用。
        /// </summary>
        public bool IsSubstitution { get; set; }
        public string SubstitutionSource { get; set; } = "";

        public TableFillRow ToTableRow()
        {
            return new TableFillRow
            {
                Category = Category,
                IsAutomaticGrounding = IsAutomaticGrounding,
                Name = Name ?? "",
                Description = Description ?? "",
                Unit = Unit ?? "",
                Quantity = Quantity ?? "",
                Code = Code ?? "",
                CatalogMatched = CatalogMatched
            };
        }
    }

    /// <summary>
    /// Review state that separates device identity from procurement substitutions.
    /// </summary>
    public sealed class FillReviewData
    {
        public MachineRow Machine { get; set; }
        public string OriginalCableModel { get; private set; } = "";
        public string BoqCableModel { get; private set; } = "";
        public string CableMeters { get; set; } = "";
        /// <summary>U1U：图上实测电缆（米），不含盘内/设备内预留。</summary>
        public string MeasuredCableMeters { get; set; } = "";
        /// <summary>盘内/箱内预留（毫米，按上游类型自动计算，只读展示）。</summary>
        public string PanelReserveMm { get; set; } = "";
        /// <summary>设备内预留（毫米，用户在清单确认窗口修改）。</summary>
        public string DeviceReserveMm { get; set; } = "";
        /// <summary>U1U 清空输入按 0 核对，预览与确认写入必须使用同一值。</summary>
        internal string EffectiveDeviceReserveMm =>
            RequireDeviceReserveMinimum && string.IsNullOrWhiteSpace(DeviceReserveMm)
                ? "0" : DeviceReserveMm;
        /// <summary>业主统一预留（毫米，全局配置，只读）。</summary>
        public string OwnerReserveMm { get; set; } = "";
        /// <summary>清单确认窗口是否显示电缆预留输入（U1F/U1U）。</summary>
        public bool CableReserveEditable { get; set; }
        /// <summary>
        /// U1U（2026-12-08 用户口径）：设备内预留最少 100mm（见
        /// <see cref="DeviceReserveMinimum"/>）。为 true 时清单确认窗在设备内预留
        /// 为 0 或低于最少值时显示提醒——提醒不自动填值、不阻止确认。
        /// </summary>
        public bool RequireDeviceReserveMinimum { get; set; }
        /// <summary>当前 CAD 设备块上读取到的 DEVICENAME 原值（不同时在窗口提示自动同步）。</summary>
        public string CurrentDeviceBlockName { get; set; } = "";
        /// <summary>U_电缆长度（领线长度）偏差高亮提醒阈值（米）。</summary>
        public double CableLengthDiffThresholdMeters { get; set; } =
            CableLengthReferencePolicy.DefaultDiffThresholdMeters;
        public FillAutoFillOptions AutoFill { get; private set; } =
            FillAutoFillOptions.Default;
        public List<FillReviewItem> Items { get; } = new List<FillReviewItem>();

        public static FillReviewData Create(MachineRow source, IEnumerable<TableFillRow> rows)
            => Create(source, rows, FillPlanningOptions.Default);

        public static FillReviewData Create(MachineRow source, IEnumerable<TableFillRow> rows,
            FillPlanningOptions options)
        {
            options = options ?? FillPlanningOptions.Default;
            MachineRow machine = CloneMachine(source);
            return Create(machine, rows, options, null);
        }

        /// <summary>
        /// Creates review data from a planning machine whose cable may already be the
        /// confirmed BOQ alias. The persisted machine copy still keeps the original
        /// workbook/device cable, while the BOQ field retains the planning alias.
        /// </summary>
        public static FillReviewData Create(MachineRow source, IEnumerable<TableFillRow> rows,
            FillPlanningOptions options, string originalCableModel)
            => Create(source, rows, options, originalCableModel,
                FillAutoFillOptions.Default);

        public static FillReviewData Create(MachineRow source, IEnumerable<TableFillRow> rows,
            FillPlanningOptions options, string originalCableModel,
            FillAutoFillOptions autoFill)
        {
            options = options ?? FillPlanningOptions.Default;
            MachineRow machine = CloneMachine(source);
            string planningCable = (machine.Cable ?? "").Trim();
            string original = FirstNonEmpty(originalCableModel, planningCable);
            string boq = FirstNonEmpty(planningCable, original);
            machine.Cable = original;
            var data = new FillReviewData
            {
                Machine = machine,
                OriginalCableModel = original,
                BoqCableModel = boq,
                AutoFill = autoFill ?? FillAutoFillOptions.Default
            };
            foreach (TableFillRow row in rows ?? Enumerable.Empty<TableFillRow>())
            {
                data.Items.Add(new FillReviewItem
                {
                    // Unmatched rows stay excluded until a fixed-catalog replacement is
                    // selected. There is no uncoded fallback because CAD and BOQ must agree.
                    Included = row.CatalogMatched,
                    Category = row.Category,
                    IsAutomaticGrounding = row.IsAutomaticGrounding,
                    Name = row.Name ?? "",
                    Description = row.Description ?? "",
                    Unit = row.Unit ?? "",
                    Quantity = row.Quantity ?? "",
                    Code = row.Code ?? "",
                    CatalogMatched = row.CatalogMatched
                });
            }
            data.CableMeters = data.CableLengthItem()?.Quantity ?? "";
            return data;
        }

        /// <summary>
        /// Creates an independent session snapshot, including a confirmed BOQ substitute.
        /// Restore Defaults must not reconstruct both cable fields from the device attribute.
        /// </summary>
        public FillReviewData Snapshot()
        {
            var snapshot = new FillReviewData
            {
                Machine = CloneMachine(Machine),
                OriginalCableModel = OriginalCableModel,
                BoqCableModel = BoqCableModel,
                CableMeters = CableMeters,
                MeasuredCableMeters = MeasuredCableMeters,
                PanelReserveMm = PanelReserveMm,
                DeviceReserveMm = DeviceReserveMm,
                OwnerReserveMm = OwnerReserveMm,
                CableReserveEditable = CableReserveEditable,
                RequireDeviceReserveMinimum = RequireDeviceReserveMinimum,
                CurrentDeviceBlockName = CurrentDeviceBlockName,
                CableLengthDiffThresholdMeters = CableLengthDiffThresholdMeters,
                AutoFill = AutoFill
            };
            foreach (FillReviewItem item in Items)
            {
                snapshot.Items.Add(new FillReviewItem
                {
                    Included = item.Included,
                    Category = item.Category,
                    IsAutomaticGrounding = item.IsAutomaticGrounding,
                    Name = item.Name ?? "",
                    Description = item.Description ?? "",
                    Unit = item.Unit ?? "",
                    Quantity = item.Quantity ?? "",
                    Code = item.Code ?? "",
                    CatalogMatched = item.CatalogMatched,
                    IsSubstitution = item.IsSubstitution,
                    SubstitutionSource = item.SubstitutionSource ?? ""
                });
            }
            return snapshot;
        }

        /// <summary>
        /// Returns the current review order with a continuous 1-based sequence. Deleted or
        /// unchecked rows leave no gaps; manual rows remain where the user added them.
        /// </summary>
        public List<TableFillRow> SelectedRows()
        {
            var selected = new List<TableFillRow>();
            foreach (FillReviewItem item in Items.Where(item =>
                item.Included && item.CatalogMatched))
            {
                TableFillRow row = item.ToTableRow();
                row.SortOrder = selected.Count + 1;
                selected.Add(row);
            }
            return selected;
        }

        public FillReviewItem CableItem()
            => Items.FirstOrDefault(item => item.Category == TableFillCategory.Cable);

        // 替代型号仍只操作 Cable 行。长度还要联动自动接地，不能按编码认领手加行。
        internal FillReviewItem CableLengthItem()
            => CableItem() ?? Items.FirstOrDefault(item => item.IsAutomaticGrounding);

        public FillReviewItem BusPlugBoxItem()
            => Items.FirstOrDefault(item => item.Category == TableFillCategory.BusPlugBox);

        /// <summary>Restores a confirmed catalog choice only for the same frame identity and supply data.</summary>
        internal void RestoreBusPlugBoxChoice(FrameInfoJsonRecord previous, BoqCatalogIndex catalog)
        {
            FillReviewItem item = BusPlugBoxItem();
            if (previous == null || item == null
                || string.IsNullOrWhiteSpace(previous.BoqBusPlugBoxCode)
                || !IdentityTextNormalizer.Equals(previous.MachineId, Machine.MachineId)
                || !CircuitIdentityKey.NameComparer.Equals(previous.DeviceName, Machine.CircuitName)
                || !string.Equals(previous.Next, Machine.Next, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(previous.Detail, Machine.Detail, StringComparison.OrdinalIgnoreCase))
                return;

            ListItem selected = catalog?.FindByCode(previous.BoqBusPlugBoxCode);
            if (selected == null || !string.Equals(selected.Category?.Trim(),
                    CategoryName(TableFillCategory.BusPlugBox), StringComparison.Ordinal)) return;
            ReplaceWithCatalogItem(item, selected, catalog);
        }

        public FillReviewItem FlexibleConduitItem()
            => Items.FirstOrDefault(item =>
                item.Category == TableFillCategory.FlexibleConduit);

        public FillReviewItem AddCatalogItem(ListItem catalogItem, string quantity)
        {
            if (catalogItem == null) throw new ArgumentNullException(nameof(catalogItem));
            if (string.IsNullOrWhiteSpace(catalogItem.Code)
                || string.IsNullOrWhiteSpace(catalogItem.Name))
                throw new ArgumentException("固定清单项目缺少项目编码或名称。", nameof(catalogItem));

            // A user-added row is manual only in how it entered the review. Its material
            // identity is copied verbatim from the database and is never user-authored.
            var item = new FillReviewItem
            {
                Included = true,
                Category = TableFillCategory.Manual,
                Name = catalogItem.Name.Trim(),
                Description = (catalogItem.Feature ?? "").Trim(),
                Unit = (catalogItem.Unit ?? "").Trim(),
                Quantity = (quantity ?? "").Trim(),
                Code = catalogItem.Code.Trim(),
                CatalogMatched = true
            };
            Items.Add(item);
            return item;
        }

        public void ReplaceWithCatalogItem(FillReviewItem item, ListItem catalogItem)
            => ReplaceWithCatalogItem(item, catalogItem, null);

        public void ReplaceWithCatalogItem(FillReviewItem item, ListItem catalogItem,
            BoqCatalogIndex catalog)
        {
            if (item == null) throw new ArgumentNullException(nameof(item));
            if (catalogItem == null) throw new ArgumentNullException(nameof(catalogItem));
            if (string.IsNullOrWhiteSpace(catalogItem.Code)
                || string.IsNullOrWhiteSpace(catalogItem.Name))
                throw new ArgumentException("固定清单项目缺少项目编码或名称。", nameof(catalogItem));

            bool wasUnmatched = !item.CatalogMatched;
            string source = FillCatalogSubstitution.SourceKey(item);
            item.Name = catalogItem.Name.Trim();
            item.Description = (catalogItem.Feature ?? "").Trim();
            item.Unit = (catalogItem.Unit ?? "").Trim();
            item.Code = catalogItem.Code.Trim();
            if (!TableFillPlanner.IsGroundingCatalogItem(catalogItem))
                item.IsAutomaticGrounding = false;
            item.CatalogMatched = true;
            item.Included = true;
            MarkSubstitution(item, source, wasUnmatched);
            if (item.Category == TableFillCategory.Cable)
            {
                string model = (catalogItem.Alias ?? catalogItem.Spec ?? "").Trim();
                BoqCableModel = model;
                // The legacy overload has no catalog index, so it can confirm the
                // cable row but cannot safely create a catalog-backed hose row.  The
                // indexed overload used by U1F/U1U performs the derived hose update.
                if (catalog == null) return;
                // A cable replacement changes the derived hose diameter as well.  Keep
                // the editable BOQ identity and the device identity separate, but make
                // the hose row follow the newly confirmed catalog cable immediately.
                SetCableModel(model, catalog, catalogItem);
            }
        }

        /// <summary>
        /// D-060：原本未匹配的行被选了固定清单项目 = 一条替代，记住被替代的原始
        /// 身份，写盘时随之落 frameinfo_json。原本就匹配的行换成别的项目不算替代。
        /// </summary>
        private static void MarkSubstitution(FillReviewItem item, string source,
            bool wasUnmatched)
        {
            if (!wasUnmatched) return;
            item.IsSubstitution = true;
            item.SubstitutionSource = source;
        }

        /// <summary>
        /// 把电缆行指定为设备接地行（固定清单 8.5「设备接地独立连接」）。规划器只在
        /// 电缆型号本身是裸单芯（1*16 等）时走接地规则；这里补的是它管不到的情形——
        /// 台账没填电缆型号（或型号清单里没有）的回路，用户在待选页里把这条电缆行
        /// 指定为接地。指定记为替代项随 frameinfo_json 落盘，U1U 沿用（D-060）。
        /// 8.5 没有类别，不走 <see cref="ReplaceWithCatalogItem"/> 的类别口径；行的
        /// 类别仍是电缆——电缆米数、预留和长度输入都还认这一行。返回 false =
        /// <paramref name="grounding"/> 不是清单里的 8.5。
        /// </summary>
        internal bool TryApplyGroundingCable(FillReviewItem item, ListItem grounding)
        {
            if (item == null || !TableFillPlanner.IsGroundingCatalogItem(grounding)) return false;
            // 行上已带着替代标记（先前为别的项目选过替代）时沿用最初的原始身份：
            // U1U 重新规划出的正是那条原始行。
            string source = item.IsSubstitution
                && !string.IsNullOrWhiteSpace(item.SubstitutionSource)
                ? item.SubstitutionSource : FillCatalogSubstitution.SourceKey(item);
            ApplyGrounding(item, grounding);
            // 不论原先是否匹配都记：原本自然匹配的电缆行被改成接地，U1U 重新规划出
            // 的还是那条匹配行，要靠这条记录才知道用户已把它指定为接地。
            item.IsSubstitution = true;
            item.SubstitutionSource = source;
            return true;
        }

        private void ApplyGrounding(FillReviewItem cable, ListItem grounding)
        {
            cable.Name = string.IsNullOrWhiteSpace(grounding.Name)
                ? "设备接地独立连接" : grounding.Name.Trim();
            cable.Description = string.IsNullOrWhiteSpace(grounding.Feature)
                ? "1.名称:设备独立接地连接" : grounding.Feature.Trim();
            cable.Unit = string.IsNullOrWhiteSpace(grounding.Unit) ? "m" : grounding.Unit.Trim();
            cable.Code = grounding.Code.Trim();
            cable.CatalogMatched = true;
            cable.Included = true;
            BoqCableModel = cable.Name;
            // 接地线没有软管：随原电缆型号推出来的软管行一并撤掉。
            Machine.Dia = "";
            FillReviewItem flexible = FlexibleConduitItem();
            if (flexible != null) RemoveItem(flexible);
        }

        public bool RemoveItem(FillReviewItem item)
            => item != null && Items.Remove(item);

        public bool RemoveManualItem(FillReviewItem item)
            => item != null && item.Category == TableFillCategory.Manual
                && RemoveItem(item);

        public void SetCableModel(string model)
            => SetCableModel(model, null);

        public void SetCableModel(string model, BoqCatalogIndex catalog)
        {
            string value = (model ?? "").Trim();
            BoqCableModel = value;
            FillReviewItem cable = CableItem();
            if (cable == null) return;

            ListItem matched = catalog?.FindCable(value);
            SetCableModel(value, catalog, matched);
        }

        private void SetCableModel(string model, BoqCatalogIndex catalog,
            ListItem explicitMatch)
        {
            string value = (model ?? "").Trim();
            BoqCableModel = value;
            FillReviewItem cable = CableItem();
            if (cable == null) return;

            ListItem matched = explicitMatch ?? catalog?.FindCable(value);
            bool wasUnmatched = !cable.CatalogMatched;
            string source = FillCatalogSubstitution.SourceKey(cable);
            cable.Name = string.IsNullOrWhiteSpace(matched?.Name)
                ? "电缆" : matched.Name;
            cable.Description = string.IsNullOrWhiteSpace(matched?.Feature)
                ? (value.Length > 0
                    ? string.Format(FillTemplates.CableDesc, value)
                    : "1.名称:电缆")
                : matched.Feature;
            cable.Unit = string.IsNullOrWhiteSpace(matched?.Unit) ? "M" : matched.Unit;
            cable.Code = matched?.Code ?? "";
            cable.CatalogMatched = matched != null;
            cable.Included = matched != null;
            MarkSubstitution(cable, source, wasUnmatched && matched != null);

            // The fixed hose map is keyed by the confirmed cable alias/core model.  When
            // the cable was unknown, the initial plan has no hose row; after a user picks
            // a known cable we create/rematch it so a valid Ruanguan length is not lost.
            if (matched != null && FlexibleConduitCableMap.TryGetDiameter(
                    matched.Alias ?? value, out string diameter))
            {
                Machine.Dia = diameter;
                if (AutoFill.FlexibleConduit)
                    SetFlexibleConduitDiameter(diameter, catalog,
                        FillPlanningOptions.Default);
                else
                {
                    FillReviewItem flexible = FlexibleConduitItem();
                    if (flexible != null) RemoveItem(flexible);
                }
            }
        }

        public void SetCableMeters(string meters)
        {
            CableMeters = (meters ?? "").Trim();
            FillReviewItem cable = CableLengthItem();
            if (cable != null) cable.Quantity = CableMeters;
        }

        /// <summary>
        /// 按「实测 + 盘内/箱内 + 设备内 + 业主预留」重新计算清单电缆长度（米）。
        /// U1F/U1U 的清单确认窗口会调用；解析失败时不动 CableMeters。
        /// </summary>
        public void SyncCableReserveMeters()
        {
            if (!CableReserveEditable) return;
            string input = EffectiveDeviceReserveMm;
            if (string.IsNullOrWhiteSpace(input)
                || !(DeviceReserveMinimum.TryParseReserve(input) is double device)
                || !TryParse(MeasuredCableMeters, out double measured)
                || !TryParse(PanelReserveMm, out double panel)
                || !TryParse(OwnerReserveMm, out double owner)) return;
            double total = measured + (panel + device + owner) / 1000d;
            if (total < 0d || double.IsNaN(total) || double.IsInfinity(total)) return;
            SetCableMeters(TextFormatter.FormatNum(total));
        }

        private static bool TryParse(string value, out double result)
            => double.TryParse((value ?? "").Trim(), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out result)
                || double.TryParse((value ?? "").Trim(),
                    System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.CurrentCulture, out result);

        public FillReviewItem SetFlexibleConduitDiameter(
            string diameter, List<ListItem> catalogItems)
            => SetFlexibleConduitDiameter(diameter, new BoqCatalogIndex(catalogItems),
                FillPlanningOptions.Default);

        public FillReviewItem SetFlexibleConduitDiameter(string diameter,
            BoqCatalogIndex catalog, FillPlanningOptions options)
        {
            catalog = catalog ?? new BoqCatalogIndex(null);
            options = options ?? FillPlanningOptions.Default;
            string sourceValue = (diameter ?? "").Trim();
            string normalized = ConduitDiameter.NormalizeOrEmpty(sourceValue);
            string value = normalized.Length > 0 ? normalized : sourceValue;
            Machine.Dia = value;
            FillReviewItem flexible = FlexibleConduitItem();
            if (value.Length == 0)
            {
                if (flexible != null) RemoveItem(flexible);
                return null;
            }
            if (flexible == null)
            {
                TableFillRow generated = TableFillPlanner.BuildFlexibleConduitRow(
                    value, catalog, options);
                flexible = new FillReviewItem
                {
                    Included = generated.CatalogMatched,
                    Category = TableFillCategory.FlexibleConduit,
                    Name = generated.Name,
                    Description = generated.Description,
                    Unit = generated.Unit,
                    Quantity = generated.Quantity,
                    Code = generated.Code,
                    CatalogMatched = generated.CatalogMatched
                };
                Items.Add(flexible);
                return flexible;
            }

            string quantity = flexible.Quantity;
            TableFillRow planned = TableFillPlanner.BuildFlexibleConduitRow(
                value, catalog, options);
            flexible.Name = planned.Name;
            flexible.Description = planned.Description;
            flexible.Unit = planned.Unit;
            flexible.Code = planned.Code;
            flexible.CatalogMatched = planned.CatalogMatched;
            flexible.Quantity = quantity;
            flexible.Included = planned.CatalogMatched;
            // 直径变了就是另一条原始行：按旧直径确认的替代不能挂到新直径上。
            flexible.IsSubstitution = false;
            flexible.SubstitutionSource = "";
            return flexible;
        }

        public static string CategoryName(TableFillCategory category)
        {
            switch (category)
            {
                case TableFillCategory.Cable: return "电缆";
                case TableFillCategory.Bridge: return "桥架";
                case TableFillCategory.RigidConduit: return "线管";
                case TableFillCategory.FlexibleConduit: return "软管";
                case TableFillCategory.BusPlugBox: return "母线插接箱";
                case TableFillCategory.Breaker: return "断路器";
                case TableFillCategory.Panel: return "电盘";
                case TableFillCategory.OutletPanel: return "插座盘";
                case TableFillCategory.Outlet: return "插座";
                case TableFillCategory.Manual: return "手动添加";
                default: return category.ToString();
            }
        }

        private static MachineRow CloneMachine(MachineRow source)
        {
            source = source ?? new MachineRow();
            return new MachineRow
            {
                Region = source.Region,
                MachineId = source.MachineId,
                CircuitName = source.CircuitName,
                Batch = source.Batch,
                Cable = source.Cable,
                Fr = source.Fr,
                Detail = source.Detail,
                Seq = source.Seq,
                Dia = source.Dia,
                Next = source.Next,
                DownstreamAxis = source.DownstreamAxis,
                UpstreamAxis = source.UpstreamAxis,
                DeviceFloor = source.DeviceFloor,
                PanelFloor = source.PanelFloor,
                FacilitySwitch = source.FacilitySwitch,
                CableLength = source.CableLength
            };
        }

        private static string FirstNonEmpty(params string[] values)
            => values?.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))?.Trim() ?? "";
    }
}
