using System.IO.Compression;
using System.Security.Cryptography;
using ICSharpCode.SharpZipLib.Zip;

namespace WushiZip.Core;

public sealed record PackageOptions(ArchiveKind Kind, CompressionLevel Level = CompressionLevel.Optimal,
    string Password = "", long VolumeSize = 0, int EncVersion = 4, int EncAlgorithm = 0,
    string? Cover = null, Stream? SfxModule = null);

public static partial class ArchiveService
{
    public static IReadOnlyList<string> EncAlgorithms => SseContainer.Algorithms;
    public static bool IsVideo(ArchiveKind kind) => kind is ArchiveKind.Mp4 or ArchiveKind.Mp4ZArchiver or ArchiveKind.Apate;
    public static bool CanEncrypt(ArchiveKind kind) => IsVideo(kind) || kind is ArchiveKind.Enc or ArchiveKind.Zip or ArchiveKind.SevenZip or ArchiveKind.Sfx;

    public static async Task<IReadOnlyList<string>> CreatePackageAsync(IReadOnlyList<string> inputs, string output,
        PackageOptions options, IProgress<ArchiveProgress>? progress = null, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        var kind = options.Kind;
        token.ThrowIfCancellationRequested();
        if (inputs.Count == 0) throw new IOException("请添加待压缩文件。");
        if (options.VolumeSize != 0 && options.VolumeSize < 1024) throw new IOException("分卷大小至少为 1 KiB。");
        if (kind == ArchiveKind.Sfx && options.VolumeSize != 0) throw new IOException("自解压 EXE 不支持分卷。");
        if (!CanEncrypt(kind) && options.Password.Length > 0) throw new IOException("所选格式不支持加密。");
        if (kind == ArchiveKind.Enc && options.Password.Length == 0) throw new IOException("请设置 ENC 密码。");
        output = Path.GetFullPath(output);
        if (options.VolumeSize == 0 && (File.Exists(output) || Directory.Exists(output))) throw new IOException("输出文件已存在。");
        inputs = inputs.Select(Path.GetFullPath).Distinct(StringComparer.Ordinal).ToArray();
        foreach (string source in inputs)
            if (Directory.Exists(source) && IsInside(output, source)) throw new IOException("输出文件不能位于待压缩的文件夹中。");
        string parent = Path.GetDirectoryName(output)!;
        Directory.CreateDirectory(parent);
        string work = Path.Combine(parent, ".work-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            string package = Path.Combine(work, "result" + Extension(kind));
            string zip = Path.Combine(work, "payload.zip");
            if (kind is ArchiveKind.SevenZip or ArchiveKind.Sfx)
            {
                int dict = options.Level switch { CompressionLevel.Fastest => 1, CompressionLevel.SmallestSize => 8, _ => 4 };
                string archive = kind == ArchiveKind.Sfx ? Path.Combine(work, "payload.7z") : package;
                await WriteSevenAsync(ExpandSources(inputs), archive, dict << 20, options.Password, progress, token);
                if (kind == ArchiveKind.Sfx)
                {
                    var stub = options.SfxModule ?? throw new IOException("缺少 7-Zip 自解压模块。");
                    await using var target = File.Open(package, FileMode.CreateNew, FileAccess.Write);
                    using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    byte[] buffer = new byte[65536];
                    int n;
                    while ((n = await stub.ReadAsync(buffer, token)) > 0)
                    {
                        digest.AppendData(buffer, 0, n);
                        await target.WriteAsync(buffer.AsMemory(0,n), token);
                    }
                    if (Convert.ToHexStringLower(digest.GetHashAndReset()) != "711c41754b12e60d8e9dcf403c3d747173a07493abafffe97e60d99dc598fbba")
                        throw new InvalidDataException("7-Zip 自解压模块校验失败。");
                    await using var payload = File.OpenRead(archive);
                    await payload.CopyToAsync(target, token);
                }
            }
            else if (kind == ArchiveKind.Enc)
            {
                await CreatePlainAsync(inputs, zip, ArchiveKind.Zip, new Phase(progress, 0, 45), token, options.Level);
                await SseContainer.ProcessAsync(zip, package, options.Password, true, options.EncVersion, options.EncAlgorithm, new Phase(progress, 45, 54), token);
            }
            else if (IsVideo(kind) || kind == ArchiveKind.Zip && options.Password.Length != 0)
            {
                if (options.Password.Length == 0) await CreatePlainAsync(inputs, zip, ArchiveKind.Zip, progress, token, options.Level);
                else await WriteAesZipAsync(ExpandSources(inputs), zip, options, progress, token);
                if (IsVideo(kind)) progress?.Report(new("正在写入 MP4 容器", 99));
                if (kind == ArchiveKind.Zip) File.Move(zip, package);
                else if (kind == ArchiveKind.Apate) await MediaContainers.WrapApateAsync(zip, package, options.Cover, token);
                else await MediaContainers.Mp4Async(zip, package, options.Cover ?? throw new IOException("请选择 MP4 封面。"), kind == ArchiveKind.Mp4ZArchiver, token);
            }
            else await CreatePlainAsync(inputs, package, kind, progress, token, options.Level);
            token.ThrowIfCancellationRequested();
            if (options.VolumeSize != 0) progress?.Report(new("正在生成分卷", 99));
            var result = await ArchiveParts.PublishAsync(package, output, options.VolumeSize, token);
            progress?.Report(new("压缩完成", 100));
            return result;
        }
        finally { Directory.Delete(work, true); }
    }

    private sealed class Phase(IProgress<ArchiveProgress>? progress, int start, int range) : IProgress<ArchiveProgress>
    {
        public void Report(ArchiveProgress value) => progress?.Report(value with { Percent = start + value.Percent * range / 100 });
    }

    private static async Task WriteAesZipAsync(List<FileItem> items, string zip, PackageOptions options,
        IProgress<ArchiveProgress>? progress, CancellationToken token)
    {
        await using var output = File.Open(zip, FileMode.CreateNew, FileAccess.Write);
        using var writer = new ZipOutputStream(output) { IsStreamOwner = false, Password = options.Password };
        writer.SetLevel(options.Level switch { CompressionLevel.Fastest => 1, CompressionLevel.SmallestSize => 9, _ => 6 });
        for (int i = 0; i < items.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var item = items[i];
            bool directory = item.EntryName.EndsWith('/');
            var entry = new ZipEntry(item.EntryName) { IsUnicodeText = true, AESKeySize = directory ? 0 : 256 };
            await writer.PutNextEntryAsync(entry, token);
            if (!directory)
            {
                await using var input = File.OpenRead(item.FullPath);
                await input.CopyToAsync(writer, token);
            }
            await writer.CloseEntryAsync(token);
            progress?.Report(new("ZIP AES-256 加密", (i + 1) * 99 / items.Count));
        }
        await writer.FinishAsync(token);
    }
}
