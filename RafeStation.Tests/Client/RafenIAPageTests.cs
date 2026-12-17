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
    public async Task RafenIAPage_ShouldStreamResponseShowEngineUsedAndClearConversation()
    {
        var now = DateTimeOffset.UtcNow;
        var stationClient = Substitute.For<IStationClient>();
        stationClient.State.Returns(StationConnectionState.Connected);
        stationClient.GetRafenIAEnginesAsync(Arg.Any<CancellationToken>()).Returns(["llama3.2:3b", "qwen2.5-coder"]);

        var messages = new[]
        {
            new RafenIAMessageDto("assistant", "Hub Ubuntu ", "llama3.2:3b", now),
            new RafenIAMessageDto("assistant", "en línea y saludable.", "llama3.2:3b", now)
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
            Arg.Is<RafenIAQueryRequest>(r => r.Prompt == "¿Cómo está el hub?"),
            Arg.Any<CancellationToken>());

        cut.WaitForAssertion(() =>
        {
            Assert.Equal("llama3.2:3b", cut.Find("[data-testid='rafenia-engine-badge']").TextContent.Trim());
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
        stationClient.GetRafenIAEnginesAsync(Arg.Any<CancellationToken>()).Returns(["llama3.2:3b"]);

        var channel = Channel.CreateUnbounded<RafenIAMessageDto>();
        await channel.Writer.WriteAsync(new RafenIAMessageDto("assistant", "Respuesta parcial...", "llama3.2:3b", now));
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
