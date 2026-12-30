using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using FontDescriptor = Autodesk.AutoCAD.GraphicsInterface.FontDescriptor;
using UNCAD.Cad;
using UNCAD.Cad.Frame;
using UNCAD.Core.Dwg;
using UNCAD.Core.Geometry;
using UNCAD.Core.Submission;
using UNCAD.Infra;

namespace UNCAD.Features.XLayout
{
    internal enum XmergeStage { Sources, Layout, Verifying, Committing }

    internal sealed class XmergeResult
    {
        public int FileCount { get; set; }
        public int FrameCount { get; set; }
        public int EntityCount { get; set; }
        public int UnplacedEntityCount { get; set; }
        public int IsolatedFileCount { get; set; }
        public int ReusedDefinitionCount { get; set; }
        public int SourceCloneAttempts { get; set; }
        public long ReadMilliseconds { get; set; }
        public long StageMilliseconds { get; set; }
        public long LayoutMilliseconds { get; set; }
        public long CommitMilliseconds { get; set; }
        public long TotalMilliseconds { get; set; }
        public string[] Files { get; set; } = Array.Empty<string>();
        public XmergeConflict[] Conflicts { get; set; } = Array.Empty<XmergeConflict>();
        /// <summary>D-051（2026-11-10）：无法读取而被跳过的文件（"路径 —— 原因"）。</summary>
        public string[] SkippedFiles { get; set; } = Array.Empty<string>();
    }

    /// <summary>D-051：一个无法读取的源文件（路径 + 用户可读原因）。</summary>
    internal sealed class UnreadableDrawing
    {
        public string Path { get; set; }
        public string Reason { get; set; }
    }

    /// <summary>
    /// Collects source frames in detached databases, builds the complete layout in RAM,
    /// then commits that prepared drawing to the active space in one operation.
    /// </summary>
    internal static partial class XmergeService
    {
        private static readonly Regex MangledName = new Regex(
            @"^(?:\$\d+\$)+|(?:\$\d+\$)+$",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        public static XmergeResult Merge(CadContext ctx, IEnumerable<string> filePaths)
        {
            if (ctx == null) throw new ArgumentNullException(nameof(ctx));
            return Merge(ctx.Db, filePaths);
        }

        public static XmergeResult Merge(Database database, IEnumerable<string> filePaths)
            => Merge(database, filePaths, null);

        public static XmergeResult Merge(CadContext ctx, IEnumerable<string> filePaths,
            Func<IReadOnlyList<UnreadableDrawing>, bool> continueWithoutFailed,
            Action<XmergeStage, int, int, string> report = null)
        {
            if (ctx == null) throw new ArgumentNullException(nameof(ctx));
            return Merge(ctx.Db, filePaths, continueWithoutFailed, report);
        }

        /// <summary>
        /// D-051（2026-11-10，用户报告 XMERGE eDwgNeedsRecovery 一个坏文件炸整批）：
        /// 逐文件读取容错。真机探针证明侧库 ReadDwgFile 对损坏/待恢复 DWG 在全部
        /// FileOpenMode×allowCP 组合下都会抛异常（不存在静默自动恢复），因此坏文件
        /// 只能收集起来交给调用方：continueWithoutFailed 回调返回 true 才跳过并
        /// 继续合并可读文件（结果窗与命令行都会列出被跳过文件）；返回 false 或
        /// 未提供回调则取消并点名全部坏文件。全部文件都读不了时同样点名取消。
        /// </summary>
        public static XmergeResult Merge(Database database,
            IEnumerable<string> filePaths,
            Func<IReadOnlyList<UnreadableDrawing>, bool> continueWithoutFailed,
            Action<XmergeStage, int, int, string> report = null)
        {
            if (database == null) throw new ArgumentNullException(nameof(database));
            string activeDrawing = GetFullPathOrEmpty(database.Filename);
            var fileSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string raw in filePaths ?? Enumerable.Empty<string>())
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                string path = GetFullPathOrEmpty(raw);
                if (path.Length > 0 && !string.Equals(path, activeDrawing,
                    StringComparison.OrdinalIgnoreCase)) fileSet.Add(path);
            }
            string[] files = fileSet.OrderBy(value => value,
                StringComparer.OrdinalIgnoreCase).ToArray();
            if (files.Length == 0) throw new InvalidDataException("没有可合并的 DWG 文件。");

            var readable = new List<string>();
            var unreadable = new List<UnreadableDrawing>();
            var frames = new List<ImportedFrame>();
            var unplacedFiles = new List<string>();
            var result = new XmergeResult();
            var variants = new BlockVariants();
            var readClock = new Stopwatch();
            var stageClock = new Stopwatch();
            var elapsed = Stopwatch.StartNew();
            using var staging = new Database(true, true);
            // 脱离文档的侧库默认没有撤销记录，WblockCloneObjects 可能在事务
            // 回滚后仍留有副本。显式启用，再用最终实体计数兜底。
            staging.DisableUndoRecording(false);
            try
            {
                // 一次只打开一个源库。所有重试均在临时库内完成，不在目标图中逐份写入。
                report?.Invoke(XmergeStage.Sources, 0, files.Length, Path.GetFileName(files[0]));
                for (int i = 0; i < files.Length; ++i)
                {
                    string file = files[i];
                    readClock.Start();
                    using (ImportedDrawing source = TryReadSource(file, unreadable))
                    {
                        readClock.Stop();
                        if (source != null)
                        {
                            stageClock.Start();
                            StageSource(staging, source, readable.Count == 0, result, variants);
                            readable.Add(file);
                            frames.AddRange(source.Frames);
                            result.EntityCount += source.EntityIds.Count;
                            result.UnplacedEntityCount += source.UnplacedEntityCount;
                            if (source.UnplacedEntityCount > 0) unplacedFiles.Add(file);
                            stageClock.Stop();
                        }
                    }
                    report?.Invoke(XmergeStage.Sources, i + 1, files.Length, Path.GetFileName(file));
                }
                if (unreadable.Count > 0)
                {
                    if (readable.Count == 0)
                        throw new InvalidDataException(BuildUnreadableMessage(unreadable,
                            "所选文件全部无法读取，已取消："));
                    elapsed.Stop();
                    bool proceed = continueWithoutFailed != null && continueWithoutFailed(unreadable);
                    elapsed.Start();
                    if (!proceed)
                        throw new InvalidDataException(BuildUnreadableMessage(unreadable,
                            "已取消合并。以下文件无法读取："));
                }
                result.ReadMilliseconds = readClock.ElapsedMilliseconds;
                result.StageMilliseconds = stageClock.ElapsedMilliseconds;
                result.FileCount = readable.Count;
                result.FrameCount = frames.Count;
                result.Files = readable.ToArray();
                result.SkippedFiles = unreadable.Select(item => item.Path + " —— " + item.Reason).ToArray();
                var clock = Stopwatch.StartNew();
                report?.Invoke(XmergeStage.Layout, 0, frames.Count, "");
                using var prepared = ArrangeInMemory(staging, frames, result, report);
                result.LayoutMilliseconds = clock.ElapsedMilliseconds;
                // 写入前最后一次处理取消。提交阶段不泵用户输入，不留下半份图纸。
                report?.Invoke(XmergeStage.Verifying, result.EntityCount, result.EntityCount, "");
                report?.Invoke(XmergeStage.Committing, 0, result.EntityCount, "");
                clock.Restart();
                CommitPrepared(database, prepared);
                result.CommitMilliseconds = clock.ElapsedMilliseconds;
                result.TotalMilliseconds = elapsed.ElapsedMilliseconds;
                if (result.UnplacedEntityCount > 0)
                    Log.Warn("Xmerge 有 " + result.UnplacedEntityCount
                        + " 个无可用坐标的实体无法随图框移动，已按源坐标导入: "
                        + string.Join("、", unplacedFiles));
                return result;
            }
            catch (IncompatibleCloneException ex)
            {
                throw new InvalidDataException(ex.Message, ex);
            }
        }

        private static ImportedDrawing TryReadSource(string file, List<UnreadableDrawing> unreadable)
        {
            if (!File.Exists(file))
            {
                unreadable.Add(new UnreadableDrawing
                {
                    Path = file,
                    Reason = "文件不存在或无法访问，请检查路径和读取权限"
                });
                return null;
            }
            try { return ReadSource(file); }
            catch (Autodesk.AutoCAD.Runtime.Exception ex)
                when (ex.ErrorStatus != Autodesk.AutoCAD.Runtime.ErrorStatus.UserBreak)
            {
                unreadable.Add(new UnreadableDrawing { Path = file, Reason = DescribeReadFailure(ex) });
                Log.Warn("Xmerge 无法读取源文件: " + file + " (" + ex.ErrorStatus + ")");
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                unreadable.Add(new UnreadableDrawing { Path = file, Reason = ex.Message });
            }
            return null;
        }

        private static void CommitPrepared(Database database, PreparedDrawing prepared)
        {
            // 目标也可能是无撤销记录的侧库，或用户关闭了 UNDO。AutoCAD 此时
            // 中止事务仍可能保留 WblockCloneObjects 的实体，导致重试后出现两份。
            bool restoreDisabled = !database.UndoRecording;
            if (restoreDisabled) database.DisableUndoRecording(false);
            try
            {
                if (!database.UndoRecording)
                    throw new InvalidOperationException("无法保障合并失败时回滚，未写入当前图纸。");
                CommitWithRollback(database, prepared);
            }
            finally
            {
                if (restoreDisabled) database.DisableUndoRecording(true);
            }
        }

        private static void CommitWithRollback(Database database, PreparedDrawing prepared)
        {
            bool targetHasEntities;
            using (Transaction transaction = database.TransactionManager.StartTransaction())
            {
                BlockTableRecord target = transaction.GetObject(database.CurrentSpaceId,
                    OpenMode.ForRead) as BlockTableRecord;
                if (target == null) throw new InvalidOperationException("无法打开当前图纸空间。");
                targetHasEntities = target.Cast<ObjectId>().Any()
                    || HasContentInOtherLayouts(database, transaction, target.ObjectId);
                transaction.Commit();
            }

            DuplicateRecordCloning policy = targetHasEntities
                ? DuplicateRecordCloning.Ignore
                : DuplicateRecordCloning.Replace;
            try
            {
                CommitPreparedOnce(database, prepared, targetHasEntities, policy);
            }
            catch (IncompatibleCloneException) when (targetHasEntities
                && policy == DuplicateRecordCloning.Ignore)
            {
                // The first attempt is deliberately conservative. If an existing drawing
                // has a same-name block with different geometry, retry the whole transaction
                // with AutoCAD's reference-safe name mangling so source geometry is retained.
                Log.Warn("Xmerge 检测到当前图纸存在不兼容的同名块定义，"
                    + "本次来源将使用独立块名称重新导入。");
                CommitPreparedOnce(database, prepared, true,
                    DuplicateRecordCloning.MangleName);
            }
        }

        // Replace 和 Standard 文字样式作用于整库。当前空间空白时，仍要保护
        // 其它布局及模型中的图形。新建布局自带的视口本身不等于已绘图。
        private static bool HasContentInOtherLayouts(Database database, Transaction transaction,
            ObjectId currentSpace)
        {
            var layouts = (DBDictionary)transaction.GetObject(database.LayoutDictionaryId,
                OpenMode.ForRead);
            foreach (DBDictionaryEntry entry in layouts)
            {
                var layout = (Layout)transaction.GetObject(entry.Value, OpenMode.ForRead);
                if (layout.BlockTableRecordId == currentSpace) continue;
                var space = (BlockTableRecord)transaction.GetObject(layout.BlockTableRecordId,
                    OpenMode.ForRead);
                foreach (ObjectId id in space)
                    if (!(transaction.GetObject(id, OpenMode.ForRead) is Viewport)) return true;
            }
            return false;
        }

        private static void CommitPreparedOnce(Database database, PreparedDrawing prepared,
            bool targetHasEntities, DuplicateRecordCloning policy)
        {
            using (Transaction transaction = database.TransactionManager.StartTransaction())
            {
                BlockTableRecord target = transaction.GetObject(database.CurrentSpaceId,
                    OpenMode.ForWrite) as BlockTableRecord;
                if (target == null) throw new InvalidOperationException("无法打开当前图纸空间。");
                if (!targetHasEntities)
                    StyleManager.CopyStandardTextStyle(prepared.Database,
                        database, transaction);
                using var mapping = new IdMapping();
                prepared.Database.WblockCloneObjects(prepared.EntityIds, target.ObjectId,
                    mapping, policy, false);
                if (policy == DuplicateRecordCloning.MangleName)
                    NormalizeClonedBlockNames(database, transaction, mapping);
                ValidateClones(prepared.Snapshots, mapping, transaction,
                    "写入当前图纸", policy);
                RecomputeClonedTables(prepared.EntityIds, mapping, transaction);
                transaction.Commit();
            }
        }

        private static void StageSource(Database staging, ImportedDrawing source,
            bool first, XmergeResult result, BlockVariants variants)
        {
            DuplicateRecordCloning policy = first
                ? DuplicateRecordCloning.Replace : DuplicateRecordCloning.Ignore;
            int reused = variants.Apply(source.Database);
            try
            {
                ++result.SourceCloneAttempts;
                CloneSource(staging, source, policy);
                result.ReusedDefinitionCount += reused;
            }
            catch (IncompatibleCloneException ex) when (policy == DuplicateRecordCloning.Ignore)
            {
                // D-022：仅放弃冲突源自己的事务，之前验证通过的图形不再重复克隆。
                ++result.SourceCloneAttempts;
                CloneSource(staging, source, DuplicateRecordCloning.MangleName, variants, ex.SourceId);
                ++result.IsolatedFileCount;
            }
        }

        private static void CloneSource(Database staging, ImportedDrawing source,
            DuplicateRecordCloning policy, BlockVariants variants = null, ObjectId conflict = default)
        {
            using (var transaction = staging.TransactionManager.StartTransaction())
            using (var mapping = new IdMapping())
            {
                var target = (BlockTableRecord)transaction.GetObject(staging.CurrentSpaceId,
                    OpenMode.ForWrite);
                if (policy == DuplicateRecordCloning.Replace)
                    StyleManager.CopyStandardTextStyle(source.Database, staging, transaction);
                string stage = "合并 " + Path.GetFileName(source.Path);
                source.Database.WblockCloneObjects(source.EntityIds, target.ObjectId,
                    mapping, policy, false);
                if (policy == DuplicateRecordCloning.MangleName)
                    NormalizeClonedBlockNames(staging, transaction, mapping);
                ValidateClones(source.Snapshots, mapping, transaction, stage, policy);
                variants?.Remember(conflict, mapping, transaction);

                // 源图 ObjectId 随侧库释放后不可用。只将验证过的目标 ID 交给后续排版。
                foreach (ImportedFrame frame in source.Frames)
                    for (int i = 0; i < frame.EntityIds.Count; ++i)
                        frame.EntityIds[i] = MappedId(mapping, frame.EntityIds[i], stage);
                transaction.Commit();
            }
        }

        private static PreparedDrawing ArrangeInMemory(Database database,
            List<ImportedFrame> frames, XmergeResult result, Action<XmergeStage, int, int, string> report)
        {
            var items = frames.Select((frame, index) => new XLayoutFrameItem(frame.MachineId,
                frame.DeviceName, frame.Boundary, index.ToString(CultureInfo.InvariantCulture))).ToArray();
            var placements = XLayoutLayout.Arrange(items).ToDictionary(placement => placement.Item);
            var reviews = new List<XmergeConflict>();
            var moved = new HashSet<ObjectId>();
            using (Transaction transaction = database.TransactionManager.StartTransaction())
            {
                var target = (BlockTableRecord)transaction.GetObject(database.CurrentSpaceId,
                    OpenMode.ForRead);
                for (int i = 0; i < frames.Count; ++i)
                {
                    ImportedFrame frame = frames[i];
                    XLayoutPlacement placement = placements[items[i]];
                    foreach (var issue in frame.Readings.Conflicts())
                        reviews.Add(new XmergeConflict(frame.Path, frame.Handle, issue.Tag,
                            issue.Details, placement, frame.Elevation));
                    var transform = Matrix3d.Displacement(new Vector3d(placement.TranslationX,
                        placement.TranslationY, 0d));
                    foreach (ObjectId id in frame.EntityIds)
                    {
                        if (!moved.Add(id)) continue;
                        var entity = (Entity)transaction.GetObject(id, OpenMode.ForWrite);
                        entity.TransformBy(transform);
                    }
                    report?.Invoke(XmergeStage.Layout, i + 1, frames.Count, frame.DeviceName);
                }
                result.Conflicts = reviews.ToArray();
                ObjectId[] ids = target.Cast<ObjectId>().ToArray();
                if (ids.Length != result.EntityCount)
                    throw new InvalidDataException("临时图纸实体数量与源图不符（"
                        + ids.Length + " / " + result.EntityCount + "），未写入当前图纸。");
                List<EntitySnapshot> snapshots = CaptureSnapshots(transaction, ids, report);
                transaction.Commit();
                return new PreparedDrawing(database, new ObjectIdCollection(ids), snapshots);
            }
        }

        /// <summary>D-051：把 AutoCAD 读取异常翻译成用户可读、可行动的原因。</summary>
        internal static string DescribeReadFailure(
            Autodesk.AutoCAD.Runtime.Exception exception)
        {
            switch (exception.ErrorStatus)
            {
                case Autodesk.AutoCAD.Runtime.ErrorStatus.DwgNeedsRecovery:
                    return "图纸需要修复（上次保存可能被中断）：请在 AutoCAD 中打开该文件"
                        + "让其自动恢复并保存，然后再合并";
                case Autodesk.AutoCAD.Runtime.ErrorStatus.EndOfFile:
                case Autodesk.AutoCAD.Runtime.ErrorStatus.FilerError:
                    return "文件已损坏或不是有效的 DWG";
                case Autodesk.AutoCAD.Runtime.ErrorStatus.FileSharingViolation:
                    return "文件正被其他程序占用，请关闭后重试";
                default:
                    return "无法读取（" + exception.ErrorStatus + "）";
            }
        }

        private static string BuildUnreadableMessage(
            IReadOnlyList<UnreadableDrawing> unreadable, string headline)
            => headline + "\r\n" + string.Join("\r\n", unreadable.Select(item =>
                "  " + item.Path + " —— " + item.Reason));

        private static ImportedDrawing ReadSource(string path)
        {
            var database = new Database(false, true);
            try
            {
                database.ReadDwgFile(path, FileOpenMode.OpenForReadAndAllShare, false, "");
                database.CloseInput(true);
                NormalizeInMemoryBlockNames(database);

                ObjectId modelSpaceId;
                var allIds = new List<ObjectId>();
                var frameIds = new List<ObjectId>();
                using (Transaction transaction = database.TransactionManager.StartTransaction())
                {
                    BlockTable blocks = transaction.GetObject(database.BlockTableId,
                        OpenMode.ForRead) as BlockTable;
                    modelSpaceId = blocks?[BlockTableRecord.ModelSpace] ?? ObjectId.Null;
                    BlockTableRecord modelSpace = modelSpaceId.IsNull ? null
                        : transaction.GetObject(modelSpaceId,
                            OpenMode.ForRead) as BlockTableRecord;
                    if (modelSpace != null)
                    {
                        foreach (ObjectId id in modelSpace)
                        {
                            Entity entity = transaction.GetObject(id,
                                OpenMode.ForRead, true) as Entity;
                            if (entity == null || entity.IsErased) continue;
                            allIds.Add(id);
                            if (entity is BlockReference block && !(entity is Table)
                                && IsSourceFrame(transaction, block))
                                frameIds.Add(id);
                        }
                    }
                    transaction.Commit();
                }

                if (allIds.Count == 0)
                    throw new InvalidDataException("DWG 没有模型空间实体: " + path);
                if (frameIds.Count == 0)
                    throw new InvalidDataException("DWG 未识别到图框（"
                        + FrameRegionCollector.SupportedFrameDescription + "）: " + path);

                FrameRegionCollection regions = FrameRegionCollector.CollectForLayout(
                    database, modelSpaceId, frameIds.ToArray());
                if (regions.Errors.Count > 0)
                    throw new InvalidDataException("DWG 图框识别失败: " + path + "；"
                        + string.Join("；", regions.Errors));
                if (regions.Groups.Count == 0)
                    throw new InvalidDataException("DWG 没有有效图框: " + path);

                var frames = new List<ImportedFrame>();
                List<EntitySnapshot> snapshots;
                int unplaced;
                using (Transaction transaction = database.TransactionManager.StartTransaction())
                {
                    var definitions = new CadBlockDefinitionReader(transaction);
                    foreach (FrameRegionGroup group in regions.Groups)
                    {
                        (string MachineId, string DeviceName) identity;
                        var readings = new XmergeFrameReadings();
                        try
                        {
                            identity = FrameIdentityReader.ReadForMerge(transaction, group, definitions, readings);
                        }
                        catch (Exception ex)
                        {
                            throw new InvalidDataException("DWG 图框 " + group.Handle
                                + " 身份读取失败: " + path + "；" + ex.Message, ex);
                        }
                        string machineId = (identity.MachineId ?? "").Trim();
                        if (machineId.Length == 0)
                            throw new InvalidDataException("DWG 图框 " + group.Handle
                                + " 缺少机台ID: " + path);
                        frames.Add(new ImportedFrame(path, group, machineId,
                            (identity.DeviceName ?? "").Trim(), readings));
                    }
                    unplaced = AssignRemainingEntities(transaction, allIds, frames);
                    snapshots = CaptureSnapshots(transaction, allIds);
                    transaction.Commit();
                }

                return new ImportedDrawing(path, database,
                    new ObjectIdCollection(allIds.ToArray()), frames, snapshots, unplaced);
            }
            catch
            {
                database.Dispose();
                throw;
            }
        }

        private static List<EntitySnapshot> CaptureSnapshots(Transaction transaction,
            IReadOnlyList<ObjectId> ids, Action<XmergeStage, int, int, string> report = null)
        {
            var result = new List<EntitySnapshot>(ids.Count);
            var geometry = new Dictionary<ObjectId, string[]>();
            foreach (ObjectId id in ids)
            {
                if (report != null && result.Count % 64 == 0)
                    report(XmergeStage.Verifying, result.Count, ids.Count, "");
                Entity entity = transaction.GetObject(id, OpenMode.ForRead, true) as Entity;
                if (entity == null || entity.IsErased) continue;
                result.Add(EntitySnapshot.Capture(transaction, entity, geometry));
            }
            return result;
        }

        private static int AssignRemainingEntities(Transaction transaction,
            IReadOnlyList<ObjectId> allIds, IReadOnlyList<ImportedFrame> frames)
        {
            var assigned = new HashSet<ObjectId>(frames.SelectMany(frame => frame.EntityIds));
            foreach (ObjectId id in allIds ?? Array.Empty<ObjectId>())
            {
                if (assigned.Contains(id)) continue;
                Entity entity = transaction.GetObject(id, OpenMode.ForRead, true) as Entity;
                ImportedFrame owner = TryEntityCenter(entity, out Point3d center)
                    ? NearestFrame(frames, center)
                    : frames.Count == 1 ? frames[0] : null;
                if (owner == null) continue;
                owner.EntityIds.Add(id);
                assigned.Add(id);
            }
            return Math.Max(0, (allIds?.Count ?? 0) - assigned.Count);
        }

        private static ImportedFrame NearestFrame(IReadOnlyList<ImportedFrame> frames,
            Point3d point)
        {
            ImportedFrame best = null;
            double bestDistance = double.MaxValue;
            foreach (ImportedFrame frame in frames ?? Array.Empty<ImportedFrame>())
            {
                double dx = point.X < frame.Boundary.MinX
                    ? frame.Boundary.MinX - point.X
                    : point.X > frame.Boundary.MaxX ? point.X - frame.Boundary.MaxX : 0d;
                double dy = point.Y < frame.Boundary.MinY
                    ? frame.Boundary.MinY - point.Y
                    : point.Y > frame.Boundary.MaxY ? point.Y - frame.Boundary.MaxY : 0d;
                double distance = dx * dx + dy * dy;
                if (best == null || distance < bestDistance
                    || (Math.Abs(distance - bestDistance) < 0.0000001d
                        && FrameRectangle.CompareReadingOrder(frame.Boundary,
                            best.Boundary) < 0))
                {
                    best = frame;
                    bestDistance = distance;
                }
            }
            return best;
        }

        private static bool TryEntityCenter(Entity entity, out Point3d center)
        {
            center = Point3d.Origin;
            if (entity == null || entity.IsErased) return false;
            try
            {
                Extents3d extents = entity.GeometricExtents;
                center = new Point3d((extents.MinPoint.X + extents.MaxPoint.X) / 2d,
                    (extents.MinPoint.Y + extents.MaxPoint.Y) / 2d,
                    (extents.MinPoint.Z + extents.MaxPoint.Z) / 2d);
                if (IsFinite(center)) return true;
            }
            catch { }
            if (entity is BlockReference block && IsFinite(block.Position))
            {
                center = block.Position;
                return true;
            }
            return false;
        }

        private static bool IsFinite(Point3d point)
            => !double.IsNaN(point.X) && !double.IsInfinity(point.X)
                && !double.IsNaN(point.Y) && !double.IsInfinity(point.Y)
                && !double.IsNaN(point.Z) && !double.IsInfinity(point.Z);

        private static void RecomputeClonedTables(ObjectIdCollection sourceIds,
            IdMapping mapping, Transaction transaction)
        {
            foreach (ObjectId sourceId in sourceIds)
            {
                ObjectId cloneId = MappedId(mapping, sourceId, "刷新合并表格");
                Table table = transaction.GetObject(cloneId,
                    OpenMode.ForRead, true) as Table;
                if (table == null) continue;
                table.UpgradeOpen();
                table.RecomputeTableBlock(true);
            }
        }

        private static void ValidateClones(IReadOnlyList<EntitySnapshot> expected,
            IdMapping mapping, Transaction transaction, string stage,
            DuplicateRecordCloning policy)
        {
            // Ignore/Replace bounds expose a same-name definition being silently reused.
            // MangleName already isolates every conflicting definition; AutoCAD may lazily
            // regenerate dynamic-block extents after that clone even when its state is intact.
            bool compareEntityBounds = policy != DuplicateRecordCloning.MangleName;
            var geometry = new Dictionary<ObjectId, string[]>();
            foreach (EntitySnapshot snapshot in expected ?? Array.Empty<EntitySnapshot>())
            {
                ObjectId cloneId = MappedId(mapping, snapshot.Id, stage);
                Entity clone = transaction.GetObject(cloneId, OpenMode.ForRead, true) as Entity;
                if (clone == null || clone.IsErased)
                    throw new InvalidDataException(stage + " 时实体 " + snapshot.Handle
                        + " 未完整复制。");
                EntitySnapshot actual = EntitySnapshot.Capture(transaction, clone, geometry);
                if (!snapshot.Matches(actual, compareEntityBounds, mapping, transaction, out string reason))
                    throw new IncompatibleCloneException(snapshot.Id, stage + " 时实体 " + snapshot.Handle
                        + " 的同名定义不兼容（" + reason
                        + "）。操作已停止，请使用空白图纸或统一源块版本。");
            }
        }

        private static void NormalizeInMemoryBlockNames(Database database)
        {
            using (Transaction transaction = database.TransactionManager.StartTransaction())
            {
                BlockTable blocks = transaction.GetObject(database.BlockTableId,
                    OpenMode.ForRead) as BlockTable;
                if (blocks == null) return;
                foreach (ObjectId id in blocks.Cast<ObjectId>().ToArray())
                {
                    BlockTableRecord record = transaction.GetObject(id,
                        OpenMode.ForRead, true) as BlockTableRecord;
                    if (record == null) continue;
                    string name = record.Name ?? "";
                    string cleanName = LogicalName(name);
                    if (cleanName.Length == 0 || cleanName.StartsWith("*",
                        StringComparison.Ordinal) || string.Equals(cleanName, name,
                        StringComparison.Ordinal)) continue;
                    if (blocks.Has(cleanName))
                    {
                        // A suffix already follows the naming contract used by existing
                        // readers. Only convert the old $N$name prefix form here.
                        if (!name.StartsWith("$", StringComparison.Ordinal)) continue;
                        cleanName = NextMangledBlockName(blocks, cleanName);
                    }
                    record.UpgradeOpen();
                    record.Name = cleanName;
                }
                transaction.Commit();
            }
        }

        private static string NextMangledBlockName(SymbolTable table, string cleanName)
        {
            for (int index = 0; index < int.MaxValue; index++)
            {
                string candidate = cleanName + "$"
                    + index.ToString(CultureInfo.InvariantCulture) + "$";
                if (!table.Has(candidate)) return candidate;
            }
            throw new InvalidOperationException("无法为冲突块生成唯一名称: " + cleanName);
        }

        private static ObjectId MappedId(IdMapping mapping, ObjectId sourceId, string stage)
        {
            try
            {
                IdPair pair = mapping[sourceId];
                if (pair.IsCloned && !pair.Value.IsNull && pair.Value.IsValid)
                    return pair.Value;
            }
            catch { }
            throw new InvalidDataException(stage + " 时对象 " + sourceId
                + " 未被完整复制。");
        }

        private static string GetFullPathOrEmpty(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return "";
            try { return Path.GetFullPath(path); }
            catch (Exception ex)
            {
                Log.Warn("Xmerge 忽略无效 DWG 路径: " + path + "，" + ex.Message);
                return "";
            }
        }

        private static string LogicalName(string name)
            => MangledName.Replace(name ?? "", "");

        internal static bool IsSourceFrameName(string name)
            => FrameRegionCollector.IsSupportedFrameName(LogicalName(name));

        internal static bool SameResolvedFont(string sourceFile, string clonedFile,
            FontDescriptor left, FontDescriptor right)
        {
            if (string.IsNullOrWhiteSpace(sourceFile) || !string.IsNullOrEmpty(clonedFile)
                || !(sourceFile.EndsWith(".ttf", StringComparison.OrdinalIgnoreCase)
                    || sourceFile.EndsWith(".ttc", StringComparison.OrdinalIgnoreCase))) return false;
            return !string.IsNullOrWhiteSpace(left.TypeFace)
                && string.Equals(left.TypeFace, right.TypeFace, StringComparison.OrdinalIgnoreCase)
                && left.Bold == right.Bold && left.Italic == right.Italic
                && left.CharacterSet == right.CharacterSet && left.PitchAndFamily == right.PitchAndFamily;
        }

        private static bool IsSourceFrame(Transaction transaction, BlockReference block)
        {
            if (FrameRegionCollector.IsSupportedFrame(transaction, block)) return true;
            foreach (ObjectId definitionId in FrameRegionCollector.DefinitionIds(block))
            {
                try
                {
                    BlockTableRecord definition = transaction.GetObject(definitionId,
                        OpenMode.ForRead, true) as BlockTableRecord;
                    if (definition != null && IsSourceFrameName(definition.Name)) return true;
                }
                catch { }
            }
            return false;
        }

        private static string AttributeText(AttributeReference attribute)
        {
            if (attribute == null) return "";
            if (!attribute.IsMTextAttribute) return attribute.TextString ?? "";
            using (MText text = attribute.MTextAttribute)
                return text?.Contents ?? attribute.TextString ?? "";
        }

        private static string FormatValue(object value)
        {
            if (value == null) return "<null>";
            if (value is double number)
                return number.ToString("G15", CultureInfo.InvariantCulture);
            if (value is Point3d point)
                return FormatValue(point.X) + "," + FormatValue(point.Y) + ","
                    + FormatValue(point.Z);
            if (value is IFormattable formattable)
                return formattable.ToString(null, CultureInfo.InvariantCulture) ?? "";
            return Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
        }

        private sealed class IncompatibleCloneException : Exception
        {
            public IncompatibleCloneException(ObjectId sourceId, string message) : base(message)
                => SourceId = sourceId;
            public ObjectId SourceId { get; }
        }

        // 居中/右对齐文字的 Position 由 AutoCAD 按当前字体重新排版。
        // 原图作者指定的是对齐点，只有 Align/Fit 同时指定了两个端点。
        internal readonly struct TextPlacement
        {
            private readonly Point3d _anchor;
            private readonly Point3d _start;
            private readonly string _state;

            public TextPlacement(DBText text)
            {
                if (!FrameRegionCollector.TryAnnotationAnchor(text, out _anchor))
                    throw new InvalidOperationException("文字对齐点无效。");
                _start = text.HorizontalMode == TextHorizontalMode.TextAlign
                    || text.HorizontalMode == TextHorizontalMode.TextFit ? text.Position : _anchor;
                _state = (text is AttributeReference a ? a.Tag : "") + "\u001f"
                    + text.Justify + "/" + FormatValue(text.Height) + "/" + FormatValue(text.Rotation)
                    + "/" + FormatValue(text.WidthFactor) + "/" + FormatValue(text.Oblique)
                    + "/" + text.IsMirroredInX + "/" + text.IsMirroredInY
                    + "/" + FormatValue(text.Normal.X) + "," + FormatValue(text.Normal.Y)
                    + "," + FormatValue(text.Normal.Z) + "/" + text.TextString;
            }

            public bool Matches(TextPlacement other)
                => _state == other._state && _anchor.DistanceTo(other._anchor) <= 1e-5
                    && _start.DistanceTo(other._start) <= 1e-5;
        }

        private sealed class EntitySnapshot
        {
            private EntitySnapshot(ObjectId id, string handle, string type,
                BoundsSnapshot bounds, BoundsSnapshot frameBoundary, string blockState,
                string styleSignature, string[] staticGeometry, TextPlacement[] placements)
            {
                Id = id;
                Handle = handle;
                Type = type;
                Bounds = bounds;
                FrameBoundary = frameBoundary;
                BlockState = blockState;
                StyleSignature = styleSignature;
                StaticGeometry = staticGeometry;
                Placements = placements;
            }

            public ObjectId Id { get; }
            public string Handle { get; }
            private string Type { get; }
            private BoundsSnapshot Bounds { get; }
            private BoundsSnapshot FrameBoundary { get; }
            private string BlockState { get; }
            private string StyleSignature { get; }
            private string[] StaticGeometry { get; }
            private TextPlacement[] Placements { get; }

            public static EntitySnapshot Capture(Transaction transaction, Entity entity,
                Dictionary<ObjectId, string[]> geometry)
            {
                BlockReference block = entity as BlockReference;
                BoundsSnapshot frameBoundary = null;
                if (block != null && !(entity is Table) && IsSourceFrame(transaction, block))
                {
                    try
                    {
                        frameBoundary = BoundsSnapshot.FromFrame(
                            FrameRegionCollector.ReadBoundary(transaction, block));
                    }
                    catch { }
                }
                // 静态图框的实际边线、内部几何和属性分别核对。再向 AutoCAD
                // 请求整个块的 GeometricExtents 会反复排印全部标题栏文字。
                bool staticFrame = frameBoundary != null && !block.IsDynamicBlock;
                bool aligned = entity is DBText text && text.Justify != AttachmentPoint.BaseLeft;
                var visible = staticFrame || (block != null && !(entity is Table) && block.IsDynamicBlock)
                    ? new List<TextPlacement>() : null;
                string state = block != null && !(entity is Table)
                    ? CaptureBlockState(transaction, block, visible) : "";
                return new EntitySnapshot(entity.ObjectId, entity.Handle.ToString(),
                    entity.GetType().FullName ?? entity.GetType().Name,
                    staticFrame || aligned ? null : BoundsSnapshot.TryCapture(entity),
                    frameBoundary, state,
                    CaptureStyleSignature(transaction, entity),
                    block == null || block is Table || block.IsDynamicBlock ? Array.Empty<string>()
                        : CaptureStaticGeometry(transaction, block.BlockTableRecord, geometry),
                    aligned ? new[] { new TextPlacement((DBText)entity) }
                        : visible?.ToArray() ?? Array.Empty<TextPlacement>());
            }

            public bool Matches(EntitySnapshot other, bool compareEntityBounds,
                IdMapping mapping, Transaction transaction, out string reason)
            {
                if (other == null || !string.Equals(Type, other.Type,
                    StringComparison.Ordinal))
                {
                    reason = "实体类型变化";
                    return false;
                }
                if (FrameBoundary != null && (other.FrameBoundary == null
                    || !FrameBoundary.NearlyEquals(other.FrameBoundary)))
                {
                    reason = "图框边界变化 " + FrameBoundary + " -> "
                        + (other.FrameBoundary?.ToString() ?? "<none>");
                    return false;
                }
                if (!SamePlacements(Placements, other.Placements))
                {
                    reason = "文字内容、对齐点或排版参数变化";
                    return false;
                }
                if (compareEntityBounds && Bounds != null
                    && (other.Bounds == null || !Bounds.NearlyEquals(other.Bounds))
                    && !(other.Bounds != null && BlockState.Length > 0
                        && SameClonedDynamicGeometry(other.Id, mapping, transaction)))
                {
                    reason = Type + " 几何范围变化";
                    return false;
                }
                if (!string.Equals(BlockState, other.BlockState, StringComparison.Ordinal))
                {
                    reason = "块属性或动态参数变化 "
                        + DescribeStateDifference(BlockState, other.BlockState);
                    return false;
                }
                if (compareEntityBounds && !StaticGeometry.SequenceEqual(other.StaticGeometry))
                {
                    reason = "同名静态块的内部图形变化";
                    return false;
                }
                if (!string.Equals(StyleSignature, other.StyleSignature, StringComparison.Ordinal)
                    && !SameClonedTrueTypeStyle(Id, other.Id, mapping, transaction))
                {
                    reason = "实体线型或文字样式不兼容（源: "
                        + (StyleSignature ?? "<none>") + " -> 实际: "
                        + (other.StyleSignature ?? "<none>") + "）";
                    return false;
                }
                reason = "";
                return true;
            }

            private static bool SamePlacements(IReadOnlyList<TextPlacement> a,
                IReadOnlyList<TextPlacement> b)
            {
                if (a.Count != b.Count) return false;
                for (int i = 0; i < a.Count; ++i)
                    if (!a[i].Matches(b[i])) return false;
                return true;
            }

            private static BlockReference SingleNestedBlock(Transaction tr, BlockReference wrapper)
            {
                if (wrapper.AttributeCollection.Count != 0) return null;
                var def = (BlockTableRecord)tr.GetObject(wrapper.BlockTableRecord, OpenMode.ForRead);
                ObjectId[] ids = def.Cast<ObjectId>().Take(2).ToArray();
                return ids.Length == 1 ? tr.GetObject(ids[0], OpenMode.ForRead) as BlockReference : null;
            }

            // 活动文档会重排动态块的属性，造成整块外包框变化。须核实本次
            // 复制的定义、实例实际使用的匿名图形及可见属性，不能只比外包框。
            private bool SameClonedDynamicGeometry(ObjectId targetId,
                IdMapping mapping, Transaction targetTransaction)
            {
                try
                {
                    using var sourceTransaction = Id.Database.TransactionManager
                        .StartOpenCloseTransaction();
                    var a = (BlockReference)sourceTransaction.GetObject(Id, OpenMode.ForRead);
                    var b = (BlockReference)targetTransaction.GetObject(targetId, OpenMode.ForRead);
                    if (!a.IsDynamicBlock && !b.IsDynamicBlock)
                    {
                        // 有的图纸把一个带属性的动态块再封装为静态块。只展开这
                        // 一层，外层定义和唯一子参照都必须是本次复制的原对象。
                        IdPair wrapper = mapping[a.BlockTableRecord];
                        if (!wrapper.IsCloned || wrapper.Value != b.BlockTableRecord) return false;
                        a = SingleNestedBlock(sourceTransaction, a);
                        b = SingleNestedBlock(targetTransaction, b);
                        if (a == null || b == null || !a.IsDynamicBlock || !b.IsDynamicBlock) return false;
                        IdPair nested = mapping[a.ObjectId];
                        if (!nested.IsCloned || nested.Value != b.ObjectId) return false;
                        var left = new List<TextPlacement>();
                        var right = new List<TextPlacement>();
                        if (CaptureBlockState(sourceTransaction, a, left)
                                != CaptureBlockState(targetTransaction, b, right)
                            || left.Count == 0 || !SamePlacements(left, right)) return false;
                    }
                    else if (Placements.Length == 0) return false;
                    if (!a.IsDynamicBlock || !b.IsDynamicBlock) return false;
                    IdPair pair = mapping[a.DynamicBlockTableRecord];
                    if (pair.Value != b.DynamicBlockTableRecord) return false;
                    var cache = new Dictionary<ObjectId, string[]>();
                    if (!pair.IsCloned)
                    {
                        // 删除图元后再次导入时，库中仍有同名定义。只有实际匿名块
                        // 是新复制的，并且基础定义几何也一致，才属于同一版块。
                        IdPair evaluated = mapping[a.BlockTableRecord];
                        if (!evaluated.IsCloned || evaluated.Value != b.BlockTableRecord
                            || !CaptureStaticGeometry(sourceTransaction, a.DynamicBlockTableRecord, cache)
                                .SequenceEqual(CaptureStaticGeometry(targetTransaction,
                                    b.DynamicBlockTableRecord, cache))) return false;
                    }
                    string[] original = CaptureStaticGeometry(sourceTransaction, a.BlockTableRecord, cache);
                    return original.Length > 0 && original.SequenceEqual(
                        CaptureStaticGeometry(targetTransaction, b.BlockTableRecord, cache));
                }
                catch { return false; }
            }

            // AutoCAD 克隆某些 TrueType 样式时只保留字体描述符，清空 FileName。
            // 仅接受本次确实复制、所有字体参数一致的样式。不能放宽同名复用或 SHX。
            private static bool SameClonedTrueTypeStyle(ObjectId sourceId, ObjectId targetId,
                IdMapping mapping, Transaction targetTransaction)
            {
                try
                {
                    using var sourceTransaction = sourceId.Database.TransactionManager
                        .StartOpenCloseTransaction();
                    var source = (Entity)sourceTransaction.GetObject(sourceId, OpenMode.ForRead);
                    var target = (Entity)targetTransaction.GetObject(targetId, OpenMode.ForRead);
                    ObjectId from = TextStyleOf(source), to = TextStyleOf(target);
                    if (from.IsNull || to.IsNull) return false;
                    IdPair pair = mapping[from];
                    if (!pair.IsCloned || pair.Value != to
                        || ReadSymbolName(sourceTransaction, source.LinetypeId)
                            != ReadSymbolName(targetTransaction, target.LinetypeId)) return false;
                    var a = (TextStyleTableRecord)sourceTransaction.GetObject(from, OpenMode.ForRead);
                    var b = (TextStyleTableRecord)targetTransaction.GetObject(to, OpenMode.ForRead);
                    return SameResolvedFont(a.FileName, b.FileName, a.Font, b.Font)
                        && a.IsVertical == b.IsVertical && a.IsShapeFile == b.IsShapeFile
                        && a.BigFontFileName == b.BigFontFileName && a.XScale == b.XScale
                        && a.TextSize == b.TextSize && a.ObliquingAngle == b.ObliquingAngle;
                }
                catch { return false; }
            }

            private static ObjectId TextStyleOf(Entity entity)
                => entity is DBText text ? text.TextStyleId
                    : entity is MText mText ? mText.TextStyleId : ObjectId.Null;

            // 相同外框并不能证明内部图形一致。按定义缓存，避免每个参照重复
            // 生成明细。动态块沿用属性/参数检查，新增的非常量属性定义仍兼容。
            internal static string[] CaptureStaticGeometry(Transaction transaction, ObjectId id,
                Dictionary<ObjectId, string[]> cache)
            {
                if (cache.TryGetValue(id, out string[] previous)) return previous;
                var definition = (BlockTableRecord)transaction.GetObject(id, OpenMode.ForRead);
                var items = new List<string>();
                foreach (ObjectId child in definition)
                {
                    var entity = transaction.GetObject(child, OpenMode.ForRead) as Entity;
                    if (entity == null || entity is AttributeDefinition) continue;
                    string shape = "";
                    if (entity is Line line)
                        shape = FormatValue(line.StartPoint) + "/" + FormatValue(line.EndPoint);
                    else if (entity is Polyline poly)
                        shape = poly.Closed + "/" + string.Join("/", Enumerable.Range(0, poly.NumberOfVertices)
                            .Select(i => FormatValue(poly.GetPoint3dAt(i)) + "," + FormatValue(poly.GetBulgeAt(i))
                                + "," + FormatValue(poly.GetStartWidthAt(i)) + "," + FormatValue(poly.GetEndWidthAt(i))));
                    else if (entity is Circle circle)
                        shape = FormatValue(circle.Center) + "/" + FormatValue(circle.Radius);
                    else if (entity is Arc arc)
                        shape = FormatValue(arc.Center) + "/" + FormatValue(arc.StartPoint)
                            + "/" + FormatValue(arc.EndPoint) + "/" + FormatValue(arc.TotalAngle);
                    else if (entity is DBText text)
                        shape = FormatValue(text.Position) + "/" + FormatValue(text.Rotation)
                            + "/" + FormatValue(text.Height) + "/" + FormatValue(text.WidthFactor)
                            + "/" + FormatValue(text.Oblique) + "/" + text.TextString;
                    else if (entity is MText mtext)
                        shape = FormatValue(mtext.Location) + "/" + FormatValue(mtext.Rotation)
                            + "/" + FormatValue(mtext.TextHeight) + "/" + FormatValue(mtext.Width)
                            + "/" + mtext.Contents;
                    else if (entity is Spline || entity is Ellipse || entity is Hatch)
                        shape = BoundsSnapshot.TryCapture(entity)?.ToString() ?? "";
                    items.Add(entity.GetType().Name + "|" + LogicalName(entity.Layer) + "|"
                        + entity.ColorIndex + "|" + CaptureStyleSignature(transaction, entity) + "|" + shape);
                }
                items.Sort(StringComparer.Ordinal);
                return cache[id] = items.ToArray();
            }

            private static string DescribeStateDifference(string expected, string actual)
            {
                string[] before = (expected ?? "").Split(
                    new[] { '\u001d' }, StringSplitOptions.RemoveEmptyEntries);
                string[] after = (actual ?? "").Split(
                    new[] { '\u001d' }, StringSplitOptions.RemoveEmptyEntries);
                string removed = before.Except(after, StringComparer.Ordinal).FirstOrDefault();
                string added = after.Except(before, StringComparer.Ordinal).FirstOrDefault();
                return "[" + DisplayState(removed) + "] -> [" + DisplayState(added) + "]";
            }

            private static string DisplayState(string value)
            {
                string result = (value ?? "<none>").Replace('\u001f', '|')
                    .Replace('\u001e', ',');
                return result.Length <= 240 ? result : result.Substring(0, 240) + "...";
            }

            /// <summary>
            /// Captures the named symbol definitions a cloned entity resolves to in its
            /// own database: the linetype identity and, for text, the text style that
            /// produced the visible appearance.  In Ignore mode WblockCloneObjects reuses
            /// same-name records, so a clone can silently resolve to the target's version;
            /// comparing the two signatures makes that detectable.
            /// </summary>
            private static string CaptureStyleSignature(Transaction transaction,
                Entity entity)
            {
                if (entity == null) return "";
                var parts = new List<string>();
                try
                {
                    ObjectId linetypeId = entity.LinetypeId;
                    string linetypeName = linetypeId.IsNull ? "ByLayer"
                        : ReadSymbolName(transaction, linetypeId);
                    parts.Add("L:" + linetypeName);
                }
                catch { }

                string style = entity is DBText text
                    ? ReadStyleSignature(transaction, text.TextStyleId)
                    : entity is MText mText
                        ? ReadStyleSignature(transaction, mText.TextStyleId)
                        : null;
                if (style != null) parts.Add("T:" + style);

                return parts.Count == 0 ? "" : string.Join("|", parts);
            }

            private static string ReadSymbolName(Transaction transaction, ObjectId id)
            {
                try
                {
                    SymbolTableRecord record = transaction.GetObject(id,
                        OpenMode.ForRead, true) as SymbolTableRecord;
                    return record != null ? LogicalName(record.Name) : id.ToString();
                }
                catch { return id.ToString(); }
            }

            private static string ReadStyleSignature(Transaction transaction,
                ObjectId styleId)
            {
                if (styleId.IsNull) return null;
                try
                {
                    TextStyleTableRecord style = transaction.GetObject(styleId,
                        OpenMode.ForRead, true) as TextStyleTableRecord;
                    if (style == null) return null;
                    string file = style.FileName ?? "";
                    if (file.Length == 0)
                    {
                        var font = style.Font;
                        file = $"[{font.TypeFace},{font.Bold},{font.Italic},{font.CharacterSet},{font.PitchAndFamily}]";
                    }
                    return file + ":" + (style.BigFontFileName ?? "")
                        + ":" + FormatValue(style.XScale);
                }
                catch { return null; }
            }

            private static string CaptureBlockState(Transaction transaction,
                BlockReference block, List<TextPlacement> visible)
            {
                var values = new List<string>
                {
                    "name=" + DefinitionName(transaction, block),
                    "position=" + FormatValue(block.Position),
                    "normal=" + FormatValue(block.Normal.X) + "," + FormatValue(block.Normal.Y)
                        + "," + FormatValue(block.Normal.Z),
                    "rotation=" + FormatValue(block.Rotation),
                    "scale=" + FormatValue(block.ScaleFactors.X) + ","
                        + FormatValue(block.ScaleFactors.Y) + ","
                        + FormatValue(block.ScaleFactors.Z)
                };

                foreach (ObjectId attributeId in block.AttributeCollection)
                {
                    AttributeReference attribute = transaction.GetObject(attributeId,
                        OpenMode.ForRead, true) as AttributeReference;
                    if (attribute != null)
                    {
                        values.Add("attribute=" + (attribute.Tag ?? "") + "\u001f"
                            + AttributeText(attribute));
                        if (visible != null && !attribute.Invisible)
                            visible.Add(new TextPlacement(attribute));
                    }
                }

                foreach (ObjectId definitionId in FrameRegionCollector.DefinitionIds(block))
                {
                    BlockTableRecord definition = transaction.GetObject(definitionId,
                        OpenMode.ForRead, true) as BlockTableRecord;
                    if (definition == null) continue;
                    foreach (ObjectId childId in definition)
                    {
                        AttributeDefinition attribute = transaction.GetObject(childId,
                            OpenMode.ForRead, true) as AttributeDefinition;
                        // Non-constant definitions are schema only; their per-instance
                        // AttributeReference values are compared above. Old and new frames
                        // may legitimately differ by the added FRAMEINFO_JSON definition.
                        if (attribute != null && attribute.Constant)
                            values.Add("definition-attribute=" + (attribute.Tag ?? "")
                                + "\u001f" + attribute.Constant + "\u001f"
                                + (attribute.TextString ?? ""));
                    }
                }

                if (block.IsDynamicBlock)
                {
                    foreach (DynamicBlockReferenceProperty property
                        in block.DynamicBlockReferencePropertyCollection)
                    {
                        string[] allowed;
                        try
                        {
                            allowed = (property.GetAllowedValues() ?? Array.Empty<object>())
                                .Select(FormatValue).OrderBy(value => value,
                                    StringComparer.Ordinal).ToArray();
                        }
                        catch
                        {
                            allowed = Array.Empty<string>();
                        }
                        values.Add("dynamic=" + (property.PropertyName ?? "") + "\u001f"
                            + property.ReadOnly + "\u001f" + FormatValue(property.Value)
                            + "\u001f" + string.Join("\u001e", allowed));
                    }
                }
                values.Sort(StringComparer.Ordinal);
                return string.Join("\u001d", values);
            }

            private static string DefinitionName(Transaction transaction,
                BlockReference block)
            {
                ObjectId id = block.BlockTableRecord;
                try
                {
                    if (block.IsDynamicBlock && !block.DynamicBlockTableRecord.IsNull)
                        id = block.DynamicBlockTableRecord;
                }
                catch { }
                BlockTableRecord definition = transaction.GetObject(id,
                    OpenMode.ForRead, true) as BlockTableRecord;
                return LogicalName(definition?.Name);
            }
        }

        private sealed class BoundsSnapshot
        {
            private BoundsSnapshot(Extents3d extents)
            {
                MinX = extents.MinPoint.X;
                MinY = extents.MinPoint.Y;
                MinZ = extents.MinPoint.Z;
                MaxX = extents.MaxPoint.X;
                MaxY = extents.MaxPoint.Y;
                MaxZ = extents.MaxPoint.Z;
            }

            private double MinX { get; }
            private double MinY { get; }
            private double MinZ { get; }
            private double MaxX { get; }
            private double MaxY { get; }
            private double MaxZ { get; }

            public static BoundsSnapshot TryCapture(Entity entity)
            {
                try { return new BoundsSnapshot(entity.GeometricExtents); }
                catch { return null; }
            }

            public static BoundsSnapshot FromFrame(FrameRectangle frame)
            {
                if (frame == null) return null;
                return new BoundsSnapshot(new Extents3d(
                    new Point3d(frame.MinX, frame.MinY, 0d),
                    new Point3d(frame.MaxX, frame.MaxY, 0d)));
            }

            public bool NearlyEquals(BoundsSnapshot other)
            {
                if (other == null) return false;
                double scale = new[] { MinX, MinY, MinZ, MaxX, MaxY, MaxZ,
                    other.MinX, other.MinY, other.MinZ, other.MaxX, other.MaxY,
                    other.MaxZ }.Select(Math.Abs).Concat(new[] { 1d }).Max();
                double tolerance = scale * 0.00000001d;
                return Math.Abs(MinX - other.MinX) <= tolerance
                    && Math.Abs(MinY - other.MinY) <= tolerance
                    && Math.Abs(MinZ - other.MinZ) <= tolerance
                    && Math.Abs(MaxX - other.MaxX) <= tolerance
                    && Math.Abs(MaxY - other.MaxY) <= tolerance
                    && Math.Abs(MaxZ - other.MaxZ) <= tolerance;
            }

            public override string ToString()
                => "[" + FormatValue(MinX) + "," + FormatValue(MinY) + ","
                    + FormatValue(MinZ) + "]-[" + FormatValue(MaxX) + ","
                    + FormatValue(MaxY) + "," + FormatValue(MaxZ) + "]";
        }

        private sealed class ImportedFrame
        {
            public ImportedFrame(string path, FrameRegionGroup group, string machineId, string deviceName,
                XmergeFrameReadings readings)
            {
                Path = path;
                Boundary = group.Boundary;
                Handle = group.Handle;
                Elevation = group.Elevation;
                Readings = readings;
                MachineId = machineId ?? "";
                DeviceName = deviceName ?? "";
                EntityIds = group.EntityIds.Distinct().ToList();
            }

            public string Path { get; }
            public FrameRectangle Boundary { get; }
            public string Handle { get; }
            public double Elevation { get; }
            public XmergeFrameReadings Readings { get; }
            public string MachineId { get; }
            public string DeviceName { get; }
            public List<ObjectId> EntityIds { get; }
        }

        private sealed class ImportedDrawing : IDisposable
        {
            public ImportedDrawing(string path, Database database,
                ObjectIdCollection entityIds, List<ImportedFrame> frames,
                List<EntitySnapshot> snapshots, int unplacedEntityCount)
            {
                Path = path;
                Database = database;
                EntityIds = entityIds;
                Frames = frames;
                Snapshots = snapshots;
                UnplacedEntityCount = unplacedEntityCount;
            }

            public string Path { get; }
            public Database Database { get; }
            public ObjectIdCollection EntityIds { get; }
            public List<ImportedFrame> Frames { get; }
            public List<EntitySnapshot> Snapshots { get; }
            public int UnplacedEntityCount { get; }

            public void Dispose()
            {
                try { EntityIds.Dispose(); }
                finally { Database.Dispose(); }
            }
        }

        private sealed class PreparedDrawing : IDisposable
        {
            public PreparedDrawing(Database database, ObjectIdCollection entityIds,
                List<EntitySnapshot> snapshots)
            {
                Database = database;
                EntityIds = entityIds;
                Snapshots = snapshots;
            }

            public Database Database { get; }
            public ObjectIdCollection EntityIds { get; }
            public List<EntitySnapshot> Snapshots { get; }

            public void Dispose() => EntityIds.Dispose();
        }
    }
}
