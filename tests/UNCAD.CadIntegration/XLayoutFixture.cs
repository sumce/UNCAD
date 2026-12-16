using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using UNCAD.Cad;
using UNCAD.Cad.Frame;
using UNCAD.Core.Fill;

namespace UNCAD.CadIntegration
{
    /// <summary>
    /// Synthetic XLAYOUT DWG fixtures (Issue #45). Frames are built from the
    /// template's real FRAME_20261119 definition when present; a minimal synthetic
    /// legacy definition (closed border polyline) covers the mixed-template case.
    /// Identity attributes follow the production convention:
    ///   MACHINEID-POWER  = "&lt;machine&gt;-POWER"
    ///   MACHINEID-DEVICE = "&lt;machine&gt;-&lt;circuit&gt;"
    /// Same-name circuits additionally carry a v2 FRAMEINFO attribute with the
    /// upstream number, exactly as a real U1F/U1U run would persist.
    /// </summary>
    internal static class XLayoutFixtureBuilder
    {
        internal const double FrameWidth = 84000;
        internal const double FrameHeight = 59400;
        internal const double FrameGap = 12000;
        internal const double BaseX = 7000000;
        internal const double BaseY = 7000000;

        internal static ObjectId EnsureCurrentDefinition(CadContext ctx,
            Transaction transaction)
        {
            BlockTable blocks = (BlockTable)transaction.GetObject(ctx.Db.BlockTableId,
                OpenMode.ForWrite);
            if (blocks.Has(FrameRegionCollector.CurrentFrameName))
                return blocks[FrameRegionCollector.CurrentFrameName];
            var definition = new BlockTableRecord
            {
                Name = FrameRegionCollector.CurrentFrameName
            };
            ObjectId id = blocks.Add(definition);
            transaction.AddNewlyCreatedDBObject(definition, true);
            AddBorder(transaction, definition, FrameWidth, FrameHeight);
            AddAttributeDefinition(ctx, transaction, definition,
                FrameBlockFiller.TagPower);
            AddAttributeDefinition(ctx, transaction, definition,
                FrameBlockFiller.TagDevice);
            AddAttributeDefinition(ctx, transaction, definition, "FRAMEINFO");
            return id;
        }

        internal static ObjectId EnsureLegacyDefinition(CadContext ctx,
            Transaction transaction)
        {
            BlockTable blocks = (BlockTable)transaction.GetObject(ctx.Db.BlockTableId,
                OpenMode.ForWrite);
            string name = FrameRegionCollector.PreviousFrameName;
            if (blocks.Has(name)) return blocks[name];
            var definition = new BlockTableRecord { Name = name };
            ObjectId id = blocks.Add(definition);
            transaction.AddNewlyCreatedDBObject(definition, true);
            AddBorder(transaction, definition, FrameWidth, FrameHeight);
            AddAttributeDefinition(ctx, transaction, definition,
                FrameBlockFiller.TagPower);
            AddAttributeDefinition(ctx, transaction, definition,
                FrameBlockFiller.TagDevice);
            AddAttributeDefinition(ctx, transaction, definition, "FRAMEINFO");
            return id;
        }

        internal static ObjectId InsertFrame(CadContext ctx, Transaction transaction,
            ObjectId definitionId, Point3d position, string machineId,
            string circuitName, string upstreamId = null)
        {
            var frame = new BlockReference(position, definitionId);
            ObjectId frameId = ctx.AddToCurrentSpace(transaction, frame);
            AttachAttribute(ctx, transaction, frame, FrameBlockFiller.TagPower,
                machineId + "-POWER");
            AttachAttribute(ctx, transaction, frame, FrameBlockFiller.TagDevice,
                machineId + "-" + circuitName);
            if (!string.IsNullOrWhiteSpace(upstreamId))
            {
                string json = FrameInfoJsonCodec.Serialize(new FrameInfoJsonRecord
                {
                    MachineId = machineId,
                    DeviceName = circuitName,
                    Fr = upstreamId,
                    FrameHandle = frameId.Handle.ToString()
                });
                AttachAttribute(ctx, transaction, frame, "FRAMEINFO", json);
            }
            return frameId;
        }

        /// <summary>Regular grid of <paramref name="frames"/> frames across
        /// <paramref name="machineCount"/> machines (no extra entities).</summary>
        internal static List<ObjectId> BuildGrid(CadContext ctx, Transaction transaction,
            int frames, int machineCount)
        {
            ObjectId definitionId = EnsureCurrentDefinition(ctx, transaction);
            var ids = new List<ObjectId>(frames);
            int columns = Math.Max(1, (int)Math.Ceiling(Math.Sqrt(frames)));
            double stepX = FrameWidth + FrameGap;
            double stepY = FrameHeight + FrameGap;
            for (int index = 0; index < frames; index++)
            {
                string machine = "XL-M" + (index % Math.Max(1, machineCount))
                    .ToString("D3");
                string circuit = "C" + index.ToString("D4");
                Point3d position = new Point3d(
                    BaseX + (index % columns) * stepX,
                    BaseY - (index / columns) * stepY, 0);
                ObjectId id = InsertFrame(ctx, transaction, definitionId, position,
                    machine, circuit);
                ids.Add(id);
                // The shipping template is larger than the synthetic fallback. A fixed
                // fallback pitch would accidentally overlap every frame in large grids.
                if (index == 0)
                {
                    var bounds = FrameRegionCollector.ReadBoundary(transaction,
                        (BlockReference)transaction.GetObject(id, OpenMode.ForRead));
                    stepX = bounds.Width + FrameGap;
                    stepY = bounds.Height + FrameGap;
                }
            }
            return ids;
        }

        private static void AddBorder(Transaction transaction, BlockTableRecord definition,
            double width, double height)
        {
            var border = new Polyline();
            border.AddVertexAt(0, new Point2d(0, 0), 0, 0, 0);
            border.AddVertexAt(1, new Point2d(width, 0), 0, 0, 0);
            border.AddVertexAt(2, new Point2d(width, height), 0, 0, 0);
            border.AddVertexAt(3, new Point2d(0, height), 0, 0, 0);
            border.Closed = true;
            definition.AppendEntity(border);
            transaction.AddNewlyCreatedDBObject(border, true);
        }

        private static void AddAttributeDefinition(CadContext ctx,
            Transaction transaction, BlockTableRecord definition, string tag)
        {
            var attribute = new AttributeDefinition
            {
                Tag = tag,
                Prompt = tag,
                TextString = "",
                Position = new Point3d(FrameWidth * 0.05, FrameHeight * 0.9, 0),
                Invisible = true,
                Constant = false,
                Preset = true
            };
            attribute.SetDatabaseDefaults(ctx.Db);
            definition.AppendEntity(attribute);
            transaction.AddNewlyCreatedDBObject(attribute, true);
        }

        private static void AttachAttribute(CadContext ctx, Transaction transaction,
            BlockReference frame, string tag, string value)
        {
            AttributeDefinition definition = null;
            foreach (ObjectId definitionId in FrameRegionCollector.DefinitionIds(frame))
            {
                BlockTableRecord record = transaction.GetObject(definitionId,
                    OpenMode.ForRead, true) as BlockTableRecord;
                if (record == null) continue;
                foreach (ObjectId entityId in record)
                {
                    if (transaction.GetObject(entityId, OpenMode.ForRead, true)
                            is AttributeDefinition candidate
                        && string.Equals(candidate.Tag, tag,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        definition = candidate;
                        break;
                    }
                }
                if (definition != null) break;
            }
            if (definition == null)
                throw new InvalidOperationException("夹具缺少属性定义: " + tag);
            var reference = new AttributeReference();
            reference.SetDatabaseDefaults(ctx.Db);
            reference.SetAttributeFromBlock(definition, frame.BlockTransform);
            reference.TextString = value ?? "";
            frame.AttributeCollection.AppendAttribute(reference);
            transaction.AddNewlyCreatedDBObject(reference, true);
        }
    }
}
