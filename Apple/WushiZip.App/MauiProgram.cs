using Microsoft.Maui.LifecycleEvents;

namespace WushiZip.App;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder.UseMauiApp<App>();
        builder.ConfigureLifecycleEvents(events => events.AddiOS(ios => ios
            .SceneWillConnect((_, _, options) => MainPage.OpenDocuments(options.UrlContexts))
            .SceneOpenUrl((_, contexts) => MainPage.OpenDocuments(contexts))));
        return builder.Build();
    }
}
