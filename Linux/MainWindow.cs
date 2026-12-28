using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using System.Collections.ObjectModel;
using WushiZip.Core;

namespace WushiZip.Linux;

internal sealed class MainWindow : Workspace
{
    private readonly ObservableCollection<string> inputs = [];
    private readonly Dictionary<string, string> overrides = [];
    private readonly CheckBox volumes = new() { Content = "补齐同目录分卷", IsChecked = true };
    private readonly ListBox list = new() { SelectionMode = SelectionMode.Multiple };
    private readonly ComboBox format = new() { Width = 225 };
    private readonly ComboBox algorithm = new() { Width = 155 };
    private readonly ComboBox encoding = new() { Width = 180, ItemsSource = ZipPasswordEncoding.Choices.Select(c => "ZIP · " + c.Name).ToArray(), SelectedIndex = 0 };
    private readonly TextBox password = new() { Watermark = "统一解压密码（可选）", PasswordChar = '●', Width = 205 };
    private readonly TextBox enc = new() { Watermark = "ENC 独立解压密码", PasswordChar = '●', Width = 190 };
    private readonly TextBlock output = new() { Text = "输出到源文件所在目录", MaxWidth = 480, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBox details = new() { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Text = "添加或拖入文件。选择一组分卷后点「浏览归档」查看内容。" };
    private readonly ProgressBar progress = new() { Height = 5 };
    private readonly Button cancel;
    private readonly Grid body;
    private CancellationTokenSource? operation;
    private string? folder;
    private string Destination => folder ?? Path.GetDirectoryName(inputs[0]) ?? inputs[0];
    private static string Jobs => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "wushizip", "ZipJobs");
    private static readonly ArchiveKind[] Formats = Enum.GetValues<ArchiveKind>();
    public MainWindow()
    {
        Title = "wushiZIP · Linux"; Width = 950; Height = 790; MinWidth = 900; MinHeight = 660;
        Icon = new WindowIcon(Path.Combine(AppContext.BaseDirectory,"wushizip.png"));
        list.ItemsSource = inputs;
        format.ItemsSource = Formats.Select(k => k switch
        {
            ArchiveKind.Sfx => "Windows 自解压 EXE · 7Z", ArchiveKind.Enc => "ENC · SSE",
            ArchiveKind.Mp4 => "Steganographier · MP4", ArchiveKind.Mp4ZArchiver => "MP4 · ZArchiver",
            ArchiveKind.Apate => "Apate · MP4", ArchiveKind.Mkv => "MKV · 附件",
            _ => ArchiveService.Extension(k)[1..].ToUpperInvariant()
        }).ToArray();
        format.SelectedIndex = 0;
        algorithm.ItemsSource = FileChecksums.Algorithms; algorithm.SelectedItem = "SHA-256";
        var show = new CheckBox { Content = "显示密码" };
        show.Click += (_, _) => password.RevealPassword = enc.RevealPassword = show.IsChecked == true;
        cancel = ActionButton("取消任务", () => operation?.Cancel()); cancel.IsEnabled = false;
        body = Layout("Auto,Auto,*,Auto,Auto,Auto,Auto,Auto", new TextBlock { Text = "wushiZIP   /   文件与归档", FontSize = 24, FontWeight = FontWeight.Bold },
            Row(ActionButton("添加文件", PickFiles, true), ActionButton("添加文件夹", async () => { if (await ChooseFolder() is string dir) Add([dir]); }),
                ActionButton("查找文件", Find), ActionButton("移除所选", Remove), ActionButton("清空", () => { inputs.Clear(); overrides.Clear(); })),list,
            Row(ActionButton("输出目录", async () => { if (await ChooseFolder() is string dir) output.Text = folder = dir; }),
                ActionButton("恢复默认", () => { folder = null; output.Text = "输出到源文件所在目录"; }), output),
            Row(format, ActionButton("压缩与加密…", Create, true),algorithm,ActionButton("查看校验码", () => Run("hash")),
                ActionButton("生成清单", () => Run("manifest")), ActionButton("验证清单", () => Run("verify"))),
            Row(password, enc, encoding, show, volumes),
            Row(ActionButton("解压全部", () => Run("extract"), true),ActionButton("单独密码", SetPassword),
                PasswordWindow.Link(this, password, "统一密码本"), PasswordWindow.Link(this, enc, "ENC 密码本"),
                ActionButton("浏览归档 / 选择提取", () => Run("browse"))),
            Row(ActionButton("新建可暂停 ZIP 任务", () => Run("start")),ActionButton("继续 ZIP 任务", Resume),ActionButton("恢复损坏的 ZIP", () => Run("recover"))));
        body.Margin = new Thickness(0);
        Content = Layout("4*,Auto,Auto,*",body,progress,Row(cancel, ActionButton("复制结果", async () =>
        {
            try { if (Clipboard != null && !string.IsNullOrEmpty(details.Text)) await Clipboard.SetTextAsync(details.Text); }
            catch (Exception ex) { details.Text += "\n复制失败：" + ex.Message; }
        })),details);
        list.KeyDown += (_, e) => { if (e.Key is Key.Delete or Key.Back) Remove(); };
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.F && e.KeyModifiers == KeyModifiers.Control && operation == null) { e.Handled = true; Find(); }
        };
        DragDrop.SetAllowDrop(list, true);
        list.AddHandler(DragDrop.DropEvent, (_, e) => Add(e.DataTransfer.TryGetFiles()?.Select(f => f.TryGetLocalPath()).OfType<string>() ?? []));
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
    private void Remove() { foreach (var item in list.SelectedItems!.Cast<string>().ToArray()) { inputs.Remove(item); overrides.Remove(item); } }
    private async void SetPassword()
    {
        var paths = list.SelectedItems!.Cast<string>().ToArray();
        if (paths.Length == 0 && inputs.Count == 1) paths = [inputs[0]];
        if (paths.Length == 0) { details.Text = "请先选中要设置密码的文件。"; return; }
        var field = new TextBox { Watermark = "留空恢复统一密码", PasswordChar = '●', Text = paths.Length == 1 ? overrides.GetValueOrDefault(paths[0]) : "" };
        var show = new CheckBox { Content = "显示密码" };
        show.Click += (_, _) => field.RevealPassword = show.IsChecked == true;
        var dialog = new Window { Title = $"单独解压密码 · {paths.Length} 项", Width = 420, Height = 220, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        dialog.Content = Layout("Auto,Auto,Auto", field, Row(show, PasswordWindow.Link(dialog, field)), Row(ActionButton("应用", () => dialog.Close(true), true), ActionButton("取消", () => dialog.Close())));
        if (!await dialog.ShowDialog<bool>(this)) return;
        foreach (var path in paths) { if (string.IsNullOrEmpty(field.Text)) overrides.Remove(path); else overrides[path] = field.Text; }
        details.Text = $"已设置单独密码：{overrides.Count} 项。";
    }
    private async void Create()
    {
        if (inputs.Count == 0) { details.Text = "请先添加文件。"; return; }
        try
        {
            var kind = Formats[format.SelectedIndex];
            var options = await new PackageWindow(kind).ShowDialog<PackageOptions?>(this);
            if (options == null) return;
            var extension = ArchiveService.Extension(kind);
            var target = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions {
                Title = "保存压缩包", SuggestedFileName = (ArchiveService.IsSingleFile(kind) ? Path.GetFileName(inputs[0]) : "archive") + extension,
                SuggestedStartLocation = await StorageProvider.TryGetFolderFromPathAsync(new Uri(Destination)) });
            if (target?.TryGetLocalPath() is string path) Run("create", path.EndsWith(extension, StringComparison.OrdinalIgnoreCase) ? path : path + extension, options);
        }
        catch (Exception ex) { details.Text = ex.Message; }
    }
    private async void Resume()
    {
        try
        {
            var jobs = ZipJobs.Pending(Jobs);
            if (jobs.Count == 0) { details.Text = "没有未完成的 ZIP 任务。"; return; }
            var choices = new ListBox { ItemsSource = jobs.Select(j => j.Name + " · " + j.Id[..Math.Min(14, j.Id.Length)]).ToArray(), SelectedIndex = 0 };
            var dialog = new Window { Title = "选择未完成的 ZIP 任务", Width = 500, Height = 360, WindowStartupLocation = WindowStartupLocation.CenterOwner };
            dialog.Content = Layout("*,Auto", choices, ActionButton("继续解压到当前输出目录", () => dialog.Close(true), true));
            if (await dialog.ShowDialog<bool>(this) && choices.SelectedIndex >= 0) Run("resume", job: jobs[choices.SelectedIndex]);
        }
        catch (Exception ex) { details.Text = ex.Message; }
    }
    private async void Run(string command, string? target = null, PackageOptions? options = null, ZipJobs.Job? job = null)
    {
        if (inputs.Count == 0 && job == null && command is not ("manifest" or "verify")) { details.Text = "请先添加文件。"; return; }
        if (operation != null) return;
        using var current = new CancellationTokenSource();
        operation = current; cancel.IsEnabled = true; body.IsEnabled = false; progress.Value = 0; details.Text = "处理中…";
        cancel.Content = command is "start" or "resume" ? "暂停任务" : "取消任务";
        try
        {
            var files = inputs.ToArray();
            if (volumes.IsChecked == true && command is "extract" or "browse" or "start" or "recover")
                files = await Task.Run(() => ArchiveService.IncludeSiblingVolumes(files, current.Token), current.Token);
            var groups = files.GroupBy(Path.GetDirectoryName).SelectMany(ArchiveService.GroupInputs).ToArray();
            var key = password.Text; var encKey = enc.Text; int page = ZipPasswordEncoding.Choices[encoding.SelectedIndex].CodePage;
            var algo = (string)algorithm.SelectedItem!;
            var reporter = new Progress<ArchiveProgress>(p => { if (operation == current) { progress.Value = p.Percent; details.Text = p.Message; } });
            var token = current.Token;
            if (command is "manifest" or "verify")
            {
                if (command == "manifest")
                {
                    var root = (await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "选择文件夹，在其中生成包含子目录的校验码清单" })).FirstOrDefault()?.TryGetLocalPath();
                    if (root == null) { details.Text = "已取消选择。"; return; }
                    details.Text = "已保存：" + await Task.Run(() => ChecksumManifest.CreateAsync(root, algo, reporter, token), token);
                }
                else
                {
                    var path = (await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "选择校验码清单，以清单所在目录为基准" })).FirstOrDefault()?.TryGetLocalPath();
                    if (path == null) { details.Text = "已取消选择。"; return; }
                    await using var stream = File.OpenRead(path);
                    var report = await Task.Run(() => ChecksumManifest.VerifyAsync(stream, Path.GetDirectoryName(path)!, algo, reporter, token), token);
                    details.Text = report.ToString();
                }
                progress.Value = 100;
                return;
            }
            if (command is "browse" or "start" or "recover")
            {
                var chosen = list.SelectedItem as string;
                var group = chosen == null ? groups.First() : groups.First(g => g.Paths.Contains(chosen));
                if (chosen == null && groups.Length > 1) throw new IOException("请选中要处理的归档或其中一个分卷。");
                if (group.Error != null) throw new IOException(group.Error);
                if (group.Paths.Any(Directory.Exists)) throw new IOException("请选择归档文件。");
                var destination = folder ?? Path.GetDirectoryName(group.Paths[0])!;
                if (command == "browse")
                {
                    var secret = group.ResolvePassword(overrides, encKey, key);
                    using var snapshot = await ImportedFile.CopyGroupAsync(group.Paths, p => Task.FromResult<Stream>(File.OpenRead(p)), Path.GetTempPath(), token);
                    var browser = await BrowserWindow.OpenAsync(snapshot, destination, secret, page, token);
                    details.Text = await browser.ShowDialog<string?>(this) ?? "已关闭浏览。";
                    return;
                }
                if (!group.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) throw new IOException("此操作仅支持未加密 ZIP。");
                using var merged = group.Paths.Length == 1 && group.Name == Path.GetFileName(group.Paths[0]) ? null :
                    await ImportedFile.CopyGroupAsync(group.Paths, p => Task.FromResult<Stream>(File.OpenRead(p)), Path.GetTempPath(), token);
                await using var source = File.OpenRead(merged?.Path ?? group.Paths[0]);
                if (command == "recover")
                {
                    var recovered = await Task.Run(() => ZipJobs.RecoverAsync(source, destination, reporter, token), token);
                    details.Text = $"已恢复 {recovered.Files.Count} 项，跳过 {recovered.Skipped.Count} 项。\n" + string.Join("\n", recovered.Files);
                    return;
                }
                job = await Task.Run(() => ZipJobs.CreateAsync(source, group.Name, Jobs, token), token);
            }
            if (job != null)
            {
                var destination = folder ?? await ChooseFolder();
                if (destination == null) { details.Text = "已保存任务，可点「继续 ZIP 任务」选择输出目录。"; return; }
                var filesOut = await Task.Run(() => ZipJobs.RunAsync(job, reporter, token, destination), token);
                details.Text = $"续解压完成：{filesOut.Count} 项。\n" + string.Join("\n", filesOut);
                return;
            }
            details.Text = await Task.Run(async () =>
            {
                if (options != null)
                {
                    await using var stub = options.Kind == ArchiveKind.Sfx ? File.OpenRead(Path.Combine(AppContext.BaseDirectory, "7z.sfx")) : null;
                    var created = await ArchiveService.CreatePackageAsync(files, target!, options with { SfxModule = stub }, reporter, token);
                    return "已创建：" + string.Join("\n", created);
                }
                var lines = new List<string>();
                if (command == "extract")
                {
                    foreach (var group in groups)
                    {
                        token.ThrowIfCancellationRequested();
                        try
                        {
                            var secret = group.ResolvePassword(overrides, encKey, key);
                            var root = Path.Combine(folder ?? Path.GetDirectoryName(group.Paths[0])!, group.Name + ".extracted");
                            if (Directory.Exists(root) || File.Exists(root)) throw new IOException("目标已存在：" + root);
                            int count = 0;
                            await FileTransfer.StageAsync(root, async stage =>
                            {
                                count = (await ArchiveService.ExtractGroupAsync(group, stage, reporter, token, secret, page)).Count;
                            }, token);
                            lines.Add($"已解压 {count} 项：{root}");
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException) { lines.Add(group.Name + "：" + ex.Message); }
                    }
                }
                else foreach (string file in ChecksumManifest.Files(files, token).Distinct(StringComparer.Ordinal))
                {
                    token.ThrowIfCancellationRequested();
                    lines.Add($"{await FileChecksums.ComputeAsync(file, algo, token)}  {file}");
                }
                return string.Join("\n", lines);
            }, token);
            progress.Value = 100;
        }
        catch (OperationCanceledException) { details.Text = job == null ? "已停止任务。" : "已暂停，点「继续 ZIP 任务」恢复。"; }
        catch (Exception error) { details.Text = error.Message; }
        finally { operation = null; cancel.IsEnabled = false; cancel.Content = "取消任务"; body.IsEnabled = true; }
    }
}
