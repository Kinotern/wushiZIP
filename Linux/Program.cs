using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Themes.Fluent;
using WushiZip.Core;
using WushiZip.Search;

namespace WushiZip.Linux;

internal sealed class App : Application
{
    [STAThread]
    public static int Main(string[] args) => AppBuilder.Configure<App>().UsePlatformDetect().StartWithClassicDesktopLifetime(args);
    public override void Initialize() => Styles.Add(new FluentTheme());
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new MainWindow();
            desktop.MainWindow = window;
            if (desktop.Args is ["--smoke-test"])
                window.Opened += async (_, _) =>
                {
                    try { await SmokeTest.Run(); desktop.Shutdown(0); }
                    catch (Exception ex) { Console.Error.WriteLine(ex); desktop.Shutdown(1); }
                };
            else window.Add(desktop.Args ?? []);
        }
        base.OnFrameworkInitializationCompleted();
    }
}

internal class Workspace : Window
{
    protected static StackPanel Row(params Control[] items)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 9 };
        foreach (var item in items) panel.Children.Add(item);
        return panel;
    }
    protected static Button ActionButton(string label, Action clicked, bool primary = false)
    {
        var button = new Button { Content = label, CornerRadius = new CornerRadius(7), Padding = new Thickness(14,9) };
        if (primary) { button.Background = Brush.Parse("#395EDB"); button.Foreground = Brushes.White; }
        button.Click += (_, _) => clicked();
        return button;
    }
    protected static Grid Layout(string rows, params Control[] items)
    {
        var grid = new Grid { RowDefinitions = new RowDefinitions(rows), Margin = new Thickness(22), RowSpacing = 12 };
        for (int i = 0; i < items.Length; i++) { Grid.SetRow(items[i], i); grid.Children.Add(items[i]); }
        return grid;
    }
    protected async Task<string?> ChooseFolder()
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "选择文件夹" });
        return folders.FirstOrDefault()?.TryGetLocalPath();
    }
}

internal sealed class SearchWindow : Workspace
{
    private readonly TextBox query = new() { Watermark = "输入文件名或通配符，例如：课程 *.zip" };
    private readonly TextBlock root = new() { Text = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly CheckBox recursive = new() { Content = "包含子目录", IsChecked = true };
    private readonly CheckBox archive = new() { Content = "常见归档 / 视频" };
    private readonly CheckBox path = new() { Content = "匹配路径" };
    private readonly CheckBox regex = new() { Content = "正则表达式" };
    private readonly CheckBox exact = new() { Content = "区分大小写" };
    private readonly ListBox results = new() { SelectionMode = SelectionMode.Multiple };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly SearchSession session;
    public SearchWindow()
    {
        Title = "查找文件 · wushiZIP"; Width = 820; Height = 560; MinWidth = 780; MinHeight = 400;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        session = new(r =>
        {
            if (results.ItemCount != r.Hits.Count)
            {
                var selected = results.SelectedItems!.Cast<SearchHit>().ToHashSet();
                results.ItemsSource = r.Hits;
                foreach (var hit in r.Hits.Where(selected.Contains)) results.SelectedItems!.Add(hit);
            }
            status.Text = $"{(r.Complete ? "已扫描" : "扫描中")} {r.Scanned:N0} · 匹配 {r.Total:N0} · 显示 {r.Hits.Count} · 跳过 {r.Skipped} 个目录";
        }, message => status.Text = message);
        void Filter()
        {
            results.ItemsSource = null;
            query.Watermark = regex.IsChecked == true ? SearchFilter.RegexHint : "输入文件名或通配符，例如：课程 *.zip";
            status.Text = "正在查找…";
            session.Filter(new(query.Text ?? "", path.IsChecked == true, exact.IsChecked == true, archive.IsChecked == true, UseRegex: regex.IsChecked == true));
        }
        void Reload() { session.Reset([root.Text!], recursive.IsChecked == true); Filter(); }
        void Accept() { if (results.SelectedItems!.Count > 0) Close(results.SelectedItems.Cast<SearchHit>().Select(h => h.FullPath).ToArray()); }
        Content = Layout("Auto,Auto,Auto,*,Auto,Auto",root,query,
            Row(ActionButton("选择目录", async () => { if (await ChooseFolder() is string folder) { root.Text = folder; Reload(); } }),
                ActionButton("刷新", Reload),recursive,archive,path,exact,regex), results,status,
            Row(ActionButton("添加所选", Accept, true), ActionButton("取消", () => Close())));
        query.TextChanged += (_, _) => Filter();
        recursive.Click += (_, _) => Reload();
        foreach (var box in new[] { archive, path, exact, regex }) box.Click += (_, _) => Filter();
        Opened += (_, _) => { query.Focus(); Reload(); };
        Closed += (_, _) => session.Dispose();
    }
}
