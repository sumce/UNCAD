using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Newtonsoft.Json;

// 全局 using 里 CAD 的 DatabaseServices 也有 Image（栅格图像实体），本文件只用 GDI+ 位图。
using Image = System.Drawing.Image;

namespace ZwcadBatchPlot;

/// <summary>
/// 签名库（Signatures.json）与图片资源。UNCAD 内嵌版按 D-062 统一存入用户数据目录，
/// 旧安装和升级保留目录只作兼容读取。条目和图片由 Save 一起提交。
/// </summary>
public static class SignatureLibraryStore
{
    /// <summary>签名类资源的 Kind 值。</summary>
    public const string SignatureKind = "Signature";

    /// <summary>印章（签章）类资源的 Kind 值。</summary>
    public const string StampKind = "Stamp";

    /// <summary>手写签名图片文件夹名。</summary>
    public const string SignatureFolderName = "签名";

    /// <summary>印章图片文件夹名。用户口中的「签章文件夹」。</summary>
    public const string StampFolderName = "签章";

    /// <summary>旧版单目录名（%APPDATA% 下），仅用于迁移与兼容读取。</summary>
    private const string LegacyFolderName = "Signatures";

    /// <summary>
    /// 「图片处理」前自动留的原图备份后缀（如 <c>sig-1a2b3c4d5e.orig.png</c>）。
    /// 处理永远从这份备份重算，所以反复调去底/修剪/尺寸不会一层层劣化。
    /// </summary>
    public const string OriginalBackupSuffix = ".orig.png";

    public static string DefaultDirectory => TitleBlockLibraryStore.DefaultDirectory;

    public static string DefaultPath => Path.Combine(DefaultDirectory, "Signatures.json");

    public static string PluginDirectory { get; } = ResolvePluginDirectory();

    // 惰性创建，显式指定测试/离线库路径时无需探测或创建本机用户目录。
    private static readonly Lazy<SignatureImageFiles> Storage = new(() =>
        new SignatureImageFiles(DefaultDirectory, PluginDirectory, BatchPlotHost.HostedByUncad,
            BatchPlotHost.HostedByUncad ? SharedArchiveParent() : null));

    public static string ImagesRoot => Storage.Value.Root;

    // 只有从机器级 UNCAD 安装位置运行才查找机器级旧图，绝不跨用户发现其他人的库。
    private static string? SharedArchiveParent()
    {
        var parent = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "Autodesk", "ApplicationPlugins");
        return string.Equals(PluginDirectory, Path.Combine(parent, "UNCAD.bundle"), StringComparison.OrdinalIgnoreCase)
            ? parent : null;
    }

    /// <summary>手写签名图片目录（「签名」）。</summary>
    public static string SignatureDirectory => Path.Combine(ImagesRoot, SignatureFolderName);

    /// <summary>印章图片目录（「签章」）。</summary>
    public static string StampDirectory => Path.Combine(ImagesRoot, StampFolderName);

    /// <summary>旧版单目录 %APPDATA%\{产品}\Signatures，仅作为迁移来源与兼容读取的兜底。</summary>
    public static string LegacyImagesDirectory => Path.Combine(DefaultDirectory, LegacyFolderName);

    /// <summary>把任意 Kind 值归一化成 <see cref="SignatureKind"/> / <see cref="StampKind"/>。</summary>
    public static string NormalizeKind(string? kind)
    {
        return string.Equals(kind, StampKind, StringComparison.OrdinalIgnoreCase) ? StampKind : SignatureKind;
    }

    /// <summary>取某类资源的图片目录。</summary>
    public static string GetDirectory(string? kind)
    {
        return Path.Combine(ImagesRoot, NormalizeKind(kind) == StampKind ? StampFolderName : SignatureFolderName);
    }

    /// <summary>
    /// 确保两个图片文件夹存在。
    /// 失败不抛异常：目录建不出来时导入会自己再试并给出明确报错。
    /// </summary>
    public static void EnsureStorage()
    {
        TryCreateDirectory(SignatureDirectory);
        TryCreateDirectory(StampDirectory);
    }

    /// <summary>有同名异图时返回空路径，避免打印流程选错签名或印章。</summary>
    public static string LocateImageFile(SignatureItem? item) => LocateImageFile(item, out _);

    public static string LocateImageFile(SignatureItem? item, out bool conflict)
        => Storage.Value.Locate(item, out conflict);

    /// <summary>
    /// 把旧版单目录里的图片按 Kind 复制进新的「签名」「签章」文件夹。
    /// 复制而非移动：迁移出错还能退回旧目录，旧文件原样保留（占空间但安全）。
    /// <returns>迁移成功的数量。</returns>
    /// </summary>
    public static int MigrateLegacyImages(SignatureLibrary? library)
    {
        if (library?.Items == null || library.Items.Count == 0)
        {
            return 0;
        }

        var migrated = 0;
        foreach (var item in library.Items)
        {
            if (item == null || !SignatureImageFiles.IsImageName(item.ImageFile))
            {
                continue;
            }

            try
            {
                var targetDirectory = GetDirectory(item.Kind);
                var target = Path.Combine(targetDirectory, item.ImageFile);
                if (File.Exists(target))
                {
                    continue;
                }

                var legacy = Path.Combine(LegacyImagesDirectory, item.ImageFile);
                if (!string.Equals(LocateImageFile(item), legacy, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                SignatureImageFiles.PrepareDirectory(targetDirectory);
                File.Copy(legacy, target, false);
                migrated++;
            }
            catch (Exception ex)
            {
                PluginLog.Error("签章", $"迁移旧版签章图片失败：{item.ImageFile} — {ex.Message}", ex);
            }
        }

        if (migrated > 0)
        {
            PluginLog.Run($"[签章] 已把 {migrated} 张旧版图片从 {LegacyImagesDirectory} 迁到 {ImagesRoot}");
        }

        return migrated;
    }

    /// <summary>
    /// 扫描某个类型的图片文件夹，把还没入库的图片登记进库（返回新增数量）。
    /// 这样用户直接往「签名」「签章」文件夹里丢图片也能用，不必走一遍导入对话框。
    /// 非 PNG 的图片会转成同名 PNG 后登记（PDF 盖章只吃 PNG 最稳）。
    /// </summary>
    public static int RegisterImagesFromFolder(SignatureLibrary library, string kind)
    {
        if (library == null)
        {
            return 0;
        }

        var directory = GetDirectory(kind);
        SignatureImageFiles.PrepareDirectory(directory);
        if (!Directory.Exists(directory))
        {
            return 0;
        }

        var known = new HashSet<string>(
            library.Items.Where(x => x.ImageFile != null).Select(x => x.ImageFile!),
            StringComparer.OrdinalIgnoreCase);

        foreach (var item in library.Items.Where(x => x.ImageProcess != null && !string.IsNullOrEmpty(x.SourceFileName)))
            known.Add(item.SourceFileName);

        var added = 0;
        string[] files;
        try
        {
            files = Directory.GetFiles(directory);
        }
        catch
        {
            return 0;
        }

        foreach (var file in files)
        {
            var extension = Path.GetExtension(file).ToLowerInvariant();
            if (!SignatureImageFiles.IsImageName(Path.GetFileName(file)) || !SignatureImageFiles.RegularFile(file))
            {
                continue;
            }

            var fileName = Path.GetFileName(file);

            if (known.Contains(fileName))
            {
                continue;
            }

            try
            {
                var storedFile = fileName;
                var entry = new SignatureItem();
                if (!string.Equals(extension, ".png", StringComparison.OrdinalIgnoreCase))
                {
                    storedFile = Path.GetFileNameWithoutExtension(file) + ".png";
                    var pngPath = Path.Combine(directory, storedFile);
                    if (File.Exists(pngPath) || known.Contains(storedFile)) continue;
                    using var source = LoadBitmap(file);
                    StagePng(entry, source, storedFile);
                }
                else
                {
                    // PNG 也要试解码一次再收人：只看扩展名的话，文件夹里的缩略图缓存、
                    // 被改名成 .png 的文本文件都会被登记成"读不出来的印章"，列表里一片"读取失败"。
                    // 解码失败会抛异常，落到下面的 catch 里跳过并记日志。
                    using var probe = LoadBitmap(file);
                }

                if (known.Contains(storedFile))
                {
                    // 同名 PNG 已入库（上一轮转换过，原图还留着），不重复登记。
                    continue;
                }

                entry.Id = "sig-" + Guid.NewGuid().ToString("N");
                entry.Kind = NormalizeKind(kind);
                entry.Name = Path.GetFileNameWithoutExtension(file);
                entry.ImageFile = storedFile;
                entry.SourceFileName = fileName;
                library.Items.Add(entry);

                known.Add(storedFile);
                added++;
            }
            catch (Exception ex)
            {
                PluginLog.Error("签章", $"扫描图片文件夹失败：{fileName} — {ex.Message}", ex);
            }
        }

        return added;
    }

    internal static readonly string[] SupportedExtensions = { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".tif", ".tiff" };

    /// <summary>插件 DLL 所在目录，取不到返回空串（内存加载 / 单文件打包）。</summary>
    private static string ResolvePluginDirectory()
    {
        try
        {
            return Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) ?? "";
        }
        catch
        {
            return "";
        }
    }

    internal static string ResolveStandaloneRoot(string assemblyDirectory, string defaultDirectory)
    {
        string? failure = null;
        try
        {
            if (!string.IsNullOrEmpty(assemblyDirectory))
            {
                var signatureDirectory = Path.Combine(assemblyDirectory, SignatureFolderName);
                Directory.CreateDirectory(signatureDirectory);
                Directory.CreateDirectory(Path.Combine(assemblyDirectory, StampFolderName));

                var probe = Path.Combine(signatureDirectory, ".gmp_write_probe_" + Guid.NewGuid().ToString("N"));
                File.WriteAllText(probe, "1");
                File.Delete(probe);
                return assemblyDirectory;
            }

            failure = "取不到插件所在目录";
        }
        catch (Exception ex)
        {
            failure = ex.Message;
        }

        try
        {
            TryCreateDirectory(Path.Combine(defaultDirectory, SignatureFolderName));
            TryCreateDirectory(Path.Combine(defaultDirectory, StampFolderName));
            PluginLog.Run($"[签章] 插件目录不可写（{failure}），签名/签章图片改存 {defaultDirectory}");
        }
        catch
        {
            // 连用户目录都建不出来时也不能崩：后续导入会报具体错误。
        }

        return defaultDirectory;
    }

    private static void TryCreateDirectory(string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory))
        {
            return;
        }

        try
        {
            SignatureImageFiles.PrepareDirectory(directory!);
        }
        catch
        {
            // 权限/路径问题留给真正写文件的时候报错，这里静默。
        }
    }

    public static SignatureLibrary Load(string? path = null)
    {
        path ??= DefaultPath;
        if (File.Exists(path))
        {
            try
            {
                return Deserialize(path);
            }
            catch (JsonException primaryError)
            {
                // 主库坏了：先试备份，都失败就隔离主库并退回空库。
                // 以前末尾还会再 Deserialize 一次备份且不包 try —— 备份坏一次，签名库就永久加载不了。
                var backupPath = path + ".bak";
                if (File.Exists(backupPath))
                {
                    try
                    {
                        var recovered = Deserialize(backupPath);
                        Edits.GetOrCreateValue(recovered).Snapshot = File.ReadAllText(path);
                        return recovered;
                    }
                    catch (Exception backupError)
                    {
                        PluginLog.Error("签章", $"签名库与其备份都无法解析，已退回空库：{path}", backupError);
                    }
                }
                else
                {
                    PluginLog.Error("签章", $"签名库无法解析，已退回空库：{path}", primaryError);
                }

                QuarantineCorrupt(path, primaryError);
                return new SignatureLibrary();
            }
        }

        // 主文件不存在：备份能用就用，坏了也绝不能抛到出图流程里。
        var missingBackup = path + ".bak";
        if (File.Exists(missingBackup))
        {
            try
            {
                var recovered = Deserialize(missingBackup);
                Edits.GetOrCreateValue(recovered).Snapshot = null;
                return recovered;
            }
            catch (Exception backupError)
            {
                PluginLog.Error("签章", $"签名库备份无法解析：{missingBackup}", backupError);
            }
        }

        return new SignatureLibrary();
    }

    /// <summary>
    /// 把无法解析的库文件改名留证（.corrupt-时间戳）；隔离失败只记日志，文件保持原样。
    /// 目的：坏文件必须留现场，且不能每轮启动都因同一个坏文件失败。
    /// </summary>
    private static void QuarantineCorrupt(string path, Exception error)
    {
        try
        {
            var target = path + ".corrupt-" + DateTime.Now.ToString("yyyyMMddHHmmss");
            File.Move(path, target);
            PluginLog.Error("签章", "签名库无法解析，已隔离为 " + target, error);
        }
        catch
        {
            PluginLog.Error("签章", "签名库无法解析，且隔离失败（文件保持原样）：" + path, error);
        }
    }

    // 编辑期间只在内存中保留新图片；关窗、取消或导入包中途失败时不留孤图。
    // 使用弱键避免把临时图片序列化入库，也不会持有已经关闭的管理窗口。
    private sealed class PendingImage
    {
        internal string Name = "";
        internal byte[] Bytes = Array.Empty<byte>();
        internal byte[]? Original;
    }

    private sealed class EditState
    {
        internal string? Snapshot;
        internal readonly List<SignatureItem> Removed = new();
        internal readonly HashSet<string> SavedNames = new(StringComparer.OrdinalIgnoreCase);
    }

    private static readonly ConditionalWeakTable<SignatureItem, PendingImage> Pending = new();
    private static readonly ConditionalWeakTable<SignatureLibrary, EditState> Edits = new();

    /// <summary>先创建独占新图，再原子切换索引。失败只撤销本次新建的文件，旧图始终可用。</summary>
    public static void Save(SignatureLibrary library, string? path = null)
    {
        var index = Path.GetFullPath(path ?? DefaultPath);
        var directory = Path.GetDirectoryName(index) ?? throw new InvalidOperationException("签名库路径无效。");
        var storage = path == null ? Storage.Value : new SignatureImageFiles(directory, "", true);
        SignatureImageFiles.PrepareDirectory(directory);
        CrossProcessMutex.RunOrFallback(
            CrossProcessMutex.NameForPath("LABatchPlot_SignatureLibrary", index),
            () => Commit(library, index, storage), "保存签名/印章库");
    }

    private static void Commit(SignatureLibrary library, string index, SignatureImageFiles storage)
    {
        var state = Edits.GetOrCreateValue(library);
        var exists = File.Exists(index);
        if (exists && (!SignatureImageFiles.RegularFile(index) || state.Snapshot != File.ReadAllText(index))
            || !exists && state.Snapshot != null)
            throw new IOException("签章库已被其他窗口修改，请重新打开后再保存。");

        var created = new List<string>();
        var previous = new Dictionary<SignatureItem, string>();
        var temp = index + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            foreach (var item in library.Items)
            {
                if (!Pending.TryGetValue(item, out var change)) continue;
                var directory = storage.DirectoryFor(item.Kind);
                SignatureImageFiles.PrepareDirectory(directory);
                var file = Path.Combine(directory, change.Name);
                var candidate = new SignatureItem { Kind = item.Kind, ImageFile = change.Name };
                if (storage.Locate(candidate, out var conflict).Length != 0 || conflict)
                    throw new IOException("签章库中已有同名图片，请更换文件名。");
                var backup = Path.ChangeExtension(file, OriginalBackupSuffix);
                // 不可借用同名旧备份，否则下一次「恢复原图」会切回另一枚章。
                if (File.Exists(backup)) throw new IOException("图片备份已存在，请重新导入。");
                WriteNew(file, change.Bytes, created);
                if (change.Original != null) WriteNew(backup, change.Original, created);
                previous.Add(item, item.ImageFile);
                item.ImageFile = change.Name;
            }

            var json = JsonConvert.SerializeObject(library, Formatting.Indented);
            // 通用 AtomicFileWriter 的最后一步允许覆盖复制；签章索引不允许半写。
            File.WriteAllText(temp, json);
            if (exists) File.Replace(temp, index, index + ".bak", true);
            else File.Move(temp, index);
            state.Snapshot = json;
        }
        catch
        {
            foreach (var pair in previous) pair.Key.ImageFile = pair.Value;
            foreach (var file in created) TryDeleteFile(file);
            throw;
        }
        finally
        {
            TryDeleteFile(temp);
        }

        foreach (var pair in previous)
        {
            Pending.Remove(pair.Key);
            if (!string.Equals(pair.Key.ImageFile, pair.Value, StringComparison.OrdinalIgnoreCase))
                state.Removed.Add(new SignatureItem { Kind = pair.Key.Kind, ImageFile = pair.Value });
        }

        // 删除只处理本库生成、无人再引用的图片。手放的附件、旧版原件和其他用户的图都不碰。
        foreach (var removed in state.Removed)
        {
            if (!state.SavedNames.Contains(removed.ImageFile) || !SignatureImageFiles.IsManagedName(removed.ImageFile)
                || library.Items.Any(x => string.Equals(x.ImageFile, removed.ImageFile, StringComparison.OrdinalIgnoreCase)))
                continue;
            var path = Path.Combine(storage.DirectoryFor(removed.Kind), removed.ImageFile);
            if (storage.Locate(removed, out _) != path) continue;
            TryDeleteFile(path);
            TryDeleteFile(Path.ChangeExtension(path, OriginalBackupSuffix));
        }
        state.Removed.Clear();
        state.SavedNames.Clear();
        state.SavedNames.UnionWith(library.Items.Select(x => x.ImageFile));
    }

    private static void WriteNew(string path, byte[] bytes, ICollection<string> created)
    {
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        created.Add(path);
        file.Write(bytes, 0, bytes.Length);
        file.Flush(true);
    }

    /// <summary>签章图片的绝对路径；文件缺失返回空串（调用方据此跳过并告警）。</summary>
    public static string ResolveImagePath(SignatureItem item)
    {
        return LocateImageFile(item);
    }

    /// <summary>
    /// 统计图框库里绑定到该条目的签章槽位数量。删除前提示用，避免悄悄让已有图框失效。
    /// 图框库读不出来时返回 0（不因为提示失败就挡住删除）。
    /// </summary>
    public static int CountSlotReferences(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return 0;
        }

        try
        {
            var frames = TitleBlockLibraryStore.Load();
            var count = 0;
            foreach (var block in frames.Blocks)
            {
                if (block.SignatureSlots == null)
                {
                    continue;
                }

                foreach (var slot in block.SignatureSlots)
                {
                    if (string.Equals(slot.DefaultSignatureId, id, StringComparison.OrdinalIgnoreCase))
                    {
                        count++;
                    }
                }
            }

            return count;
        }
        catch
        {
            return 0;
        }
    }

    /// <summary>准备图片和条目；调用方加入库并 Save 后才写盘。</summary>
    public static SignatureItem ImportImage(string sourcePath, string kind, string name, bool removeBackground)
    {
        var item = new SignatureItem
        {
            Id = "sig-" + Guid.NewGuid().ToString("N"),
            Kind = NormalizeKind(kind),
            Name = string.IsNullOrWhiteSpace(name) ? Path.GetFileNameWithoutExtension(sourcePath) : name.Trim(),
        };
        item.ImageFile = item.Id + ".png";
        StageSource(item, sourcePath, removeBackground, item.ImageFile);
        return item;
    }

    /// <summary>库包中的图片只接收实际可解码的数据，文件名由本机生成。</summary>
    internal static void StagePackageImage(SignatureItem item, string base64)
    {
        using var stream = new MemoryStream(Convert.FromBase64String(base64));
        using var image = Image.FromStream(stream, false, true);
        using var bitmap = ToArgb(image);
        StagePng(item, bitmap, item.ImageFile);
    }

    /// <summary>保留 Id 和槽位。换用独立图名，旧文件在索引提交前始终保持原样。</summary>
    public static void ReplaceImage(SignatureItem item, string sourcePath, bool removeBackground)
    {
        if (item == null) throw new ArgumentNullException(nameof(item));
        StageSource(item, sourcePath, removeBackground, NewName());
        item.ImageProcess = null;
    }

    private static string NewName() => "sig-" + Guid.NewGuid().ToString("N") + ".png";

    private static void StageSource(SignatureItem item, string sourcePath, bool removeBackground, string name)
    {
        using var source = LoadBitmap(sourcePath);
        using var output = removeBackground ? RemoveWhiteBackground(source) : null;
        StagePng(item, output ?? source, name);
        item.BackgroundRemoved = removeBackground;
        item.SourceFileName = Path.GetFileName(sourcePath);
        item.UpdatedAt = DateTime.Now;
    }

    private static void StagePng(SignatureItem item, Image output, string name, byte[]? original = null)
    {
        if (!SignatureImageFiles.IsImageName(name)) throw new InvalidDataException("签章图片名称无效。");
        using var stream = new MemoryStream();
        output.Save(stream, ImageFormat.Png);
        var change = Pending.GetOrCreateValue(item);
        change.Name = name;
        change.Bytes = stream.ToArray();
        change.Original = original;
    }

    /// <summary>删除先改索引模型。仅提交成功后才清理已确认删除的库内图片。</summary>
    public static void DeleteItem(SignatureLibrary library, SignatureItem item)
    {
        if (item != null && library.Items.Remove(item))
            Edits.GetOrCreateValue(library).Removed.Add(item);
    }

    /// <summary>原图必须与已确认的图片来自同一目录，旧目录也可只读恢复。</summary>
    public static string GetOriginalBackupPath(SignatureItem? item)
    {
        var current = LocateImageFile(item);
        return current.Length == 0 ? "" : Path.ChangeExtension(current, OriginalBackupSuffix);
    }

    public static bool HasOriginalBackup(SignatureItem? item)
        => SignatureImageFiles.RegularFile(GetOriginalBackupPath(item));

    public static string GetProcessingBasePath(SignatureItem? item)
    {
        var backup = GetOriginalBackupPath(item);
        return SignatureImageFiles.RegularFile(backup) ? backup : LocateImageFile(item);
    }

    /// <summary>保留旧版调用入口。仅允许在当前用户自己的图片目录中创建不覆盖的备份。</summary>
    public static void EnsureOriginalBackup(SignatureItem item)
    {
        var current = LocateImageFile(item);
        if (current.Length == 0 || !string.Equals(Path.GetDirectoryName(current), GetDirectory(item.Kind),
                StringComparison.OrdinalIgnoreCase)) return;
        var backup = Path.ChangeExtension(current, OriginalBackupSuffix);
        if (!File.Exists(backup)) File.Copy(current, backup, false);
    }

    /// <summary>处理与还原同样先准备新图。保留第一次处理前的原图，反复调参不叠加损失。</summary>
    public static Size ApplyImageProcessing(SignatureItem item, ImageProcessSettings settings)
    {
        if (item == null) throw new ArgumentNullException(nameof(item));
        if (settings == null) throw new ArgumentNullException(nameof(settings));
        byte[] original;
        if (Pending.TryGetValue(item, out var pending))
            original = pending.Original ?? pending.Bytes;
        else
        {
            var basePath = GetProcessingBasePath(item);
            if (basePath.Length == 0) throw new FileNotFoundException("未找到唯一图片，请先替换图片。");
            original = File.ReadAllBytes(basePath);
        }

        using var stream = new MemoryStream(original);
        using var image = Image.FromStream(stream);
        using var source = ToArgb(image);
        using var output = ImageProcessor.Process(source, settings);
        StagePng(item, output, NewName(), original);
        var size = output.Size;

        item.ImageProcess = settings.Clone();
        item.BackgroundRemoved = settings.RemoveBackground;

        // 尺寸真值在 ImageProcess 里；有标注就同步旧字段镜像，别让仍读 WidthMm/HeightMm
        // 的老版本插件看到过期的数。没有标注时**不动**旧字段——老条目可能只靠它就定着 65mm，
        // 顺手清零等于把用户的设置删了。
        if (settings.TryGetDeclaredSizeMm(out var declaredWidthMm, out var declaredHeightMm))
        {
            item.WidthMm = declaredWidthMm;
            item.HeightMm = declaredHeightMm;
        }

        item.UpdatedAt = DateTime.Now;
        return size;
    }

    /// <summary>
    /// 还原成处理前的原图（备份仍在时）。成功返回 true；没有备份返回 false。
    /// </summary>
    public static bool RestoreOriginalImage(SignatureItem item)
    {
        if (item == null)
        {
            return false;
        }

        var backup = GetOriginalBackupPath(item);
        if (!SignatureImageFiles.RegularFile(backup)) return false;
        var original = File.ReadAllBytes(backup);
        using var stream = new MemoryStream(original);
        using var image = Image.FromStream(stream);
        StagePng(item, image, NewName(), original);

        item.ImageProcess = null;
        item.BackgroundRemoved = false;
        item.UpdatedAt = DateTime.Now;
        return true;
    }

    private static void TryDeleteFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        try
        {
            if (SignatureImageFiles.RegularFile(path!))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // 文件被占用删不掉不影响主流程：条目该删的已删，残留文件下次可手工清理。
        }
    }

    private static SignatureLibrary Deserialize(string path)
    {
        var json = File.ReadAllText(path);
        var loaded = JsonConvert.DeserializeObject<SignatureLibrary>(json) ?? new SignatureLibrary();
        var state = Edits.GetOrCreateValue(loaded);
        state.Snapshot = json;
        loaded.Items ??= new List<SignatureItem>();
        loaded.Presets ??= new List<SignaturePreset>();
        foreach (var preset in loaded.Presets)
        {
            preset.SlotMap ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        foreach (var item in loaded.Items)
        {
            item.ImageFile ??= "";
            item.Name ??= "";
            state.SavedNames.Add(item.ImageFile);
        }

        return loaded;
    }

    private static Bitmap LoadBitmap(string path)
    {
        // 先读进内存再解码：直接 Image.FromFile 会一直持有文件句柄，
        // 用户从 U 盘/网络盘导入时后续无法释放，甚至影响文件删除。
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var image = Image.FromStream(stream);
        return ToArgb(image);
    }

    private static Bitmap ToArgb(Image image)
    {
        var bitmap = new Bitmap(image.Width, image.Height, PixelFormat.Format32bppArgb);
        using var graphics = Graphics.FromImage(bitmap);
        graphics.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceCopy;
        graphics.DrawImage(image, 0, 0, image.Width, image.Height);
        return bitmap;
    }

    /// <summary>
    /// 按默认阈值去白底（导入 / 替换时的快捷处理；细化调整走「图片处理」对话框）。
    /// 具体像素规则见 <see cref="ImageProcessor.ApplyBackgroundRemoval"/>。
    /// </summary>
    private static Bitmap RemoveWhiteBackground(Bitmap source)
    {
        return ImageProcessor.ApplyBackgroundRemoval(source, ImageProcessor.DefaultThreshold);
    }
}

/// <summary>
/// 签章图片路径策略。显式根目录便于隔离库和测试，不从索引读取目录。
/// 只接受直接子文件，遇到链接、同名异图或读取失败时不猜测图片来源。
/// </summary>
public sealed class SignatureImageFiles
{
    private readonly string _user;
    private readonly string _plugin;
    private readonly string? _shared;
    private readonly bool _hosted;
    public string Root { get; }

    public SignatureImageFiles(string userDirectory, string pluginDirectory, bool hosted, string? sharedParent = null)
    {
        _user = userDirectory;
        _plugin = pluginDirectory;
        _hosted = hosted;
        _shared = sharedParent;
        Root = hosted ? userDirectory : SignatureLibraryStore.ResolveStandaloneRoot(pluginDirectory, userDirectory);
    }

    public string DirectoryFor(string kind) => Path.Combine(Root, Folder(kind));

    private static string Folder(string kind) => SignatureLibraryStore.NormalizeKind(kind) == SignatureLibraryStore.StampKind
        ? SignatureLibraryStore.StampFolderName : SignatureLibraryStore.SignatureFolderName;

    internal static bool IsImageName(string? name) =>
        !string.IsNullOrWhiteSpace(name) && name!.IndexOfAny(Path.GetInvalidFileNameChars()) < 0
        && name == Path.GetFileName(name) && name.Trim() == name
        && !name.EndsWith(SignatureLibraryStore.OriginalBackupSuffix, StringComparison.OrdinalIgnoreCase)
        && SignatureLibraryStore.SupportedExtensions.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase);

    internal static bool IsManagedName(string name) => IsImageName(name)
        && System.Text.RegularExpressions.Regex.IsMatch(name, @"^sig-(?:[a-f0-9]{10}|[a-f0-9]{32})\.png$");

    private static bool Linked(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
    internal static bool RegularFile(string path) => File.Exists(path) && !Linked(path);

    internal static void PrepareDirectory(string directory)
    {
        var parent = Path.GetDirectoryName(directory);
        if (parent != null && Directory.Exists(parent) && Linked(parent)
            || Directory.Exists(directory) && Linked(directory))
            throw new IOException("签章库目录不能是链接。");
        Directory.CreateDirectory(directory);
    }

    public string Locate(SignatureItem? item, out bool conflict)
    {
        conflict = false;
        if (item == null || !IsImageName(item.ImageFile)) return "";
        try
        {
            var picked = "";
            foreach (var root in Roots().Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (string.IsNullOrEmpty(root) || !Directory.Exists(root) || Linked(root)) continue;
                var first = Folder(item.Kind);
                var other = first == SignatureLibraryStore.SignatureFolderName
                    ? SignatureLibraryStore.StampFolderName : SignatureLibraryStore.SignatureFolderName;
                foreach (var folder in new[] { first, other })
                {
                    var dir = Path.Combine(root, folder);
                    if (!Directory.Exists(dir) || Linked(dir)) continue;
                    var path = Path.Combine(dir, item.ImageFile);
                    if (!RegularFile(path)) continue;
                    if (!_hosted) return path;
                    if (picked.Length == 0) picked = path;
                    else if (!SameImage(picked, path))
                    {
                        conflict = true;
                        return "";
                    }
                }
            }

            if (picked.Length > 0) return picked;
            var legacy = Path.Combine(_user, "Signatures");
            var old = Path.Combine(legacy, item.ImageFile);
            return Directory.Exists(legacy) && !Linked(_user) && !Linked(legacy) && RegularFile(old) ? old : "";
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException)
        {
            return "";
        }
    }

    private static bool SameImage(string first, string second)
    {
        // 只有同名时才读内容。扫描件可能很大，逐个流式计算，避免同时分配两张原图。
        using var left = File.OpenRead(first);
        using var right = File.OpenRead(second);
        if (left.Length != right.Length) return false;
        using var hash = System.Security.Cryptography.SHA256.Create();
        return hash.ComputeHash(left).SequenceEqual(hash.ComputeHash(right));
    }

    private IEnumerable<string> Roots()
    {
        yield return Root;
        yield return _user;
        yield return _plugin;
        if (!_hosted) yield break;
        foreach (var parent in new[] { _user, _shared })
        {
            if (string.IsNullOrEmpty(parent) || !Directory.Exists(parent) || Linked(parent!)) continue;
            var archive = Path.Combine(parent!, "UNCAD-PlotAssets");
            if (!Directory.Exists(archive) || Linked(archive)) continue;
            foreach (var dir in Directory.EnumerateDirectories(archive))
                if (Guid.TryParseExact(Path.GetFileName(dir), "N", out _)) yield return dir;
        }
    }
}
