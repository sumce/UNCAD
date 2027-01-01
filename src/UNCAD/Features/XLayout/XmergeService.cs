using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using UNCAD.Cad;
using UNCAD.Cad.Frame;
using UNCAD.Core.Dwg;
using UNCAD.Core.Geometry;
using UNCAD.Core.Submission;
using UNCAD.Infra;

namespace UNCAD.Features.XLayout
{
    internal sealed class XmergeResult
    {
        public int FileCount { get; set; }
        public int FrameCount { get; set; }
        public int EntityCount { get; set; }
        public int UnplacedEntityCount { get; set; }
        public string[] Files { get; set; } = Array.Empty<string>();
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
    internal static class XmergeService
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
            Func<IReadOnlyList<UnreadableDrawing>, bool> continueWithoutFailed)
        {
            if (ctx == null) throw new ArgumentNullException(nameof(ctx));
            return Merge(ctx.Db, filePaths, continueWithoutFailed);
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
            Func<IReadOnlyList<UnreadableDrawing>, bool> continueWithoutFailed)
        {
            if (database == null) throw new ArgumentNullException(nameof(database));
            string activeDrawing = GetFullPathOrEmpty(database.Filename);
            var unreadable = new List<UnreadableDrawing>();
            var fileSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string raw in filePaths ?? Enumerable.Empty<string>())
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                string path = GetFullPathOrEmpty(raw);
                if (path.Length == 0)
                    unreadable.Add(new UnreadableDrawing { Path = raw, Reason = "DWG 路径无效，请检查路径" });
                else if (!string.Equals(path, activeDrawing, StringComparison.OrdinalIgnoreCase))
                    fileSet.Add(path);
            }
            string[] files = fileSet.OrderBy(value => value,
                StringComparer.OrdinalIgnoreCase).ToArray();
            if (files.Length == 0 && unreadable.Count == 0)
                throw new InvalidDataException("没有可合并的 DWG 文件。");

            var sources = new List<ImportedDrawing>();
            PreparedDrawing prepared = null;
            try
            {
                // Every source stays detached and read-only on disk. Nothing reaches the
                // user's drawing until collection and the complete RAM layout both succeed.
                foreach (string file in files)
                {
                    try
                    {
                        if (!File.Exists(file))
                            throw new FileNotFoundException("文件不存在或无法访问，请检查路径和读取权限");
                        sources.Add(ReadSource(file));
                    }
                    catch (Autodesk.AutoCAD.Runtime.Exception ex) when (!Cancelled(ex))
                    {
                        unreadable.Add(new UnreadableDrawing
                        {
                            Path = file,
                            Reason = DescribeReadFailure(ex)
                        });
                    }
                    catch (Exception ex) when (!Cancelled(ex) && (ex is IOException
                        || ex is UnauthorizedAccessException || ex is InvalidDataException
                        || ex is System.Security.SecurityException))
                    {
                        unreadable.Add(new UnreadableDrawing { Path = file, Reason = ex.Message });
                    }
                }
                if (unreadable.Count > 0)
                {
                    if (sources.Count == 0)
                        throw new InvalidDataException(BuildUnreadableMessage(unreadable,
                            "所选文件全部无法读取，已取消："));
                    bool proceed = continueWithoutFailed != null
                        && continueWithoutFailed(unreadable);
                    if (!proceed)
                        throw new InvalidDataException(BuildUnreadableMessage(unreadable,
                            "已取消合并。以下文件无法读取："));
                }
                string[] readableFiles = sources.Select(source => source.Path).ToArray();
                List<ImportedFrame> frames = sources.SelectMany(source => source.Frames).ToList();
                var itemByFrame = new Dictionary<ImportedFrame, XLayoutFrameItem>();
                var items = frames.Select((frame, index) =>
                {
                    var item = new XLayoutFrameItem(frame.MachineId, frame.DeviceName,
                        frame.Boundary, index.ToString(CultureInfo.InvariantCulture));
                    itemByFrame.Add(frame, item);
                    return item;
                }).ToList();
                Dictionary<XLayoutFrameItem, XLayoutPlacement> placements =
                    XLayoutLayout.Arrange(items).ToDictionary(placement => placement.Item);
                prepared = BuildInMemory(sources, itemByFrame, placements);

                CommitPrepared(database, prepared);

                int unplaced = sources.Sum(source => source.UnplacedEntityCount);
                if (unplaced > 0)
                    Log.Warn("Xmerge 有 " + unplaced + " 个无可用坐标的实体无法随图框移动，"
                        + "已按源坐标导入: "
                        + string.Join("、", sources.Where(source =>
                                source.UnplacedEntityCount > 0)
                            .Select(source => source.Path)));
                return new XmergeResult
                {
                    FileCount = readableFiles.Length,
                    FrameCount = frames.Count,
                    EntityCount = prepared.Snapshots.Count,
                    UnplacedEntityCount = unplaced,
                    Files = readableFiles,
                    SkippedFiles = unreadable.Select(item =>
                        item.Path + " —— " + item.Reason).ToArray()
                };
            }
            catch (IncompatibleCloneException ex)
            {
                // Keep the public command contract stable while allowing the retry path
                // to distinguish a recoverable same-name conflict from other bad data.
                throw new InvalidDataException(ex.Message, ex);
            }
            finally
            {
                prepared?.Dispose();
                foreach (ImportedDrawing source in sources) source.Dispose();
            }
        }

        private static void CommitPrepared(Database database, PreparedDrawing prepared)
        {
            bool targetHasEntities;
            using (Transaction transaction = database.TransactionManager.StartTransaction())
            {
                BlockTableRecord target = transaction.GetObject(database.CurrentSpaceId,
                    OpenMode.ForRead) as BlockTableRecord;
                if (target == null) throw new InvalidOperationException("无法打开当前图纸空间。");
                targetHasEntities = target.Cast<ObjectId>().Any();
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
                var mapping = new IdMapping();
                prepared.Database.WblockCloneObjects(prepared.EntityIds, target.ObjectId,
                    mapping, policy, false);
                ValidateClones(prepared.Snapshots, mapping, transaction,
                    "写入当前图纸", policy);
                RecomputeClonedTables(prepared.EntityIds, mapping, transaction);
                transaction.Commit();
            }
        }

        private static PreparedDrawing BuildInMemory(IReadOnlyList<ImportedDrawing> sources,
            IDictionary<ImportedFrame, XLayoutFrameItem> itemByFrame,
            IDictionary<XLayoutFrameItem, XLayoutPlacement> placements)
        {
            var mangleSources = new HashSet<int>();
            while (true)
            {
                try
                {
                    return BuildInMemoryOnce(sources, itemByFrame, placements, mangleSources);
                }
                catch (SourceCloneConflictException conflict)
                {
                    if (!mangleSources.Add(conflict.SourceIndex)) throw;
                    Log.Warn("Xmerge 合并 " + Path.GetFileName(conflict.SourcePath)
                        + " 时发现不兼容的同名块定义，已改用独立块名称重试。");
                }
            }
        }

        private static PreparedDrawing BuildInMemoryOnce(
            IReadOnlyList<ImportedDrawing> sources,
            IDictionary<ImportedFrame, XLayoutFrameItem> itemByFrame,
            IDictionary<XLayoutFrameItem, XLayoutPlacement> placements,
            ISet<int> mangleSources)
        {
            var database = new Database(true, true);
            try
            {
                using (Transaction transaction = database.TransactionManager.StartTransaction())
                {
                    BlockTableRecord target = transaction.GetObject(database.CurrentSpaceId,
                        OpenMode.ForWrite) as BlockTableRecord;
                    if (target == null) throw new InvalidOperationException(
                        "无法创建内存聚合图纸。");

                    bool first = true;
                    var moved = new HashSet<ObjectId>();
                    for (int sourceIndex = 0; sourceIndex < sources.Count; sourceIndex++)
                    {
                        ImportedDrawing source = sources[sourceIndex];
                        if (first)
                            StyleManager.CopyStandardTextStyle(source.Database, database,
                                transaction);
                        DuplicateRecordCloning policy = first
                            ? DuplicateRecordCloning.Replace
                            : mangleSources.Contains(sourceIndex)
                                ? DuplicateRecordCloning.MangleName
                                : DuplicateRecordCloning.Ignore;
                        var mapping = new IdMapping();
                        try
                        {
                            source.Database.WblockCloneObjects(source.EntityIds, target.ObjectId,
                                mapping, policy, false);
                            ValidateClones(source.Snapshots, mapping, transaction,
                                "合并 " + source.Path, policy);
                        }
                        catch (IncompatibleCloneException) when (
                            policy == DuplicateRecordCloning.Ignore)
                        {
                            throw new SourceCloneConflictException(sourceIndex,
                                source.Path);
                        }

                        foreach (ImportedFrame frame in source.Frames)
                        {
                            XLayoutPlacement placement = placements[itemByFrame[frame]];
                            var displacement = new Vector3d(placement.TranslationX,
                                placement.TranslationY, 0d);
                            foreach (ObjectId sourceId in frame.EntityIds)
                            {
                                ObjectId cloneId = MappedId(mapping, sourceId,
                                    source.Path);
                                if (!moved.Add(cloneId)) continue;
                                Entity entity = RequireEntity(transaction, cloneId, OpenMode.ForWrite,
                                    "移动 " + source.Path + " 源对象 " + sourceId);
                                entity.TransformBy(Matrix3d.Displacement(displacement));
                            }
                        }
                        first = false;
                    }

                    var ids = new ObjectIdCollection(target.Cast<ObjectId>().ToArray());
                    List<EntitySnapshot> snapshots = CaptureSnapshots(transaction, ids, "内存聚合图纸");
                    transaction.Commit();
                    return new PreparedDrawing(database, ids, snapshots);
                }
            }
            catch
            {
                database.Dispose();
                throw;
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
                            // 源模型空间最初枚举时忽略历史删除项。一旦收录，后续各阶段不得丢失。
                            if (!id.IsNull && id.IsValid && id.IsErased) continue;
                            Entity entity = RequireEntity(transaction, id, OpenMode.ForRead, "模型空间");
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
                if (regions.Groups.Count != frameIds.Count)
                    throw new InvalidDataException("DWG 图框分区不完整: " + path
                        + "（识别 " + frameIds.Count + "，分区 " + regions.Groups.Count + "）");

                var frames = new List<ImportedFrame>();
                List<EntitySnapshot> snapshots;
                int unplaced;
                using (Transaction transaction = database.TransactionManager.StartTransaction())
                {
                    var definitions = new CadBlockDefinitionReader(transaction);
                    foreach (FrameRegionGroup group in regions.Groups)
                    {
                        SubmissionRecord identity;
                        try
                        {
                            identity = FrameIdentityReader.Read(transaction, group, definitions);
                        }
                        catch (Exception ex) when (!Cancelled(ex))
                        {
                            throw new InvalidDataException("DWG 图框 " + group.Handle
                                + " 身份读取失败: " + path + "；" + ex.Message, ex);
                        }
                        string machineId = (identity.MachineId ?? "").Trim();
                        if (machineId.Length == 0)
                            throw new InvalidDataException("DWG 图框 " + group.Handle
                                + " 缺少机台ID: " + path);
                        frames.Add(new ImportedFrame(group, machineId,
                            (identity.DeviceName ?? "").Trim()));
                    }
                    unplaced = AssignRemainingEntities(transaction, allIds, frames);
                    snapshots = CaptureSnapshots(transaction,
                        new ObjectIdCollection(allIds.ToArray()), path);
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

        private static bool Cancelled(Exception ex)
        {
            for (; ex != null; ex = ex.InnerException)
                if (ex is OperationCanceledException || ex is Autodesk.AutoCAD.Runtime.Exception cad
                    && cad.ErrorStatus == Autodesk.AutoCAD.Runtime.ErrorStatus.UserBreak) return true;
            return false;
        }

        private static Entity RequireEntity(Transaction transaction, ObjectId id,
            OpenMode mode, string stage)
        {
            if (id.IsNull || !id.IsValid)
                throw new InvalidDataException(stage + " 对象 ID 无效：" + id);
            string message = stage + " 对象 #" + id.Handle + " 无法读取";
            try
            {
                if (transaction.GetObject(id, mode, true) is Entity entity && !entity.IsErased)
                    return entity;
            }
            catch (Autodesk.AutoCAD.Runtime.Exception ex) when (!Cancelled(ex))
            {
                throw new InvalidDataException(message + "：" + DescribeReadFailure(ex), ex);
            }
            throw new InvalidDataException(message + "（已删除、缺失或不是实体）");
        }

        private static List<EntitySnapshot> CaptureSnapshots(Transaction transaction,
            ObjectIdCollection ids, string stage)
        {
            var result = new List<EntitySnapshot>();
            var geometry = new Dictionary<ObjectId, object[]>();
            foreach (ObjectId id in ids ?? new ObjectIdCollection())
            {
                Entity entity = RequireEntity(transaction, id, OpenMode.ForRead, stage);
                result.Add(EntitySnapshot.CaptureCached(transaction, entity, geometry));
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
                Entity entity = RequireEntity(transaction, id, OpenMode.ForRead, "分配图框");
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
            catch (Exception ex) when (!Cancelled(ex)) { }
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
            foreach (ObjectId sourceId in sourceIds ?? new ObjectIdCollection())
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
            var geometry = new Dictionary<ObjectId, object[]>();
            foreach (EntitySnapshot snapshot in expected ?? Array.Empty<EntitySnapshot>())
            {
                ObjectId cloneId = MappedId(mapping, snapshot.Id, stage);
                Entity clone = transaction.GetObject(cloneId, OpenMode.ForRead, true) as Entity;
                if (clone == null || clone.IsErased)
                    throw new InvalidDataException(stage + " 时实体 " + snapshot.Handle
                        + " 未完整复制。");
                EntitySnapshot actual = EntitySnapshot.CaptureCached(transaction, clone, geometry);
                // Replace copies the source definition; MangleName isolates it. Only Ignore
                // may substitute an existing definition and needs proof of equivalence.
                string reason;
                bool compatible = policy == DuplicateRecordCloning.Ignore
                    ? snapshot.Matches(actual, compareEntityBounds, out reason)
                    : snapshot.MatchesCloneState(actual, compareEntityBounds, out reason);
                if (!compatible)
                    throw new IncompatibleCloneException(stage + " 时实体 " + snapshot.Handle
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
            catch (Exception ex) when (!Cancelled(ex)) { }
            throw new InvalidDataException(stage + " 时对象 " + sourceId
                + " 未被完整复制。");
        }

        private static string GetFullPathOrEmpty(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return "";
            try { return Path.GetFullPath(path); }
            catch (Exception ex) when (!Cancelled(ex))
            {
                Log.Warn("Xmerge 无效 DWG 路径: " + path + "，" + ex.Message);
                return "";
            }
        }

        private static string LogicalName(string name)
            => MangledName.Replace(name ?? "", "");

        internal static bool IsSourceFrameName(string name)
            => FrameRegionCollector.IsSupportedFrameName(LogicalName(name));

        private static bool IsSourceFrame(Transaction transaction, BlockReference block)
        {
            // 一次读取同时支持原名和克隆后的逻辑名，避免宽松预检吞掉首次读取的取消。
            bool readable = false;
            Exception failure = null;
            foreach (ObjectId definitionId in FrameRegionCollector.DefinitionIds(block))
            {
                try
                {
                    BlockTableRecord definition = transaction.GetObject(definitionId,
                        OpenMode.ForRead, true) as BlockTableRecord;
                    if (definition == null) throw new InvalidDataException("缺少块定义 #" + definitionId.Handle);
                    if (IsSourceFrameName(definition.Name)) return true;
                    readable = true;
                }
                catch (Exception ex) when (!Cancelled(ex))
                {
                    // 动态块的另一份定义仍能明确证明它是图框时可继续。
                    failure = ex;
                }
            }
            if (!readable || failure != null)
                throw new InvalidDataException("无法判断块 #" + block.Handle + " 是否为图框："
                    + (failure?.Message ?? "没有可用的块定义"), failure);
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
            public IncompatibleCloneException(string message) : base(message) { }
        }

        private sealed class SourceCloneConflictException : Exception
        {
            public SourceCloneConflictException(int sourceIndex, string sourcePath)
                : base("Xmerge source clone conflict: " + sourcePath)
            {
                SourceIndex = sourceIndex;
                SourcePath = sourcePath ?? "";
            }

            public int SourceIndex { get; }
            public string SourcePath { get; }
        }

        private sealed class EntitySnapshot
        {
            private EntitySnapshot(ObjectId id, string handle, string type,
                BoundsSnapshot bounds, BoundsSnapshot frameBoundary, string blockState,
                string styleSignature, object[] geometry)
            {
                Id = id;
                Handle = handle;
                Type = type;
                Bounds = bounds;
                FrameBoundary = frameBoundary;
                BlockState = blockState;
                StyleSignature = styleSignature;
                Geometry = geometry;
            }

            public ObjectId Id { get; }
            public string Handle { get; }
            private string Type { get; }
            private BoundsSnapshot Bounds { get; }
            private BoundsSnapshot FrameBoundary { get; }
            private string BlockState { get; }
            private string StyleSignature { get; }
            private object[] Geometry { get; }

            public static EntitySnapshot Capture(Transaction transaction, Entity entity)
                => CaptureCached(transaction, entity, new Dictionary<ObjectId, object[]>());

            public static EntitySnapshot CaptureCached(Transaction transaction, Entity entity,
                Dictionary<ObjectId, object[]> cache)
            {
                BlockReference block = entity as BlockReference;
                object[] geometry = Array.Empty<object>();
                if (block != null && !(entity is Table))
                {
                    if (block.GetType() != typeof(BlockReference) || block.IsDynamicBlock)
                        geometry = null;
                    else if (!cache.TryGetValue(block.BlockTableRecord, out geometry))
                        cache[block.BlockTableRecord] = geometry = DefinitionGeometry.Read(transaction, block);
                }
                string state = block != null && !(entity is Table)
                    ? CaptureBlockState(transaction, block) : "";
                BoundsSnapshot frameBoundary = null;
                if (block != null && !(entity is Table) && IsSourceFrame(transaction, block))
                {
                    try
                    {
                        frameBoundary = BoundsSnapshot.FromFrame(
                            FrameRegionCollector.ReadBoundary(transaction, block));
                    }
                    catch (Exception ex) when (!Cancelled(ex)) { }
                }
                return new EntitySnapshot(entity.ObjectId, entity.Handle.ToString(),
                    entity.GetType().FullName ?? entity.GetType().Name,
                    BoundsSnapshot.TryCapture(entity),
                    frameBoundary, state,
                    CaptureStyleSignature(transaction, entity), geometry);
            }

            public bool Matches(EntitySnapshot other, bool compareEntityBounds,
                out string reason)
            {
                if (!MatchesCloneState(other, compareEntityBounds, out reason)) return false;
                if (Geometry == null || other.Geometry == null || !Geometry.SequenceEqual(other.Geometry))
                {
                    reason = "块定义内部几何不同或无法确认等价";
                    return false;
                }
                return true;
            }

            public bool MatchesCloneState(EntitySnapshot other, bool compareEntityBounds,
                out string reason)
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
                if (compareEntityBounds && Bounds != null
                    && (other.Bounds == null || !Bounds.NearlyEquals(other.Bounds)))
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
                if (!string.Equals(StyleSignature, other.StyleSignature,
                    StringComparison.Ordinal))
                {
                    reason = "实体线型或文字样式不兼容（源: "
                        + (StyleSignature ?? "<none>") + " -> 实际: "
                        + (other.StyleSignature ?? "<none>") + "）";
                    return false;
                }
                reason = "";
                return true;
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
                catch (Exception ex) when (!Cancelled(ex)) { }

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
                catch (Exception ex) when (!Cancelled(ex)) { return id.ToString(); }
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
                    return (style.FileName ?? "") + ":" + (style.BigFontFileName ?? "")
                        + ":" + FormatValue(style.XScale);
                }
                catch (Exception ex) when (!Cancelled(ex)) { return null; }
            }

            // D-022: compare definition-local members, never database IDs or just extents.
            // Keep member order (overdraw can matter) and use typed values so that text,
            // separators and rounded coordinates cannot alias a different shape.
            private sealed class DefinitionGeometry
            {
                private const int MaxFields = 100000;
                private readonly List<object> parts = new List<object>();
                private readonly HashSet<ObjectId> path = new HashSet<ObjectId>();
                private readonly Transaction transaction;

                private DefinitionGeometry(Transaction transaction)
                    => this.transaction = transaction;

                public static object[] Read(Transaction transaction, BlockReference block)
                {
                    var geometry = new DefinitionGeometry(transaction);
                    try
                    {
                        if (geometry.AddBlock(block)) return geometry.parts.ToArray();
                    }
                    catch (Exception ex) when (!Cancelled(ex)
                        && (ex is Autodesk.AutoCAD.Runtime.Exception || ex is InvalidDataException))
                    {
                        // An unreadable definition cannot justify sharing the target's copy.
                    }
                    return null;
                }

                private void Add(params object[] fields) => parts.AddRange(fields);

                private bool AddBlock(BlockReference block)
                {
                    // Dynamic actions and external dependencies are not described by the
                    // current insert's visible entities. Require an isolated clone for them.
                    if (block.GetType() != typeof(BlockReference) || block.IsDynamicBlock
                        || path.Count >= 32 || !path.Add(block.BlockTableRecord)) return false;
                    var record = transaction.GetObject(block.BlockTableRecord,
                        OpenMode.ForRead) as BlockTableRecord;
                    if (record == null || record.IsFromExternalReference
                        || record.IsFromOverlayReference) return false;
                    Add(record.Origin, record.Units);
                    foreach (ObjectId id in record)
                    {
                        Entity member = RequireEntity(transaction, id, OpenMode.ForRead, "检查块定义");
                        // Optional non-constant FRAMEINFO_JSON was added to newer frames.
                        // Its actual per-insert value is already checked by CaptureBlockState.
                        if (member is AttributeDefinition metadata && !metadata.Constant
                            && metadata.Invisible && IsSourceFrameName(record.Name)
                            && string.Equals(metadata.Tag, "FRAMEINFO_JSON",
                                StringComparison.OrdinalIgnoreCase)) continue;
                        if (!AddMember(member)) return false;
                    }
                    Add(typeof(BlockTableRecord));
                    path.Remove(block.BlockTableRecord);
                    return true;
                }

                private bool AddMember(Entity member)
                {
                    // Bound expansion of a deeply shared graph. Exceeding the budget
                    // invalidates the whole comparison, never just the unvisited tail.
                    if (parts.Count > MaxFields) return false;
                    Type type = member.GetType();
                    string linetype = "ByLayer";
                    if (!member.LinetypeId.IsNull)
                    {
                        var symbol = transaction.GetObject(member.LinetypeId,
                            OpenMode.ForRead) as SymbolTableRecord;
                        if (symbol == null) return false;
                        linetype = symbol.Name;
                    }
                    Add(type, member.Visible, member.Layer, member.EntityColor.TrueColor,
                        member.LineWeight, member.LinetypeScale, linetype);
                    if (type == typeof(Line) && member is Line line)
                        Add(line.StartPoint, line.EndPoint, line.Normal, line.Thickness);
                    else if (type == typeof(Circle) && member is Circle circle)
                        Add(circle.Center, circle.Radius, circle.Normal, circle.Thickness);
                    else if (type == typeof(Arc) && member is Arc arc)
                        Add(arc.Center, arc.Radius, arc.Normal, arc.StartAngle, arc.EndAngle, arc.Thickness);
                    else if (type == typeof(Polyline) && member is Polyline poly)
                    {
                        Add(poly.Closed, poly.Normal, poly.Thickness, poly.Plinegen, poly.NumberOfVertices);
                        for (int i = 0; i < poly.NumberOfVertices; i++)
                        {
                            if (parts.Count > MaxFields) return false;
                            Add(poly.GetPoint3dAt(i), poly.GetBulgeAt(i),
                                poly.GetStartWidthAt(i), poly.GetEndWidthAt(i));
                        }
                    }
                    else if (member is DBText text)
                    {
                        if (member is AttributeDefinition attribute)
                        {
                            if (attribute.IsMTextAttributeDefinition) return false;
                            Add(attribute.Tag, attribute.Constant, attribute.Invisible);
                        }
                        else if (member is AttributeReference value)
                        {
                            if (value.IsMTextAttribute) return false;
                            Add(value.Tag, value.Invisible);
                        }
                        else if (type != typeof(DBText)) return false;
                        if (!text.TextStyleId.IsNull)
                        {
                            var style = transaction.GetObject(text.TextStyleId,
                                OpenMode.ForRead) as TextStyleTableRecord;
                            if (style == null) return false;
                            Add(style.FileName, style.BigFontFileName, style.XScale);
                        }
                        Add(text.TextString, text.Position, text.Normal, text.Rotation, text.Height,
                            text.WidthFactor, text.Thickness, text.Oblique, text.HorizontalMode,
                            text.VerticalMode, text.IsMirroredInX, text.IsMirroredInY);
                        if (!text.IsDefaultAlignment) Add(text.AlignmentPoint);
                    }
                    else if (member is BlockReference nested && !(member is Table))
                    {
                        Add(DefinitionName(transaction, nested), nested.Position, nested.Normal,
                            nested.Rotation, nested.ScaleFactors.X, nested.ScaleFactors.Y,
                            nested.ScaleFactors.Z);
                        foreach (ObjectId id in nested.AttributeCollection)
                        {
                            var attr = transaction.GetObject(id, OpenMode.ForRead) as AttributeReference;
                            if (attr == null || !AddMember(attr)) return false;
                        }
                        if (!AddBlock(nested)) return false;
                    }
                    else return false;
                    return true;
                }
            }

            private static string CaptureBlockState(Transaction transaction,
                BlockReference block)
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
                        values.Add("attribute=" + (attribute.Tag ?? "") + "\u001f"
                            + AttributeText(attribute));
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
                        catch (Exception ex) when (!Cancelled(ex))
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
                catch (Exception ex) when (!Cancelled(ex)) { }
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
                catch (Exception ex) when (!Cancelled(ex)) { return null; }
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
            public ImportedFrame(FrameRegionGroup group, string machineId, string deviceName)
            {
                Boundary = group.Boundary;
                MachineId = machineId ?? "";
                DeviceName = deviceName ?? "";
                EntityIds = group.EntityIds.Distinct().ToList();
            }

            public FrameRectangle Boundary { get; }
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
                try { Database.Dispose(); } catch { }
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

            public void Dispose() => Database.Dispose();
        }
    }
}
