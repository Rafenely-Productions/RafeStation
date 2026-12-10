using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RafeStation.Contracts.Events;
using RafeStation.Contracts.Sessions;
using RafeStation.Core.Abstractions;
using RafeStation.Core.Common;
using HostOptions = RafeStation.Host.Configuration.HostOptions;

namespace RafeStation.Host.Services;

/// <summary>
/// Antigravity ACP (<c>agy acp</c>) implementation of <see cref="IAgentRuntime"/> that bridges
/// JSON-RPC 2.0 messages over stdin/stdout to strongly typed <see cref="AgentEventDto"/> streams.
/// </summary>
public sealed class AcpAgentRuntime : IAgentRuntime, IAsyncDisposable
{
    private static readonly TimeSpan HandshakeTimeout = TimeSpan.FromSeconds(15);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly IOptions<HostOptions> _options;
    private readonly ISessionStore _sessionStore;
    private readonly Func<IProcessTransport> _transportFactory;
    private readonly ILogger<AcpAgentRuntime> _logger;
    private readonly TimeProvider _timeProvider;
    private readonly ConcurrentDictionary<string, AcpSessionContext> _sessions = new(StringComparer.Ordinal);

    /// <summary>
    /// Initializes a new instance of the <see cref="AcpAgentRuntime"/> class using standard OS process transports.
    /// </summary>
    /// <param name="options">Host configuration supplying the <c>agy</c> executable path and defaults.</param>
    /// <param name="sessionStore">Session store synchronized with incoming permission requests and turn completions.</param>
    /// <param name="logger">Logger for protocol diagnostics.</param>
    /// <param name="timeProvider">Optional clock abstraction for UTC timestamps.</param>
    public AcpAgentRuntime(
        IOptions<HostOptions> options,
        ISessionStore sessionStore,
        ILogger<AcpAgentRuntime> logger,
        TimeProvider? timeProvider = null)
        : this(
            options,
            sessionStore,
            () => new StandardProcessTransport(logger),
            logger,
            timeProvider)
    {
    }

    internal AcpAgentRuntime(
        IOptions<HostOptions> options,
        ISessionStore sessionStore,
        Func<IProcessTransport> transportFactory,
        ILogger<AcpAgentRuntime> logger,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(sessionStore);
        ArgumentNullException.ThrowIfNull(transportFactory);
        ArgumentNullException.ThrowIfNull(logger);

        _options = options;
        _sessionStore = sessionStore;
        _transportFactory = transportFactory;
        _logger = logger;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <inheritdoc />
    public AgentProvider Provider => AgentProvider.Antigravity;

    /// <inheritdoc />
    public async Task<Result<AgentSessionDto>> StartSessionAsync(
        CreateSessionRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var sessionId = Guid.NewGuid().ToString("N");
        var workingDirectory = string.IsNullOrWhiteSpace(request.WorkingDirectory)
            ? _options.Value.GetEffectiveWorkingDirectory()
            : request.WorkingDirectory.Trim();

        var executablePath = string.IsNullOrWhiteSpace(_options.Value.AgyExecutablePath)
            ? "agy"
            : _options.Value.AgyExecutablePath.Trim();

        var transport = _transportFactory();
        var context = new AcpSessionContext(sessionId, transport);

        try
        {
            await transport
                .StartAsync(executablePath, ["acp"], workingDirectory, cancellationToken)
                .ConfigureAwait(false);

            StartReadLoop(context);

            await SendInitializeHandshakeAsync(context, cancellationToken).ConfigureAwait(false);
            var externalSessionId = await CreateExternalSessionAsync(context, workingDirectory, cancellationToken)
                .ConfigureAwait(false);

            context.ExternalSessionId = externalSessionId;

            var now = _timeProvider.GetUtcNow();
            var initialState = AgentSessionState.Idle;

            if (!string.IsNullOrWhiteSpace(request.InitialPrompt))
            {
                await DispatchPromptAsync(
                    context,
                    new SendPromptRequest(sessionId, request.InitialPrompt),
                    cancellationToken).ConfigureAwait(false);
                initialState = AgentSessionState.Running;
            }

            var session = new AgentSessionDto(
                SessionId: sessionId,
                NodeId: request.NodeId,
                Provider: AgentProvider.Antigravity,
                WorkingDirectory: workingDirectory,
                State: initialState,
                CreatedAtUtc: now,
                UpdatedAtUtc: now,
                Title: request.Title,
                ExternalSessionId: externalSessionId);

            context.LatestSnapshot = session;
            _sessions[sessionId] = context;

            return Result<AgentSessionDto>.Success(session);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await context.DisposeAsync().ConfigureAwait(false);
            return Result<AgentSessionDto>.Failure("Starting ACP session was cancelled.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to start ACP session {SessionId} using '{Executable}'.", sessionId, executablePath);
            await context.DisposeAsync().ConfigureAwait(false);
            return Result<AgentSessionDto>.Failure($"Failed to start ACP session: {ex.Message}");
        }
    }

    /// <inheritdoc />
    public async Task<Result<AgentSessionDto>> ResumeSessionAsync(
        string sessionId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return Result<AgentSessionDto>.Failure("SessionId is required.");
        }

        if (_sessions.TryGetValue(sessionId, out var activeContext) && activeContext.Transport.IsRunning)
        {
            var stored = await _sessionStore.GetSessionAsync(sessionId, cancellationToken).ConfigureAwait(false);
            var baseSnapshot = stored ?? activeContext.LatestSnapshot;
            if (baseSnapshot is not null)
            {
                var snapshot = baseSnapshot with
                {
                    UpdatedAtUtc = _timeProvider.GetUtcNow()
                };
                activeContext.LatestSnapshot = snapshot;
                return Result<AgentSessionDto>.Success(snapshot);
            }
        }

        var existingSession = await _sessionStore.GetSessionAsync(sessionId, cancellationToken).ConfigureAwait(false);
        if (existingSession is null)
        {
            return Result<AgentSessionDto>.Failure($"ACP session '{sessionId}' was not found.");
        }

        var executablePath = string.IsNullOrWhiteSpace(_options.Value.AgyExecutablePath)
            ? "agy"
            : _options.Value.AgyExecutablePath.Trim();

        var transport = _transportFactory();
        var context = new AcpSessionContext(sessionId, transport)
        {
            ExternalSessionId = existingSession.ExternalSessionId ?? sessionId
        };

        try
        {
            await transport
                .StartAsync(executablePath, ["acp"], existingSession.WorkingDirectory, cancellationToken)
                .ConfigureAwait(false);

            StartReadLoop(context);
            await SendInitializeHandshakeAsync(context, cancellationToken).ConfigureAwait(false);

            if (!string.IsNullOrWhiteSpace(existingSession.ExternalSessionId))
            {
                await LoadExternalSessionAsync(
                    context,
                    existingSession.ExternalSessionId,
                    existingSession.WorkingDirectory,
                    cancellationToken).ConfigureAwait(false);
            }
            else
            {
                context.ExternalSessionId = await CreateExternalSessionAsync(
                    context,
                    existingSession.WorkingDirectory,
                    cancellationToken).ConfigureAwait(false);
            }

            var resumed = existingSession with
            {
                State = AgentSessionState.Idle,
                ExternalSessionId = context.ExternalSessionId,
                UpdatedAtUtc = _timeProvider.GetUtcNow(),
                LastError = null
            };

            context.LatestSnapshot = resumed;
            _sessions[sessionId] = context;
            return Result<AgentSessionDto>.Success(resumed);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to resume ACP session {SessionId}.", sessionId);
            await context.DisposeAsync().ConfigureAwait(false);
            return Result<AgentSessionDto>.Failure($"Failed to resume ACP session: {ex.Message}");
        }
    }

    /// <inheritdoc />
    public async Task<Result> SendPromptAsync(
        SendPromptRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (string.IsNullOrWhiteSpace(request.SessionId))
        {
            return Result.Failure("SessionId is required.");
        }

        if (string.IsNullOrWhiteSpace(request.Prompt))
        {
            return Result.Failure("Prompt cannot be empty.");
        }

        if (!_sessions.TryGetValue(request.SessionId, out var context) || !context.Transport.IsRunning)
        {
            return Result.Failure($"ACP session '{request.SessionId}' is not running.");
        }

        try
        {
            await DispatchPromptAsync(context, request, cancellationToken).ConfigureAwait(false);
            return Result.Success();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to send prompt to ACP session {SessionId}.", request.SessionId);
            return Result.Failure($"Failed to send prompt to ACP runtime: {ex.Message}");
        }
    }

    /// <inheritdoc />
    public async Task<Result> ResolvePermissionAsync(
        PermissionDecisionRequest decision,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(decision);

        if (string.IsNullOrWhiteSpace(decision.SessionId) || string.IsNullOrWhiteSpace(decision.RequestId))
        {
            return Result.Failure("SessionId and RequestId are required.");
        }

        if (!_sessions.TryGetValue(decision.SessionId, out var context) || !context.Transport.IsRunning)
        {
            return Result.Failure($"ACP session '{decision.SessionId}' is not running.");
        }

        if (!context.PendingPermissions.TryRemove(decision.RequestId, out var pending))
        {
            return Result.Failure(
                $"No pending ACP permission request '{decision.RequestId}' was found for session '{decision.SessionId}'.");
        }

        var selectedOptionId = SelectPermissionOptionId(pending.Options, decision.Approved, decision.RememberForSession);
        var responsePayload = new Dictionary<string, object?>
        {
            ["jsonrpc"] = "2.0",
            ["id"] = pending.RpcId,
            ["result"] = new Dictionary<string, object?>
            {
                ["outcome"] = new Dictionary<string, object?>
                {
                    ["outcome"] = "selected",
                    ["optionId"] = selectedOptionId
                }
            }
        };

        try
        {
            var json = JsonSerializer.Serialize(responsePayload, JsonOptions);
            await context.Transport.WriteLineAsync(json, cancellationToken).ConfigureAwait(false);
            return Result.Success();
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "Failed to write permission decision {RequestId} for ACP session {SessionId}.",
                decision.RequestId,
                decision.SessionId);
            return Result.Failure($"Failed to deliver permission decision: {ex.Message}");
        }
    }

    /// <inheritdoc />
    public async Task<Result> CancelTurnAsync(
        string sessionId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return Result.Failure("SessionId is required.");
        }

        if (!_sessions.TryGetValue(sessionId, out var context) || !context.Transport.IsRunning)
        {
            return Result.Failure($"ACP session '{sessionId}' is not running.");
        }

        try
        {
            foreach (var requestId in context.PendingPermissions.Keys.ToArray())
            {
                if (context.PendingPermissions.TryRemove(requestId, out var pending))
                {
                    var cancelledResponse = new Dictionary<string, object?>
                    {
                        ["jsonrpc"] = "2.0",
                        ["id"] = pending.RpcId,
                        ["result"] = new Dictionary<string, object?>
                        {
                            ["outcome"] = new Dictionary<string, object?>
                            {
                                ["outcome"] = "cancelled"
                            }
                        }
                    };

                    var responseJson = JsonSerializer.Serialize(cancelledResponse, JsonOptions);
                    await context.Transport.WriteLineAsync(responseJson, cancellationToken).ConfigureAwait(false);
                }
            }

            var cancelNotification = new Dictionary<string, object?>
            {
                ["jsonrpc"] = "2.0",
                ["method"] = "session/cancel",
                ["params"] = new Dictionary<string, object?>
                {
                    ["sessionId"] = context.ExternalSessionId
                }
            };

            var json = JsonSerializer.Serialize(cancelNotification, JsonOptions);
            await context.Transport.WriteLineAsync(json, cancellationToken).ConfigureAwait(false);
            return Result.Success();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to cancel active turn for ACP session {SessionId}.", sessionId);
            return Result.Failure($"Failed to cancel turn in ACP runtime: {ex.Message}");
        }
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<AgentEventDto> ReadEventsAsync(
        string sessionId,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sessionId) || !_sessions.TryGetValue(sessionId, out var context))
        {
            yield break;
        }

        var (historySnapshot, subscription) = context.Subscribe();
        long lastYieldedSequence = 0;

        try
        {
            foreach (var historicalEvent in historySnapshot)
            {
                cancellationToken.ThrowIfCancellationRequested();
                lastYieldedSequence = historicalEvent.Sequence;
                yield return historicalEvent;
            }

            await foreach (var liveEvent in subscription.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                if (liveEvent.Sequence <= lastYieldedSequence)
                {
                    continue;
                }

                lastYieldedSequence = liveEvent.Sequence;
                yield return liveEvent;
            }
        }
        finally
        {
            context.Unsubscribe(subscription);
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        var contexts = _sessions.Values.ToArray();
        _sessions.Clear();

        foreach (var context in contexts)
        {
            await context.DisposeAsync().ConfigureAwait(false);
        }
    }

    private void StartReadLoop(AcpSessionContext context)
    {
        context.ReadLoopTask = Task.Run(() => ReadLoopAsync(context), CancellationToken.None);
    }

    private async Task ReadLoopAsync(AcpSessionContext context)
    {
        try
        {
            await foreach (var line in context.Transport.ReadLinesAsync(context.ReadLoopCts.Token).ConfigureAwait(false))
            {
                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                await ProcessIncomingMessageAsync(context, line).ConfigureAwait(false);
            }

            if (!context.ReadLoopCts.IsCancellationRequested && !context.ActivePromptIds.IsEmpty)
            {
                EmitEvent(context, AgentEventKind.Error, "ACP agent process exited unexpectedly.");
                await UpdateSessionStateAsync(
                    context,
                    AgentSessionState.Faulted,
                    "ACP agent process exited unexpectedly.").ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (context.ReadLoopCts.IsCancellationRequested)
        {
            // Expected during disposal.
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "ACP read loop terminated with error for session {SessionId}.", context.SessionId);
            EmitEvent(context, AgentEventKind.Error, $"ACP transport error: {ex.Message}");
            await UpdateSessionStateAsync(context, AgentSessionState.Faulted, ex.Message).ConfigureAwait(false);
        }
        finally
        {
            context.FailAllPendingResponses(new IOException("ACP process stream closed before responding."));
            context.CompleteAllSubscribers();
        }
    }

    private async Task ProcessIncomingMessageAsync(AcpSessionContext context, string line)
    {
        JsonDocument? document = null;
        try
        {
            document = JsonDocument.Parse(line);
        }
        catch (JsonException ex)
        {
            _logger.LogDebug(ex, "Ignoring non-JSON line from ACP stdout for session {SessionId}.", context.SessionId);
            return;
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return;
            }

            var hasMethod = root.TryGetProperty("method", out var methodProp) &&
                            methodProp.ValueKind == JsonValueKind.String;
            var hasId = root.TryGetProperty("id", out var idProp) &&
                        idProp.ValueKind is JsonValueKind.Number or JsonValueKind.String;

            if (!hasMethod && hasId)
            {
                await HandleRpcResponseAsync(context, root, idProp).ConfigureAwait(false);
                return;
            }

            if (hasMethod)
            {
                var method = methodProp.GetString()!;
                var hasParams = root.TryGetProperty("params", out var paramsProp) &&
                                paramsProp.ValueKind == JsonValueKind.Object;

                if (hasId && IsPermissionRequestMethod(method))
                {
                    await HandlePermissionRequestAsync(
                        context,
                        idProp.Clone(),
                        hasParams ? paramsProp : default).ConfigureAwait(false);
                    return;
                }

                await HandleNotificationAsync(
                    context,
                    method,
                    hasParams ? paramsProp : default).ConfigureAwait(false);
            }
        }
    }

    private async Task HandleRpcResponseAsync(
        AcpSessionContext context,
        JsonElement root,
        JsonElement idProp)
    {
        var idKey = ExtractIdKey(idProp);
        var hasError = root.TryGetProperty("error", out var errorProp) && errorProp.ValueKind == JsonValueKind.Object;
        var hasResult = root.TryGetProperty("result", out var resultProp);

        if (context.PendingResponses.TryRemove(idKey, out var pendingTcs))
        {
            if (hasError)
            {
                var message = TryGetString(errorProp, "message") ?? errorProp.GetRawText();
                pendingTcs.TrySetException(new InvalidOperationException($"ACP JSON-RPC error: {message}"));
            }
            else
            {
                pendingTcs.TrySetResult(hasResult ? resultProp.Clone() : default);
            }

            return;
        }

        if (context.ActivePromptIds.TryRemove(idKey, out _))
        {
            if (hasError)
            {
                var message = TryGetString(errorProp, "message") ?? errorProp.GetRawText();
                EmitEvent(context, AgentEventKind.Error, message);
                await UpdateSessionStateAsync(context, AgentSessionState.Idle, message).ConfigureAwait(false);
            }
            else
            {
                var stopReason = hasResult && resultProp.ValueKind == JsonValueKind.Object
                    ? TryGetString(resultProp, "stopReason") ?? "end_turn"
                    : "end_turn";

                EmitEvent(context, AgentEventKind.TurnCompleted, stopReason);
                await UpdateSessionStateAsync(context, AgentSessionState.Idle, lastError: null).ConfigureAwait(false);
            }
        }
    }

    private async Task HandlePermissionRequestAsync(
        AcpSessionContext context,
        JsonElement rpcId,
        JsonElement paramsElement)
    {
        var requestId = ExtractIdKey(rpcId);
        var toolName = "tool";
        var description = "Approval required";
        var commandOrPath = string.Empty;
        var options = new List<AcpPermissionOption>();

        if (paramsElement.ValueKind == JsonValueKind.Object)
        {
            requestId = TryGetString(paramsElement, "requestId") ?? requestId;

            if (paramsElement.TryGetProperty("toolCall", out var toolCallProp) &&
                toolCallProp.ValueKind == JsonValueKind.Object)
            {
                toolName = TryGetString(toolCallProp, "toolName")
                           ?? TryGetString(toolCallProp, "title")
                           ?? TryGetString(toolCallProp, "kind")
                           ?? toolName;

                description = TryGetString(toolCallProp, "description")
                              ?? TryGetString(toolCallProp, "title")
                              ?? description;

                if (toolCallProp.TryGetProperty("rawInput", out var rawInputProp))
                {
                    commandOrPath = rawInputProp.ValueKind == JsonValueKind.String
                        ? rawInputProp.GetString() ?? string.Empty
                        : rawInputProp.GetRawText();
                }
            }

            toolName = TryGetString(paramsElement, "toolName") ?? toolName;
            description = TryGetString(paramsElement, "description")
                          ?? TryGetString(paramsElement, "title")
                          ?? description;
            commandOrPath = TryGetString(paramsElement, "commandOrPath")
                            ?? (string.IsNullOrEmpty(commandOrPath) ? string.Empty : commandOrPath);

            if (paramsElement.TryGetProperty("options", out var optionsProp) &&
                optionsProp.ValueKind == JsonValueKind.Array)
            {
                foreach (var option in optionsProp.EnumerateArray())
                {
                    if (option.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    var optionId = TryGetString(option, "optionId") ?? TryGetString(option, "id");
                    var kind = TryGetString(option, "kind") ?? string.Empty;
                    if (!string.IsNullOrWhiteSpace(optionId))
                    {
                        options.Add(new AcpPermissionOption(optionId, kind));
                    }
                }
            }
        }

        var permissionDto = new PermissionRequestDto(
            RequestId: requestId,
            SessionId: context.SessionId,
            ToolName: toolName,
            Description: description,
            CommandOrPath: commandOrPath,
            RequestedAtUtc: _timeProvider.GetUtcNow());

        context.PendingPermissions[requestId] = new PendingAcpPermission(rpcId, options);

        await _sessionStore.AddPendingPermissionAsync(permissionDto, CancellationToken.None).ConfigureAwait(false);
        await UpdateSessionStateAsync(context, AgentSessionState.WaitingPermission, lastError: null).ConfigureAwait(false);

        var serializedPermission = JsonSerializer.Serialize(permissionDto, JsonOptions);
        EmitEvent(context, AgentEventKind.PermissionRequired, serializedPermission);
    }

    private async Task HandleNotificationAsync(
        AcpSessionContext context,
        string method,
        JsonElement paramsElement)
    {
        if (string.Equals(method, "session/update", StringComparison.OrdinalIgnoreCase))
        {
            await HandleSessionUpdateAsync(context, paramsElement).ConfigureAwait(false);
            return;
        }

        if (string.Equals(method, "terminal/output", StringComparison.OrdinalIgnoreCase))
        {
            var output = paramsElement.ValueKind == JsonValueKind.Object
                ? TryGetString(paramsElement, "output") ?? TryGetString(paramsElement, "text") ?? paramsElement.GetRawText()
                : string.Empty;

            if (!string.IsNullOrEmpty(output))
            {
                EmitEvent(context, AgentEventKind.TerminalOutput, output);
            }

            return;
        }

        if (string.Equals(method, "session/error", StringComparison.OrdinalIgnoreCase))
        {
            var errorText = paramsElement.ValueKind == JsonValueKind.Object
                ? TryGetString(paramsElement, "message") ?? paramsElement.GetRawText()
                : "Unknown ACP error.";
            EmitEvent(context, AgentEventKind.Error, errorText);
        }
    }

    private async Task HandleSessionUpdateAsync(AcpSessionContext context, JsonElement paramsElement)
    {
        if (paramsElement.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        var updateElement = paramsElement.TryGetProperty("update", out var nestedUpdate) &&
                            nestedUpdate.ValueKind == JsonValueKind.Object
            ? nestedUpdate
            : paramsElement;

        var updateKind = TryGetString(updateElement, "sessionUpdate")
                         ?? TryGetString(updateElement, "type")
                         ?? TryGetString(updateElement, "kind")
                         ?? string.Empty;

        switch (updateKind.ToLowerInvariant())
        {
            case "agent_message_chunk":
            case "text_delta":
            case "text":
                var text = ExtractTextContent(updateElement);
                if (!string.IsNullOrEmpty(text))
                {
                    EmitEvent(context, AgentEventKind.TextDelta, text);
                }

                break;

            case "agent_thought_chunk":
            case "thought_delta":
            case "thought":
                var thought = ExtractTextContent(updateElement);
                if (!string.IsNullOrEmpty(thought))
                {
                    EmitEvent(context, AgentEventKind.ThoughtDelta, thought);
                }

                break;

            case "tool_call":
            case "tool_call_update":
                var terminalText = TryGetString(updateElement, "terminalOutput");
                if (!string.IsNullOrEmpty(terminalText))
                {
                    EmitEvent(context, AgentEventKind.TerminalOutput, terminalText);
                }

                var toolSummary = FormatToolCallContent(updateElement);
                if (!string.IsNullOrEmpty(toolSummary))
                {
                    EmitEvent(context, AgentEventKind.ToolCall, toolSummary);
                }

                break;

            case "terminal_output":
                var output = ExtractTextContent(updateElement) ?? TryGetString(updateElement, "output");
                if (!string.IsNullOrEmpty(output))
                {
                    EmitEvent(context, AgentEventKind.TerminalOutput, output);
                }

                break;

            case "turn_completed":
            case "completed":
                var stopReason = TryGetString(updateElement, "stopReason")
                                 ?? TryGetString(updateElement, "reason")
                                 ?? "end_turn";
                EmitEvent(context, AgentEventKind.TurnCompleted, stopReason);
                await UpdateSessionStateAsync(context, AgentSessionState.Idle, lastError: null).ConfigureAwait(false);
                break;

            case "error":
                var errorMessage = TryGetString(updateElement, "message")
                                   ?? ExtractTextContent(updateElement)
                                   ?? updateElement.GetRawText();
                EmitEvent(context, AgentEventKind.Error, errorMessage);
                break;

            default:
                _logger.LogDebug(
                    "Ignoring unrecognized ACP sessionUpdate kind '{UpdateKind}' for session {SessionId}.",
                    updateKind,
                    context.SessionId);
                break;
        }
    }

    private async Task SendInitializeHandshakeAsync(
        AcpSessionContext context,
        CancellationToken cancellationToken)
    {
        var initParams = new Dictionary<string, object?>
        {
            ["protocolVersion"] = 1,
            ["clientCapabilities"] = new Dictionary<string, object?>
            {
                ["fs"] = new Dictionary<string, object?>
                {
                    ["readTextFile"] = true,
                    ["writeTextFile"] = true
                },
                ["terminal"] = true
            },
            ["clientInfo"] = new Dictionary<string, object?>
            {
                ["name"] = "RafeStation.Host",
                ["version"] = "1.0.0"
            }
        };

        await SendRequestAndWaitAsync(context, "initialize", initParams, cancellationToken).ConfigureAwait(false);
    }

    private async Task<string> CreateExternalSessionAsync(
        AcpSessionContext context,
        string workingDirectory,
        CancellationToken cancellationToken)
    {
        var sessionNewParams = new Dictionary<string, object?>
        {
            ["cwd"] = workingDirectory,
            ["mcpServers"] = Array.Empty<object>()
        };

        var result = await SendRequestAndWaitAsync(context, "session/new", sessionNewParams, cancellationToken)
            .ConfigureAwait(false);

        if (result.ValueKind == JsonValueKind.Object)
        {
            var externalId = TryGetString(result, "sessionId");
            if (!string.IsNullOrWhiteSpace(externalId))
            {
                return externalId;
            }
        }

        return context.SessionId;
    }

    private async Task LoadExternalSessionAsync(
        AcpSessionContext context,
        string externalSessionId,
        string workingDirectory,
        CancellationToken cancellationToken)
    {
        var loadParams = new Dictionary<string, object?>
        {
            ["sessionId"] = externalSessionId,
            ["cwd"] = workingDirectory,
            ["mcpServers"] = Array.Empty<object>()
        };

        await SendRequestAndWaitAsync(context, "session/load", loadParams, cancellationToken).ConfigureAwait(false);
    }

    private async Task DispatchPromptAsync(
        AcpSessionContext context,
        SendPromptRequest request,
        CancellationToken cancellationToken)
    {
        var requestId = context.NextRpcId();
        var idKey = requestId.ToString();
        context.ActivePromptIds[idKey] = true;

        var promptBlocks = new List<Dictionary<string, object?>>
        {
            new()
            {
                ["type"] = "text",
                ["text"] = request.Prompt
            }
        };

        if (request.ContextFiles is { Count: > 0 })
        {
            foreach (var filePath in request.ContextFiles.Where(static p => !string.IsNullOrWhiteSpace(p)))
            {
                promptBlocks.Add(new Dictionary<string, object?>
                {
                    ["type"] = "resource_link",
                    ["uri"] = filePath
                });
            }
        }

        var rpcRequest = new Dictionary<string, object?>
        {
            ["jsonrpc"] = "2.0",
            ["id"] = requestId,
            ["method"] = "session/prompt",
            ["params"] = new Dictionary<string, object?>
            {
                ["sessionId"] = context.ExternalSessionId,
                ["prompt"] = promptBlocks
            }
        };

        try
        {
            var json = JsonSerializer.Serialize(rpcRequest, JsonOptions);
            await context.Transport.WriteLineAsync(json, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            context.ActivePromptIds.TryRemove(idKey, out _);
            throw;
        }
    }

    private async Task<JsonElement> SendRequestAndWaitAsync(
        AcpSessionContext context,
        string method,
        object parameters,
        CancellationToken cancellationToken)
    {
        var requestId = context.NextRpcId();
        var idKey = requestId.ToString();
        var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        context.PendingResponses[idKey] = tcs;

        var payload = new Dictionary<string, object?>
        {
            ["jsonrpc"] = "2.0",
            ["id"] = requestId,
            ["method"] = method,
            ["params"] = parameters
        };

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(HandshakeTimeout);

        try
        {
            var json = JsonSerializer.Serialize(payload, JsonOptions);
            await context.Transport.WriteLineAsync(json, timeoutCts.Token).ConfigureAwait(false);

            return await tcs.Task.WaitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        finally
        {
            context.PendingResponses.TryRemove(idKey, out _);
        }
    }

    private void EmitEvent(AcpSessionContext context, AgentEventKind kind, string content)
    {
        var sequence = context.NextSequence();
        var evt = new AgentEventDto(
            SessionId: context.SessionId,
            Sequence: sequence,
            Kind: kind,
            Content: content,
            TimestampUtc: _timeProvider.GetUtcNow());

        context.PublishEvent(evt);
    }

    private async Task UpdateSessionStateAsync(
        AcpSessionContext context,
        AgentSessionState nextState,
        string? lastError)
    {
        var now = _timeProvider.GetUtcNow();
        var existing = await _sessionStore.GetSessionAsync(context.SessionId, CancellationToken.None).ConfigureAwait(false);
        if (existing is not null)
        {
            var updated = existing with
            {
                State = nextState,
                UpdatedAtUtc = now,
                LastError = lastError
            };

            context.LatestSnapshot = updated;
            await _sessionStore.SaveSessionAsync(updated, CancellationToken.None).ConfigureAwait(false);
        }
        else if (context.LatestSnapshot is not null)
        {
            context.LatestSnapshot = context.LatestSnapshot with
            {
                State = nextState,
                UpdatedAtUtc = now,
                LastError = lastError
            };
        }
    }

    private static bool IsPermissionRequestMethod(string method) =>
        string.Equals(method, "session/request_permission", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(method, "permission/request", StringComparison.OrdinalIgnoreCase);

    private static string SelectPermissionOptionId(
        IReadOnlyList<AcpPermissionOption> options,
        bool approved,
        bool rememberForSession)
    {
        if (options.Count > 0)
        {
            var preferredKind = approved
                ? (rememberForSession ? "allow_always" : "allow_once")
                : (rememberForSession ? "reject_always" : "reject_once");

            var exactMatch = options.FirstOrDefault(o =>
                string.Equals(o.Kind, preferredKind, StringComparison.OrdinalIgnoreCase));
            if (exactMatch is not null)
            {
                return exactMatch.OptionId;
            }

            var prefix = approved ? "allow" : "reject";
            var prefixMatch = options.FirstOrDefault(o =>
                o.Kind.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
            if (prefixMatch is not null)
            {
                return prefixMatch.OptionId;
            }
        }

        return approved
            ? (rememberForSession ? "allow_always" : "allow_once")
            : (rememberForSession ? "reject_always" : "reject_once");
    }

    private static string ExtractIdKey(JsonElement idElement) =>
        idElement.ValueKind == JsonValueKind.String
            ? idElement.GetString() ?? string.Empty
            : idElement.GetRawText();

    private static string? ExtractTextContent(JsonElement element)
    {
        if (element.TryGetProperty("content", out var contentProp))
        {
            if (contentProp.ValueKind == JsonValueKind.String)
            {
                return contentProp.GetString();
            }

            if (contentProp.ValueKind == JsonValueKind.Object)
            {
                return TryGetString(contentProp, "text") ?? TryGetString(contentProp, "content");
            }
        }

        return TryGetString(element, "text") ?? TryGetString(element, "delta");
    }

    private static string FormatToolCallContent(JsonElement updateElement)
    {
        var title = TryGetString(updateElement, "title")
                    ?? TryGetString(updateElement, "toolName")
                    ?? TryGetString(updateElement, "name");
        var status = TryGetString(updateElement, "status");

        if (!string.IsNullOrWhiteSpace(title) && !string.IsNullOrWhiteSpace(status))
        {
            return $"{title} ({status})";
        }

        if (!string.IsNullOrWhiteSpace(title))
        {
            return title;
        }

        return updateElement.GetRawText();
    }

    private static string? TryGetString(JsonElement element, string propertyName) =>
        element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(propertyName, out var prop) &&
        prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;

    private sealed record AcpPermissionOption(string OptionId, string Kind);

    private sealed record PendingAcpPermission(JsonElement RpcId, IReadOnlyList<AcpPermissionOption> Options);

    private sealed class AcpSessionContext(string sessionId, IProcessTransport transport) : IAsyncDisposable
    {
        private readonly Lock _eventLock = new();
        private readonly List<AgentEventDto> _history = [];
        private readonly List<Channel<AgentEventDto>> _subscribers = [];
        private long _sequence;
        private long _rpcId;
        private bool _completed;

        public string SessionId { get; } = sessionId;

        public string ExternalSessionId { get; set; } = sessionId;

        public IProcessTransport Transport { get; } = transport;

        public AgentSessionDto? LatestSnapshot { get; set; }

        public CancellationTokenSource ReadLoopCts { get; } = new();

        public Task? ReadLoopTask { get; set; }

        public ConcurrentDictionary<string, TaskCompletionSource<JsonElement>> PendingResponses { get; } =
            new(StringComparer.Ordinal);

        public ConcurrentDictionary<string, bool> ActivePromptIds { get; } =
            new(StringComparer.Ordinal);

        public ConcurrentDictionary<string, PendingAcpPermission> PendingPermissions { get; } =
            new(StringComparer.Ordinal);

        public long NextSequence() => Interlocked.Increment(ref _sequence);

        public long NextRpcId() => Interlocked.Increment(ref _rpcId);

        public void PublishEvent(AgentEventDto evt)
        {
            lock (_eventLock)
            {
                _history.Add(evt);
                foreach (var subscriber in _subscribers)
                {
                    subscriber.Writer.TryWrite(evt);
                }
            }
        }

        public (IReadOnlyList<AgentEventDto> History, Channel<AgentEventDto> Subscription) Subscribe()
        {
            var channel = Channel.CreateUnbounded<AgentEventDto>(new UnboundedChannelOptions
            {
                SingleReader = true,
                SingleWriter = false
            });

            lock (_eventLock)
            {
                var snapshot = _history.ToArray();
                if (_completed)
                {
                    channel.Writer.TryComplete();
                }
                else
                {
                    _subscribers.Add(channel);
                }

                return (snapshot, channel);
            }
        }

        public void Unsubscribe(Channel<AgentEventDto> subscription)
        {
            lock (_eventLock)
            {
                _subscribers.Remove(subscription);
            }
        }

        public void CompleteAllSubscribers()
        {
            lock (_eventLock)
            {
                _completed = true;
                foreach (var subscriber in _subscribers)
                {
                    subscriber.Writer.TryComplete();
                }

                _subscribers.Clear();
            }
        }

        public void FailAllPendingResponses(Exception exception)
        {
            foreach (var key in PendingResponses.Keys.ToArray())
            {
                if (PendingResponses.TryRemove(key, out var tcs))
                {
                    tcs.TrySetException(exception);
                }
            }
        }

        public async ValueTask DisposeAsync()
        {
            await ReadLoopCts.CancelAsync().ConfigureAwait(false);
            await Transport.DisposeAsync().ConfigureAwait(false);

            if (ReadLoopTask is not null)
            {
                try
                {
                    await ReadLoopTask.ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // Expected during shutdown.
                }
            }

            CompleteAllSubscribers();
            ReadLoopCts.Dispose();
        }
    }
}
