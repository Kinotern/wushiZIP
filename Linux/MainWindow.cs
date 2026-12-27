using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using System.Collections.ObjectModel;
using WushiZip.Core;

namespace WushiZip.Linux;

internal sealed class MainWindow : Workspace
{
    private readonly ObservableCollection<string> inputs = [];
    private readonly ListBox list = new() { SelectionMode = SelectionMode.Multiple };
    private readonly ComboBox format = new() { Width = 160 };
    private readonly ComboBox algorithm = new() { Width = 170 };
    private readonly TextBox password = new() { Watermark = "密码（可选）", PasswordChar = '●', Width = 220 };
    private readonly TextBox volume = new() { Watermark = "分卷 MiB（可选）", Width = 150 };
    private readonly TextBlock output = new() { Text = "输出到首个文件所在目录", MaxWidth = 540, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBox details = new() { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Text = "添加文件或查找本地目录，可多选。分卷请一次选齐。" };
    private readonly ProgressBar progress = new() { Height = 5 };
    private readonly Button cancel;
    private readonly Grid body;
    private CancellationTokenSource? operation;
    private string? folder;

    public MainWindow()
    {
        Title = "wushiZIP · Linux"; Width = 940; Height = 740; MinWidth = 790; MinHeight = 610;
        Icon = new WindowIcon(Path.Combine(AppContext.BaseDirectory,"wushizip.png"));
        list.ItemsSource = inputs;
        format.ItemsSource = Enum.GetValues<ArchiveKind>().Where(k => k != ArchiveKind.Sfx).ToArray();
        format.SelectedItem = ArchiveKind.Zip;
        algorithm.ItemsSource = FileChecksums.Algorithms;
        algorithm.SelectedItem = "SHA-256";
        cancel = ActionButton("取消任务", () => operation?.Cancel()); cancel.IsEnabled = false;
        body = Layout("Auto,Auto,*,Auto,Auto,Auto", new TextBlock { Text = "wushiZIP   /   文件与归档", FontSize = 24, FontWeight = FontWeight.Bold },
            Row(ActionButton("添加文件", PickFiles, true), ActionButton("添加文件夹", async () => { if (await ChooseFolder() is string dir) Add([dir]); }),
                ActionButton("查找文件", Find), ActionButton("移除所选", Remove), ActionButton("清空", inputs.Clear)),list,
            Row(ActionButton("输出目录", async () => { if (await ChooseFolder() is string dir) output.Text = folder = dir; }),output),
            Row(format,password,volume,ActionButton("创建压缩包", Create, true)),
            Row(ActionButton("解压全部", () => Run("extract"), true),ActionButton("查看归档目录", () => Run("list")),algorithm,ActionButton("计算校验码", () => Run("hash"))));
        body.Margin = new Thickness(0);
        Content = Layout("4*,Auto,Auto,*",body,progress,cancel,details);
        list.KeyDown += (_, e) => { if (e.Key is Avalonia.Input.Key.Delete or Avalonia.Input.Key.Back) Remove(); };
        Closing += (_, e) => { if (operation != null) { e.Cancel = true; operation.Cancel(); } };
    }
    internal void Add(IEnumerable<string> paths)
    {
        foreach (var path in paths.Where(p => File.Exists(p) || Directory.Exists(p)).Select(Path.GetFullPath))
            if (!inputs.Contains(path)) inputs.Add(path);
    }
    private async void PickFiles() => Add((await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { AllowMultiple = true }))
        .Select(f => f.TryGetLocalPath()).OfType<string>());
    private async void Find() => Add(await new SearchWindow().ShowDialog<string[]?>(this) ?? []);
    private void Remove() { foreach (var item in list.SelectedItems!.Cast<string>().ToArray()) inputs.Remove(item); }
    private string Destination => folder ?? Path.GetDirectoryName(inputs[0]) ?? inputs[0];
    private async void Create()
    {
        if (inputs.Count == 0) { details.Text = "请先添加文件。"; return; }
        var kind = (ArchiveKind)format.SelectedItem!;
        var extension = ArchiveService.Extension(kind);
        var target = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions {
            Title = "保存压缩包", SuggestedFileName = "archive" + extension,
            SuggestedStartLocation = await StorageProvider.TryGetFolderFromPathAsync(new Uri(Destination)) });
        if (target?.TryGetLocalPath() is string path) Run("create", path.EndsWith(extension, StringComparison.OrdinalIgnoreCase) ? path : path + extension);
    }
    private async void Run(string command, string? target = null)
    {
        if (inputs.Count == 0) { details.Text = "请先添加文件。"; return; }
        if (operation != null) return;
        using var current = new CancellationTokenSource();
        operation = current; cancel.IsEnabled = true; body.IsEnabled = false; progress.Value = 0; details.Text = "处理中…";
        try
        {
            var files = inputs.ToArray(); var key = password.Text ?? "";
            var kind = (ArchiveKind)format.SelectedItem!;
            var algo = (string)algorithm.SelectedItem!;
            var destination = Destination;
            long mib = 0;
            if (command == "create" && !string.IsNullOrWhiteSpace(volume.Text) && (!long.TryParse(volume.Text, out mib) || mib <= 0))
                throw new IOException("分卷大小请填写正整数，或留空。 ");
            var reporter = new Progress<ArchiveProgress>(p => { if (operation == current) { progress.Value = p.Percent; details.Text = p.Message; } });
            var token = current.Token;
            details.Text = await Task.Run(async () =>
            {
                if (command == "create")
                {
                    string? cover = ArchiveService.IsVideo(kind) ? Path.Combine(AppContext.BaseDirectory, kind == ArchiveKind.Mkv ? "cover.mkv" : "cover.mp4") : null;
                    var options = new PackageOptions(kind, Password: key, VolumeSize: checked(mib * 1048576), Cover: cover);
                    return "已创建：" + string.Join("\n", await ArchiveService.CreatePackageAsync(files, target!, options, reporter, token));
                }
                var lines = new List<string>();
                if (command == "extract")
                {
                    foreach (var dir in files.GroupBy(Path.GetDirectoryName))
                    foreach (var group in ArchiveService.GroupInputs(dir))
                    {
                        token.ThrowIfCancellationRequested();
                        if (group.Error != null) throw new IOException(group.Error);
                        var root = Path.Combine(destination, group.Name + ".extracted");
                        if (Directory.Exists(root) || File.Exists(root)) throw new IOException("目标已存在：" + root);
                        var extracted = await ArchiveService.ExtractGroupAsync(group, root, reporter, token, key);
                        lines.Add($"已解压 {extracted.Count} 项：{root}");
                    }
                }
                else foreach (string file in files)
                {
                    token.ThrowIfCancellationRequested();
                    if (command == "hash") lines.Add($"{await FileChecksums.ComputeAsync(file, algo, token)}  {file}");
                    else
                    {
                        lines.Add(file);
                        var items = await ArchiveService.ListAsync(file, key, token);
                        lines.AddRange(items.Select(i => $"{i.Path}   {i.Size:N0}"));
                    }
                }
                return string.Join("\n", lines);
            }, token);
            progress.Value = 100;
        }
        catch (OperationCanceledException) { details.Text = "已停止任务。"; }
        catch (Exception error) { details.Text = error.Message; }
        finally { operation = null; cancel.IsEnabled = false; body.IsEnabled = true; }
    }
}
