using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using WushiZip.Search;

namespace WushiZip;

public partial class FileSearchWindow : Window
{
    private const string All = "全部本地磁盘";
    private readonly SearchSession session;
    private readonly string[] drives;
    private string[] chosen = [];
    private string root = "";
    private static string last = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public static string[] Pick(Window owner)
    {
        var window = new FileSearchWindow { Owner = owner };
        return window.ShowDialog() == true ? window.chosen : [];
    }
    public FileSearchWindow()
    {
        InitializeComponent();
        session = new(Display, message => Status.Text = message);
        drives = DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady).Select(d => d.Name).ToArray();
        Scope.ItemsSource = new[] { All, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) }.Concat(drives);
        Scope.Text = last;
        Scope.DropDownClosed += (_, _) => Restart();
        Scope.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Restart(); Query.Focus(); } };
        Query.TextChanged += (_, _) => Filter();
        Recursive.Click += Refresh;
        foreach (var box in new[] { Archives, PathMode, MatchCase, RegexMode }) box.Click += (_, _) => Filter();
        Results.MouseDoubleClick += (s,e) => { if (ItemsControl.ContainerFromElement(Results, e.OriginalSource as DependencyObject) is DataGridRow) Accept(s,e); };
        PreviewKeyDown += (s,e) =>
        {
            if (e.Key == Key.Escape) Close();
            if (e.Key == Key.Enter && Results.IsKeyboardFocusWithin) { e.Handled = true; Accept(s,e); }
            if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) { Query.Focus(); Query.SelectAll(); }
        };
        Loaded += (_, _) => { Restart(); Query.Focus(); };
        Closed += (_, _) => session.Dispose();
    }
    private void Choose(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "选择搜索目录" };
        if (dialog.ShowDialog(this) == true) { Scope.Text = dialog.FolderName; Restart(); }
    }
    private void Refresh(object sender, RoutedEventArgs e) => Restart();
    private void Restart()
    {
        session.Dispose(); Results.ItemsSource = null;
        root = Scope.Text.Trim().Trim('"');
        if (root != All && (!Path.IsPathFullyQualified(root) || !Directory.Exists(root))) { Status.Text = "请选择有效的目录。"; return; }
        last = root;
        session.Reset(root == All ? drives : [root], Recursive.IsChecked == true);
        Filter();
    }
    private void Filter()
    {
        Results.ItemsSource = null;
        Example.Text = RegexMode.IsChecked == true ? SearchFilter.RegexHint : "示例：课程 *.zip  ·  分卷.00?";
        Status.Text = "正在查找…";
        session.Filter(new(Query.Text, PathMode.IsChecked == true, MatchCase.IsChecked == true, Archives.IsChecked == true, UseRegex: RegexMode.IsChecked == true));
    }
    private void Display(SearchResults result)
    {
        var previous = Results.SelectedItems.Cast<SearchHit>().ToHashSet();
        if (Results.Items.Count != result.Hits.Count || result.Scanned == 0)
        {
            Results.ItemsSource = result.Hits;
            foreach (var item in result.Hits.Where(previous.Contains)) Results.SelectedItems.Add(item);
        }
        Status.Text = $"{(result.Complete ? "已扫描" : "扫描中")} {result.Scanned:N0} · 匹配 {result.Total:N0}" +
            (result.Total > result.Hits.Count ? $"（显示前 {result.Hits.Count}）" : "") + (result.Skipped > 0 ? $" · 跳过 {result.Skipped} 个目录" : "");
    }
    private string[] Selected() => Results.SelectedItems.Cast<SearchHit>().Select(x => x.FullPath).ToArray();
    private void Accept(object? sender, RoutedEventArgs e)
    {
        chosen = Selected();
        if (chosen.Length == 0) { Status.Text = "请先选择结果，可按 Ctrl / Shift 多选。"; return; }
        if (chosen.Any(p => !File.Exists(p) && !Directory.Exists(p))) { Status.Text = "文件已移动或删除，请刷新索引。"; return; }
        DialogResult = true;
    }
    private void CopyPaths(object sender, RoutedEventArgs e)
    {
        try { if (Selected() is { Length: > 0 } paths) Clipboard.SetText(string.Join(Environment.NewLine, paths)); }
        catch (Exception ex) { Status.Text = ex.Message; }
    }
    private void Reveal(object sender, RoutedEventArgs e)
    {
        try { if (Results.SelectedItem is SearchHit hit) Process.Start("explorer.exe", $"/select,\"{hit.FullPath}\""); }
        catch (Exception ex) { Status.Text = ex.Message; }
    }
}
