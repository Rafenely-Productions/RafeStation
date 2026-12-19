using System.Net;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RafeStation.Contracts.Events;
using RafeStation.Contracts.Nodes;
using RafeStation.Contracts.Orchestration;
using RafeStation.Contracts.RafenIA;
using RafeStation.Contracts.Sessions;
using RafeStation.Contracts.Terminal;
using RafeStation.Core.Abstractions;
using RafeStation.Host.Services;
using HostOptions = RafeStation.Host.Configuration.HostOptions;

namespace RafeStation.Tests.Host;

public sealed class StationHubIntegrationTests
{
    private const string IntegrationToken = "rafestation-hub-integration-secret";

    [Fact]
    public async Task HealthEndpoint_ShouldBePublicAndReturnLocalNodeStatusAndUtcTimestamp()
    {
        await using var factory = new StationHostFactory();
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var body = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;

        Assert.Equal("ok", root.GetProperty("status").GetString());
        Assert.Equal("RafeStation.Host", root.GetProperty("service").GetString());
        Assert.True(DateTimeOffset.TryParse(root.GetProperty("timestampUtc").GetString(), out _));

        var node = root.GetProperty("node");
        Assert.Equal("ubuntu-hub-test", node.GetProperty("id").GetString());
        Assert.Equal("Ubuntu Hub Test", node.GetProperty("name").GetString());
        Assert.Equal("LinuxHub", node.GetProperty("kind").GetString());
        Assert.Equal("Online", node.GetProperty("status").GetString());
    }

    [Fact]
    public async Task StationHub_WithoutValidToken_ShouldRejectConnectionWithUnauthorized()
    {
        await using var factory = new StationHostFactory();

        await using var unauthenticatedConnection = CreateHubConnection(factory, accessToken: null);
        var unauthException = await Assert.ThrowsAsync<HttpRequestException>(() => unauthenticatedConnection.StartAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, unauthException.StatusCode);

        await using var invalidTokenConnection = CreateHubConnection(factory, accessToken: "invalid-token");
        var invalidException = await Assert.ThrowsAsync<HttpRequestException>(() => invalidTokenConnection.StartAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, invalidException.StatusCode);
    }

    [Fact]
    public async Task StationHub_WithQueryStringAccessTokenOverWebSockets_ShouldConnectAndReturnNodes()
    {
        await using var factory = new StationHostFactory();
        var hubUri = new Uri(factory.Server.BaseAddress, $"/hubs/station?access_token={IntegrationToken}");

        await using var wsConnection = new HubConnectionBuilder()
            .WithUrl(hubUri, options =>
            {
                options.Transports = HttpTransportType.WebSockets;
                options.SkipNegotiation = true;
                options.WebSocketFactory = async (context, ct) =>
                {
                    var wsClient = factory.Server.CreateWebSocketClient();
                    return await wsClient.ConnectAsync(context.Uri, ct);
                };
            })
            .Build();

        await wsConnection.StartAsync();
        Assert.Equal(HubConnectionState.Connected, wsConnection.State);

        var nodes = await wsConnection.InvokeAsync<List<NodeInfoDto>>("GetNodes");
        Assert.Contains(nodes, n => n.Id == "ubuntu-hub-test");
    }

    [Fact]
    public async Task StationHub_EndToEnd_ShouldSupportNodesSessionsStreamingTerminalAndRafenIA()
    {
        await using var factory = new StationHostFactory();
        await using var connection = CreateHubConnection(factory, accessToken: IntegrationToken);

        await connection.StartAsync();
        Assert.Equal(HubConnectionState.Connected, connection.State);

        // 1. GetNodes returns the automatically registered local host node
        var nodes = await connection.InvokeAsync<List<NodeInfoDto>>("GetNodes");
        var localNode = Assert.Single(nodes);
        Assert.Equal("ubuntu-hub-test", localNode.Id);
        Assert.Equal(NodeStatus.Online, localNode.Status);

        // 2. CreateSession + GetSessions + SendPrompt + StreamSessionEvents + ResolvePermission + CancelTurn
        var createdSession = await connection.InvokeAsync<AgentSessionDto>(
            "CreateSession",
            new CreateSessionRequest(
                NodeId: localNode.Id,
                Provider: AgentProvider.Antigravity,
                WorkingDirectory: Path.GetTempPath(),
                Title: "SignalR E2E Session"));

        Assert.Equal(AgentSessionState.Idle, createdSession.State);
        Assert.Equal("acp-ext-01", createdSession.ExternalSessionId);

        var sessions = await connection.InvokeAsync<List<AgentSessionDto>>("GetSessions");
        Assert.Contains(sessions, s => s.SessionId == createdSession.SessionId);

        await connection.InvokeAsync(
            "SendPrompt",
            new SendPromptRequest(createdSession.SessionId, "Analyze host status"));

        var promptRpcId = await factory.FakeTransport.WaitForSentMethodIdAsync("session/prompt");

        factory.FakeTransport.EnqueueStdout("""{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"acp-ext-01","update":{"sessionUpdate":"agent_thought_chunk","content":{"type":"text","text":"Inspecting node..."}}}}""");
        factory.FakeTransport.EnqueueStdout("""{"jsonrpc":"2.0","id":"hub-perm-1","method":"session/request_permission","params":{"sessionId":"acp-ext-01","toolCall":{"toolName":"run_command","title":"Run check","rawInput":"uptime"}}}""");

        using var eventCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var eventStream = connection
            .StreamAsync<AgentEventDto>("StreamSessionEvents", createdSession.SessionId, eventCts.Token)
            .GetAsyncEnumerator(eventCts.Token);

        await using (eventStream)
        {
            Assert.True(await eventStream.MoveNextAsync());
            Assert.Equal(AgentEventKind.ThoughtDelta, eventStream.Current.Kind);

            Assert.True(await eventStream.MoveNextAsync());
            Assert.Equal(AgentEventKind.PermissionRequired, eventStream.Current.Kind);

            await connection.InvokeAsync(
                "ResolvePermission",
                new PermissionDecisionRequest(createdSession.SessionId, "hub-perm-1", Approved: true));

            factory.FakeTransport.EnqueueStdout("""{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"acp-ext-01","update":{"sessionUpdate":"agent_message_chunk","content":{"type":"text","text":"Node healthy."}}}}""");
            factory.FakeTransport.EnqueueStdout($"{{\"jsonrpc\":\"2.0\",\"id\":{promptRpcId},\"result\":{{\"stopReason\":\"end_turn\"}}}}");

            Assert.True(await eventStream.MoveNextAsync());
            Assert.Equal(AgentEventKind.TextDelta, eventStream.Current.Kind);
            Assert.Equal("Node healthy.", eventStream.Current.Content);

            Assert.True(await eventStream.MoveNextAsync());
            Assert.Equal(AgentEventKind.TurnCompleted, eventStream.Current.Kind);
        }

        // Cancel a follow-up turn via hub
        await connection.InvokeAsync(
            "SendPrompt",
            new SendPromptRequest(createdSession.SessionId, "Start long task"));
        await connection.InvokeAsync("CancelTurn", createdSession.SessionId);

        var cancelJson = await factory.FakeTransport.WaitForSentLineAsync(
            line => line.Contains("\"session/cancel\"", StringComparison.Ordinal));
        Assert.Contains("acp-ext-01", cancelJson, StringComparison.Ordinal);

        // 3. ExecuteTerminalCommand streaming over SignalR
        var terminalChunks = new List<TerminalOutputChunk>();
        await foreach (var chunk in connection.StreamAsync<TerminalOutputChunk>(
            "ExecuteTerminalCommand",
            new TerminalCommandRequest(localNode.Id, "echo signalr-terminal-ok", Path.GetTempPath(), TimeoutSeconds: 10)))
        {
            terminalChunks.Add(chunk);
        }

        Assert.Contains(terminalChunks, c => !c.IsError && c.Text.Contains("signalr-terminal-ok", StringComparison.Ordinal));
        Assert.True(terminalChunks[^1].IsCompleted);
        Assert.Equal(0, terminalChunks[^1].ExitCode);

        // 4. QueryRafenIA streaming over SignalR
        var rafenIAMessages = new List<RafenIAMessageDto>();
        await foreach (var message in connection.StreamAsync<RafenIAMessageDto>(
            "QueryRafenIA",
            new RafenIAQueryRequest("Resume estado del hub")))
        {
            rafenIAMessages.Add(message);
        }

        Assert.Equal(2, rafenIAMessages.Count);
        Assert.Equal("Hub Ubuntu ", rafenIAMessages[0].Content);
        Assert.Equal("operativo.", rafenIAMessages[1].Content);
        Assert.Equal("llama3.2:3b", rafenIAMessages[0].EngineUsed);
    }

    [Fact]
    public async Task StationHub_WorkflowOrchestration_ShouldInitializeEnforceApprovalGateAndApproveOverSignalR()
    {
        var tempWorkspace = Path.Combine(Path.GetTempPath(), $"rafestation-hub-wf-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempWorkspace);

        try
        {
            var docsDir = Path.Combine(tempWorkspace, "docs");
            Directory.CreateDirectory(docsDir);
            await File.WriteAllTextAsync(
                Path.Combine(docsDir, "PLAN.md"),
                """
                ## Fase 1: Contratos
                - [ ] Crear contratos
                - [ ] Pruebas: Validar contratos
                """);

            await using var factory = new StationHostFactory();
            await using var connection = CreateHubConnection(factory, accessToken: IntegrationToken);

            await connection.StartAsync();

            var initialized = await connection.InvokeAsync<WorkflowProgressDto>(
                "InitializeWorkflow",
                new InitializeWorkflowRequest(
                    ProjectName: "HubWorkflowTest",
                    WorkspacePath: tempWorkspace,
                    BranchName: "feat/v2-agent-orchestrator"));

            Assert.Equal(WorkflowState.WaitingApproval, initialized.State);
            Assert.False(initialized.IsPlanApproved);
            Assert.Single(initialized.Phases);

            var loaded = await connection.InvokeAsync<WorkflowProgressDto>(
                "GetWorkflowProgress",
                tempWorkspace,
                (string?)null);
            Assert.Equal(initialized.WorkflowId, loaded.WorkflowId);

            // Executing before approval must fail via HubException
            var unapprovedEx = await Assert.ThrowsAsync<Microsoft.AspNetCore.SignalR.HubException>(() =>
                connection.InvokeAsync<WorkflowStepResultDto>(
                    "ExecuteNextWorkflowPhase",
                    new ExecuteWorkflowStepRequest(tempWorkspace)));
            Assert.Contains("approved", unapprovedEx.Message, StringComparison.OrdinalIgnoreCase);

            // Approve over SignalR
            var approved = await connection.InvokeAsync<WorkflowProgressDto>(
                "ApproveWorkflowPlan",
                new ApproveWorkflowPlanRequest(tempWorkspace, "ricardoalgo"));

            Assert.True(approved.IsPlanApproved);
            Assert.Equal("ricardoalgo", approved.ApprovedBy);
            Assert.Equal(WorkflowState.ExecutingPhase, approved.State);
        }
        finally
        {
            if (Directory.Exists(tempWorkspace))
            {
                Directory.Delete(tempWorkspace, recursive: true);
            }
        }
    }

    private static HubConnection CreateHubConnection(StationHostFactory factory, string? accessToken)
    {
        var hubUri = new Uri(factory.Server.BaseAddress, "/hubs/station");
        return new HubConnectionBuilder()
            .WithUrl(hubUri, options =>
            {
                options.HttpMessageHandlerFactory = _ => factory.Server.CreateHandler();
                options.Transports = HttpTransportType.LongPolling;
                if (accessToken is not null)
                {
                    options.AccessTokenProvider = () => Task.FromResult<string?>(accessToken);
                }
            })
            .Build();
    }

    private sealed class StationHostFactory : WebApplicationFactory<Program>
    {
        public AcpAgentRuntimeTests.FakeProcessTransport FakeTransport { get; } = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            builder.ConfigureAppConfiguration((_, configBuilder) =>
            {
                configBuilder.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["RafeStationHost:NodeName"] = "Ubuntu Hub Test",
                    ["RafeStationHost:NodeKind"] = "LinuxHub",
                    ["RafeStationHost:ApiToken"] = IntegrationToken,
                    ["RafeStationHost:DefaultWorkingDirectory"] = Path.GetTempPath()
                });
            });

            builder.ConfigureServices(services =>
            {
                services.RemoveAll<IAgentRuntime>();
                services.AddSingleton<IAgentRuntime>(sp => new AcpAgentRuntime(
                    sp.GetRequiredService<IOptions<HostOptions>>(),
                    sp.GetRequiredService<ISessionStore>(),
                    () => FakeTransport,
                    sp.GetRequiredService<ILogger<AcpAgentRuntime>>(),
                    sp.GetRequiredService<TimeProvider>()));

                services.RemoveAll<IRafenIAService>();
                services.AddSingleton<IRafenIAService, StubRafenIAService>();
            });
        }
    }

    private sealed class StubRafenIAService : IRafenIAService
    {
        public async IAsyncEnumerable<RafenIAMessageDto> QueryStreamAsync(
            RafenIAQueryRequest request,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();

            var now = DateTimeOffset.UtcNow;
            yield return new RafenIAMessageDto("assistant", "Hub Ubuntu ", "llama3.2:3b", now);
            yield return new RafenIAMessageDto("assistant", "operativo.", "llama3.2:3b", now);
        }

        public Task<IReadOnlyList<string>> GetAvailableEnginesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>(["llama3.2:3b"]);
    }
}
