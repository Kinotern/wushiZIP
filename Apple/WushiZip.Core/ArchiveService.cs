using System.Formats.Tar;
using System.IO.Compression;
using SharpCompress.Archives;
using SharpCompress.Compressors.BZip2;
using SharpCompress.Readers;

namespace WushiZip.Core;

public enum ArchiveKind { Zip, Tar, TarGzip, TarBzip2, TarZstd, Gzip, Bzip2, Zstd, SevenZip, Sfx, Enc, Mp4, Mp4ZArchiver, Apate }
public sealed record ArchiveProgress(string Message, int Percent);

/// <summary>Portable first-stage archive operations shared by iOS and Mac Catalyst.</summary>
public static partial class ArchiveService
{
    private const long MaxExpandedBytes = 50L * 1024 * 1024 * 1024;
    private const int MaxEntries = 100_000;
    private const int BufferSize = 1024 * 1024;

    public static string Extension(ArchiveKind kind) => kind switch
    {
        ArchiveKind.Zip => ".zip",
        ArchiveKind.Tar => ".tar",
        ArchiveKind.TarGzip => ".tar.gz",
        ArchiveKind.TarBzip2 => ".tar.bz2",
        ArchiveKind.TarZstd => ".tar.zst",
        ArchiveKind.Gzip => ".gz",
        ArchiveKind.Bzip2 => ".bz2",
        ArchiveKind.Zstd => ".zst",
        ArchiveKind.SevenZip => ".7z",
        ArchiveKind.Sfx => ".exe",
        ArchiveKind.Enc => ".enc",
        ArchiveKind.Mp4 or ArchiveKind.Mp4ZArchiver or ArchiveKind.Apate => ".mp4",
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    public static bool IsSingleFile(ArchiveKind kind) => kind is ArchiveKind.Gzip or ArchiveKind.Bzip2 or ArchiveKind.Zstd;

    public static async Task<string> CreateAsync(IReadOnlyList<string> inputs, string outputPath,
        ArchiveKind kind, IProgress<ArchiveProgress>? progress = null, CancellationToken cancellationToken = default,
        CompressionLevel level = CompressionLevel.Optimal)
        => (await CreatePackageAsync(inputs, outputPath, new PackageOptions(kind, level), progress, cancellationToken)).Single();

    private static async Task<string> CreatePlainAsync(IReadOnlyList<string> inputs, string outputPath,
        ArchiveKind kind, IProgress<ArchiveProgress>? progress = null, CancellationToken cancellationToken = default,
        CompressionLevel level = CompressionLevel.Optimal)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        if (inputs.Count == 0) throw new IOException("请先添加要压缩的文件。");
        string output = Path.GetFullPath(outputPath);
        if (File.Exists(output) || Directory.Exists(output)) throw new IOException("输出文件已存在。");
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        string[] sources = inputs.Select(Path.GetFullPath).Distinct(StringComparer.Ordinal).ToArray();
        foreach (string source in sources)
        {
            if (!File.Exists(source) && !Directory.Exists(source)) throw new FileNotFoundException("输入文件不存在。", source);
            if (source.Equals(output, StringComparison.Ordinal) || Directory.Exists(source) && IsInside(output, source))
                throw new IOException("输出文件不能位于待压缩的文件夹中。");
        }

        cancellationToken.ThrowIfCancellationRequested();
        bool single = IsSingleFile(kind);
        if (single && (sources.Length != 1 || !File.Exists(sources[0])))
            throw new IOException("此格式只支持单个文件。多个文件请选用 TAR 或 ZIP 格式。");
        var items = ExpandSources(sources);
        string stage = Path.Combine(Path.GetDirectoryName(output)!, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            await using (var file = new FileStream(stage, FileMode.CreateNew, FileAccess.Write, FileShare.None, BufferSize, true))
            {
                if (kind == ArchiveKind.Zip)
                {
                    using var archive = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: true);
                    for (int index = 0; index < items.Count; index++)
                    {
                        var item = items[index];
                        cancellationToken.ThrowIfCancellationRequested();
                        var entry = archive.CreateEntry(item.EntryName, level);
                        if (!item.EntryName.EndsWith('/'))
                        {
                            await using var input = File.OpenRead(item.FullPath);
                            await using var destination = entry.Open();
                            await input.CopyToAsync(destination, BufferSize, cancellationToken);
                        }
                        progress?.Report(new("正在创建 ZIP", (index + 1) * 99 / items.Count));
                    }
                }
                else if (kind == ArchiveKind.Bzip2 && new FileInfo(items[0].FullPath).Length == 0)
                {
                    // SharpCompress 0.39 cannot finalize an empty block. BZh9, end marker, zero CRC.
                    await file.WriteAsync(Convert.FromHexString("425A683917724538509000000000"), cancellationToken);
                }
                else
                {
                    await using Stream encoded = kind switch
                    {
                        ArchiveKind.Tar => file,
                        ArchiveKind.TarGzip or ArchiveKind.Gzip => new GZipStream(file, level, leaveOpen: true),
                        ArchiveKind.TarBzip2 or ArchiveKind.Bzip2 => new BZip2Stream(file, SharpCompress.Compressors.CompressionMode.Compress, false),
                        ArchiveKind.TarZstd or ArchiveKind.Zstd => new ZstdSharp.CompressionStream(file, level switch
                        {
                            CompressionLevel.Fastest => 1, CompressionLevel.SmallestSize => 12, _ => 3
                        }),
                        _ => throw new ArgumentOutOfRangeException(nameof(kind))
                    };
                    string message = "正在创建 " + Extension(kind)[1..].ToUpperInvariant();
                    if (single)
                    {
                        await using var input = File.OpenRead(items[0].FullPath);
                        byte[] buffer = new byte[BufferSize];
                        int read;
                        while ((read = await input.ReadAsync(buffer, cancellationToken)) > 0)
                        {
                            await encoded.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                            progress?.Report(new(message, (int)(input.Position * 99 / Math.Max(1, input.Length))));
                        }
                    }
                    else
                    {
                        await using var writer = new TarWriter(encoded, TarEntryFormat.Pax, leaveOpen: true);
                        for (int i = 0; i < items.Count; i++)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            var item = items[i];
                            bool directory = item.EntryName.EndsWith('/');
                            await using var input = directory ? null : File.OpenRead(item.FullPath);
                            var entry = new PaxTarEntry(directory ? TarEntryType.Directory : TarEntryType.RegularFile, item.EntryName);
                            if (input != null) entry.DataStream = input;
                            await writer.WriteEntryAsync(entry, cancellationToken);
                            progress?.Report(new(message, (i + 1) * 99 / items.Count));
                        }
                    }
                }
            }
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(stage, output);
            return output;
        }
        catch
        {
            TryDelete(stage);
            throw;
        }
    }

    public static async Task<IReadOnlyList<string>> ExtractAsync(string archivePath, string destinationDirectory,
        IProgress<ArchiveProgress>? progress = null, CancellationToken cancellationToken = default, string? password = null,
        Func<string, bool>? selection = null)
    {
        string source = Path.GetFullPath(archivePath);
        if (!File.Exists(source)) throw new FileNotFoundException("压缩包不存在。", source);
        if (Wrapped(source))
        {
            using var work = new Scratch();
            string payload = await UnwrapAsync(source, work.Folder, password, progress, cancellationToken);
            return await ExtractAsync(payload, destinationDirectory, progress, cancellationToken, password, selection);
        }
        string name = Path.GetFileName(source);
        bool zip = name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);
        string? tarFormat = TarCompression(name.ToLowerInvariant());
        bool tar = tarFormat != null;
        bool sevenZip = name.EndsWith(".7z", StringComparison.OrdinalIgnoreCase);
        bool rawCompressed = !tar && IsRawCompressionFormat(name);
        bool sharpReaderFormat = !zip && !tar && !sevenZip && !rawCompressed && IsSharpReaderFormat(name);
        if (!zip && !tar && !sevenZip && !sharpReaderFormat && !rawCompressed)
            throw new NotSupportedException("暂不支持此格式。请选择 ZIP、7Z、RAR、TAR、GZ、BZ2、XZ、LZip、ZST 或相应的压缩 TAR。");

        string root = Path.GetFullPath(destinationDirectory);
        Directory.CreateDirectory(root);
        var extracted = new List<string>();
        long totalBytes = 0;
        int count = 0;
        if (sevenZip)
        {
            await ExtractSevenZipAsync(source, root, extracted, progress, cancellationToken, password, selection);
        }
        else if (rawCompressed)
        {
            if (selection?.Invoke(Path.GetFileNameWithoutExtension(name)) != false)
                await ExtractRawCompressedFileAsync(source, root, extracted, progress, cancellationToken);
        }
        else if (sharpReaderFormat)
        {
            await ExtractWithSharpReaderAsync(source, root, extracted, progress, cancellationToken, password, selection);
        }
        else if (zip)
        {
            await using var file = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize, true);
            using var archive = new ZipArchive(file, ZipArchiveMode.Read);
            if (archive.Entries.Count > MaxEntries) throw new IOException("压缩包条目数超过安全限制。");
            bool encrypted = archive.Entries.Any(entry => entry.IsEncrypted && selection?.Invoke(entry.FullName) != false);
            if (encrypted && string.IsNullOrEmpty(password)) throw new IOException("此压缩包需要密码，请输入解压密码后重试。");
            // Use central-directory attributes for link checks, including password-protected entries.
            // The streaming SharpCompress ZIP reader has no implementation of Entry.Attrib.
            if (encrypted) ZipAuthentication.Verify(source, password!, System.Text.Encoding.UTF8, cancellationToken);
            using var protectedZip = encrypted ? SharpCompress.Archives.Zip.ZipArchive.Open(source, new ReaderOptions
            {
                Password = password, ArchiveEncoding = new SharpCompress.Common.ArchiveEncoding { Password = System.Text.Encoding.UTF8 }
            }) : null;
            var protectedEntries = protectedZip?.Entries.Take(MaxEntries + 1).ToArray();
            if (protectedEntries != null && protectedEntries.Length != archive.Entries.Count) throw new InvalidDataException("ZIP 目录条目数量不一致。");
            foreach (ZipArchiveEntry entry in archive.Entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                count++;
                if (selection?.Invoke(entry.FullName) == false) continue;
                string target = SafeTarget(root, entry.FullName);
                bool directory = entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\');
                int unixType = (entry.ExternalAttributes >> 16) & 0xF000;
                if (unixType == 0xA000) throw new IOException("压缩包包含符号链接，已停止解压。");
                if (directory) { Directory.CreateDirectory(target); continue; }
                if (entry.Length < 0 || entry.Length > MaxExpandedBytes || totalBytes > MaxExpandedBytes - entry.Length)
                    throw new IOException("压缩包解压后会超过 50 GiB 安全限制。");
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                var protectedEntry = entry.IsEncrypted ? protectedEntries![count - 1] : null;
                if (protectedEntry != null && (protectedEntry.Size != entry.Length || !protectedEntry.IsEncrypted ||
                    NormalizeEntry(protectedEntry.Key ?? "") != NormalizeEntry(entry.FullName)))
                    throw new InvalidDataException("加密 ZIP 条目信息不一致。");
                await using var input = protectedEntry?.OpenEntryStream() ?? entry.Open();
                await using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, BufferSize, true);
                // AES AE-2 uses the authenticated stream instead of a ZIP CRC field.
                uint? crc = entry.IsEncrypted && entry.Crc32 == 0 ? null : entry.Crc32;
                totalBytes += await CopyBoundedAsync(input, output, entry.Length, totalBytes, cancellationToken, crc);
                extracted.Add(target);
                progress?.Report(new ArchiveProgress("正在解压 ZIP", archive.Entries.Count == 0 ? 100 : count * 100 / archive.Entries.Count));
            }
        }
        else
        {
            await using var file = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize, true);
            Stream tarStream = OpenDecodedStream(file, tarFormat!);
            try
            {
                using var reader = new TarReader(tarStream, leaveOpen: true);
                TarEntry? entry;
                while ((entry = reader.GetNextEntry(copyData: false)) is not null)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (++count > MaxEntries) throw new IOException("压缩包条目数超过安全限制。");
                    if (selection?.Invoke(entry.Name) == false) continue;
                    string target = SafeTarget(root, entry.Name);
                    if (entry.EntryType == TarEntryType.Directory) { Directory.CreateDirectory(target); continue; }
                    if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile))
                        throw new IOException("TAR 包含链接或特殊文件，已停止解压。");
                    if (entry.Length < 0 || entry.Length > MaxExpandedBytes || totalBytes > MaxExpandedBytes - entry.Length)
                        throw new IOException("压缩包解压后会超过 50 GiB 安全限制。");
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    await using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, BufferSize, true);
                    Stream input = entry.DataStream ?? Stream.Null;
                    totalBytes += await CopyBoundedAsync(input, output, entry.Length, totalBytes, cancellationToken);
                    extracted.Add(target);
                    progress?.Report(new("正在解压 TAR", (int)Math.Min(99, file.Position * 100 / Math.Max(1, file.Length))));
                }
            }
            finally
            {
                if (!ReferenceEquals(tarStream, file)) await tarStream.DisposeAsync();
            }
        }
        progress?.Report(new ArchiveProgress("解压完成", 100));
        return extracted;
    }

    private static bool IsSharpReaderFormat(string name) => Path.GetExtension(name).ToLowerInvariant() is ".rar" or ".rar4" or ".rar5";

    private static bool IsRawCompressionFormat(string name) => Path.GetExtension(name).ToLowerInvariant() is
        ".gz" or ".bz2" or ".xz" or ".lzip" or ".lz" or ".zst" or ".zstd";

    private static async Task ExtractRawCompressedFileAsync(string source, string root, List<string> extracted,
        IProgress<ArchiveProgress>? progress, CancellationToken cancellationToken)
    {
        await using var file = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize, true);
        string name = Path.GetFileName(source);
        Stream decoded = OpenDecodedStream(file, Path.GetExtension(name).ToLowerInvariant() switch
        {
            ".gz" => "gzip", ".bz2" => "bzip2", ".xz" => "xz", ".zst" or ".zstd" => "zstd", _ => "lzip"
        });
        await using (decoded)
        {
            string target = SafeTarget(root, Path.GetFileNameWithoutExtension(name));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            await using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, BufferSize, true);
            await CopyBoundedAsync(decoded, output, null, 0, cancellationToken);
            extracted.Add(target);
            progress?.Report(new ArchiveProgress("压缩流已写入", 99));
        }
    }

    private static async Task ExtractSevenZipAsync(string source, string root, List<string> extracted,
        IProgress<ArchiveProgress>? progress, CancellationToken cancellationToken, string? password, Func<string, bool>? selection)
    {
        await using var file = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize, true);
        using var archive = await Task.Run(() => ArchiveFactory.Open(file, new ReaderOptions { Password = password }), cancellationToken);
        var entries = archive.Entries.Take(MaxEntries + 1).ToArray();
        if (entries.Length > MaxEntries) throw new IOException("压缩包条目数超过安全限制。");
        if (archive.TotalUncompressSize > MaxExpandedBytes)
            throw new IOException("压缩包解压后会超过 50 GiB 安全限制。");

        long totalBytes = 0;
        int count = 0;
        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            count++;
            if (selection?.Invoke(entry.Key ?? "") == false) continue;
            // Empty 7Z files and directories have no coder stream. SharpCompress reports them as encrypted.
            if (entry.Size > 0 && entry.IsEncrypted && string.IsNullOrEmpty(password)) throw new IOException("此压缩包需要密码，请输入解压密码后重试。");
            if (entry.LinkTarget is not null) throw new IOException("压缩包包含链接，已停止解压。");
            string target = SafeTarget(root, entry.Key ?? string.Empty);
            if (entry.IsDirectory)
            {
                Directory.CreateDirectory(target);
            }
            else
            {
                if (entry.Size < 0 || entry.Size > MaxExpandedBytes || totalBytes > MaxExpandedBytes - entry.Size)
                    throw new IOException("压缩包解压后会超过 50 GiB 安全限制。");
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                await using var input = entry.Size == 0 ? Stream.Null : await Task.Run(() => entry.OpenEntryStream(), cancellationToken);
                await using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, BufferSize, true);
                totalBytes += await CopyBoundedAsync(input, output, entry.Size, totalBytes, cancellationToken);
                if (entry.Size > 0 && !entry.IsComplete) throw new IOException("压缩包条目校验未完成。");
                extracted.Add(target);
            }
            int percent = archive.TotalUncompressSize > 0
                ? (int)Math.Min(99, totalBytes * 100 / archive.TotalUncompressSize)
                : count * 100 / Math.Max(entries.Length, 1);
            progress?.Report(new ArchiveProgress("正在解压 7Z", percent));
        }
    }

    private static async Task ExtractWithSharpReaderAsync(string source, string root, List<string> extracted,
        IProgress<ArchiveProgress>? progress, CancellationToken cancellationToken, string? password, Func<string, bool>? selection)
    {
        await using var file = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize, true);
        using var reader = await Task.Run(() => ReaderFactory.Open(file, new ReaderOptions { Password = password }), cancellationToken);
        long totalBytes = 0;
        int count = 0;
        while (await Task.Run(reader.MoveToNextEntry, cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (++count > MaxEntries) throw new IOException("压缩包条目数超过安全限制。");
            var entry = reader.Entry;
            if (selection?.Invoke(entry.Key ?? "") == false) continue;
            if (entry.IsEncrypted && string.IsNullOrEmpty(password)) throw new IOException("此压缩包需要密码，请输入解压密码后重试。");
            if (entry.LinkTarget is not null)
                throw new IOException("压缩包包含链接，已停止解压。");
            string target = SafeTarget(root, entry.Key ?? string.Empty);
            if (entry.IsDirectory)
            {
                Directory.CreateDirectory(target);
            }
            else
            {
                long? expectedSize = entry.Size >= 0 ? entry.Size : null;
                if (expectedSize > MaxExpandedBytes || expectedSize.HasValue && totalBytes > MaxExpandedBytes - expectedSize.Value)
                    throw new IOException("压缩包解压后会超过 50 GiB 安全限制。");
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                await using var input = await Task.Run(reader.OpenEntryStream, cancellationToken);
                await using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, BufferSize, true);
                totalBytes += await CopyBoundedAsync(input, output, expectedSize, totalBytes, cancellationToken);
                extracted.Add(target);
            }
            int percent = file.Length == 0 ? 0 : (int)Math.Clamp(file.Position * 100 / file.Length, 0, 99);
            progress?.Report(new ArchiveProgress("正在读取压缩包", percent));
        }
    }

    private sealed record FileItem(string FullPath, string EntryName);

    private static List<FileItem> ExpandSources(IEnumerable<string> sources)
    {
        var result = new List<FileItem>();
        var usedNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (string source in sources)
        {
            string baseName = Path.GetFileName(source.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            Add(source, UniqueRootName(baseName, usedNames), result);
        }
        return result;
    }

    private static void Add(string path, string entryName, List<FileItem> result)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new IOException("不压缩符号链接或重解析点。");
        if (Directory.Exists(path))
        {
            result.Add(new FileItem(path, entryName.Replace((char)92, '/') + "/"));
            foreach (string child in Directory.EnumerateFileSystemEntries(path)) Add(child, entryName + "/" + Path.GetFileName(child), result);
        }
        else result.Add(new FileItem(path, entryName.Replace('\\', '/')));
        if (result.Count > MaxEntries) throw new IOException("输入文件数量超过 100000 个。");
    }

    private static string UniqueRootName(string name, HashSet<string> usedNames)
    {
        string candidate = name;
        int index = 2;
        while (!usedNames.Add(candidate))
        {
            string extension = Path.GetExtension(name);
            string stem = extension.Length == 0 ? name : name[..^extension.Length];
            candidate = $"{stem} ({index++}){extension}";
        }
        return candidate;
    }

    private static string SafeTarget(string root, string entryName)
    {
        string normalized = entryName.Replace('\\', '/');
        if (string.IsNullOrWhiteSpace(normalized) || normalized.StartsWith('/') || normalized.Contains(':') ||
            normalized.Split('/').Any(part => part == ".."))
            throw new IOException("压缩包包含不安全的输出路径。");
        normalized = string.Join("/", normalized.Split('/', StringSplitOptions.RemoveEmptyEntries).Where(part => part != "."));
        if (normalized.Length == 0) return root;
        string rootPrefix = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
        string target = Path.GetFullPath(Path.Combine(rootPrefix, normalized.Replace('/', Path.DirectorySeparatorChar)));
        if (!target.StartsWith(rootPrefix, StringComparison.Ordinal) && !target.Equals(root, StringComparison.Ordinal))
            throw new IOException("压缩包输出路径超出目标文件夹。");
        return target;
    }

    private static bool IsInside(string path, string parent)
    {
        string prefix = parent.EndsWith(Path.DirectorySeparatorChar) ? parent : parent + Path.DirectorySeparatorChar;
        return path.StartsWith(prefix, StringComparison.Ordinal);
    }

    internal static async Task<long> CopyBoundedAsync(Stream input, Stream output, long? expectedLength, long alreadyWritten,
        CancellationToken cancellationToken, uint? expectedCrc = null)
    {
        byte[] buffer = new byte[BufferSize];
        long copied = 0;
        uint crc = uint.MaxValue;
        int read;
        while ((read = await input.ReadAsync(buffer.AsMemory(), cancellationToken)) != 0)
        {
            copied = checked(copied + read);
            if (expectedLength.HasValue && copied > expectedLength.Value) throw new InvalidDataException("解压数据超出条目声明长度。");
            if (alreadyWritten > MaxExpandedBytes - copied)
                throw new IOException("解压数据超过安全限制。");
            if (expectedCrc.HasValue) crc = FileChecksums.UpdateCrc(crc, buffer.AsSpan(0, read));
            await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
        }
        if (expectedLength.HasValue && copied != expectedLength.Value) throw new InvalidDataException("压缩包中的文件长度校验失败。");
        if (expectedCrc.HasValue && ~crc != expectedCrc.Value) throw new InvalidDataException("文件 CRC-32 校验失败。");
        return copied;
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}
