using Microsoft.Extensions.Logging;
using Rafenely.UI.Foundation;
using Rafenely.UI.Foundation.Abstractions;
using Rafenely.UI.Foundation.Configuration;
using RafeStation.App.Services;
using RafeStation.Client;
using RafeStation.Client.Settings;

namespace RafeStation.App;

/// <summary>
/// Application bootstrapper configuring the .NET MAUI Blazor Hybrid shell over <c>Rafenely.UI.Foundation</c>
/// and the modular <c>RafeStation.Client</c> layer.
/// </summary>
public static class MauiProgram
{
    /// <summary>
    /// Creates and configures the <see cref="MauiApp"/> host.
    /// </summary>
    /// <returns>The initialized <see cref="MauiApp"/> instance.</returns>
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

        builder.Services.AddSingleton<IPreferencesStore, MauiPreferencesStore>();

        builder.Services.AddRafenelyUI(options =>
        {
            options
                .WithAppTitle("RafeStation")
                .WithDefaultTheme(RafenelyUIOptions.DarkTheme)
                .AddNavItem("Estación", "/", icon: "⌂", order: 0, exactMatch: true)
                .AddNavItem("Terminal", "/terminal", icon: ">_", order: 10)
                .AddNavItem("RafenIA", "/rafenia", icon: "✦", order: 20)
                .AddNavItem("Ajustes", "/settings", icon: "⚙", order: 100)
                .AddSettingsSection<HostConnectionSettingSection>();
        });

        builder.Services.AddRafeStationClient();

#if DEBUG
        builder.Services.AddBlazorWebViewDeveloperTools();
        builder.Logging.AddDebug();
#endif

        return builder.Build();
    }
}
