using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.DatabaseServices;
using UNCAD.Cad.Frame;
using UNCAD.Core.Fill;
using UNCAD.Core.Search;
using UNCAD.Core.Text;
using CadException = Autodesk.AutoCAD.Runtime.Exception;

namespace UNCAD.Cad.Search
{
    /// <summary>在 CAD 线程一次遍历当前空间或指定选区。只读可见内容，不加载外部参照或解析图框历史。</summary>
    internal sealed class DrawingSearchReader
    {
        private readonly Transaction _tr;
        private readonly DrawingSearchSnapshot _snapshot;
        private readonly Dictionary<ObjectId, string> _layers = new Dictionary<ObjectId, string>();
        private readonly Dictionary<ObjectId, ObjectId[]> _members = new Dictionary<ObjectId, ObjectId[]>();
        private readonly HashSet<ObjectId> _ancestors = new HashSet<ObjectId>();
        private readonly HashSet<ObjectId> _frozen = new HashSet<ObjectId>();

        private DrawingSearchReader(Transaction tr, DrawingSearchSnapshot snapshot)
        {
            _tr = tr;
            _snapshot = snapshot;
            if (!snapshot.Viewport.IsNull && Open(snapshot.Viewport) is Viewport viewport)
                foreach (ObjectId layerId in viewport.GetFrozenLayers()) _frozen.Add(layerId);
        }

        internal static DrawingSearchSnapshot Read(CadContext ctx, ObjectId[] selection = null)
        {
            var snapshot = new DrawingSearchSnapshot(ctx.CurrentSpaceId, ctx.Ed.CurrentViewportObjectId);
            using (Transaction tr = ctx.Db.TransactionManager.StartOpenCloseTransaction())
            {
                var reader = new DrawingSearchReader(tr, snapshot);
                if (selection == null)
                {
                    var space = (BlockTableRecord)reader.Open(snapshot.Space);
                    foreach (ObjectId id in space) reader.ReadRoot(id);
                }
                else
                {
                    // 空选区不是全图。刷新时，原选区中已删除的对象也不能导致意外扩大范围。
                    foreach (ObjectId id in new HashSet<ObjectId>(selection)) reader.ReadRoot(id);
                }
                tr.Commit();
            }
            return snapshot;
        }

        private DBObject Open(ObjectId id) => _tr.GetObject(id, OpenMode.ForRead);

        private static bool MaySkip(CadException exception)
            => exception.ErrorStatus != Autodesk.AutoCAD.Runtime.ErrorStatus.UserBreak;

        private void ReadRoot(ObjectId id)
        {
            try
            {
                if (!id.IsValid || id.IsErased)
                {
                    _snapshot.Skip("对象无效或已删除");
                    return;
                }
                if (!(Open(id) is Entity entity))
                {
                    _snapshot.Skip("不支持的非实体对象");
                    return;
                }
                if (entity.OwnerId != _snapshot.Space)
                {
                    _snapshot.Skip("对象不在当前空间");
                    return;
                }
                // 布局的 1 号视口由 CAD 管理，不是用户可以选取的图纸对象。
                if (entity is Viewport vp && vp.Number == 1) return;
                if (entity is BlockReference block && !(entity is Table) && IsMetadata(block.Name)) return;
                string layer = VisibleLayer(entity, "");
                if (layer == null) return;
                var context = new Context(id, id.Handle.ToString(), layer, "", Array.Empty<ObjectId>());
                _snapshot.Objects++;
                Add(context, entity, SearchField.Layer, layer, entity.GetRXClass().DxfName);
                ReadEntity(entity, context);
            }
            catch (CadException ex) when (MaySkip(ex))
            { _snapshot.Skip("对象读取失败"); }
        }

        // 块内 0 层对象随插入所在层显示。图层过滤按顶层对象，结果文字标出实际所在层。
        private string VisibleLayer(Entity entity, string parent)
        {
            if (!entity.Visible)
            {
                _snapshot.Exclude("对象不可见");
                return null;
            }
            ObjectId id = entity.LayerId;
            if (!_layers.TryGetValue(id, out string name))
            {
                var layer = (LayerTableRecord)Open(id);
                name = layer.IsFrozen || layer.IsOff || _frozen.Contains(id) ? null : layer.Name;
                _layers.Add(id, name);
            }
            if (name == null) _snapshot.Exclude("图层关闭或冻结");
            return name == "0" && parent.Length > 0 ? parent : name;
        }

        /// <summary>当前插入路径及结果所需的显示字段，所有同级文字复用路径。</summary>
        private readonly struct Context
        {
            internal Context(ObjectId root, string handle, string layer, string block, ObjectId[] path)
            {
                Root = root;
                Handle = handle;
                Layer = layer;
                Block = block;
                Path = path;
            }

            internal ObjectId Root { get; }
            internal string Handle { get; }
            internal string Layer { get; }
            internal string Block { get; }
            internal ObjectId[] Path { get; }
        }

        private void Add(Context context, Entity entity, SearchField field, string value, string source,
            int row = -1, int column = -1)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            if (context.Block.Length > 0)
                source = source.Length == 0 ? context.Block : context.Block + " · " + source;
            _snapshot.Add(new SearchItem(field, value, context.Layer, source, context.Handle),
                new SearchTarget(context.Root, entity.ObjectId, context.Path, row, column));
        }

        private void ReadEntity(Entity entity, Context context)
        {
            // Table 继承 BlockReference，AttributeDefinition 继承 DBText，必须先辨认子类。
            switch (entity)
            {
                case ProxyEntity _:
                    _snapshot.Skip("不支持读取代理对象内容");
                    break;
                case Table table:
                    ReadCells(table, context);
                    break;
                case BlockReference block:
                    ReadInsert(block, context);
                    break;
                case AttributeDefinition definition:
                    if (!definition.Constant || FrameInfoJsonBlockReader.IsJsonTag(definition.Tag)) break;
                    if (definition.Invisible)
                    {
                        _snapshot.Exclude("常量块属性不可见");
                        break;
                    }
                    string text = definition.TextString;
                    if (definition.IsMTextAttributeDefinition)
                        using (MText mt = definition.MTextAttributeDefinition) text = mt?.Text ?? text;
                    Add(context, definition, SearchField.Attribute, text, definition.Tag);
                    break;
                case DBText single:
                    Add(context, entity, SearchField.Text, single.TextString, "单行文字");
                    break;
                case MText multi:
                    Add(context, entity, SearchField.Text, multi.Text, "多行文字");
                    break;
                case Dimension dimension:
                    Add(context, entity, SearchField.Annotation, DimensionLabel(dimension), "尺寸标注");
                    break;
                case MLeader leader when leader.ContentType == ContentType.MTextContent:
                    using (MText mt = leader.MText)
                        Add(context, entity, SearchField.Annotation, mt?.Text, "多重引线");
                    break;
                case MLeader _:
                    _snapshot.Skip("不支持的非文字多重引线内容");
                    break;
            }
        }

        private string DimensionLabel(Dimension dimension)
        {
            if (DimensionTextFormatter.IsSuppressed(dimension.DimensionText)) return "";
            // AutoCAD 2022 对在库标注求 Measurement 会发出 ObjectModified，即使按只读打开。
            // 读取已排版的图面文字，同时保留真实样式、单位和人工覆盖，不重算原标注。
            ObjectId id = dimension.DimBlockId;
            if (!id.IsNull && id.IsValid && !id.IsErased && Open(id) is BlockTableRecord graphics)
            {
                var lines = new List<string>();
                foreach (ObjectId child in graphics)
                {
                    DBObject part = Open(child);
                    if (part is MText multi && multi.Visible) lines.Add(multi.Text);
                    else if (part is DBText single && single.Visible) lines.Add(single.TextString);
                }
                return string.Join(" ", lines);
            }
            // 刚创建的尺寸可能还没有图形块，只能在脱离图纸的副本上格式化。
            using (var copy = (Dimension)dimension.Clone())
                return TextParser.CleanMText(copy.FormatMeasurement(copy.Measurement, copy.DimensionText));
        }

        private void ReadCells(Table table, Context context)
        {
            int rows = table.Rows.Count, columns = table.Columns.Count;
            for (int r = 0; r < rows; r++)
            for (int c = 0; c < columns; c++)
            {
                try
                {
                    Cell cell = table.Cells[r, c];
                    string value = cell.GetTextString(FormatOption.IgnoreMtextFormat);
                    if (string.IsNullOrWhiteSpace(value)) continue;
                    CellRange merged = cell.GetMergeRange();
                    if (merged != null && merged.TopRow >= 0
                        && (merged.TopRow != r || merged.LeftColumn != c)) continue;
                    Add(context, table, SearchField.Cell, value, $"第 {r + 1} 行 · 第 {c + 1} 列", r, c);
                }
                catch (CadException ex) when (MaySkip(ex))
                { _snapshot.Skip("表格单元格读取失败"); }
            }
        }

        private void ReadInsert(BlockReference block, Context context)
        {
            if (!(Open(block.BlockTableRecord) is BlockTableRecord definition))
            {
                _snapshot.Skip("块定义无效");
                return;
            }
            if (definition.IsFromExternalReference || definition.IsFromOverlayReference)
            {
                _snapshot.Skip("外部参照内容不在检索范围内");
                return;
            }
            var original = block.IsDynamicBlock
                ? (BlockTableRecord)Open(block.DynamicBlockTableRecord) : definition;
            string name = original.Name;
            if (IsMetadata(name)) return;
            if (!original.IsAnonymous) Add(context, block, SearchField.Block, name, "块参照");
            string label = original.IsAnonymous ? "匿名块" : name;
            foreach (ObjectId id in block.AttributeCollection)
            {
                try
                {
                    if (!(Open(id) is AttributeReference attribute))
                    {
                        _snapshot.Skip("块属性无效");
                        continue;
                    }
                    if (FrameInfoJsonBlockReader.IsJsonTag(attribute.Tag)) continue;
                    if (attribute.Invisible)
                    {
                        _snapshot.Exclude("块属性不可见");
                        continue;
                    }
                    string layer = VisibleLayer(attribute, context.Layer);
                    if (layer == null) continue;
                    string text = attribute.TextString;
                    if (attribute.IsMTextAttribute)
                        using (MText mt = attribute.MTextAttribute) text = mt?.Text ?? text;
                    // 属性参照已经在插入的父坐标系内，不能再乘本层的 BlockTransform。
                    var attr = new Context(context.Root, context.Handle, layer, label, context.Path);
                    Add(attr, attribute, SearchField.Attribute, text, attribute.Tag);
                }
                catch (CadException ex) when (MaySkip(ex))
                { _snapshot.Skip("块属性读取失败"); }
            }

            // 动态块只读当前实例的匿名定义。循环或异常深的块定义不能拖垮整个图纸的扫描。
            if (context.Path.Length >= 32 || !_ancestors.Add(definition.ObjectId))
            {
                _snapshot.Skip(context.Path.Length >= 32 ? "块嵌套过深" : "块循环引用");
                return;
            }
            try
            {
                ObjectId[] members = Members(definition);
                if (members.Length == 0) return;
                var path = new ObjectId[context.Path.Length + 1];
                Array.Copy(context.Path, path, context.Path.Length);
                path[path.Length - 1] = block.ObjectId;
                foreach (ObjectId id in members)
                {
                    try
                    {
                        var member = (Entity)Open(id);
                        string layer = VisibleLayer(member, context.Layer);
                        if (layer != null)
                            ReadEntity(member, new Context(context.Root, context.Handle, layer, label, path));
                    }
                    catch (CadException ex) when (MaySkip(ex))
                    { _snapshot.Skip("嵌套块成员读取失败"); }
                }
            }
            finally { _ancestors.Remove(definition.ObjectId); }
        }

        private static bool IsMetadata(string name)
            => string.Equals(BlockNameNormalizer.RemoveMangledSuffix(name),
                FrameInfoJsonBlockReader.DefinitionName, StringComparison.OrdinalIgnoreCase);

        private ObjectId[] Members(BlockTableRecord definition)
        {
            if (_members.TryGetValue(definition.ObjectId, out ObjectId[] cached)) return cached;
            var ids = new List<ObjectId>();
            foreach (ObjectId id in definition)
            {
                try
                {
                    if (!id.IsValid || id.IsErased || !(Open(id) is Entity member))
                        _snapshot.Skip("嵌套块成员无效");
                    else if (member is DBText or MText or Dimension or MLeader or BlockReference or ProxyEntity)
                        ids.Add(id);
                }
                catch (CadException ex) when (MaySkip(ex))
                { _snapshot.Skip("块定义成员读取失败"); }
            }
            return _members[definition.ObjectId] = ids.ToArray();
        }
    }
}
