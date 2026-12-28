using Foundation;
using System.Runtime.ExceptionServices;
using UIKit;
using UniformTypeIdentifiers;
using WushiZip.Core;

namespace WushiZip.App;

internal sealed class FileImport(NSUrl url)
{
    private string Source => url.Path ?? throw new IOException("所选文件没有可用路径。请先在“文件”中下载它。");
    public string FileName => Path.GetFileName(Source);
    public string? DirectoryName => Path.GetDirectoryName(Source);

    // Open in place: Files can dismiss before a large provider-backed file is read.
    public static async Task<FileImport[]> PickAsync(bool multiple, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var controller = Platform.GetCurrentUIViewController() ?? throw new IOException("无法打开文件选择器。");
        using var picker = new UIDocumentPickerViewController([UTTypes.Data], false)
        {
            AllowsMultipleSelection = multiple,
            ModalInPresentation = true
        };
#if IOS
        picker.ModalPresentationStyle = UIModalPresentationStyle.FullScreen;
#endif
        var selection = new TaskCompletionSource<NSUrl[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        picker.DidPickDocumentAtUrls += (_, args) => selection.TrySetResult(args.Urls);
        picker.WasCancelled += (_, _) => selection.TrySetResult([]);
        controller.PresentViewController(picker, true, null);
        using var registration = token.Register(() => selection.TrySetCanceled(token));
        try
        {
            var files = await selection.Task;
            token.ThrowIfCancellationRequested();
            return files.Select(file => new FileImport(file)).ToArray();
        }
        finally
        {
            if (picker.PresentingViewController != null && !picker.IsBeingDismissed)
                await picker.DismissViewControllerAsync(true);
        }
    }

    public Task<ImportedFile> CopyAsync(string area, CancellationToken token, IProgress<ArchiveProgress>? progress = null)
    {
        string cache = Path.Combine(FileSystem.CacheDirectory, area);
        return ReadAsync(path => ImportedFile.CopyFromDirectoryAsync(path, cache, token, progress, Source), token);
    }

    // NSFileCoordinator's accessor is synchronous. Keep it and the security scope alive
    // on a worker until the last read completes, including cloud downloads and cancellation.
    public Task<T> ReadAsync<T>(Func<string, Task<T>> read, CancellationToken token) => Task.Run(() =>
    {
        bool scoped = url.StartAccessingSecurityScopedResource();
        try
        {
            using var coordinator = new NSFileCoordinator();
            using var registration = token.Register(coordinator.Cancel);
            T? result = default;
            ExceptionDispatchInfo? failure = null;
            bool completed = false;
            coordinator.CoordinateRead(url, NSFileCoordinatorReadingOptions.WithoutChanges, out var error, local =>
            {
                try
                {
                    token.ThrowIfCancellationRequested();
                    result = read(local.Path ?? throw new IOException("文件尚未下载到本机。")).GetAwaiter().GetResult();
                    completed = true;
                }
                catch (Exception e) { failure = ExceptionDispatchInfo.Capture(e); }
            });
            failure?.Throw();
            if (completed) return result!;
            token.ThrowIfCancellationRequested();
            throw new IOException($"无法读取 {FileName}：{error?.LocalizedDescription ?? "请先在“文件”中下载，或通过“查找文件”选择所在目录。"}");
        }
        finally { if (scoped) url.StopAccessingSecurityScopedResource(); }
    }, token);
}
