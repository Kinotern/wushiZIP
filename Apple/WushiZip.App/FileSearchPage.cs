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
    private readonly CheckBox recursive = new() { IsChecked = true }, archives = new(), path = new(), exact = new();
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
        session = new(Display, message => status.Text = message);
        var choose = new Button { Text = "选择目录" };
        var reload = new Button { Text = "刷新" };
        choose.Clicked += (_, _) => Choose();
        reload.Clicked += (_, _) => Restart();
        query.TextChanged += (_, _) => Filter();
        recursive.CheckedChanged += (_, _) => Restart();
        foreach (var box in new[] { archives, path, exact }) box.CheckedChanged += (_, _) => Filter();
        list.ItemTemplate = new DataTemplate(() =>
        {
            var name = new Label { FontAttributes = FontAttributes.Bold, MaxLines = 1, LineBreakMode = LineBreakMode.MiddleTruncation };
            var detail = new Label { FontSize = 12, MaxLines = 2, LineBreakMode = LineBreakMode.MiddleTruncation };
            name.SetBinding(Label.TextProperty, nameof(SearchHit.Name));
            detail.SetBinding(Label.TextProperty, nameof(SearchHit.Parent));
            var cell = new VerticalStackLayout { Padding = 10, Spacing = 3, Children = { name, detail } };
            var states = new VisualStateGroup { Name = "CommonStates" };
            states.States.Add(new VisualState { Name = "Normal" });
            states.States.Add(new VisualState { Name = "Selected", Setters = { new Setter { Property = BackgroundColorProperty, Value = Color.FromArgb("#5368BE88") } } });
            VisualStateManager.SetVisualStateGroups(cell, new VisualStateGroupList { states });
            return cell;
        });
        list.SelectionChanged += (_, e) =>
        {
            add.Text = $"添加所选（{e.CurrentSelection.Count}）";
            add.IsEnabled = e.CurrentSelection.Count > 0 && !copying;
        };
        add.Clicked += async (_, _) => await ImportAsync();
        var head = new VerticalStackLayout { Spacing = 5, Children = {
            new HorizontalStackLayout { Spacing = 8, Children = { choose, reload } }, location, query,
            Options(recursive,"包含子目录",archives,"常见归档 / 视频"), Options(path,"匹配完整路径",exact,"区分大小写"), status } };
        var layout = new Grid { Padding = 14, RowSpacing = 6, RowDefinitions = { new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto) } };
        layout.Add(head,0,0); layout.Add(list,0,1); layout.Add(add,0,2);
        Content = layout;
    }
    private static HorizontalStackLayout Options(CheckBox a, string first, CheckBox b, string second) => new()
    {
        Spacing = 4, Children = { a, new Label { Text = first, VerticalOptions = LayoutOptions.Center, FontSize = 13 },
            b, new Label { Text = second, VerticalOptions = LayoutOptions.Center, FontSize = 13 } }
    };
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
        list.SelectedItems = new List<object>(); list.ItemsSource = null; status.Text = "正在查找…";
        session.Filter(new(query.Text ?? "", path.IsChecked, exact.IsChecked, archives.IsChecked, true), 500);
    }
    private void Display(SearchResults result)
    {
        if (list.ItemsSource is not List<SearchHit> items || items.Count != result.Hits.Count)
        {
            var selection = list.SelectedItems?.ToList() ?? [];
            list.ItemsSource = result.Hits;
            list.SelectedItems = selection;
        }
        status.Text = $"{(result.Complete ? "已扫描" : "扫描中")} {result.Scanned} · 匹配 {result.Total}" +
            (result.Total > 500 ? " · 显示前 500 项" : "") + (result.Skipped > 0 ? $" · 跳过 {result.Skipped} 个目录" : "");
    }
    private async Task ImportAsync()
    {
        if (copying || list.SelectedItems is not { Count: > 0 } selected) return;
        var files = selected.Cast<SearchHit>().ToArray();
        copying = true; Content!.IsEnabled = false; session.Dispose();
        var staged = new List<ImportedFile>();
        try
        {
            foreach (var file in files)
            {
                status.Text = $"正在添加 {staged.Count + 1}/{files.Length}…";
                await using var stream = File.OpenRead(file.FullPath);
                staged.Add(await ImportedFile.CopyAsync(stream, file.Name, Path.Combine(FileSystem.CacheDirectory,"inbox"), lifetime.Token));
            }
            lifetime.Token.ThrowIfCancellationRequested();
            accept(staged); staged.Clear();
            await Navigation.PopAsync();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { status.Text = "无法添加：" + ex.Message; }
        finally
        {
            foreach (var file in staged) file.Dispose();
            copying = false; Content!.IsEnabled = true;
            if (left) Release();
            else if (root?.Path is string directory) session.Reset([directory],recursive.IsChecked);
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
