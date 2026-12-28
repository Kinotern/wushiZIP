using System.IO.Compression;
using System.Security.Cryptography;

namespace WushiZip.Core;

public sealed record PackageOptions(ArchiveKind Kind, CompressionLevel Level = CompressionLevel.Optimal,
    string Password = "", long VolumeSize = 0, int EncVersion = 4, int EncAlgorithm = 0,
    string? Cover = null, Stream? SfxModule = null, SevenMethod Method = SevenMethod.LZMA2,
    string Solid = "Auto", int Threads = 0, int DictionaryMiB = 0, int? Quality = null,
    string Encryption = "AES256", bool EncryptNames = true, ZipMethod ZipCodec = ZipMethod.Deflate, int LpaqLevel = 1,
    string Filter = "Auto", int ZipPasswordCodePage = ZipPasswordEncoding.Default);

public static partial class ArchiveService
{
    public static IReadOnlyList<string> EncAlgorithms => SseContainer.Algorithms;
    public static bool IsVideo(ArchiveKind kind) => kind is ArchiveKind.Mp4 or ArchiveKind.Mp4ZArchiver or ArchiveKind.Apate or ArchiveKind.Mkv;
    public static bool CanEncrypt(ArchiveKind kind) => IsVideo(kind) || kind is ArchiveKind.Enc or ArchiveKind.Zip or ArchiveKind.ZipX or ArchiveKind.SevenZip or ArchiveKind.Sfx;

    public static async Task<IReadOnlyList<string>> CreatePackageAsync(IReadOnlyList<string> inputs, string output,
        PackageOptions options, IProgress<ArchiveProgress>? progress = null, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        var kind = options.Kind;
        token.ThrowIfCancellationRequested();
        if (inputs.Count == 0) throw new IOException("请添加待压缩文件。");
        if (options.VolumeSize != 0 && options.VolumeSize < 1024) throw new IOException("分卷大小至少为 1 KiB。");
        if (kind == ArchiveKind.Sfx && options.VolumeSize != 0) throw new IOException("自解压 EXE 不支持分卷。");
        if (kind == ArchiveKind.Sfx) CompressionRules.ValidateSfx(options.Method.ToString(), options.Filter);
        if (!CanEncrypt(kind) && options.Password.Length > 0) throw new IOException("所选格式不支持加密。");
        if (kind == ArchiveKind.Enc && options.Password.Length == 0) throw new IOException("请设置 ENC 密码。");
        if (IsVideo(kind) || kind is ArchiveKind.Zip or ArchiveKind.ZipX)
            ZipPasswordEncoding.Resolve(options.ZipPasswordCodePage, options.Password);
        else if (options.ZipPasswordCodePage != ZipPasswordEncoding.Default)
            throw new IOException("此格式的密码编码固定。");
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
            if (kind is ArchiveKind.Xz or ArchiveKind.TarXz or ArchiveKind.TarLpaq1)
            {
                string raw = inputs[0];
                if (kind != ArchiveKind.Xz)
                {
                    raw = Path.Combine(work, "payload.tar");
                    await CreatePlainAsync(inputs, raw, ArchiveKind.Tar, new Phase(progress, 0, 25), token);
                    progress = new Phase(progress, 25, 75);
                }
                else if (inputs.Count != 1 || !File.Exists(raw)) throw new IOException("XZ 只支持单个文件。多个文件请选择 TAR.XZ。");
                var job = new SevenJob(progress, token);
                if (kind == ArchiveKind.TarLpaq1) await Task.Run(() => job.Lpaq(raw, package, options.LpaqLevel), token);
                else await Task.Run(() => job.EncodeXz(raw, package, options.Level), token);
            }
            else if (kind is ArchiveKind.SevenZip or ArchiveKind.Sfx or ArchiveKind.ZipX or ArchiveKind.Wim)
            {
                string archive = kind == ArchiveKind.Sfx ? Path.Combine(work, "payload.7z") : package;
                await Task.Run(() => new SevenJob(progress, token).Create(ExpandSources(inputs), archive, options), token);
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
                var inner = new PackageOptions(ArchiveKind.ZipX, options.Level, ZipCodec: options.ZipCodec);
                await Task.Run(() => new SevenJob(new Phase(progress, 0, 45), token).Create(ExpandSources(inputs), zip, inner), token);
                await SseContainer.ProcessAsync(zip, package, options.Password, true, options.EncVersion, options.EncAlgorithm, new Phase(progress, 45, 54), token);
            }
            else if (IsVideo(kind) || kind == ArchiveKind.Zip && (options.Password.Length != 0 || options.ZipCodec != ZipMethod.Deflate))
            {
                if (options.ZipCodec != ZipMethod.Deflate || options.Password.Length != 0)
                    await Task.Run(() => new SevenJob(progress, token).Create(ExpandSources(inputs), zip, options with { Kind = ArchiveKind.ZipX }), token);
                else await CreatePlainAsync(inputs, zip, ArchiveKind.Zip, progress, token, options.Level);
                if (IsVideo(kind)) progress?.Report(new(kind == ArchiveKind.Mkv ? "正在写入 MKV 附件" : "正在写入 MP4 容器", 99));
                if (kind == ArchiveKind.Zip) File.Move(zip, package);
                else if (kind == ArchiveKind.Apate) await MediaContainers.WrapApateAsync(zip, package, options.Cover, token);
                else if (kind == ArchiveKind.Mkv) await Matroska.AttachAsync(zip, package, options.Cover ?? throw new IOException("请选择 MKV 封面。"), token);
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
}
