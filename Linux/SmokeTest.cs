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
            foreach (var kind in new[] { ArchiveKind.Zip, ArchiveKind.SevenZip })
            {
                var archive = path + ArchiveService.Extension(kind);
                await ArchiveService.CreatePackageAsync([path], archive, new(kind));
                var files = await ArchiveService.ExtractAsync(archive, archive + ".out");
                if (await File.ReadAllTextAsync(files.Single()) != "abc") throw new IOException("Archive mismatch");
            }
            var completion = new TaskCompletionSource<SearchResults>();
            using var search = new SearchSession(r => { if (r.Complete) completion.TrySetResult(r); }, msg => completion.TrySetException(new IOException(msg)));
            search.Reset([work.FullName], true);
            search.Filter(new SearchFilter("课堂 *.ZIP", ArchivesOnly: true));
            var result = await completion.Task.WaitAsync(TimeSpan.FromSeconds(10));
            if (result.Hits.Single().FullPath != path + ".zip") throw new IOException("Search mismatch");
            Console.WriteLine("GUI, search, SHA-256, ZIP and 7Z OK");
        }
        finally { work.Delete(true); }
    }
}
