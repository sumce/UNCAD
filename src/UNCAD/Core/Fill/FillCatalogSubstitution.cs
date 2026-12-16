using System;
using System.Collections.Generic;
using System.Linq;
using UNCAD.Core.Excel;
using UNCAD.Core.Text;

namespace UNCAD.Core.Fill
{
    /// <summary>
    /// 全类别清单替代（D-060）：用户在 U1F/U1U 清单确认窗（或批量选择窗）里为
    /// 「未匹配固定清单」的原始行选定的固定清单项。确认时记在
    /// <see cref="FillReviewItem.IsSubstitution"/> 上，写盘时进 frameinfo_json 的
    /// substitutions；U1U 重新规划出同一条未匹配行时直接沿用，不再重复询问。
    /// 此前只有电缆（cable.boq）与母线插接箱（cable.busPlugBoxCode）落盘，
    /// 线管/软管/插座/断路器/电盘等类别的替代每次 U1U 都要重选（现场报告：
    /// U1F 已经选好，U1U 又让选）。纯 Core 判定，无 CAD/IO。
    /// </summary>
    public static class FillCatalogSubstitution
    {
        /// <summary>
        /// 未匹配行的身份：规划器给出的原始名称 + 描述。未匹配行的名称与描述就是
        /// 规划器的兜底文本，里面带着未匹配的规格/型号/额定值（如
        /// 「1.名称:镀锌穿线管38mm」）；同一图框、同一输入重新规划必然复现，所以
        /// 它能把 U1U 新规划出的行和上次确认的替代对上。规格变了就对不上——照旧
        /// 询问，不猜。
        /// </summary>
        public static string SourceKey(FillReviewItem item)
        {
            if (item == null) return "";
            return (item.Name ?? "").Trim() + "|" + (item.Description ?? "").Trim();
        }

        /// <summary>
        /// 把确认后的清单折算成落盘的替代项：只收「原为未匹配、用户选了固定清单
        /// 项目」的行。同一原始行被再次替换时以后面的选择为准。
        /// </summary>
        public static List<FrameInfoJsonSubstitution> FromReview(FillReviewData review)
        {
            var result = new List<FrameInfoJsonSubstitution>();
            if (review?.Items == null) return result;
            foreach (FillReviewItem item in review.Items)
            {
                // 母线插接箱走专用字段 cable.busPlugBoxCode：D-015 的恢复条件更严
                // （上游类型与配电信息都不变才沿用），这里不重复记录、不接管。
                if (item.Category == TableFillCategory.BusPlugBox) continue;
                if (!item.IsSubstitution || !item.CatalogMatched
                    || string.IsNullOrWhiteSpace(item.Code)
                    || string.IsNullOrWhiteSpace(item.SubstitutionSource)) continue;
                string category = item.Category.ToString();
                result.RemoveAll(existing => string.Equals(existing.Category,
                    category, StringComparison.Ordinal)
                    && string.Equals(existing.Source, item.SubstitutionSource,
                        StringComparison.Ordinal));
                result.Add(new FrameInfoJsonSubstitution
                {
                    Category = category,
                    Source = item.SubstitutionSource,
                    Code = item.Code.Trim()
                });
            }
            if (result.Count > FrameInfoJsonCodec.MaxSubstitutions)
                result = result.Take(FrameInfoJsonCodec.MaxSubstitutions).ToList();
            return result;
        }

        /// <summary>
        /// 按上一次写入的记录恢复替代项：重新规划出的未匹配行若与记录里某条替代的
        /// 类别和原始身份一致，且清单编码仍对应同类别的有效项目，就直接沿用。
        /// 返回本次恢复的行（空 = 没有可沿用的）。以下情况一律不恢复、照旧询问：
        /// 记录不属于本机台/本回路（复制框的外来 JSON 在读取阶段已被拒）、规格
        /// 变了（原始身份对不上）、清单里该项目已删除或改了类别。母线插接箱不在此
        /// 处理——它由 <see cref="FillReviewData.RestoreBusPlugBoxChoice"/> 按专用字段
        /// 和更严的条件（D-015）恢复。
        /// </summary>
        public static List<FillReviewItem> Restore(FillReviewData review,
            FrameInfoJsonRecord previous, BoqCatalogIndex catalog,
            IReadOnlyList<MachineRow> machineRows = null)
        {
            var restored = new List<FillReviewItem>();
            if (review?.Machine == null || previous == null || catalog == null
                || previous.Substitutions == null
                || previous.Substitutions.Count == 0)
                return restored;
            // 与母线插接箱恢复同口径：记录必须属于本机台/本回路。
            if (!IdentityTextNormalizer.Equals(previous.MachineId,
                    review.Machine.MachineId)
                || !IdentityTextNormalizer.Equals(previous.DeviceName,
                    review.Machine.CircuitName))
                return restored;
            // D-056: an upstream change can mean a different same-name circuit.
            // Only a unique name in this snapshot proves a legitimate re-home.
            if (!CanReuseUpstream(previous, review.Machine, machineRows))
                return restored;
            // 替换电缆会连带增删软管行，所以要一轮一轮来：每轮先定格当前待恢复的行，
            // 直到某一轮没有新的恢复为止（每恢复一行它的原始身份就变了，必然终止）。
            // 电缆行匹配与否都看：用户可以把一条自然匹配的电缆行指定为设备接地
            // （8.5），U1U 重新规划出的还是那条匹配行，要靠记录才知道已指定为接地。
            while (true)
            {
                int before = restored.Count;
                foreach (FillReviewItem item in review.Items
                    .Where(item => (item.RequiresCatalogConfirmation
                            || item.Category == TableFillCategory.Cable)
                        && item.Category != TableFillCategory.BusPlugBox).ToList())
                {
                    string category = item.Category.ToString();
                    string source = SourceKey(item);
                    FrameInfoJsonSubstitution saved = previous.Substitutions
                        .FirstOrDefault(candidate => candidate != null
                            && !string.IsNullOrWhiteSpace(candidate.Code)
                            && string.Equals(candidate.Category, category,
                                StringComparison.Ordinal)
                            && string.Equals((candidate.Source ?? "").Trim(), source,
                                StringComparison.Ordinal));
                    if (saved == null) continue;
                    ListItem selected = catalog.FindByCode(saved.Code);
                    if (selected == null) continue;
                    if (TableFillPlanner.IsGroundingCatalogItem(selected))
                    {
                        // 设备接地项（8.5）没有类别：按接地规则整行换掉，不做类别校验。
                        if (review.TryApplyGroundingCable(item, selected))
                            restored.Add(item);
                        continue;
                    }
                    // 清单项目已删除或改了类别：视为失效，不猜。
                    if (!string.Equals((selected.Category ?? "").Trim(),
                        FillReviewData.CategoryName(item.Category),
                        StringComparison.Ordinal)) continue;
                    review.ReplaceWithCatalogItem(item, selected, catalog);
                    restored.Add(item);
                }
                if (restored.Count == before) return restored;
            }
        }

        private static bool CanReuseUpstream(FrameInfoJsonRecord previous,
            MachineRow picked, IReadOnlyList<MachineRow> machineRows)
        {
            string oldFeed = CircuitIdentityKey.UpstreamKey(previous.Fr);
            string newFeed = CircuitIdentityKey.UpstreamKey(picked.Fr);
            if (oldFeed.Length != 0 && oldFeed == newFeed) return true;
            // Older callers with no workbook can only establish exact equality.
            if (machineRows == null) return oldFeed == newFeed;
            var candidates = machineRows.Where(row => row != null
                && IdentityTextNormalizer.Equals(row.MachineId, picked.MachineId)
                && IdentityTextNormalizer.Equals(row.CircuitName, picked.CircuitName))
                .Take(2).ToList();
            return candidates.Count == 1 && CircuitIdentityKey.UpstreamKey(
                candidates[0].Fr) == newFeed;
        }

        /// <summary>按类别计数的人读摘要（如「线管 1 项、软管 1 项」），供命令行说明用。</summary>
        public static string Describe(IEnumerable<FillReviewItem> items)
            => string.Join("、", (items ?? Enumerable.Empty<FillReviewItem>())
                .GroupBy(item => FillReviewData.CategoryName(item.Category))
                .Select(group => group.Key + " " + group.Count() + " 项"));
    }
}
