using WushiZip.Search;

namespace WushiZip.Core;

/// <summary>Directory view over catalog metadata, including folders omitted by ZIP writers.</summary>
public sealed class ArchiveBrowser
{
    public sealed record Row(string Path, string Name, bool Directory, long? Size, bool Encrypted, int Count, int Selected);
    private readonly IReadOnlyList<ArchiveItem> items;
    private readonly HashSet<string> selected = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> rowIndices = new(StringComparer.Ordinal);
    private Row[] rows = [];
    public bool Searching { get; private set; }
    public int SelectedCount => selected.Count;
    public int Count => items.Count;
    public string Folder { get; private set; } = "";
    public IReadOnlyList<Row> Rows => rows;

    public ArchiveBrowser(IReadOnlyList<ArchiveItem> items)
    {
        this.items = items;
        Navigate("");
    }

    public void Navigate(string folder)
    {
        string prefix = folder.Length == 0 ? "" : folder + "/";
        var rows = new Dictionary<string, Row>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            if (!item.Path.StartsWith(prefix, StringComparison.Ordinal)) continue;
            int end = item.Path.IndexOf('/', prefix.Length);
            string path = end < 0 ? item.Path : item.Path[..end];
            bool directory = end >= 0 || item.Directory;
            if (!rows.TryGetValue(path, out var row))
                row = new(path, path[prefix.Length..], directory, directory ? null : item.Size, false, 0, 0);
            else if (!directory || !row.Directory) throw new IOException("归档中存在重名文件或路径冲突：" + path);
            rows[path] = row with { Count = row.Count + 1, Selected = row.Selected + (selected.Contains(item.Path) ? 1 : 0), Encrypted = row.Encrypted || item.Encrypted };
        }
        SetRows(rows.Values.OrderByDescending(row => row.Directory).ThenBy(row => row.Name, StringComparer.OrdinalIgnoreCase).ToArray());
        Folder = folder;
        Searching = false;
    }

    // Match metadata only. Keep the current folder and selection when clearing a search.
    public void Search(SearchFilter filter, CancellationToken token)
    {
        filter.Validate();
        string prefix = Folder.Length == 0 ? "" : Folder + "/";
        var matches = new List<Row>();
        var paths = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            token.ThrowIfCancellationRequested();
            if (item.Directory || !item.Path.StartsWith(prefix, StringComparison.Ordinal)) continue;
            string relative = item.Path[prefix.Length..];
            if (!filter.Matches(relative, false)) continue;
            if (!paths.Add(item.Path)) throw new IOException("归档中存在重名文件：" + item.Path);
            matches.Add(new(item.Path, relative, false, item.Size, item.Encrypted, 1, selected.Contains(item.Path) ? 1 : 0));
        }
        token.ThrowIfCancellationRequested();
        SetRows(matches.ToArray());
        Searching = true;
    }

    public void SelectVisible()
    {
        if (!Searching) { Select(Folder, true); return; }
        foreach (var row in rows) Select(row.Path, true);
    }

    private void SetRows(Row[] updated)
    {
        rows = updated;
        rowIndices.Clear();
        for (int i = 0; i < this.rows.Length; i++) rowIndices.Add(this.rows[i].Path, i);
    }

    public void Select(string path, bool value)
    {
        bool visible = rowIndices.TryGetValue(path, out int index);
        if (visible && !rows[index].Directory)
        {
            if (value) selected.Add(path);
            else selected.Remove(path);
            rows[index] = rows[index] with { Selected = value ? 1 : 0 };
            return;
        }
        string prefix = path + "/";
        foreach (var item in items)
        {
            if (path.Length != 0 && path != item.Path && !item.Path.StartsWith(prefix, StringComparison.Ordinal)) continue;
            if (value) selected.Add(item.Path);
            else selected.Remove(item.Path);
        }
        if (visible) rows[index] = rows[index] with { Selected = value ? rows[index].Count : 0 };
        else if (path == Folder || path.Length == 0)
        {
            for (int i = 0; i < rows.Length; i++) rows[i] = rows[i] with { Selected = value ? rows[i].Count : 0 };
        }
        else Navigate(Folder);
    }

    // Exact matches allow unchecking one file within a previously selected folder.
    public Func<string, bool> CaptureSelection()
    {
        var paths = new HashSet<string>(selected, StringComparer.Ordinal);
        return name => paths.Contains(ArchiveService.NormalizeEntry(name));
    }
}
