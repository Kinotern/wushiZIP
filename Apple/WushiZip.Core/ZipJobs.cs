using System.Globalization;
using System.IO.Compression;

namespace WushiZip.Core;

/// <summary>Non-destructive ZIP extraction with an atomic commit at each file boundary.</summary>
public static class ZipJobs
{
    public sealed record Job(string Id, string Name, string Source, string Output);
    public sealed record Recovery(IReadOnlyList<string> Files, IReadOnlyList<string> Skipped, bool FromLocalHeaders = false);
    private const long MaxBytes = 50L * 1024 * 1024 * 1024;
    private const int MaxEntries = 100_000;

    public static IReadOnlyList<Job> Pending(string root) => !Directory.Exists(root) ? [] : Directory
        .EnumerateDirectories(root).Select(Load).OfType<Job>().OrderByDescending(j => j.Id, StringComparer.Ordinal).ToArray();

    private static Job? Load(string folder)
    {
        string id = Path.GetFileName(folder);
        string sourceFolder = Path.Combine(folder, "source");
        if (!File.Exists(Path.Combine(folder, "pending")) || !Directory.Exists(sourceFolder)) return null;
        string? source = Directory.EnumerateFiles(sourceFolder).SingleOrDefault();
        return source is null ? null : new(id, Path.GetFileName(source), source, Path.Combine(folder, "files"));
    }

    public static async Task<Job> CreateAsync(string source, string root, CancellationToken cancel)
    {
        await using var input = File.OpenRead(source);
        return await CreateAsync(input, Path.GetFileName(source), root, cancel);
    }

    public static async Task<Job> CreateAsync(Stream input, string name, string root, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(name) || name is "." or ".." || name != Path.GetFileName(name) || name.Contains('\\') || name.Contains(':'))
            throw new IOException("无效的 ZIP 文件名。");
        string folder = Path.Combine(root, DateTime.UtcNow.ToString("yyyyMMddHHmmssfff", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N"));
        string sourceFolder = Path.Combine(folder, "source");
        Directory.CreateDirectory(sourceFolder);
        try
        {
            string snapshot = Path.Combine(sourceFolder, name);
            await using (var output = File.Create(snapshot))
                await input.CopyToAsync(output, cancel).ConfigureAwait(false);
            // Validate that the private snapshot can be resumed before exposing the job.
            using var file = File.OpenRead(snapshot);
            using var archive = new ZipArchive(file, ZipArchiveMode.Read);
            MakePlan(archive, cancel);
            cancel.ThrowIfCancellationRequested();
            using (File.Create(Path.Combine(folder, "pending"))) { }
            return Load(folder)!;
        }
        catch
        {
            Directory.Delete(folder, recursive: true);
            throw;
        }
    }

    public static async Task<IReadOnlyList<string>> RunAsync(Job job, IProgress<ArchiveProgress>? progress, CancellationToken cancel, string? exportParent = null)
    {
        string folder = Path.GetDirectoryName(job.Output)!;
        string stage = Path.Combine(folder, "file.tmp");
        var result = new List<string>();
        Directory.CreateDirectory(job.Output);
        using (var input = File.OpenRead(job.Source))
        using (var archive = new ZipArchive(input, ZipArchiveMode.Read))
        {
            var items = MakePlan(archive, cancel);
            long done = 0;
            try
            {
                for (int i = 0; i < items.Count; i++)
                {
                    cancel.ThrowIfCancellationRequested();
                    var (entry, name, directory) = items[i];
                    string target = Path.Combine(job.Output, name.Replace('/', Path.DirectorySeparatorChar));
                    if (directory) Directory.CreateDirectory(target);
                    else
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                        // This folder is private: only fully verified files are moved here.
                        if (!await IsVerifiedFileAsync(target, entry.Length, entry.Crc32, cancel))
                        {
                            await using (var decoded = entry.Open())
                            await using (var output = File.Create(stage))
                            {
                                await ArchiveService.CopyBoundedAsync(decoded, output, entry.Length, done, cancel, entry.Crc32);
                                output.Flush(flushToDisk: true);
                            }
                            cancel.ThrowIfCancellationRequested();
                            File.Move(stage, target, overwrite: true);
                        }
                        done += entry.Length;
                        result.Add(target);
                    }
                    progress?.Report(new($"正在解压：{name}", (i + 1) * 100 / items.Count));
                }
            }
            finally { File.Delete(stage); }
        }
        cancel.ThrowIfCancellationRequested();
        if (exportParent != null)
        {
            string target = Path.Combine(exportParent, job.Name + ".extracted");
            progress?.Report(new("正在保存解压结果…", 99));
            await FileTransfer.ExportAsync(job.Output, target, cancel);
            result = result.Select(p => Path.Combine(target, Path.GetRelativePath(job.Output, p))).ToList();
        }
        File.Delete(Path.Combine(folder, "pending"));
        try { File.Delete(job.Source); } catch (IOException) { }
        if (exportParent != null)
        {
            try { Directory.Delete(job.Output, true); Directory.Delete(Path.GetDirectoryName(job.Source)!); Directory.Delete(folder); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return result;
    }

    // Only data errors are recoverable. Disk failures, cancellation and unsafe paths abort the operation.
    public static async Task<Recovery> RecoverAsync(Stream source, string parent, IProgress<ArchiveProgress>? progress, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if (!source.CanSeek) throw new IOException("该文件无法随机读取，请先保存至本机再恢复。");
        ZipArchive? catalog = null;
        try
        {
            catalog = new ZipArchive(source, ZipArchiveMode.Read, leaveOpen: true);
            _ = catalog.Entries.Count;
        }
        catch (InvalidDataException)
        {
            catalog?.Dispose();
            return await RecoverLocalAsync(source, parent, progress, cancel);
        }
        using var archive = catalog;
        var plan = MakePlan(archive, cancel);
        string folder = Path.Combine(parent, "recovered-" + Guid.NewGuid().ToString("N"));
        string stage = Path.Combine(folder, "file.tmp");
        var files = new List<string>();
        var skipped = new List<string>();
        long done = 0;
        Directory.CreateDirectory(folder);
        try
        {
            for (int i = 0; i < plan.Count; i++)
            {
                cancel.ThrowIfCancellationRequested();
                var (entry, name, directory) = plan[i];
                if (directory) continue;
                progress?.Report(new($"正在恢复：{name}", i * 100 / plan.Count));
                string target = Path.Combine(folder, "files", name);
                try
                {
                    await using var decoded = entry.Open();
                    await using var output = File.Create(stage);
                    done += await ArchiveService.CopyBoundedAsync(decoded, output, entry.Length, done, cancel, entry.Crc32);
                }
                catch (InvalidDataException)
                {
                    File.Delete(stage);
                    skipped.Add(name);
                    continue;
                }
                cancel.ThrowIfCancellationRequested();
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Move(stage, target);
                files.Add(target);
            }
            cancel.ThrowIfCancellationRequested();
            if (files.Count == 0) Directory.Delete(folder);
            return new(files, skipped);
        }
        catch
        {
            Directory.Delete(folder, recursive: true);
            throw;
        }
    }

    // A missing end record prevents ZipArchive from opening. Walk local records instead.
    // Stop on the first unreadable boundary: never guess the start of the next file.
    private static async Task<Recovery> RecoverLocalAsync(Stream source, string parent,
        IProgress<ArchiveProgress>? progress, CancellationToken cancel)
    {
        source.Position = 0;
        using var zip = new ICSharpCode.SharpZipLib.Zip.ZipInputStream(source) { IsStreamOwner = false };
        string folder = Path.Combine(parent, "recovered-" + Guid.NewGuid().ToString("N"));
        string stage = Path.Combine(folder, "file.tmp");
        var files = new List<string>();
        var skipped = new List<string>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        byte[] buffer = new byte[131072];
        long total = 0;
        string current = "ZIP 目录缺失";
        Directory.CreateDirectory(folder);
        try
        {
            try
            {
                for (int index = 0; ; index++)
                {
                    cancel.ThrowIfCancellationRequested();
                    var entry = zip.GetNextEntry();
                    if (entry == null) break;
                    if (index >= MaxEntries) throw new IOException("压缩包条目数超过安全限制。");
                    if (entry.IsCrypted) throw new IOException("此恢复方式不支持加密条目。");
                    current = ArchiveService.NormalizeEntry(entry.Name).Normalize();
                    if (entry.IsDirectory) continue;
                    if (current.Length == 0 || !names.Add(current)) throw new IOException("ZIP 路径为空或重复。");
                    progress?.Report(new("按本地文件头恢复：" + current, (int)(source.Position * 99.0 / Math.Max(1,source.Length))));
                    long length = 0;
                    uint crc = uint.MaxValue;
                    await using (var output = File.Open(stage, FileMode.CreateNew, FileAccess.Write))
                    {
                        int count;
                        while ((count = zip.Read(buffer, 0, buffer.Length)) != 0)
                        {
                            cancel.ThrowIfCancellationRequested();
                            total += count;
                            if (total > MaxBytes) throw new IOException("ZIP 解压数据超过 50 GiB。");
                            length += count;
                            crc = FileChecksums.UpdateCrc(crc, buffer.AsSpan(0, count));
                            await output.WriteAsync(buffer.AsMemory(0, count), cancel);
                        }
                    }
                    if (length != entry.Size || entry.Crc != (long)~crc) throw new InvalidDataException("ZIP 条目校验失败。");
                    cancel.ThrowIfCancellationRequested();
                    string target = Path.Combine(folder, "files", current);
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    File.Move(stage, target);
                    files.Add(target);
                    current = "ZIP 目录缺失，后续内容无法确认";
                }
            }
            catch (Exception error) when (error is ICSharpCode.SharpZipLib.SharpZipBaseException or EndOfStreamException or InvalidDataException)
            {
                File.Delete(stage);
                skipped.Add(current);
            }
            cancel.ThrowIfCancellationRequested();
            if (files.Count == 0) throw new InvalidDataException("未找到可通过长度和 CRC 校验的完整文件。");
            return new(files, skipped, true);
        }
        catch
        {
            Directory.Delete(folder, recursive: true);
            throw;
        }
    }

    internal static List<(ZipArchiveEntry Entry, string Name, bool Directory)> MakePlan(ZipArchive archive, CancellationToken cancel)
    {
        if (archive.Entries.Count > MaxEntries) throw new IOException("压缩包条目数超过安全限制。");
        var items = new List<(ZipArchiveEntry, string, bool)>();
        var paths = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        foreach (var entry in archive.Entries)
        {
            cancel.ThrowIfCancellationRequested();
            if (entry.IsEncrypted) throw new IOException("恢复与续解压仅支持未加密 ZIP。加密 ZIP 请使用普通解压。");
            if (((entry.ExternalAttributes >> 16) & 0xf000) == 0xa000) throw new IOException("ZIP 包含符号链接。");
            string name = ArchiveService.NormalizeEntry(entry.FullName).Normalize();
            bool directory = entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\');
            if (name.Length == 0 && directory) continue;
            if (name.Length == 0 || !paths.TryAdd(name, directory)) throw new IOException("ZIP 包含重复或空白路径。");
            if (!directory)
            {
                if (entry.Length < 0 || entry.Length > MaxBytes - total) throw new IOException("ZIP 解压数据超过 50 GiB。");
                total += entry.Length;
            }
            items.Add((entry, name, directory));
        }
        foreach (var (_, name, _) in items)
            for (int i = name.LastIndexOf('/'); i >= 0; i = name.LastIndexOf('/', i - 1))
                if (paths.TryGetValue(name[..i], out bool isDirectory) && !isDirectory)
                    throw new IOException("ZIP 中的文件路径与目录冲突。");
        return items;
    }

    private static async Task<bool> IsVerifiedFileAsync(string path, long expectedLength, uint expectedCrc, CancellationToken cancel)
    {
        if (!File.Exists(path)) return false;
        var info = new FileInfo(path);
        if (info.Length != expectedLength) return false;
        await using var stream = File.OpenRead(path);
        byte[] buffer = new byte[128 * 1024];
        uint crc = uint.MaxValue;
        int count;
        while ((count = await stream.ReadAsync(buffer.AsMemory(), cancel)) != 0)
            crc = FileChecksums.UpdateCrc(crc, buffer.AsSpan(0, count));
        return ~crc == expectedCrc;
    }
}
