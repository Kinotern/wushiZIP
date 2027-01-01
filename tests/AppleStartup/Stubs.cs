// Host-only stand-ins for native URL objects and the UI import scheduler.
// The import entry point itself is linked directly from the application source.
namespace UIKit
{
    public sealed record TestUrl(bool IsFileUrl, string? Path);
    public sealed record UIOpenUrlContext(TestUrl Url);
}

namespace WushiZip.App
{
    internal sealed record FileImport(UIKit.TestUrl Url);

    public sealed partial class MainPage
    {
        internal int ScheduledImports { get; private set; }
        private void ScheduleImport() => ScheduledImports++;
        internal static FileImport[][] PendingForTest => pending.ToArray();
        internal static void ShowForTest(MainPage? page) => visiblePage = page;

        internal static void ResetForTest()
        {
            pending.Clear();
            visiblePage = null;
        }
    }
}
