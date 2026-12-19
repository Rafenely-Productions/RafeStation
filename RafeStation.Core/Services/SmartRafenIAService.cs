using System.Runtime.CompilerServices;
using RafeStation.Contracts.RafenIA;
using RafeStation.Core.Abstractions;

namespace RafeStation.Core.Services;

/// <summary>
/// Hybrid RafenIA router orchestrating <see cref="RafenIAEngineMode.Auto"/>,
/// <see cref="RafenIAEngineMode.Local"/>, and <see cref="RafenIAEngineMode.Cloud"/> execution
/// with thread-safe cloud cooldown tracking and automatic pre-content fallback to local inference.
/// </summary>
public sealed class SmartRafenIAService : IRafenIAService
{
    private readonly IRafenIALocalProvider _localProvider;
    private readonly IRafenIACloudProvider _cloudProvider;
    private readonly IRafenIACloudCooldownTracker _cooldownTracker;
    private readonly TimeSpan _cloudCooldownDuration;
    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// Initializes a new instance of the <see cref="SmartRafenIAService"/> class.
    /// </summary>
    /// <param name="localProvider">Local inference provider (for example, Ollama).</param>
    /// <param name="cloudProvider">Cloud inference provider (for example, Gemini CLI).</param>
    /// <param name="cooldownTracker">Singleton cooldown tracker recording recent cloud failures.</param>
    /// <param name="routingOptions">Optional routing configuration specifying cloud cooldown duration.</param>
    /// <param name="timeProvider">Optional clock abstraction used for UTC error timestamps.</param>
    public SmartRafenIAService(
        IRafenIALocalProvider localProvider,
        IRafenIACloudProvider cloudProvider,
        IRafenIACloudCooldownTracker cooldownTracker,
        RafenIARoutingOptions? routingOptions = null,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(localProvider);
        ArgumentNullException.ThrowIfNull(cloudProvider);
        ArgumentNullException.ThrowIfNull(cooldownTracker);

        _localProvider = localProvider;
        _cloudProvider = cloudProvider;
        _cooldownTracker = cooldownTracker;

        var configuredDuration = (routingOptions ?? new RafenIARoutingOptions()).CloudCooldownDuration;
        _cloudCooldownDuration = configuredDuration < TimeSpan.Zero ? TimeSpan.Zero : configuredDuration;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<RafenIAMessageDto> QueryStreamAsync(
        RafenIAQueryRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        var mode = RafenIAEngineModes.Parse(request.PreferredEngine);

        if (string.IsNullOrWhiteSpace(request.Prompt))
        {
            var emptyPromptEngine = mode switch
            {
                RafenIAEngineMode.Local => _localProvider.EngineLabel,
                RafenIAEngineMode.Cloud => _cloudProvider.EngineLabel,
                _ => _cloudProvider.IsEnabled && !_cooldownTracker.IsInCooldown()
                    ? _cloudProvider.EngineLabel
                    : RafenIAEngineModes.WithFallbackSuffix(_localProvider.EngineLabel)
            };

            yield return CreateErrorMessage("El prompt para RafenIA no puede estar vacío.", emptyPromptEngine);
            yield break;
        }

        if (mode == RafenIAEngineMode.Local)
        {
            await foreach (var message in StreamLocalAsync(request, markAsFallback: false, cancellationToken).ConfigureAwait(false))
            {
                yield return message;
            }

            yield break;
        }

        if (mode == RafenIAEngineMode.Cloud)
        {
            await foreach (var message in StreamCloudOnlyAsync(request, cancellationToken).ConfigureAwait(false))
            {
                yield return message;
            }

            yield break;
        }

        await foreach (var message in StreamAutoAsync(request, cancellationToken).ConfigureAwait(false))
        {
            yield return message;
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<string>> GetAvailableEnginesAsync(
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var engines = new List<string>(2);

        if (_cloudProvider.IsEnabled && !string.IsNullOrWhiteSpace(_cloudProvider.EngineLabel))
        {
            engines.Add(_cloudProvider.EngineLabel.Trim());
        }

        if (_localProvider.IsEnabled && !string.IsNullOrWhiteSpace(_localProvider.EngineLabel))
        {
            engines.Add(_localProvider.EngineLabel.Trim());
        }

        return Task.FromResult<IReadOnlyList<string>>(engines);
    }

    private async IAsyncEnumerable<RafenIAMessageDto> StreamAutoAsync(
        RafenIAQueryRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (!_cloudProvider.IsEnabled || _cooldownTracker.IsInCooldown())
        {
            await foreach (var message in StreamLocalAsync(request, markAsFallback: true, cancellationToken).ConfigureAwait(false))
            {
                yield return message;
            }

            yield break;
        }

        var emittedContent = false;
        var shouldFallback = false;
        string? midStreamError = null;

        IAsyncEnumerator<RafenIAMessageDto>? enumerator = null;
        try
        {
            enumerator = _cloudProvider
                .QueryAsync(request, cancellationToken)
                .GetAsyncEnumerator(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            _cooldownTracker.RecordFailure(_cloudCooldownDuration);
            shouldFallback = true;
        }

        if (enumerator is not null)
        {
            await using (enumerator)
            {
                while (true)
                {
                    bool hasNext;
                    try
                    {
                        hasNext = await enumerator.MoveNextAsync().ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        _cooldownTracker.RecordFailure(_cloudCooldownDuration);
                        if (!emittedContent)
                        {
                            shouldFallback = true;
                        }
                        else
                        {
                            midStreamError = FormatMidStreamError(ex);
                        }

                        break;
                    }

                    if (!hasNext)
                    {
                        break;
                    }

                    var chunk = enumerator.Current;
                    if (!emittedContent && string.IsNullOrWhiteSpace(chunk.Content))
                    {
                        continue;
                    }

                    if (!string.IsNullOrWhiteSpace(chunk.Content))
                    {
                        emittedContent = true;
                    }

                    yield return NormalizeChunkEngine(chunk, _cloudProvider.EngineLabel, markAsFallback: false);
                }
            }
        }

        if (midStreamError is not null)
        {
            yield return CreateErrorMessage(midStreamError, _cloudProvider.EngineLabel);
            yield break;
        }

        if (!emittedContent && !shouldFallback)
        {
            _cooldownTracker.RecordFailure(_cloudCooldownDuration);
            shouldFallback = true;
        }

        if (shouldFallback)
        {
            cancellationToken.ThrowIfCancellationRequested();

            await foreach (var message in StreamLocalAsync(request, markAsFallback: true, cancellationToken).ConfigureAwait(false))
            {
                yield return message;
            }
        }
    }

    private async IAsyncEnumerable<RafenIAMessageDto> StreamCloudOnlyAsync(
        RafenIAQueryRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (!_cloudProvider.IsEnabled)
        {
            yield return CreateErrorMessage(
                "El motor Cloud (Gemini CLI) está deshabilitado en la configuración del Host.",
                _cloudProvider.EngineLabel);
            yield break;
        }

        var emittedContent = false;
        string? cloudError = null;

        IAsyncEnumerator<RafenIAMessageDto>? enumerator = null;
        try
        {
            enumerator = _cloudProvider
                .QueryAsync(request, cancellationToken)
                .GetAsyncEnumerator(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _cooldownTracker.RecordFailure(_cloudCooldownDuration);
            cloudError = FormatCloudOnlyError(ex, emittedContent: false);
        }

        if (enumerator is not null)
        {
            await using (enumerator)
            {
                while (true)
                {
                    bool hasNext;
                    try
                    {
                        hasNext = await enumerator.MoveNextAsync().ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        _cooldownTracker.RecordFailure(_cloudCooldownDuration);
                        cloudError = FormatCloudOnlyError(ex, emittedContent);
                        break;
                    }

                    if (!hasNext)
                    {
                        break;
                    }

                    var chunk = enumerator.Current;
                    if (!emittedContent && string.IsNullOrWhiteSpace(chunk.Content))
                    {
                        continue;
                    }

                    if (!string.IsNullOrWhiteSpace(chunk.Content))
                    {
                        emittedContent = true;
                    }

                    yield return NormalizeChunkEngine(chunk, _cloudProvider.EngineLabel, markAsFallback: false);
                }
            }
        }

        if (cloudError is not null)
        {
            yield return CreateErrorMessage(cloudError, _cloudProvider.EngineLabel);
            yield break;
        }

        if (!emittedContent)
        {
            _cooldownTracker.RecordFailure(_cloudCooldownDuration);
            yield return CreateErrorMessage(
                $"El motor Cloud ({_cloudProvider.EngineLabel}) no devolvió contenido para la consulta.",
                _cloudProvider.EngineLabel);
        }
    }

    private async IAsyncEnumerable<RafenIAMessageDto> StreamLocalAsync(
        RafenIAQueryRequest request,
        bool markAsFallback,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var defaultEngineLabel = markAsFallback
            ? RafenIAEngineModes.WithFallbackSuffix(_localProvider.EngineLabel)
            : _localProvider.EngineLabel;

        if (!_localProvider.IsEnabled)
        {
            yield return CreateErrorMessage(
                "El motor Local (Ollama) está deshabilitado en la configuración del Host.",
                defaultEngineLabel);
            yield break;
        }

        string? localError = null;
        IAsyncEnumerator<RafenIAMessageDto>? enumerator = null;

        try
        {
            enumerator = _localProvider
                .QueryAsync(request, cancellationToken)
                .GetAsyncEnumerator(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            localError = $"Error en motor Local ({_localProvider.EngineLabel}): {SanitizeErrorDetail(ex.Message)}";
        }

        if (enumerator is not null)
        {
            await using (enumerator)
            {
                while (true)
                {
                    bool hasNext;
                    try
                    {
                        hasNext = await enumerator.MoveNextAsync().ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        localError = $"Error en motor Local ({_localProvider.EngineLabel}): {SanitizeErrorDetail(ex.Message)}";
                        break;
                    }

                    if (!hasNext)
                    {
                        break;
                    }

                    yield return NormalizeChunkEngine(
                        enumerator.Current,
                        _localProvider.EngineLabel,
                        markAsFallback);
                }
            }
        }

        if (localError is not null)
        {
            yield return CreateErrorMessage(localError, defaultEngineLabel);
        }
    }

    private static RafenIAMessageDto NormalizeChunkEngine(
        RafenIAMessageDto chunk,
        string fallbackEngineLabel,
        bool markAsFallback)
    {
        var baseEngine = string.IsNullOrWhiteSpace(chunk.EngineUsed)
            ? fallbackEngineLabel
            : chunk.EngineUsed.Trim();

        var effectiveEngine = markAsFallback
            ? RafenIAEngineModes.WithFallbackSuffix(baseEngine)
            : baseEngine;

        return string.Equals(chunk.EngineUsed, effectiveEngine, StringComparison.Ordinal)
            ? chunk
            : chunk with { EngineUsed = effectiveEngine };
    }

    private string FormatCloudOnlyError(Exception ex, bool emittedContent)
    {
        var detail = SanitizeErrorDetail(ex.Message);
        return emittedContent
            ? $"\n\n[Error: la respuesta de {_cloudProvider.EngineLabel} se interrumpió: {detail}]"
            : $"Error en motor Cloud ({_cloudProvider.EngineLabel}): {detail}";
    }

    private string FormatMidStreamError(Exception ex)
    {
        var detail = SanitizeErrorDetail(ex.Message);
        return $"\n\n[Error: la respuesta de {_cloudProvider.EngineLabel} se interrumpió: {detail}]";
    }

    private static string SanitizeErrorDetail(string? message) =>
        string.IsNullOrWhiteSpace(message) ? "fallo inesperado del proveedor." : message.Trim();

    private RafenIAMessageDto CreateErrorMessage(string errorMessage, string engineLabel) =>
        new(
            Role: "system",
            Content: errorMessage,
            EngineUsed: engineLabel,
            TimestampUtc: _timeProvider.GetUtcNow());
}
