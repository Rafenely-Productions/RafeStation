using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using Microsoft.Extensions.Logging;

namespace RafeStation.Host.Services;

/// <summary>
/// Internal line-oriented process transport abstraction enabling deterministic testing of
/// stdio JSON-RPC protocols such as ACP without requiring the external CLI binary.
/// </summary>
internal interface IProcessTransport : IAsyncDisposable
{
    /// <summary>
    /// Gets a value indicating whether the underlying transport process is currently active.
    /// </summary>
    bool IsRunning { get; }

    /// <summary>
    /// Starts the underlying process with redirected standard input and output streams.
    /// </summary>
    /// <param name="fileName">Executable path or command name to launch.</param>
    /// <param name="arguments">Command-line arguments passed to the executable.</param>
    /// <param name="workingDirectory">Working directory for the launched process.</param>
    /// <param name="cancellationToken">Token used to cancel process startup.</param>
    Task StartAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        string workingDirectory,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Writes a single newline-delimited message to the process standard input stream.
    /// </summary>
    /// <param name="line">Serialized message line without trailing newline.</param>
    /// <param name="cancellationToken">Token used to cancel the write operation.</param>
    Task WriteLineAsync(string line, CancellationToken cancellationToken = default);

    /// <summary>
    /// Streams newline-delimited messages read from the process standard output stream.
    /// </summary>
    /// <param name="cancellationToken">Token used to cancel reading.</param>
    /// <returns>An asynchronous stream of output lines.</returns>
    IAsyncEnumerable<string> ReadLinesAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Gracefully stops or terminates the underlying process.
    /// </summary>
    /// <param name="cancellationToken">Token used to cancel the stop operation.</param>
    Task StopAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// OS process implementation of <see cref="IProcessTransport"/> communicating over redirected UTF-8 stdin/stdout.
/// </summary>
internal sealed class StandardProcessTransport : IProcessTransport
{
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    private readonly ILogger _logger;
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    private Process? _process;
    private Task? _stderrDrainTask;
    private bool _disposed;

    public StandardProcessTransport(ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(logger);
        _logger = logger;
    }

    public bool IsRunning
    {
        get
        {
            var process = _process;
            if (process is null)
            {
                return false;
            }

            try
            {
                return !process.HasExited;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }
    }

    public Task StartAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        string workingDirectory,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();

        if (_process is not null)
        {
            throw new InvalidOperationException("Process transport has already been started.");
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = fileName,
            WorkingDirectory = workingDirectory,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardInputEncoding = Utf8NoBom,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        var process = new Process { StartInfo = startInfo };
        if (!process.Start())
        {
            process.Dispose();
            throw new InvalidOperationException($"Failed to start process '{fileName}'.");
        }

        _process = process;
        _stderrDrainTask = DrainStandardErrorAsync(process.StandardError);
        return Task.CompletedTask;
    }

    public async Task WriteLineAsync(string line, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var process = _process ?? throw new InvalidOperationException("Process transport has not been started.");

        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await process.StandardInput.WriteLineAsync(line.AsMemory(), cancellationToken).ConfigureAwait(false);
            await process.StandardInput.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async IAsyncEnumerable<string> ReadLinesAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var process = _process ?? throw new InvalidOperationException("Process transport has not been started.");

        while (true)
        {
            var line = await process.StandardOutput.ReadLineAsync(cancellationToken).ConfigureAwait(false);
            if (line is null)
            {
                yield break;
            }

            yield return line;
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        var process = Interlocked.Exchange(ref _process, null);
        if (process is null)
        {
            return;
        }

        try
        {
            try
            {
                process.StandardInput.Close();
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or ObjectDisposedException)
            {
                // Ignore if stdin was already closed.
            }

            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }

            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or OperationCanceledException)
        {
            _logger.LogDebug(ex, "Process transport stopped with non-fatal exit condition.");
        }
        finally
        {
            process.Dispose();
        }

        if (_stderrDrainTask is not null)
        {
            try
            {
                await _stderrDrainTask.ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Ignoring stderr drain exception during transport shutdown.");
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        await StopAsync(CancellationToken.None).ConfigureAwait(false);
        _writeLock.Dispose();
    }

    private async Task DrainStandardErrorAsync(StreamReader standardError)
    {
        try
        {
            while (true)
            {
                var line = await standardError.ReadLineAsync().ConfigureAwait(false);
                if (line is null)
                {
                    break;
                }

                if (!string.IsNullOrWhiteSpace(line))
                {
                    _logger.LogDebug("ACP stderr: {Line}", line);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            // Pipe closed as part of shutdown.
        }
    }
}
