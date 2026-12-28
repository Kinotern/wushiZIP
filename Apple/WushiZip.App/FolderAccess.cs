using Foundation;
using UniformTypeIdentifiers;
using UIKit;
using WushiZip.Core;

namespace WushiZip.App;

internal static class FolderAccess
{
    public static async Task<string?> UseAsync(Func<string, Task> operation, CancellationToken token)
    {
        var controller = Platform.GetCurrentUIViewController() ?? throw new IOException("无法打开文件夹选择器。");
        using var picker = new UIDocumentPickerViewController(new[] { UTTypes.Folder }, false) { ModalInPresentation = true };
        var selected = new TaskCompletionSource<NSUrl?>(TaskCreationOptions.RunContinuationsAsynchronously);
        picker.DidPickDocumentAtUrls += (_, e) => selected.TrySetResult(e.Urls.FirstOrDefault());
        picker.WasCancelled += (_, _) => selected.TrySetResult(null);
        controller.PresentViewController(picker, true, null);
        var folder = await selected.Task;
        if (folder?.Path is not string path) return null;
        token.ThrowIfCancellationRequested();
        bool scoped = folder.StartAccessingSecurityScopedResource();
        try { await operation(path); return path; }
        finally { if (scoped) folder.StopAccessingSecurityScopedResource(); }
    }

    public static async Task<string?> SaveAsync(string source, CancellationToken token)
    {
        string name = "wushiZIP-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
        string? parent = await UseAsync(path => Task.Run(() => FileTransfer.ExportAsync(source, Path.Combine(path, name), token), token), token);
        return parent == null ? null : Path.Combine(parent, name);
    }
}
