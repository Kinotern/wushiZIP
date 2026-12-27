using System.IO.Compression;
using System.Text;
using WushiZip.Core;

static void Check(bool value, string scenario)
{
    if (!value) throw new Exception(scenario);
    Console.WriteLine("PASS " + scenario);
}

static async Task Expect<T>(Func<Task> action) where T : Exception
{
    try { await action(); }
    catch (T) { return; }
    throw new Exception("Expected " + typeof(T).Name);
}

static byte[] MakeZip(params (string Path, string Data)[] entries)
{
    using var bytes = new MemoryStream();
    using (var zip = new ZipArchive(bytes, ZipArchiveMode.Create, leaveOpen: true))
        foreach (var (path, data) in entries)
        {
            using var output = zip.CreateEntry(path, CompressionLevel.NoCompression).Open();
            output.Write(Encoding.UTF8.GetBytes(data));
        }
    return bytes.ToArray();
}

string root = Directory.CreateTempSubdirectory("wushizip-apple-").FullName;
try
{
    if (args is ["--enc", string folder])
    {
        string zip = Path.Combine(folder, "input.zip");
        for (int version = 3; version <= 4; version++)
        for (int code = 0; code < SseContainer.Algorithms.Length; code++)
        {
            string suffix = $"{version}-{code}";
            string decoded = Path.Combine(root, suffix + ".zip");
            string fixture = Path.Combine(folder, "android-" + suffix + ".enc");
            await SseContainer.ProcessAsync(fixture, decoded, "测试テスト42", false, 0, 0, null, default);
            Check(File.ReadAllBytes(decoded).SequenceEqual(File.ReadAllBytes(zip)), "Android ENC " + suffix);
            string apple = Path.Combine(folder, "apple-" + suffix + ".enc");
            string temporary = Path.Combine(root, suffix + ".enc");
            await SseContainer.ProcessAsync(zip, temporary, "测试テスト42", true, version, code, null, default);
            File.Copy(temporary, apple, overwrite: true);
        }
        return;
    }
    using var sample = new MemoryStream("123456789"u8.ToArray());
    Check(await FileChecksums.ComputeAsync(sample, "CRC-32") == "cbf43926" && sample.CanRead, "stream CRC32 and ownership");
    sample.Position = 0;
    Check(await FileChecksums.ComputeAsync(sample, "SHA-256") == "15e2b0d3c33891ebb0f1ef609ec419420c20e320ce94c65fbc8c3312448eb225", "stream SHA256");
    byte[] bytes = MakeZip(("文档/第一.txt", "first"), ("文档/sub/second.txt", "corrupt-me"), ("文档/sub/third.txt", "third"), ("文档2/other", "other"));
    string source = Path.Combine(root, "例.zip");
    File.WriteAllBytes(source, bytes);
    var browser = new ArchiveBrowser(await ArchiveService.ListAsync(source, null));
    Check(browser.Rows.Count == 2 && browser.Rows.All(row => row.Directory), "implicit folders");
    browser.Select("文档", true);
    browser.Navigate("文档/sub");
    browser.Select("文档/sub/second.txt", false);
    var selection = browser.CaptureSelection();
    browser.Select("", false);
    var files = await ArchiveService.ExtractAsync(source, Path.Combine(root, "selection"), selection: selection);
    Check(files.Select(File.ReadAllText).SequenceEqual(["first", "third"]), "directory selection, nested exclusion and prefix collision");

    string jobs = Path.Combine(root, "jobs");
    using var stream = new MemoryStream(bytes);
    var job = await ZipJobs.CreateAsync(stream, "例.zip", jobs, default);
    using var pause = new CancellationTokenSource();
    await Expect<OperationCanceledException>(() => ZipJobs.RunAsync(job, new StopOnProgress(pause), pause.Token));
    string first = Path.Combine(job.Output, "文档", "第一.txt");
    Check(File.ReadAllText(first) == "first" && ZipJobs.Pending(jobs).Single() == job, "pause after committed file");
    File.WriteAllText(first, "wrong");
    var complete = await ZipJobs.RunAsync(ZipJobs.Pending(jobs).Single(), null, default);
    Check(complete.Count == 4 && File.ReadAllText(first) == "first" && !File.Exists(job.Source) && !ZipJobs.Pending(jobs).Any(), "resume replaces same-length bad content and releases snapshot");
    using var unsafeZip = new MemoryStream(MakeZip(("../outside", "bad")));
    await Expect<IOException>(() => ZipJobs.CreateAsync(unsafeZip, "bad.zip", jobs, default));
    using var conflict = new MemoryStream(MakeZip(("abc", "file"), ("abc/def", "child")));
    await Expect<IOException>(() => ZipJobs.CreateAsync(conflict, "bad.zip", jobs, default));
    Check(Directory.GetDirectories(jobs).Length == 1, "unsafe path and file/directory collision rejected without orphaned jobs");

    var brokenBytes = bytes.ToArray();
    brokenBytes[brokenBytes.AsSpan().IndexOf("corrupt-me"u8)] ^= 1;
    string recovery = Path.Combine(root, "recovery");
    using var damaged = new MemoryStream(brokenBytes, writable: false);
    var result = await ZipJobs.RecoverAsync(damaged, recovery, null, default);
    Check(result.Files.Select(File.ReadAllText).SequenceEqual(["first", "third", "other"]) && result.Skipped.Single() == "文档/sub/second.txt", "recover only verified files after CRC failure");
    using var cancel = new CancellationTokenSource();
    damaged.Position = 0;
    await Expect<OperationCanceledException>(() => ZipJobs.RecoverAsync(damaged, recovery, new StopOnProgress(cancel), cancel.Token));
    Check(Directory.GetDirectories(recovery).Length == 1 && Directory.GetFiles(recovery, "*", SearchOption.AllDirectories).Length == 3 && result.Files.All(File.Exists), "cancel removes only the new recovery output");
    Check(File.ReadAllBytes(source).SequenceEqual(bytes), "original archive unchanged");

    string cache = Path.Combine(root, "cache");
    string release = Path.Combine(root, "released");
    using var original = File.OpenRead(source);
    using var copy = await ImportedFile.CopyAsync(original, "例.zip", cache, default);
    var probe = new LengthProbe(copy.Path);
    var outputs = await copy.ExtractAndReleaseAsync(release, probe, default);
    Check(probe.Sizes.Count == 4 && probe.Sizes.Last() == 0 && probe.Sizes.Zip(probe.Sizes.Skip(1)).All(pair => pair.First > pair.Second), "cache shrinks after each entry");
    Check(outputs.Select(File.ReadAllText).SequenceEqual(["other", "third", "corrupt-me", "first"]) && !File.Exists(copy.Path) && File.ReadAllBytes(source).SequenceEqual(bytes), "reverse extraction keeps data and original");
    original.Position = 0;
    using var cancelledCopy = await ImportedFile.CopyAsync(original, "例.zip", cache, default);
    using var stop = new CancellationTokenSource();
    await Expect<OperationCanceledException>(() => cancelledCopy.ExtractAndReleaseAsync(release, new StopOnProgress(stop), stop.Token));
    Check(!Directory.EnumerateDirectories(cache).Any() && Directory.GetDirectories(release).Length == 1 && outputs.All(File.Exists), "cancel releases cache and incomplete results only");

    string data = Path.Combine(root, "输入.txt");
    if (args is [string samples])
    {
        foreach (string fixture in new[] { "legacy.zip", "aes.zip", "multi.7z" })
        {
            string key = fixture == "multi.7z" ? "测试テスト42" : "SampleApple42";
            string archive = Path.Combine(samples, fixture);
            var catalog = new ArchiveBrowser(await ArchiveService.ListAsync(archive, key));
            catalog.Select("", true);
            var decoded = await ArchiveService.ExtractAsync(archive, Path.Combine(root, fixture + "-out"), password: key, selection: catalog.CaptureSelection());
            Check(File.ReadAllBytes(decoded.Single()).SequenceEqual(File.ReadAllBytes("global.json")), fixture + " encrypted extraction");
        }
        await using var deflated = File.OpenRead(Path.Combine(samples, "deflate.zip"));
        using var cacheCopy = await ImportedFile.CopyAsync(deflated, "deflate.zip", cache, default);
        var released = await cacheCopy.ExtractAndReleaseAsync(release, null, default);
        Check(released.Count == 2 && released.All(path => File.ReadAllBytes(path).SequenceEqual(File.ReadAllBytes(Path.GetFileName(path)))), "7-Zip Deflate reverse extraction");
    }
    File.WriteAllText(data, string.Concat(Enumerable.Repeat("文件归档テスト", 8192)));
    foreach (ArchiveKind kind in Enum.GetValues<ArchiveKind>().Where(kind => kind <= ArchiveKind.Zstd))
    {
        string path = Path.Combine(root, "压缩" + ArchiveService.Extension(kind));
        await ArchiveService.CreateAsync([data], path, kind, level: CompressionLevel.Fastest);
        var model = new ArchiveBrowser(await ArchiveService.ListAsync(path, null));
        model.Select(model.Rows.Single().Path, true);
        var extracted = await ArchiveService.ExtractAsync(path, Path.Combine(root, kind.ToString()), selection: model.CaptureSelection());
        Check(File.ReadAllBytes(extracted.Single()).SequenceEqual(File.ReadAllBytes(data)), kind + " create, browse, extract");
        if (!ArchiveService.IsSingleFile(kind))
        {
            var batch = Path.Combine(root, "批量" + ArchiveService.Extension(kind));
            await ArchiveService.CreateAsync([data, source], batch, kind);
            var batchView = new ArchiveBrowser(await ArchiveService.ListAsync(batch, null));
            batchView.Select("例.zip", true);
            var selected = await ArchiveService.ExtractAsync(batch, Path.Combine(root, "batch-" + kind), selection: batchView.CaptureSelection());
            Check(File.ReadAllBytes(selected.Single()).SequenceEqual(bytes), kind + " skip first and export second file");
        }
        else
        {
            var empty = Path.Combine(root, "empty");
            File.WriteAllBytes(empty, []);
            var emptyPath = empty + ArchiveService.Extension(kind);
            await ArchiveService.CreateAsync([empty], emptyPath, kind);
            var emptyResult = await ArchiveService.ExtractAsync(emptyPath, Path.Combine(root, "empty-" + kind));
            Check(new FileInfo(emptyPath).Length > 0 && new FileInfo(emptyResult.Single()).Length == 0, kind + " empty file");
        }
    }
    string assets = Path.GetFullPath("../android/android/project/assets/media");
    string originalFile = Path.Combine(root, "测试テスト.txt");
    byte[] content = new byte[18070];
    new Random(17).NextBytes(content);
    File.WriteAllBytes(originalFile, content);
    var formats = new[] { ArchiveKind.SevenZip, ArchiveKind.Enc, ArchiveKind.Zip, ArchiveKind.Mp4, ArchiveKind.Mp4ZArchiver, ArchiveKind.Apate, ArchiveKind.Sfx };
    foreach (var format in formats)
    {
        string name = format + ArchiveService.Extension(format);
        string password = ArchiveService.CanEncrypt(format) ? "测试テスト42" : "";
        string path = Path.Combine(root, name);
        await using var stub = format == ArchiveKind.Sfx ? File.OpenRead(Path.Combine(assets, "7z.sfx")) : null;
        var options = new PackageOptions(format, Password: password, Cover: Path.Combine(assets, "cover.mp4"), SfxModule: stub);
        await ArchiveService.CreatePackageAsync([originalFile, source], path, options);
        var catalog = new ArchiveBrowser(await ArchiveService.ListAsync(path, password));
        catalog.Select(Path.GetFileName(originalFile), true);
        var decoded = await ArchiveService.ExtractAsync(path, Path.Combine(root, "opened-" + format), password: password, selection: catalog.CaptureSelection());
        Check(catalog.Count == 2 && File.ReadAllBytes(decoded.Single()).SequenceEqual(content), format + " browse and extract");
        if (format == ArchiveKind.Zip)
        {
            string pcOut = Path.Combine(root, "pc-aes");
            await WushiZip.AesZipDecoder.ExtractAsync(path, pcOut, password, Encoding.UTF8, default);
            Check(File.ReadAllBytes(Path.Combine(pcOut, Path.GetFileName(originalFile))).SequenceEqual(content), "Windows UTF-8 AES decoder");
            string invalid = Path.Combine(root, "invalid-aes");
            await Expect<IOException>(() => ArchiveService.ExtractAsync(path, invalid, password: "wrong"));
            var altered = File.ReadAllBytes(path);
            // Skip the local header, filename, extra fields, 16-byte salt and 2-byte verifier.
            int encryptedStart = 30 + BitConverter.ToUInt16(altered, 26) + BitConverter.ToUInt16(altered, 28) + 18;
            altered[encryptedStart] ^= 1;
            string corrupt = Path.Combine(root, "altered.zip");
            File.WriteAllBytes(corrupt, altered);
            await Expect<IOException>(() => ArchiveService.ExtractAsync(corrupt, invalid, password: password));
            Check(!Directory.EnumerateFileSystemEntries(invalid).Any(), "wrong password and damaged AES rejected before export");
        }
        if (format == ArchiveKind.Enc)
        {
            var altered = File.ReadAllBytes(path);
            altered[^1] ^= 1;
            string corrupt = Path.Combine(root, "altered.enc");
            File.WriteAllBytes(corrupt, altered);
            await Expect<InvalidDataException>(() => ArchiveService.ExtractAsync(corrupt, Path.Combine(root, "invalid"), password: password));
            Check(!Directory.Exists(Path.Combine(root, "invalid")), "ENC rejects damaged authentication tag before export");
        }
        if (args is ["--export", string destination]) File.Copy(path, Path.Combine(destination, name), overwrite: true);
    }
    string multi = Path.Combine(root, "multi.enc");
    var parts = await ArchiveService.CreatePackageAsync([originalFile], multi, new(ArchiveKind.Enc, Password: "测试", VolumeSize: 4096));
    var joined = ArchiveService.GroupInputs(parts.Reverse()).Single();
    var restored = await ArchiveService.ExtractGroupAsync(joined, Path.Combine(root, "joined"), null, default, "测试");
    Check(parts.Count > 2 && File.ReadAllBytes(restored.Single()).SequenceEqual(content), "reordered encrypted volumes");
    var overrides = new Dictionary<string, string>();
    Check(joined.ResolvePassword(overrides, "ENC", "统一") == "ENC" && joined.ResolvePassword(overrides, "", "统一") == "统一", "ENC password fallback");
    overrides[parts[1]] = "单独";
    Check(joined.ResolvePassword(overrides, "ENC", "统一") == "单独", "per-volume override applies to entire group");
    overrides[parts[0]] = "其他";
    await Expect<IOException>(() => Task.FromResult(joined.ResolvePassword(overrides, null, null)));
    var picker = parts.ToDictionary(p => Path.GetFileName(p));
    using (var imported = await ImportedFile.CopyGroupAsync(picker.Keys.Reverse(), key => Task.FromResult<Stream>(File.OpenRead(picker[key])), cache, default))
        Check((await ArchiveService.ListAsync(imported.Path, "测试")).Single().Path == Path.GetFileName(originalFile), "multi-select volumes in browser");
    Check(!Directory.EnumerateDirectories(cache).Any(), "volume browser releases imported files");
    string emptyFile = Path.Combine(root, "empty-file.txt");
    File.WriteAllBytes(emptyFile, []);
    string emptySeven = Path.Combine(root, "empty.7z");
    await ArchiveService.CreatePackageAsync([emptyFile], emptySeven, new(ArchiveKind.SevenZip));
    var emptyFiles = await ArchiveService.ExtractAsync(emptySeven, Path.Combine(root, "empty-seven"));
    Check(new FileInfo(emptyFiles.Single()).Length == 0, "empty 7Z entry");
    string mixed = Path.Combine(root, "mixed.7z");
    string emptyFolder = Directory.CreateDirectory(Path.Combine(root, "empty-folder")).FullName;
    await ArchiveService.CreatePackageAsync([emptyFolder, originalFile, emptyFile], mixed, new(ArchiveKind.SevenZip));
    var mixedRoot = Path.Combine(root, "mixed-seven");
    var mixedFiles = await ArchiveService.ExtractAsync(mixed, mixedRoot);
    Check(Directory.Exists(Path.Combine(mixedRoot, "empty-folder")) && mixedFiles.Count == 2 &&
        File.ReadAllBytes(mixedFiles[0]).SequenceEqual(content) && new FileInfo(mixedFiles[1]).Length == 0, "mixed empty folders and files");
    using var abort = new CancellationTokenSource();
    string staging = Path.Combine(root, "cancelled");
    await Expect<OperationCanceledException>(() => ArchiveService.CreatePackageAsync([originalFile], Path.Combine(staging, "cancel.7z"),
        new(ArchiveKind.SevenZip, VolumeSize: 2048), new StopOnProgress(abort), abort.Token));
    Check(!Directory.EnumerateFileSystemEntries(staging).Any(), "cancel before split removes unpublished package");
    Check(ArchiveService.GroupInputs(parts.Where((_,i) => i != 1)).Single().Error != null &&
        ArchiveService.GroupInputs(parts.Append(parts[0])).Single().Error != null, "missing and duplicate volumes");
}
finally { Directory.Delete(root, recursive: true); }

sealed class StopOnProgress(CancellationTokenSource source) : IProgress<ArchiveProgress>
{
    public void Report(ArchiveProgress value) => source.Cancel();
}

sealed class LengthProbe(string path) : IProgress<ArchiveProgress>
{
    public List<long> Sizes { get; } = [];
    public void Report(ArchiveProgress value) => Sizes.Add(new FileInfo(path).Length);
}
