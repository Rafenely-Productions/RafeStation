using System.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using RafeStation.Contracts.Terminal;
using RafeStation.Host.Configuration;
using RafeStation.Host.Services;

namespace RafeStation.Tests.Host;

public sealed class ProcessTerminalRunnerTests
{
    private readonly ProcessTerminalRunner _runner;

    public ProcessTerminalRunnerTests()
    {
        var options = Options.Create(new HostOptions
        {
            DefaultWorkingDirectory = Path.GetTempPath()
        });

        _runner = new ProcessTerminalRunner(options, NullLogger<ProcessTerminalRunner>.Instance);
    }

    [Fact]
    public async Task ExecuteAsync_WithEchoCommand_ShouldStreamStdoutAndZeroExitCode()
    {
        var request = new TerminalCommandRequest(
            NodeId: "local-test",
            Command: "echo hello-rafestation",
            WorkingDirectory: Path.GetTempPath(),
            TimeoutSeconds: 10);

        var chunks = new List<TerminalOutputChunk>();
        await foreach (var chunk in _runner.ExecuteAsync(request))
        {
            chunks.Add(chunk);
        }

        Assert.True(chunks.Count >= 2);
        var executionId = chunks[0].ExecutionId;
        Assert.False(string.IsNullOrWhiteSpace(executionId));
        Assert.All(chunks, c => Assert.Equal(executionId, c.ExecutionId));

        Assert.Contains(chunks, c => !c.IsError && !c.IsCompleted && c.Text.Contains("hello-rafestation", StringComparison.Ordinal));

        var finalChunk = chunks[^1];
        Assert.True(finalChunk.IsCompleted);
        Assert.Equal(0, finalChunk.ExitCode);
    }

    [Fact]
    public async Task ExecuteAsync_WithStderrAndNonZeroExitCode_ShouldCaptureErrorStreamAndExitCode()
    {
        var command = OperatingSystem.IsWindows()
            ? "echo boom-err 1>&2 & exit /b 42"
            : "echo boom-err >&2; exit 42";

        var request = new TerminalCommandRequest(
            NodeId: "local-test",
            Command: command,
            WorkingDirectory: Path.GetTempPath(),
            TimeoutSeconds: 10);

        var chunks = new List<TerminalOutputChunk>();
        await foreach (var chunk in _runner.ExecuteAsync(request))
        {
            chunks.Add(chunk);
        }

        Assert.Contains(chunks, c => c.IsError && !c.IsCompleted && c.Text.Contains("boom-err", StringComparison.Ordinal));

        var finalChunk = chunks[^1];
        Assert.True(finalChunk.IsCompleted);
        Assert.Equal(42, finalChunk.ExitCode);
    }

    [Fact]
    public async Task ExecuteAsync_WhenCancelledViaToken_ShouldTerminateProcessPromptly()
    {
        var command = OperatingSystem.IsWindows()
            ? "echo started & ping -n 20 127.0.0.1 > nul"
            : "echo started; sleep 30";

        var request = new TerminalCommandRequest(
            NodeId: "local-test",
            Command: command,
            WorkingDirectory: Path.GetTempPath(),
            TimeoutSeconds: 30);

        using var cts = new CancellationTokenSource();
        var stopwatch = Stopwatch.StartNew();
        var receivedStarted = false;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var chunk in _runner.ExecuteAsync(request, cts.Token))
            {
                if (chunk.Text.Contains("started", StringComparison.Ordinal))
                {
                    receivedStarted = true;
                    await cts.CancelAsync();
                }
            }
        });

        stopwatch.Stop();
        Assert.True(receivedStarted);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(5), $"Cancellation took too long: {stopwatch.Elapsed}");
    }

    [Fact]
    public async Task CancelAsync_WhenExecutionIsRunning_ShouldCancelActiveProcessAndEmitCompletedChunk()
    {
        var command = OperatingSystem.IsWindows()
            ? "echo running & ping -n 20 127.0.0.1 > nul"
            : "echo running; sleep 30";

        var request = new TerminalCommandRequest(
            NodeId: "local-test",
            Command: command,
            WorkingDirectory: Path.GetTempPath(),
            TimeoutSeconds: 30);

        var chunks = new List<TerminalOutputChunk>();
        var cancelIssued = false;

        await foreach (var chunk in _runner.ExecuteAsync(request))
        {
            chunks.Add(chunk);
            if (!cancelIssued && chunk.Text.Contains("running", StringComparison.Ordinal))
            {
                cancelIssued = true;
                var cancelResult = await _runner.CancelAsync(chunk.ExecutionId);
                Assert.True(cancelResult.IsSuccess);
            }
        }

        Assert.True(cancelIssued);
        var finalChunk = chunks[^1];
        Assert.True(finalChunk.IsCompleted);
        Assert.True(finalChunk.IsError);
        Assert.Equal(-1, finalChunk.ExitCode);
    }
}
