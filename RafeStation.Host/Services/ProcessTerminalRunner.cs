using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RafeStation.Contracts.Terminal;
using RafeStation.Core.Abstractions;
using RafeStation.Core.Common;
using HostOptions = RafeStation.Host.Configuration.HostOptions;

namespace RafeStation.Host.Services;

/// <summary>
/// Executes OS shell commands asynchronously and streams standard output and standard error
/// line-by-line through a <see cref="Channel{T}"/> with timeout enforcement and process-tree cancellation.
/// </summary>
public sealed class ProcessTerminalRunner : ITerminalRunner
{
    private readonly IOptions<HostOptions> _options;
    private readonly ILogger<ProcessTerminalRunner> _logger;
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _activeExecutions =
        new(StringComparer.Ordinal);

    /// <summary>
    /// Initializes a new instance of the <see cref="ProcessTerminalRunner"/> class.
    /// </summary>
    /// <param name="options">Host configuration supplying the default working directory.</param>
    /// <param name="logger">Logger used for command lifecycle diagnostics.</param>
    public ProcessTerminalRunner(
        IOptions<HostOptions> options,
        ILogger<ProcessTerminalRunner> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);

        _options = options;
        _logger = logger;
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<TerminalOutputChunk> ExecuteAsync(
        TerminalCommandRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var executionId = Guid.NewGuid().ToString("N");

        if (string.IsNullOrWhiteSpace(request.Command))
        {
            yield return new TerminalOutputChunk(
                ExecutionId: executionId,
                Text: "Command cannot be empty.",
                IsError: true,
                IsCompleted: true,
                ExitCode: -1);
            yield break;
        }

        var workingDirectory = ResolveWorkingDirectory(request.WorkingDirectory);
        if (!Directory.Exists(workingDirectory))
        {
            yield return new TerminalOutputChunk(
                ExecutionId: executionId,
                Text: $"Working directory '{workingDirectory}' does not exist.",
                IsError: true,
                IsCompleted: true,
                ExitCode: -1);
            yield break;
        }

        var channel = Channel.CreateUnbounded<TerminalOutputChunk>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false
        });

        using var executionCts = new CancellationTokenSource();
        using var timeoutCts = new CancellationTokenSource();
        if (request.TimeoutSeconds > 0)
        {
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(request.TimeoutSeconds));
        }

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            executionCts.Token,
            timeoutCts.Token);

        _activeExecutions[executionId] = executionCts;

        var runTask = RunProcessAsync(
            executionId,
            request.Command,
            workingDirectory,
            request.TimeoutSeconds,
            channel.Writer,
            cancellationToken,
            executionCts,
            timeoutCts,
            linkedCts);

        try
        {
            await foreach (var chunk in channel.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                yield return chunk;
            }
        }
        finally
        {
            _activeExecutions.TryRemove(executionId, out _);

            if (!executionCts.IsCancellationRequested)
            {
                await executionCts.CancelAsync().ConfigureAwait(false);
            }

            try
            {
                await runTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Expected when execution is cancelled by caller or CancelAsync.
            }
        }
    }

    /// <inheritdoc />
    public async Task<Result> CancelAsync(
        string executionId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(executionId))
        {
            return Result.Failure("ExecutionId is required.");
        }

        if (_activeExecutions.TryGetValue(executionId, out var executionCts))
        {
            await executionCts.CancelAsync().ConfigureAwait(false);
            return Result.Success();
        }

        return Result.Failure($"Terminal execution '{executionId}' was not found or already completed.");
    }

    private async Task RunProcessAsync(
        string executionId,
        string command,
        string workingDirectory,
        int timeoutSeconds,
        ChannelWriter<TerminalOutputChunk> writer,
        CancellationToken callerToken,
        CancellationTokenSource executionCts,
        CancellationTokenSource timeoutCts,
        CancellationTokenSource linkedCts)
    {
        using var process = new Process
        {
            StartInfo = BuildProcessStartInfo(command, workingDirectory)
        };

        try
        {
            if (!process.Start())
            {
                await writer.WriteAsync(
                    new TerminalOutputChunk(
                        ExecutionId: executionId,
                        Text: "Failed to start shell process.",
                        IsError: true,
                        IsCompleted: true,
                        ExitCode: -1),
                    CancellationToken.None).ConfigureAwait(false);
                return;
            }

            using var killRegistration = linkedCts.Token.Register(() => TryKillProcessTree(process));

            var stdoutTask = PumpStreamAsync(
                executionId,
                process.StandardOutput,
                isError: false,
                writer,
                linkedCts.Token);

            var stderrTask = PumpStreamAsync(
                executionId,
                process.StandardError,
                isError: true,
                writer,
                linkedCts.Token);

            await Task.WhenAll(
                stdoutTask,
                stderrTask,
                process.WaitForExitAsync(linkedCts.Token)).ConfigureAwait(false);

            await writer.WriteAsync(
                new TerminalOutputChunk(
                    ExecutionId: executionId,
                    Text: string.Empty,
                    IsError: false,
                    IsCompleted: true,
                    ExitCode: process.ExitCode),
                CancellationToken.None).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            TryKillProcessTree(process);

            if (callerToken.IsCancellationRequested)
            {
                _logger.LogDebug("Terminal execution {ExecutionId} cancelled by caller.", executionId);
            }
            else if (timeoutCts.IsCancellationRequested && !executionCts.IsCancellationRequested)
            {
                _logger.LogWarning(
                    "Terminal execution {ExecutionId} timed out after {TimeoutSeconds}s.",
                    executionId,
                    timeoutSeconds);

                await writer.WriteAsync(
                    new TerminalOutputChunk(
                        ExecutionId: executionId,
                        Text: $"Command timed out after {timeoutSeconds} seconds.",
                        IsError: true,
                        IsCompleted: true,
                        ExitCode: -1),
                    CancellationToken.None).ConfigureAwait(false);
            }
            else
            {
                _logger.LogInformation("Terminal execution {ExecutionId} cancelled explicitly.", executionId);

                await writer.WriteAsync(
                    new TerminalOutputChunk(
                        ExecutionId: executionId,
                        Text: "Command cancelled.",
                        IsError: true,
                        IsCompleted: true,
                        ExitCode: -1),
                    CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            TryKillProcessTree(process);
            _logger.LogError(ex, "Terminal execution {ExecutionId} failed to execute.", executionId);

            await writer.WriteAsync(
                new TerminalOutputChunk(
                    ExecutionId: executionId,
                    Text: $"Failed to execute command: {ex.Message}",
                    IsError: true,
                    IsCompleted: true,
                    ExitCode: -1),
                CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            TryKillProcessTree(process);
            _activeExecutions.TryRemove(executionId, out _);
            writer.TryComplete();
        }
    }

    private static async Task PumpStreamAsync(
        string executionId,
        StreamReader reader,
        bool isError,
        ChannelWriter<TerminalOutputChunk> writer,
        CancellationToken cancellationToken)
    {
        while (true)
        {
            var line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
            if (line is null)
            {
                break;
            }

            await writer.WriteAsync(
                new TerminalOutputChunk(
                    ExecutionId: executionId,
                    Text: line,
                    IsError: isError,
                    IsCompleted: false,
                    ExitCode: null),
                cancellationToken).ConfigureAwait(false);
        }
    }

    private static ProcessStartInfo BuildProcessStartInfo(string command, string workingDirectory)
    {
        var startInfo = new ProcessStartInfo
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        if (OperatingSystem.IsWindows())
        {
            startInfo.FileName = "cmd.exe";
            startInfo.Arguments = $"/c {command}";
        }
        else
        {
            startInfo.FileName = "/bin/bash";
            startInfo.ArgumentList.Add("-c");
            startInfo.ArgumentList.Add(command);
        }

        return startInfo;
    }

    private string ResolveWorkingDirectory(string? requestedWorkingDirectory) =>
        string.IsNullOrWhiteSpace(requestedWorkingDirectory)
            ? _options.Value.GetEffectiveWorkingDirectory()
            : requestedWorkingDirectory.Trim();

    private void TryKillProcessTree(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or ObjectDisposedException)
        {
            _logger.LogDebug(ex, "Process already exited or could not be terminated.");
        }
    }
}
