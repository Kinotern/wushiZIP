using WushiZip.Core;
using WushiZip.Search;

namespace WushiZip.Linux;

internal static class SmokeTest
{
    public static async Task Run()
    {
        var work = Directory.CreateTempSubdirectory("wushizip-");
        try
        {
            var path = Path.Combine(work.FullName, "课堂 日本語.txt");
            await File.WriteAllTextAsync(path, "abc");
            if (await FileChecksums.ComputeAsync(path, "SHA-256") != "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad")
                throw new IOException("SHA-256 mismatch");
            foreach (var kind in new[] { ArchiveKind.Zip, ArchiveKind.SevenZip, ArchiveKind.Sfx, ArchiveKind.Wim })
            {
                var settings = new PackageWindow(kind);
                settings.Close();
                var archive = path + ArchiveService.Extension(kind);
                await using var stub = kind == ArchiveKind.Sfx ? File.OpenRead(Path.Combine(AppContext.BaseDirectory, "7z.sfx")) : null;
                await ArchiveService.CreatePackageAsync([path], archive, new(kind, SfxModule: stub));
                var model = new ArchiveBrowser(await ArchiveService.ListAsync(archive, null));
                model.Search(new SearchFilter(@"日本語\.txt$", UseRegex: true), default);
                if (model.Rows.Count != 1) throw new IOException("Archive search mismatch: " + kind);
                await using var input = File.OpenRead(archive);
                using var copy = await ImportedFile.CopyAsync(input, Path.GetFileName(archive), work.FullName, default);
                var browser = await BrowserWindow.OpenAsync(copy, work.FullName, null, ZipPasswordEncoding.Default, default);
                browser.Close();
                var files = await ArchiveService.ExtractAsync(archive, archive + ".out");
                if (await File.ReadAllTextAsync(files.Single()) != "abc") throw new IOException("Archive mismatch");
            }
            var completion = new TaskCompletionSource<SearchResults>();
            using var search = new SearchSession(r => { if (r.Complete) completion.TrySetResult(r); }, msg => completion.TrySetException(new IOException(msg)));
            search.Reset([work.FullName], true);
            search.Filter(new SearchFilter("课堂 *.ZIP", ArchivesOnly: true));
            var result = await completion.Task.WaitAsync(TimeSpan.FromSeconds(10));
            if (result.Hits.Single().FullPath != path + ".zip") throw new IOException("Search mismatch");
            Console.WriteLine("GUI, search, SHA-256, ZIP, 7Z, SFX and WIM OK");
        }
        finally { work.Delete(true); }
    }
}
