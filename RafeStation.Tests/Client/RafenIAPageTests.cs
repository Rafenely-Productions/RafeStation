using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Rafenely.UI.Foundation;
using Rafenely.UI.Foundation.Abstractions;
using RafeStation.Client.Pages;
using RafeStation.Client.Services;
using RafeStation.Contracts.RafenIA;

namespace RafeStation.Tests.Client;

public sealed class RafenIAPageTests : BunitContext
{
    [Fact]
    public async Task RafenIAPage_ShouldRenderEngineSelectorWithAutoActiveByDefaultAndPreserveSelectionAcrossMessages()
    {
        var now = DateTimeOffset.UtcNow;
        var capturedRequests = new List<RafenIAQueryRequest>();
        var stationClient = Substitute.For<IStationClient>();
        stationClient.State.Returns(StationConnectionState.Connected);

        stationClient
            .QueryRafenIAAsync(Arg.Any<RafenIAQueryRequest>(), Arg.Any<CancellationToken>())
            .Returns(callInfo =>
            {
                var req = callInfo.ArgAt<RafenIAQueryRequest>(0);
                capturedRequests.Add(req);
                var engine = req.PreferredEngine switch
                {
                    "local" => "ollama:llama3.2:3b",
                    _ => "gemini:gemini-3.5-flash-lite"
                };

                return YieldMessagesAsync([new RafenIAMessageDto("assistant", $"OK ({req.PreferredEngine})", engine, now)]);
            });

        Services.AddRafenelyUI();
        Services.AddSingleton(stationClient);

        var cut = Render<RafenIAPage>();

        var radioGroup = cut.Find("[data-testid='rafenia-engine-selector']");
        Assert.Equal("radiogroup", radioGroup.GetAttribute("role"));

        var autoBtn = cut.Find("[data-testid='rafenia-engine-auto']");
        var localBtn = cut.Find("[data-testid='rafenia-engine-local']");
        var cloudBtn = cut.Find("[data-testid='rafenia-engine-cloud']");

        Assert.Equal("Auto", autoBtn.TextContent.Trim());
        Assert.Equal("Local", localBtn.TextContent.Trim());
        Assert.Equal("Cloud", cloudBtn.TextContent.Trim());

        Assert.Equal("true", autoBtn.GetAttribute("aria-checked"));
        Assert.Equal("false", localBtn.GetAttribute("aria-checked"));
        Assert.Equal("false", cloudBtn.GetAttribute("aria-checked"));

        // 1. Default mode ("auto")
        cut.Find("[data-testid='rafenia-prompt-input']").Input("Primera consulta");
        await cut.Find("[data-testid='rafenia-form']").SubmitAsync();

        // 2. Switch to "local" and send two consecutive messages to confirm selection persists.
        await cut.Find("[data-testid='rafenia-engine-local']").ClickAsync();
        Assert.Equal("true", cut.Find("[data-testid='rafenia-engine-local']").GetAttribute("aria-checked"));
        Assert.Equal("false", cut.Find("[data-testid='rafenia-engine-auto']").GetAttribute("aria-checked"));

        cut.Find("[data-testid='rafenia-prompt-input']").Input("Segunda consulta");
        await cut.Find("[data-testid='rafenia-form']").SubmitAsync();

        cut.Find("[data-testid='rafenia-prompt-input']").Input("Tercera consulta");
        await cut.Find("[data-testid='rafenia-form']").SubmitAsync();

        // 3. Switch to "cloud"
        await cut.Find("[data-testid='rafenia-engine-cloud']").ClickAsync();
        Assert.Equal("true", cut.Find("[data-testid='rafenia-engine-cloud']").GetAttribute("aria-checked"));

        cut.Find("[data-testid='rafenia-prompt-input']").Input("Cuarta consulta");
        await cut.Find("[data-testid='rafenia-form']").SubmitAsync();

        // 4. Switch back to "auto"
        await cut.Find("[data-testid='rafenia-engine-auto']").ClickAsync();
        cut.Find("[data-testid='rafenia-prompt-input']").Input("Quinta consulta");
        await cut.Find("[data-testid='rafenia-form']").SubmitAsync();

        Assert.Equal(5, capturedRequests.Count);
        Assert.Equal("auto", capturedRequests[0].PreferredEngine);
        Assert.Equal("local", capturedRequests[1].PreferredEngine);
        Assert.Equal("local", capturedRequests[2].PreferredEngine);
        Assert.Equal("cloud", capturedRequests[3].PreferredEngine);
        Assert.Equal("auto", capturedRequests[4].PreferredEngine);
    }

    [Fact]
    public async Task RafenIAPage_ShouldHighlightFallbackEngineBadgeWhenResponseUsesFallback()
    {
        var now = DateTimeOffset.UtcNow;
        var turn = 0;
        var stationClient = Substitute.For<IStationClient>();
        stationClient.State.Returns(StationConnectionState.Connected);

        stationClient
            .QueryRafenIAAsync(Arg.Any<RafenIAQueryRequest>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                turn++;
                return turn == 1
                    ? YieldMessagesAsync([new RafenIAMessageDto("assistant", "Respuesta cloud.", "gemini:gemini-3.5-flash-lite", now)])
                    : YieldMessagesAsync([new RafenIAMessageDto("assistant", "Respuesta fallback.", "ollama:llama3.2:3b (fallback)", now)]);
            });

        Services.AddRafenelyUI();
        Services.AddSingleton(stationClient);

        var cut = Render<RafenIAPage>();

        cut.Find("[data-testid='rafenia-prompt-input']").Input("Turno normal");
        await cut.Find("[data-testid='rafenia-form']").SubmitAsync();

        cut.Find("[data-testid='rafenia-prompt-input']").Input("Turno fallback");
        await cut.Find("[data-testid='rafenia-form']").SubmitAsync();

        cut.WaitForAssertion(() =>
        {
            var badges = cut.FindAll("[data-testid='rafenia-engine-badge']");
            Assert.Equal(2, badges.Count);

            Assert.Equal("gemini:gemini-3.5-flash-lite", badges[0].TextContent.Trim());
            Assert.DoesNotContain("rs-engine-badge--fallback", badges[0].ClassList);
            Assert.Equal("false", badges[0].GetAttribute("data-fallback"));

            Assert.Equal("ollama:llama3.2:3b (fallback)", badges[1].TextContent.Trim());
            Assert.Contains("rs-engine-badge--fallback", badges[1].ClassList);
            Assert.Equal("true", badges[1].GetAttribute("data-fallback"));
        });
    }

    [Fact]
    public async Task RafenIAPage_ShouldStreamResponseShowEngineUsedAndClearConversation()
    {
        var now = DateTimeOffset.UtcNow;
        var stationClient = Substitute.For<IStationClient>();
        stationClient.State.Returns(StationConnectionState.Connected);

        var messages = new[]
        {
            new RafenIAMessageDto("assistant", "Hub Ubuntu ", "ollama:llama3.2:3b", now),
            new RafenIAMessageDto("assistant", "en línea y saludable.", "ollama:llama3.2:3b", now)
        };

        stationClient
            .QueryRafenIAAsync(Arg.Any<RafenIAQueryRequest>(), Arg.Any<CancellationToken>())
            .Returns(_ => YieldMessagesAsync(messages));

        Services.AddRafenelyUI();
        Services.AddSingleton(stationClient);

        var cut = Render<RafenIAPage>();

        cut.Find("[data-testid='rafenia-prompt-input']").Input("¿Cómo está el hub?");
        await cut.Find("[data-testid='rafenia-form']").SubmitAsync();

        stationClient.Received(1).QueryRafenIAAsync(
            Arg.Is<RafenIAQueryRequest>(r => r.Prompt == "¿Cómo está el hub?" && r.PreferredEngine == "auto"),
            Arg.Any<CancellationToken>());

        cut.WaitForAssertion(() =>
        {
            Assert.Equal("ollama:llama3.2:3b", cut.Find("[data-testid='rafenia-engine-badge']").TextContent.Trim());
            Assert.Contains("Hub Ubuntu en línea y saludable.", cut.Find("[data-role='assistant']").TextContent);
        });

        await cut.Find("[data-testid='rafenia-clear-btn']").ClickAsync();

        Assert.NotNull(cut.Find("[data-testid='rafenia-empty']"));
        Assert.Empty(cut.FindAll("[data-role='assistant']"));
    }

    [Fact]
    public async Task RafenIAPage_CancelButton_ShouldCancelInFlightStreamTurn()
    {
        var now = DateTimeOffset.UtcNow;
        var stationClient = Substitute.For<IStationClient>();
        stationClient.State.Returns(StationConnectionState.Connected);

        var channel = Channel.CreateUnbounded<RafenIAMessageDto>();
        await channel.Writer.WriteAsync(new RafenIAMessageDto("assistant", "Respuesta parcial...", "gemini:gemini-3.5-flash-lite", now));
        var observedCancellation = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        stationClient
            .QueryRafenIAAsync(Arg.Any<RafenIAQueryRequest>(), Arg.Any<CancellationToken>())
            .Returns(callInfo => ReadChannelAsync(channel.Reader, observedCancellation, callInfo.ArgAt<CancellationToken>(1)));

        Services.AddRafenelyUI();
        Services.AddSingleton(stationClient);

        var cut = Render<RafenIAPage>();

        cut.Find("[data-testid='rafenia-prompt-input']").Input("Explica Clean Architecture");
        var submitTask = cut.Find("[data-testid='rafenia-form']").SubmitAsync();

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("Respuesta parcial...", cut.Find("[data-role='assistant']").TextContent);
            Assert.False(cut.Find("[data-testid='rafenia-cancel-btn']").HasAttribute("disabled"));
        });

        await cut.Find("[data-testid='rafenia-cancel-btn']").ClickAsync();
        await submitTask;

        await observedCancellation.Task.WaitAsync(TimeSpan.FromSeconds(5));

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("Cancelado", cut.Find("[data-testid='rafenia-cancelled-badge']").TextContent);
        });

        var feedback = Services.GetRequiredService<IAppFeedbackService>();
        Assert.Contains(feedback.ActiveToasts, t => t.Level == ToastLevel.Warning);
    }

    private static async IAsyncEnumerable<RafenIAMessageDto> YieldMessagesAsync(
        IEnumerable<RafenIAMessageDto> messages,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await Task.Yield();
        foreach (var message in messages)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return message;
        }
    }

    private static async IAsyncEnumerable<RafenIAMessageDto> ReadChannelAsync(
        ChannelReader<RafenIAMessageDto> reader,
        TaskCompletionSource observedCancellation,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var registration = cancellationToken.Register(() => observedCancellation.TrySetResult());
        await foreach (var item in reader.ReadAllAsync(cancellationToken))
        {
            yield return item;
        }
    }
}
