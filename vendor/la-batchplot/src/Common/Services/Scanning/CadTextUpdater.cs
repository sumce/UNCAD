using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
#if ZWCAD
using ZwSoft.ZwCAD.ApplicationServices;
using ZwSoft.ZwCAD.DatabaseServices;
using ZwSoft.ZwCAD.Geometry;
using CadApp = ZwSoft.ZwCAD.ApplicationServices.Application;
#elif ACAD_CORE
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using CadApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;
#else
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using CadApp = Autodesk.AutoCAD.ApplicationServices.Application;
#endif

namespace ZwcadBatchPlot;

public static class CadTextUpdater
{
    public static bool TryUpdateOpenDocument(PlotJob job, string? newTitle, string? newNumber, Document currentDocument, out string message)
    {
        message = "";
        var doc = FindTargetDocument(job, currentDocument);
        if (doc == null)
        {
            message = "对应 DWG 未打开，已只修改表格，未反写 CAD。";
            return false;
        }

        try
        {
            using (doc.LockDocument())
                return TryUpdate(doc.Database, job, newTitle, newNumber, out message);
        }
        catch (Exception ex)
        {
            message = "反写 CAD 失败: " + ex.Message;
            return false;
        }
    }

    /// <summary>
    /// 批量反写图号（图号重排用）。逐张调用 TryUpdateOpenDocument 时，每张图框都要重复
    /// 锁文档、开事务、读图框库文件、遍历图层表解锁/恢复、全空间扫描找块，图多时会明显变慢；
    /// 这里按文档复用锁、图层状态和图框库，每张在独立子事务内写入，提交外层事务后更新基准值。
    /// </summary>
    public static int UpdateDrawingNumbers(IReadOnlyList<PlotJob> jobs, Document currentDocument, Action<string>? reportFailure = null)
    {
        var updated = 0;
        TitleBlockLibrary? library = null;
        foreach (var group in jobs.GroupBy(j => FindTargetDocument(j, currentDocument)))
        {
            var doc = group.Key;
            if (doc == null)
            {
                foreach (var job in group)
                {
                    reportFailure?.Invoke($"图号反写失败（{job.DrawingNumber}）: 对应 DWG 未打开，已只修改表格，未反写 CAD。");
                }
                continue;
            }

            try
            {
                using (doc.LockDocument())
                {
                    library ??= TitleBlockLibraryStore.Load();
                    var db = doc.Database;
                    using var tr = db.TransactionManager.StartTransaction();
                    var layerStates = UnlockLayers(tr, db);
                    var pending = new List<PlotJob>();
                    foreach (var job in group)
                    {
                        var definition = library.Blocks.FirstOrDefault(x =>
                            string.Equals(x.BlockName, job.BlockName, StringComparison.OrdinalIgnoreCase));
                        if (definition == null)
                        {
                            reportFailure?.Invoke($"图号反写失败（{job.DrawingNumber}）: 图框库中找不到对应块定义。");
                            continue;
                        }

                        try
                        {
                            // 单框写入异常时只撤销该框，不能把它已经改过的半份文字随外层事务提交。
                            using var item = db.TransactionManager.StartTransaction();
                            if (TryUpdateInTransaction(item, db, definition, job, null, job.DrawingNumber, out var message))
                            {
                                item.Commit();
                                pending.Add(job);
                            }
                            else
                            {
                                reportFailure?.Invoke($"图号反写失败（{job.DrawingNumber}）: {message}");
                            }
                        }
                        catch (Exception ex)
                        {
                            reportFailure?.Invoke($"图号反写失败（{job.DrawingNumber}）: {ex.Message}");
                        }
                    }

                    // 先恢复原锁定状态再提交；若中途出错，事务回滚会连同解锁一起撤销。
                    RestoreLayerLocks(tr, layerStates);
                    tr.Commit();
                    foreach (var job in pending) job.CadDrawingNumber = job.DrawingNumber;
                    updated += pending.Count;
                }
            }
            catch (Exception ex)
            {
                foreach (var job in group)
                {
                    reportFailure?.Invoke($"图号反写失败（{job.DrawingNumber}）: {ex.Message}");
                }
            }
        }

        return updated;
    }

    private static bool TryUpdate(Database db, PlotJob job, string? newTitle, string? newNumber, out string message)
    {
        message = "";
        var library = TitleBlockLibraryStore.Load();
        var definition = library.Blocks.FirstOrDefault(x => string.Equals(x.BlockName, job.BlockName, StringComparison.OrdinalIgnoreCase));
        if (definition == null)
        {
            message = "图框库中找不到对应块定义。";
            return false;
        }

        using var tr = db.TransactionManager.StartTransaction();
        // 文字或图框属性可能在锁定图层上，直接 OpenMode.ForWrite 会抛 eOnLockedLayer；
        // 参照 DwgSplitService 的做法：临时解锁全部图层，提交前恢复原锁定状态。
        // 若中途出错，事务回滚会连同解锁一起撤销，不会在图纸上残留任何改动。
        var layerStates = UnlockLayers(tr, db);
        if (!TryUpdateInTransaction(tr, db, definition, job, newTitle, newNumber, out message))
        {
            return false;
        }

        RestoreLayerLocks(tr, layerStates);
        tr.Commit();
        return true;
    }

    internal static bool TryUpdateInTransaction(Transaction tr, Database db, TitleBlockDefinition definition, PlotJob job, string? newTitle, string? newNumber, out string message)
    {
        message = "";
        var blockTable = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
        var owner = FindOwnerRecord(tr, blockTable, job.SpaceName);
        if (owner == null)
        {
            message = "找不到对应空间。";
            return false;
        }

        var blockRef = FindBlockReference(tr, db, owner, job, definition);
        if (blockRef == null)
        {
            message = "原图框已失效或无法唯一匹配，请重新扫描后再试。";
            return false;
        }

        var coordinateMode = GetCoordinateMode(definition);
        var referenceFrame = ResolveReferenceFrame(tr, definition, blockRef, coordinateMode);
        var titleRegion = ResolveLocalRegion(definition.TitleRegion, blockRef.BlockTransform, coordinateMode, referenceFrame);
        var numberRegion = ResolveLocalRegion(definition.DrawingNumberRegion, blockRef.BlockTransform, coordinateMode, referenceFrame);

        // 先核实两个字段，只有与扫描时原值一致且唯一的可写对象才能进入写事务。
        var title = newTitle == null ? ObjectId.Null
            : FindWritableText(tr, owner, blockRef, titleRegion, job.CadTitle);
        var number = newNumber == null ? ObjectId.Null
            : FindWritableText(tr, owner, blockRef, numberRegion, job.CadDrawingNumber);
        if ((newTitle != null && title.IsNull) || (newNumber != null && number.IsNull) || title == number)
        {
            message = "图名或图号已变化、不可写或存在多处匹配，请重新扫描并核对字段范围。";
            return false;
        }

        void WriteText(ObjectId id, string value)
        {
            var entity = tr.GetObject(id, OpenMode.ForWrite, false);
            if (entity is DBText text) text.TextString = value;
            else if (entity is MText multi) multi.Contents = value;
            else throw new InvalidOperationException("原文字已失效。");
        }

        if (newTitle != null) WriteText(title, newTitle);
        if (newNumber != null) WriteText(number, newNumber);
        message = $"已反写 CAD 文字 {(newTitle != null && newNumber != null ? 2 : 1)} 处。";
        return true;
    }

    private static List<(ObjectId LayerId, bool WasLocked)> UnlockLayers(Transaction tr, Database db)
    {
        var states = new List<(ObjectId LayerId, bool WasLocked)>();
        var layerTable = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
        foreach (ObjectId layerId in layerTable)
        {
            var layer = (LayerTableRecord)tr.GetObject(layerId, OpenMode.ForRead);
            states.Add((layerId, layer.IsLocked));
            if (!layer.IsLocked)
            {
                continue;
            }

            layer.UpgradeOpen();
            layer.IsLocked = false;
        }

        return states;
    }

    private static void RestoreLayerLocks(Transaction tr, List<(ObjectId LayerId, bool WasLocked)> states)
    {
        foreach (var state in states)
        {
            if (!state.WasLocked || state.LayerId.IsErased)
            {
                continue;
            }

            if (tr.GetObject(state.LayerId, OpenMode.ForWrite, false) is LayerTableRecord layer)
            {
                layer.IsLocked = true;
            }
        }
    }

    private static BlockReference? FindBlockReferenceByHandle(Transaction tr, Database db, PlotJob job)
    {
        if (string.IsNullOrWhiteSpace(job.BlockHandle))
        {
            return null;
        }

        try
        {
            var handle = new Handle(Convert.ToInt64(job.BlockHandle, 16));
            var id = db.GetObjectId(false, handle, 0);
            if (!id.IsValid || id.IsNull || id.IsErased)
            {
                return null;
            }

            return tr.GetObject(id, OpenMode.ForRead, false) is BlockReference blockRef
                && CadTextExtractor.BlockNameMatches(job.BlockName, blockRef, tr)
                ? blockRef
                : null;
        }
        catch
        {
            // 扫描过的句柄失效时停止反写，不得转而修改同名块。
            return null;
        }
    }

    private static BlockTableRecord? FindOwnerRecord(Transaction tr, BlockTable blockTable, string spaceName)
    {
        foreach (ObjectId recordId in blockTable)
        {
            var owner = (BlockTableRecord)tr.GetObject(recordId, OpenMode.ForRead);
            if (!owner.IsLayout)
            {
                continue;
            }

            var layout = (Layout)tr.GetObject(owner.LayoutId, OpenMode.ForRead);
            if (string.Equals(owner.Name, spaceName, StringComparison.OrdinalIgnoreCase)
                || string.Equals(layout.LayoutName, spaceName, StringComparison.OrdinalIgnoreCase))
            {
                return owner;
            }
        }

        return null;
    }

    private static BlockReference? FindBlockReference(Transaction tr, Database db, BlockTableRecord owner, PlotJob job, TitleBlockDefinition definition)
    {
        if (!string.IsNullOrWhiteSpace(job.BlockHandle))
        {
            var block = FindBlockReferenceByHandle(tr, db, job);
            return block != null && block.OwnerId == owner.ObjectId ? block : null;
        }

        // 只有旧的无句柄记录可以依据原文定位。不能认领仅块名相同的图框。
        if (string.IsNullOrWhiteSpace(job.CadDrawingNumber) && string.IsNullOrWhiteSpace(job.CadTitle))
            return null;
        var coordinateMode = GetCoordinateMode(definition);
        var matches = owner.Cast<ObjectId>()
            .Select(id => tr.GetObject(id, OpenMode.ForRead, false))
            .OfType<BlockReference>()
            .Where(blockRef => CadTextExtractor.BlockNameMatches(job.BlockName, blockRef, tr))
            .Where(blockRef =>
            {
                var referenceFrame = ResolveReferenceFrame(tr, definition, blockRef, coordinateMode);
                var titleRegion = ResolveLocalRegion(definition.TitleRegion, blockRef.BlockTransform, coordinateMode, referenceFrame);
                var numberRegion = ResolveLocalRegion(definition.DrawingNumberRegion, blockRef.BlockTransform, coordinateMode, referenceFrame);
                return string.Equals(CadTextExtractor.ExtractRegionText(tr, blockRef, owner, numberRegion), job.CadDrawingNumber, StringComparison.Ordinal)
                    && string.Equals(CadTextExtractor.ExtractRegionText(tr, blockRef, owner, titleRegion), job.CadTitle, StringComparison.Ordinal);
            }).Take(2).ToArray();

        return matches.Length == 1 ? matches[0] : null;
    }

    private static ObjectId FindWritableText(Transaction tr, BlockTableRecord owner,
        BlockReference blockRef, LocalRectangle region, string original)
    {
        if (!region.HasArea()) return ObjectId.Null;
        var inverse = blockRef.BlockTransform.Inverse();
        ObjectId match = ObjectId.Null;
        bool Consider(ObjectId id)
        {
            if (!id.IsValid || id.IsErased || id == blockRef.ObjectId) return true;
            if (tr.GetObject(id, OpenMode.ForRead, false) is not Entity entity
                || entity is not (DBText or MText) || entity is AttributeDefinition
                || !CadTextExtractor.MatchesScannedText(entity, original, out var point)
                || !IsInRegion(entity, inverse, region, point.TransformBy(inverse))) return true;
            if (!match.IsNull) return false;
            match = id;
            return true;
        }
        foreach (ObjectId id in blockRef.AttributeCollection)
            if (!Consider(id)) return ObjectId.Null;
        // 沿用扫描器的来源优先级。图框属性优先于同位置的独立文字。
        if (!match.IsNull) return match;
        foreach (ObjectId id in owner)
            if (!Consider(id)) return ObjectId.Null;
        return match;
    }

    private static bool IsInRegion(Entity entity, Matrix3d entityToLocal, LocalRectangle region, Point3d fallbackPoint)
    {
        if (TryGetTransformedExtents(entity, entityToLocal, out var extents))
        {
            return Intersects(region, extents);
        }

        return region.Contains(fallbackPoint.X, fallbackPoint.Y);
    }

    private static bool TryGetTransformedExtents(Entity entity, Matrix3d transform, out LocalRectangle rectangle)
    {
        rectangle = new LocalRectangle();
        try
        {
            var extents = entity.GeometricExtents;
            var points = new[]
            {
                new Point3d(extents.MinPoint.X, extents.MinPoint.Y, 0).TransformBy(transform),
                new Point3d(extents.MinPoint.X, extents.MaxPoint.Y, 0).TransformBy(transform),
                new Point3d(extents.MaxPoint.X, extents.MinPoint.Y, 0).TransformBy(transform),
                new Point3d(extents.MaxPoint.X, extents.MaxPoint.Y, 0).TransformBy(transform)
            };

            rectangle = LocalRectangle.FromPoints(
                points.Min(p => p.X),
                points.Min(p => p.Y),
                points.Max(p => p.X),
                points.Max(p => p.Y));
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static RegionCoordinateMode GetCoordinateMode(TitleBlockDefinition definition)
    {
        if (string.Equals(definition.CoordinateMode, "Frame", StringComparison.OrdinalIgnoreCase))
        {
            return RegionCoordinateMode.Frame;
        }

        if (string.Equals(
                definition.CoordinateMode,
                TitleBlockDefinition.DynamicRightBottomCoordinateMode,
                StringComparison.OrdinalIgnoreCase))
        {
            return RegionCoordinateMode.FrameRightBottomDynamic;
        }

        return string.Equals(definition.CoordinateMode, "World", StringComparison.OrdinalIgnoreCase)
            ? RegionCoordinateMode.World
            : RegionCoordinateMode.Local;
    }

    private static LocalRectangle ResolveLocalRegion(LocalRectangle region, Matrix3d blockTransform, RegionCoordinateMode mode, LocalRectangle referenceFrame)
    {
        if (mode == RegionCoordinateMode.Frame)
        {
            return OffsetRegion(region, referenceFrame.MinX, referenceFrame.MinY);
        }

        if (mode == RegionCoordinateMode.FrameRightBottomDynamic)
        {
            return OffsetRegion(region, referenceFrame.MaxX, referenceFrame.MinY);
        }

        if (mode == RegionCoordinateMode.Local)
        {
            return region;
        }

        var inverse = blockTransform.Inverse();
        var points = new[]
        {
            new Point3d(region.MinX, region.MinY, 0).TransformBy(inverse),
            new Point3d(region.MinX, region.MaxY, 0).TransformBy(inverse),
            new Point3d(region.MaxX, region.MinY, 0).TransformBy(inverse),
            new Point3d(region.MaxX, region.MaxY, 0).TransformBy(inverse)
        };

        return LocalRectangle.FromPoints(
            points.Min(p => p.X),
            points.Min(p => p.Y),
            points.Max(p => p.X),
            points.Max(p => p.Y));
    }

    private static LocalRectangle ResolveReferenceFrame(
        Transaction tr,
        TitleBlockDefinition definition,
        BlockReference blockRef,
        RegionCoordinateMode mode)
    {
        if (mode == RegionCoordinateMode.FrameRightBottomDynamic
            && BlockFrameGeometry.TryGetFrame(
                tr,
                blockRef.BlockTableRecord,
                out var liveFrame,
                out _))
        {
            return liveFrame;
        }

        var blockFrame = TransformExtents(blockRef.GeometricExtents, blockRef.BlockTransform.Inverse());
        if (HasArea(definition.PrintRegion))
        {
            if (HasMeaningfulOverlap(definition.PrintRegion, blockFrame))
            {
                return definition.PrintRegion;
            }

            return blockFrame;
        }

        return blockFrame;
    }

    private static bool HasMeaningfulOverlap(LocalRectangle a, LocalRectangle b)
    {
        var overlapWidth = Math.Max(0, Math.Min(a.MaxX, b.MaxX) - Math.Max(a.MinX, b.MinX));
        var overlapHeight = Math.Max(0, Math.Min(a.MaxY, b.MaxY) - Math.Max(a.MinY, b.MinY));
        var overlapArea = overlapWidth * overlapHeight;
        if (overlapArea <= 0)
        {
            return false;
        }

        var smallerArea = Math.Min(RectangleArea(a), RectangleArea(b));
        return smallerArea > 0 && overlapArea / smallerArea >= 0.25;
    }

    private static double RectangleArea(LocalRectangle rectangle)
    {
        return Math.Max(0, rectangle.MaxX - rectangle.MinX)
            * Math.Max(0, rectangle.MaxY - rectangle.MinY);
    }

    private static LocalRectangle TransformExtents(Extents3d extents, Matrix3d transform)
    {
        var points = new[]
        {
            new Point3d(extents.MinPoint.X, extents.MinPoint.Y, 0).TransformBy(transform),
            new Point3d(extents.MinPoint.X, extents.MaxPoint.Y, 0).TransformBy(transform),
            new Point3d(extents.MaxPoint.X, extents.MinPoint.Y, 0).TransformBy(transform),
            new Point3d(extents.MaxPoint.X, extents.MaxPoint.Y, 0).TransformBy(transform)
        };

        return LocalRectangle.FromPoints(
            points.Min(p => p.X),
            points.Min(p => p.Y),
            points.Max(p => p.X),
            points.Max(p => p.Y));
    }

    private static LocalRectangle OffsetRegion(LocalRectangle region, double offsetX, double offsetY)
    {
        return LocalRectangle.FromPoints(
            region.MinX + offsetX,
            region.MinY + offsetY,
            region.MaxX + offsetX,
            region.MaxY + offsetY);
    }

    private static bool HasArea(LocalRectangle region)
    {
        return Math.Abs(region.MaxX - region.MinX) > 1e-6
            && Math.Abs(region.MaxY - region.MinY) > 1e-6;
    }

    private static bool Intersects(LocalRectangle a, LocalRectangle b)
    {
        return a.MinX <= b.MaxX
            && a.MaxX >= b.MinX
            && a.MinY <= b.MaxY
            && a.MaxY >= b.MinY;
    }

    private static Document? FindTargetDocument(PlotJob job, Document currentDocument)
    {
        if (IsSameDocument(job.SourceFile, currentDocument))
        {
            return currentDocument;
        }

        foreach (Document doc in CadApp.DocumentManager)
        {
            if (IsSameDocument(job.SourceFile, doc))
            {
                return doc;
            }
        }

        return null;
    }

    private static bool IsSameDocument(string sourceFile, Document doc)
    {
        if (doc == null || doc.IsDisposed || string.IsNullOrWhiteSpace(sourceFile)) return false;
        var docFile = doc.Database.Filename;
        if (string.IsNullOrWhiteSpace(sourceFile) || string.IsNullOrWhiteSpace(docFile))
        {
            return string.Equals(sourceFile, doc.Name, StringComparison.OrdinalIgnoreCase);
        }

        return string.Equals(Path.GetFullPath(sourceFile), Path.GetFullPath(docFile), StringComparison.OrdinalIgnoreCase);
    }

    private enum RegionCoordinateMode
    {
        Local,
        World,
        Frame,
        FrameRightBottomDynamic
    }
}
