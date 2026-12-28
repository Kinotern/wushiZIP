using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using System.IO.Compression;
using WushiZip.Core;

namespace WushiZip.Linux;

internal sealed class PackageWindow : Workspace
{
    private readonly StackPanel fields = new() { Spacing = 10 };
    private readonly TextBlock error = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap };
    private static ComboBox Choices(IEnumerable<string> items, int index = 0) =>
        new() { ItemsSource = items.ToArray(), SelectedIndex = index, HorizontalAlignment = HorizontalAlignment.Stretch };
    private StackPanel Field(string label, Control control)
    {
        var row = new StackPanel { Spacing = 4, Children = { new TextBlock { Text = label }, control } };
        fields.Children.Add(row);
        return row;
    }

    public PackageWindow(ArchiveKind kind)
    {
        Title = "压缩与加密 · " + ArchiveService.Extension(kind); Width = 510; Height = 640; MinHeight = 360; MinWidth = 400;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        bool sfx = kind == ArchiveKind.Sfx, seven = sfx || kind == ArchiveKind.SevenZip;
        bool video = ArchiveService.IsVideo(kind), enc = kind == ArchiveKind.Enc;
        bool zip = enc || video || kind is ArchiveKind.Zip or ArchiveKind.ZipX;
        if (sfx) fields.Children.Add(new TextBlock { Text = "创建 Windows 自解压 EXE，不能在 Linux 上运行。" });
        if (video) fields.Children.Add(new TextBlock { Text = "密码保护内层 ZIP，封面视频仍可播放。" });
        var levels = Choices(["快速压缩", "标准压缩", "高压缩率"], 1);
        var levelRow = Field("压缩级别", levels);
        var methods = Enum.GetValues<SevenMethod>().Where(m => !sfx || CompressionRules.SfxMethod(m.ToString())).ToArray();
        var method = Choices(methods.Select(m => m.ToString()));
        var codec = Choices(Enum.GetNames<ZipMethod>());
        if (seven) Field("7Z 编码", method);
        if (zip) Field("ZIP 编码", codec);
        var memory = Choices(Enumerable.Range(0, ArchiveService.LpaqLimit + 1).Select(i => $"{i} · 约 {3 + (3 << i)} MiB"), Math.Min(1, ArchiveService.LpaqLimit));
        if (kind == ArchiveKind.TarLpaq1) Field("LPAQ1 内存级别", memory);
        var quality = new TextBox(); var dictionary = new TextBox(); var threads = new TextBox { Watermark = "线程 1–64，留空自动" };
        var solid = Choices(CompressionRules.SolidChoices);
        var filter = Choices(CompressionRules.Filters.Where(f => !sfx || CompressionRules.SfxFilter(f)));
        if (seven)
        {
            fields.Children.Add(quality); fields.Children.Add(dictionary); fields.Children.Add(threads);
            Field("固实数据大小", solid); Field("预处理", filter);
        }
        var version = Choices(["SSE v4 · BLAKE3", "SSE v3 · BLAKE2b"]);
        var cipher = Choices(ArchiveService.EncAlgorithms);
        if (enc) { Field("ENC 版本", version); Field("ENC 算法", cipher); }
        var key = new TextBox { PasswordChar = '●' };
        if (ArchiveService.CanEncrypt(kind))
        {
            Field(enc ? "ENC 密码（必填）" : "压缩密码（留空不加密）", key);
            var show = new CheckBox { Content = "显示密码" };
            show.Click += (_, _) => key.RevealPassword = show.IsChecked == true;
            fields.Children.Add(Row(show, PasswordWindow.Link(this, key)));
        }
        var encoding = Choices(ZipPasswordEncoding.Choices.Select(c => c.Name));
        var encodingRow = Field("ZIP 密码编码", encoding);
        var encryption = Choices(ArchiveService.SevenEncryption);
        var encryptRow = Field("7Z 加密算法", encryption);
        var names = new CheckBox { Content = "加密文件名", IsChecked = true };
        fields.Children.Add(names);
        var volume = new TextBox { Watermark = "100M、1G 或字节数，留空不分卷" };
        if (!sfx) Field("分卷大小", volume);
        string ext = kind == ArchiveKind.Mkv ? ".mkv" : ".mp4";
        string? cover = video && kind != ArchiveKind.Apate ? Path.Combine(AppContext.BaseDirectory, "cover" + ext) : null;
        if (video)
        {
            var label = new TextBlock { Text = "默认封面" };
            fields.Children.Add(ActionButton("选择 " + ext + " 封面", async () =>
            {
                try
                {
                    var file = (await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions())).FirstOrDefault()?.TryGetLocalPath();
                    if (file == null) return;
                    if (!file.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) throw new IOException("请选择 " + ext + " 视频。");
                    label.Text = Path.GetFileName(cover = file); error.Text = "";
                }
                catch (Exception ex) { error.Text = ex.Message; }
            }));
            fields.Children.Add(label);
        }
        void Refresh()
        {
            var name = methods[method.SelectedIndex].ToString();
            var range = CompressionRules.QualityRange(name);
            int max = CompressionRules.DictionaryMaximum(name);
            quality.IsVisible = threads.IsVisible = seven && range.Max > 0;
            quality.Watermark = $"编码质量 {range.Min}–{range.Max}，留空使用压缩级别";
            dictionary.IsVisible = seven && max > 0;
            dictionary.Watermark = $"字典 1–{max} MiB，留空自动";
            levelRow.IsVisible = kind is not (ArchiveKind.Wim or ArchiveKind.Tar or ArchiveKind.TarLpaq1 or ArchiveKind.TarBzip2 or ArchiveKind.Bzip2)
                && (!seven || quality.IsVisible && string.IsNullOrWhiteSpace(quality.Text)) && (!zip || (ZipMethod)codec.SelectedIndex != ZipMethod.Copy);
            encodingRow.IsVisible = zip && !enc && !string.IsNullOrEmpty(key.Text);
            encryptRow.IsVisible = names.IsVisible = seven && !string.IsNullOrEmpty(key.Text);
        }
        method.SelectionChanged += (_, _) => { quality.Text = dictionary.Text = ""; Refresh(); };
        codec.SelectionChanged += (_, _) => Refresh();
        key.TextChanged += (_, _) => Refresh(); quality.TextChanged += (_, _) => Refresh(); Refresh();
        static int? Read(TextBox field, int min, int max, string label)
        {
            if (!field.IsVisible || string.IsNullOrWhiteSpace(field.Text)) return null;
            if (int.TryParse(field.Text, out int n) && n >= min && n <= max) return n;
            throw new IOException($"{label}范围为 {min}–{max}。");
        }
        void Submit()
        {
            try
            {
                var selected = methods[method.SelectedIndex];
                var range = CompressionRules.QualityRange(selected.ToString());
                if (enc && string.IsNullOrEmpty(key.Text)) throw new IOException("请填写 ENC 密码。");
                var level = levels.SelectedIndex switch { 0 => CompressionLevel.Fastest, 2 => CompressionLevel.SmallestSize, _ => CompressionLevel.Optimal };
                Close(new PackageOptions(kind, level, ArchiveService.CanEncrypt(kind) ? key.Text ?? "" : "",
                    sfx ? 0 : ArchiveParts.ParseSize(volume.Text ?? ""), version.SelectedIndex == 0 ? 4 : 3, cipher.SelectedIndex, cover,
                    Method: selected, Solid: (string)solid.SelectedItem!, Threads: Read(threads, 1, 64, "线程数") ?? 0,
                    DictionaryMiB: Read(dictionary, 1, CompressionRules.DictionaryMaximum(selected.ToString()), "字典 MiB") ?? 0,
                    Quality: Read(quality, range.Min, range.Max, "编码质量"), Encryption: encryptRow.IsVisible ? (string)encryption.SelectedItem! : "AES256",
                    EncryptNames: names.IsChecked == true, ZipCodec: (ZipMethod)codec.SelectedIndex, LpaqLevel: memory.SelectedIndex,
                    Filter: (string)filter.SelectedItem!, ZipPasswordCodePage: encodingRow.IsVisible ? ZipPasswordEncoding.Choices[encoding.SelectedIndex].CodePage : ZipPasswordEncoding.Default));
            }
            catch (Exception ex) { error.Text = ex.Message; }
        }
        Content = Layout("*,Auto,Auto", new ScrollViewer { Content = fields }, error,
            Row(ActionButton("选择保存位置", Submit, true), ActionButton("取消", () => Close())));
    }
}
