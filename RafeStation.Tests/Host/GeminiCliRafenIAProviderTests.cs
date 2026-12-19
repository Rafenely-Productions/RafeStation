using System.Diagnostics;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using RafeStation.Contracts.RafenIA;
using RafeStation.Core.Abstractions;
using RafeStation.Core.Common;
using RafeStation.Core.Services;
using RafeStation.Host.Configuration;
using RafeStation.Host.Services;
using RafeStation.Tests.Core;
using HostOptions = RafeStation.Host.Configuration.HostOptions;

namespace RafeStation.Tests.Host;

public sealed class GeminiCliRafenIAProviderTests
{
    private static readonly DateTimeOffset BaseUtc = new(2026, 12, 19, 16, 30, 0, TimeSpan.Zero);

    [Fact]
    public async Task QueryAsync_ShouldBuildSafeProcessStartInfoPreserveNodeOptionsAndUseIsolatedWorkingDirectory()
    {
        ProcessStartInfo? capturedStartInfo = null;
        FakeGeminiCliProcess? capturedProcess = null;

        var runner = new DelegateProcessRunner(startInfo =>
        {
            capturedStartInfo = startInfo;
            capturedProcess = FakeGeminiCliProcess.FromOutput("Respuesta desde Gemini CLI.");
            return capturedProcess;
        });

        var options = Options.Create(new HostOptions
        {
            GeminiCli = new GeminiCliOptions
            {
                Enabled = true,
                ExecutablePath = "/usr/local/bin/gemini",
                Model = "gemini-3.5-flash-lite",
                TimeoutSeconds = 20,
                CooldownSecondsAfterFailure = 60,
                WorkingDirectory = null
            }
        });

        var provider = new GeminiCliRafenIAProvider(
            options,
            runner,
            NullLogger<GeminiCliRafenIAProvider>.Instance,
            new FakeTimeProvider(BaseUtc),
            nodeOptionsProvider: () => "--max-old-space-size=4096");

        var request = new RafenIAQueryRequest(
            Prompt: "¿Cómo verifico el servicio systemd?",
            PreferredEngine: "cloud",
            IncludeRafeNoteContext: true);

        var chunks = await CollectAsync(provider.QueryAsync(request));

        Assert.Single(chunks);
        Assert.NotNull(capturedStartInfo);
        Assert.NotNull(capturedProcess);

        Assert.Equal("/usr/local/bin/gemini", capturedStartInfo.FileName);
        Assert.False(capturedStartInfo.UseShellExecute);
        Assert.True(capturedStartInfo.CreateNoWindow);
        Assert.True(capturedStartInfo.RedirectStandardInput);
        Assert.True(capturedStartInfo.RedirectStandardOutput);
        Assert.True(capturedStartInfo.RedirectStandardError);
        Assert.True(string.IsNullOrEmpty(capturedStartInfo.Arguments));
        Assert.True(capturedProcess.StandardInputClosed);

        Assert.Equal(6, capturedStartInfo.ArgumentList.Count);
        Assert.Equal("-m", capturedStartInfo.ArgumentList[0]);
        Assert.Equal("gemini-3.5-flash-lite", capturedStartInfo.ArgumentList[1]);
        Assert.Equal("--approval-mode", capturedStartInfo.ArgumentList[2]);
        Assert.Equal("plan", capturedStartInfo.ArgumentList[3]);
        Assert.Equal("-p", capturedStartInfo.ArgumentList[4]);
        Assert.Contains("RafenIA", capturedStartInfo.ArgumentList[5], StringComparison.Ordinal);
        Assert.Contains("RafeNote", capturedStartInfo.ArgumentList[5], StringComparison.Ordinal);
        Assert.Contains("¿Cómo verifico el servicio systemd?", capturedStartInfo.ArgumentList[5], StringComparison.Ordinal);

        Assert.Equal(
            "--max-old-space-size=4096 --dns-result-order=ipv4first",
            capturedStartInfo.Environment["NODE_OPTIONS"]);

        var expectedScratchDir = Path.Combine(Path.GetTempPath(), GeminiCliRafenIAProvider.ScratchDirectoryName);
        Assert.Equal(expectedScratchDir, capturedStartInfo.WorkingDirectory);
        Assert.True(Directory.Exists(expectedScratchDir));
    }

    [Theory]
    [InlineData(null, "--dns-result-order=ipv4first")]
    [InlineData("", "--dns-result-order=ipv4first")]
    [InlineData("--max-old-space-size=2048", "--max-old-space-size=2048 --dns-result-order=ipv4first")]
    [InlineData("--dns-result-order=ipv4first", "--dns-result-order=ipv4first")]
    [InlineData("--max-old-space-size=2048 --dns-result-order=ipv4first", "--max-old-space-size=2048 --dns-result-order=ipv4first")]
    public void MergeNodeOptions_ShouldEnsureIpv4FirstWithoutDuplicating(string? existing, string expected)
    {
        Assert.Equal(expected, GeminiCliRafenIAProvider.MergeNodeOptions(existing));
    }

    [Fact]
    public async Task QueryAsync_WhenWorkingDirectoryConfiguredAndExists_ShouldUseConfiguredDirectory()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"rafestation-gemini-wd-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            ProcessStartInfo? capturedStartInfo = null;
            var runner = new DelegateProcessRunner(startInfo =>
            {
                capturedStartInfo = startInfo;
                return FakeGeminiCliProcess.FromOutput("OK");
            });

            var options = Options.Create(new HostOptions
            {
                GeminiCli = new GeminiCliOptions { WorkingDirectory = tempDir }
            });

            var provider = new GeminiCliRafenIAProvider(
                options,
                runner,
                NullLogger<GeminiCliRafenIAProvider>.Instance,
                new FakeTimeProvider(BaseUtc),
                nodeOptionsProvider: () => null);

            await CollectAsync(provider.QueryAsync(new RafenIAQueryRequest("Test")));

            Assert.NotNull(capturedStartInfo);
            Assert.Equal(Path.GetFullPath(tempDir), capturedStartInfo.WorkingDirectory);
            Assert.Equal("--dns-result-order=ipv4first", capturedStartInfo.Environment["NODE_OPTIONS"]);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task QueryAsync_WithMultiLineStdoutAndCosmeticStderrWarnings_ShouldStreamCleanAssistantMessages()
    {
        const string stdout = "Primera línea.\nSegunda línea.\n";
        const string stderr =
            "Warning: experimental feature enabled\n" +
            "Ripgrep is not available in PATH; falling back to JS search.\n" +
            "(node:9921) ExperimentalWarning: SQLite is an experimental feature\n" +
            "(Use `node --trace-warnings ...` to show where the warning was created)\n";

        var runner = new DelegateProcessRunner(_ =>
            FakeGeminiCliProcess.FromOutput(stdout, stderr, exitCode: 0));

        var provider = CreateProvider(runner);
        var chunks = await CollectAsync(provider.QueryAsync(new RafenIAQueryRequest("Resume estado")));

        Assert.Equal(2, chunks.Count);
        Assert.Equal("assistant", chunks[0].Role);
        Assert.Equal("Primera línea.", chunks[0].Content);
        Assert.Equal("gemini:gemini-3.5-flash-lite", chunks[0].EngineUsed);
        Assert.Equal(BaseUtc, chunks[0].TimestampUtc);

        Assert.Equal("\nSegunda línea.", chunks[1].Content);
        Assert.Equal("gemini:gemini-3.5-flash-lite", chunks[1].EngineUsed);
    }

    [Fact]
    public async Task QueryAsync_WhenExitCodeNonZero_ShouldThrowProviderExceptionWithCleanSummaryWithoutNodeStackTrace()
    {
        const string stderr =
            "Warning: noisy banner\n" +
            "Error: 503 UNAVAILABLE - The model is currently overloaded.\n" +
            "    at fetchWithRetry (file:///usr/lib/node_modules/@google/gemini-cli/dist/api.js:120:15)\n" +
            "    at async runPrompt (file:///usr/lib/node_modules/@google/gemini-cli/dist/cli.js:88:9)\n" +
            "Node.js v22.12.0\n";

        var runner = new DelegateProcessRunner(_ =>
            FakeGeminiCliProcess.FromOutput(string.Empty, stderr, exitCode: 1));

        var provider = CreateProvider(runner);

        var ex = await Assert.ThrowsAsync<RafenIAProviderException>(() =>
            CollectAsync(provider.QueryAsync(new RafenIAQueryRequest("Hola"))));

        Assert.Equal("gemini", ex.ProviderId);
        Assert.False(ex.IsTimeout);
        Assert.Contains("503 UNAVAILABLE", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("at fetchWithRetry", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Node.js v22", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("429 RESOURCE_EXHAUSTED: quota exceeded")]
    [InlineData("TypeError: fetch failed")]
    [InlineData("503 Service Unavailable")]
    public async Task QueryAsync_WhenNoUsefulStdoutAndFatalStderrSignal_ShouldThrowProviderExceptionEvenWithZeroExitCode(
        string fatalStderrLine)
    {
        var runner = new DelegateProcessRunner(_ =>
            FakeGeminiCliProcess.FromOutput("   \n", fatalStderrLine + "\n", exitCode: 0));

        var provider = CreateProvider(runner);

        var ex = await Assert.ThrowsAsync<RafenIAProviderException>(() =>
            CollectAsync(provider.QueryAsync(new RafenIAQueryRequest("Diagnóstico"))));

        Assert.Equal("gemini", ex.ProviderId);
        Assert.Contains(fatalStderrLine.Split(' ')[0], ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task QueryAsync_WhenProcessTimesOut_ShouldKillProcessTreeAndThrowTimeoutProviderException()
    {
        var hangingProcess = FakeGeminiCliProcess.CreateHanging();
        var runner = new DelegateProcessRunner(_ => hangingProcess);

        var options = Options.Create(new HostOptions
        {
            GeminiCli = new GeminiCliOptions
            {
                Enabled = true,
                TimeoutSeconds = 1
            }
        });

        var provider = new GeminiCliRafenIAProvider(
            options,
            runner,
            NullLogger<GeminiCliRafenIAProvider>.Instance,
            TimeProvider.System,
            nodeOptionsProvider: () => null);

        var ex = await Assert.ThrowsAsync<RafenIAProviderException>(() =>
            CollectAsync(provider.QueryAsync(new RafenIAQueryRequest("Consulta lenta"))));

        Assert.Equal("gemini", ex.ProviderId);
        Assert.True(ex.IsTimeout);
        Assert.True(hangingProcess.KillCalled);
        Assert.True(hangingProcess.KilledEntireProcessTree);
    }

    [Fact]
    public async Task QueryAsync_WhenCancelledByUser_ShouldKillProcessTreeAndThrowOperationCanceledException()
    {
        var hangingProcess = FakeGeminiCliProcess.CreateHanging();
        var runner = new DelegateProcessRunner(_ => hangingProcess);
        var provider = CreateProvider(runner, timeoutSeconds: 30);

        using var cts = new CancellationTokenSource();
        var queryTask = CollectAsync(provider.QueryAsync(new RafenIAQueryRequest("Cancelar esto"), cts.Token));

        await hangingProcess.WaitUntilReadStartedAsync();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => queryTask);
        Assert.True(hangingProcess.KillCalled);
        Assert.True(hangingProcess.KilledEntireProcessTree);
    }

    [Fact]
    public void AddRafeStationHost_ShouldRegisterSmartRouterProvidersAndSingletonCooldownTracker()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["RafeStationHost:DefaultOllamaModel"] = "llama3.2:3b",
                ["RafeStationHost:GeminiCli:Enabled"] = "true",
                ["RafeStationHost:GeminiCli:ExecutablePath"] = "gemini",
                ["RafeStationHost:GeminiCli:Model"] = "gemini-3.5-flash-lite",
                ["RafeStationHost:GeminiCli:TimeoutSeconds"] = "25",
                ["RafeStationHost:GeminiCli:CooldownSecondsAfterFailure"] = "90"
            })
            .Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddRafeStationHost(configuration);

        using var provider = services.BuildServiceProvider();

        var rafenIAService = provider.GetRequiredService<IRafenIAService>();
        var localProvider = provider.GetRequiredService<IRafenIALocalProvider>();
        var cloudProvider = provider.GetRequiredService<IRafenIACloudProvider>();
        var tracker1 = provider.GetRequiredService<IRafenIACloudCooldownTracker>();
        var tracker2 = provider.GetRequiredService<IRafenIACloudCooldownTracker>();
        var routingOptions = provider.GetRequiredService<RafenIARoutingOptions>();

        Assert.IsType<SmartRafenIAService>(rafenIAService);
        Assert.IsType<OllamaRafenIAService>(localProvider);
        Assert.IsType<GeminiCliRafenIAProvider>(cloudProvider);
        Assert.IsType<RafenIACloudCooldownTracker>(tracker1);
        Assert.Same(tracker1, tracker2);
        Assert.Equal("ollama:llama3.2:3b", localProvider.EngineLabel);
        Assert.Equal("gemini:gemini-3.5-flash-lite", cloudProvider.EngineLabel);
        Assert.Equal(TimeSpan.FromSeconds(90), routingOptions.CloudCooldownDuration);
    }

    private static GeminiCliRafenIAProvider CreateProvider(
        IGeminiCliProcessRunner runner,
        int timeoutSeconds = 20)
    {
        var options = Options.Create(new HostOptions
        {
            GeminiCli = new GeminiCliOptions
            {
                Enabled = true,
                ExecutablePath = "gemini",
                Model = "gemini-3.5-flash-lite",
                TimeoutSeconds = timeoutSeconds,
                CooldownSecondsAfterFailure = 60
            }
        });

        return new GeminiCliRafenIAProvider(
            options,
            runner,
            NullLogger<GeminiCliRafenIAProvider>.Instance,
            new FakeTimeProvider(BaseUtc),
            nodeOptionsProvider: () => null);
    }

    private static async Task<List<RafenIAMessageDto>> CollectAsync(IAsyncEnumerable<RafenIAMessageDto> stream)
    {
        var list = new List<RafenIAMessageDto>();
        await foreach (var item in stream)
        {
            list.Add(item);
        }

        return list;
    }

    private sealed class DelegateProcessRunner(Func<ProcessStartInfo, IGeminiCliProcess> factory) : IGeminiCliProcessRunner
    {
        public IGeminiCliProcess Start(ProcessStartInfo startInfo) => factory(startInfo);
    }

    private sealed class FakeGeminiCliProcess : IGeminiCliProcess
    {
        private readonly TaskCompletionSource _exitTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly BlockingReadStream? _blockingStdout;
        private readonly BlockingReadStream? _blockingStderr;

        private FakeGeminiCliProcess(
            Stream stdout,
            Stream stderr,
            int exitCode,
            bool alreadyCompleted,
            BlockingReadStream? blockingStdout = null,
            BlockingReadStream? blockingStderr = null)
        {
            StandardOutput = new StreamReader(stdout, Encoding.UTF8);
            StandardError = new StreamReader(stderr, Encoding.UTF8);
            ExitCode = exitCode;
            _blockingStdout = blockingStdout;
            _blockingStderr = blockingStderr;

            if (alreadyCompleted)
            {
                HasExited = true;
                _exitTcs.TrySetResult();
            }
        }

        public static FakeGeminiCliProcess FromOutput(string stdout, string stderr = "", int exitCode = 0) =>
            new(
                new MemoryStream(Encoding.UTF8.GetBytes(stdout)),
                new MemoryStream(Encoding.UTF8.GetBytes(stderr)),
                exitCode,
                alreadyCompleted: true);

        public static FakeGeminiCliProcess CreateHanging()
        {
            var stdout = new BlockingReadStream();
            var stderr = new BlockingReadStream();
            return new FakeGeminiCliProcess(stdout, stderr, exitCode: -1, alreadyCompleted: false, stdout, stderr);
        }

        public StreamReader StandardOutput { get; }
        public StreamReader StandardError { get; }
        public bool HasExited { get; private set; }
        public int ExitCode { get; }
        public bool StandardInputClosed { get; private set; }
        public bool KillCalled { get; private set; }
        public bool KilledEntireProcessTree { get; private set; }

        public Task WaitUntilReadStartedAsync() =>
            _blockingStdout?.ReadStartedTask.WaitAsync(TimeSpan.FromSeconds(5)) ?? Task.CompletedTask;

        public void CloseStandardInput() => StandardInputClosed = true;

        public Task WaitForExitAsync(CancellationToken cancellationToken = default) =>
            _exitTcs.Task.WaitAsync(cancellationToken);

        public void Kill(bool entireProcessTree)
        {
            KillCalled = true;
            KilledEntireProcessTree = entireProcessTree;
            HasExited = true;
            _blockingStdout?.ReleaseEof();
            _blockingStderr?.ReleaseEof();
            _exitTcs.TrySetResult();
        }

        public void Dispose()
        {
            StandardOutput.Dispose();
            StandardError.Dispose();
        }
    }

    private sealed class BlockingReadStream : Stream
    {
        private readonly TaskCompletionSource _eofTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _readStartedTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task ReadStartedTask => _readStartedTcs.Task;

        public void ReleaseEof() => _eofTcs.TrySetResult();

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) =>
            ReadAsync(buffer.AsMemory(offset, count), CancellationToken.None).AsTask().GetAwaiter().GetResult();

        public override async ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            _readStartedTcs.TrySetResult();
            await _eofTcs.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            return 0;
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
