namespace WushiZip.App;

public sealed partial class MainPage
{
    // Cold launches can deliver URLs before the MAUI window exists. Do not interrupt
    // an active task or discard edits on a subpage to display a new document.
    private static readonly Queue<FileImport[]> pending = new();
    private static MainPage? visiblePage;

    internal static bool OpenDocuments(IEnumerable<UIKit.UIOpenUrlContext>? contexts)
    {
        // Icon launches can supply null URLContexts on real devices. Treat that
        // like an empty set before calling LINQ or touching pending imports.
        if (contexts is null) return false;

        var documents = contexts.Select(c => c.Url).Where(url => url.IsFileUrl && url.Path != null)
            .Select(url => new FileImport(url)).ToArray();
        if (documents.Length == 0) return false;
        pending.Enqueue(documents);
        visiblePage?.ScheduleImport();
        return true;
    }
}
