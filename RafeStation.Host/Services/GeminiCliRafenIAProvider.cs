using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RafeStation.Contracts.RafenIA;
using RafeStation.Core.Abstractions;
using RafeStation.Core.Common;
using RafeStation.Host.Configuration;
using HostOptions = RafeStation.Host.Configuration.HostOptions;

namespace RafeStation.Host.Services;

/// <summary>
/// Cloud <see cref="IRafenIACloudProvider"/> backed by the Gemini CLI executable,
/// invoking <c>gemini -m &lt;model&gt; --approval-mode plan -p &lt;prompt&gt;</c> safely via
/// <see cref="ProcessStartInfo.ArgumentList"/> with concurrent stdout/stderr streaming and timeout isolation.
/// </summary>
public sealed partial class GeminiCliRafenIAProvider : IRafenIACloudProvider
{
    internal const string Ipv4FirstNodeOption = "--dns-result-order=ipv4first";
    internal const string ScratchDirectoryName = "rafestation-rafenia-scratch";

    private const string GeminiPrefix = "gemini:";
    private const int MaxErrorSummaryLength = 240;

    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    private static readonly string[] FatalStderrSignals =
    [
        "503",
        "429",
        "UNAVAILABLE",
        "RESOURCE_EXHAUSTED",
        "fetch failed"
    ];

    private readonly IOptions<HostOptions> _options;
    private readonly IGeminiCliProcessRunner _processRunner;
    private readonly ILogger<GeminiCliRafenIAProvider> _logger;
    private readonly TimeProvider _timeProvider;
    private readonly Func<string?>? _nodeOptionsProvider;

    /// <summary>
    /// Initializes a new instance of the <see cref="GeminiCliRafenIAProvider"/> class.
    /// </summary>
    /// <param name="options">Host configuration containing <see cref="HostOptions.GeminiCli"/>.</param>
    /// <param name="logger">Logger for diagnostics and process lifecycle events.</param>
    /// <param name="timeProvider">Optional clock abstraction used for timestamps and timeouts.</param>
    public GeminiCliRafenIAProvider(
        IOptions<HostOptions> options,
        ILogger<GeminiCliRafenIAProvider> logger,
        TimeProvider? timeProvider = null)
        : this(options, SystemGeminiCliProcessRunner.Instance, logger, timeProvider, nodeOptionsProvider: null)
    {
    }

    internal GeminiCliRafenIAProvider(
        IOptions<HostOptions> options,
        IGeminiCliProcessRunner processRunner,
        ILogger<GeminiCliRafenIAProvider> logger,
        TimeProvider? timeProvider = null,
        Func<string?>? nodeOptionsProvider = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(processRunner);
        ArgumentNullException.ThrowIfNull(logger);

        _options = options;
        _processRunner = processRunner;
        _logger = logger;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _nodeOptionsProvider = nodeOptionsProvider;
    }

    /// <inheritdoc />
    public string ProviderId => "gemini";

    /// <inheritdoc />
    public string EngineLabel => $"{GeminiPrefix}{GetGeminiOptions().GetEffectiveModel()}";

    /// <inheritdoc />
    public bool IsEnabled => GetGeminiOptions().Enabled;

    /// <inheritdoc />
    public async IAsyncEnumerable<RafenIAMessageDto> QueryAsync(
        RafenIAQueryRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        var geminiOptions = GetGeminiOptions();
        if (!geminiOptions.Enabled)
        {
            throw new RafenIAProviderException(
                ProviderId,
                "El motor Cloud (Gemini CLI) está deshabilitado en la configuración del Host.");
        }

        if (string.IsNullOrWhiteSpace(request.Prompt))
        {
            throw new RafenIAProviderException(
                ProviderId,
                "El prompt para RafenIA no puede estar vacío.");
        }

        var timeout = geminiOptions.GetEffectiveTimeout();
        var engineLabel = $"{GeminiPrefix}{geminiOptions.GetEffectiveModel()}";
        var startInfo = BuildProcessStartInfo(request, geminiOptions);

        IGeminiCliProcess process;
        try
        {
            process = _processRunner.Start(startInfo);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is not RafenIAProviderException)
        {
            _logger.LogWarning(
                ex,
                "Failed to launch Gemini CLI executable '{ExecutablePath}'.",
                startInfo.FileName);

            throw new RafenIAProviderException(
                ProviderId,
                $"No se pudo iniciar Gemini CLI ('{startInfo.FileName}'): {ex.Message}",
                innerException: ex);
        }

        using (process)
        {
            try
            {
                process.CloseStandardInput();
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or ObjectDisposedException)
            {
                _logger.LogDebug(ex, "Gemini CLI StandardInput was already closed.");
            }

            using var stopCts = new CancellationTokenSource();
            using var timeoutCts = new CancellationTokenSource(timeout, _timeProvider);
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken,
                timeoutCts.Token,
                stopCts.Token);

            using var killRegistration = linkedCts.Token.Register(() => TryKillProcessTree(process));

            var stdoutChannel = Channel.CreateUnbounded<string>(new UnboundedChannelOptions
            {
                SingleReader = true,
                SingleWriter = true
            });

            var stdoutTask = PumpStandardOutputAsync(process.StandardOutput, stdoutChannel.Writer, linkedCts.Token);
            var stderrTask = CollectStandardErrorAsync(process.StandardError, linkedCts.Token);

            var emittedUsefulOutput = false;

            try
            {
                await using (var readerEnumerator = stdoutChannel.Reader
                    .ReadAllAsync(linkedCts.Token)
                    .GetAsyncEnumerator(linkedCts.Token))
                {
                    while (true)
                    {
                        bool hasNext;
                        try
                        {
                            hasNext = await readerEnumerator.MoveNextAsync().ConfigureAwait(false);
                        }
                        catch (OperationCanceledException)
                        {
                            ThrowForCancellationOrTimeout(cancellationToken, timeoutCts, timeout);
                            throw;
                        }
                        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
                        {
                            ThrowIfCancelledOrTimedOut(cancellationToken, timeoutCts, timeout);
                            throw new RafenIAProviderException(
                                ProviderId,
                                $"Se interrumpió la lectura de Gemini CLI: {ex.Message}",
                                innerException: ex);
                        }

                        if (!hasNext)
                        {
                            break;
                        }

                        var line = readerEnumerator.Current;
                        if (!emittedUsefulOutput && string.IsNullOrWhiteSpace(line))
                        {
                            continue;
                        }

                        var content = emittedUsefulOutput ? $"\n{line}" : line;
                        if (!string.IsNullOrWhiteSpace(line))
                        {
                            emittedUsefulOutput = true;
                        }

                        yield return new RafenIAMessageDto(
                            Role: "assistant",
                            Content: content,
                            EngineUsed: engineLabel,
                            TimestampUtc: _timeProvider.GetUtcNow());
                    }
                }

                IReadOnlyList<string> stderrLines;
                try
                {
                    await process.WaitForExitAsync(linkedCts.Token).ConfigureAwait(false);
                    await stdoutTask.ConfigureAwait(false);
                    stderrLines = await stderrTask.ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    ThrowForCancellationOrTimeout(cancellationToken, timeoutCts, timeout);
                    throw;
                }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
                {
                    ThrowIfCancelledOrTimedOut(cancellationToken, timeoutCts, timeout);
                    throw new RafenIAProviderException(
                        ProviderId,
                        $"Error esperando la finalización de Gemini CLI: {ex.Message}",
                        innerException: ex);
                }

                ThrowIfCancelledOrTimedOut(cancellationToken, timeoutCts, timeout);

                var meaningfulStderr = FilterMeaningfulStderrLines(stderrLines);
                var exitCode = process.ExitCode;

                if (exitCode != 0)
                {
                    var summary = SummarizeStderr(meaningfulStderr);
                    var message = summary is not null
                        ? $"Gemini CLI falló (código {exitCode}): {summary}"
                        : $"Gemini CLI terminó con código de salida {exitCode}.";

                    _logger.LogWarning(
                        "Gemini CLI exited with code {ExitCode} for model {Model}. Summary: {Summary}",
                        exitCode,
                        geminiOptions.GetEffectiveModel(),
                        summary ?? "(sin stderr)");

                    throw new RafenIAProviderException(ProviderId, message);
                }

                if (!emittedUsefulOutput && ContainsFatalStderrSignal(meaningfulStderr))
                {
                    var summary = SummarizeStderr(meaningfulStderr) ?? "fallo reportado por Gemini CLI.";
                    _logger.LogWarning(
                        "Gemini CLI returned no output with fatal stderr signal for model {Model}: {Summary}",
                        geminiOptions.GetEffectiveModel(),
                        summary);

                    throw new RafenIAProviderException(
                        ProviderId,
                        $"Gemini CLI falló sin emitir respuesta: {summary}");
                }
            }
            finally
            {
                if (!stopCts.IsCancellationRequested)
                {
                    await stopCts.CancelAsync().ConfigureAwait(false);
                }

                TryKillProcessTree(process);
                await ObserveBackgroundTaskAsync(stdoutTask).ConfigureAwait(false);
                await ObserveBackgroundTaskAsync(stderrTask).ConfigureAwait(false);
            }
        }
    }

    internal ProcessStartInfo BuildProcessStartInfo(RafenIAQueryRequest request, GeminiCliOptions geminiOptions)
    {
        var model = geminiOptions.GetEffectiveModel();
        var workingDirectory = ResolveWorkingDirectory(geminiOptions.WorkingDirectory);

        var startInfo = new ProcessStartInfo
        {
            FileName = geminiOptions.GetEffectiveExecutablePath(),
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = Utf8NoBom,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        startInfo.ArgumentList.Add("-m");
        startInfo.ArgumentList.Add(model);
        startInfo.ArgumentList.Add("--approval-mode");
        startInfo.ArgumentList.Add("plan");
        startInfo.ArgumentList.Add("-p");
        startInfo.ArgumentList.Add(BuildComposedPrompt(request));

        string? existingNodeOptions;
        if (_nodeOptionsProvider is not null)
        {
            existingNodeOptions = _nodeOptionsProvider();
        }
        else
        {
            startInfo.Environment.TryGetValue("NODE_OPTIONS", out existingNodeOptions);
        }

        startInfo.Environment["NODE_OPTIONS"] = MergeNodeOptions(existingNodeOptions);

        return startInfo;
    }

    internal static string BuildComposedPrompt(RafenIAQueryRequest request)
    {
        var systemPrompt = request.IncludeRafeNoteContext
            ? OllamaRafenIAService.RafenIASystemPrompt + OllamaRafenIAService.RafeNoteContextAddendum
            : OllamaRafenIAService.RafenIASystemPrompt;

        return $"{systemPrompt}\n\nConsulta del usuario:\n{request.Prompt.Trim()}";
    }

    internal static string MergeNodeOptions(string? existingValue)
    {
        if (string.IsNullOrWhiteSpace(existingValue))
        {
            return Ipv4FirstNodeOption;
        }

        var trimmed = existingValue.Trim();
        var tokens = trimmed.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Any(static token => string.Equals(token, Ipv4FirstNodeOption, StringComparison.Ordinal)))
        {
            return trimmed;
        }

        return $"{trimmed} {Ipv4FirstNodeOption}";
    }

    internal static string ResolveWorkingDirectory(string? configuredWorkingDirectory)
    {
        if (!string.IsNullOrWhiteSpace(configuredWorkingDirectory))
        {
            var candidate = Path.GetFullPath(configuredWorkingDirectory.Trim());
            if (Directory.Exists(candidate))
            {
                return candidate;
            }
        }

        var scratchDirectory = Path.Combine(Path.GetTempPath(), ScratchDirectoryName);
        Directory.CreateDirectory(scratchDirectory);
        return scratchDirectory;
    }

    internal static bool IsCosmeticStderrLine(string line)
    {
        var clean = StripAnsi(line).Trim();
        if (string.IsNullOrWhiteSpace(clean))
        {
            return true;
        }

        if (clean.StartsWith("Warning:", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (clean.Contains("Ripgrep is not available", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (clean.StartsWith("(node:", StringComparison.OrdinalIgnoreCase)
            && clean.Contains("Warning", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (clean.StartsWith("(Use `node --trace-", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return false;
    }

    internal static bool ContainsFatalStderrSignal(IReadOnlyList<string> meaningfulStderrLines) =>
        meaningfulStderrLines.Any(static line =>
            FatalStderrSignals.Any(signal => line.Contains(signal, StringComparison.OrdinalIgnoreCase)));

    internal static string? SummarizeStderr(IReadOnlyList<string> meaningfulStderrLines)
    {
        if (meaningfulStderrLines.Count == 0)
        {
            return null;
        }

        var nonStackLines = meaningfulStderrLines
            .Where(static line => !IsStackTraceOrNoiseLine(line))
            .ToArray();

        var selected = nonStackLines.FirstOrDefault(static line =>
                FatalStderrSignals.Any(signal => line.Contains(signal, StringComparison.OrdinalIgnoreCase)))
            ?? nonStackLines.FirstOrDefault(static line =>
                line.Contains("error", StringComparison.OrdinalIgnoreCase))
            ?? nonStackLines.FirstOrDefault()
            ?? meaningfulStderrLines[0];

        var collapsed = WhitespaceCollapseRegex().Replace(selected.Trim(), " ");
        if (collapsed.Length > MaxErrorSummaryLength)
        {
            return string.Concat(collapsed.AsSpan(0, MaxErrorSummaryLength - 3), "...");
        }

        return collapsed;
    }

    private GeminiCliOptions GetGeminiOptions() =>
        _options.Value.GeminiCli ?? new GeminiCliOptions();

    private static IReadOnlyList<string> FilterMeaningfulStderrLines(IReadOnlyList<string> rawLines)
    {
        var result = new List<string>(rawLines.Count);
        foreach (var raw in rawLines)
        {
            if (IsCosmeticStderrLine(raw))
            {
                continue;
            }

            result.Add(StripAnsi(raw).Trim());
        }

        return result;
    }

    private static bool IsStackTraceOrNoiseLine(string trimmedLine) =>
        trimmedLine.StartsWith("at ", StringComparison.Ordinal)
        || trimmedLine.StartsWith("Node.js v", StringComparison.OrdinalIgnoreCase)
        || trimmedLine is "{" or "}" or "[" or "]" or "," or "};";

    private static async Task PumpStandardOutputAsync(
        StreamReader standardOutput,
        ChannelWriter<string> writer,
        CancellationToken cancellationToken)
    {
        try
        {
            while (true)
            {
                var line = await standardOutput.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                if (line is null)
                {
                    break;
                }

                await writer.WriteAsync(line, cancellationToken).ConfigureAwait(false);
            }

            writer.TryComplete();
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException or InvalidOperationException)
        {
            writer.TryComplete(ex);
        }
    }

    private static async Task<IReadOnlyList<string>> CollectStandardErrorAsync(
        StreamReader standardError,
        CancellationToken cancellationToken)
    {
        var lines = new List<string>();
        try
        {
            while (true)
            {
                var line = await standardError.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                if (line is null)
                {
                    break;
                }

                lines.Add(line);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException or InvalidOperationException)
        {
            // Pipe closed or cancelled while draining stderr.
        }

        return lines;
    }

    private void ThrowIfCancelledOrTimedOut(
        CancellationToken callerToken,
        CancellationTokenSource timeoutCts,
        TimeSpan timeout)
    {
        if (callerToken.IsCancellationRequested)
        {
            throw new OperationCanceledException("La consulta a Gemini CLI fue cancelada.", callerToken);
        }

        if (timeoutCts.IsCancellationRequested)
        {
            throw new RafenIAProviderException(
                ProviderId,
                $"Gemini CLI agotó el tiempo de espera ({(int)Math.Ceiling(timeout.TotalSeconds)}s).",
                isTimeout: true);
        }
    }

    private void ThrowForCancellationOrTimeout(
        CancellationToken callerToken,
        CancellationTokenSource timeoutCts,
        TimeSpan timeout)
    {
        ThrowIfCancelledOrTimedOut(callerToken, timeoutCts, timeout);

        throw new RafenIAProviderException(
            ProviderId,
            "La ejecución de Gemini CLI fue cancelada inesperadamente.");
    }

    private void TryKillProcessTree(IGeminiCliProcess process)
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
            _logger.LogDebug(ex, "Gemini CLI process already exited or could not be terminated.");
        }
    }

    private static async Task ObserveBackgroundTaskAsync(Task task)
    {
        try
        {
            await task.ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException or InvalidOperationException)
        {
            // Expected during cancellation or process teardown.
        }
    }

    private static string StripAnsi(string value) =>
        AnsiEscapeRegex().Replace(value, string.Empty);

    [GeneratedRegex(@"\x1B\[[0-9;]*[A-Za-z]", RegexOptions.CultureInvariant)]
    private static partial Regex AnsiEscapeRegex();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex WhitespaceCollapseRegex();
}
