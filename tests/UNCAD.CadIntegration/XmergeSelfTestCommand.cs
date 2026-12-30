using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using FontDescriptor = Autodesk.AutoCAD.GraphicsInterface.FontDescriptor;
using Autodesk.AutoCAD.Runtime;
using UNCAD.Cad;
using UNCAD.Features.XLayout;

namespace UNCAD.CadIntegration
{
    public sealed partial class XmergeSelfTestCommand
    {
        private static readonly Regex MangledName = new Regex(@"\$\d+\$",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        [CommandMethod("UNCAD_XMERGE_SELFTEST")]
        public void Run()
        {
            Document document = Application.DocumentManager.MdiActiveDocument;
            var ctx = new CadContext(document);
            string tempRoot = Path.Combine(Path.GetTempPath(),
                "uncad-xmerge-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempRoot);
            try
            {
                ClearCurrentSpace(document.Database);
                SetStandardTextStyle(document.Database, "arial.ttf", 0.85d);
                ObjectId existingFrameDefinition =
                    CreateCompatibleFrameDefinition(document.Database);
                AddExistingTargetLine(document.Database);
                HashSet<string> originalMangledBlocks = MangledBlockNames(document.Database);
                string[] names = { "$12$frame", "frame_20260812", "xframe", "xframe" };
                var sources = new List<string>();
                for (int index = 0; index < names.Length; index++)
                {
                    string path = Path.Combine(tempRoot, "source-" + index + ".dwg");
                    CreateSource(path, names[index], "M0" + (index + 1),
                        "DEV0" + (index + 1), 100d, index == names.Length - 1);
                    sources.Add(path);
                }
                Dictionary<string, string> hashes = sources.ToDictionary(path => path,
                    FileHash, StringComparer.OrdinalIgnoreCase);

                XmergeResult result = XmergeService.Merge(ctx, sources);
                Require(result.FileCount == 4, "source count");
                Require(result.FrameCount == 4, "frame count");
                Require(result.Conflicts.Length == 0, "ordinary merge produced an axis review");
                Require(result.EntityCount == 20, "imported entity count");
                Require(result.UnplacedEntityCount == 0, "unplaced entity count");
                foreach (string path in sources)
                    Require(hashes[path] == FileHash(path), "source file was modified");

                var frameIds = new List<ObjectId>();
                var frameDefinitions = new HashSet<ObjectId>();
                var machineValues = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var frameInfoValues = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var textValues = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var tableValues = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var tableDefinitions = new HashSet<ObjectId>();
                var writtenBlockNames = new List<string>();
                int lines = 0;
                using (Transaction transaction = document.Database.TransactionManager
                    .StartTransaction())
                {
                    BlockTableRecord space = (BlockTableRecord)transaction.GetObject(
                        document.Database.CurrentSpaceId, OpenMode.ForRead);
                    foreach (ObjectId id in space)
                    {
                        Entity entity = transaction.GetObject(id,
                            OpenMode.ForRead, true) as Entity;
                        if (entity is Line) lines++;
                        if (entity is DBText text) textValues.Add(text.TextString ?? "");
                        if (entity is Table table)
                        {
                            tableValues.Add(table.Cells[0, 0].TextString ?? "");
                            tableDefinitions.Add(table.BlockTableRecord);
                        }
                        if (!(entity is BlockReference frame) || entity is Table) continue;
                        string definitionName = DefinitionName(transaction, frame);
                        writtenBlockNames.Add(definitionName);
                        if (!FrameRegionCollector.IsSupportedFrame(transaction, frame)) continue;
                        frameIds.Add(id);
                        frameDefinitions.Add(frame.IsDynamicBlock
                            ? frame.DynamicBlockTableRecord : frame.BlockTableRecord);
                        Require(!definitionName.StartsWith("$", StringComparison.Ordinal),
                            "prefixed frame definition: " + definitionName);
                        foreach (ObjectId attributeId in frame.AttributeCollection)
                        {
                            AttributeReference attribute = transaction.GetObject(attributeId,
                                OpenMode.ForRead, true) as AttributeReference;
                            if (attribute != null && string.Equals(attribute.Tag,
                                "MACHINEID-POWER", StringComparison.OrdinalIgnoreCase))
                                machineValues.Add(attribute.TextString ?? "");
                            if (attribute != null && string.Equals(attribute.Tag,
                                "FRAMEINFO_JSON", StringComparison.OrdinalIgnoreCase))
                                frameInfoValues.Add(attribute.TextString ?? "");
                        }
                    }
                }

                Require(frameIds.Count == 4, "written frame count; blocks="
                    + string.Join(",", writtenBlockNames));
                Require(frameDefinitions.Contains(existingFrameDefinition),
                    "target same-name frame definition was not reused by Ignore");
                Require(frameDefinitions.Count == 3,
                    "same-name frame definitions were duplicated per source");
                Require(!MangledBlockNames(document.Database).Except(originalMangledBlocks,
                    StringComparer.OrdinalIgnoreCase).Any(),
                    "numeric-mangled block definitions were created");
                Require(lines == 9, "source model-space lines were lost");
                Require(machineValues.SetEquals(new[]
                {
                    "M01-POWER", "M02-POWER", "M03-POWER", "M04-POWER"
                }), "frame attributes were not preserved");
                Require(textValues.SetEquals(new[] { "M01", "M02", "M03", "M04" }),
                    "frame text was not preserved");
                Require(tableValues.SetEquals(new[]
                {
                    "TABLE-M01", "TABLE-M02", "TABLE-M03", "TABLE-M04"
                }), "frame tables were not preserved");
                Require(tableDefinitions.Count == tableValues.Count,
                    "table display definitions were reused");
                Require(frameInfoValues.SetEquals(new[] { "{\"machineId\":\"M04\"}" }),
                    "new-frame metadata attribute was not preserved");
                FrameRegionCollection regions = FrameRegionCollector.CollectForLayout(ctx,
                    frameIds.ToArray());
                Require(regions.Errors.Count == 0 && regions.Groups.Count == 4,
                    "written frames are not XLAYOUT-readable");

                string incompatible = Path.Combine(tempRoot, "incompatible-xframe.dwg");
                CreateSource(incompatible, "xframe", "M05", "DEV05", 120d);
                int beforeConflictMerge = CurrentEntityCount(document.Database);
                HashSet<string> mangledBeforeConflict = MangledBlockNames(document.Database);
                XmergeResult conflictResult = XmergeService.Merge(ctx,
                    new[] { sources[2], incompatible });
                Require(conflictResult.FrameCount == 2,
                    "incompatible same-name definitions were not isolated");
                Require(conflictResult.EntityCount == 10,
                    "isolated conflict source entity count");
                Require(CurrentEntityCount(document.Database) == beforeConflictMerge + 10,
                    "isolated conflict merge did not commit both sources");
                Require(MangledBlockNames(document.Database).Except(mangledBeforeConflict,
                    StringComparer.OrdinalIgnoreCase).Any(),
                    "incompatible same-name definition was not given a unique name");

                // ---- Replace (empty target) branch ----
                // Clear the space completely and merge once more: with zero existing
                // entities the service must use
                // DuplicateRecordCloning.Replace, copy the source Standard text style into
                // the empty drawing, and must not add another mangled frame definition.
                HashSet<string> mangledBeforeReplace = MangledBlockNames(document.Database);
                ClearCurrentSpace(document.Database);
                SetStandardTextXScale(document.Database, 1.0d);
                string replaceSource = Path.Combine(tempRoot, "replace-source.dwg");
                CreateSource(replaceSource, "frame_20260812", "M05", "DEV05", 100d, true);
                Require(CurrentEntityCount(document.Database) == 0,
                    "replace branch target was not empty");
                XmergeResult replaceResult = XmergeService.Merge(document.Database,
                    new[] { replaceSource });
                Require(replaceResult.FrameCount == 1, "replace branch frame count");
                Require(replaceResult.EntityCount == 5, "replace branch entity count");
                Require(!MangledBlockNames(document.Database).Except(mangledBeforeReplace,
                    StringComparer.OrdinalIgnoreCase).Any(),
                    "replace branch added a mangled frame definition");
                Require(Math.Abs(StandardTextXScale(document.Database) - 0.85d) < 1e-9,
                    "replace branch did not copy the source Standard text style");
                // A source whose same-name text style differs from the target must be
                // rejected instead of silently reusing the target's style definition.
                string styleConflict = Path.Combine(tempRoot, "style-conflict.dwg");
                CreateSource(styleConflict, "frame", "M05", "DEV05", 100d,
                    false, "simhei.ttf", 1.0d);
                int beforeStyleConflict = CurrentEntityCount(document.Database);
                bool styleConflictRejected = false;
                try
                {
                    XmergeService.Merge(ctx, new[] { styleConflict });
                }
                catch (InvalidDataException)
                {
                    styleConflictRejected = true;
                }
                Require(styleConflictRejected,
                    "conflicting text style was silently reused");
                Require(CurrentEntityCount(document.Database) == beforeStyleConflict,
                    "rejected style-conflict merge changed the target drawing");
                // Empty text isolates the style-signature check from the bounds check:
                // an empty DBText has identical geometric extents regardless of font.
                string styleConflictEmpty = Path.Combine(tempRoot,
                    "style-conflict-empty.dwg");
                CreateSource(styleConflictEmpty, "frame", "M06", "DEV06", 100d,
                    false, "simhei.ttf", 1.0d, emptyText: true);
                int beforeEmptyConflict = CurrentEntityCount(document.Database);
                bool emptyConflictRejected = false;
                try
                {
                    XmergeService.Merge(ctx, new[] { styleConflictEmpty });
                }
                catch (InvalidDataException)
                {
                    emptyConflictRejected = true;
                }
                Require(emptyConflictRejected,
                    "empty-text style conflict was silently reused");
                Require(CurrentEntityCount(document.Database) == beforeEmptyConflict,
                    "rejected empty-text style conflict changed the target drawing");
                string realSource = Environment.GetEnvironmentVariable(
                    "UNCAD_XMERGE_REAL_SOURCE");
                if (!string.IsNullOrWhiteSpace(realSource)
                    && (File.Exists(realSource) || Directory.Exists(realSource)))
                    VerifyRealSource(ctx, document.Database, tempRoot, realSource);

                VerifyOtherLayoutIsProtected(tempRoot);
                VerifySameBoundsDifferentGeometry(tempRoot);
                VerifyConflictReview(tempRoot);
                VerifyTrueTypeClone();
                VerifyTextPlacement();
                VerifyStreamingAndCancellation(tempRoot);
                VerifyUnreadableFileTolerance(ctx, document.Database, tempRoot);
                Pass(document);
            }
            catch (System.Exception ex)
            {
                string resultPath = Environment.GetEnvironmentVariable(
                    "UNCAD_CAD_INTEGRATION_RESULT");
                if (!string.IsNullOrWhiteSpace(resultPath))
                    File.WriteAllText(resultPath, "FAIL\r\n" + ex);
                throw;
            }
            finally
            {
                try { Directory.Delete(tempRoot, true); } catch { }
            }
        }

        private static void VerifyTextPlacement()
        {
            using var text = new DBText();
            text.TextString = "PROJECT_NAME";
            text.Justify = AttachmentPoint.BottomCenter;
            var anchor = new Point3d(38937.0997816124, -85323.7334467079, 0);
            text.AlignmentPoint = anchor;
            var original = new XmergeService.TextPlacement(text);
            text.Position += new Vector3d(20.62755798, 0, 0);
            text.AlignmentPoint = anchor + new Vector3d(0, -1e-10, 0);
            Require(original.Matches(new XmergeService.TextPlacement(text)),
                "host reflow or sub-nanometre alignment roundoff rejected");
            text.AlignmentPoint = anchor + new Vector3d(0, 0.01, 0);
            Require(!original.Matches(new XmergeService.TextPlacement(text)),
                "real alignment point displacement accepted");
            text.AlignmentPoint = anchor;
            text.WidthFactor = 0.8;
            Require(!original.Matches(new XmergeService.TextPlacement(text)),
                "changed text width accepted");
            text.HorizontalMode = TextHorizontalMode.TextFit;
            var fitted = new XmergeService.TextPlacement(text);
            text.Position += new Vector3d(1, 0, 0);
            Require(!fitted.Matches(new XmergeService.TextPlacement(text)),
                "changed fit start point accepted");
        }

        private static void VerifyTrueTypeClone()
        {
            var original = new FontDescriptor("Example", false, false, 134, 34);
            Require(XmergeService.SameResolvedFont("example.ttf", "", original, original),
                "identical TrueType descriptor rejected when AutoCAD dropped the filename");
            Require(!XmergeService.SameResolvedFont("example.shx", "", original, original)
                && !XmergeService.SameResolvedFont("example.ttf", "other.ttf", original, original)
                && !XmergeService.SameResolvedFont("example.ttf", "", original,
                    new FontDescriptor("Other", false, false, 134, 34))
                && !XmergeService.SameResolvedFont("example.ttf", "", original,
                    new FontDescriptor("Example", true, false, 134, 34))
                && !XmergeService.SameResolvedFont("example.ttf", "", original,
                    new FontDescriptor("Example", false, false, 0, 34)),
                "different file, font or character set was silently accepted");
        }

        private static void VerifyStreamingAndCancellation(string tempRoot)
        {
            string[] files = Enumerable.Range(0, 8)
                .Select(i => Path.Combine(tempRoot, "batch-" + i + ".dwg")).ToArray();
            for (int i = 0; i < files.Length; i++)
                CreateSource(files[i], "xframe", "S" + i, "C" + i, i % 2 == 0 ? 100 : 120);
            var hashes = files.Select(FileHash).ToArray();
            using (var db = new Database(true, true))
            {
                AddExistingTargetLine(db);
                foreach (var stop in new[] { XmergeStage.Sources, XmergeStage.Layout, XmergeStage.Verifying })
                {
                    bool cancelled = false;
                    try
                    {
                        XmergeService.Merge(db, files, null, (stage, done, total, _) =>
                        {
                            Require(stage != XmergeStage.Committing, "cancel arrived after commit started");
                            if (stage == stop && done == (stage == XmergeStage.Sources ? 4 : total))
                                throw new OperationCanceledException();
                        });
                    }
                    catch (OperationCanceledException) { cancelled = true; }
                    Require(cancelled && CurrentEntityCount(db) == 1,
                        "cancel left a partial import in the target");
                }
            }
            using (var db = new Database(true, true))
            {
                int reads = 0, commits = 0;
                var merged = XmergeService.Merge(db, files, null, (stage, done, total, _) =>
                {
                    if (stage == XmergeStage.Sources && done > 0)
                        Require(++reads == done && total == files.Length, "file completed twice");
                    if (stage == XmergeStage.Committing)
                        Require(++commits == 1 && CurrentEntityCount(db) == 0,
                            "target was already changed at commit boundary");
                });
                Require(reads == files.Length && commits == 1 && merged.FrameCount == files.Length
                    && CurrentEntityCount(db) == files.Length * 5, "incomplete batch or duplicate entities");
                Require(merged.IsolatedFileCount == 1 && merged.ReusedDefinitionCount == 3
                    && merged.SourceCloneAttempts == files.Length + 1,
                    $"unexpected retry count {merged.IsolatedFileCount}/{merged.ReusedDefinitionCount}/{merged.SourceCloneAttempts}");
                using var tx = db.TransactionManager.StartTransaction();
                var model = (BlockTableRecord)tx.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
                var frames = model.Cast<ObjectId>().Select(id => tx.GetObject(id, OpenMode.ForRead))
                    .OfType<BlockReference>().Where(b => !(b is Table)).ToList();
                Require(frames.Count == files.Length && frames.All(b => FrameRegionCollector.IsSupportedFrame(tx, b))
                    && frames.Select(b => b.BlockTableRecord).Distinct().Count() == 2,
                    "isolated frames are unreadable or were duplicated per source");
                Require(frames.Count(b => Math.Abs(FrameRegionCollector.ReadBoundary(tx, b).Width - 120) < 1e-5) == 4,
                    "variant reuse changed frame widths");
            }
            Require(hashes.SequenceEqual(files.Select(FileHash)), "cancel or successful merge wrote a source file");
        }

        private static void VerifyConflictReview(string tempRoot)
        {
            var a = Path.Combine(tempRoot, "axis-a.dwg");
            var b = Path.Combine(tempRoot, "axis-b.dwg");
            var bad = Path.Combine(tempRoot, "missing-machine.dwg");
            CreateSource(a, "xframe", "M6", "PUMP", repeatedTag: "DS");
            CreateSource(b, "xframe", "M6", "FAN", repeatedTag: "US");
            CreateSource(bad, "xframe", "", "");
            var files = new List<string> { a, b };
            string[] tags = { "UPSTREAM_INFO", "CABLE_INFO", "BRIDGE_FRAME_INFO", "CONDUIT_INFO", "DEVICENAME" };
            foreach (string tag in tags)
            {
                string path = Path.Combine(tempRoot, tag + ".dwg");
                CreateSource(path, "xframe", "M6", "C" + files.Count, repeatedTag: tag);
                files.Add(path);
            }
            var hashes = files.ToDictionary(path => path, FileHash);
            using (var db = new Database(true, true))
            {
                bool rejected = false;
                try { XmergeService.Merge(db, new[] { a, bad }); }
                catch (InvalidDataException ex) { rejected = ex.Message.Contains("missing-machine.dwg"); }
                Require(rejected && CurrentEntityCount(db) == 0,
                    "unreadable machine was swallowed or partially committed");
                XmergeResult merged = XmergeService.Merge(db, files);
                Require(merged.FileCount == files.Count && merged.FrameCount == files.Count
                    && merged.EntityCount == 7 * files.Count, "conflict removed a drawing or its marks");
                Require(merged.Conflicts.Length == files.Count, "review should be per frame and tag");
                foreach (string tag in tags)
                    Require(merged.Conflicts.Count(row => row.Tag == tag &&
                        Path.GetFileNameWithoutExtension(row.FilePath) == tag) == 1, "missing conflict " + tag);
                var ds = merged.Conflicts.Single(row => row.FilePath == a && row.Circuit == "PUMP");
                var us = merged.Conflicts.Single(row => row.FilePath == b && row.Circuit == "FAN");
                Require(ds.Field == "DS 下游轴位" && us.Field == "US 上游轴位" &&
                    merged.Conflicts.All(row => row.Values.Contains("11/A (#") &&
                        row.Values.Contains("12/B (#")), "axis details and source block handles");
                Require(ds.Target.MinX != us.Target.MinX || ds.Target.MinY != us.Target.MinY,
                    "distinct merged frames share one location");
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    var model = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
                    var values = new List<string>();
                    foreach (ObjectId id in model)
                    {
                        if (!(tr.GetObject(id, OpenMode.ForRead) is BlockReference block) || block is Table)
                            continue;
                        foreach (ObjectId attr in block.AttributeCollection)
                        {
                            var item = (AttributeReference)tr.GetObject(attr, OpenMode.ForRead);
                            if (item.Tag != "DS" && item.Tag != "US" && !tags.Contains(item.Tag)) continue;
                            values.Add(item.Tag + "=" + item.TextString);
                            var target = merged.Conflicts.Single(row => row.Tag == item.Tag).Target;
                            Require(target.Contains(block.Position.X, block.Position.Y),
                                "axis review points to the wrong merged frame");
                        }
                    }
                    var expected = tags.Concat(new[] { "DS", "US" }).SelectMany(tag =>
                        new[] { tag + "=11/A", tag + "=12/B" });
                    Require(values.OrderBy(s => s).SequenceEqual(expected.OrderBy(s => s)),
                        "conflicting tags or values changed in the destination");
                }
            }
            Require(files.All(path => hashes[path] == FileHash(path)), "axis review changed a source DWG");
        }

        private static void VerifySameBoundsDifferentGeometry(string tempRoot)
        {
            string first = Path.Combine(tempRoot, "diagonal-a.dwg");
            string second = Path.Combine(tempRoot, "diagonal-b.dwg");
            CreateSource(first, "xframe", "DA", "DEV", diagonal: 1);
            CreateSource(second, "xframe", "DB", "DEV", diagonal: -1);
            using (var database = new Database(true, true))
            {
                XmergeResult result = XmergeService.Merge(database, new[] { first, second });
                Require(result.FrameCount == 2, "diagonal source count");
                using (var tr = database.TransactionManager.StartTransaction())
                {
                    var model = (BlockTableRecord)tr.GetObject(database.CurrentSpaceId, OpenMode.ForRead);
                    var directions = new HashSet<int>();
                    foreach (ObjectId id in model)
                    {
                        if (!(tr.GetObject(id, OpenMode.ForRead) is BlockReference frame) || frame is Table)
                            continue;
                        var definition = (BlockTableRecord)tr.GetObject(frame.BlockTableRecord, OpenMode.ForRead);
                        foreach (ObjectId child in definition)
                            if (tr.GetObject(child, OpenMode.ForRead) is Line line)
                                directions.Add(Math.Sign(line.EndPoint.Y - line.StartPoint.Y));
                    }
                    Require(directions.SetEquals(new[] { -1, 1 }),
                        "same extents hid a conflicting internal line");
                }
            }
        }

        private static void VerifyOtherLayoutIsProtected(string tempRoot)
        {
            string source = Path.Combine(tempRoot, "paper-conflict.dwg");
            CreateSource(source, "frame", "MPAPER", "DEV1", 120d);
            using (var database = new Database(true, true))
            {
                SetStandardTextStyle(database, "arial.ttf", 0.85d);
                ObjectId definitionId = CreateCompatibleFrameDefinition(database);
                ObjectId paperFrame;
                using (var transaction = database.TransactionManager.StartTransaction())
                {
                    var blocks = (BlockTable)transaction.GetObject(database.BlockTableId, OpenMode.ForRead);
                    var paper = (BlockTableRecord)transaction.GetObject(blocks[BlockTableRecord.PaperSpace],
                        OpenMode.ForWrite);
                    var frame = new BlockReference(Point3d.Origin, definitionId);
                    paperFrame = paper.AppendEntity(frame);
                    transaction.AddNewlyCreatedDBObject(frame, true);
                    transaction.Commit();
                }
                Require(CurrentEntityCount(database) == 0, "expected empty model space");
                bool undoBefore = database.UndoRecording;
                XmergeResult result = XmergeService.Merge(database, new[] { source });
                Require(undoBefore == database.UndoRecording, "merge changed the target undo setting");
                Require(result.FrameCount == 1, "other layout prevented isolated import");
                Require(CurrentEntityCount(database) == result.EntityCount,
                    "isolated retry left entities from the failed clone");
                using (var transaction = database.TransactionManager.StartTransaction())
                {
                    var reference = (BlockReference)transaction.GetObject(paperFrame, OpenMode.ForRead);
                    Require(reference.BlockTableRecord == definitionId
                        && Math.Abs(FrameRegionCollector.ReadBoundary(transaction, reference).Width - 100d) < 1e-6,
                        "empty model space merge overwrote paper-space geometry");
                }
            }
        }

        /// <summary>
        /// D-051（2026-11-10，用户报告 XMERGE eDwgNeedsRecovery 一个坏文件炸整批）：
        /// 好文件+截断文件 → 确认回调=true 跳过坏文件继续合并并在结果里点名；
        /// 回调=false → 取消并点名坏文件；全部坏文件 → 取消并点名。
        /// </summary>
        private static void VerifyUnreadableFileTolerance(CadContext ctx,
            Database database, string tempRoot)
        {
            int before = CurrentEntityCount(database);
            string goodPath = Path.Combine(tempRoot, "tolerance-good.dwg");
            CreateSource(goodPath, "xframe", "MTOL", "DEVTOL", 100d);
            string badPath = Path.Combine(tempRoot, "tolerance-broken.dwg");
            string badPath2 = Path.Combine(tempRoot, "tolerance-broken-2.dwg");
            byte[] bytes = File.ReadAllBytes(goodPath);
            byte[] truncated = new byte[Math.Max(64, bytes.Length - 2048)];
            Array.Copy(bytes, truncated, truncated.Length);
            File.WriteAllBytes(badPath, truncated);
            File.WriteAllBytes(badPath2, truncated);

            // 选择窗扫描后丢失的文件也必须询问，拒绝后不能悄悄合并其余文件。
            string missing = Path.Combine(tempRoot, "removed-after-review.dwg");
            bool asked = false, cancelled = false;
            try
            {
                XmergeService.Merge(database, new[] { goodPath, missing }, failures =>
                {
                    asked = failures.Count == 1 && failures[0].Path == missing;
                    return false;
                });
            }
            catch (InvalidDataException ex) { cancelled = ex.Message.Contains(missing); }
            Require(asked && cancelled && CurrentEntityCount(database) == before,
                "missing file was silently skipped or modified target on cancellation");

            // 确认回调 = true：只合并好文件，坏文件进 SkippedFiles（含文件名与原因）。
            XmergeResult partial = XmergeService.Merge(database,
                new List<string> { goodPath, badPath }, unreadable => true);
            Require(partial.FileCount == 1, "tolerance: readable file count");
            Require(partial.SkippedFiles.Length == 1,
                "tolerance: skipped file count");
            Require(partial.SkippedFiles[0].Contains("tolerance-broken.dwg"),
                "tolerance: skipped entry names the file (got '"
                + partial.SkippedFiles[0] + "')");
            Require(CurrentEntityCount(database) > before,
                "tolerance: good file was still merged");

            // 确认回调 = false：取消并点名坏文件，图纸不变。
            int afterPartial = CurrentEntityCount(database);
            bool cancelRejected = false;
            try
            {
                XmergeService.Merge(database,
                    new List<string> { goodPath, badPath }, unreadable => false);
            }
            catch (InvalidDataException ex)
            {
                cancelRejected = ex.Message.Contains("tolerance-broken.dwg");
            }
            Require(cancelRejected,
                "tolerance: cancel must name the unreadable file");
            Require(CurrentEntityCount(database) == afterPartial,
                "tolerance: cancel must not change the drawing");

            // 全部坏文件：点名取消。
            bool allBadRejected = false;
            try
            {
                XmergeService.Merge(database,
                    new List<string> { badPath, badPath2 }, unreadable => true);
            }
            catch (InvalidDataException ex)
            {
                allBadRejected = ex.Message.Contains("tolerance-broken.dwg")
                    && ex.Message.Contains("tolerance-broken-2.dwg");
            }
            Require(allBadRejected,
                "tolerance: all-bad selection must be rejected with file names");
        }

        private static void CreateSource(string path, string frameName,
            string machineId, string deviceName, double width = 100d,
            bool includeFrameInfo = false, string standardFont = "arial.ttf",
            double standardXScale = 0.85d, bool emptyText = false, int diagonal = 0,
            string repeatedTag = null, int extraLines = 0)
        {
            using (var database = new Database(true, true))
            {
                using (Transaction transaction = database.TransactionManager.StartTransaction())
                {
                    var blocks = (BlockTable)transaction.GetObject(database.BlockTableId,
                        OpenMode.ForWrite);
                    var styles = (TextStyleTable)transaction.GetObject(
                        database.TextStyleTableId, OpenMode.ForRead);
                    var standard = (TextStyleTableRecord)transaction.GetObject(
                        styles["Standard"], OpenMode.ForWrite);
                    standard.FileName = standardFont;
                    standard.XScale = standardXScale;
                    var definition = new BlockTableRecord { Name = frameName };
                    ObjectId definitionId = blocks.Add(definition);
                    transaction.AddNewlyCreatedDBObject(definition, true);

                    var border = new Polyline(4) { Closed = true };
                    border.AddVertexAt(0, new Point2d(0, 0), 0, 0, 0);
                    border.AddVertexAt(1, new Point2d(width, 0), 0, 0, 0);
                    border.AddVertexAt(2, new Point2d(width, 50), 0, 0, 0);
                    border.AddVertexAt(3, new Point2d(0, 50), 0, 0, 0);
                    definition.AppendEntity(border);
                    transaction.AddNewlyCreatedDBObject(border, true);
                    if (diagonal != 0)
                    {
                        var line = new Line(new Point3d(10, diagonal > 0 ? 10 : 40, 0),
                            new Point3d(90, diagonal > 0 ? 40 : 10, 0));
                        definition.AppendEntity(line);
                        transaction.AddNewlyCreatedDBObject(line, true);
                    }

                    AttributeDefinition power = AddAttribute(transaction, definition,
                        "MACHINEID-POWER", new Point3d(10, 10, 0));
                    AttributeDefinition device = AddAttribute(transaction, definition,
                        "MACHINEID-DEVICE", new Point3d(10, 20, 0));
                    AttributeDefinition frameInfo = includeFrameInfo
                        ? AddAttribute(transaction, definition, "FRAMEINFO_JSON",
                            Point3d.Origin) : null;
                    if (frameInfo != null)
                    {
                        frameInfo.Invisible = true;
                        frameInfo.Preset = true;
                    }

                    var model = (BlockTableRecord)transaction.GetObject(
                        blocks[BlockTableRecord.ModelSpace], OpenMode.ForWrite);
                    var frame = new BlockReference(Point3d.Origin, definitionId);
                    model.AppendEntity(frame);
                    transaction.AddNewlyCreatedDBObject(frame, true);
                    AddAttributeReference(database, transaction, frame, power,
                        machineId + "-POWER");
                    AddAttributeReference(database, transaction, frame, device,
                        machineId + "-" + deviceName);
                    if (frameInfo != null)
                        AddAttributeReference(database, transaction, frame, frameInfo,
                            "{\"machineId\":\"" + machineId + "\"}");

                    if (repeatedTag != null)
                    {
                        var marker = new BlockTableRecord { Name = repeatedTag + "_TEST" };
                        ObjectId markerId = blocks.Add(marker);
                        transaction.AddNewlyCreatedDBObject(marker, true);
                        var tag = AddAttribute(transaction, marker, repeatedTag, Point3d.Origin);
                        for (int i = 0; i < 2; ++i)
                        {
                            var insert = new BlockReference(new Point3d(35 + 25 * i, 15, 0), markerId);
                            model.AppendEntity(insert);
                            transaction.AddNewlyCreatedDBObject(insert, true);
                            AddAttributeReference(database, transaction, insert, tag, i == 0 ? "11/A" : "12/B");
                        }
                    }
                    var inside = new Line(new Point3d(20, 30, 0),
                        new Point3d(width - 20, 30, 0));
                    model.AppendEntity(inside);
                    transaction.AddNewlyCreatedDBObject(inside, true);
                    for (int i = 0; i < extraLines; ++i)
                    {
                        var line = new Line(new Point3d(10, 32 + i * 0.25, 0),
                            new Point3d(width - 10, 32 + i * 0.25, 0));
                        model.AppendEntity(line);
                        transaction.AddNewlyCreatedDBObject(line, true);
                    }
                    var text = new DBText();
                    text.SetDatabaseDefaults(database);
                    text.TextStyleId = standard.ObjectId;
                    text.TextString = emptyText ? "" : machineId;
                    text.Position = new Point3d(30, 40, 0);
                    text.Height = 2.5d;
                    model.AppendEntity(text);
                    transaction.AddNewlyCreatedDBObject(text, true);
                    var table = new Table();
                    table.SetDatabaseDefaults(database);
                    table.SetSize(2, 2);
                    table.Position = new Point3d(5, 25, 0);
                    table.Cells[0, 0].TextString = "TABLE-" + machineId;
                    table.Cells[0, 1].TextString = "项目名称";
                    table.Cells[1, 0].TextString = "1";
                    table.Cells[1, 1].TextString = "电缆";
                    table.GenerateLayout();
                    model.AppendEntity(table);
                    transaction.AddNewlyCreatedDBObject(table, true);
                    var outside = new Line(new Point3d(200, 200, 0),
                        new Point3d(250, 200, 0));
                    model.AppendEntity(outside);
                    transaction.AddNewlyCreatedDBObject(outside, true);
                    transaction.Commit();
                }
                database.SaveAs(path, DwgVersion.Current);
            }
        }

        private static AttributeDefinition AddAttribute(Transaction transaction,
            BlockTableRecord definition, string tag, Point3d position)
        {
            var attribute = new AttributeDefinition
            {
                Tag = tag,
                TextString = "",
                Position = position,
                Height = 2.5
            };
            definition.AppendEntity(attribute);
            transaction.AddNewlyCreatedDBObject(attribute, true);
            return attribute;
        }

        private static void AddAttributeReference(Database database,
            Transaction transaction, BlockReference block,
            AttributeDefinition definition, string value)
        {
            var attribute = new AttributeReference();
            attribute.SetDatabaseDefaults(database);
            attribute.SetAttributeFromBlock(definition, block.BlockTransform);
            attribute.TextString = value;
            block.AttributeCollection.AppendAttribute(attribute);
            transaction.AddNewlyCreatedDBObject(attribute, true);
        }

        private static void ClearCurrentSpace(Database database)
        {
            using (Transaction transaction = database.TransactionManager.StartTransaction())
            {
                BlockTableRecord space = (BlockTableRecord)transaction.GetObject(
                    database.CurrentSpaceId, OpenMode.ForWrite);
                foreach (ObjectId id in space.Cast<ObjectId>().ToArray())
                {
                    Entity entity = transaction.GetObject(id,
                        OpenMode.ForWrite, true) as Entity;
                    if (entity != null && !entity.IsErased) entity.Erase();
                }
                transaction.Commit();
            }
        }

        private static void AddExistingTargetLine(Database database)
        {
            using (Transaction transaction = database.TransactionManager.StartTransaction())
            {
                BlockTableRecord space = (BlockTableRecord)transaction.GetObject(
                    database.CurrentSpaceId, OpenMode.ForWrite);
                var line = new Line(new Point3d(-1000, -1000, 0),
                    new Point3d(-900, -1000, 0));
                space.AppendEntity(line);
                transaction.AddNewlyCreatedDBObject(line, true);
                transaction.Commit();
            }
        }

        private static ObjectId CreateCompatibleFrameDefinition(Database database)
        {
            using (Transaction transaction = database.TransactionManager.StartTransaction())
            {
                var blocks = (BlockTable)transaction.GetObject(database.BlockTableId,
                    OpenMode.ForWrite);
                // Remove existing supported frame definitions to avoid incompatible
                // conflicts. The final-commit DuplicateRecordCloning.Ignore path reuses
                // same-name symbols, so a compatible definition is created below.
                foreach (ObjectId id in blocks.Cast<ObjectId>().ToArray())
                {
                    var existing = transaction.GetObject(id, OpenMode.ForRead, true)
                        as BlockTableRecord;
                    if (existing == null || existing.IsLayout) continue;
                    if (FrameRegionCollector.IsSupportedFrameName(existing.Name))
                    {
                        existing.UpgradeOpen();
                        existing.Erase();
                    }
                }
                var frame = new BlockTableRecord { Name = "frame" };
                ObjectId frameId = blocks.Add(frame);
                transaction.AddNewlyCreatedDBObject(frame, true);

                var border = new Polyline(4) { Closed = true };
                border.AddVertexAt(0, new Point2d(0, 0), 0, 0, 0);
                border.AddVertexAt(1, new Point2d(100, 0), 0, 0, 0);
                border.AddVertexAt(2, new Point2d(100, 50), 0, 0, 0);
                border.AddVertexAt(3, new Point2d(0, 50), 0, 0, 0);
                frame.AppendEntity(border);
                transaction.AddNewlyCreatedDBObject(border, true);

                AddAttribute(transaction, frame, "MACHINEID-POWER",
                    new Point3d(10, 10, 0));
                AddAttribute(transaction, frame, "MACHINEID-DEVICE",
                    new Point3d(10, 20, 0));

                transaction.Commit();
                return frameId;
            }
        }

        private static HashSet<string> MangledBlockNames(Database database)
        {
            using (Transaction transaction = database.TransactionManager.StartTransaction())
            {
                var blocks = (BlockTable)transaction.GetObject(database.BlockTableId,
                    OpenMode.ForRead);
                var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (ObjectId id in blocks)
                {
                    var definition = transaction.GetObject(id, OpenMode.ForRead, true)
                        as BlockTableRecord;
                    if (definition != null && MangledName.IsMatch(definition.Name ?? ""))
                        names.Add(definition.Name);
                }
                return names;
            }
        }

        private static int CurrentEntityCount(Database database)
        {
            using (Transaction transaction = database.TransactionManager.StartTransaction())
            {
                BlockTableRecord space = (BlockTableRecord)transaction.GetObject(
                    database.CurrentSpaceId, OpenMode.ForRead);
                return space.Cast<ObjectId>().Count();
            }
        }

        private static void SetStandardTextXScale(Database database, double xScale)
        {
            using (Transaction transaction = database.TransactionManager.StartTransaction())
            {
                var styles = (TextStyleTable)transaction.GetObject(
                    database.TextStyleTableId, OpenMode.ForWrite);
                if (!styles.Has("Standard")) return;
                var standard = (TextStyleTableRecord)transaction.GetObject(styles["Standard"],
                    OpenMode.ForWrite);
                standard.XScale = xScale;
                transaction.Commit();
            }
        }

        private static double StandardTextXScale(Database database)
        {
            using (Transaction transaction = database.TransactionManager.StartTransaction())
            {
                var styles = (TextStyleTable)transaction.GetObject(
                    database.TextStyleTableId, OpenMode.ForRead);
                if (!styles.Has("Standard")) return double.NaN;
                var standard = (TextStyleTableRecord)transaction.GetObject(styles["Standard"],
                    OpenMode.ForRead);
                return standard.XScale;
            }
        }

        /// <summary>Sets the target Standard text style to match the self-test sources.</summary>
        private static void SetStandardTextStyle(Database database, string font,
            double xscale)
        {
            using (Transaction transaction = database.TransactionManager.StartTransaction())
            {
                var styles = (TextStyleTable)transaction.GetObject(
                    database.TextStyleTableId, OpenMode.ForRead);
                if (!styles.Has("Standard")) return;
                var standard = (TextStyleTableRecord)transaction.GetObject(styles["Standard"],
                    OpenMode.ForWrite);
                standard.FileName = font;
                standard.XScale = xscale;
                transaction.Commit();
            }
        }

        /// <summary>
        /// Real sources may define a different Standard text style than the target drawing.
        /// Sync it so style-aware clone validation sees matching definitions.
        /// </summary>
        private static void SyncStandardStyle(Database target, string sourcePath)
        {
            try
            {
                using (var source = new Database(false, true))
                {
                    source.ReadDwgFile(sourcePath, FileOpenMode.OpenForReadAndAllShare,
                        false, "");
                    source.CloseInput(true);
                    using (Transaction tr = target.TransactionManager.StartTransaction())
                    using (Transaction sr = source.TransactionManager
                        .StartOpenCloseTransaction())
                    {
                        TextStyleTable srcStyles = sr.GetObject(
                            source.TextStyleTableId, OpenMode.ForRead) as TextStyleTable;
                        TextStyleTable tgtStyles = tr.GetObject(
                            target.TextStyleTableId, OpenMode.ForRead) as TextStyleTable;
                        if (srcStyles == null || tgtStyles == null
                            || !srcStyles.Has("Standard") || !tgtStyles.Has("Standard"))
                            return;
                        TextStyleTableRecord src = sr.GetObject(srcStyles["Standard"],
                            OpenMode.ForRead) as TextStyleTableRecord;
                        TextStyleTableRecord tgt = tr.GetObject(tgtStyles["Standard"],
                            OpenMode.ForWrite) as TextStyleTableRecord;
                        if (src == null || tgt == null) return;
                        tgt.FileName = src.FileName;
                        tgt.BigFontFileName = src.BigFontFileName;
                        tgt.XScale = src.XScale;
                        tgt.TextSize = src.TextSize;
                        tr.Commit();
                    }
                }
            }
            catch { }
        }

        private static void VerifyRealSource(CadContext ctx, Database target,
            string tempRoot, string source)
        {
            ClearCurrentSpace(target);
            RenameNamedBlockDefinitions(target);
            AddExistingTargetLine(target);
            string[] sourceFiles = Directory.Exists(source)
                ? Directory.GetFiles(source, "*.dwg", SearchOption.AllDirectories)
                    .OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToArray()
                : new[] { source, source };
            var copies = new List<string>();
            var hashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int index = 0; index < sourceFiles.Length; index++)
            {
                string copy = Path.Combine(tempRoot, "real-"
                    + index.ToString("D3") + "-" + Path.GetFileName(sourceFiles[index]));
                File.Copy(sourceFiles[index], copy, true);
                copies.Add(copy);
                hashes[copy] = FileHash(copy);
            }

            var sourceTables = new List<string>();
            int sourceEntityCount = 0;
            foreach (string path in copies)
                sourceEntityCount += ReadModelSpaceSnapshot(path, sourceTables);
            string[] sourceTableSignatures = sourceTables
                .OrderBy(value => value, StringComparer.Ordinal).ToArray();
            int sourceTableCount = sourceTableSignatures.Length;
            SyncStandardStyle(target, copies[0]);
            XmergeResult result = XmergeService.Merge(ctx, copies);
            Require(result.FrameCount > 0, "real source frame count");
            Require(result.UnplacedEntityCount == 0,
                "real source entities were left at source coordinates");
            Require(result.EntityCount == sourceEntityCount,
                "real source entity count " + sourceEntityCount
                + " became " + result.EntityCount);
            Require(CurrentEntityCount(target) == sourceEntityCount + 1,
                "real source model-space entities were lost");
            Require(copies.All(path => hashes[path] == FileHash(path)),
                "real source file was modified");
            var frameIds = new List<ObjectId>();
            var targetTableSignatures = new List<string>();
            var targetTableDefinitions = new HashSet<ObjectId>();
            int dynamicBlocks = 0;
            int targetTableCount = 0;
            using (Transaction transaction = target.TransactionManager.StartTransaction())
            {
                BlockTableRecord space = (BlockTableRecord)transaction.GetObject(
                    target.CurrentSpaceId, OpenMode.ForRead);
                foreach (ObjectId id in space)
                {
                    Entity entity = transaction.GetObject(id,
                        OpenMode.ForRead, true) as Entity;
                    if (entity is Table table)
                    {
                        targetTableCount++;
                        targetTableSignatures.Add(TableSignature(table));
                        targetTableDefinitions.Add(table.BlockTableRecord);
                    }
                    BlockReference frame = entity as BlockReference;
                    if (frame == null || frame is Table) continue;
                    if (frame.IsDynamicBlock) dynamicBlocks++;
                    if (!FrameRegionCollector.IsSupportedFrame(transaction, frame)) continue;
                    Require(!DefinitionName(transaction, frame).StartsWith("$",
                        StringComparison.Ordinal), "real frame retained a mangled prefix");
                    frameIds.Add(id);
                }
            }
            Require(frameIds.Count == result.FrameCount,
                "real source frames are not XLAYOUT-readable");
            Require(targetTableCount == sourceTableCount,
                "real source table count " + sourceTableCount
                + " became " + targetTableCount);
            Require(targetTableDefinitions.Count == targetTableCount,
                "real source table display definitions were reused: "
                + targetTableDefinitions.Count + "/" + targetTableCount);
            Require(targetTableSignatures.OrderBy(value => value, StringComparer.Ordinal)
                    .SequenceEqual(sourceTableSignatures, StringComparer.Ordinal),
                "real source table contents changed during merge");
            FrameRegionCollection regions = FrameRegionCollector.CollectForLayout(ctx,
                frameIds.ToArray());
            int groupedTableCount;
            using (Transaction transaction = target.TransactionManager.StartTransaction())
                groupedTableCount = regions.Groups.SelectMany(group => group.EntityIds)
                    .Distinct().Count(id => transaction.GetObject(id,
                        OpenMode.ForRead, true) is Table);
            Require(groupedTableCount == sourceTableCount,
                "real source tables were not moved with their frames: "
                + groupedTableCount + "/" + sourceTableCount);
            Require(dynamicBlocks > 0, "real source contains no dynamic block coverage");
        }

        private static int ReadModelSpaceSnapshot(string path,
            ICollection<string> tableSignatures)
        {
            using (var database = new Database(false, true))
            {
                database.ReadDwgFile(path, FileOpenMode.OpenForReadAndAllShare, false, "");
                database.CloseInput(true);
                using (Transaction transaction = database.TransactionManager.StartTransaction())
                {
                    BlockTable blocks = (BlockTable)transaction.GetObject(
                        database.BlockTableId, OpenMode.ForRead);
                    BlockTableRecord space = (BlockTableRecord)transaction.GetObject(
                        blocks[BlockTableRecord.ModelSpace], OpenMode.ForRead);
                    foreach (ObjectId id in space)
                    {
                        Table table = transaction.GetObject(id,
                            OpenMode.ForRead, true) as Table;
                        if (table != null) tableSignatures.Add(TableSignature(table));
                    }
                    return space.Cast<ObjectId>().Count();
                }
            }
        }

        private static string TableSignature(Table table)
        {
            var values = new List<string>
            {
                table.Rows.Count.ToString(), table.Columns.Count.ToString()
            };
            for (int row = 0; row < table.Rows.Count; row++)
                for (int column = 0; column < table.Columns.Count; column++)
                {
                    string value = table.Cells[row, column].TextString ?? "";
                    values.Add(value.Length + ":" + value);
                }
            return string.Join("|", values);
        }

        private static void RenameNamedBlockDefinitions(Database database)
        {
            using (Transaction transaction = database.TransactionManager.StartTransaction())
            {
                var blocks = (BlockTable)transaction.GetObject(database.BlockTableId,
                    OpenMode.ForRead);
                int index = 0;
                foreach (ObjectId id in blocks.Cast<ObjectId>().ToArray())
                {
                    var definition = transaction.GetObject(id, OpenMode.ForRead, true)
                        as BlockTableRecord;
                    if (definition == null || definition.IsLayout
                        || definition.Name.StartsWith("*", StringComparison.Ordinal)
                        || definition.IsDependent) continue;
                    string name;
                    do { name = "UNCAD_SELFTEST_EXISTING_BLOCK_" + index++; }
                    while (blocks.Has(name));
                    definition.UpgradeOpen();
                    definition.Name = name;
                }
                transaction.Commit();
            }
        }

        private static string DefinitionName(Transaction transaction, BlockReference block)
        {
            ObjectId id = block.IsDynamicBlock
                ? block.DynamicBlockTableRecord : block.BlockTableRecord;
            BlockTableRecord definition = transaction.GetObject(id,
                OpenMode.ForRead, true) as BlockTableRecord;
            return definition?.Name ?? "";
        }

        private static string FileHash(string path)
        {
            using (SHA256 algorithm = SHA256.Create())
            using (FileStream stream = File.OpenRead(path))
                return BitConverter.ToString(algorithm.ComputeHash(stream));
        }

        private static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException("Xmerge self-test: " + message);
        }

        private static void Pass(Document document)
        {
            document.Editor.WriteMessage("\nUNCAD_XMERGE_SELFTEST:PASS\n");
            string resultPath = Environment.GetEnvironmentVariable(
                "UNCAD_CAD_INTEGRATION_RESULT");
            if (!string.IsNullOrWhiteSpace(resultPath))
                File.WriteAllText(resultPath, "PASS");
        }

    }
}
