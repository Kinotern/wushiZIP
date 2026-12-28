using WushiZip.Search;

var root = Directory.CreateTempSubdirectory();
try
{
    var child = root.CreateSubdirectory("课程");
    var source = Path.Combine(child.FullName, "讲义 日本語.ZIP");
    await File.WriteAllTextAsync(source, "a");
    await File.WriteAllTextAsync(Path.Combine(root.FullName, "资料.001"), "b");
    await File.WriteAllTextAsync(Path.Combine(child.FullName, "[1].txt"), "c");
    if (OperatingSystem.IsLinux()) Directory.CreateSymbolicLink(Path.Combine(child.FullName, "loop"), root.FullName);
    using var index = new FileIndex([root.FullName], true);
    async Task Check(SearchFilter filter, int count, int limit = 500, FileIndex? other = null)
    {
        var end = new TaskCompletionSource<SearchResults>();
        var report = new Progress<SearchResults>(r => { if (r.Complete) end.TrySetResult(r); });
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await (other ?? index).SearchAsync(filter, limit, report, timeout.Token);
        var result = await end.Task.WaitAsync(timeout.Token);
        if (result.Total != count || result.Hits.Count != Math.Min(count, limit)) throw new Exception($"{filter}: {result.Total} vs {count}");
    }
    await Check(new(@"^讲义 (日本語|英文)\.zip$", UseRegex:true), 1);
    await Check(new(@"\.zip$", CaseSensitive:true, UseRegex:true), 0);
    await Check(new(@"课程[\\/]讲义", MatchPath:true, UseRegex:true), 1);
    await Check(new(@"\.\d{3}$", ArchivesOnly:true, UseRegex:true), 1);
    var volumes = new SearchFilter("", ArchivesOnly:true);
    if (!volumes.Matches("课程.zip.002", false) || !volumes.Matches("课件.7z.1000", false) || volumes.Matches("内容.00x", false))
        throw new Exception("Archive filter does not recognize numbered volumes");
    await Check(new(@"\.txt$", ArchivesOnly:true, UseRegex:true), 0);
    await Check(new(@"^\[1\]", UseRegex:true), 1);
    await Check(new(@"日本", UseRegex:true), 1);
    foreach (var invalid in new[] { "[", new string('a', 1025) })
    {
        try { await Check(new(invalid, UseRegex:true), 0); throw new Exception("Invalid regex accepted"); }
        catch (ArgumentException ex) when (ex.Message.Contains("正则")) { }
    }
    await Check(new("日本 *.zip"), 1);
    await Check(new("*.zip",CaseSensitive:true), 0);
    await Check(new("课程",MatchPath:true,FilesOnly:true), 2);
    await Check(new("*.00?"), 1);
    await Check(new("[1]"), 1);
    await Check(new("",ArchivesOnly:true), 2, 1);
    await Check(new(""), 4);
    using var shallow = new FileIndex([root.FullName], false);
    await Check(new("",FilesOnly:true), 1, other:shallow);
    using var stop = new CancellationTokenSource(); stop.Cancel();
    try { await index.SearchAsync(new(""), 10, new Progress<SearchResults>(), stop.Token); throw new Exception("Cancellation ignored"); }
    catch (OperationCanceledException) { }
    Console.WriteLine("Search passed: names, filters, limits, depth, cancellation");
}
finally { root.Delete(true); }
