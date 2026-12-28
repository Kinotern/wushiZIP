using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Text;

namespace WushiZip.Core;

public enum SevenMethod { LZMA2, LZMA, PPMd, Copy, BZip2, Deflate, Deflate64, FLZMA2, ZSTD, BROTLI, LZ4, LZ5, LIZARD }

public static partial class ArchiveService
{
    public static IReadOnlyList<string> SevenEncryption { get; } = ["AES256", "XChaCha20", "XChaCha20-Poly1305", "AXP", "AXA", "XAA"];
    private static readonly byte[] SevenMagic = [0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C];
    private static uint Crc(ReadOnlySpan<byte> bytes) => ~FileChecksums.UpdateCrc(uint.MaxValue, bytes);

    public static int LpaqLimit
    {
        get
        {
            long available = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
            if (available <= 0) return 5;
            int limit = 0;
            while (limit < 9 && (3L + (3L << (limit + 1))) * 1048576 <= available / 4) limit++;
            return limit;
        }
    }

    private sealed class SevenJob(IProgress<ArchiveProgress>? progress, CancellationToken token)
    {
        // Keep in sync with native/portable/seven.cpp. One job owns one archive stream and one entry stream.
        private enum Op { Read, Write, SeekIn, SeekOut, Resize, Item, OpenInput, OpenOutput, Progress, CloseOutput }
        private FileStream? input, output;
        private List<FileItem>? sources;
        private readonly List<ArchiveItem> catalog = [];
        private List<string>? results;
        private Func<string, bool>? select;
        private string? root, partial, target;
        private long[] sizes = [];
        private long expected, total, completed;
        private int last = -1;
        private ExceptionDispatchInfo? failure;
        private string format = "7Z";

        public unsafe void Lpaq(string source, string path, int? level)
        {
            if (level < 0 || level > LpaqLimit) throw new IOException($"本机 LPAQ1 内存级别范围：0–{LpaqLimit}。");
            format = "LPAQ1";
            if (level.HasValue) sources = [];
            using var file = File.OpenRead(source);
            input = file;
            total = file.Length;
            using var destination = File.Open(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            output = destination;
            var handle = GCHandle.Alloc(this);
            try
            {
                delegate* unmanaged[Cdecl]<nint, int, int, nint, long, long> callback = &Dispatch;
                token.ThrowIfCancellationRequested();
                int result = PortableNative.wz_lpaq1(GCHandle.ToIntPtr(handle), (nint)callback, level ?? (-1 - LpaqLimit), total);
                failure?.Throw();
                token.ThrowIfCancellationRequested();
                if (result == 2) throw new IOException("LPAQ1 要求内层 TAR 小于 2 GiB。");
                if (result == 3) throw new IOException("此 LPAQ1 的内存需求超过本机限制。");
                if (result != 0) throw new InvalidDataException("LPAQ1 数据不完整或格式无效。");
            }
            finally { handle.Free(); }
        }

        public void EncodeXz(string source, string path, CompressionLevel level)
        {
            format = "XZ";
            sources = [];
            using var file = File.OpenRead(source);
            input = file;
            total = file.Length;
            output = File.Open(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            Run(6, "", [], level: level switch { CompressionLevel.Fastest => 1, CompressionLevel.SmallestSize => 9, _ => 5 });
        }

        public void Create(List<FileItem> files, string path, PackageOptions opt)
        {
            if (!Enum.IsDefined(opt.Method) || !CompressionRules.Filters.Contains(opt.Filter) || !SevenEncryption.Contains(opt.Encryption) || opt.Threads is < 0 or > 64)
                throw new IOException("7Z 编码、加密方式或线程数无效。");
            sources = files;
            if (opt.Kind == ArchiveKind.ZipX) opt = new PackageOptions(ArchiveKind.ZipX, opt.Level, opt.Password,
                ZipCodec: opt.ZipCodec, ZipPasswordCodePage: opt.ZipPasswordCodePage);
            string method = opt.Method.ToString();
            CompressionRules.Validate(method, opt.Quality, opt.DictionaryMiB);
            if (opt.DictionaryMiB > 0)
                method += (opt.Method == SevenMethod.PPMd ? ":mem=" : ":d=") + opt.DictionaryMiB + "m";
            int level = opt.Quality ?? (opt.Level, opt.Method) switch
            {
                (_, SevenMethod.Copy) => 0,
                (CompressionLevel.Fastest, SevenMethod.LIZARD) => 10,
                (CompressionLevel.SmallestSize, SevenMethod.LIZARD) => 29,
                (_, SevenMethod.LIZARD) => 17,
                (CompressionLevel.Fastest, _) => 1,
                (CompressionLevel.SmallestSize, _) => 9,
                _ => 5
            };
            sizes = files.Select(f => f.EntryName.EndsWith('/') ? -1L : new FileInfo(f.FullPath).Length).ToArray();
            var modified = files.Select(f => File.GetLastWriteTimeUtc(f.FullPath)).ToArray();
            total = sizes.Where(n => n > 0).Sum();
            string solid = CompressionRules.SolidArgument(opt.Solid, total)?[4..] ?? "";
            byte[] names = Encoding.UTF8.GetBytes(string.Concat(files.Select(f => f.EntryName.TrimEnd('/') + "\0")));
            if (opt.Kind == ArchiveKind.ZipX)
            {
                if (!Enum.IsDefined(opt.ZipCodec)) throw new IOException("无效的 ZIPX 编码。");
                format = "ZIPX";
                method = opt.ZipCodec.ToString();
            }
            output = File.Open(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            if (opt.Kind == ArchiveKind.Wim) format = "WIM";
            int mode = opt.Kind switch { ArchiveKind.Wim => 9, ArchiveKind.ZipX => 5, _ => 2 };
            Run(mode, opt.Password, names, method, level, solid, opt.Threads == 0 ? Math.Clamp(Environment.ProcessorCount, 1, 2) : opt.Threads,
                opt.Encryption, opt.EncryptNames, opt.Filter, opt.ZipPasswordCodePage);
            for (int i = 0; i < files.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                FileSystemInfo file = sizes[i] < 0 ? new DirectoryInfo(files[i].FullPath) : new FileInfo(files[i].FullPath);
                if (!file.Exists || (file.Attributes & FileAttributes.ReparsePoint) != 0 || file.LastWriteTimeUtc != modified[i] ||
                    (file is FileInfo data && data.Length != sizes[i])) throw new IOException("压缩期间输入文件发生变化，请重试。");
            }
        }

        public List<ArchiveItem> Open(string path, string? password, string? destination = null,
            List<string>? extracted = null, Func<string, bool>? selection = null, int zipPage = ZipPasswordEncoding.Default)
        {
            root = destination;
            results = extracted;
            select = selection;
            input = File.OpenRead(path);
            format = Path.GetExtension(path).TrimStart('.').ToUpperInvariant();
            string? reader = ExtraReader(path);
            int mode = reader != null ? 10 : IsZipContainer(path) ? 3 : format is "WIM" or "ESD" ? 7 : 0;
            Run(mode + (root == null ? 0 : 1), mode >= 7 ? "" : password ?? "", [], reader ?? "", zipPage: zipPage);
            return catalog;
        }

        private unsafe void Run(int mode, string password, byte[] names, string method = "", int level = 0,
            string solid = "", int threads = 1, string encryption = "", bool encryptNames = false, string filter = "Auto",
            int zipPage = ZipPasswordEncoding.Default)
        {
            var handle = GCHandle.Alloc(this);
            byte[] encoded = [];
            try
            {
                token.ThrowIfCancellationRequested();
                if (mode is 3 or 4 or 5)
                {
                    encoded = ZipPasswordEncoding.Resolve(zipPage, password).GetBytes(password);
                    password = "";
                }
                if (password.Contains('\0')) throw new IOException("密码不能包含空字符。");
                delegate* unmanaged[Cdecl]<nint, int, int, nint, long, long> callback = &Dispatch;
                int result = PortableNative.wz_seven(GCHandle.ToIntPtr(handle), (nint)callback, mode, password,
                    sources?.Count ?? MaxEntries, names, sizes, method, level, solid, threads, encryption, encryptNames ? 1 : 0,
                    filter == "Auto" ? "" : filter, encoded, encoded.Length);
                failure?.Throw();
                token.ThrowIfCancellationRequested();
                if (result == unchecked((int)0x80070005)) throw new IOException($"此 {format} 需要密码。");
                if (result != 0 || partial != null) throw new IOException(sources != null
                    ? $"{format} 创建失败，请检查编码参数（{result:X8}）。" : $"{format} 读取失败，请检查密码和文件完整性（{result:X8}）。");
            }
            finally
            {
                System.Security.Cryptography.CryptographicOperations.ZeroMemory(encoded);
                handle.Free();
                try { input?.Dispose(); output?.Dispose(); }
                finally { if (partial != null) TryDelete(partial); }
            }
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        private static long Dispatch(nint state, int op, int arg, nint data, long n)
        {
            var job = (SevenJob)GCHandle.FromIntPtr(state).Target!;
            lock (job)
            {
                if (job.failure != null) return -1;
                try { return job.Transfer((Op)op, arg, data, n); }
                catch (Exception e) { job.failure = ExceptionDispatchInfo.Capture(e); return -1; }
            }
        }

        private void Advance(long n)
        {
            completed += n;
            int next = total == 0 ? 0 : (int)Math.Min(99, completed * 99 / total);
            if (next == last) return;
            last = next;
            progress?.Report(new((sources != null ? "正在创建 " : "正在解压 ") + format, next));
        }

        private unsafe long Transfer(Op op, int arg, nint data, long n)
        {
            token.ThrowIfCancellationRequested();
            switch (op)
            {
                case Op.Read:
                    int count = input!.Read(new Span<byte>((void*)data, checked((int)n)));
                    if (sources != null || format == "LPAQ1") Advance(count);
                    return count;
                case Op.Write:
                    if (root != null && n > expected - output!.Position) throw new IOException($"{format} 条目长度异常。");
                    output!.Write(new ReadOnlySpan<byte>((void*)data, checked((int)n)));
                    if (root != null) Advance(n);
                    return n;
                case Op.SeekIn: return input!.Seek(n, (SeekOrigin)arg);
                case Op.SeekOut:
                    long position = output!.Seek(n, (SeekOrigin)arg);
                    if (root != null && position > expected) throw new IOException($"{format} 条目偏移异常。");
                    return position;
                case Op.Resize:
                    if (root != null && n > expected) throw new IOException($"{format} 条目大小异常。");
                    output!.SetLength(n);
                    return 0;
                case Op.Item:
                    string name = NormalizeEntry(Marshal.PtrToStringUTF8(data)!);
                    bool directory = (arg & 1) != 0;
                    if (name.Length == 0) throw new IOException($"{format} 条目缺少有效路径。");
                    catalog.Add(new(name, directory, directory ? null : n, (arg & 2) != 0));
                    if (root == null || select?.Invoke(name) == false) return 0;
                    if ((arg & 4) != 0) throw new IOException($"{format} 包含链接，已停止解压。");
                    if (n < 0 || total > MaxExpandedBytes - n) throw new IOException($"{format} 解压后会超过 50 GiB 安全限制。");
                    total += n;
                    return 1;
                case Op.OpenInput:
                    input?.Dispose();
                    input = File.OpenRead(sources![arg].FullPath);
                    if (input.Length != sizes[arg]) throw new IOException("压缩期间输入文件大小发生变化。");
                    return 1;
                case Op.OpenOutput:
                    var item = catalog[arg];
                    target = SafeTarget(root!, item.Path);
                    if (item.Directory) { Directory.CreateDirectory(target); return 0; }
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    expected = item.Size!.Value;
                    string temp = Path.Combine(Path.GetDirectoryName(target)!, ".wz-" + Guid.NewGuid().ToString("N"));
                    output = File.Open(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    partial = temp;
                    return 1;
                case Op.CloseOutput:
                    if (partial == null) return 0;
                    if (output!.Length != expected) throw new IOException($"{format} 条目长度校验失败。");
                    output.Dispose();
                    output = null;
                    File.Move(partial, target!);
                    partial = null;
                    results!.Add(target!);
                    return 0;
                case Op.Progress: return 0;
                default: throw new InvalidOperationException();
            }
        }
    }
}
