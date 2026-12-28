using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using WushiZip.Core;
using WushiZip.Search;

namespace WushiZip.Linux;

internal sealed class BrowserWindow : Workspace
{
    private readonly ListBox list = new() { SelectionMode = SelectionMode.Multiple };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock location = new() { TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly ProgressBar progress = new() { Height = 5 };
    private readonly Grid body;
    private readonly Button cancel;
    private readonly ArchiveBrowser model;
    private readonly ImportedFile archive;
    private readonly ArchiveService.TarIndex? index;
    private readonly string? password;
    private readonly int codePage;
    private readonly string destination;
    private CancellationTokenSource? active;
    private string? result;
    private sealed record Item(ArchiveBrowser.Row Row)
    {
        public override string ToString() => (Row.Selected == 0 ? "   " : Row.Selected == Row.Count ? "✓ " : "◐ ") +
            (Row.Directory ? "▸ " : "") + Row.Name + (Row.Directory ? $"   ({Row.Selected}/{Row.Count})" : $"   {Row.Size:N0} B") + (Row.Encrypted ? " · 加密" : "");
    }
    public static async Task<BrowserWindow> OpenAsync(ImportedFile archive, string destination, string? key, int page, CancellationToken token)
    {
        var index = archive.Path.EndsWith(".tar", StringComparison.OrdinalIgnoreCase) ? await ArchiveService.TarIndex.OpenAsync(archive.Path, token) : null;
        var items = index?.Items ?? await ArchiveService.ListAsync(archive.Path, key, token);
        var model = await Task.Run(() => new ArchiveBrowser(items), token);
        return new BrowserWindow(archive, destination, key, page, index, model, items);
    }
    private BrowserWindow(ImportedFile archive, string destination, string? key, int page, ArchiveService.TarIndex? index, ArchiveBrowser model, IReadOnlyList<ArchiveItem> entries)
    {
        this.archive = archive; this.destination = destination; password = key; codePage = page; this.index = index; this.model = model;
        Title = "浏览 · " + Path.GetFileName(archive.Path); Width = 920; Height = 675; MinWidth = 800; MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var query = new TextBox { Watermark = "查找当前目录和子目录，如 *.pdf", Width = 300 };
        var regex = new CheckBox { Content = "正则表达式" }; var path = new CheckBox { Content = "匹配路径" }; var exact = new CheckBox { Content = "区分大小写" };
        void Search()
        {
            var filter = new SearchFilter(query.Text ?? "", path.IsChecked == true, exact.IsChecked == true, UseRegex: regex.IsChecked == true);
            Run(async token => { await Task.Run(() => model.Search(filter, token), token); Render(); });
        }
        void Back() => Run(_ => { model.Navigate(model.Searching ? model.Folder : model.Folder[..Math.Max(0, model.Folder.LastIndexOf('/'))]); Render(); return Task.CompletedTask; });
        void Open() => Run(async token =>
        {
            if (list.SelectedItem is not Item item) throw new IOException("请先选择文件或目录。");
            var row = item.Row;
            if (row.Directory) { model.Navigate(row.Path); Render(); return; }
            if (row.Size is not long size || Path.GetExtension(row.Name).ToLowerInvariant() is not
                (".txt" or ".md" or ".json" or ".csv" or ".xml" or ".log" or ".pdf" or ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".bmp" or ".mp3" or ".mp4" or ".mkv" or ".wav" or ".ogg" or ".mov" or ".flac"))
                throw new IOException("此文件不支持直接预览，请提取后打开。");
            var file = await archive.PreviewAsync(row.Path, size, Extract, token);
            using var local = await StorageProvider.TryGetFileFromPathAsync(new Uri(file));
            if (local == null || !await Launcher.LaunchFileAsync(local)) throw new IOException("系统无法打开此文件。");
            status.Text = "预览：" + row.Name;
        });
        list.DoubleTapped += (_, _) => Open();
        query.KeyDown += (_, e) => { if (e.Key == Avalonia.Input.Key.Enter) Search(); };
        var release = ActionButton("解压整个 ZIP，逐步释放缓存", () => Run(Release));
        release.IsVisible = archive.Path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && entries.Count > 0 && entries.All(i => !i.Encrypted);
        cancel = ActionButton("取消任务", () => active?.Cancel()); cancel.IsEnabled = false;
        body = Layout("Auto,Auto,*,Auto,Auto", location,
            Row(query, regex, path, exact, ActionButton("查找", Search), ActionButton("返回", Back)), list,
            Row(ActionButton("进入 / 预览", Open), ActionButton("加入选择", () => SelectRows(true)), ActionButton("取消所选", () => SelectRows(false)),
                ActionButton("全选本页结果", () => { model.SelectVisible(); Render(); }), ActionButton("清空选择", () => { model.Select("", false); Render(); })),
            Row(ActionButton("提取所选", () => Run(Export), true), release));
        body.Margin = new Avalonia.Thickness(0);
        Content = Layout("*,Auto,Auto,Auto", body, progress, status, Row(cancel, ActionButton("关闭", () => Close(result))));
        Closing += (_, e) => { if (active != null) { e.Cancel = true; active.Cancel(); } };
        Render();
    }
    private void Render()
    {
        location.Text = $"/{model.Folder}   ·   {(model.Searching ? "匹配" : "显示")} {model.Rows.Count} 项   ·   已选 {model.SelectedCount} 项";
        list.ItemsSource = model.Rows.Select(r => new Item(r)).ToArray();
        status.Text = "双击进入文件夹或预览。跨目录选择请先点「加入选择」。";
    }
    private void SelectRows(bool value)
    {
        foreach (Item item in list.SelectedItems!.Cast<Item>().ToArray()) model.Select(item.Row.Path, value);
        Render();
    }
    private IProgress<ArchiveProgress> Reporter(CancellationToken token) => new Progress<ArchiveProgress>(p =>
    {
        if (active?.Token == token) { status.Text = p.Message; progress.Value = p.Percent; }
    });
    private Task<IReadOnlyList<string>> Extract(string root, Func<string, bool> selection, CancellationToken token)
    {
        var reporter = Reporter(token);
        return Task.Run(() => index != null ? index.ExportAsync(root, selection, reporter, token) :
            ArchiveService.ExtractAsync(archive.Path, root, reporter, token, password, selection, codePage), token);
    }
    private async Task Export(CancellationToken token)
    {
        if (list.SelectedItems!.Count > 0 && model.SelectedCount == 0) SelectRows(true);
        if (model.SelectedCount == 0) throw new IOException("请先选中要提取的文件或目录。");
        string target = Path.Combine(destination, Path.GetFileName(archive.Path) + ".selected-" + Guid.NewGuid().ToString("N")[..8]);
        var selection = model.CaptureSelection();
        await FileTransfer.StageAsync(target, stage => Extract(stage, selection, token), token);
        result = status.Text = "已提取到：" + target;
    }
    private bool consumed;
    private async Task Release(CancellationToken token)
    {
        var dialog = new Window { Title = "解压整个 ZIP", Width = 500, Height = 190, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        dialog.Content = Layout("Auto,Auto", new TextBlock { Text = "逐项校验并释放浏览缓存，原包保留。取消后关闭浏览，不能续解压。", TextWrapping = TextWrapping.Wrap },
            Row(ActionButton("全部解压", () => dialog.Close(true), true), ActionButton("返回", () => dialog.Close())));
        if (!await dialog.ShowDialog<bool>(this)) return;
        consumed = true;
        result = null;
        var reporter = Reporter(token);
        var files = await Task.Run(() => archive.ExtractAndReleaseAsync(destination, reporter, token), token);
        result = $"已释放缓存，解压 {files.Count} 项：" + (files.FirstOrDefault() ?? destination);
    }
    private async void Run(Func<CancellationToken, Task> action)
    {
        if (active != null) return;
        using var operation = new CancellationTokenSource();
        active = operation; body.IsEnabled = false; cancel.IsEnabled = true; progress.Value = 0;
        try { await action(operation.Token); }
        catch (OperationCanceledException) { status.Text = "操作已取消。"; }
        catch (Exception ex) { status.Text = ex.Message; }
        finally
        {
            active = null; body.IsEnabled = true; cancel.IsEnabled = false;
            if (consumed) Close(result ?? status.Text);
        }
    }
}
