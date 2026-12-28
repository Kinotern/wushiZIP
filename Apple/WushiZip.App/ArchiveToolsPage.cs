using WushiZip.Core;
using WushiZip.Search;

namespace WushiZip.App;

internal sealed class ArchiveToolsPage : ContentPage
{
    private const int PageSize = 30;
    private readonly Label message = new() { Text = "先选归档查看内容，或直接选文件计算校验码。", MaxLines = 4, LineBreakMode = LineBreakMode.TailTruncation, TextColor = Color.FromArgb("#424865") };
    private readonly Label location = new() { TextColor = Color.FromArgb("#303750"), FontAttributes = FontAttributes.Bold };
    private readonly VerticalStackLayout entries = new() { Spacing = 4 };
    private readonly VerticalStackLayout commands = new() { Spacing = 10 };
    private readonly Picker algorithm = new() { Title = "校验算法" };
    private readonly Button reveal = ActionButton("显示密码");
    private readonly Entry password = new() { Placeholder = "加密归档密码（如需要）", IsPassword = true };
    private readonly ZipEncodingPicker zipEncoding = new() { IsVisible = false };
    private readonly ProgressBar progress = new() { IsVisible = false };
    private readonly Button stop = ActionButton("取消任务");
    private readonly Button export = ActionButton("导出选中内容", true);
    private readonly Button reclaim = ActionButton("解压整个 ZIP，逐步释放浏览缓存");
    private readonly Label reclaimHint = new() { Text = "支持未加密 ZIP / ZIP64。只释放导入的副本，原包保留，结束或取消后关闭当前浏览。", FontSize = 13, TextColor = Color.FromArgb("#626985") };
    private readonly Button share = ActionButton("分享最近导出的文件");
    private readonly Button save = ActionButton("保存到文件夹（保留目录结构）");
    private string? exportRoot;
    private readonly Entry search = new() { Placeholder = "在此目录及子目录查找，如 *.pdf", ReturnType = ReturnType.Search,
        IsSpellCheckEnabled = false, IsTextPredictionEnabled = false, ClearButtonVisibility = ClearButtonVisibility.WhileEditing };
    private readonly CheckBox regex = new(), exact = new(), matchPath = new();
    private readonly Button select = ActionButton("全选本目录");
    private readonly Button up = ActionButton("上一级");
    private readonly Button previous = ActionButton("上一页");
    private readonly Button next = ActionButton("下一页");
    private readonly VerticalStackLayout browserPanel = new() { Spacing = 6, IsVisible = false };
    private readonly ScrollView scroll = new();
    private ImportedFile? archive;
    private ArchiveBrowser? browser;
    private ArchiveService.TarIndex? tarIndex;
    private int page;
    private CancellationTokenSource? active;
    private bool leaving;
    private bool resumable;
    private string[] sharedFiles = [];

    private readonly IReadOnlyList<ArchiveService.InputGroup> inputs;
    private readonly Func<ArchiveService.InputGroup, string?> resolve;

    public ArchiveToolsPage(IReadOnlyList<ArchiveService.InputGroup> inputs, Func<ArchiveService.InputGroup, string?> resolve, int encodingIndex)
    {
        this.inputs = inputs;
        this.resolve = resolve;
        if (encodingIndex >= 0) zipEncoding.SelectedIndex = encodingIndex;
        Title = "归档工具";
        BackgroundColor = Color.FromArgb("#F5F6FA");
        foreach (string item in FileChecksums.Algorithms) algorithm.Items.Add(item);
        algorithm.SelectedIndex = 0;
        var choose = ActionButton("浏览单个归档", true);
        var parts = ActionButton("浏览分卷（选齐所有卷）");
        parts.Clicked += async (_, _) => await RunAsync("浏览分卷", token => BrowseAsync(true, token));
        var imported = ActionButton("浏览待处理列表中的归档", true);
        imported.IsVisible = inputs.Count > 0;
        imported.Clicked += async (_, _) => await RunAsync("浏览归档", BrowseImportedAsync);
        reveal.Clicked += (_, _) =>
        {
            password.IsPassword = !password.IsPassword;
            reveal.Text = password.IsPassword ? "显示密码" : "隐藏密码";
        };
        var checksum = ActionButton("快速查看校验码（可多选）");
        var generate = ActionButton("生成文件夹清单");
        var verify = ActionButton("验证校验码清单");
        generate.Clicked += async (_, _) => await RunAsync("生成清单", token => ManifestAsync(false, token));
        verify.Clicked += async (_, _) => await RunAsync("验证清单", token => ManifestAsync(true, token));
        var resume = ActionButton("新建或继续 ZIP 解压任务");
        var recover = ActionButton("从损坏的 ZIP 中恢复完好文件");
        var find = ActionButton("查找", true);
        var reset = ActionButton("返回目录");
        find.Clicked += async (_, _) => await RunAsync("查找", SearchAsync);
        search.Completed += async (_, _) => await RunAsync("查找", SearchAsync);
        regex.CheckedChanged += (_, e) => search.Placeholder = e.Value ? SearchFilter.RegexHint : "在此目录及子目录查找，如 *.pdf";
        reset.Clicked += (_, _) => Navigate(browser!.Folder);
        var clear = ActionButton("清空选择");
        choose.Clicked += async (_, _) => await RunAsync("浏览归档", token => BrowseAsync(false, token));
        export.Clicked += async (_, _) => await RunAsync("导出", ExportAsync);
        reclaim.Clicked += async (_, _) => await RunAsync("解压并释放缓存", ReleaseAsync);
        checksum.Clicked += async (_, _) => await RunAsync("文件校验", ChecksumAsync);
        resume.Clicked += async (_, _) => await RunAsync("ZIP 任务", ResumeAsync);
        recover.Clicked += async (_, _) => await RunAsync("ZIP 恢复", RecoverAsync);
        share.Clicked += async (_, _) => await RunAsync("分享", ShareAsync);
        save.Clicked += async (_, _) => await RunAsync("保存", async token =>
        {
            if (exportRoot != null && await FolderAccess.SaveAsync(exportRoot, token) is string target)
                message.Text = "已保存到：" + target;
        });
        save.IsVisible = share.IsVisible = false;
        select.Clicked += (_, _) => { browser!.SelectVisible(); Render(); };
        clear.Clicked += (_, _) => { browser!.Select("", false); Render(); };
        up.Clicked += (_, _) => { string folder = browser!.Folder; Navigate(folder[..Math.Max(0, folder.LastIndexOf('/'))]); };
        previous.Clicked += (_, _) => { page--; Render(); };
        next.Clicked += (_, _) => { page++; Render(); };
        stop.IsVisible = false;
        stop.Clicked += (_, _) => { stop.IsEnabled = false; active?.Cancel(); message.Text = resumable ? "正在暂停…" : "正在取消…"; };
        browserPanel.Add(location);
        browserPanel.Add(search);
        browserPanel.Add(new ScrollView { Orientation = ScrollOrientation.Horizontal, Content = new HorizontalStackLayout
        {
            Children = { FileSearchPage.Option(regex, "正则表达式"), FileSearchPage.Option(exact,"区分大小写"), FileSearchPage.Option(matchPath,"匹配相对路径") }
        } });
        browserPanel.Add(Row(find, reset));
        browserPanel.Add(Row(up, select, clear));
        browserPanel.Add(export);
        browserPanel.Add(reclaim);
        browserPanel.Add(reclaimHint);
        browserPanel.Add(Row(previous, next));
        browserPanel.Add(entries);
        commands.Add(save);
        commands.Add(share);
        commands.Add(password);
        commands.Add(reveal);
        password.TextChanged += (_, _) => archive?.ClearPreview();
        zipEncoding.SelectedIndexChanged += (_, _) => archive?.ClearPreview();
        commands.Add(zipEncoding);
        commands.Add(imported);
        commands.Add(Row(choose, parts));
        commands.Add(browserPanel);
        commands.Add(new BoxView { HeightRequest = 1, Color = Color.FromArgb("#D9DBEB") });
        commands.Add(algorithm);
        commands.Add(checksum);
        commands.Add(Row(generate, verify));
        commands.Add(new Label { Text = "生成时会将清单写入所选文件夹，包含子目录。验证时先选清单，再选清单对应的文件夹。", FontSize = 13, TextColor = Color.FromArgb("#626985") });
        commands.Add(resume);
        commands.Add(recover);
        commands.Add(new Label { Text = "适用于未加密 ZIP。续解压会保存快照，需要完整目录。恢复时若目录损坏，会按文件头依次读取，遇到无法辨认的条目即停止，只保留校验通过的文件。", FontSize = 13, TextColor = Color.FromArgb("#626985") });
        scroll.Content = commands;
        var layout = new Grid { Padding = 16, RowSpacing = 10, RowDefinitions = { new(GridLength.Auto), new(GridLength.Star) } };
        layout.Add(new VerticalStackLayout { Spacing = 6, Children = { message, progress, stop } }, 0, 0);
        layout.Add(scroll, 0, 1);
        Content = layout;
    }

    private static Button ActionButton(string text, bool primary = false) => new()
    {
        Text = text, BackgroundColor = Color.FromArgb(primary ? "#525EDA" : "#E5E8F5"),
        TextColor = primary ? Colors.White : Color.FromArgb("#303750"), CornerRadius = 10,
        Padding = new Thickness(6, 10), FontSize = 14, MinimumHeightRequest = 44
    };

    private static Grid Row(params Button[] buttons)
    {
        var row = new Grid { ColumnSpacing = 6 };
        foreach (var button in buttons)
        {
            row.ColumnDefinitions.Add(new(GridLength.Star));
            row.Add(button, row.ColumnDefinitions.Count - 1, 0);
        }
        return row;
    }

    protected override void OnNavigatedFrom(NavigatedFromEventArgs args)
    {
        leaving = true;
        if (active is null) archive?.Dispose();
        else active.Cancel();
        base.OnNavigatedFrom(args);
    }

    private async Task RunAsync(string action, Func<CancellationToken, Task> run)
    {
        if (active is not null || leaving) return;
        using var operation = new CancellationTokenSource();
        active = operation;
        commands.IsEnabled = false;
        stop.Text = "取消任务";
        stop.IsVisible = stop.IsEnabled = true;
        progress.Progress = 0;
        string old = message.Text ?? "";
        message.Text = action + "…";
        try
        {
            await run(operation.Token);
            if (message.Text == action + "…") message.Text = old;
        }
        catch (OperationCanceledException) { message.Text = resumable ? "ZIP 解压已暂停，下次可继续。" : action + "已取消。"; }
        catch (Exception error) { message.Text = action + "失败：" + error.Message; }
        finally
        {
            active = null;
            resumable = false;
            progress.IsVisible = stop.IsVisible = false;
            commands.IsEnabled = true;
            if (leaving) archive?.Dispose();
        }
    }

    private IProgress<ArchiveProgress> Reporter(CancellationToken token)
    {
        progress.IsVisible = true;
        return new Progress<ArchiveProgress>(value =>
        {
            if (active?.Token != token || token.IsCancellationRequested) return;
            progress.Progress = value.Percent / 100.0;
            message.Text = value.Message + $"（{value.Percent}%）";
        });
    }

    private async Task BrowseAsync(bool multiple, CancellationToken token)
    {
        var picked = await FileImport.PickAsync(multiple, token);
        if (picked.Length == 0) return;
        if (picked.Select(file => file.DirectoryName).Distinct().Count() != 1)
            throw new IOException("请从同一个目录选择分卷。");
        var files = new Dictionary<string, FileImport>();
        foreach (var file in picked)
            if (!files.TryAdd(file.FileName, file)) throw new IOException("请移除重复的文件：" + file.FileName);
        message.Text = "正在读取归档…";
        var reporter = Reporter(token);
        var candidate = await ImportedFile.CopyGroupAsync(files.Keys, (name, output) => files[name].ReadAsync(async path =>
        {
            using var input = File.OpenRead(path);
            await ImportedFile.CopyPartAsync(input, output, name, reporter, token);
            return true;
        }, token), Path.Combine(FileSystem.CacheDirectory, "archive-tools"), token);
        await OpenAsync(candidate, password.Text, token);
    }

    private async Task<ArchiveService.InputGroup?> PickGroupAsync(bool zipOnly)
    {
        var groups = inputs.Where(g => !zipOnly || g.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (!zipOnly && groups.Length == 1) return groups[0];
        if (groups.Length == 0) return null;
        string[] names = groups.Select((g, i) => $"{i + 1}. {g.Name}" + (g.Paths.Length > 1 ? $" · {g.Paths.Length} 卷" : "")).ToArray();
        const string picker = "从系统文件选择器添加";
        string? choice = await DisplayActionSheetAsync("选择待处理归档", "取消", null, zipOnly ? [picker, .. names] : names);
        if (choice == picker) return null;
        int index = Array.IndexOf(names, choice);
        if (index < 0) throw new OperationCanceledException();
        return groups[index];
    }

    private Task<ImportedFile> CopyGroupAsync(ArchiveService.InputGroup group, CancellationToken token) =>
        ImportedFile.CopyLocalGroupAsync(group, Path.Combine(FileSystem.CacheDirectory, "archive-tools"), Reporter(token), token);

    private async Task BrowseImportedAsync(CancellationToken token)
    {
        if (await PickGroupAsync(false) is not { } group) return;
        var key = resolve(group);
        if (string.IsNullOrEmpty(key)) key = password.Text;
        await OpenAsync(await CopyGroupAsync(group, token), key, token);
    }

    private async Task OpenAsync(ImportedFile candidate, string? key, CancellationToken token)
    {
        try
        {
            var index = candidate.Path.EndsWith(".tar", StringComparison.OrdinalIgnoreCase)
                ? await ArchiveService.TarIndex.OpenAsync(candidate.Path, token) : null;
            var items = index?.Items ?? await ArchiveService.ListAsync(candidate.Path, key, token);
            var model = await Task.Run(() => new ArchiveBrowser(items), token);
            token.ThrowIfCancellationRequested();
            reclaim.IsVisible = reclaimHint.IsVisible = candidate.Path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
                && items.Count > 0 && !items.Any(item => item.Encrypted);
            archive?.Dispose();
            archive = candidate;
            password.IsPassword = true;
            reveal.Text = "显示密码";
            password.Text = key;
            zipEncoding.IsVisible = ArchiveService.IsZipContainer(candidate.Path) || Path.GetExtension(candidate.Path).ToLowerInvariant() is ".mp4" or ".mkv";
            tarIndex = index;
            browser = model;
        }
        finally { if (archive != candidate) candidate.Dispose(); }
        page = 0;
        search.Text = "";
        browserPanel.IsVisible = true;
        Render();
        message.Text = $"{browser.Count} 个条目。点文件夹进入，点“预览”只打开该文件。勾选后可跨目录导出。";
    }

    private async Task SearchAsync(CancellationToken token)
    {
        if (browser is not { } model) return;
        if (string.IsNullOrEmpty(search.Text)) { Navigate(model.Folder); return; }
        var filter = new SearchFilter(search.Text, matchPath.IsChecked, exact.IsChecked, UseRegex: regex.IsChecked);
        await Task.Run(() => model.Search(filter, token), token);
        page = 0;
        Render();
        message.Text = $"匹配 {model.Rows.Count} 个文件。已选项目会跨搜索保留。";
    }

    private void Navigate(string folder)
    {
        try { browser!.Navigate(folder); search.Text = ""; page = 0; Render(); message.Text = "已返回目录，保留原有选择。"; }
        catch (Exception error) { message.Text = error.Message; }
    }

    private void Render()
    {
        var model = browser!;
        entries.Clear();
        int pages = Math.Max(1, (model.Rows.Count + PageSize - 1) / PageSize);
        location.Text = $"{Path.GetFileName(archive!.Path)}/{model.Folder}  ·  {page + 1}/{pages} 页";
        select.Text = model.Searching ? "全选匹配项" : "全选本目录";
        if (model.Searching) location.Text += $" · {model.Rows.Count} 个匹配";
        up.IsEnabled = model.Folder.Length != 0;
        previous.IsEnabled = page > 0;
        next.IsEnabled = page + 1 < pages;
        export.IsEnabled = model.SelectedCount > 0;
        export.Text = $"导出选中内容（{model.SelectedCount}）";
        foreach (var row in model.Rows.Skip(page * PageSize).Take(PageSize))
        {
            var check = new CheckBox { IsChecked = row.Selected == row.Count, VerticalOptions = LayoutOptions.Center };
            SemanticProperties.SetDescription(check, "选择 " + row.Name);
            check.CheckedChanged += (_, args) =>
            {
                model.Select(row.Path, args.Value);
                if (row.Directory) Render();
                else
                {
                    export.IsEnabled = model.SelectedCount > 0;
                    export.Text = $"导出选中内容（{model.SelectedCount}）";
                }
            };
            string info = row.Directory ? $"文件夹 · 已选 {row.Selected}/{row.Count}  ›" : row.Size?.ToString("N0") + (row.Size is null ? "大小未知" : " 字节");
            var label = new Label { Text = row.Name + "\n" + info + (row.Encrypted ? " · 加密" : ""), TextColor = Color.FromArgb("#414761"), FontSize = 14, VerticalOptions = LayoutOptions.Center };
            var tap = new TapGestureRecognizer();
            tap.Tapped += (_, _) => { if (row.Directory) Navigate(row.Path); else check.IsChecked = !check.IsChecked; };
            label.GestureRecognizers.Add(tap);
            var line = new Grid { ColumnDefinitions = { new(GridLength.Auto), new(GridLength.Star) }, ColumnSpacing = 6, MinimumHeightRequest = 48 };
            line.Add(check, 0, 0);
            line.Add(label, 1, 0);
            if (!row.Directory && row.Size is >= 0 and <= ImportedFile.PreviewLimit && CanPreview(row.Name))
            {
                var preview = ActionButton("预览");
                SemanticProperties.SetDescription(preview, "预览 " + row.Name);
                preview.Clicked += async (_, _) => await RunAsync("预览", token => PreviewAsync(row, token));
                line.ColumnDefinitions.Add(new(GridLength.Auto));
                line.Add(preview, 2, 0);
            }
            entries.Add(line);
        }
    }

    private static bool CanPreview(string name) => Path.GetExtension(name).ToLowerInvariant() is
        ".txt" or ".md" or ".json" or ".xml" or ".csv" or ".log" or ".pdf" or ".png" or ".jpg" or
        ".jpeg" or ".gif" or ".webp" or ".bmp" or ".mp3" or ".mp4" or ".mkv" or ".wav" or ".flac" or ".ogg" or ".mov";

    private Task<IReadOnlyList<string>> ReadSelectionAsync(string root, Func<string, bool> selection, CancellationToken token)
    {
        var index = tarIndex;
        string path = archive!.Path;
        string? key = password.Text;
        int zipPage = zipEncoding.CodePage;
        var reporter = Reporter(token);
        return Task.Run(() => index != null ? index.ExportAsync(root, selection, reporter, token)
            : ArchiveService.ExtractAsync(path, root, reporter, token, key, selection, zipPage), token);
    }

    private async Task PreviewAsync(ArchiveBrowser.Row row, CancellationToken token)
    {
        if (archive == null || row.Size is not long length) return;
        try
        {
            string file = await archive.PreviewAsync(row.Path, length, ReadSelectionAsync, token);
            token.ThrowIfCancellationRequested();
            stop.IsVisible = false;
            if (!await Launcher.Default.OpenAsync(new OpenFileRequest(row.Name, new ReadOnlyFile(file))))
                throw new IOException("系统无法打开此类型，请勾选并导出文件。");
            message.Text = "已打开 " + row.Name + "，仅缓存最近一次预览。";
        }
        catch
        {
            archive.ClearPreview();
            throw;
        }
    }

    private async Task ReleaseAsync(CancellationToken token)
    {
        if (archive is null) return;
        if (!await DisplayAlertAsync("解压整个 ZIP", "将解压全部条目并逐步释放浏览缓存。原包不会修改。取消后需重新选择归档，不能续解压。", "全部解压", "返回")) return;
        token.ThrowIfCancellationRequested();
        var copy = archive;
        var reporter = Reporter(token);
        string root = Path.Combine(FileSystem.AppDataDirectory, "Extracted");
        try
        {
            var files = await Task.Run(() => copy.ExtractAndReleaseAsync(root, reporter, token));
            Publish(files, "已释放浏览缓存，解压完成", ResultFolder(root, files));
        }
        finally
        {
            archive = null;
            zipEncoding.IsVisible = false;
            browser = null;
            entries.Clear();
            browserPanel.IsVisible = false;
        }
    }

    private async Task ExportAsync(CancellationToken token)
    {
        if (archive is null || browser is null || browser.SelectedCount == 0) return;
        var selection = browser.CaptureSelection();
        string root = Path.Combine(FileSystem.AppDataDirectory, "Extracted", "selected-" + Guid.NewGuid().ToString("N"));
        try
        {
            var files = await ReadSelectionAsync(root, selection, token);
            token.ThrowIfCancellationRequested();
            Publish(files, "导出完成", root);
        }
        catch
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
            throw;
        }
    }

    private static string? ResultFolder(string parent, IReadOnlyList<string> files) => files.Count == 0 ? null :
        Path.Combine(parent, Path.GetRelativePath(parent, files[0]).Split(Path.DirectorySeparatorChar)[0]);

    private void Publish(IReadOnlyList<string> files, string title, string? root)
    {
        exportRoot = root;
        save.IsVisible = Directory.Exists(root);
        sharedFiles = files.ToArray(); share.IsVisible = files.Count > 0;
        message.Text = $"{title}：{files.Count} 个文件。";
    }

    private async Task ChecksumAsync(CancellationToken token)
    {
        var files = await FileImport.PickAsync(true, token);
        if (files is not { Length: > 0 }) return;
        string selected = algorithm.SelectedItem?.ToString() ?? "SHA-256";
        var values = new List<string>();
        progress.IsVisible = true;
        foreach (var file in files)
        {
            token.ThrowIfCancellationRequested();
            message.Text = $"正在校验 {values.Count + 1}/{files.Length}：{file.FileName}";
            var value = await file.ReadAsync(async path =>
            {
                using var input = File.OpenRead(path);
                return await FileChecksums.ComputeAsync(input, selected, token, file.FileName);
            }, token);
            values.Add(files.Length == 1 ? value : $"{value} *{file.FileName}");
            progress.Progress = (double)values.Count / files.Length;
        }
        token.ThrowIfCancellationRequested();
        stop.IsVisible = false;
        message.Text = $"{files.Length} 个文件 · {selected} 校验完成。";
        var summary = files.Length == 1 ? files[0].FileName + "\n" + values[0] : string.Join("\n", values.Take(10)) + (files.Length > 10 ? "\n仅显示前 10 项，可复制全部。" : "");
        if (await DisplayAlertAsync(selected, summary, "复制全部", "关闭"))
        {
            await Clipboard.Default.SetTextAsync(string.Join("\n", values));
            message.Text = selected + " 校验码已复制。";
        }
    }

    private async Task ManifestAsync(bool verify, CancellationToken token)
    {
        var selected = algorithm.SelectedItem?.ToString() ?? "SHA-256";
        var file = verify ? (await FileImport.PickAsync(false, token)).FirstOrDefault() : null;
        if (verify && file == null) return;
        var reporter = Reporter(token);
        string? report = null;
        await FolderAccess.UseAsync(async root =>
        {
            if (file == null)
            {
                report = "已保存：" + await Task.Run(() => ChecksumManifest.CreateAsync(root, selected, reporter, token), token);
                return;
            }
            report = await file.ReadAsync(async path =>
            {
                using var stream = File.OpenRead(path);
                return (await ChecksumManifest.VerifyAsync(stream, root, selected, reporter, token)).ToString();
            }, token);
        }, token);
        if (report == null || token.IsCancellationRequested) return;
        message.Text = report;
        stop.IsVisible = false;
        if (await DisplayAlertAsync(selected, report, "复制结果", "关闭")) await Clipboard.Default.SetTextAsync(report);
    }

    private async Task<T?> UseZipAsync<T>(Func<Stream, string, Task<T>> run, CancellationToken token) where T : class
    {
        var group = await PickGroupAsync(true);
        token.ThrowIfCancellationRequested();
        if (group == null)
        {
            var picked = (await FileImport.PickAsync(false, token)).FirstOrDefault();
            if (picked == null) return null;
            return await picked.ReadAsync(async path =>
            {
                using var stream = File.OpenRead(path);
                return await run(stream, picked.FileName);
            }, token);
        }
        if (group.Error != null) throw new IOException(group.Error);
        using var joined = group.Paths.Length == 1 && Path.GetFileName(group.Paths[0]) == group.Name ? null : await CopyGroupAsync(group, token);
        await using var source = File.OpenRead(joined?.Path ?? group.Paths[0]);
        return await run(source, group.Name);
    }

    private async Task RecoverAsync(CancellationToken token)
    {
        var reporter = Reporter(token);
        string parent = Path.Combine(FileSystem.AppDataDirectory, "Extracted");
        var result = await UseZipAsync((input, _) => Task.Run(() => ZipJobs.RecoverAsync(input, parent, reporter, token), token), token);
        if (result == null) return;
        var recovered = ResultFolder(parent, result.Files);
        Publish(result.Files, result.FromLocalHeaders ? "目录已损坏，按本地文件头恢复" : "恢复完成", recovered == null ? null : Path.Combine(recovered, "files"));
        if (result.FromLocalHeaders)
        {
            message.Text += "无法确认是否已找回全部文件。";
            return;
        }
        if (result.Skipped.Count > 0)
            message.Text += $" 跳过 {result.Skipped.Count} 个损坏或不支持的条目：" + string.Join("、", result.Skipped.Take(3)) + (result.Skipped.Count > 3 ? "…" : "");
    }

    private async Task ResumeAsync(CancellationToken token)
    {
        string root = Path.Combine(FileSystem.AppDataDirectory, "ZipJobs");
        var pending = ZipJobs.Pending(root);
        ZipJobs.Job? job = null;
        if (pending.Count != 0)
        {
            string[] names = pending.Select((item, index) => $"{index + 1}. {item.Name}").ToArray();
            var choice = await DisplayActionSheetAsync("选择未完成的任务", "返回", null, ["新建 ZIP 任务", .. names]);
            int index = Array.IndexOf(names, choice);
            if (index >= 0) job = pending[index];
            else if (choice != "新建 ZIP 任务") return;
        }
        if (job is null)
        {
            message.Text = "正在保存续解压快照…";
            job = await UseZipAsync((input, name) => Task.Run(() => ZipJobs.CreateAsync(input, name, root, token), token), token);
            if (job == null) return;
        }
        resumable = true;
        stop.Text = "暂停 ZIP 解压";
        var reporter = Reporter(token);
        var files = await Task.Run(() => ZipJobs.RunAsync(job, reporter, token), token);
        Publish(files, "ZIP 解压完成", job.Output);
    }

    private async Task ShareAsync(CancellationToken token)
    {
        stop.IsVisible = false;
        var files = sharedFiles.Where(File.Exists).Select(path => new ShareFile(path)).ToList();
        if (files.Count == 0) { message.Text = "没有可分享的导出结果。"; return; }
        await Share.Default.RequestAsync(new ShareMultipleFilesRequest { Title = "分享归档文件", Files = files });
    }
}
