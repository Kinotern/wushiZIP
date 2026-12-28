using Foundation;
using UniformTypeIdentifiers;
using WushiZip.Core;
using WushiZip.Search;

namespace WushiZip.App;

internal sealed class FileSearchPage : ContentPage
{
    private readonly Entry query = new() { Placeholder = "文件名或通配符，如 课程 *.zip", ClearButtonVisibility = ClearButtonVisibility.WhileEditing };
    private readonly Label location = new() { MaxLines = 2, LineBreakMode = LineBreakMode.MiddleTruncation };
    private readonly Label status = new() { Text = "选择文件夹后，可按文件名查找。" };
    private readonly CheckBox recursive = new() { IsChecked = true }, archives = new(), path = new(), exact = new(), regex = new();
    private readonly CheckBox volumes = new() { IsChecked = true };
    private readonly Picker order = new() { Title = "排序", Items = { "名称", "最近修改", "最大优先" }, SelectedIndex = 0 };
    private readonly Button select = new() { Text = "全选", IsEnabled = false };
    private readonly Button cancel = new() { Text = "取消导入", IsVisible = false };
    private readonly Button copy = new() { Text = "复制路径", IsEnabled = false };
    private readonly VerticalStackLayout filters = new() { Spacing = 4 };
    private CancellationTokenSource? importing;
    private SearchResults? latest;
    private readonly CollectionView list = new() { SelectionMode = SelectionMode.Multiple };
    private readonly Button add = new() { Text = "添加所选", IsEnabled = false };
    private readonly SearchSession session;
    private readonly Action<List<ImportedFile>> accept;
    private readonly CancellationTokenSource lifetime = new();
    private NSUrl? root;
    private bool scoped, copying, left;
    private UIKit.UIDocumentPickerViewController? picker;

    public FileSearchPage(Action<List<ImportedFile>> accept)
    {
        this.accept = accept;
        Title = "查找文件";
        session = new(Display, message => { ClearResults(); status.Text = message; });
        query.IsTextPredictionEnabled = query.IsSpellCheckEnabled = false;
        query.ReturnType = ReturnType.Search;
        query.Completed += (_, _) => query.Unfocus();
        regex.CheckedChanged += (_, e) => query.Placeholder = e.Value ? SearchFilter.RegexHint : "文件名或通配符，如 课程 *.zip";
        order.SelectedIndexChanged += (_, _) => { if (latest != null) ShowHits(latest); };
        select.Clicked += (_, _) =>
        {
            if (list.ItemsSource is not SearchHit[] items) return;
            list.UpdateSelectedItems(list.SelectedItems?.Count == items.Length ? new List<object>() : items.Cast<object>().ToList());
        };
        copy.Clicked += async (_, _) =>
        {
            if (list.SelectedItems is not { Count: > 0 } items) return;
            try
            {
                await Clipboard.Default.SetTextAsync(string.Join(Environment.NewLine, items.Cast<SearchHit>().Select(h => h.FullPath)));
                status.Text = $"已复制 {items.Count} 条路径。";
            }
            catch (Exception ex) { status.Text = "无法复制：" + ex.Message; }
        };
        cancel.Clicked += (_, _) =>
        {
            cancel.IsEnabled = false;
            status.Text = "正在取消导入…";
            importing?.Cancel();
        };
        var choose = new Button { Text = "选择目录" };
        var reload = new Button { Text = "刷新" };
        choose.Clicked += (_, _) => Choose();
        reload.Clicked += (_, _) => Restart();
        query.TextChanged += (_, _) => Filter();
        recursive.CheckedChanged += (_, _) => Restart();
        foreach (var box in new[] { archives, path, exact, regex }) box.CheckedChanged += (_, _) => Filter();
        list.ItemTemplate = new DataTemplate(() =>
        {
            var name = new Label { FontAttributes = FontAttributes.Bold, MaxLines = 1, LineBreakMode = LineBreakMode.MiddleTruncation };
            var detail = new Label { FontSize = 12, MaxLines = 2, LineBreakMode = LineBreakMode.MiddleTruncation };
            name.SetBinding(Label.TextProperty, static (SearchHit h) => h.Name);
            detail.SetBinding(Label.TextProperty, static (SearchHit h) => h.Parent);
            var meta = new Label { FontSize = 12, Opacity = 0.75 };
            meta.SetBinding(Label.TextProperty, static (SearchHit h) => h.Metadata);
            var cell = new VerticalStackLayout { Padding = 10, Spacing = 3, Children = { name, detail, meta } };
            var states = new VisualStateGroup { Name = "CommonStates" };
            states.States.Add(new VisualState { Name = "Normal" });
            states.States.Add(new VisualState { Name = "Selected", Setters = { new Setter { Property = BackgroundColorProperty, Value = Color.FromArgb("#5368BE88") } } });
            VisualStateManager.SetVisualStateGroups(cell, new VisualStateGroupList { states });
            return cell;
        });
        list.SelectionChanged += (_, e) =>
        {
            add.Text = $"添加所选（{e.CurrentSelection.Count}）";
            add.IsEnabled = copy.IsEnabled = e.CurrentSelection.Count > 0 && !copying;
            select.Text = e.CurrentSelection.Count > 0 && e.CurrentSelection.Count == latest?.Hits.Count ? "取消全选" : "全选";
        };
        add.Clicked += async (_, _) => await ImportAsync();
        var options = new Button { Text = "筛选" };
        var advanced = new VerticalStackLayout { Spacing = 2, IsVisible = DeviceInfo.Idiom == DeviceIdiom.Desktop };
        advanced.Add(Pair(Option(recursive,"包含子目录"),Option(archives,"常见归档 / 视频")));
        advanced.Add(Pair(Option(path,"匹配完整路径"),Option(exact,"区分大小写")));
        advanced.Add(Option(volumes, "添加数字分卷时补齐同目录的其他卷"));
        options.Clicked += (_, _) => advanced.IsVisible = !advanced.IsVisible;
        filters.Add(Three(choose, reload, options));
        filters.Add(location);
        filters.Add(query);
        filters.Add(Pair(Option(regex,"正则表达式"), order));
        filters.Add(advanced);
        var layout = new Grid { Padding = 12, RowSpacing = 6,
            RowDefinitions = { new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto) } };
        layout.Add(filters,0,0); layout.Add(status,0,1); layout.Add(list,0,2);
        layout.Add(Three(select, copy, add),0,3); layout.Add(cancel,0,3);
        foreach (var button in new[] { choose, reload, options, copy, select, add, cancel })
        {
            button.FontSize = 14; button.CornerRadius = 10; button.Padding = new Thickness(4,8);
            button.MinimumHeightRequest = 42;
        }
        Content = layout;
    }
    private static Grid Pair(View first, View second)
    {
        var row = new Grid { ColumnSpacing = 6, ColumnDefinitions = { new(GridLength.Star), new(GridLength.Star) } };
        row.Add(first,0); row.Add(second,1);
        return row;
    }
    private static Grid Three(View first, View second, View third)
    {
        var row = Pair(first,second);
        row.ColumnDefinitions.Add(new(new GridLength(1.35, GridUnitType.Star)));
        row.Add(third,2);
        return row;
    }
    internal static HorizontalStackLayout Option(CheckBox box, string title)
    {
        SemanticProperties.SetDescription(box, title);
        var label = new Label { Text = title, VerticalOptions = LayoutOptions.Center, FontSize = 13 };
        var tap = new TapGestureRecognizer();
        tap.Tapped += (_, _) => box.IsChecked = !box.IsChecked;
        label.GestureRecognizers.Add(tap);
        return new HorizontalStackLayout { Children = { box, label } };
    }
    private void Choose()
    {
        var controller = Platform.GetCurrentUIViewController();
        if (controller == null || copying) return;
        picker = new UIKit.UIDocumentPickerViewController(new[] { UTTypes.Folder }, false);
        picker.DidPickDocumentAtUrls += (_, e) =>
        {
            if (left || e.Urls.FirstOrDefault() is not NSUrl folder) return;
            Release(); root = folder;
            scoped = folder.StartAccessingSecurityScopedResource();
            location.Text = folder.Path;
            Restart();
        };
        controller.PresentViewController(picker, true, null);
    }
    private void Restart()
    {
        if (root?.Path is not string directory || copying) return;
        session.Reset([directory],recursive.IsChecked); Filter();
    }
    private void Filter()
    {
        if (root == null || copying) return;
        ClearResults(); status.Text = "正在查找…";
        session.Filter(new(query.Text ?? "", path.IsChecked, exact.IsChecked, archives.IsChecked, FilesOnly: true, UseRegex: regex.IsChecked), 500);
    }
    private void ClearResults()
    {
        latest = null; list.UpdateSelectedItems([]); list.ItemsSource = null;
        add.IsEnabled = copy.IsEnabled = select.IsEnabled = false;
    }
    private void ShowHits(SearchResults result)
    {
        var selection = list.SelectedItems?.ToList() ?? [];
        list.ItemsSource = order.SelectedIndex switch
        {
            1 => result.Hits.OrderByDescending(h => h.Modified).ToArray(),
            2 => result.Hits.OrderByDescending(h => h.Bytes).ToArray(),
            _ => result.Hits.OrderBy(h => h.Name, StringComparer.CurrentCultureIgnoreCase).ToArray()
        };
        list.UpdateSelectedItems(selection);
        select.IsEnabled = result.Hits.Count > 0;
        select.Text = result.Hits.Count > 0 && result.Hits.Count == selection.Count ? "取消全选" : "全选";
    }
    private void Display(SearchResults result)
    {
        bool changed = latest?.Hits.Count != result.Hits.Count;
        latest = result;
        if (copying) return;
        if (changed) ShowHits(result);
        status.Text = $"{(result.Complete ? "已扫描" : "扫描中")} {result.Scanned} · 匹配 {result.Total}" +
            (result.Total > 500 ? " · 显示前 500 项" : "") + (result.Skipped > 0 ? $" · 跳过 {result.Skipped} 个目录" : "");
    }
    private async Task ImportAsync()
    {
        if (copying || list.SelectedItems is not { Count: > 0 } selected) return;
        var files = selected.Cast<SearchHit>().Select(h => h.FullPath).ToArray();
        using var task = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        importing = task; copying = true;
        filters.IsEnabled = list.IsEnabled = false;
        select.IsVisible = copy.IsVisible = add.IsVisible = false;
        cancel.IsVisible = cancel.IsEnabled = true;
        var staged = new List<ImportedFile>();
        try
        {
            status.Text = "正在准备所选文件…";
            if (volumes.IsChecked)
                files = await Task.Run(() => ArchiveService.IncludeSiblingVolumes(files, task.Token), task.Token);
            foreach (var file in files)
            {
                task.Token.ThrowIfCancellationRequested();
                int index = staged.Count;
                using var url = NSUrl.FromFilename(file);
                var document = new FileImport(url);
                status.Text = $"正在读取 {index + 1}/{files.Length}：{document.FileName}…";
                var reporter = new Progress<ArchiveProgress>(p =>
                {
                    if (importing != task || task.IsCancellationRequested || staged.Count != index) return;
                    status.Text = $"导入 {index + 1}/{files.Length} · {p.Percent}% · {p.Message}";
                });
                staged.Add(await document.CopyAsync("inbox", task.Token, reporter));
            }
            task.Token.ThrowIfCancellationRequested();
            accept(staged); staged.Clear();
            await Navigation.PopAsync();
        }
        catch (OperationCanceledException) { status.Text = "已取消导入，原文件和待处理列表保持不变。"; }
        catch (Exception ex) { status.Text = "无法添加：" + ex.Message; }
        finally
        {
            foreach (var file in staged) file.Dispose();
            copying = false; importing = null;
            cancel.IsVisible = false;
            filters.IsEnabled = list.IsEnabled = true;
            select.IsVisible = copy.IsVisible = add.IsVisible = true;
            if (left) Release();
            else if (latest != null) ShowHits(latest);
        }
    }
    private void Release()
    {
        session.Dispose();
        if (scoped) root?.StopAccessingSecurityScopedResource();
        scoped = false; root = null;
    }
    protected override void OnNavigatedFrom(NavigatedFromEventArgs args)
    {
        left = true; lifetime.Cancel();
        if (!copying) Release();
        base.OnNavigatedFrom(args);
    }
}
