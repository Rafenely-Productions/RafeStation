using Microsoft.Extensions.Logging;
using Rafenely.UI.Foundation;
using Rafenely.UI.Foundation.Configuration;

namespace RafeStation.App;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder
            .UseMauiApp<App>()
            .ConfigureFonts(fonts =>
            {
                fonts.AddFont("OpenSans-Regular.ttf", "OpenSansRegular");
            });

        builder.Services.AddMauiBlazorWebView();

        builder.Services.AddRafenelyUI(options =>
        {
            options
                .WithAppTitle("RafeStation")
                .WithDefaultTheme(RafenelyUIOptions.DarkTheme)
                .AddNavItem("Command Center", "/", icon: "⌂", order: 0, exactMatch: true)
                .AddNavItem("Settings", "/settings", icon: "⚙", order: 100);
        });

#if DEBUG
        builder.Services.AddBlazorWebViewDeveloperTools();
        builder.Logging.AddDebug();
#endif

        return builder.Build();
    }
}
