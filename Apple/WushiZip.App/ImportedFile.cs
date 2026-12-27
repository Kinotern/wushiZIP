using WushiZip.Core;

namespace WushiZip.App;

internal static class FileImport
{
    public static async Task<ImportedFile> CopyAsync(FileResult file, string area, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        await using var source = await file.OpenReadAsync();
        return await ImportedFile.CopyAsync(source, file.FileName, Path.Combine(FileSystem.CacheDirectory, area), token);
    }
}
