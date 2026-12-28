using System.Text;

namespace WushiZip.Core;

public static class ChecksumManifest
{
    private const string Header = "# wushiZIP checksum manifest; algorithm=";
    private const int MaxFiles = 100000, MaxBytes = 32 * 1024 * 1024;
    private static readonly Encoding Utf8 = new UTF8Encoding(false, true);

    public static IEnumerable<string> Files(IEnumerable<string> sources, CancellationToken token)
    {
        var pending = new Stack<string>(sources.Reverse());
        int count = 0;
        while (pending.TryPop(out string? path))
        {
            token.ThrowIfCancellationRequested();
            var attributes = File.GetAttributes(path);
            if (attributes.HasFlag(FileAttributes.ReparsePoint)) throw new IOException("校验范围包含链接：" + path);
            if (!attributes.HasFlag(FileAttributes.Directory))
            {
                if (++count > MaxFiles) throw new IOException("校验文件超过 100000 个。");
                yield return path;
                continue;
            }
            foreach (string child in Directory.EnumerateFileSystemEntries(path))
            {
                token.ThrowIfCancellationRequested();
                if (pending.Count >= MaxFiles) throw new IOException("校验目录过大。");
                pending.Push(child);
            }
        }
    }

    public static async Task<string> CreateAsync(string root, string algorithm, IProgress<ArchiveProgress>? progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        root = Path.GetFullPath(root);
        var id = FileChecksums.AlgorithmId(algorithm);
        string output = Path.Combine(root, "checksums." + id.ToLowerInvariant());
        if (File.Exists(output) || Directory.Exists(output)) throw new IOException("清单已存在，请先移走或重命名：" + output);
        var inputs = Files([root], token).Order(StringComparer.Ordinal).ToArray();
        if (inputs.Length == 0) throw new IOException("文件夹中没有可校验的文件。");
        string temp = Path.Combine(root, ".wushizip-" + Guid.NewGuid().ToString("N"));
        try
        {
            await using (var stream = File.Open(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            await using (var writer = new StreamWriter(stream, Utf8))
            {
                await writer.WriteLineAsync(Header + id);
                for (int i = 0; i < inputs.Length; i++)
                {
                    token.ThrowIfCancellationRequested();
                    var name = Path.GetRelativePath(root, inputs[i]).Replace(Path.DirectorySeparatorChar, '/');
                    if (name.Contains('\\') || name.Any(char.IsControl) || name.TrimEnd() != name)
                        throw new IOException("清单不支持此文件名：" + name);
                    var path = ArchiveService.SafeTarget(root, name);
                    progress?.Report(new($"校验 {i + 1}/{inputs.Length}：{name}", i * 100 / inputs.Length));
                    string digest = await FileChecksums.ComputeAsync(path, id, token);
                    await writer.WriteLineAsync($"{digest} *{name}");
                    if (stream.Position > MaxBytes) throw new IOException("清单超过 32 MiB。");
                }
                await writer.FlushAsync(token);
                if (stream.Length > MaxBytes) throw new IOException("清单超过 32 MiB。");
            }
            token.ThrowIfCancellationRequested();
            File.Move(temp, output);
            return output;
        }
        finally { File.Delete(temp); }
    }

    public sealed record Result(int Passed, IReadOnlyList<string> Errors)
    {
        public override string ToString() => $"通过 {Passed} 项，失败 {Errors.Count} 项。" +
            (Errors.Count == 0 ? "" : "\n" + string.Join("\n", Errors.Take(20)) + (Errors.Count > 20 ? "\n仅列出前 20 项。" : ""));
    }

    public static async Task<Result> VerifyAsync(Stream manifest, string root, string algorithm,
        IProgress<ArchiveProgress>? progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string id = FileChecksums.AlgorithmId(algorithm);
        using var bytes = new MemoryStream();
        var buffer = new byte[65536];
        int read;
        while ((read = await manifest.ReadAsync(buffer, token)) != 0)
        {
            if (bytes.Length + read > MaxBytes) throw new IOException("清单超过 32 MiB。");
            bytes.Write(buffer, 0, read);
        }
        bytes.Position = 0;
        using var reader = new StreamReader(bytes, Utf8, detectEncodingFromByteOrderMarks: false);
        var entries = new List<(string Hash, string Name)>();
        int line = 0;
        while (reader.ReadLine() is string raw)
        {
            token.ThrowIfCancellationRequested();
            if (++line == 1) raw = raw.TrimStart('\uFEFF');
            if (string.IsNullOrWhiteSpace(raw)) continue;
            if (raw.StartsWith(Header, StringComparison.OrdinalIgnoreCase) && !id.Equals(raw[Header.Length..].Trim(), StringComparison.OrdinalIgnoreCase))
                throw new IOException("所选算法与清单不符，请选择：" + raw[Header.Length..].Trim());
            if (raw.StartsWith('#')) continue;
            int split = raw.IndexOfAny([' ', '\t']);
            if (split is < 4 or > 128 || raw.AsSpan(0, split).ContainsAnyExcept("0123456789abcdefABCDEF"))
                throw new IOException($"清单第 {line} 行校验码无效。");
            var name = raw[split..].TrimStart();
            if (name.StartsWith('*')) name = name[1..];
            if (name.Length is 0 or > 4096 || name.Any(char.IsControl)) throw new IOException($"清单第 {line} 行文件名无效。");
            if (entries.Count == MaxFiles) throw new IOException("清单超过 100000 项。");
            entries.Add((raw[..split], name));
        }
        if (entries.Count == 0) throw new IOException("清单中没有可验证的记录。");
        int passed = 0;
        var errors = new List<string>();
        foreach (var (hash, name) in entries)
        {
            token.ThrowIfCancellationRequested();
            int done = passed + errors.Count;
            progress?.Report(new($"验证 {done + 1}/{entries.Count}：{name}", done * 100 / entries.Count));
            try
            {
                var path = ArchiveService.SafeTarget(root, name);
                if (!File.Exists(path)) errors.Add("缺少文件：" + name);
                else if (hash.Equals(await FileChecksums.ComputeAsync(path, id, token), StringComparison.OrdinalIgnoreCase)) passed++;
                else errors.Add("校验不符：" + name);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
            {
                errors.Add(name + "：" + error.Message);
            }
        }
        return new Result(passed, errors);
    }
}
