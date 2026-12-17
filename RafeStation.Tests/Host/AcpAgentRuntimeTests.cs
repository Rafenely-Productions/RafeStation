using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using RafeStation.Contracts.Events;
using RafeStation.Contracts.Sessions;
using RafeStation.Core.Services;
using RafeStation.Host.Configuration;
using RafeStation.Host.Services;

namespace RafeStation.Tests.Host;

public sealed class AcpAgentRuntimeTests
{
    [Fact]
    public async Task AcpAgentRuntime_ShouldParseJsonRpcEventsHandlePermissionsAndCancelTurns()
    {
        var transport = new FakeProcessTransport();
        var sessionStore = new InMemorySessionStore();
        var options = Options.Create(new HostOptions
        {
            AgyExecutablePath = "agy",
            DefaultWorkingDirectory = "/srv/repos/RafeStation"
        });

        await using var runtime = new AcpAgentRuntime(
            options,
            sessionStore,
            () => transport,
            NullLogger<AcpAgentRuntime>.Instance);

        var orchestrator = new SessionOrchestrator([runtime], sessionStore);

        // 1. Start session (performs initialize + session/new JSON-RPC handshake)
        var createResult = await orchestrator.CreateSessionAsync(new CreateSessionRequest(
            NodeId: "ubuntu-hub-01",
            Provider: AgentProvider.Antigravity,
            WorkingDirectory: "/srv/repos/RafeStation",
            Title: "ACP Protocol Test"));

        Assert.True(createResult.IsSuccess);
        var session = createResult.Value;
        Assert.Equal("agy", transport.StartedFileName);
        Assert.Equal(["acp"], transport.StartedArguments);
        Assert.Equal("acp-ext-01", session.ExternalSessionId);
        Assert.Equal(AgentSessionState.Idle, session.State);

        // 2. Send prompt -> transitions to Running
        var sendResult = await orchestrator.SendPromptAsync(
            new SendPromptRequest(session.SessionId, "Inspect build health"));
        Assert.True(sendResult.IsSuccess);

        var promptRpcId = await transport.WaitForSentMethodIdAsync("session/prompt");

        // 3. Emit thought, tool call, terminal output, and permission request from fake ACP process
        transport.EnqueueStdout("""{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"acp-ext-01","update":{"sessionUpdate":"agent_thought_chunk","content":{"type":"text","text":"Checking solution structure..."}}}}""");
        transport.EnqueueStdout("""{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"acp-ext-01","update":{"sessionUpdate":"tool_call","title":"dotnet test","status":"in_progress"}}}""");
        transport.EnqueueStdout("""{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"acp-ext-01","update":{"sessionUpdate":"terminal_output","text":"Passed: 18"}}}""");
        transport.EnqueueStdout("""{"jsonrpc":"2.0","id":"srv-perm-7","method":"session/request_permission","params":{"sessionId":"acp-ext-01","toolCall":{"toolName":"run_command","title":"Run shell script","rawInput":"dotnet test RafeStation.sln"},"options":[{"optionId":"opt-allow-once","kind":"allow_once"},{"optionId":"opt-allow-always","kind":"allow_always"},{"optionId":"opt-reject","kind":"reject_once"}]}}""");

        using var streamCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var events = new List<AgentEventDto>();

        await using var enumerator = runtime.ReadEventsAsync(session.SessionId, streamCts.Token).GetAsyncEnumerator(streamCts.Token);

        while (events.Count < 4)
        {
            Assert.True(await enumerator.MoveNextAsync());
            events.Add(enumerator.Current);
        }

        Assert.Equal(AgentEventKind.ThoughtDelta, events[0].Kind);
        Assert.Equal("Checking solution structure...", events[0].Content);

        Assert.Equal(AgentEventKind.ToolCall, events[1].Kind);
        Assert.Contains("dotnet test", events[1].Content, StringComparison.Ordinal);

        Assert.Equal(AgentEventKind.TerminalOutput, events[2].Kind);
        Assert.Equal("Passed: 18", events[2].Content);

        Assert.Equal(AgentEventKind.PermissionRequired, events[3].Kind);
        var permissionDto = JsonSerializer.Deserialize<PermissionRequestDto>(
            events[3].Content,
            new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.NotNull(permissionDto);
        Assert.Equal("srv-perm-7", permissionDto.RequestId);
        Assert.Equal("run_command", permissionDto.ToolName);
        Assert.Equal("dotnet test RafeStation.sln", permissionDto.CommandOrPath);

        // Store must now be in WaitingPermission with pending request tracked
        var waitingSession = await sessionStore.GetSessionAsync(session.SessionId);
        Assert.NotNull(waitingSession);
        Assert.Equal(AgentSessionState.WaitingPermission, waitingSession.State);

        // 4. Approve permission -> writes JSON-RPC response back to stdin with matching id and selected optionId
        var resolveResult = await orchestrator.ResolvePermissionAsync(new PermissionDecisionRequest(
            SessionId: session.SessionId,
            RequestId: permissionDto.RequestId,
            Approved: true,
            RememberForSession: true));
        Assert.True(resolveResult.IsSuccess);

        var permissionReply = await transport.WaitForSentLineAsync(
            line => line.Contains("\"srv-perm-7\"", StringComparison.Ordinal));
        using (var replyDoc = JsonDocument.Parse(permissionReply))
        {
            Assert.Equal("srv-perm-7", replyDoc.RootElement.GetProperty("id").GetString());
            var outcome = replyDoc.RootElement.GetProperty("result").GetProperty("outcome");
            Assert.Equal("selected", outcome.GetProperty("outcome").GetString());
            Assert.Equal("opt-allow-always", outcome.GetProperty("optionId").GetString());
        }

        // 5. Emit assistant text delta and final session/prompt JSON-RPC response (TurnCompleted)
        transport.EnqueueStdout("""{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"acp-ext-01","update":{"sessionUpdate":"agent_message_chunk","content":{"type":"text","text":"All checks passed."}}}}""");
        transport.EnqueueStdout($"{{\"jsonrpc\":\"2.0\",\"id\":{promptRpcId},\"result\":{{\"stopReason\":\"end_turn\"}}}}");

        while (events.Count < 6)
        {
            Assert.True(await enumerator.MoveNextAsync());
            events.Add(enumerator.Current);
        }

        Assert.Equal(AgentEventKind.TextDelta, events[4].Kind);
        Assert.Equal("All checks passed.", events[4].Content);

        Assert.Equal(AgentEventKind.TurnCompleted, events[5].Kind);
        Assert.Equal("end_turn", events[5].Content);

        var idleSession = await sessionStore.GetSessionAsync(session.SessionId);
        Assert.NotNull(idleSession);
        Assert.Equal(AgentSessionState.Idle, idleSession.State);

        // 6. Start a second turn and cancel it -> emits session/cancel JSON-RPC notification
        Assert.True((await orchestrator.SendPromptAsync(
            new SendPromptRequest(session.SessionId, "Long running refactor"))).IsSuccess);

        var cancelResult = await orchestrator.CancelTurnAsync(session.SessionId);
        Assert.True(cancelResult.IsSuccess);

        var cancelLine = await transport.WaitForSentLineAsync(
            line => line.Contains("\"session/cancel\"", StringComparison.Ordinal));
        using (var cancelDoc = JsonDocument.Parse(cancelLine))
        {
            Assert.Equal("session/cancel", cancelDoc.RootElement.GetProperty("method").GetString());
            Assert.Equal("acp-ext-01", cancelDoc.RootElement.GetProperty("params").GetProperty("sessionId").GetString());
        }

        var cancelledSession = await sessionStore.GetSessionAsync(session.SessionId);
        Assert.NotNull(cancelledSession);
        Assert.Equal(AgentSessionState.Idle, cancelledSession.State);
    }

    internal sealed class FakeProcessTransport : IProcessTransport
    {
        private readonly Channel<string> _stdout = Channel.CreateUnbounded<string>();
        private readonly Channel<string> _sentNotifications = Channel.CreateUnbounded<string>();
        private readonly ConcurrentQueue<string> _sentLines = new();

        public bool IsRunning { get; private set; }

        public string? StartedFileName { get; private set; }

        public IReadOnlyList<string> StartedArguments { get; private set; } = Array.Empty<string>();

        public string? StartedWorkingDirectory { get; private set; }

        public Task StartAsync(
            string fileName,
            IReadOnlyList<string> arguments,
            string workingDirectory,
            CancellationToken cancellationToken = default)
        {
            StartedFileName = fileName;
            StartedArguments = arguments.ToArray();
            StartedWorkingDirectory = workingDirectory;
            IsRunning = true;
            return Task.CompletedTask;
        }

        public Task WriteLineAsync(string line, CancellationToken cancellationToken = default)
        {
            _sentLines.Enqueue(line);
            _sentNotifications.Writer.TryWrite(line);

            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (root.TryGetProperty("method", out var methodProp) &&
                root.TryGetProperty("id", out var idProp))
            {
                var method = methodProp.GetString();
                var rawId = idProp.GetRawText();

                if (string.Equals(method, "initialize", StringComparison.Ordinal))
                {
                    EnqueueStdout($"{{\"jsonrpc\":\"2.0\",\"id\":{rawId},\"result\":{{\"protocolVersion\":1}}}}");
                }
                else if (string.Equals(method, "session/new", StringComparison.Ordinal))
                {
                    EnqueueStdout($"{{\"jsonrpc\":\"2.0\",\"id\":{rawId},\"result\":{{\"sessionId\":\"acp-ext-01\"}}}}");
                }
            }

            return Task.CompletedTask;
        }

        public async IAsyncEnumerable<string> ReadLinesAsync(
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await foreach (var line in _stdout.Reader.ReadAllAsync(cancellationToken))
            {
                yield return line;
            }
        }

        public Task StopAsync(CancellationToken cancellationToken = default)
        {
            IsRunning = false;
            _stdout.Writer.TryComplete();
            _sentNotifications.Writer.TryComplete();
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => new(StopAsync());

        public void EnqueueStdout(string jsonLine) => _stdout.Writer.TryWrite(jsonLine);

        public async Task<string> WaitForSentMethodIdAsync(string method)
        {
            var line = await WaitForSentLineAsync(l => l.Contains($"\"{method}\"", StringComparison.Ordinal));
            using var doc = JsonDocument.Parse(line);
            return doc.RootElement.GetProperty("id").GetRawText();
        }

        public async Task<string> WaitForSentLineAsync(Func<string, bool> predicate)
        {
            foreach (var existing in _sentLines)
            {
                if (predicate(existing))
                {
                    return existing;
                }
            }

            using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await foreach (var line in _sentNotifications.Reader.ReadAllAsync(timeoutCts.Token))
            {
                if (predicate(line))
                {
                    return line;
                }
            }

            throw new TimeoutException("Expected JSON-RPC line was never written to stdin.");
        }
    }
}
