using WushiZip.Core;

namespace WushiZip.App;

public sealed partial class MainPage : ContentPage
{
    private readonly List<ImportedFile> imports = new();
    private readonly Dictionary<ImportedFile, string> filePasswords = new();
    private readonly List<string> results = new();
    private string? resultRoot;
    private readonly List<Button> operationButtons = new();
    private readonly VerticalStackLayout fileList = new() { Spacing = 8 };
    private readonly Picker formatPicker = new() { Title = "压缩格式" };
    private readonly Picker levelPicker = new() { Title = "压缩级别" };
    private readonly Picker sevenMethod = new() { Title = "7Z 编码" };
    private SevenMethod[] methods = Enum.GetValues<SevenMethod>();
    private bool showingSfx, changingMethods;
    private SevenMethod CurrentMethod => methods[Math.Max(0, sevenMethod.SelectedIndex)];
    private readonly Picker zipMethod = new() { Title = "ZIP 编码" };
    private readonly ZipEncodingPicker createEncoding = new();
    private readonly ZipEncodingPicker extractEncoding = new() { IsVisible = false };
    private readonly Picker lpaqLevel = new() { Title = "LPAQ1 内存级别" };
    private readonly Picker solid = new() { Title = "固实数据大小" };
    private readonly Picker filter = new() { Title = "预处理" };
    private readonly Picker encryption = new() { Title = "7Z 加密算法" };
    private readonly Picker protectNames = new() { Items = { "加密内容和文件名", "仅加密内容" }, SelectedIndex = 0 };
    private readonly Entry threads = new() { Placeholder = "线程数 1–64，留空自动", Keyboard = Keyboard.Numeric };
    private readonly Entry dictionary = new() { Keyboard = Keyboard.Numeric };
    private readonly Entry quality = new() { Keyboard = Keyboard.Numeric };
    private readonly Button advanced = MakeButton("展开 7Z 高级设置", "#313C70");
    private readonly VerticalStackLayout sevenOptions = new() { Spacing = 8, IsVisible = false };
    private readonly Label formatHint = new() { FontSize = 13, TextColor = Color.FromArgb("#626985") };
    private static readonly ArchiveKind[] Formats = Enum.GetValues<ArchiveKind>();
    private ArchiveKind Format => Formats[Math.Max(0, formatPicker.SelectedIndex)];
    private readonly Entry outputName = new() { Text = "wushiZIP-archive", Placeholder = "压缩包名称" };
    private readonly Entry extractionPassword = new() { Placeholder = "统一解压密码", IsPassword = true, ClearButtonVisibility = ClearButtonVisibility.WhileEditing };
    private readonly Entry encPassword = new() { Placeholder = "ENC 独立解压密码（留空用统一密码）", IsPassword = true };
    private readonly Entry createPassword = new() { IsPassword = true, IsTextPredictionEnabled = false, IsSpellCheckEnabled = false };
    private readonly Button creationShelf;
    private readonly Entry volume = new() { Placeholder = "分卷大小：100M、1G 或字节数，留空不分卷" };
    private readonly Picker encVersion = new() { Title = "ENC 版本", Items = { "SSE v4 · BLAKE3", "SSE v3 · BLAKE2b" }, SelectedIndex = 0 };
    private readonly Picker encAlgorithm = new() { Title = "ENC 加密算法" };
    private readonly VerticalStackLayout packageSettings = new() { Spacing = 8 };
    private readonly Grid createPasswordRow = new() { ColumnSpacing = 8, ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) } };
    private readonly Button coverButton = MakeButton("选择 MP4 封面（可选）", "#313C70");
    private ImportedFile? cover;
    private readonly ProgressBar progress = new() { Progress = 0 };
    private readonly Button cancelButton = MakeButton("取消任务", "#E8EAF3");
    private readonly Label importStatus = new() { TextColor = Color.FromArgb("#303750"), MaxLines = 3 };
    private readonly ProgressBar importProgress = new();
    private readonly VerticalStackLayout importPanel = new() { Spacing = 6, IsVisible = false };

    private CancellationTokenSource? activeOperation;
    private readonly Label status = new() { Text = "支持 ENC、MP4、7Z 自解压 EXE 等格式。处理完成后可通过分享导出。" };

    public MainPage()
    {
        Title = "wushiZIP";
        BackgroundColor = Color.FromArgb("#F5F6FA");
        foreach (var kind in Formats) formatPicker.Items.Add(kind switch
        {
            ArchiveKind.SevenZip => "7Z",
            ArchiveKind.Sfx => "Windows 自解压 EXE · 7Z",
            ArchiveKind.Enc => "ENC · Paranoia / SSE",
            ArchiveKind.Mp4 => "Steganographier · MP4",
            ArchiveKind.Mp4ZArchiver => "Steganographier · MP4 ZArchiver",
            ArchiveKind.Apate => "Apate · MP4",
            ArchiveKind.Mkv => "Steganographier · MKV 附件",
            _ => ArchiveService.Extension(kind)[1..].ToUpperInvariant()
        });
        foreach (string item in ArchiveService.EncAlgorithms) encAlgorithm.Items.Add(item);
        encAlgorithm.SelectedIndex = 0;
        var show = MakeButton("显示", "#313C70");
        show.Clicked += (_, _) =>
        {
            createPassword.IsPassword = !createPassword.IsPassword;
            show.Text = createPassword.IsPassword ? "显示" : "隐藏";
        };
        createPasswordRow.Add(createPassword, 0, 0);
        createPasswordRow.Add(show, 1, 0);
        coverButton.Clicked += async (_, _) => await ChooseCoverAsync();
        foreach (string method in Enum.GetNames<SevenMethod>()) sevenMethod.Items.Add(method == "Copy" ? "Copy · 仅存储" : method);
        sevenMethod.SelectedIndex = 0;
        sevenMethod.SelectedIndexChanged += (_, _) => { if (!changingMethods) { quality.Text = dictionary.Text = ""; RefreshFormat(); } };
        foreach (string value in CompressionRules.SolidChoices) solid.Items.Add("固实大小 · " + (value == "Auto" ? "自动" : value));
        foreach (string value in ArchiveService.SevenEncryption) encryption.Items.Add("加密 · " + value);
        foreach (string value in CompressionRules.Filters)
            filter.Items.Add("预处理 · " + (value switch { "Auto" => "自动", "off" => "关闭", _ => value }));
        filter.SelectedIndex = solid.SelectedIndex = encryption.SelectedIndex = 0;
        advanced.Clicked += (_, _) =>
        {
            sevenOptions.IsVisible = !sevenOptions.IsVisible;
            advanced.Text = sevenOptions.IsVisible ? "收起 7Z 高级设置" : "展开 7Z 高级设置";
        };
        quality.TextChanged += (_, _) => RefreshFormat();
        encryption.SelectedIndexChanged += (_, _) => RefreshFormat();
        createPassword.TextChanged += (_, _) => RefreshFormat();
        sevenOptions.Add(solid);
        sevenOptions.Add(filter);
        sevenOptions.Add(quality);
        sevenOptions.Add(dictionary);
        sevenOptions.Add(threads);
        sevenOptions.Add(encryption);
        sevenOptions.Add(protectNames);
        packageSettings.Add(sevenMethod);
        foreach (var method in Enum.GetNames<ZipMethod>()) zipMethod.Items.Add("ZIP 编码 · " + method);
        zipMethod.SelectedIndex = 0;
        zipMethod.SelectedIndexChanged += (_, _) => RefreshFormat();
        packageSettings.Add(zipMethod);
        for (int i = 0; i <= ArchiveService.LpaqLimit; i++) lpaqLevel.Items.Add($"内存级别 {i} · 约 {3 + (3 << i)} MiB");
        lpaqLevel.SelectedIndex = Math.Min(1, lpaqLevel.Items.Count - 1);
        packageSettings.Add(lpaqLevel);
        packageSettings.Add(advanced);
        packageSettings.Add(sevenOptions);
        packageSettings.Add(encVersion);
        packageSettings.Add(encAlgorithm);
        packageSettings.Add(createPasswordRow);
        creationShelf = PasswordShelfPage.Link(this, createPassword, "压缩密码本 · 保存或填入");
        packageSettings.Add(creationShelf);
        packageSettings.Add(createEncoding);
        packageSettings.Add(coverButton);
        packageSettings.Add(volume);
        foreach (var level in new[] { "快速压缩", "标准压缩", "高压缩率" }) levelPicker.Items.Add(level);
        levelPicker.SelectedIndex = 1;
        formatPicker.SelectedIndexChanged += (_, _) => RefreshFormat();
        formatPicker.SelectedIndex = 0;

        var heading = new Label { Text = "wushiZIP", FontSize = 30, FontAttributes = FontAttributes.Bold, TextColor = Color.FromArgb("#202548") };
        var subtitle = new Label { Text = "iOS / macOS · 压缩、解压和归档工具", FontSize = 14, TextColor = Color.FromArgb("#626985") };
        var addButton = MakeButton("添加文件", "#5A66E8");
        var multiButton = MakeButton("多选 / 分卷", "#313C70");
        operationButtons.Add(multiButton);
        multiButton.Clicked += async (_, _) => await AddFilesAsync(true);
        var stopImport = MakeButton("取消导入", "#313C70");
        stopImport.Clicked += (_, _) => activeOperation?.Cancel();
        importPanel.Add(importStatus);
        importPanel.Add(importProgress);
        importPanel.Add(stopImport);
        var addFolder = MakeButton("添加文件夹压缩", "#313C70");
        addFolder.Clicked += async (_, _) => await AddFolderAsync();
        var saveFolder = MakeButton("保存最近结果到文件夹（保留目录结构）", "#313C70");
        saveFolder.Clicked += async (_, _) => await SaveFolderAsync();
        operationButtons.AddRange([addFolder, saveFolder]);
        var searchButton = MakeButton("查找文件 · 选择目录", "#313C70");
        searchButton.Clicked += async (_, _) => await Navigation.PushAsync(new FileSearchPage(files =>
        {
            imports.AddRange(files);
            RefreshFileList();
            SetStatus($"已添加 {files.Count} 个文件。");
        }));
        operationButtons.Add(searchButton);
        var removeButton = MakeButton("清空列表", "#E8EAF3");
        removeButton.TextColor = Color.FromArgb("#303750");
        addButton.Clicked += async (_, _) => await AddFilesAsync(false);
        removeButton.Clicked += (_, _) =>
        {
            if (activeOperation is not null) return;
            foreach (var file in imports) file.Dispose();
            imports.Clear();
            filePasswords.Clear();
            RefreshFileList();
            SetStatus("文件列表已清空。");
        };

        var actionRow = new Grid { ColumnSpacing = 6, ColumnDefinitions = { new(GridLength.Star), new(GridLength.Star), new(GridLength.Star) } };
        foreach (var button in new[] { addButton, multiButton, removeButton })
        {
            button.Padding = new Thickness(3, 10);
            button.FontSize = 14;
            actionRow.Add(button, actionRow.Children.Count);
        }
        var extractButton = MakeButton("解压所选文件", "#313C70");
        var compressButton = MakeButton("创建压缩包", "#5A66E8");
        var shareButton = MakeButton("分享最近结果", "#E8EAF3");
        var toolsButton = MakeButton("浏览归档、校验、恢复与续解压", "#E8EAF3");
        toolsButton.TextColor = Color.FromArgb("#303750");
        toolsButton.Clicked += async (_, _) =>
        {
            var groups = ImportedFile.GroupImports(imports.Where(file => File.Exists(file.Path)));
            var keys = filePasswords.ToDictionary(item => item.Key.Path, item => item.Value);
            await Navigation.PushAsync(new ArchiveToolsPage(groups, group => group.ResolvePassword(keys, encPassword.Text, extractionPassword.Text), extractEncoding.SelectedIndex));
        };
        var passwordVisibilityButton = new Button { Text = "显示", FontSize = 12, Padding = new Thickness(10, 6), BackgroundColor = Color.FromArgb("#E8EAF3"), TextColor = Color.FromArgb("#303750"), CornerRadius = 8, VerticalOptions = LayoutOptions.Center };
        operationButtons.Add(passwordVisibilityButton);
        passwordVisibilityButton.Clicked += (_, _) =>
        {
            extractionPassword.IsPassword = !extractionPassword.IsPassword;
            encPassword.IsPassword = extractionPassword.IsPassword;
            passwordVisibilityButton.Text = extractionPassword.IsPassword ? "显示" : "隐藏";
        };
        var passwordRow = new Grid { ColumnSpacing = 8, ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) } };
        passwordRow.Add(extractionPassword, 0); passwordRow.Add(passwordVisibilityButton, 1);
        var generalShelf = PasswordShelfPage.Link(this, extractionPassword, "统一密码本");
        var encShelf = PasswordShelfPage.Link(this, encPassword, "ENC 密码本");
        operationButtons.AddRange([generalShelf, encShelf]);
        shareButton.TextColor = Color.FromArgb("#303750");
        operationButtons.AddRange(new[] { addButton, removeButton, compressButton, extractButton, shareButton, toolsButton });
        cancelButton.TextColor = Color.FromArgb("#303750");
        cancelButton.IsVisible = false;
        cancelButton.Clicked += (_, _) => activeOperation?.Cancel();
        extractButton.Clicked += async (_, _) => await ExtractAsync();
        compressButton.Clicked += async (_, _) => await CompressAsync();
        shareButton.Clicked += async (_, _) => await ShareResultsAsync();

        var card = new VerticalStackLayout
        {
            Spacing = 14, Padding = 18, BackgroundColor = Colors.White,
            Children =
            {
                new Label { Text = "待处理文件", FontSize = 18, FontAttributes = FontAttributes.Bold, TextColor = Color.FromArgb("#262B45") },
                actionRow, importPanel, addFolder, searchButton, fileList,
                new BoxView { HeightRequest = 1, Color = Color.FromArgb("#E9EAF1") },
                new Label { Text = "压缩设置", FontAttributes = FontAttributes.Bold, TextColor = Color.FromArgb("#262B45") },
                formatPicker, formatHint, levelPicker, packageSettings, outputName, compressButton,
                new Label { Text = "解压设置 · 查找文件可补齐同目录数字分卷，直接添加请选齐", FontSize = 13, TextColor = Color.FromArgb("#626985") },
                passwordRow, encPassword, new HorizontalStackLayout { Spacing = 8, Children = { generalShelf, encShelf } },
                extractEncoding, extractButton, progress, cancelButton, status, saveFolder, shareButton, toolsButton
            }
        };
        Content = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Padding = new Thickness(20, 28), Spacing = 8,
                Children = { heading, subtitle, new BoxView { HeightRequest = 10, Opacity = 0 }, card }
            }
        };
        RefreshFileList();
    }

    private static Button MakeButton(string text, string background) => new()
    {
        Text = text, BackgroundColor = Color.FromArgb(background), TextColor = Colors.White,
        CornerRadius = 12, Padding = new Thickness(14, 11), FontAttributes = FontAttributes.Bold
    };

    private async Task AddFolderAsync()
    {
        if (activeOperation != null) return;
        var operation = BeginOperation();
        try
        {
            var area = Path.Combine(FileSystem.CacheDirectory, "inbox");
            await FolderAccess.UseAsync(async path =>
            {
                SetStatus("正在导入整个文件夹…");
                var copy = await Task.Run(() => ImportedFile.CopyFolderAsync(path, area, operation.Token), operation.Token);
                imports.Add(copy);
                RefreshFileList();
                SetStatus("已添加文件夹：" + Path.GetFileName(copy.Path));
            }, operation.Token);
        }
        catch (OperationCanceledException) { SetStatus("已取消导入。"); }
        catch (Exception ex) { SetStatus("导入文件夹失败：" + ex.Message); }
        finally { EndOperation(operation); }
    }

    private async Task SaveFolderAsync()
    {
        if (activeOperation != null) return;
        if (!Directory.Exists(resultRoot)) { SetStatus("还没有可保存的结果。"); return; }
        var operation = BeginOperation();
        try
        {
            var target = await FolderAccess.SaveAsync(resultRoot, operation.Token);
            SetStatus(target == null ? "已取消保存。" : "已保存到：" + target);
        }
        catch (OperationCanceledException) { SetStatus("已取消保存。"); }
        catch (Exception ex) { SetStatus("保存失败：" + ex.Message); }
        finally { EndOperation(operation); }
    }

    // Cold launches can deliver URLs before the MAUI window exists. Do not interrupt
    // an active task or discard edits on a subpage to display a new document.
    private static readonly Queue<FileImport[]> pending = new();
    private static MainPage? visiblePage;

    internal static bool OpenDocuments(IEnumerable<UIKit.UIOpenUrlContext> contexts)
    {
        var documents = contexts.Select(c => c.Url).Where(url => url.IsFileUrl && url.Path != null)
            .Select(url => new FileImport(url)).ToArray();
        if (documents.Length == 0) return false;
        pending.Enqueue(documents);
        visiblePage?.ScheduleImport();
        return true;
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        visiblePage = this;
        ScheduleImport();
    }

    protected override void OnDisappearing()
    {
        if (visiblePage == this) visiblePage = null;
        base.OnDisappearing();
    }

    private void ScheduleImport()
    {
        if (pending.Count == 0) return;
        Dispatcher.Dispatch(async () =>
        {
            if (visiblePage == this && activeOperation == null && pending.TryDequeue(out var files))
                await AddFilesAsync(false, files);
        });
    }

    private async Task AddFilesAsync(bool multiple, FileImport[]? documents = null)
    {
        if (activeOperation is not null) return;
        var operation = BeginOperation();
        try
        {
            var picked = documents ?? await FileImport.PickAsync(multiple, operation.Token);
            if (picked.Length == 0) return;
            cancelButton.IsVisible = false;
            importPanel.IsVisible = true;
            int added = 0;
            foreach (var file in picked)
            {
                int index = added;
                importStatus.Text = $"正在读取 {index + 1}/{picked.Length}：{file.FileName}…";
                importProgress.Progress = (double)index / picked.Length;
                var reporter = new Progress<ArchiveProgress>(p =>
                {
                    if (activeOperation != operation || operation.IsCancellationRequested || index != added) return;
                    importProgress.Progress = (index + p.Percent / 100.0) / picked.Length;
                    importStatus.Text = $"导入 {index + 1}/{picked.Length} · {p.Percent}% · {p.Message}";
                });
                imports.Add(await file.CopyAsync("inbox", operation.Token, reporter));
                added++;
            }
            SetStatus($"已添加 {added} 个文件。");
        }
        catch (OperationCanceledException) { SetStatus("已停止导入，已添加的文件仍可使用。"); }
        catch (Exception error)
        {
            SetStatus("添加文件失败：" + error.Message);
            await DisplayAlertAsync("添加文件失败", error.Message + "\n也可点“查找文件”选择所在目录后添加。", "知道了");
        }
        finally { importPanel.IsVisible = false; EndOperation(operation); RefreshFileList(); }
    }

    private async Task ChooseCoverAsync()
    {
        if (activeOperation != null) return;
        var operation = BeginOperation();
        try
        {
            if (cover != null)
            {
                var choice = await DisplayActionSheetAsync("视频封面", "取消", null, "更换封面", "恢复默认");
                if (choice == "恢复默认")
                {
                    cover.Dispose();
                    cover = null;
                    RefreshFormat();
                    return;
                }
                if (choice != "更换封面") return;
            }
            string type = Format == ArchiveKind.Mkv ? "MKV" : "MP4";
            var file = (await FileImport.PickAsync(false, operation.Token)).FirstOrDefault();
            if (file == null) return;
            if (!file.FileName.EndsWith("." + type, StringComparison.OrdinalIgnoreCase)) throw new IOException($"请选择 {type} 视频。");
            var replacement = await file.CopyAsync("covers", operation.Token);
            cover?.Dispose();
            cover = replacement;
            coverButton.Text = "封面：" + file.FileName + " · 更换或重置";
        }
        catch (OperationCanceledException) { SetStatus("已取消选择封面。"); }
        catch (Exception error) { SetStatus("导入封面失败：" + error.Message); }
        finally { EndOperation(operation); }
    }

    private void RefreshFormat()
    {
        if (changingMethods) return;
        var kind = Format;
        if (showingSfx != (kind == ArchiveKind.Sfx))
        {
            changingMethods = true;
            var previous = CurrentMethod;
            showingSfx = kind == ArchiveKind.Sfx;
            methods = Enum.GetValues<SevenMethod>().Where(m => !showingSfx || CompressionRules.SfxMethod(m.ToString())).ToArray();
            sevenMethod.Items.Clear();
            foreach (var methodName in methods) sevenMethod.Items.Add(methodName == SevenMethod.Copy ? "Copy · 仅存储" : methodName.ToString());
            sevenMethod.SelectedIndex = Math.Max(0, Array.IndexOf(methods, previous));
            if (previous != CurrentMethod) quality.Text = dictionary.Text = "";
            int oldFilter = filter.SelectedIndex;
            filter.Items.Clear();
            foreach (string value in CompressionRules.Filters.Where(f => !showingSfx || CompressionRules.SfxFilter(f)))
                filter.Items.Add("预处理 · " + (value switch { "Auto" => "自动", "off" => "关闭", _ => value }));
            filter.SelectedIndex = oldFilter >= 0 && oldFilter < filter.Items.Count ? oldFilter : 0;
            changingMethods = false;
        }
        sevenMethod.IsVisible = kind is ArchiveKind.SevenZip or ArchiveKind.Sfx;
        zipMethod.IsVisible = kind is ArchiveKind.Zip or ArchiveKind.ZipX or ArchiveKind.Enc || ArchiveService.IsVideo(kind);
        advanced.IsVisible = sevenMethod.IsVisible;
        if (!advanced.IsVisible)
        {
            sevenOptions.IsVisible = false;
            advanced.Text = "展开 7Z 高级设置";
        }
        string method = CurrentMethod.ToString();
        var range = CompressionRules.QualityRange(method);
        quality.IsVisible = threads.IsVisible = range.Max != 0;
        quality.Placeholder = $"编码质量 {range.Min}–{range.Max}，留空使用压缩级别";
        int maximum = CompressionRules.DictionaryMaximum(method);
        dictionary.IsVisible = maximum > 0;
        dictionary.Placeholder = $"字典 1–{maximum} MiB，留空自动";
        encryption.IsVisible = protectNames.IsVisible = !string.IsNullOrEmpty(createPassword.Text);
        lpaqLevel.IsVisible = kind == ArchiveKind.TarLpaq1;
        levelPicker.IsVisible = kind is not (ArchiveKind.Tar or ArchiveKind.TarBzip2 or ArchiveKind.Bzip2 or ArchiveKind.TarLpaq1 or ArchiveKind.Wim)
            && !(zipMethod.IsVisible && (ZipMethod)zipMethod.SelectedIndex == ZipMethod.Copy)
            && !(sevenMethod.IsVisible && (range.Max == 0 || !string.IsNullOrWhiteSpace(quality.Text)));
        bool video = ArchiveService.IsVideo(kind);
        bool enc = kind == ArchiveKind.Enc;
        encVersion.IsVisible = encAlgorithm.IsVisible = enc;
        creationShelf.IsVisible = createPasswordRow.IsVisible = ArchiveService.CanEncrypt(kind);
        createEncoding.IsVisible = zipMethod.IsVisible && !enc && !string.IsNullOrEmpty(createPassword.Text);
        createPassword.Placeholder = enc ? "ENC 加密密码（必填）" : sevenMethod.IsVisible ? "7Z 密码（留空不加密）" : "AES-256 密码（留空不加密）";
        coverButton.IsVisible = video;
        if (video)
        {
            string type = kind == ArchiveKind.Mkv ? "MKV" : "MP4";
            coverButton.Text = cover != null && cover.Path.EndsWith("." + type, StringComparison.OrdinalIgnoreCase)
                ? "封面：" + Path.GetFileName(cover.Path) + " · 更换或重置" : $"选择 {type} 封面（可选）";
        }
        volume.IsVisible = kind != ArchiveKind.Sfx;
        bool single = ArchiveService.IsSingleFile(kind);
        formatHint.IsVisible = single || video || enc || kind is ArchiveKind.Sfx or ArchiveKind.SevenZip;
        formatHint.Text = enc ? "ZIP 编码用于压缩内部文件，SSE 加密整个归档。兼容旧软件建议选 Deflate。"
            : video ? "密码用于加密内层 ZIP，视频封面仍可查看。" : kind == ArchiveKind.Sfx
            ? "生成 Windows 自解压文件。此设备可直接解包。"
            : kind == ArchiveKind.SevenZip ? "填入密码后可在高级设置中选择加密算法和文件名保护。"
            : "此格式只能压缩一个文件。多个文件请选择 ZIP 或 TAR 系列。";
        outputName.IsVisible = !single;
        if (sevenMethod.IsVisible && encryption.IsVisible && encryption.SelectedIndex > 0)
            formatHint.Text = "扩展加密要求解压端支持同一种算法。要兼容旧版 7-Zip，请选 AES256。";
    }

    private void RefreshFileList()
    {
        extractEncoding.IsVisible = ImportedFile.GroupImports(imports)
            .Any(group => ArchiveService.IsZipContainer(group.Name) || Path.GetExtension(group.Name).ToLowerInvariant() is ".mp4" or ".mkv");
        fileList.Children.Clear();
        foreach (var file in imports)
        {
            string path = file.Path;
            var row = new Grid { ColumnSpacing = 6, VerticalOptions = LayoutOptions.Center, ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto), new(GridLength.Auto) } };
            bool directory = Directory.Exists(path);
            row.Add(new Label { Text = (directory ? "文件夹 · " : "") + Path.GetFileName(path), TextColor = Color.FromArgb("#414761"), LineBreakMode = LineBreakMode.MiddleTruncation, VerticalOptions = LayoutOptions.Center }, 0);
            var remove = new Button { Text = "移除", FontSize = 12, Padding = new Thickness(8, 3), BackgroundColor = Color.FromArgb("#F0F1F7"), TextColor = Color.FromArgb("#424865"), CornerRadius = 8 };
            var key = new Button { Text = filePasswords.ContainsKey(file) ? "已设密码" : "单独密码", FontSize = 12, Padding = new Thickness(8, 3), BackgroundColor = Color.FromArgb("#E8EAF3"), TextColor = Color.FromArgb("#313C70"), CornerRadius = 8 };
            key.Clicked += async (_, _) =>
            {
                if (activeOperation != null) return;
                var editor = new FilePasswordPage(Path.GetFileName(path), filePasswords.GetValueOrDefault(file), value =>
                {
                    if (string.IsNullOrEmpty(value)) filePasswords.Remove(file);
                    else filePasswords[file] = value;
                    RefreshFileList();
                });
                await Navigation.PushAsync(editor);
            };
            remove.Clicked += (_, _) =>
            {
                if (activeOperation is not null) return;
                imports.Remove(file);
                filePasswords.Remove(file);
                file.Dispose();
                RefreshFileList();
            };
            if (!directory) row.Add(key, 1);
            row.Add(remove, 2);
            fileList.Children.Add(row);
        }
        if (imports.Count == 0) fileList.Children.Add(new Label { Text = "还没有添加文件。", TextColor = Color.FromArgb("#8A8FA2") });
    }

    private async Task ExtractAsync()
    {
        if (imports.Count == 0) { SetStatus("请先添加支持的压缩文件。"); return; }
        if (imports.Any(item => Directory.Exists(item.Path))) { SetStatus("文件夹用于创建压缩包，请先移除文件夹再解压。"); return; }
        CancellationTokenSource operation = BeginOperation();
        string? extractionRoot = null;
        try
        {
            results.Clear(); progress.Progress = 0;
            extractionRoot = Path.Combine(FileSystem.AppDataDirectory, "Extracted",
                DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(extractionRoot);
            resultRoot = extractionRoot;
            var failures = new List<string>();
            var groups = ImportedFile.GroupImports(imports);
            int zipPage = extractEncoding.CodePage;
            var overrides = filePasswords.ToDictionary(item => item.Key.Path, item => item.Value);
            for (int i = 0; i < groups.Count; i++)
            {
                var group = groups[i];
                string target = Path.Combine(extractionRoot, Path.GetFileNameWithoutExtension(group.Name) + "-" + (i + 1));
                var reporter = new Progress<ArchiveProgress>(value => { if (activeOperation != operation || operation.IsCancellationRequested) return; progress.Progress = value.Percent / 100.0; SetStatus(value.Message); });
                try
                {
                    string? password = group.ResolvePassword(overrides, encPassword.Text, extractionPassword.Text);
                    SetStatus("正在处理：" + group.Name);
                    results.AddRange(await Task.Run(() => ArchiveService.ExtractGroupAsync(group, target, reporter,
                        operation.Token, password, zipPage), operation.Token));
                }
                catch (OperationCanceledException)
                {
                    try { if (Directory.Exists(target)) Directory.Delete(target, recursive: true); } catch { }
                    throw;
                }
                catch (Exception error)
                {
                    try { if (Directory.Exists(target)) Directory.Delete(target, recursive: true); } catch { }
                    failures.Add(group.Name + "：" + error.Message);
                }
            }
            if (failures.Count > 0) SetStatus($"处理完成：成功输出 {results.Count} 个文件，失败 {failures.Count} 个。{string.Join("；", failures)}");
            else if (results.Count == 0) SetStatus("解压完成，压缩包里没有可分享的普通文件。");
            else SetStatus($"解压完成：{results.Count} 个文件。点“分享最近结果”保存或打开。");
        }
        catch (OperationCanceledException)
        {
            SetStatus($"解压已取消；已完成的 {results.Count} 个文件仍可分享。");
        }
        catch (Exception error)
        {
            string detail = !string.IsNullOrEmpty(extractionPassword.Text)
                || error is System.Security.Cryptography.CryptographicException
                ? "（密码错误、缺失或压缩包损坏）" : string.Empty;
            SetStatus("解压失败" + detail + "；已完成的文件仍保留：" + error.Message);
        }
        finally
        {
            if (results.Count == 0 && extractionRoot != null) TryRemoveEmpty(extractionRoot);
            EndOperation(operation);
        }
    }

    private static void TryRemoveEmpty(string folder)
    {
        try { Directory.Delete(folder); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private async Task CompressAsync()
    {
        if (imports.Count == 0) { SetStatus("请先添加待压缩文件。"); return; }
        CancellationTokenSource operation = BeginOperation();
        string? folder = null;
        ImportedFile? defaultCover = null;
        try
        {
            progress.Progress = 0;
            ArchiveKind kind = Format;
            var level = levelPicker.SelectedIndex switch
            {
                0 => System.IO.Compression.CompressionLevel.Fastest,
                2 => System.IO.Compression.CompressionLevel.SmallestSize,
                _ => System.IO.Compression.CompressionLevel.Optimal
            };
            string ext = ArchiveService.Extension(kind);
            string name = string.IsNullOrWhiteSpace(outputName.Text) ? "wushiZIP-archive" : Path.GetFileName(outputName.Text.Trim());
            if (name.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) name = name[..^ext.Length];
            if (ArchiveService.IsSingleFile(kind))
            {
                if (imports.Count != 1) throw new IOException(formatHint.Text);
                name = Path.GetFileName(imports[0].Path);
            }
            if (string.IsNullOrWhiteSpace(name) || name is "." or ".." || name.Contains(':') || name.Contains('\\'))
                throw new IOException("请输入有效的压缩包名称。");
            long size = kind == ArchiveKind.Sfx ? 0 : ArchiveParts.ParseSize(volume.Text ?? "");
            string key = ArchiveService.CanEncrypt(kind) ? createPassword.Text ?? "" : "";
            int version = encVersion.SelectedIndex == 1 ? 3 : 4;
            int algorithm = encAlgorithm.SelectedIndex;
            string coverExt = kind == ArchiveKind.Mkv ? ".mkv" : ".mp4";
            string? video = ArchiveService.IsVideo(kind) && cover?.Path.EndsWith(coverExt, StringComparison.OrdinalIgnoreCase) == true ? cover.Path : null;
            if (video == null && kind is ArchiveKind.Mp4 or ArchiveKind.Mp4ZArchiver or ArchiveKind.Mkv)
            {
                await using var asset = await FileSystem.OpenAppPackageFileAsync("cover" + coverExt);
                defaultCover = await ImportedFile.CopyAsync(asset, "cover" + coverExt, FileSystem.CacheDirectory, operation.Token);
                video = defaultCover.Path;
            }
            await using var stub = kind == ArchiveKind.Sfx ? await FileSystem.OpenAppPackageFileAsync("7z.sfx") : null;
            var options = new PackageOptions(kind, level, key, size, version, algorithm, video, stub, CurrentMethod);
            if (zipMethod.IsVisible) options = options with { ZipCodec = (ZipMethod)zipMethod.SelectedIndex,
                ZipPasswordCodePage = createEncoding.IsVisible ? createEncoding.CodePage : ZipPasswordEncoding.Default };
            if (lpaqLevel.IsVisible) options = options with { LpaqLevel = lpaqLevel.SelectedIndex };
            if (sevenMethod.IsVisible)
            {
                static int? Number(Entry field, int min, int max, string label)
                {
                    if (!field.IsVisible || string.IsNullOrWhiteSpace(field.Text)) return null;
                    if (int.TryParse(field.Text, out int value) && value >= min && value <= max) return value;
                    throw new IOException($"{label}范围为 {min}–{max}。");
                }
                string method = options.Method.ToString();
                var range = CompressionRules.QualityRange(method);
                options = options with
                {
                    Solid = CompressionRules.SolidChoices[solid.SelectedIndex],
                    Filter = CompressionRules.Filters[filter.SelectedIndex],
                    Threads = Number(threads, 1, 64, "线程数") ?? 0,
                    Quality = Number(quality, range.Min, range.Max, "编码质量"),
                    DictionaryMiB = Number(dictionary, 1, CompressionRules.DictionaryMaximum(method), "字典 MiB") ?? 0,
                    Encryption = key.Length > 0 ? ArchiveService.SevenEncryption[encryption.SelectedIndex] : "AES256",
                    EncryptNames = protectNames.SelectedIndex == 0
                };
            }
            folder = Path.Combine(FileSystem.AppDataDirectory, "Archives", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            string output = Path.Combine(folder, name + ext);
            var reporter = new Progress<ArchiveProgress>(value => { if (activeOperation != operation || operation.IsCancellationRequested) return; progress.Progress = value.Percent / 100.0; SetStatus(value.Message); });
            string[] inputs = imports.Select(item => item.Path).ToArray();
            SetStatus("正在创建：" + Path.GetFileName(output));
            var created = await Task.Run(() => ArchiveService.CreatePackageAsync(inputs, output, options, reporter, operation.Token), operation.Token);
            results.Clear(); results.AddRange(created);
            resultRoot = folder;
            progress.Progress = 1;
            SetStatus(size > 0 ? $"已创建 {created.Count} 个分卷，点“分享最近结果”一并保存。" : "压缩完成：" + Path.GetFileName(created[0]));
        }
        catch (OperationCanceledException) { SetStatus("压缩已取消。"); }
        catch (Exception error) { SetStatus("压缩失败：" + error.Message); }
        finally
        {
            defaultCover?.Dispose();
            if (folder != null) TryRemoveEmpty(folder);
            EndOperation(operation);
        }
    }

    private CancellationTokenSource BeginOperation()
    {
        var operation = new CancellationTokenSource();
        activeOperation = operation;
        foreach (Button button in operationButtons) button.IsEnabled = false;
        formatPicker.IsEnabled = false;
        levelPicker.IsEnabled = false;
        outputName.IsEnabled = false;
        extractionPassword.IsEnabled = extractEncoding.IsEnabled = false;
        encPassword.IsEnabled = packageSettings.IsEnabled = false;
        fileList.IsEnabled = false;
        cancelButton.IsVisible = true;
        cancelButton.Text = "取消任务";
        cancelButton.IsEnabled = true;
        return operation;
    }

    private void EndOperation(CancellationTokenSource operation)
    {
        if (ReferenceEquals(activeOperation, operation)) activeOperation = null;
        foreach (Button button in operationButtons) button.IsEnabled = true;
        formatPicker.IsEnabled = true;
        levelPicker.IsEnabled = true;
        outputName.IsEnabled = true;
        extractionPassword.IsEnabled = extractEncoding.IsEnabled = true;
        encPassword.IsEnabled = packageSettings.IsEnabled = true;
        fileList.IsEnabled = true;
        cancelButton.IsVisible = false;
        operation.Dispose();
        ScheduleImport();
    }

    private async Task ShareResultsAsync()
    {
        string[] existing = results.Where(File.Exists).ToArray();
        if (existing.Length == 0) { SetStatus("还没有可分享的结果。"); return; }
        try
        {
            await Share.Default.RequestAsync(new ShareMultipleFilesRequest
            {
                Title = "分享 wushiZIP 处理结果",
                Files = existing.Select(path => new ShareFile(path)).ToList()
            });
        }
        catch (Exception error) { SetStatus("打开分享面板失败：" + error.Message); }
    }

    private void SetStatus(string message) => MainThread.BeginInvokeOnMainThread(() => status.Text = message);
}
