using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using UNCAD.Core.Text;

namespace UNCAD.Cad
{
    /// <summary>Result of converting selected aligned-dimension labels inside a caller-owned transaction.</summary>
    public sealed class DimensionTextConversionResult
    {
        internal DimensionTextConversionResult(IReadOnlyList<ObjectId> textIds,
            int alreadyConvertedCount, int skippedCount)
        {
            TextIds = textIds == null ? Array.Empty<ObjectId>() : textIds.ToArray();
            AlreadyConvertedCount = alreadyConvertedCount;
            SkippedCount = skippedCount;
        }

        public IReadOnlyList<ObjectId> TextIds { get; }
        public int ConvertedCount => TextIds.Count;
        public int AlreadyConvertedCount { get; }
        public int SkippedCount { get; }
    }

    /// <summary>Creates DBText at aligned-dimension text positions and suppresses only the original labels.</summary>
    public static class AlignedDimensionTextConverter
    {
        public static DimensionTextConversionResult Convert(CadContext ctx,
            Transaction transaction, IEnumerable<ObjectId> sourceIds, double textHeight)
        {
            if (ctx == null) throw new ArgumentNullException(nameof(ctx));
            if (transaction == null) throw new ArgumentNullException(nameof(transaction));
            if (sourceIds == null) throw new ArgumentNullException(nameof(sourceIds));
            if (double.IsNaN(textHeight) || double.IsInfinity(textHeight)
                || textHeight <= 0.0)
                throw new ArgumentOutOfRangeException(nameof(textHeight));

            ObjectId styleId = StyleManager.GetDrawingStandardStyle(ctx, transaction);
            var space = transaction.GetObject(ctx.CurrentSpaceId, OpenMode.ForWrite, false)
                as BlockTableRecord;
            if (space == null)
                throw new InvalidOperationException("无法打开当前绘图空间。");

            var created = new List<ObjectId>();
            int alreadyConverted = 0;
            int skipped = 0;
            foreach (ObjectId id in sourceIds.Distinct())
            {
                if (id.IsNull || !id.IsValid)
                {
                    skipped++;
                    continue;
                }

                var dimension = transaction.GetObject(id, OpenMode.ForRead, true)
                    as AlignedDimension;
                if (dimension == null || dimension.IsErased
                    || dimension.OwnerId != ctx.CurrentSpaceId)
                {
                    skipped++;
                    continue;
                }

                string dimensionText = dimension.DimensionText;
                if (DimensionTextFormatter.IsSuppressed(dimensionText))
                {
                    alreadyConverted++;
                    continue;
                }
                double rotation = dimension.TextRotation;
                // TextRotation 为 0 时可能是随尺寸线倾斜的自动排版。Measurement
                // 已含 DIMLFAC，不再另乘比例。优先保留尺寸样式实际显示的精度及前后缀。
                if (TryReadDisplay(dimension, out string displayed, out double angle))
                {
                    dimensionText = displayed;
                    rotation = angle;
                }
                if (!DimensionTextFormatter.TryBuildSingleLine(dimensionText,
                        dimension.Dimpost, dimension.Measurement, out string textValue))
                {
                    skipped++;
                    continue;
                }

                Point3d position = dimension.TextPosition;
                if (!IsFinite(position) || double.IsNaN(rotation)
                    || double.IsInfinity(rotation))
                {
                    skipped++;
                    continue;
                }

                var text = EntityFactory.DBText(ctx, textValue, position, textHeight,
                    rotation, AttachmentPoint.MiddleCenter, textStyleId: styleId);
                text.LayerId = dimension.LayerId;
                text.Color = dimension.Color;
                Vector3d normal = dimension.Normal;
                if (IsFinite(normal) && normal.Length > 1e-9) text.Normal = normal;
                space.AppendEntity(text);
                transaction.AddNewlyCreatedDBObject(text, true);
                text.AdjustAlignment(ctx.Db);

                // Keep the user's dimension geometry. Only its original text is
                // suppressed so the new editable DBText is the sole visible label.
                dimension.UpgradeOpen();
                dimension.DimensionText = DimensionTextFormatter.SuppressedDimensionText;
                dimension.RecomputeDimensionBlock(true);
                created.Add(text.Id);
            }
            return new DimensionTextConversionResult(created, alreadyConverted, skipped);
        }

        private static bool TryReadDisplay(AlignedDimension dimension,
            out string text, out double rotation)
        {
            text = null;
            rotation = 0;
            using (var parts = new DBObjectCollection())
            {
                try
                {
                    // Explode 只创建临时对象，不炸开源尺寸。只接受唯一可读的尺寸文字。
                    dimension.Explode(parts);
                    foreach (DBObject part in parts)
                    {
                        if (!(part is MText label) || string.IsNullOrWhiteSpace(label.Text)) continue;
                        if (text != null) return false;
                        text = label.Text;
                        Vector3d direction = label.Direction.TransformBy(Matrix3d.WorldToPlane(dimension.Normal));
                        rotation = Math.Atan2(direction.Y, direction.X);
                    }
                    return text != null && IsFinite(rotation);
                }
                catch (Autodesk.AutoCAD.Runtime.Exception ex)
                    when (ex.ErrorStatus != Autodesk.AutoCAD.Runtime.ErrorStatus.UserBreak)
                {
                    // 新建或旧版尺寸的显示块尚未生成时，仍使用原始属性。
                    return false;
                }
                finally
                {
                    foreach (DBObject part in parts) part.Dispose();
                }
            }
        }

        private static bool IsFinite(Point3d point)
            => IsFinite(point.X) && IsFinite(point.Y) && IsFinite(point.Z);

        private static bool IsFinite(Vector3d vector)
            => IsFinite(vector.X) && IsFinite(vector.Y) && IsFinite(vector.Z);

        private static bool IsFinite(double value)
            => !double.IsNaN(value) && !double.IsInfinity(value);
    }
}
