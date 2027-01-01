using UIKit;
using WushiZip.App;

int passed = 0, failed = 0;

void Check(bool value, string message)
{
    if (!value) throw new Exception(message);
}

void Test(string name, Action action)
{
    MainPage.ResetForTest();
    try
    {
        action();
        passed++;
        Console.WriteLine("PASS " + name);
    }
    catch (Exception error)
    {
        failed++;
        Console.WriteLine($"FAIL {name}: {error.GetType().Name}: {error.Message}");
    }
}

static UIOpenUrlContext FileContext(string path) => new(new(true, path));

Test("cold launch with null URLContexts does not throw or enqueue", () =>
{
    Check(!MainPage.OpenDocuments(null!), "A null launch request must be unhandled");
    Check(MainPage.PendingForTest.Length == 0, "Null must not enqueue a batch");
});

Test("empty URLContexts does not enqueue", () =>
{
    Check(!MainPage.OpenDocuments([]), "An empty request must be unhandled");
    Check(MainPage.PendingForTest.Length == 0, "Empty must not enqueue a batch");
});

Test("non-file URL is ignored", () =>
{
    Check(!MainPage.OpenDocuments([new(new(false, "/archive.zip"))]), "Non-file URL was accepted");
    Check(MainPage.PendingForTest.Length == 0, "Non-file URL must not enqueue");
});

Test("file URL without a path is ignored", () =>
{
    Check(!MainPage.OpenDocuments([new(new(true, null))]), "Pathless URL was accepted");
    Check(MainPage.PendingForTest.Length == 0, "Pathless URL must not enqueue");
});

Test("cold file launch retains the original URL until a page is available", () =>
{
    var context = FileContext("/inbox/归档.zip");
    Check(MainPage.OpenDocuments([context]), "Valid file was not accepted");
    var batches = MainPage.PendingForTest;
    Check(batches.Length == 1 && batches[0].Length == 1, "Expected one queued file");
    Check(ReferenceEquals(batches[0][0].Url, context.Url), "Original native URL must be retained");
});

Test("mixed URLContexts preserves valid file order", () =>
{
    var first = FileContext("/inbox/first.zip");
    var second = FileContext("/inbox/second.7z");
    Check(MainPage.OpenDocuments([new(new(false, "/web")), first, new(new(true, null)), second]), "Valid files were not accepted");
    var batch = MainPage.PendingForTest.Single();
    Check(batch.Length == 2, "Expected only the two valid files");
    Check(ReferenceEquals(batch[0].Url, first.Url) && ReferenceEquals(batch[1].Url, second.Url), "Import order changed");
});

Test("warm file open schedules a single import for the visible page", () =>
{
    var page = new MainPage();
    MainPage.ShowForTest(page);
    Check(MainPage.OpenDocuments([FileContext("/inbox/a.zip"), FileContext("/inbox/b.zip")]), "Valid files were not accepted");
    Check(page.ScheduledImports == 1, "Expected one schedule call for the whole batch");
    Check(MainPage.PendingForTest.Single().Length == 2, "Batch contents changed");
});

Test("null and empty requests retain pending imports without scheduling", () =>
{
    var context = FileContext("/inbox/pending.zip");
    MainPage.OpenDocuments([context]);
    var page = new MainPage();
    MainPage.ShowForTest(page);
    Check(!MainPage.OpenDocuments(null!), "Null must return false");
    Check(!MainPage.OpenDocuments([]), "Empty must return false");
    Check(ReferenceEquals(MainPage.PendingForTest.Single().Single().Url, context.Url), "Pending file was discarded");
    Check(page.ScheduledImports == 0, "No-document requests must not schedule imports");
});

Test("successive cold opens preserve FIFO batches", () =>
{
    MainPage.OpenDocuments([FileContext("/inbox/first.zip")]);
    MainPage.OpenDocuments([FileContext("/inbox/second.zip")]);
    var batches = MainPage.PendingForTest;
    Check(batches.Length == 2, "Expected two separate batches");
    Check(batches[0].Single().Url.Path == "/inbox/first.zip" && batches[1].Single().Url.Path == "/inbox/second.zip", "Batch order changed");
});

Console.WriteLine($"Apple startup imports: {passed} passed, {failed} failed");
Environment.ExitCode = failed == 0 ? 0 : 1;
