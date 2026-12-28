namespace WushiZip.Core;

// Stage beside the requested destination so that publication is one same-volume rename.
public static class FileTransfer
{
    public static async Task ExportAsync(string source, string destination, CancellationToken token)
    {
        source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(source));
        destination = Path.GetFullPath(destination);
        string prefix = Path.EndsInDirectorySeparator(source) ? source : source + Path.DirectorySeparatorChar;
        if (destination.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new IOException("输出目录不能位于来源文件夹中。");
        if (File.Exists(destination) || Directory.Exists(destination)) throw new IOException("目标已存在：" + destination);
        await StageAsync(destination, async stage =>
        {
            var pending = new Stack<(string From, string To)>();
            pending.Push((source, stage));
            int count = 0;
            while (pending.TryPop(out var pair))
            {
                token.ThrowIfCancellationRequested();
                if (File.GetAttributes(pair.From).HasFlag(FileAttributes.ReparsePoint)) throw new IOException("不能复制链接。");
                foreach (var item in new DirectoryInfo(pair.From).EnumerateFileSystemInfos())
                {
                    token.ThrowIfCancellationRequested();
                    if (++count > 100000) throw new IOException("文件夹超过 100000 项。");
                    if (item.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new IOException("不能复制链接：" + item.Name);
                    string target = Path.Combine(pair.To, item.Name);
                    if (item is DirectoryInfo)
                    {
                        Directory.CreateDirectory(target);
                        pending.Push((item.FullName, target));
                        continue;
                    }
                    await using var input = File.OpenRead(item.FullName);
                    await using var output = File.Open(target, FileMode.CreateNew, FileAccess.Write);
                    await input.CopyToAsync(output, token).ConfigureAwait(false);
                    if (output.Length != ((FileInfo)item).Length) throw new IOException("复制时文件发生了变化：" + item.Name);
                }
            }
        }, token);
    }

    public static async Task StageAsync(string destination, Func<string, Task> write, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var parent = Path.GetDirectoryName(Path.GetFullPath(destination))!;
        string stage = Path.Combine(parent, ".wushizip-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        try
        {
            await write(stage).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            Directory.Move(stage, destination);
        }
        catch
        {
            if (Directory.Exists(stage)) Directory.Delete(stage, recursive: true);
            throw;
        }
    }
}
