using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Rafenely.UI.Foundation.Abstractions;
using RafeStation.Client.Settings;
using RafeStation.Contracts.Events;
using RafeStation.Contracts.Nodes;
using RafeStation.Contracts.RafenIA;
using RafeStation.Contracts.Sessions;
using RafeStation.Contracts.Terminal;
using RafeStation.Core.Common;

namespace RafeStation.Client.Services;

/// <summary>
/// SignalR implementation of <see cref="IStationClient"/> connecting to <c>/hubs/station</c>
/// with automatic reconnection, Bearer <c>AccessTokenProvider</c> authentication, and <c>/health</c> probing.
/// </summary>
public sealed class SignalRStationClient : IStationClient
{
    private static readonly TimeSpan HealthProbeTimeout = TimeSpan.FromSeconds(10);

    private readonly IPreferencesStore _preferencesStore;
    private readonly ILogger<SignalRStationClient> _logger;
    private readonly Func<HttpMessageHandler>? _httpMessageHandlerFactory;
    private readonly HttpTransportType? _transports;
    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;
    private readonly SemaphoreSlim _connectionLock = new(1, 1);

    private HubConnection? _hubConnection;
    private Uri? _activeHubUri;
    private string? _activeApiToken;
    private StationConnectionState _state = StationConnectionState.Disconnected;
    private bool _disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="SignalRStationClient"/> class.
    /// </summary>
    /// <param name="preferencesStore">Preferences store providing persisted host URL and API token settings.</param>
    /// <param name="logger">Optional logger for SignalR transport diagnostics.</param>
    public SignalRStationClient(
        IPreferencesStore preferencesStore,
        ILogger<SignalRStationClient>? logger = null)
        : this(preferencesStore, httpClient: null, httpMessageHandlerFactory: null, transports: null, logger: logger)
    {
    }

    internal SignalRStationClient(
        IPreferencesStore preferencesStore,
        HttpClient? httpClient,
        Func<HttpMessageHandler>? httpMessageHandlerFactory,
        HttpTransportType? transports,
        ILogger<SignalRStationClient>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(preferencesStore);

        _preferencesStore = preferencesStore;
        _httpMessageHandlerFactory = httpMessageHandlerFactory;
        _transports = transports;
        _logger = logger ?? NullLogger<SignalRStationClient>.Instance;

        if (httpClient is not null)
        {
            _httpClient = httpClient;
            _ownsHttpClient = false;
        }
        else if (httpMessageHandlerFactory is not null)
        {
            _httpClient = new HttpClient(httpMessageHandlerFactory(), disposeHandler: true);
            _ownsHttpClient = true;
        }
        else
        {
            _httpClient = new HttpClient();
            _ownsHttpClient = true;
        }
    }

    /// <inheritdoc />
    public StationConnectionState State => _state;

    /// <inheritdoc />
    public string? HostUrl
    {
        get
        {
            var stored = _preferencesStore.Get(StationPreferenceKeys.HostUrl, string.Empty).Trim();
            return string.IsNullOrEmpty(stored) ? null : stored.TrimEnd('/');
        }
    }

    /// <inheritdoc />
    public string? LastError { get; private set; }

    /// <inheritdoc />
    public event Action<StationConnectionState>? ConnectionStateChanged;

    /// <inheritdoc />
    public async Task ConnectAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        await _connectionLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            await ConnectLockedAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _connectionLock.Release();
        }
    }

    /// <inheritdoc />
    public async Task DisconnectAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed)
        {
            return;
        }

        await _connectionLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await DisposeConnectionLockedAsync().ConfigureAwait(false);
            LastError = null;
            SetState(StationConnectionState.Disconnected);
        }
        finally
        {
            _connectionLock.Release();
        }
    }

    /// <inheritdoc />
    public async Task<Result<StationHealthStatus>> CheckHealthAsync(
        string? hostUrl = null,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var candidateUrl = hostUrl ?? _preferencesStore.Get(StationPreferenceKeys.HostUrl, string.Empty);
        if (!TryNormalizeBaseUri(candidateUrl, out var baseUriWithSlash, out _, out var validationError))
        {
            return Result<StationHealthStatus>.Failure(validationError);
        }

        var healthUri = new Uri(baseUriWithSlash, "health");

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(HealthProbeTimeout);

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, healthUri);
            var token = _preferencesStore.Get(StationPreferenceKeys.ApiToken, string.Empty).Trim();
            if (!string.IsNullOrEmpty(token))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            }

            using var response = await _httpClient
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token)
                .ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                return Result<StationHealthStatus>.Failure(
                    $"El Host respondió HTTP {(int)response.StatusCode} ({response.ReasonPhrase ?? "Error"}).");
            }

            var payload = await response.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
            return ParseHealthResponse(payload);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return Result<StationHealthStatus>.Failure("La comprobación de salud fue cancelada.");
        }
        catch (OperationCanceledException)
        {
            return Result<StationHealthStatus>.Failure("Tiempo de espera agotado al consultar /health.");
        }
        catch (HttpRequestException ex)
        {
            _logger.LogWarning(ex, "Health probe failed for {HealthUri}.", healthUri);
            return Result<StationHealthStatus>.Failure($"No se pudo alcanzar el Host: {ex.Message}");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Unexpected failure while probing {HealthUri}.", healthUri);
            return Result<StationHealthStatus>.Failure($"Error verificando /health: {ex.Message}");
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<NodeInfoDto>> GetNodesAsync(CancellationToken cancellationToken = default)
    {
        var connection = await EnsureConnectedAsync(cancellationToken).ConfigureAwait(false);
        var nodes = await connection
            .InvokeAsync<List<NodeInfoDto>>("GetNodes", cancellationToken)
            .ConfigureAwait(false);
        return nodes ?? [];
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<AgentSessionDto>> GetSessionsAsync(CancellationToken cancellationToken = default)
    {
        var connection = await EnsureConnectedAsync(cancellationToken).ConfigureAwait(false);
        var sessions = await connection
            .InvokeAsync<List<AgentSessionDto>>("GetSessions", cancellationToken)
            .ConfigureAwait(false);
        return sessions ?? [];
    }

    /// <inheritdoc />
    public async Task<AgentSessionDto> CreateSessionAsync(
        CreateSessionRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var connection = await EnsureConnectedAsync(cancellationToken).ConfigureAwait(false);
        return await connection
            .InvokeAsync<AgentSessionDto>("CreateSession", request, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task SendPromptAsync(
        SendPromptRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var connection = await EnsureConnectedAsync(cancellationToken).ConfigureAwait(false);
        await connection
            .InvokeAsync("SendPrompt", request, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task ResolvePermissionAsync(
        PermissionDecisionRequest decision,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(decision);

        var connection = await EnsureConnectedAsync(cancellationToken).ConfigureAwait(false);
        await connection
            .InvokeAsync("ResolvePermission", decision, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task CancelTurnAsync(
        string sessionId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);

        var connection = await EnsureConnectedAsync(cancellationToken).ConfigureAwait(false);
        await connection
            .InvokeAsync("CancelTurn", sessionId, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<AgentEventDto> StreamSessionEventsAsync(
        string sessionId,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);

        var connection = await EnsureConnectedAsync(cancellationToken).ConfigureAwait(false);
        await foreach (var agentEvent in connection
            .StreamAsync<AgentEventDto>("StreamSessionEvents", sessionId, cancellationToken)
            .WithCancellation(cancellationToken)
            .ConfigureAwait(false))
        {
            yield return agentEvent;
        }
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<TerminalOutputChunk> ExecuteTerminalCommandAsync(
        TerminalCommandRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var connection = await EnsureConnectedAsync(cancellationToken).ConfigureAwait(false);
        await foreach (var chunk in connection
            .StreamAsync<TerminalOutputChunk>("ExecuteTerminalCommand", request, cancellationToken)
            .WithCancellation(cancellationToken)
            .ConfigureAwait(false))
        {
            yield return chunk;
        }
    }

    /// <inheritdoc />
    public async Task CancelTerminalCommandAsync(
        string executionId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executionId);

        var connection = await EnsureConnectedAsync(cancellationToken).ConfigureAwait(false);
        await connection
            .InvokeAsync("CancelTerminalCommand", executionId, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<RafenIAMessageDto> QueryRafenIAAsync(
        RafenIAQueryRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var connection = await EnsureConnectedAsync(cancellationToken).ConfigureAwait(false);
        await foreach (var message in connection
            .StreamAsync<RafenIAMessageDto>("QueryRafenIA", request, cancellationToken)
            .WithCancellation(cancellationToken)
            .ConfigureAwait(false))
        {
            yield return message;
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<string>> GetRafenIAEnginesAsync(CancellationToken cancellationToken = default)
    {
        var connection = await EnsureConnectedAsync(cancellationToken).ConfigureAwait(false);
        var engines = await connection
            .InvokeAsync<List<string>>("GetRafenIAEngines", cancellationToken)
            .ConfigureAwait(false);
        return engines ?? [];
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        await _connectionLock.WaitAsync().ConfigureAwait(false);
        try
        {
            await DisposeConnectionLockedAsync().ConfigureAwait(false);
        }
        finally
        {
            _connectionLock.Release();
            _connectionLock.Dispose();
        }

        if (_ownsHttpClient)
        {
            _httpClient.Dispose();
        }
    }

    private async Task<HubConnection> EnsureConnectedAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        await _connectionLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return await ConnectLockedAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _connectionLock.Release();
        }
    }

    private async Task<HubConnection> ConnectLockedAsync(CancellationToken cancellationToken)
    {
        var rawUrl = _preferencesStore.Get(StationPreferenceKeys.HostUrl, string.Empty);
        var apiToken = _preferencesStore.Get(StationPreferenceKeys.ApiToken, string.Empty).Trim();

        if (!TryNormalizeBaseUri(rawUrl, out var baseUriWithSlash, out _, out var validationError))
        {
            await DisposeConnectionLockedAsync().ConfigureAwait(false);
            LastError = validationError;
            SetState(StationConnectionState.Disconnected);
            throw new InvalidOperationException(validationError);
        }

        var hubUri = new Uri(baseUriWithSlash, "hubs/station");

        if (_hubConnection is { State: HubConnectionState.Connected } existing &&
            Uri.Compare(_activeHubUri, hubUri, UriComponents.AbsoluteUri, UriFormat.SafeUnescaped, StringComparison.OrdinalIgnoreCase) == 0 &&
            string.Equals(_activeApiToken, apiToken, StringComparison.Ordinal))
        {
            SetState(StationConnectionState.Connected);
            return existing;
        }

        await DisposeConnectionLockedAsync().ConfigureAwait(false);

        LastError = null;
        SetState(StationConnectionState.Connecting);

        var connection = BuildHubConnection(hubUri);
        _hubConnection = connection;
        _activeHubUri = hubUri;
        _activeApiToken = apiToken;

        try
        {
            await connection.StartAsync(cancellationToken).ConfigureAwait(false);
            LastError = null;
            SetState(StationConnectionState.Connected);
            return connection;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to connect to StationHub at {HubUri}.", hubUri);
            _hubConnection = null;
            _activeHubUri = null;
            _activeApiToken = null;
            LastError = ex.Message;
            SetState(StationConnectionState.Disconnected);

            try
            {
                await connection.DisposeAsync().ConfigureAwait(false);
            }
            catch
            {
                // Ignore cleanup failure after unsuccessful start.
            }

            throw;
        }
    }

    private HubConnection BuildHubConnection(Uri hubUri)
    {
        var connection = new HubConnectionBuilder()
            .WithUrl(hubUri, options =>
            {
                options.AccessTokenProvider = () =>
                {
                    var token = _preferencesStore.Get(StationPreferenceKeys.ApiToken, string.Empty).Trim();
                    return Task.FromResult<string?>(string.IsNullOrEmpty(token) ? null : token);
                };

                if (_httpMessageHandlerFactory is not null)
                {
                    options.HttpMessageHandlerFactory = _ => _httpMessageHandlerFactory();
                }

                if (_transports.HasValue)
                {
                    options.Transports = _transports.Value;
                }
            })
            .WithAutomaticReconnect(new StationReconnectRetryPolicy())
            .Build();

        connection.Reconnecting += error =>
        {
            if (!ReferenceEquals(_hubConnection, connection))
            {
                return Task.CompletedTask;
            }

            LastError = error?.Message;
            SetState(StationConnectionState.Reconnecting);
            return Task.CompletedTask;
        };

        connection.Reconnected += _ =>
        {
            if (!ReferenceEquals(_hubConnection, connection))
            {
                return Task.CompletedTask;
            }

            LastError = null;
            SetState(StationConnectionState.Connected);
            return Task.CompletedTask;
        };

        connection.Closed += error =>
        {
            if (!ReferenceEquals(_hubConnection, connection))
            {
                return Task.CompletedTask;
            }

            LastError = error?.Message;
            SetState(StationConnectionState.Disconnected);
            return Task.CompletedTask;
        };

        return connection;
    }

    private async Task DisposeConnectionLockedAsync()
    {
        var existing = _hubConnection;
        _hubConnection = null;
        _activeHubUri = null;
        _activeApiToken = null;

        if (existing is null)
        {
            return;
        }

        try
        {
            await existing.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Error while disposing previous SignalR HubConnection.");
        }
    }

    private void SetState(StationConnectionState newState)
    {
        if (_state == newState)
        {
            return;
        }

        _state = newState;
        ConnectionStateChanged?.Invoke(newState);
    }

    /// <summary>
    /// Validates and normalizes a candidate RafeStation Host URL.
    /// </summary>
    internal static bool TryNormalizeBaseUri(
        string? rawUrl,
        out Uri baseUriWithSlash,
        out string displayUrl,
        out string error)
    {
        var trimmed = rawUrl?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            baseUriWithSlash = null!;
            displayUrl = string.Empty;
            error = "No se ha configurado la URL del Host. Configúrala en Ajustes (/settings).";
            return false;
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var parsed) ||
            (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps))
        {
            baseUriWithSlash = null!;
            displayUrl = string.Empty;
            error = "La URL del Host debe ser una dirección HTTP o HTTPS válida.";
            return false;
        }

        displayUrl = trimmed.TrimEnd('/');
        baseUriWithSlash = new Uri($"{displayUrl}/", UriKind.Absolute);
        error = string.Empty;
        return true;
    }

    private static Result<StationHealthStatus> ParseHealthResponse(string payload)
    {
        if (string.IsNullOrWhiteSpace(payload))
        {
            return Result<StationHealthStatus>.Failure("La respuesta de /health está vacía.");
        }

        try
        {
            using var document = JsonDocument.Parse(payload);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return Result<StationHealthStatus>.Failure("La respuesta de /health no tiene formato JSON válido.");
            }

            var status = TryGetString(root, "status") ?? "unknown";
            if (!string.Equals(status, "ok", StringComparison.OrdinalIgnoreCase))
            {
                return Result<StationHealthStatus>.Failure($"El Host reportó estado '{status}'.");
            }

            var service = TryGetString(root, "service") ?? "RafeStation.Host";
            var timestampUtc = TryGetString(root, "timestampUtc") is { } rawTimestamp &&
                               DateTimeOffset.TryParse(rawTimestamp, out var parsedTimestamp)
                ? parsedTimestamp
                : DateTimeOffset.UtcNow;

            string? nodeId = null;
            string? nodeName = null;
            if (root.TryGetProperty("node", out var nodeProp) && nodeProp.ValueKind == JsonValueKind.Object)
            {
                nodeId = TryGetString(nodeProp, "id");
                nodeName = TryGetString(nodeProp, "name");
            }

            return Result<StationHealthStatus>.Success(
                new StationHealthStatus(status, service, timestampUtc, nodeId, nodeName));
        }
        catch (JsonException ex)
        {
            return Result<StationHealthStatus>.Failure($"Respuesta JSON inválida de /health: {ex.Message}");
        }
    }

    private static string? TryGetString(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out var prop) || prop.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        var value = prop.GetString();
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    private sealed class StationReconnectRetryPolicy : IRetryPolicy
    {
        private static readonly TimeSpan[] Delays =
        [
            TimeSpan.Zero,
            TimeSpan.FromSeconds(2),
            TimeSpan.FromSeconds(5),
            TimeSpan.FromSeconds(10),
            TimeSpan.FromSeconds(20),
            TimeSpan.FromSeconds(30)
        ];

        public TimeSpan? NextRetryDelay(RetryContext retryContext)
        {
            var index = (int)Math.Min(retryContext.PreviousRetryCount, Delays.Length - 1);
            return Delays[index];
        }
    }
}
