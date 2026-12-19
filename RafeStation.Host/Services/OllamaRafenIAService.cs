using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RafeStation.Contracts.RafenIA;
using RafeStation.Core.Abstractions;
using HostOptions = RafeStation.Host.Configuration.HostOptions;

namespace RafeStation.Host.Services;

/// <summary>
/// Streaming local RafenIA provider and <see cref="IRafenIAService"/> implementation backed by an Ollama HTTP API server.
/// </summary>
public sealed class OllamaRafenIAService : IRafenIALocalProvider, IRafenIAService
{
    internal const string RafenIASystemPrompt =
        "Eres RafenIA, el asistente técnico directo del ecosistema RafeStudios " +
        "(RafeStation, Rafenely.UI.Foundation, RafeNote y nodos Linux/macOS/Windows en .NET). " +
        "Responde de forma clara, precisa, pragmática y concisa, priorizando soluciones técnicas accionables.";

    internal const string RafeNoteContextAddendum =
        " El usuario solicitó considerar contexto de RafeNote cuando esté disponible.";

    private const string DefaultFallbackModel = "llama3.2:3b";
    private const string OllamaPrefix = "ollama:";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly HttpClient _httpClient;
    private readonly IOptions<HostOptions> _options;
    private readonly ILogger<OllamaRafenIAService> _logger;
    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// Initializes a new instance of the <see cref="OllamaRafenIAService"/> class.
    /// </summary>
    /// <param name="httpClient">HTTP client used to stream requests to Ollama.</param>
    /// <param name="options">Host configuration providing <see cref="HostOptions.OllamaBaseUrl"/> and default model.</param>
    /// <param name="logger">Logger for diagnostics and error reporting.</param>
    /// <param name="timeProvider">Optional clock abstraction for UTC timestamps.</param>
    public OllamaRafenIAService(
        HttpClient httpClient,
        IOptions<HostOptions> options,
        ILogger<OllamaRafenIAService> logger,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);

        _httpClient = httpClient;
        _options = options;
        _logger = logger;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <inheritdoc />
    public string ProviderId => "ollama";

    /// <inheritdoc />
    public string EngineLabel => FormatEngineLabel(GetDefaultModel());

    /// <inheritdoc />
    public bool IsEnabled => true;

    /// <inheritdoc />
    public IAsyncEnumerable<RafenIAMessageDto> QueryAsync(
        RafenIAQueryRequest request,
        CancellationToken cancellationToken = default) =>
        QueryStreamAsync(request, cancellationToken);

    /// <inheritdoc />
    public async IAsyncEnumerable<RafenIAMessageDto> QueryStreamAsync(
        RafenIAQueryRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var model = ResolveModel(request.PreferredEngine);

        if (string.IsNullOrWhiteSpace(request.Prompt))
        {
            yield return CreateErrorMessage("El prompt para RafenIA no puede estar vacío.", model);
            yield break;
        }

        if (!TryBuildEndpointUri("/api/chat", out var endpointUri))
        {
            yield return CreateErrorMessage(
                $"URL de Ollama inválida en configuración: '{_options.Value.OllamaBaseUrl}'.",
                model);
            yield break;
        }

        var systemPrompt = request.IncludeRafeNoteContext
            ? RafenIASystemPrompt + RafeNoteContextAddendum
            : RafenIASystemPrompt;

        var payload = new OllamaChatRequest(
            Model: model,
            Stream: true,
            Messages:
            [
                new OllamaChatMessage("system", systemPrompt),
                new OllamaChatMessage("user", request.Prompt)
            ]);

        HttpResponseMessage? response = null;
        string? controlledError = null;

        try
        {
            using var httpRequest = new HttpRequestMessage(HttpMethod.Post, endpointUri)
            {
                Content = new StringContent(
                    JsonSerializer.Serialize(payload, JsonOptions),
                    Encoding.UTF8,
                    "application/json")
            };

            response = await _httpClient
                .SendAsync(httpRequest, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                var statusCode = (int)response.StatusCode;
                controlledError =
                    $"Ollama respondió con estado HTTP {statusCode} ({response.ReasonPhrase ?? response.StatusCode.ToString()}).";
                _logger.LogWarning("Ollama chat request failed with status {StatusCode} for model {Model}.", statusCode, model);
            }
        }
        catch (OperationCanceledException ex)
        {
            controlledError = cancellationToken.IsCancellationRequested
                ? "La consulta a RafenIA fue cancelada."
                : $"Tiempo de espera agotado al conectar con Ollama en {_options.Value.OllamaBaseUrl}.";
            _logger.LogInformation(ex, "Ollama chat request cancelled or timed out for model {Model}.", model);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            controlledError =
                $"RafenIA no pudo conectar con Ollama en {_options.Value.OllamaBaseUrl}: {ex.Message}";
            _logger.LogWarning(ex, "Network error calling Ollama at {BaseUrl}.", _options.Value.OllamaBaseUrl);
        }

        if (controlledError is not null || response is null)
        {
            response?.Dispose();
            yield return CreateErrorMessage(controlledError ?? "No se recibió respuesta de Ollama.", model);
            yield break;
        }

        using (response)
        {
            Stream? stream = null;
            try
            {
                stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                controlledError = "La consulta a RafenIA fue cancelada.";
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException)
            {
                controlledError = $"Error leyendo respuesta de Ollama: {ex.Message}";
                _logger.LogWarning(ex, "Failed to open Ollama response stream.");
            }

            if (controlledError is not null || stream is null)
            {
                yield return CreateErrorMessage(controlledError ?? "No se pudo abrir el stream de Ollama.", model);
                yield break;
            }

            await using (stream)
            using (var reader = new StreamReader(stream, Encoding.UTF8))
            {
                while (true)
                {
                    string? line = null;
                    try
                    {
                        line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        controlledError = "La consulta a RafenIA fue cancelada.";
                        break;
                    }
                    catch (Exception ex) when (ex is HttpRequestException or IOException)
                    {
                        controlledError = $"Se interrumpió la conexión con Ollama: {ex.Message}";
                        _logger.LogWarning(ex, "Ollama stream interrupted while reading chunks.");
                        break;
                    }

                    if (line is null)
                    {
                        break;
                    }

                    if (string.IsNullOrWhiteSpace(line))
                    {
                        continue;
                    }

                    OllamaChatChunk? chunk;
                    try
                    {
                        chunk = JsonSerializer.Deserialize<OllamaChatChunk>(line, JsonOptions);
                    }
                    catch (JsonException ex)
                    {
                        controlledError = $"Respuesta JSON inválida desde Ollama: {ex.Message}";
                        _logger.LogWarning(ex, "Malformed JSON chunk received from Ollama.");
                        break;
                    }

                    if (chunk is null)
                    {
                        continue;
                    }

                    if (!string.IsNullOrWhiteSpace(chunk.Error))
                    {
                        controlledError = $"Error reportado por Ollama: {chunk.Error}";
                        break;
                    }

                    var content = chunk.Message?.Content;
                    if (!string.IsNullOrEmpty(content))
                    {
                        var role = string.IsNullOrWhiteSpace(chunk.Message?.Role)
                            ? "assistant"
                            : chunk.Message!.Role!;
                        var engineUsed = FormatEngineLabel(
                            string.IsNullOrWhiteSpace(chunk.Model) ? model : chunk.Model);

                        yield return new RafenIAMessageDto(
                            Role: role,
                            Content: content,
                            EngineUsed: engineUsed,
                            TimestampUtc: _timeProvider.GetUtcNow());
                    }

                    if (chunk.Done)
                    {
                        break;
                    }
                }
            }
        }

        if (controlledError is not null)
        {
            yield return CreateErrorMessage(controlledError, model);
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<string>> GetAvailableEnginesAsync(
        CancellationToken cancellationToken = default)
    {
        var defaultModel = ResolveModel(null);

        if (!TryBuildEndpointUri("/api/tags", out var tagsUri))
        {
            return [defaultModel];
        }

        try
        {
            using var response = await _httpClient.GetAsync(tagsUri, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return [defaultModel];
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            var tags = await JsonSerializer
                .DeserializeAsync<OllamaTagsResponse>(stream, JsonOptions, cancellationToken)
                .ConfigureAwait(false);

            var models = tags?.Models?
                .Select(static m => m.Name)
                .Where(static name => !string.IsNullOrWhiteSpace(name))
                .Select(static name => name!.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            return models is { Length: > 0 } ? models : [defaultModel];
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException or OperationCanceledException)
        {
            if (ex is OperationCanceledException && cancellationToken.IsCancellationRequested)
            {
                throw;
            }

            _logger.LogDebug(ex, "Could not query Ollama tags at {Uri}; falling back to default model.", tagsUri);
            return [defaultModel];
        }
    }

    private string GetDefaultModel() =>
        string.IsNullOrWhiteSpace(_options.Value.DefaultOllamaModel)
            ? DefaultFallbackModel
            : _options.Value.DefaultOllamaModel.Trim();

    private string ResolveModel(string? preferredEngine)
    {
        if (!string.IsNullOrWhiteSpace(preferredEngine))
        {
            var trimmed = preferredEngine.Trim();
            if (trimmed.StartsWith(OllamaPrefix, StringComparison.OrdinalIgnoreCase) && trimmed.Length > OllamaPrefix.Length)
            {
                var explicitModel = trimmed[OllamaPrefix.Length..].Trim();
                if (!string.IsNullOrWhiteSpace(explicitModel))
                {
                    return explicitModel;
                }
            }
        }

        return GetDefaultModel();
    }

    internal static string FormatEngineLabel(string model)
    {
        var trimmed = string.IsNullOrWhiteSpace(model) ? DefaultFallbackModel : model.Trim();
        return trimmed.StartsWith(OllamaPrefix, StringComparison.OrdinalIgnoreCase)
            ? trimmed
            : $"{OllamaPrefix}{trimmed}";
    }

    private bool TryBuildEndpointUri(string relativePath, out Uri? uri)
    {
        uri = null;
        var baseUrl = _options.Value.OllamaBaseUrl;
        if (string.IsNullOrWhiteSpace(baseUrl) ||
            !Uri.TryCreate(baseUrl.TrimEnd('/') + "/", UriKind.Absolute, out var baseUri))
        {
            return false;
        }

        uri = new Uri(baseUri, relativePath.TrimStart('/'));
        return true;
    }

    private RafenIAMessageDto CreateErrorMessage(string errorMessage, string model) =>
        new(
            Role: "system",
            Content: errorMessage,
            EngineUsed: FormatEngineLabel(model),
            TimestampUtc: _timeProvider.GetUtcNow());

    private sealed record OllamaChatRequest(
        [property: JsonPropertyName("model")] string Model,
        [property: JsonPropertyName("stream")] bool Stream,
        [property: JsonPropertyName("messages")] IReadOnlyList<OllamaChatMessage> Messages);

    private sealed record OllamaChatMessage(
        [property: JsonPropertyName("role")] string? Role,
        [property: JsonPropertyName("content")] string? Content);

    private sealed record OllamaChatChunk(
        [property: JsonPropertyName("model")] string? Model,
        [property: JsonPropertyName("message")] OllamaChatMessage? Message,
        [property: JsonPropertyName("done")] bool Done,
        [property: JsonPropertyName("error")] string? Error);

    private sealed record OllamaTagsResponse(
        [property: JsonPropertyName("models")] IReadOnlyList<OllamaModelInfo>? Models);

    private sealed record OllamaModelInfo(
        [property: JsonPropertyName("name")] string? Name);
}
