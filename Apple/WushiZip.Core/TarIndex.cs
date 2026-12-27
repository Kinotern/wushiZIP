using System.Formats.Tar;

namespace WushiZip.Core;

public static partial class ArchiveService
{
    // One index per private browse copy. Never use offsets for a decoded TAR stream.
    public sealed class TarIndex
    {
        private readonly string source;
        private readonly long size;
        private readonly DateTime modified;
        private readonly List<(ArchiveItem Item, long Offset)> entries = [];
        public IReadOnlyList<ArchiveItem> Items => entries.Select(e => e.Item).ToArray();

        private TarIndex(string path, CancellationToken token)
        {
            source = path;
            using var input = File.OpenRead(path);
            size = input.Length;
            modified = File.GetLastWriteTimeUtc(path);
            using var reader = new TarReader(input);
            while (reader.GetNextEntry(copyData: false) is { } entry)
            {
                token.ThrowIfCancellationRequested();
                if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile or TarEntryType.Directory))
                    throw new IOException("TAR 包含链接或特殊文件，不能建立普通文件索引。");
                bool directory = entry.EntryType == TarEntryType.Directory;
                var name = NormalizeEntry(entry.Name);
                if (name.Length == 0 && directory) continue;
                if (name.Length == 0 || entries.Count >= MaxEntries || entry.Length < 0 ||
                    (entry.Length > 0 && (entry.DataOffset < 0 || entry.DataOffset > size - entry.Length)))
                    throw new InvalidDataException("TAR 目录或文件长度异常。");
                entries.Add((new(name, directory, directory ? null : entry.Length, false), entry.DataOffset));
            }
        }

        public static Task<TarIndex> OpenAsync(string path, CancellationToken token) => Task.Run(() => new TarIndex(path, token), token);

        public async Task<IReadOnlyList<string>> ExportAsync(string root, Func<string, bool> selection,
            IProgress<ArchiveProgress>? progress, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            await using var input = File.OpenRead(source);
            if (input.Length != size || File.GetLastWriteTimeUtc(source) != modified)
                throw new IOException("TAR 已更改，请重新浏览。");
            var chosen = entries.Where(e => selection(e.Item.Path)).ToArray();
            var files = new List<string>();
            long total = 0;
            byte[] buffer = new byte[262144];
            for (int i = 0; i < chosen.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                var (item, offset) = chosen[i];
                string target = SafeTarget(root, item.Path);
                if (item.Directory) { Directory.CreateDirectory(target); continue; }
                long length = item.Size!.Value;
                if (length > MaxExpandedBytes - total) throw new IOException("所选内容超过 50 GiB。");
                total += length;
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                if (length != 0) input.Position = offset;
                await using var output = File.Open(target, FileMode.CreateNew, FileAccess.Write);
                for (long left = length; left > 0;)
                {
                    int count = (int)Math.Min(buffer.Length, left);
                    await input.ReadExactlyAsync(buffer.AsMemory(0, count), token);
                    await output.WriteAsync(buffer.AsMemory(0, count), token);
                    left -= count;
                }
                files.Add(target);
                progress?.Report(new("正在导出：" + item.Path, (i + 1) * 100 / chosen.Length));
            }
            return files;
        }
    }
}
