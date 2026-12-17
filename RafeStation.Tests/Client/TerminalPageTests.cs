using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Rafenely.UI.Foundation;
using Rafenely.UI.Foundation.Abstractions;
using RafeStation.Client.Pages;
using RafeStation.Client.Services;
using RafeStation.Contracts.Nodes;
using RafeStation.Contracts.Terminal;

namespace RafeStation.Tests.Client;

public sealed class TerminalPageTests : BunitContext
{
    [Fact]
    public async Task TerminalPage_ShouldStreamStdoutStderrAndShowExitCode()
    {
        var now = DateTimeOffset.UtcNow;
        var stationClient = Substitute.For<IStationClient>();
        stationClient.State.Returns(StationConnectionState.Connected);
        stationClient.GetNodesAsync(Arg.Any<CancellationToken>()).Returns(
        [
            new NodeInfoDto("ubuntu-hub", "Ubuntu 24/7", NodeKind.LinuxHub, "10.0.0.10", NodeStatus.Online, now, ["terminal"])
        ]);

        var chunks = new[]
        {
            new TerminalOutputChunk("exec-1", "linea stdout\n", IsError: false, IsCompleted: false),
            new TerminalOutputChunk("exec-1", "aviso stderr\n", IsError: true, IsCompleted: false),
            new TerminalOutputChunk("exec-1", string.Empty, IsError: false, IsCompleted: true, ExitCode: 0)
        };

        stationClient
            .ExecuteTerminalCommandAsync(Arg.Any<TerminalCommandRequest>(), Arg.Any<CancellationToken>())
            .Returns(_ => YieldChunksAsync(chunks));

        Services.AddRafenelyUI();
        Services.AddSingleton(stationClient);

        var cut = Render<TerminalPage>();

        cut.Find("[data-testid='terminal-cwd-input']").Input("/srv/app");
        cut.Find("[data-testid='terminal-command-input']").Input("status.sh");

        await cut.Find("[data-testid='terminal-form']").SubmitAsync();

        stationClient.Received(1).ExecuteTerminalCommandAsync(
            Arg.Is<TerminalCommandRequest>(r =>
                r.NodeId == "ubuntu-hub" &&
                r.WorkingDirectory == "/srv/app" &&
                r.Command == "status.sh"),
            Arg.Any<CancellationToken>());

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("linea stdout", cut.Find("[data-stream='stdout']").TextContent);
            Assert.Contains("aviso stderr", cut.Find("[data-stream='stderr']").TextContent);
            Assert.Contains("Exit code: 0", cut.Find("[data-testid='terminal-exit-code']").TextContent);
        });
    }

    [Fact]
    public async Task TerminalPage_CancelButton_ShouldCancelStreamViaCancellationTokenSource()
    {
        var now = DateTimeOffset.UtcNow;
        var stationClient = Substitute.For<IStationClient>();
        stationClient.State.Returns(StationConnectionState.Connected);
        stationClient.GetNodesAsync(Arg.Any<CancellationToken>()).Returns(
        [
            new NodeInfoDto("ubuntu-hub", "Ubuntu 24/7", NodeKind.LinuxHub, "10.0.0.10", NodeStatus.Online, now, ["terminal"])
        ]);

        var channel = Channel.CreateUnbounded<TerminalOutputChunk>();
        await channel.Writer.WriteAsync(new TerminalOutputChunk("exec-cancel-1", "procesando...\n"));
        var observedCancellation = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        stationClient
            .ExecuteTerminalCommandAsync(Arg.Any<TerminalCommandRequest>(), Arg.Any<CancellationToken>())
            .Returns(callInfo => ReadChannelAsync(channel.Reader, observedCancellation, callInfo.ArgAt<CancellationToken>(1)));

        Services.AddRafenelyUI();
        Services.AddSingleton(stationClient);

        var cut = Render<TerminalPage>();

        cut.Find("[data-testid='terminal-command-input']").Input("sleep 60");
        var submitTask = cut.Find("[data-testid='terminal-form']").SubmitAsync();

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("procesando...", cut.Find("[data-testid='terminal-output']").TextContent);
            Assert.False(cut.Find("[data-testid='terminal-cancel-btn']").HasAttribute("disabled"));
        });

        await cut.Find("[data-testid='terminal-cancel-btn']").ClickAsync();
        await submitTask;

        await observedCancellation.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await stationClient.Received(1).CancelTerminalCommandAsync("exec-cancel-1", Arg.Any<CancellationToken>());

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("Cancelado", cut.Find("[data-testid='terminal-cancelled-badge']").TextContent);
        });

        var feedback = Services.GetRequiredService<IAppFeedbackService>();
        Assert.Contains(feedback.ActiveToasts, t => t.Level == ToastLevel.Warning);
    }

    private static async IAsyncEnumerable<TerminalOutputChunk> YieldChunksAsync(
        IEnumerable<TerminalOutputChunk> chunks,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await Task.Yield();
        foreach (var chunk in chunks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return chunk;
        }
    }

    private static async IAsyncEnumerable<TerminalOutputChunk> ReadChannelAsync(
        ChannelReader<TerminalOutputChunk> reader,
        TaskCompletionSource observedCancellation,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var registration = cancellationToken.Register(() => observedCancellation.TrySetResult());
        await foreach (var chunk in reader.ReadAllAsync(cancellationToken))
        {
            yield return chunk;
        }
    }
}
