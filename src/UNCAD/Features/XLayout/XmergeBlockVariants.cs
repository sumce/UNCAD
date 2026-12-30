using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;
using CadException = Autodesk.AutoCAD.Runtime.Exception;

namespace UNCAD.Features.XLayout
{
    internal static partial class XmergeService
    {
        // AutoCAD MangleName 可生成 $0$name。UNCAD 的图框、设备和标注读者
        // 识别 name$0$。只处理本次映射新克隆的块，绝不重命名宿主原有定义。
        private static void NormalizeClonedBlockNames(Database database, Transaction transaction,
            IdMapping mapping)
        {
            var blocks = (BlockTable)transaction.GetObject(database.BlockTableId, OpenMode.ForRead);
            RXClass definitionClass = RXObject.GetClass(typeof(BlockTableRecord));
            foreach (IdPair pair in mapping)
            {
                if (!pair.IsCloned || pair.Value.IsNull || !pair.Value.IsValid
                    || pair.Value.ObjectClass != definitionClass) continue;
                var record = (BlockTableRecord)transaction.GetObject(pair.Value, OpenMode.ForRead);
                if (!Eligible(record) || !record.Name.StartsWith("$", StringComparison.Ordinal))
                    continue;
                string name = LogicalName(record.Name);
                if (name.Length == 0 || name == record.Name || name[0] == '*') continue;
                string alias = blocks.Has(name) ? NextMangledBlockName(blocks, name) : name;
                record.UpgradeOpen();
                record.Name = alias;
            }
        }

        private static bool Eligible(BlockTableRecord block)
            => !block.IsAnonymous && !block.IsLayout && !block.IsFromExternalReference
                && !block.IsDependent;

        /// <summary>
        /// 只为本批实际发生冲突的块记录已经通过校验的独立版本。形状只用来选
        /// 尝试复用的名称，绝不替代 ValidateClones 对当前文件的完整检查。
        /// </summary>
        private sealed class BlockVariants
        {
            private sealed class Variant
            {
                internal string Name;
                internal bool Dynamic;
                internal string[] Geometry;
            }

            private readonly Dictionary<string, List<Variant>> _byName =
                new Dictionary<string, List<Variant>>(StringComparer.OrdinalIgnoreCase);

            internal void Remember(ObjectId sourceId, IdMapping mapping, Transaction target)
            {
                if (sourceId.IsNull) return;
                try
                {
                    using var tr = sourceId.Database.TransactionManager.StartOpenCloseTransaction();
                    if (!(tr.GetObject(sourceId, OpenMode.ForRead) is BlockReference block)
                        || block is Table) return;
                    var id = block.IsDynamicBlock ? block.DynamicBlockTableRecord : block.BlockTableRecord;
                    var definition = (BlockTableRecord)tr.GetObject(id, OpenMode.ForRead);
                    if (!Eligible(definition) || LogicalName(definition.Name) != definition.Name) return;
                    IdPair pair = mapping[id];
                    if (!pair.IsCloned || pair.Value.IsNull) return;
                    var clone = (BlockTableRecord)target.GetObject(pair.Value, OpenMode.ForRead);
                    string name = definition.Name;
                    if (clone.Name == name || LogicalName(clone.Name) != name) return;
                    string[] geometry = Geometry(tr, id);
                    if (geometry.Length == 0) return;
                    if (!_byName.TryGetValue(name, out var variants))
                        _byName.Add(name, variants = new List<Variant>());
                    if (!variants.Any(v => v.Dynamic == definition.IsDynamicBlock
                        && v.Geometry.SequenceEqual(geometry)))
                        variants.Add(new Variant { Name = clone.Name,
                            Dynamic = definition.IsDynamicBlock, Geometry = geometry });
                }
                catch (CadException ex) when (ex.ErrorStatus != ErrorStatus.UserBreak)
                {
                    // 可选的复用索引。未能安全获取定义时，后续文件仍走原生冲突隔离。
                }
            }

            internal int Apply(Database source)
            {
                if (_byName.Count == 0) return 0;
                int count = 0;
                try
                {
                    using var tr = source.TransactionManager.StartTransaction();
                    var blocks = (BlockTable)tr.GetObject(source.BlockTableId, OpenMode.ForRead);
                    foreach (var entry in _byName)
                    {
                        if (!blocks.Has(entry.Key)) continue;
                        var definition = (BlockTableRecord)tr.GetObject(blocks[entry.Key], OpenMode.ForRead);
                        if (!Eligible(definition)) continue;
                        string[] geometry = Geometry(tr, definition.ObjectId);
                        var match = entry.Value.FirstOrDefault(v => v.Dynamic == definition.IsDynamicBlock
                            && v.Geometry.SequenceEqual(geometry));
                        if (match == null || blocks.Has(match.Name)) continue;
                        // 只在即将释放的源侧库里改名，不保存源 DWG。
                        definition.UpgradeOpen();
                        definition.Name = match.Name;
                        ++count;
                    }
                    tr.Commit();
                    return count;
                }
                catch (CadException ex) when (ex.ErrorStatus != ErrorStatus.UserBreak)
                {
                    // 侧库改名事务已撤销。原名的克隆和校验照常执行。
                    return 0;
                }
            }

            private static string[] Geometry(Transaction transaction, ObjectId id)
                => EntitySnapshot.CaptureStaticGeometry(transaction, id,
                    new Dictionary<ObjectId, string[]>());
        }
    }
}
