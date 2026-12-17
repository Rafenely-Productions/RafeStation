using Bunit;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Rafenely.UI.Foundation;
using Rafenely.UI.Foundation.Abstractions;
using Rafenely.UI.Foundation.Pages;
using RafeStation.Client;
using RafeStation.Client.Services;
using RafeStation.Client.Settings;
using RafeStation.Core.Common;

namespace RafeStation.Tests.Client;

public sealed class HostConnectionSettingSectionTests : BunitContext
{
    [Fact]
    public void SettingsPage_ShouldRenderHostConnectionSettingSectionOnceWithExpectedInputs()
    {
        var stationClient = Substitute.For<IStationClient>();
        stationClient.State.Returns(StationConnectionState.Disconnected);

        Services.AddSingleton(stationClient);
        Services.AddRafenelyUI(options => options.AddSettingsSection<HostConnectionSettingSection>());
        Services.AddRafeStationClient();

        var cut = Render<SettingsPage>();

        var sections = cut.FindAll("[data-setting-section='Conexión con el Host']");
        Assert.Single(sections);

        var urlInput = cut.Find("[data-testid='host-url-input']");
        Assert.Equal("http://rafestation-hub-vnjh-1501:5050", urlInput.GetAttribute("placeholder"));

        var tokenInput = cut.Find("[data-testid='api-token-input']");
        Assert.Equal("password", tokenInput.GetAttribute("type"));
    }

    [Fact]
    public async Task HostConnectionSettingEditor_TestAndSaveSuccess_ShouldSavePreferencesConnectAndNotifySuccess()
    {
        var preferences = Substitute.For<IPreferencesStore>();
        preferences.Get(StationPreferenceKeys.HostUrl, string.Empty).Returns(string.Empty);
        preferences.Get(StationPreferenceKeys.ApiToken, string.Empty).Returns(string.Empty);

        var stationClient = Substitute.For<IStationClient>();
        stationClient.State.Returns(StationConnectionState.Disconnected);
        stationClient
            .CheckHealthAsync("http://rafestation-hub-vnjh-1501:5050", Arg.Any<CancellationToken>())
            .Returns(Result<StationHealthStatus>.Success(
                new StationHealthStatus("ok", "RafeStation.Host", DateTimeOffset.UtcNow, "ubuntu-hub", "Ubuntu Hub")));

        Services.AddSingleton(preferences);
        Services.AddSingleton(stationClient);
        Services.AddRafenelyUI();

        var cut = Render<HostConnectionSettingEditor>();

        cut.Find("[data-testid='host-url-input']").Input("http://rafestation-hub-vnjh-1501:5050/");
        cut.Find("[data-testid='api-token-input']").Input("super-secret-token");

        await cut.Find("form").SubmitAsync();

        await stationClient.Received(1).CheckHealthAsync(
            "http://rafestation-hub-vnjh-1501:5050",
            Arg.Any<CancellationToken>());

        preferences.Received(1).Set(StationPreferenceKeys.HostUrl, "http://rafestation-hub-vnjh-1501:5050");
        preferences.Received(1).Set(StationPreferenceKeys.ApiToken, "super-secret-token");
        await stationClient.Received(1).ConnectAsync(Arg.Any<CancellationToken>());

        var feedback = Services.GetRequiredService<IAppFeedbackService>();
        Assert.Contains(feedback.ActiveToasts, t => t.Level == ToastLevel.Success && t.Message.Contains("Ubuntu Hub", StringComparison.Ordinal));
    }

    [Fact]
    public async Task HostConnectionSettingEditor_TestAndSaveFailure_ShouldNotSaveAndShouldNotifyError()
    {
        var preferences = Substitute.For<IPreferencesStore>();
        preferences.Get(StationPreferenceKeys.HostUrl, string.Empty).Returns(string.Empty);
        preferences.Get(StationPreferenceKeys.ApiToken, string.Empty).Returns(string.Empty);

        var stationClient = Substitute.For<IStationClient>();
        stationClient.State.Returns(StationConnectionState.Disconnected);
        stationClient
            .CheckHealthAsync("http://unreachable-host:5050", Arg.Any<CancellationToken>())
            .Returns(Result<StationHealthStatus>.Failure("No se pudo alcanzar el Host."));

        Services.AddSingleton(preferences);
        Services.AddSingleton(stationClient);
        Services.AddRafenelyUI();

        var cut = Render<HostConnectionSettingEditor>();

        cut.Find("[data-testid='host-url-input']").Input("http://unreachable-host:5050");
        cut.Find("[data-testid='api-token-input']").Input("token-ignored");

        await cut.Find("form").SubmitAsync();

        preferences.DidNotReceive().Set(Arg.Any<string>(), Arg.Any<string>());
        await stationClient.DidNotReceive().ConnectAsync(Arg.Any<CancellationToken>());

        var feedback = Services.GetRequiredService<IAppFeedbackService>();
        Assert.Contains(feedback.ActiveToasts, t => t.Level == ToastLevel.Error);
    }
}
