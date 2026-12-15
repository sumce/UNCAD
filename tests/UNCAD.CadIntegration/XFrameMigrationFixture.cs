using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using UNCAD.Cad;
using UNCAD.Core.Fill;

namespace UNCAD.CadIntegration
{
#pragma warning disable 618 // AutoCAD 2022 direct Table setters keep the fixture deterministic.
    /// <summary>
    /// Builds synthetic old-generation frames and user tables for the migration
    /// self-tests. Everything is placed in a far coordinate band so the template's
    /// own model-space content (frame, BOQ table, drawing-info table) stays out
    /// of the way. No customer drawing is required.
    /// </summary>
    internal static class XFrameMigrationFixture
    {
        internal const double BaseX = 6000000;
        internal const double BaseY = 6000000;
        internal const double FrameWidth = 84000;
        internal const double FrameHeight = 59400;
        internal const double FrameGap = 110000;
        internal const double BoqDataRowHeight = 5847.8848;

        internal static readonly string[] LegacyTags =
        {
            FrameBlockFiller.TagDevice,
            FrameBlockFiller.TagPower,
            FrameBlockFiller.TagCable,
            "BRIDGE_FRAME_INFO",
            "FRAMEINFO_JSON",
            "PROJECT_NAME"
        };

        internal static ObjectId InsertLegacyFrame(CadContext ctx, Transaction tx,
            string definitionName, Point3d position,
            IEnumerable<KeyValuePair<string, string>> attributes)
        {
            Database db = ctx.Db;
            BlockTable blocks = (BlockTable)tx.GetObject(db.BlockTableId, OpenMode.ForWrite);
            ObjectId definitionId;
            if (!blocks.Has(definitionName))
            {
                var definition = new BlockTableRecord { Name = definitionName };
                definitionId = blocks.Add(definition);
                tx.AddNewlyCreatedDBObject(definition, true);
                AddBorderLine(tx, definition, 0, 0, FrameWidth, 0);
                AddBorderLine(tx, definition, FrameWidth, 0, FrameWidth, FrameHeight);
                AddBorderLine(tx, definition, FrameWidth, FrameHeight, 0, FrameHeight);
                AddBorderLine(tx, definition, 0, FrameHeight, 0, 0);
                foreach (string tag in LegacyTags)
                    AddAttributeDefinition(db, tx, definition, tag);
            }
            else
            {
                definitionId = blocks[definitionName];
            }

            var frame = new BlockReference(position, definitionId);
            ctx.AddToCurrentSpace(tx, frame);

            var definitionRecord = (BlockTableRecord)tx.GetObject(definitionId,
                OpenMode.ForRead);
            foreach (KeyValuePair<string, string> pair in attributes
                ?? Enumerable.Empty<KeyValuePair<string, string>>())
            {
                AttributeDefinition attributeDefinition = null;
                foreach (ObjectId entityId in definitionRecord)
                {
                    if (tx.GetObject(entityId, OpenMode.ForRead, true)
                            is AttributeDefinition candidate
                        && string.Equals(candidate.Tag, pair.Key,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        attributeDefinition = candidate;
                        break;
                    }
                }
                if (attributeDefinition == null)
                    throw new InvalidOperationException(
                        "legacy fixture attribute definition missing: " + pair.Key);
                var reference = new AttributeReference();
                reference.SetDatabaseDefaults(db);
                reference.SetAttributeFromBlock(attributeDefinition, frame.BlockTransform);
                reference.TextString = pair.Value ?? "";
                frame.AttributeCollection.AppendAttribute(reference);
                tx.AddNewlyCreatedDBObject(reference, true);
            }
            return frame.ObjectId;
        }

        internal static ObjectId InsertBoqTable(CadContext ctx, Transaction tx,
            Point3d position, int rows = 13)
        {
            Database db = ctx.Db;
            var table = new Table();
            table.SetDatabaseDefaults(db);
            table.SetSize(rows, 6);
            double[] widths = { 2800, 8000, 20000, 2800, 3200, 5000 };
            for (int column = 0; column < widths.Length; column++)
                table.Columns[column].Width = widths[column];
            table.Rows[0].Height = 3000;
            for (int row = 1; row < rows; row++)
                table.Rows[row].Height = BoqDataRowHeight;
            table.Position = position;
            table.Cells[0, 0].TextString = "NO.";
            table.Cells[0, 1].TextString = "项目名称";
            table.Cells[0, 2].TextString = "项目特征描述";
            table.Cells[0, 3].TextString = "单位";
            table.Cells[0, 4].TextString = "数量";
            table.Cells[0, 5].TextString = "项次编码";
            for (int row = 1; row < rows; row++)
            {
                table.Cells[row, 0].TextString = row.ToString("00");
                table.Cells[row, 1].TextString = "用户手改行-" + row.ToString("00");
                table.Cells[row, 2].TextString = "手工保留内容-" + row.ToString("00");
                table.Cells[row, 3].TextString = row % 2 == 0 ? "m" : "个";
                table.Cells[row, 4].TextString = (row * 1.25).ToString("0.00");
                table.Cells[row, 5].TextString = "9." + row;
            }
            table.GenerateLayout();
            return ctx.AddToCurrentSpace(tx, table);
        }

        internal static ObjectId InsertInfoTable(CadContext ctx, Transaction tx,
            Point3d position)
        {
            Database db = ctx.Db;
            var table = new Table();
            table.SetDatabaseDefaults(db);
            table.SetSize(2, 6);
            double[] widths = { 7000, 9000, 6000, 6000, 8000, 6000 };
            for (int column = 0; column < widths.Length; column++)
                table.Columns[column].Width = widths[column];
            table.Rows[0].Height = 2600;
            table.Rows[1].Height = 2600;
            table.Position = position;
            string[] header = { "专业", "楼层", "制图", "审核", "日期", "版本" };
            string[] values = { "电气", "2F/1F", "MANUAL-DRAFTER", "MANUAL-CHECKER",
                "2026-01-02", "V1" };
            for (int column = 0; column < header.Length; column++)
            {
                table.Cells[0, column].TextString = header[column];
                table.Cells[1, column].TextString = values[column];
            }
            table.GenerateLayout();
            return ctx.AddToCurrentSpace(tx, table);
        }

        internal static void EraseCurrentSpace(CadContext ctx, Transaction tx)
        {
            BlockTableRecord space = (BlockTableRecord)tx.GetObject(
                ctx.CurrentSpaceId, OpenMode.ForWrite);
            foreach (ObjectId id in space.Cast<ObjectId>().ToArray())
            {
                try
                {
                    DBObject item = tx.GetObject(id, OpenMode.ForWrite, true);
                    if (item != null && !item.IsErased) item.Erase();
                }
                catch
                {
                    // A synthetic fixture removal must not hide the real failure.
                }
            }
        }

        private static void AddBorderLine(Transaction tx, BlockTableRecord definition,
            double x1, double y1, double x2, double y2)
        {
            var line = new Line(new Point3d(x1, y1, 0), new Point3d(x2, y2, 0));
            definition.AppendEntity(line);
            tx.AddNewlyCreatedDBObject(line, true);
        }

        private static void AddAttributeDefinition(Database db, Transaction tx,
            BlockTableRecord definition, string tag)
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
            attribute.SetDatabaseDefaults(db);
            definition.AppendEntity(attribute);
            tx.AddNewlyCreatedDBObject(attribute, true);
        }
    }
#pragma warning restore 618
}
