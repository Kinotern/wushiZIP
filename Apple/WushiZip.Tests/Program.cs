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

static byte[] SmallZip64()
{
    // One stored member. Require 64-bit sizes and offset without allocating a 4 GiB file.
    var zip = MakeZip(("a", "data"));
    int start = BitConverter.ToInt32(zip, zip.Length - 6);
    using var bytes = new MemoryStream();
    using var writer = new BinaryWriter(bytes);
    writer.Write(zip, 0, start + 20);
    writer.Write(uint.MaxValue); writer.Write(uint.MaxValue);
    writer.Write((ushort)1); writer.Write((ushort)28);
    writer.Write(zip, start + 32, 10); writer.Write(uint.MaxValue); writer.Write((byte)'a');
    writer.Write((ushort)1); writer.Write((ushort)24);
    writer.Write(4L); writer.Write(4L); writer.Write(0L);
    long end = bytes.Position;
    writer.Write(0x06064b50); writer.Write(44L); writer.Write((ushort)45); writer.Write((ushort)45);
    writer.Write(0L); writer.Write(1L); writer.Write(1L); writer.Write(end - start); writer.Write((long)start);
    writer.Write(0x07064b50); writer.Write(0); writer.Write(end); writer.Write(1);
    writer.Write(0x06054b50); writer.Write(0); writer.Write(-1); writer.Write(-1); writer.Write(-1); writer.Write((ushort)0);
    return bytes.ToArray();
}

if (args is ["--export", string exportRoot]) Directory.CreateDirectory(exportRoot);
string root = Directory.CreateTempSubdirectory("wushizip-apple-").FullName;
try
{
    (int Page, string Key)[] encodings = [(65001, "中文テスト42"), (936, "密码42"), (54936, "密码🎫42"), (932, "テスト42"), (950, "密碼42"), (1200, "中文A42"), (1201, "中文A42"), (12000, "中文🎫42"), (12001, "中文🎫42"), (51949, "한글42"), (1252, "café42"), (437, "café42"), (28591, "café42")];
    if (args is ["--packages", _, ..])
    {
        foreach (var path in args.Skip(1))
        {
            var entries = await ArchiveService.ListAsync(path, null);
            var item = entries.Where(i => !i.Directory && i.Size > 0).OrderBy(i => i.Size).First();
            var target = Path.Combine(root, Guid.NewGuid().ToString("N"));
            var exported = await ArchiveService.ExtractAsync(path, target, selection: name => ArchiveService.NormalizeEntry(name) == item.Path);
            Check(new FileInfo(exported.Single()).Length == item.Size, $"{Path.GetFileName(path)}: {entries.Count} entries, export {item.Path}");
        }
        return;
    }
    if (args is ["--reverse", string reverse])
    {
        foreach (var (page, key) in encodings)
        {
            var restoredZip = await ArchiveService.ExtractAsync(Path.Combine(reverse, $"cp-{page}.zip"),
                Path.Combine(root, $"cp-{page}"), password: key, zipPasswordCodePage: page);
            Check(File.ReadAllText(restoredZip.Single()) == "ZIP-42", $"Java ZIP to Apple CP{page}");
        }
        foreach (string name in new[] { "android.mkv", "pc.mkv" })
        {
            string video = Path.Combine(reverse, name);
            var entries = await ArchiveService.ListAsync(video, null);
            var output = await ArchiveService.ExtractAsync(video, Path.Combine(root, name));
            Check(entries.Single().Path == "互通.txt" && File.ReadAllText(output.Single()) == "MKV-42", "external " + name);
        }
        string lpaq = Path.Combine(reverse, "reference.tar.lpaq1");
        if (File.Exists(lpaq))
        {
            var external = await ArchiveService.ExtractAsync(lpaq, Path.Combine(root, "external"), selection: p => p == "输入.txt");
            Check(File.ReadAllText(external.Single()) == string.Concat(Enumerable.Repeat("文件归档テスト", 8192)), "original LPAQ1 to Apple");
        }
        return;
    }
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
    string? stored = null;
    bool readOnly = false;
    var shelf = new PasswordShelf(() => Task.FromResult(stored), data =>
    {
        if (readOnly) throw new IOException("Store unavailable");
        stored = data;
        return Task.CompletedTask;
    });
    await shelf.LoadAsync();
    await shelf.AddAsync("课堂", " 空格と日本語🎫 ");
    await shelf.AddAsync("资料", "sample");
    await shelf.LoadAsync();
    await Expect<IOException>(() => shelf.AddAsync("课堂", "duplicate"));
    await shelf.RemoveAsync(shelf.Names);
    Check(shelf.Names.Length == 0 && shelf.CanUndo, "shelf batch deletion");
    await shelf.UndoAsync();
    readOnly = true;
    await Expect<IOException>(() => shelf.RemoveAsync(["课堂"]));
    Check(shelf.Get("课堂") == " 空格と日本語🎫 " && shelf.Names.Length == 2 && !shelf.CanUndo, "password shelf undo and failed write retain exact Unicode values");
    readOnly = false;
    stored = "{}";
    await Expect<IOException>(() => shelf.AddAsync("other", "sample"));
    Check(stored == "{}", "password shelf rejects stale updates");
    Check(FileChecksums.Algorithms.Distinct().Count() == 54, "Windows checksum catalog");
    foreach (var method in FileChecksums.Algorithms)
    {
        using var empty = new MemoryStream();
        string digest = await FileChecksums.ComputeAsync(empty, method, fileName: "样例🎫.bin");
        if (digest.Length == 0 || !digest.All(Uri.IsHexDigit)) throw new Exception(method);
    }
    string bit = await FileChecksums.ComputeAsync(sample, "BTIH", fileName: "样例🎫.bin");
    sample.Position = 0;
    Check(bit != await FileChecksums.ComputeAsync(sample, "BTIH", fileName: "样例.bin"), "BTIH uses original UTF-8 name");
    sample.Position = 0;
    await Expect<OperationCanceledException>(() => FileChecksums.ComputeAsync(sample, "SHA256", new CancellationToken(true)));
    Check(await FileChecksums.ComputeAsync(sample, "CRC-32") == "cbf43926" && sample.CanRead, "stream CRC32 and ownership");
    sample.Position = 0;
    Check(await FileChecksums.ComputeAsync(sample, "SHA-256") == "15e2b0d3c33891ebb0f1ef609ec419420c20e320ce94c65fbc8c3312448eb225", "stream SHA256");
    byte[] bytes = MakeZip(("文档/第一.txt", "first"), ("文档/sub/second.txt", "corrupt-me"), ("文档/sub/third.txt", "third"), ("文档2/other", "other"));
    string source = Path.Combine(root, "例.zip");
    string deb = Path.Combine(root, "sample.deb");
    File.WriteAllText(deb, "!<arch>\n" + "debian-binary/  0           0     0     100644  4         `\n2.0\n", Encoding.ASCII);
    var member = (await ArchiveService.ListAsync(deb, null)).Single();
    var arFiles = await ArchiveService.ExtractAsync(deb, Path.Combine(root, "ar-out"));
    Check(member.Path == "debian-binary" && File.ReadAllText(arFiles.Single()) == "2.0\n", "registered AR reader lists and extracts DEB");
    File.WriteAllBytes(source, bytes);
    var browser = new ArchiveBrowser(await ArchiveService.ListAsync(source, null));
    Check(browser.Rows.Count == 2 && browser.Rows.All(row => row.Directory), "implicit folders");
    browser.Navigate("文档");
    browser.Search(new(@"^sub/(second|third)\.TXT$", MatchPath: true, UseRegex: true), default);
    Check(browser.Rows.Count == 2 && browser.Rows.All(r => r.Name.StartsWith("sub/")), "archive regex search respects folder scope");
    browser.SelectVisible();
    browser.Search(new("第一*"), default);
    Check(browser.Rows.Count == 1 && browser.SelectedCount == 2 && browser.Rows[0].Selected == 0, "archive search selection persists");
    await Expect<ArgumentException>(() => Task.Run(() => browser.Search(new("[", UseRegex:true), default)));
    Check(browser.Rows.Single().Name == "第一.txt", "invalid archive regex preserves view");
    browser.Navigate("");
    browser.Select("", false);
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
    var pendingExport = await ZipJobs.CreateAsync(source, jobs, default);
    var occupied = Directory.CreateDirectory(Path.Combine(root, "例.zip.extracted"));
    await Expect<IOException>(() => ZipJobs.RunAsync(pendingExport, null, default, root));
    Check(ZipJobs.Pending(jobs).Single() == pendingExport && !occupied.EnumerateFileSystemInfos().Any(), "failed publication keeps a resumable snapshot");
    var published = await ZipJobs.RunAsync(pendingExport, null, default, Path.Combine(root, "published"));
    Check(published.Count == 4 && published.All(File.Exists) && !Directory.Exists(pendingExport.Output) && !ZipJobs.Pending(jobs).Any(), "resume exports before cleaning snapshot");
    Directory.CreateDirectory(Path.Combine(occupied.FullName, "空目录"));
    File.WriteAllText(Path.Combine(occupied.FullName, "中文.txt"), "folder");
    using (var imported = await ImportedFile.CopyFolderAsync(occupied.FullName, Path.Combine(root, "folder-cache"), default))
    {
        Check(Directory.Exists(Path.Combine(imported.Path, "空目录")) && File.ReadAllText(Path.Combine(imported.Path, "中文.txt")) == "folder", "folder import preserves empty folders and nested content");
        await Expect<IOException>(() => FileTransfer.ExportAsync(imported.Path, Path.Combine(imported.Path, "recursive"), default));
    }
    using (var cancellation = new CancellationTokenSource())
    {
        var staged = Path.Combine(root, "cancel-stage");
        await Expect<OperationCanceledException>(() => FileTransfer.StageAsync(staged, path =>
        {
            File.WriteAllText(Path.Combine(path, "partial"), "partial"); cancellation.Cancel(); return Task.CompletedTask;
        }, cancellation.Token));
        Check(!Directory.Exists(staged) && !Directory.EnumerateDirectories(root, ".wushizip-*").Any(), "cancel discards only staging folder");
    }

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
    int endOfRecords = bytes.AsSpan().IndexOf("PK\x01\x02"u8);
    using var noDirectory = new MemoryStream(bytes[..endOfRecords]);
    var salvage = await ZipJobs.RecoverAsync(noDirectory, recovery, null, default);
    Check(salvage.FromLocalHeaders && salvage.Files.Count == 4 && File.ReadAllText(salvage.Files[0]) == "first", "ZIP missing central directory");
    using var partial = new MemoryStream(bytes[..(endOfRecords - 3)]);
    var recoveredPrefix = await ZipJobs.RecoverAsync(partial, recovery, null, default);
    Check(recoveredPrefix.Files.Count == 3 && !Directory.EnumerateFiles(recovery, "*.tmp", SearchOption.AllDirectories).Any(), "truncated local entry not published");

    string cache = Path.Combine(root, "cache");
    await TestDocumentImports(cache);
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
    using var wide = new MemoryStream(SmallZip64());
    using var wideCopy = await ImportedFile.CopyAsync(wide, "wide.zip", cache, default);
    var wideFiles = await wideCopy.ExtractAndReleaseAsync(release, null, default);
    Check(File.ReadAllText(wideFiles.Single()) == "data" && !File.Exists(wideCopy.Path), "ZIP64 release with extended sizes and offset");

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
        using var reference = ZipFile.OpenRead(Path.Combine(samples, "deflate.zip"));
        var expected = reference.Entries.ToDictionary(entry => entry.Name, entry =>
        {
            using var stream = entry.Open();
            using var contents = new MemoryStream();
            stream.CopyTo(contents);
            return contents.ToArray();
        });
        Check(released.Count == 2 && released.All(path => expected.Remove(Path.GetFileName(path), out var value)
            && File.ReadAllBytes(path).SequenceEqual(value)) && expected.Count == 0, "7-Zip Deflate reverse extraction");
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
            if (kind == ArchiveKind.Tar)
            {
                var index = await ArchiveService.TarIndex.OpenAsync(batch, default);
                var indexedFiles = await index.ExportAsync(Path.Combine(root, "indexed"), batchView.CaptureSelection(), null, default);
                Check(index.Items.Count == 2 && File.ReadAllBytes(indexedFiles.Single()).SequenceEqual(bytes), "PAX TAR indexed selection");
                File.WriteAllBytes(batch, []);
                await Expect<IOException>(() => index.ExportAsync(Path.Combine(root,"changed"), _ => true, null, default));
            }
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
    await Task.WhenAll(Enumerable.Range(0, 3).Select(async index =>
    {
        string lpaq = Path.Combine(root, $"task-{index}.tar.lpaq1");
        await ArchiveService.CreatePackageAsync([data, source], lpaq, new(ArchiveKind.TarLpaq1, LpaqLevel: index));
        var files = await ArchiveService.ExtractAsync(lpaq, lpaq + "-out");
        Check(files.Count == 2 && File.ReadAllBytes(files.Single(p => p.EndsWith(".txt"))).SequenceEqual(File.ReadAllBytes(data)),
            "concurrent LPAQ1 task " + index);
        if (args is ["--export", string output]) File.Copy(lpaq, Path.Combine(output, Path.GetFileName(lpaq)), true);
        using (var trunc = File.OpenWrite(lpaq)) trunc.SetLength(trunc.Length - 2);
        await Expect<InvalidDataException>(() => ArchiveService.ListAsync(lpaq, null));
    }));
    string assets = Path.GetFullPath("../android/android/project/assets/media");
    var big = new byte[2 * 1024 * 1024 + 17];
    new Random(4).NextBytes(big.AsSpan(0, 1024 * 1024));
    string bigFile = Path.Combine(root, "多块.bin");
    File.WriteAllBytes(bigFile, big);
    foreach (var kind in new[] { ArchiveKind.ZipX, ArchiveKind.SevenZip })
    {
        string changing = Path.Combine(root, "changing-" + kind + ".bin");
        File.WriteAllBytes(changing, big);
        string package = changing + ArchiveService.Extension(kind);
        await Expect<IOException>(() => ArchiveService.CreatePackageAsync([bigFile, changing], package,
            new(kind, Threads: 1), new ChangeOnce(changing)));
        Check(!File.Exists(package), kind + " source change cancels publication");
        await ArchiveService.CreatePackageAsync([bigFile], package, new(kind));
        using var stopRead = new CancellationTokenSource();
        string destination = package + "-out";
        await Expect<OperationCanceledException>(() => ArchiveService.ExtractAsync(package, destination, new StopOnProgress(stopRead), stopRead.Token));
        Check(!Directory.EnumerateFileSystemEntries(destination).Any(), kind + " cancel cleans partial file");
        string link = package + "-link";
        Directory.CreateSymbolicLink(link, destination);
        await Expect<IOException>(() => ArchiveService.ExtractAsync(package, link));
        Check(!Directory.EnumerateFileSystemEntries(destination).Any(), kind + " rejects linked output");
    }
    string unsafePackage = Path.Combine(root, "unsafe.zipx");
    File.WriteAllBytes(unsafePackage, MakeZip(("ok.txt", "first"), ("../outside.txt", "bad")));
    string unsafeOut = unsafePackage + "-out";
    await Expect<IOException>(() => ArchiveService.ExtractAsync(unsafePackage, unsafeOut));
    using (var archive = new ZipArchive(File.Create(unsafePackage), ZipArchiveMode.Create))
        archive.CreateEntry("link").ExternalAttributes = unchecked((int)0xa1ff0000);
    await Expect<IOException>(() => ArchiveService.ExtractAsync(unsafePackage, unsafeOut));
    Check(!File.Exists(Path.Combine(root, "outside.txt")) && !Directory.EnumerateFileSystemEntries(unsafeOut).Any(), "reject ZIP traversal and links before writing");
    foreach (var codec in new[] { ArchiveKind.Lz4, ArchiveKind.Lz5, ArchiveKind.Lizard, ArchiveKind.Brotli })
    {
        string package = Path.Combine(root, "frames" + ArchiveService.Extension(codec));
        await ArchiveService.CreateAsync([bigFile], package, codec);
        if (args is ["--export", string folderOut]) File.Copy(package, Path.Combine(folderOut, Path.GetFileName(package)), true);
        var decodedFrames = await ArchiveService.ExtractAsync(package, Path.Combine(root, codec + "-frames"));
        Check(File.ReadAllBytes(decodedFrames.Single()).SequenceEqual(big), codec + " multi-block stream");
        if (codec == ArchiveKind.Brotli) continue;
        using (var trunc = File.OpenWrite(package)) trunc.SetLength(trunc.Length - 1);
        await Expect<InvalidDataException>(() => ArchiveService.ExtractAsync(package, Path.Combine(root, codec + "-truncated")));
    }
    foreach (var (page, key) in encodings)
    {
        string packed = Path.Combine(root, $"cp-{page}.zip");
        await ArchiveService.CreatePackageAsync([data], packed, new(ArchiveKind.Zip, Password: key, ZipPasswordCodePage: page));
        var decodedZip = await ArchiveService.ExtractAsync(packed, packed + "-out", password: key, zipPasswordCodePage: page);
        Check(File.ReadAllBytes(decodedZip.Single()).SequenceEqual(File.ReadAllBytes(data)), $"ZIP CP{page}");
        if (args is ["--export", string to]) File.Copy(packed, Path.Combine(to, Path.GetFileName(packed)), true);
    }
    await Expect<IOException>(() => ArchiveService.CreatePackageAsync([data], Path.Combine(root, "invalid-encoding.zip"),
        new(ArchiveKind.Zip, Password: "🎫", ZipPasswordCodePage: 932)));
    foreach (var kind in new[] { ArchiveKind.Mp4, ArchiveKind.Mp4ZArchiver, ArchiveKind.Apate, ArchiveKind.Mkv, ArchiveKind.ZipX })
    {
        string package = Path.Combine(root, "encoded-" + kind + ArchiveService.Extension(kind));
        var settings = new PackageOptions(kind, Password: "テスト42", ZipCodec: ZipMethod.ZSTD, ZipPasswordCodePage: 932,
            VolumeSize: 8192, Cover: Path.Combine(assets, kind == ArchiveKind.Mkv ? "cover.mkv" : "cover.mp4"));
        var pieces = await ArchiveService.CreatePackageAsync([bigFile], package, settings);
        var volume = ArchiveService.GroupInputs(pieces.Reverse()).Single();
        var decodedSplit = await ArchiveService.ExtractGroupAsync(volume, package + "-out", null, default, settings.Password, 932);
        Check(pieces.Count > 1 && File.ReadAllBytes(decodedSplit.Single()).SequenceEqual(big), "Shift_JIS split " + kind);
    }
    foreach (var method in Enum.GetValues<ZipMethod>())
    {
        string encPath = Path.Combine(root, method + ".enc");
        var encOptions = new PackageOptions(ArchiveKind.Enc, Password: "测试テスト42", ZipCodec: method,
            EncAlgorithm: (int)method % 2 == 0 ? 8 : 9, EncVersion: (int)method < 4 ? 3 : 4);
        await ArchiveService.CreatePackageAsync([bigFile], encPath, encOptions);
        var encFiles = await ArchiveService.ExtractAsync(encPath, encPath + "-out", password: encOptions.Password);
        Check(File.ReadAllBytes(encFiles.Single()).SequenceEqual(big), "ENC inner " + method);
        if (args is ["--export", string encDir]) File.Copy(encPath, Path.Combine(encDir, "inner-" + method + ".enc"), true);
        string package = Path.Combine(root, method + ".zipx");
        var settings = new PackageOptions(ArchiveKind.ZipX, Password: "样例テスト42", ZipCodec: method);
        await ArchiveService.CreatePackageAsync([bigFile, data], package, settings);
        if (args is ["--export", string directory]) File.Copy(package, Path.Combine(directory, Path.GetFileName(package)), true);
        var list = await ArchiveService.ListAsync(package, null);
        var unpacked = await ArchiveService.ExtractAsync(package, Path.Combine(root, method + "-zipx"), password: settings.Password);
        Check(list.Count == 2 && list.All(x => x.Encrypted) && unpacked.Count == 2 &&
            File.ReadAllBytes(unpacked.Single(p => p.EndsWith(".bin"))).SequenceEqual(big) &&
            File.ReadAllBytes(unpacked.Single(p => p.EndsWith(".txt"))).SequenceEqual(File.ReadAllBytes(data)),
            method + " UTF-8 AES ZIPX");
    }
    foreach (var method in Enum.GetValues<SevenMethod>())
    {
        string package = Path.Combine(root, method + ".7z");
        var settings = new PackageOptions(ArchiveKind.SevenZip, CompressionLevel.Fastest, "样例42", Method: method);
        await ArchiveService.CreatePackageAsync([bigFile, data], package, settings);
        if (args is ["--export", string export]) File.Copy(package, Path.Combine(export, method + ".7z"), true);
        var unpacked = await ArchiveService.ExtractAsync(package, Path.Combine(root, method + "-out"), password: settings.Password);
        Check(unpacked.Count == 2 && File.ReadAllBytes(unpacked.Single(p => p.EndsWith(".bin"))).SequenceEqual(big),
            method + " encrypted multi-block 7Z");
    }
    foreach (var encryption in ArchiveService.SevenEncryption)
    {
        string archive = Path.Combine(root, "advanced-" + encryption + ".7z");
        var options = new PackageOptions(ArchiveKind.SevenZip, Password: "样例42", Method: SevenMethod.LZMA2,
            Solid: "20%", Threads: 1, DictionaryMiB: 2, Quality: 3, Encryption: encryption, EncryptNames: false);
        await ArchiveService.CreatePackageAsync([data, bigFile], archive, options);
        if (args is ["--export", string exports]) File.Copy(archive, Path.Combine(exports, Path.GetFileName(archive)), true);
        var visible = await ArchiveService.ListAsync(archive, null);
        string target = Path.Combine(root, encryption + "-out");
        var extracted = await ArchiveService.ExtractAsync(archive, target, password: options.Password,
            selection: path => path == Path.GetFileName(bigFile));
        Check(visible.Count == 2 && visible.All(entry => entry.Encrypted) && extracted.Count == 1 &&
            File.ReadAllBytes(extracted.Single()).SequenceEqual(big), encryption + " visible header, custom dictionary and selective 7Z");
        string wrong = Path.Combine(root, encryption + "-wrong");
        await Expect<IOException>(() => ArchiveService.ExtractAsync(archive, wrong, password: "wrong"));
        Check(!Directory.EnumerateFiles(wrong).Any(), encryption + " failed extraction leaves no files");
    }
    string originalFile = Path.Combine(root, "测试テスト.txt");
    byte[] content = new byte[18070];
    new Random(17).NextBytes(content);
    File.WriteAllBytes(originalFile, content);
    var formats = new[] { ArchiveKind.Wim, ArchiveKind.SevenZip, ArchiveKind.Enc, ArchiveKind.Zip, ArchiveKind.Mp4, ArchiveKind.Mp4ZArchiver, ArchiveKind.Apate, ArchiveKind.Mkv, ArchiveKind.Sfx };
    foreach (var format in formats)
    {
        string name = format + ArchiveService.Extension(format);
        string password = ArchiveService.CanEncrypt(format) ? "测试テスト42" : "";
        string path = Path.Combine(root, name);
        await using var stub = format == ArchiveKind.Sfx ? File.OpenRead(Path.Combine(assets, "7z.sfx")) : null;
        var options = new PackageOptions(format, Password: password, Cover: Path.Combine(assets, format == ArchiveKind.Mkv ? "cover.mkv" : "cover.mp4"), SfxModule: stub,
            ZipCodec: ArchiveService.IsVideo(format) ? ZipMethod.ZSTD : ZipMethod.Deflate);
        await ArchiveService.CreatePackageAsync([originalFile, source], path, options);
        var catalog = new ArchiveBrowser(await ArchiveService.ListAsync(path, password));
        catalog.Select(Path.GetFileName(originalFile), true);
        var decoded = await ArchiveService.ExtractAsync(path, Path.Combine(root, "opened-" + format), password: password, selection: catalog.CaptureSelection());
        Check(catalog.Count == 2 && File.ReadAllBytes(decoded.Single()).SequenceEqual(content), format + " browse and extract");
        if (format == ArchiveKind.Mkv)
        {
            var truncated = Path.Combine(root, "partial.mkv");
            File.WriteAllBytes(truncated, File.ReadAllBytes(path)[..^1]);
            await Expect<InvalidDataException>(() => ArchiveService.ListAsync(truncated, null));
            await Expect<IOException>(() => ArchiveService.ListAsync(options.Cover!, null));
        }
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
    foreach (string filter in WushiZip.CompressionRules.Filters.Skip(1))
    {
        string archive = Path.Combine(root, "filter-" + filter + ".7z");
        var options = new PackageOptions(ArchiveKind.SevenZip, Filter: filter, Threads: 1, DictionaryMiB: 1);
        await ArchiveService.CreatePackageAsync([originalFile], archive, options);
        var filtered = await ArchiveService.ExtractAsync(archive, archive + "-out");
        Check(File.ReadAllBytes(filtered.Single()).SequenceEqual(content), "7Z filter " + filter);
        if (args is ["--export", string dir]) File.Copy(archive, Path.Combine(dir, Path.GetFileName(archive)), true);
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
    using (var imported = await ImportedFile.CopyLocalGroupAsync(joined, cache, new ImportProbe(), default))
    {
        Check((await ArchiveService.ListAsync(imported.Path, "测试")).Single().Path == Path.GetFileName(originalFile), "multi-select volumes in browser");
        string entry = Path.GetFileName(originalFile);
        Task<IReadOnlyList<string>> ExportOne(string to, Func<string, bool> select, CancellationToken token) =>
            ArchiveService.ExtractAsync(imported.Path, to, cancellationToken: token, password: "测试", selection: select);
        var viewed = await imported.PreviewAsync(entry, content.Length, ExportOne, default);
        var reused = await imported.PreviewAsync(entry, content.Length, (_, _, _) => throw new Exception("duplicate export"), default);
        Check(viewed == reused && File.ReadAllBytes(viewed).SequenceEqual(content), "reuse single-file preview of encrypted volumes");
        imported.ClearPreview();
        Check(!File.Exists(viewed), "changing credentials clears previous preview");
        await Expect<IOException>(() => imported.PreviewAsync(entry, content.Length - 1, ExportOne, default));
        Check(!Directory.EnumerateDirectories(Path.GetDirectoryName(imported.Path)!).Any(), "failed preview releases partial output");
        await imported.PreviewAsync(entry, content.Length, ExportOne, default);
    }
    Check(!Directory.EnumerateDirectories(cache).Any() && parts.All(File.Exists), "closing browser releases preview and retains source volumes");
    foreach (var method in new[] { SevenMethod.LZMA, SevenMethod.LZMA2, SevenMethod.PPMd, SevenMethod.FLZMA2 })
    {
        string packed = Path.Combine(root, "dictionary-" + method + ".7z");
        var opt = new PackageOptions(ArchiveKind.SevenZip, Method: method, Quality: 3, Threads: 1, DictionaryMiB: 1, Solid: "非固实");
        await ArchiveService.CreatePackageAsync([data, bigFile], packed, opt);
        var decoded = await ArchiveService.ExtractAsync(packed, packed + "-out", selection: p => p == Path.GetFileName(bigFile));
        Check(File.ReadAllBytes(decoded.Single()).SequenceEqual(big), method + " dictionary and non-solid decode");
        if (args is ["--export", string dir]) File.Copy(packed, Path.Combine(dir, Path.GetFileName(packed)), true);
    }
    await Expect<IOException>(() => ArchiveService.CreatePackageAsync([data], Path.Combine(root, "invalid.exe"), new(ArchiveKind.Sfx, Method: SevenMethod.BROTLI)));
    await Expect<IOException>(() => ArchiveService.CreatePackageAsync([data], Path.Combine(root, "swap.exe"), new(ArchiveKind.Sfx, Filter: "Swap2")));
    await Expect<IOException>(() => ArchiveService.CreatePackageAsync([data], Path.Combine(root, "quality.7z"), new(ArchiveKind.SevenZip, Method: SevenMethod.ZSTD, Quality: 23)));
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
        File.ReadAllBytes(mixedFiles.Single(p => Path.GetFileName(p) == Path.GetFileName(originalFile))).SequenceEqual(content) &&
        new FileInfo(mixedFiles.Single(p => Path.GetFileName(p) == Path.GetFileName(emptyFile))).Length == 0, "mixed empty folders and files");
    using var abort = new CancellationTokenSource();
    string staging = Path.Combine(root, "cancelled");
    await Expect<OperationCanceledException>(() => ArchiveService.CreatePackageAsync([originalFile], Path.Combine(staging, "cancel.7z"),
        new(ArchiveKind.SevenZip, VolumeSize: 2048), new StopOnProgress(abort), abort.Token));
    Check(!Directory.EnumerateFileSystemEntries(staging).Any(), "cancel before split removes unpublished package");
    var siblings = ArchiveService.IncludeSiblingVolumes([parts[^1], parts[0]], default);
    Check(ArchiveService.GroupInputs(siblings).Single().Paths.SequenceEqual(parts), "selecting any part discovers its siblings in order");
    var secondRoot = Directory.CreateDirectory(Path.Combine(root, "other-volumes")).FullName;
    string foreign = Path.Combine(secondRoot, Path.GetFileName(parts[1]));
    File.Copy(parts[1], foreign);
    using var firstCopy = await ImportedFile.CopyFromDirectoryAsync(parts[0], root, default);
    using var otherCopy = await ImportedFile.CopyFromDirectoryAsync(foreign, root, default);
    var isolated = ImportedFile.GroupImports([firstCopy, otherCopy]);
    Check(isolated.Count == 2 && isolated.All(g => g.Paths.Length == 1) && isolated[1].Error != null,
        "do not splice volume sets from separate search directories after importing");
    await TestManifests(root);
    Check(ArchiveService.GroupInputs(parts.Where((_,i) => i != 1)).Single().Error != null &&
        ArchiveService.GroupInputs(parts.Append(parts[0])).Single().Error != null, "missing and duplicate volumes");
}
finally { Directory.Delete(root, recursive: true); }

static async Task TestDocumentImports(string cache)
{
    var data = new byte[2 * 1024 * 1024 + 37];
    new Random(42).NextBytes(data);
    using var input = new MemoryStream(data);
    var changes = new ImportProbe();
    using (var file = await ImportedFile.CopyAsync(input, "金融风险管理.zip", cache, default, changes))
    {
        Check(File.ReadAllBytes(file.Path).SequenceEqual(data) && changes.Values is [< 100, .., 100]
            && changes.Values.SequenceEqual(changes.Values.Distinct().Order()), "picker import reports bounded incremental progress and preserves bytes");
    }
    using var stop = new CancellationTokenSource();
    input.Position = 0;
    await Expect<OperationCanceledException>(() => ImportedFile.CopyAsync(input, "cancel.zip", cache, stop.Token, new StopOnProgress(stop)));
    Check(input.Position < input.Length && !Directory.EnumerateDirectories(cache).Any(), "cancel interrupts large imports and removes partial file");
    using var truncated = new ShortRead(data);
    await Expect<IOException>(() => ImportedFile.CopyAsync(truncated, "broken.zip", cache, default, changes));
    Check(!Directory.EnumerateDirectories(cache).Any(), "incomplete provider read is never published");
    truncated.Position = 0;
    await Expect<IOException>(() => ImportedFile.CopyAsync(truncated, "silent.zip", cache, default));
    Check(!Directory.EnumerateDirectories(cache).Any(), "imports without progress also reject and clean up short reads");
    using var grouped = await ImportedFile.CopyGroupAsync(["卷.zip.002", "卷.zip.001"], async (name, output) =>
    {
        using var part = new MemoryStream(name.EndsWith("001") ? data[..1000] : data[1000..]);
        await ImportedFile.CopyPartAsync(part, output, name, changes, default);
    }, cache, default);
    Check(File.ReadAllBytes(grouped.Path).SequenceEqual(data), "coordinated volume reads append in order");
}

static async Task TestManifests(string root)
{
    var folder = Directory.CreateDirectory(Path.Combine(root, "verify")).FullName;
    var sub = Directory.CreateDirectory(Path.Combine(folder, "子目录")).FullName;
    var file = Path.Combine(sub, "日本 語.txt");
    await File.WriteAllTextAsync(file, "abc");
    var another = Path.Combine(folder, "empty");
    File.WriteAllBytes(another, []);
    var path = await ChecksumManifest.CreateAsync(folder, "SHA-256", null, default);
    var manifest = await File.ReadAllTextAsync(path);
    Check(manifest.StartsWith("# wushiZIP checksum manifest; algorithm=SHA256") && manifest.Contains(" *子目录/日本 語.txt"), "Windows manifest header and portable relative names");
    await Expect<IOException>(() => ChecksumManifest.CreateAsync(folder, "SHA-256", null, default));
    async Task<ChecksumManifest.Result> Verify(string text, string algorithm = "SHA-256")
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(text));
        return await ChecksumManifest.VerifyAsync(stream, folder, algorithm, null, default);
    }
    Check(await Verify(manifest) is { Passed: 2, Errors.Count: 0 }, "folder manifest round trip");
    await Expect<IOException>(() => Verify(manifest, "MD5"));
    var digest = await FileChecksums.ComputeAsync(file, "SHA-256");
    Check((await Verify($"\uFEFF{digest.ToUpperInvariant()}  子目录/日本 語.txt\r\n")).Passed == 1, "standard two-space text manifest");
    File.Copy(file, Path.Combine(root, "outside.txt"));
    Check((await Verify($"{digest} *../outside.txt")).Errors.Count == 1, "manifest cannot select a sibling outside root");
    File.Delete(another);
    await File.WriteAllTextAsync(file, "changed");
    Check(await Verify(manifest) is { Passed: 0, Errors.Count: 2 }, "report missing and modified files separately");
    using var abort = new CancellationTokenSource();
    await Expect<OperationCanceledException>(() => ChecksumManifest.CreateAsync(folder, "MD5", new StopOnProgress(abort), abort.Token));
    Check(Directory.GetFiles(folder).SequenceEqual([path]), "cancelled manifest leaves no partial output");
}

sealed class ShortRead(byte[] bytes) : MemoryStream(bytes)
{
    public override long Length => base.Length + 1;
}

sealed class ImportProbe : IProgress<ArchiveProgress>
{
    public List<int> Values { get; } = [];
    public void Report(ArchiveProgress value) => Values.Add(value.Percent);
}

sealed class ChangeOnce(string path) : IProgress<ArchiveProgress>
{
    private bool changed;
    public void Report(ArchiveProgress value)
    {
        if (!changed) File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddHours(-1));
        changed = true;
    }
}

sealed class StopOnProgress(CancellationTokenSource source) : IProgress<ArchiveProgress>
{
    public void Report(ArchiveProgress value) => source.Cancel();
}

sealed class LengthProbe(string path) : IProgress<ArchiveProgress>
{
    public List<long> Sizes { get; } = [];
    public void Report(ArchiveProgress value) => Sizes.Add(new FileInfo(path).Length);
}
