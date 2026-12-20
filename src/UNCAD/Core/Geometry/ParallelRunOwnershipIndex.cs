using System;
using System.Collections.Generic;
using System.Linq;

namespace UNCAD.Core.Geometry
{
    /// <summary>
    /// D-050：同种标注内，以成员反查原趟。冲突或不完整的旧趟禁止局部覆盖。
    /// 调用方只传入有归属的输出，不能从图层、颜色或邻近关系补造成员。
    /// </summary>
    internal sealed class ParallelRunOwnershipIndex
    {
        private static readonly StringComparer Handles = StringComparer.OrdinalIgnoreCase;
        private readonly Dictionary<string, IReadOnlyList<string>> _owners =
            new Dictionary<string, IReadOnlyList<string>>(Handles);
        private readonly HashSet<string> _ambiguous = new HashSet<string>(Handles);

        internal void Register(IReadOnlyList<string> members, bool valid)
        {
            if (members == null || members.Count == 0) return;
            foreach (string member in members)
            {
                if (!_owners.TryGetValue(member, out IReadOnlyList<string> existing))
                    _owners.Add(member, members);
                else if (!existing.SequenceEqual(members, Handles))
                    _ambiguous.Add(member);
                if (!valid) _ambiguous.Add(member);
            }
        }

        internal bool TryExpand(string handle, out IReadOnlyList<string> members)
        {
            if (!_owners.TryGetValue(handle, out members))
                members = new[] { handle };
            // A+B 与 B+C 冲突时，即使只选了 A 或 C 也不能重做其中一趟。
            return !members.Any(_ambiguous.Contains);
        }

        /// <summary>成员删除、退化、分叉或断开都会使规划结果只含部分旧成员。</summary>
        internal bool CoversPreviousRun(ParallelRun run, out string missing)
        {
            var planned = new HashSet<string>(run.Members.Select(m => m.Handle), Handles);
            foreach (string handle in planned)
                if (_owners.TryGetValue(handle, out IReadOnlyList<string> required))
                    foreach (string member in required)
                        if (!planned.Contains(member))
                        {
                            missing = member;
                            return false;
                        }
            missing = "";
            return true;
        }
    }
}
