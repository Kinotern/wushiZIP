using System.IO.Compression;

namespace WushiZip.Core;

// Only owns the private copy, never the document selected in Files or Finder.
public sealed class ImportedFile : IDisposable
{
    private readonly string folder;
    private (string Entry, string Root, string File, DateTime Modified)? preview;
    public const long PreviewLimit = 512L * 1024 * 1024;
    public string Path { get; }
    private string? sourceDirectory;

    // Private copies each live in a different random folder. Preserve the user's
    // directory boundary for picker and search imports, not the temporary copy's location.
    public static IReadOnlyList<ArchiveService.InputGroup> GroupImports(IEnumerable<ImportedFile> files) =>
        files.GroupBy(file => file.sourceDirectory, StringComparer.Ordinal)
            .SelectMany(group => ArchiveService.GroupInputs(group.Select(file => file.Path))).ToArray();

    public static async Task<ImportedFile> CopyFromDirectoryAsync(string file, string area, CancellationToken token,
        IProgress<ArchiveProgress>? progress = null, string? originalPath = null)
    {
        var source = System.IO.Path.GetFullPath(originalPath ?? file);
        using var input = File.OpenRead(file);
        var copy = await CopyAsync(input, System.IO.Path.GetFileName(source), area, token, progress);
        copy.sourceDirectory = System.IO.Path.GetDirectoryName(source);
        return copy;
    }

    private ImportedFile(string area, string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name is "." or ".." || name != System.IO.Path.GetFileName(name) || name.Contains('\\') || name.Contains(':'))
            throw new IOException("文件名称无效。");
        folder = System.IO.Path.Combine(area, Guid.NewGuid().ToString("N"));
        Path = System.IO.Path.Combine(folder, name);
    }

    public static Task<ImportedFile> CopyAsync(Stream source, string name, string area, CancellationToken token,
        IProgress<ArchiveProgress>? progress = null)
        => CreateAsync(name, area, output => CopyPartAsync(source, output, name, progress, token), token);

    public static async Task CopyPartAsync(Stream source, Stream output, string name,
        IProgress<ArchiveProgress>? progress, CancellationToken token)
    {
        if (!source.CanSeek)
        {
            await source.CopyToAsync(output, token).ConfigureAwait(false);
            return;
        }
        long total = source.Length - source.Position, done = 0;
        int last = -1;
        var buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(256 * 1024);
        try
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                int read = await source.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false);
                if (read == 0) break;
                if (read > total - done) throw new IOException("导入时文件发生了变化：" + name);
                await output.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                done += read;
                if (progress == null) continue;
                int percent = (int)(100.0 * done / total);
                if (percent == last) continue;
                last = percent;
                progress.Report(new($"{name} · {done / 1048576.0:F1} / {total / 1048576.0:F1} MiB", percent));
            }
            if (done != total) throw new IOException("文件未完整读取，请检查是否已下载：" + name);
            if (total == 0) progress?.Report(new(name, 100));
        }
        finally { System.Buffers.ArrayPool<byte>.Shared.Return(buffer, clearArray: true); }
    }

    public static async Task<ImportedFile> CopyFolderAsync(string source, string area, CancellationToken token)
    {
        var copy = new ImportedFile(area, new DirectoryInfo(source).Name);
        try
        {
            await FileTransfer.ExportAsync(source, copy.Path, token);
            return copy;
        }
        catch { copy.Dispose(); throw; }
    }

    public static Task<ImportedFile> CopyLocalGroupAsync(ArchiveService.InputGroup group, string area,
        IProgress<ArchiveProgress>? progress, CancellationToken token)
    {
        if (group.Error != null) throw new IOException(group.Error);
        return Task.Run(() => CopyGroupAsync(group.Paths, async (part, output) =>
        {
            using var source = File.OpenRead(part);
            await CopyPartAsync(source, output, System.IO.Path.GetFileName(part), progress, token);
        }, area, token), token);
    }

    // A picker may return files from different providers. Stream each part directly into one private copy.
    public static Task<ImportedFile> CopyGroupAsync(IEnumerable<string> names, Func<string, Stream, Task> append,
        string area, CancellationToken token)
    {
        var groups = ArchiveService.GroupInputs(names);
        if (groups.Count != 1) throw new IOException("每次只能浏览一个归档，请选择单个文件或同一组分卷。");
        var group = groups[0];
        if (group.Error != null) throw new IOException(group.Error);
        return CreateAsync(group.Name, area, async output =>
        {
            foreach (string part in group.Paths)
            {
                token.ThrowIfCancellationRequested();
                await append(part, output);
            }
        }, token);
    }

    private static async Task<ImportedFile> CreateAsync(string name, string area, Func<Stream, Task> write, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var copy = new ImportedFile(area, name);
        try
        {
            Directory.CreateDirectory(copy.folder);
            await using var destination = new FileStream(copy.Path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 131072, true);
            await write(destination);
            token.ThrowIfCancellationRequested();
            return copy;
        }
        catch { copy.Dispose(); throw; }
    }

    // The browser serializes actions and invalidates this one-entry cache on credential changes.
    public async Task<string> PreviewAsync(string entry, long length,
        Func<string, Func<string, bool>, CancellationToken, Task<IReadOnlyList<string>>> export, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (length is < 0 or > PreviewLimit) throw new IOException("预览文件不能超过 512 MiB。");
        if (preview is { } last && last.Entry == entry)
        {
            var file = new FileInfo(last.File);
            if (file.Exists && file.Length == length && file.LastWriteTimeUtc == last.Modified && file.LinkTarget == null)
                return file.FullName;
        }
        ClearPreview();
        string root = System.IO.Path.Combine(folder, "preview-" + Guid.NewGuid().ToString("N"));
        try
        {
            var paths = await export(root, name => ArchiveService.NormalizeEntry(name) == entry, token);
            token.ThrowIfCancellationRequested();
            if (paths.Count != 1 || new FileInfo(paths[0]).Length != length) throw new IOException("归档已变化，请重新选择。");
            preview = (entry, root, paths[0], File.GetLastWriteTimeUtc(paths[0]));
            return paths[0];
        }
        catch
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
            throw;
        }
    }

    public void ClearPreview()
    {
        if (preview is not { } last) return;
        preview = null;
        try { Directory.Delete(last.Root, recursive: true); }
        catch (IOException) { } // A viewer may still have it open. Dispose retries with the whole folder.
        catch (UnauthorizedAccessException) { }
    }

    // The original picker stream is never opened for writing. This consumes only our private cache.
    public async Task<IReadOnlyList<string>> ExtractAndReleaseAsync(string parent, IProgress<ArchiveProgress>? progress, CancellationToken token)
    {
        string output = System.IO.Path.Combine(parent, "released-" + Guid.NewGuid().ToString("N"));
        try
        {
            token.ThrowIfCancellationRequested();
            using var copy = File.Open(Path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            using var archive = new ZipArchive(copy, ZipArchiveMode.Read, leaveOpen: true);
            var plan = ZipJobs.MakePlan(archive, token);
            var offsets = LocalOffsets(copy, archive, token);
            var ordered = plan.OrderByDescending(item => offsets[item.Entry]).ToArray();
            var files = new List<string>();
            long size = copy.Length, written = 0;
            for (int i = 0; i < ordered.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                var (entry, name, directory) = ordered[i];
                string path = System.IO.Path.Combine(output, name);
                if (directory) Directory.CreateDirectory(path);
                else
                {
                    Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
                    await using var input = entry.Open();
                    await using var target = File.Open(path, FileMode.CreateNew, FileAccess.Write);
                    written += await ArchiveService.CopyBoundedAsync(input, target, entry.Length, written, token, entry.Crc32);
                    files.Add(path);
                }
                token.ThrowIfCancellationRequested();
                copy.SetLength(offsets[entry]);
                progress?.Report(new($"已释放浏览缓存 {(size - copy.Length) / 1048576.0:F1} MiB", (i + 1) * 100 / ordered.Length));
            }
            token.ThrowIfCancellationRequested();
            return files;
        }
        catch
        {
            if (Directory.Exists(output)) Directory.Delete(output, recursive: true);
            throw;
        }
        finally { Dispose(); }
    }

    // Resolve ZIP64 offsets before truncating the snapshot. Cross-check both readers
    // and all local record boundaries before committing even the first file.
    private static Dictionary<ZipArchiveEntry, long> LocalOffsets(FileStream file, ZipArchive archive, CancellationToken token)
    {
        static IOException Unsupported() => new("此 ZIP 布局不支持逐步释放缓存，请使用普通解压。");
        using var reader = new BinaryReader(file, System.Text.Encoding.UTF8, leaveOpen: true);
        var directory = ZipDirectory.Read(file, token);
        if (directory.Prefix != 0 || directory.ArchiveEnd != file.Length || directory.Entries != archive.Entries.Count) throw Unsupported();
        file.Position = 0;
        using var index = new ICSharpCode.SharpZipLib.Zip.ZipFile(file, true);
        if (index.IsEmbeddedArchive || index.Count != archive.Entries.Count) throw Unsupported();
        var offsets = new Dictionary<ZipArchiveEntry, long>();
        for (int i = 0; i < archive.Entries.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var entry = archive.Entries[i];
            var meta = index[i];
            if (meta.Crc != entry.Crc32 || meta.CompressedSize != entry.CompressedLength || meta.Size != entry.Length ||
                meta.Offset < 0 || meta.Offset > directory.CentralStart - 30 || meta.IsCrypted) throw Unsupported();
            offsets.Add(entry, meta.Offset);
        }
        long boundary = directory.CentralStart;
        foreach (var (entry, offset) in offsets.OrderByDescending(pair => pair.Value))
        {
            token.ThrowIfCancellationRequested();
            file.Position = offset;
            if (reader.ReadUInt32() != 0x04034b50) throw Unsupported();
            file.Position += 22;
            int metadata = reader.ReadUInt16() + reader.ReadUInt16();
            if (entry.CompressedLength > boundary - file.Position - metadata) throw Unsupported();
            boundary = offset;
        }
        return offsets;
    }

    public void Dispose()
    {
        // The unique private folder also owns any per-file previews for this browse session.
        try { Directory.Delete(folder, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
