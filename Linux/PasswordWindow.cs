using Avalonia.Controls;
using Avalonia.Media;
using System.Diagnostics;
using WushiZip.Core;

namespace WushiZip.Linux;

internal sealed class PasswordWindow : Workspace
{
    private readonly PasswordShelf shelf = new(() => SecretAsync(null), async data => { await SecretAsync(data); });
    private readonly ListBox list = new() { SelectionMode = SelectionMode.Multiple };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Text = "正在打开桌面密钥服务…" };
    private readonly Grid body;
    private readonly Button undo;
    private bool busy, loaded;

    private static async Task<string?> SecretAsync(string? value)
    {
        const string tool = "/usr/bin/secret-tool";
        if (!File.Exists(tool)) throw new IOException("密码本需要 libsecret-tools 和桌面密钥服务。");
        var info = new ProcessStartInfo(tool) { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        info.ArgumentList.Add(value == null ? "lookup" : "store");
        if (value != null) info.ArgumentList.Add("--label=wushiZIP archive passwords");
        foreach (var arg in new[] { "application", "com.wushizip.linux", "collection", "archive-passwords-v1" }) info.ArgumentList.Add(arg);
        using var process = Process.Start(info) ?? throw new IOException("无法启动密钥服务。");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        if (value != null) await process.StandardInput.WriteAsync(value);
        process.StandardInput.Close();
        await process.WaitForExitAsync();
        var result = (await output).TrimEnd('\r', '\n');
        if (process.ExitCode == 1 && value == null && result.Length == 0 && string.IsNullOrWhiteSpace(await error)) return null;
        if (process.ExitCode != 0) throw new IOException("无法访问密码本，请确认桌面密钥服务已启动且已解锁。");
        return result;
    }

    public static Button Link(Window owner, TextBox field, string title = "密码本") => ActionButton(title, async () =>
    {
        var window = new PasswordWindow(field.Text ?? "");
        if (await window.ShowDialog<string?>(owner) is string value) field.Text = value;
    });

    private PasswordWindow(string password)
    {
        Title = "密码本 · 系统密钥服务"; Width = 540; Height = 470; MinWidth = 490; MinHeight = 360;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var name = new TextBox { Watermark = "保存当前输入的密码时填写名称", Width = 300 };
        var save = ActionButton("保存当前密码", () => Run(() => shelf.AddAsync(name.Text ?? "", password)));
        name.IsEnabled = save.IsEnabled = password.Length != 0;
        var use = ActionButton("填入所选密码", () =>
        {
            if (list.SelectedItems is [string key]) Close(shelf.Get(key));
            else status.Text = "请选择一项填入。";
        }, true);
        undo = ActionButton("撤销删除", () => Run(shelf.UndoAsync));
        body = Layout("Auto,*,Auto,Auto", Row(name, save), list,
            Row(ActionButton("全选", list.SelectAll), ActionButton("删除所选", () => Run(() => shelf.RemoveAsync(list.SelectedItems!.Cast<string>().ToArray()))), undo),
            Row(use, ActionButton("关闭", () => Close())));
        body.Margin = new Avalonia.Thickness(0); body.IsEnabled = false;
        Content = Layout("*,Auto", body, status);
        Opened += (_, _) => Run(async () => { await shelf.LoadAsync(); loaded = true; });
    }
    private async void Run(Func<Task> action)
    {
        if (busy) return;
        busy = true; body.IsEnabled = false;
        try
        {
            await action();
            list.ItemsSource = shelf.Names; undo.IsEnabled = shelf.CanUndo;
            status.Text = $"共 {shelf.Names.Length} 项 · 删除后可在本窗口撤销。";
        }
        catch (Exception ex) { status.Text = ex.Message; }
        finally { busy = false; body.IsEnabled = loaded; }
    }
}
