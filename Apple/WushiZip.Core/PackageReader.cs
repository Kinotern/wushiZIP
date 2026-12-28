using System.Buffers.Binary;
using System.Text.RegularExpressions;

namespace WushiZip.Core;

public static partial class ArchiveService
{
    public sealed record InputGroup(string Name, string[] Paths, string? Error = null)
    {
        public string? ResolvePassword(IReadOnlyDictionary<string, string> passwords, string? enc, string? fallback)
        {
            if (Error != null) throw new IOException(Error);
            var keys = Paths.Where(passwords.ContainsKey).Select(path => passwords[path]).Distinct().Take(2).ToArray();
            if (keys.Length > 1) throw new IOException("同一组分卷设置了不同密码，请统一后再试。");
            if (keys.Length == 1) return keys[0];
            return Name.EndsWith(".enc", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(enc) ? enc : fallback;
        }
    }

    // Scan once per authorized folder; never mix similarly named volumes from other directories.
    public static string[] IncludeSiblingVolumes(IEnumerable<string> paths, CancellationToken token)
    {
        var result = new HashSet<string>(paths.Select(Path.GetFullPath), StringComparer.Ordinal);
        var requests = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        static string? Stem(string path)
        {
            var ext = Path.GetExtension(path);
            if (ext.Length < 4 || ext.AsSpan(1).ContainsAnyExceptInRange('0', '9')) return null;
            return Path.GetFileNameWithoutExtension(path);
        }
        foreach (var file in result)
        {
            token.ThrowIfCancellationRequested();
            if (Stem(file) is not string name || !File.Exists(file)) continue;
            var parent = Path.GetDirectoryName(file)!;
            if (!requests.TryGetValue(parent, out var names)) requests[parent] = names = new(StringComparer.Ordinal);
            names.Add(name);
        }
        foreach (var (parent, names) in requests)
        foreach (var file in Directory.EnumerateFiles(parent))
        {
            token.ThrowIfCancellationRequested();
            if (Stem(file) is not string name || !names.Contains(name) || File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint)) continue;
            if (result.Add(file) && result.Count > 100000) throw new IOException("分卷数量超过 100000。");
        }
        return result.ToArray();
    }

    public static IReadOnlyList<InputGroup> GroupInputs(IEnumerable<string> paths)
    {
        var result = new List<InputGroup>();
        var groups = new Dictionary<string, List<(int Number, string Path)>>(OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);
        foreach (string path in paths)
        {
            string name = Path.GetFileName(path);
            var match = Regex.Match(name, @"^(.+)\.([0-9]{3,})$");
            if (!match.Success) { result.Add(new(name, [path])); continue; }
            string stem = match.Groups[1].Value;
            if (!groups.TryGetValue(stem, out var group)) groups.Add(stem, group = []);
            int.TryParse(match.Groups[2].Value, out int index);
            group.Add((index, path));
        }
        foreach (var (name, group) in groups)
        {
            group.Sort((a,b) => a.Number.CompareTo(b.Number));
            string? error = null;
            if (name is "." or ".." || name.Contains(':') || name.Contains('\\')) error = "分卷文件名无效。";
            for (int i = 0; i < group.Count && error == null; i++)
            {
                if (group[i].Number < i + 1) error = "分卷重复或编号无效：" + Path.GetFileName(group[i].Path);
                if (group[i].Number > i + 1) error = $"缺少分卷 {name}.{i + 1:D3}，请一次选齐所有分卷。";
            }
            result.Add(new(name, group.Select(x => x.Path).ToArray(), error));
        }
        return result;
    }

    public static async Task<string> JoinGroupAsync(InputGroup group, string work, CancellationToken token)
    {
        if (group.Error != null) throw new IOException(group.Error);
        if (group.Paths.Length == 1 && Path.GetFileName(group.Paths[0]) == group.Name) return group.Paths[0];
        if (group.Name != Path.GetFileName(group.Name) || group.Name is "." or "..") throw new IOException("分卷文件名无效。");
        string target = Path.Combine(work, group.Name);
        await using var output = File.Open(target, FileMode.CreateNew, FileAccess.Write);
        foreach (var part in group.Paths)
        {
            token.ThrowIfCancellationRequested();
            await using var input = File.OpenRead(part);
            await input.CopyToAsync(output, token);
        }
        return target;
    }

    public static async Task<IReadOnlyList<string>> ExtractGroupAsync(InputGroup group, string destination,
        IProgress<ArchiveProgress>? progress, CancellationToken token, string? password, int zipPasswordCodePage = ZipPasswordEncoding.Default)
    {
        using var work = new Scratch();
        string source = await JoinGroupAsync(group, work.Folder, token);
        return await ExtractAsync(source, destination, progress, token, password, zipPasswordCodePage: zipPasswordCodePage);
    }

    private sealed class Scratch : IDisposable
    {
        internal readonly string Folder = Directory.CreateTempSubdirectory("wushizip-").FullName;
        public void Dispose() => Directory.Delete(Folder, true);
    }

    private static bool Wrapped(string path) => Path.GetExtension(path).ToLowerInvariant() is ".enc" or ".mp4" or ".exe" or ".lpaq1" or ".mkv";

    private static async Task<string> UnwrapAsync(string source, string folder, string? password,
        IProgress<ArchiveProgress>? progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string zip = Path.Combine(folder, "payload.zip");
        switch (Path.GetExtension(source).ToLowerInvariant())
        {
            case ".lpaq1":
                string tar = Path.Combine(folder, "payload.tar");
                await Task.Run(() => new SevenJob(progress, token).Lpaq(source, tar, null), token);
                return tar;
            case ".enc":
                await SseContainer.ProcessAsync(source, zip, password ?? "", false, 0, 0, progress, token);
                return zip;
            case ".exe":
                string seven = Path.Combine(folder, "payload.7z");
                await ReadSfxAsync(source, seven, token);
                return seven;
            case ".mkv":
                await Matroska.ReadZipAsync(source, zip, token);
                return zip;
            case ".mp4":
                if (ApateDecoder.TryInspect(source, out var info) && info!.IsArchive && info.Extension is "zip" or "7z" or "rar" or "enc")
                {
                    string payload = Path.Combine(folder, "payload." + info.Extension);
                    await ApateDecoder.RestoreAsync(source, payload, info, token);
                    return payload;
                }
                await MediaContainers.ReadMp4ZipAsync(source, zip, token);
                return zip;
            default: throw new NotSupportedException();
        }
    }

    private static async Task ReadSfxAsync(string source, string archive, CancellationToken token)
    {
        await using var file = File.OpenRead(source);
        byte[] prefix = new byte[(int)Math.Min(file.Length, 16 * 1024 * 1024)];
        await file.ReadExactlyAsync(prefix, token);
        if (prefix.AsSpan().StartsWith("MZ"u8))
        {
            for (int i = 2; i <= prefix.Length - 32; i++)
            {
                if (prefix[i] != SevenMagic[0] || !prefix.AsSpan(i).StartsWith(SevenMagic)) continue;
                if (Crc(prefix.AsSpan(i + 12, 20)) != BinaryPrimitives.ReadUInt32LittleEndian(prefix.AsSpan(i + 8))) continue;
                file.Position = i;
                await using var output = File.Open(archive, FileMode.CreateNew, FileAccess.Write);
                await file.CopyToAsync(output, token);
                return;
            }
        }
        throw new IOException("未找到有效的 7Z 自解压数据。");
    }
}
