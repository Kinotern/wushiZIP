using System.IO.Enumeration;

namespace WushiZip.Search;

public sealed record SearchHit(string FullPath, long Bytes, DateTime Modified)
{
    public bool Folder => Bytes < 0;
    public string Name => Path.GetFileName(FullPath);
    public string Parent => Path.GetDirectoryName(FullPath) ?? "";
    public string Size => Folder ? "文件夹" : Bytes < 1024 ? $"{Bytes} B" : Bytes < 1048576 ? $"{Bytes / 1024d:N1} KiB" : $"{Bytes / 1048576d:N1} MiB";
    public override string ToString() => $"{Name}   ·   {Size}     {Parent}";
}

public sealed record SearchFilter(string Text, bool MatchPath = false, bool CaseSensitive = false,
    bool ArchivesOnly = false, bool FilesOnly = false)
{
    private static readonly HashSet<string> Archives = new(StringComparer.OrdinalIgnoreCase)
    {
        ".zip", ".zipx", ".7z", ".rar", ".tar", ".gz", ".tgz", ".xz", ".txz", ".bz2", ".tbz2", ".zst", ".lz4", ".lz", ".lz5", ".liz", ".br", ".lpaq1",
        ".enc", ".mp4", ".mkv", ".001", ".iso", ".cab", ".apk", ".jar", ".exe", ".wim", ".arj", ".cpio"
    };
    private readonly string[] terms = Text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    public bool Matches(SearchHit hit)
    {
        if (hit.Folder && (FilesOnly || ArchivesOnly)) return false;
        var path = hit.FullPath.AsSpan();
        if (ArchivesOnly && !Archives.Contains(Path.GetExtension(hit.FullPath))) return false;
        var target = MatchPath ? path : Path.GetFileName(path);
        foreach (var term in terms)
        {
            bool match = term.AsSpan().ContainsAny('*','?')
                ? FileSystemName.MatchesSimpleExpression(term, target, !CaseSensitive)
                : target.Contains(term, CaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);
            if (!match) return false;
        }
        return true;
    }
}

public sealed record SearchResults(List<SearchHit> Hits, int Total, int Scanned, int Skipped, bool Complete);

// A session owns immutable batches. Changing the query never restarts the disk walk.
public sealed class FileIndex : IDisposable
{
    private readonly CancellationTokenSource stop = new();
    private readonly List<SearchHit[]> batches = [];
    private readonly Task scan;
    private int skipped;
    public FileIndex(IEnumerable<string> roots, bool recursive)
    {
        var token = stop.Token;
        scan = Task.Run(() => Scan(roots, recursive, token), token);
    }
    private void Scan(IEnumerable<string> roots, bool recursive, CancellationToken token)
    {
        var pending = new Queue<DirectoryInfo>(roots.Select(root => new DirectoryInfo(root)));
        var options = new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false };
        var batch = new List<SearchHit>(1024);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        void Publish()
        {
            if (batch.Count == 0) return;
            lock (batches) batches.Add(batch.ToArray());
            batch.Clear(); clock.Restart();
        }
        while (pending.TryDequeue(out var dir))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                foreach (var entry in dir.EnumerateFileSystemInfos("*", options))
                {
                    token.ThrowIfCancellationRequested();
                    if (entry is DirectoryInfo child && recursive) pending.Enqueue(child);
                    batch.Add(new(entry.FullName, entry is FileInfo file ? file.Length : -1, entry.LastWriteTime));
                    if (batch.Count >= 1024 || clock.ElapsedMilliseconds >= 150) Publish();
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Interlocked.Increment(ref skipped); }
        }
        Publish();
    }
    public Task SearchAsync(SearchFilter filter, int limit, IProgress<SearchResults> progress, CancellationToken cancel) => Task.Run(async () =>
    {
        int cursor = 0, scanned = 0, total = 0;
        List<SearchHit> hits = [];
        while (true)
        {
            cancel.ThrowIfCancellationRequested();
            bool done = scan.IsCompleted;
            if (done) await scan;
            SearchHit[][] next;
            lock (batches) next = batches.GetRange(cursor, batches.Count - cursor).ToArray();
            foreach (var batch in next)
            {
                cancel.ThrowIfCancellationRequested();
                foreach (var hit in batch)
                {
                    if (!filter.Matches(hit)) continue;
                    total++;
                    if (hits.Count < limit) hits.Add(hit);
                }
                scanned += batch.Length;
                cursor++;
            }
            if (done || next.Length > 0) progress.Report(new([.. hits], total, scanned, Volatile.Read(ref skipped), done));
            if (done) return;
            await Task.Delay(240, cancel);
        }
    }, cancel);
    public void Dispose() { stop.Cancel(); stop.Dispose(); }
}

// Created and driven on the UI thread. Discard queued updates from stale searches.
public sealed class SearchSession(Action<SearchResults> display, Action<string> error) : IDisposable
{
    private int generation;
    private FileIndex? index;
    private CancellationTokenSource? active;
    public void Reset(IEnumerable<string> roots, bool recursive)
    {
        Dispose();
        index = new FileIndex(roots, recursive);
    }
    public async void Filter(SearchFilter filter, int limit = 2000)
    {
        if (index == null) return;
        active?.Cancel();
        using var current = new CancellationTokenSource();
        int version = ++generation;
        active = current;
        var source = index;
        try
        {
            await Task.Delay(150, current.Token);
            await source.SearchAsync(filter, limit, new Progress<SearchResults>(results =>
            {
                if (generation == version) display(results);
            }), current.Token);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (active == current) error(ex.Message); }
        finally { if (active == current) active = null; }
    }
    public void Dispose()
    {
        generation++;
        active?.Cancel(); active = null;
        index?.Dispose(); index = null;
    }
}
