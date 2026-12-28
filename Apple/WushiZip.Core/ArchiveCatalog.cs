using System.Formats.Tar;
using System.IO.Compression;
using SharpCompress.Archives;
using SharpCompress.Compressors.BZip2;
using SharpCompress.Compressors.LZMA;
using SharpCompress.Compressors.Xz;
using SharpCompress.Readers;

namespace WushiZip.Core;

public sealed record ArchiveItem(string Path, bool Directory, long? Size, bool Encrypted);

public static partial class ArchiveService
{
    public static string NormalizeEntry(string name)
    {
        string path = name.Replace('\\', '/');
        string[] parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (path.StartsWith('/') || path.Contains(':') || path.Contains('\0') || parts.Contains(".."))
            throw new IOException("压缩包包含不安全的路径。");
        return string.Join('/', parts.Where(part => part != "."));
    }

    public static Task<IReadOnlyList<ArchiveItem>> ListAsync(string source, string? password,
        CancellationToken cancellationToken = default) => Task.Run<IReadOnlyList<ArchiveItem>>(async () =>
    {
        if (Wrapped(source))
        {
            using var work = new Scratch();
            string payload = await UnwrapAsync(source, work.Folder, password, null, cancellationToken);
            return await ListAsync(payload, password, cancellationToken);
        }
        var entries = new List<ArchiveItem>();
        void Add(string name, bool directory, long? size, bool encrypted = false)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (entries.Count >= MaxEntries) throw new IOException("压缩包条目数超过安全限制。");
            string path = NormalizeEntry(name);
            if (path.Length != 0) entries.Add(new(path, directory, directory ? null : size, encrypted));
        }
        string name = Path.GetFileName(source).ToLowerInvariant();
        if (NativeReader(name) || name.EndsWith(".zipx"))
            return new SevenJob(null, cancellationToken).Open(source, name.EndsWith(".7z") ? password : null);
        using var file = File.OpenRead(source);
        if (IsZipContainer(name))
        {
            using var zip = new ZipArchive(file, ZipArchiveMode.Read);
            foreach (var entry in zip.Entries)
                Add(entry.FullName, entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'), entry.Length, entry.IsEncrypted);
        }
        else if (TarCompression(name) is string format)
        {
            using var decoded = OpenDecodedStream(file, format);
            using var reader = new TarReader(decoded, leaveOpen: true);
            while (reader.GetNextEntry(copyData: false) is { } entry)
                Add(entry.Name, entry.EntryType == TarEntryType.Directory, entry.Length);
        }
        else if (IsRawCompressionFormat(name))
            Add(Path.GetFileNameWithoutExtension(Path.GetFileName(source)), false, null);
        else
        {
            using var archive = ArchiveFactory.Open(file, new ReaderOptions { Password = password });
            foreach (var entry in archive.Entries)
                Add(entry.Key ?? "", entry.IsDirectory, entry.Size >= 0 ? entry.Size : null,
                    (!name.EndsWith(".7z") || entry.Size > 0) && entry.IsEncrypted);
        }
        return entries;
    }, cancellationToken);

    private static string? TarCompression(string name) => name switch
    {
        _ when name.EndsWith(".tar.gz") || name.EndsWith(".tgz") => "gzip",
        _ when name.EndsWith(".tar.bz2") || name.EndsWith(".tbz") || name.EndsWith(".tbz2") => "bzip2",
        _ when name.EndsWith(".tar.xz") || name.EndsWith(".txz") => "xz",
        _ when name.EndsWith(".tar.lz") || name.EndsWith(".tar.lzip") || name.EndsWith(".tlz") => "lzip",
        _ when name.EndsWith(".tar.zst") || name.EndsWith(".tar.zstd") || name.EndsWith(".tzst") => "zstd",
        _ when name.EndsWith(".tar") => "tar",
        _ when name.EndsWith(".tar.br") => "brotli",
        _ when name.EndsWith(".tar.lz4") => "lz4",
        _ when name.EndsWith(".tar.lz5") => "lz5",
        _ when name.EndsWith(".tar.liz") => "lizard",
        _ => null
    };

    private static Stream OpenDecodedStream(FileStream file, string format) => format switch
    {
        "gzip" => new GZipStream(file, CompressionMode.Decompress, leaveOpen: true),
        "brotli" => new BrotliStream(file, CompressionMode.Decompress, true),
        "lz4" => new PortableNative.FrameStream(file, 4),
        "lz5" => new PortableNative.FrameStream(file, 5),
        "lizard" => new PortableNative.FrameStream(file, 6),
        "bzip2" => new BZip2Stream(file, SharpCompress.Compressors.CompressionMode.Decompress, true),
        "zstd" => new ZstdSharp.DecompressionStream(file),
        "xz" => new XZStream(file),
        "lzip" => new LZipStream(file, SharpCompress.Compressors.CompressionMode.Decompress),
        _ => file
    };
}
