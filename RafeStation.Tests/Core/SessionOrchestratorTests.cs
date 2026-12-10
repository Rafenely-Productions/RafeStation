using System.Runtime.CompilerServices;
using NSubstitute;
using RafeStation.Contracts.Events;
using RafeStation.Contracts.Sessions;
using RafeStation.Core.Abstractions;
using RafeStation.Core.Common;
using RafeStation.Core.Services;

namespace RafeStation.Tests.Core;

public sealed class SessionOrchestratorTests
{
    private static readonly DateTimeOffset BaseUtc = new(2026, 12, 9, 18, 0, 0, TimeSpan.Zero);

    private readonly IAgentRuntime _antigravityRuntime;
    private readonly ISessionStore _sessionStore;
    private readonly FixedTimeProvider _timeProvider;
    private readonly SessionOrchestrator _orchestrator;

    public SessionOrchestratorTests()
    {
        _antigravityRuntime = Substitute.For<IAgentRuntime>();
        _antigravityRuntime.Provider.Returns(AgentProvider.Antigravity);

        _sessionStore = Substitute.For<ISessionStore>();
        _timeProvider = new FixedTimeProvider(BaseUtc);
        _orchestrator = new SessionOrchestrator([_antigravityRuntime], _sessionStore, _timeProvider);
    }

    [Fact]
    public void Constructor_WithDuplicateProviderRuntimes_ShouldThrowArgumentException()
    {
        var duplicateRuntime = Substitute.For<IAgentRuntime>();
        duplicateRuntime.Provider.Returns(AgentProvider.Antigravity);

        Assert.Throws<ArgumentException>(() =>
            new SessionOrchestrator([_antigravityRuntime, duplicateRuntime], _sessionStore));
    }

    [Fact]
    public async Task CreateSessionAsync_WithRegisteredProvider_ShouldStartAndPersistSession()
    {
        var request = new CreateSessionRequest(
            NodeId: "ubuntu-hub-01",
            Provider: AgentProvider.Antigravity,
            WorkingDirectory: "/srv/repos/RafeStation",
            Title: "Phase 2 Implementation");

        var expectedSession = CreateSession("sess-01", AgentSessionState.Idle);
        _antigravityRuntime
            .StartSessionAsync(request, Arg.Any<CancellationToken>())
            .Returns(Result<AgentSessionDto>.Success(expectedSession));

        var result = await _orchestrator.CreateSessionAsync(request);

        Assert.True(result.IsSuccess);
        Assert.Equal(expectedSession, result.Value);
        await _antigravityRuntime.Received(1).StartSessionAsync(request, Arg.Any<CancellationToken>());
        await _sessionStore.Received(1).SaveSessionAsync(expectedSession, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task CreateSessionAsync_WithUnregisteredProvider_ShouldReturnFailureAndNotPersist()
    {
        var request = new CreateSessionRequest(
            NodeId: "mac-air-01",
            Provider: AgentProvider.ClaudeCode,
            WorkingDirectory: "/Users/dev/RafeStation");

        var result = await _orchestrator.CreateSessionAsync(request);

        Assert.True(result.IsFailure);
        Assert.Contains("ClaudeCode", result.Error, StringComparison.Ordinal);
        await _sessionStore.DidNotReceive().SaveSessionAsync(Arg.Any<AgentSessionDto>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("", "/repo")]
    [InlineData("   ", "/repo")]
    [InlineData("node-1", "")]
    [InlineData("node-1", "   ")]
    public async Task CreateSessionAsync_WithInvalidRequiredFields_ShouldReturnFailure(
        string nodeId,
        string workingDirectory)
    {
        var request = new CreateSessionRequest(nodeId, AgentProvider.Antigravity, workingDirectory);

        var result = await _orchestrator.CreateSessionAsync(request);

        Assert.True(result.IsFailure);
        await _antigravityRuntime
            .DidNotReceive()
            .StartSessionAsync(Arg.Any<CreateSessionRequest>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task CreateSessionAsync_WhenRuntimeFails_ShouldPropagateFailureAndNotPersist()
    {
        var request = new CreateSessionRequest("ubuntu-hub-01", AgentProvider.Antigravity, "/srv/app");
        _antigravityRuntime
            .StartSessionAsync(request, Arg.Any<CancellationToken>())
            .Returns(Result<AgentSessionDto>.Failure("CLI process failed to launch."));

        var result = await _orchestrator.CreateSessionAsync(request);

        Assert.True(result.IsFailure);
        Assert.Equal("CLI process failed to launch.", result.Error);
        await _sessionStore.DidNotReceive().SaveSessionAsync(Arg.Any<AgentSessionDto>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SendPromptAsync_WhenSessionIsIdle_ShouldDispatchAndTransitionToRunning()
    {
        var session = CreateSession("sess-02", AgentSessionState.Idle);
        var promptRequest = new SendPromptRequest("sess-02", "Implement Clean Architecture core.");
        var updatedAt = BaseUtc.AddMinutes(2);
        _timeProvider.SetUtcNow(updatedAt);

        _sessionStore.GetSessionAsync("sess-02", Arg.Any<CancellationToken>()).Returns(session);
        _antigravityRuntime.SendPromptAsync(promptRequest, Arg.Any<CancellationToken>()).Returns(Result.Success());

        var result = await _orchestrator.SendPromptAsync(promptRequest);

        Assert.True(result.IsSuccess);
        await _antigravityRuntime.Received(1).SendPromptAsync(promptRequest, Arg.Any<CancellationToken>());
        await _sessionStore.Received(1).SaveSessionAsync(
            Arg.Is<AgentSessionDto>(s =>
                s.SessionId == "sess-02" &&
                s.State == AgentSessionState.Running &&
                s.UpdatedAtUtc == updatedAt),
            Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(AgentSessionState.Running)]
    [InlineData(AgentSessionState.WaitingPermission)]
    [InlineData(AgentSessionState.Completed)]
    [InlineData(AgentSessionState.Faulted)]
    public async Task SendPromptAsync_WhenSessionIsNotIdle_ShouldReturnFailureWithoutCallingRuntime(
        AgentSessionState state)
    {
        var session = CreateSession("sess-03", state);
        _sessionStore.GetSessionAsync("sess-03", Arg.Any<CancellationToken>()).Returns(session);

        var result = await _orchestrator.SendPromptAsync(new SendPromptRequest("sess-03", "Run tests"));

        Assert.True(result.IsFailure);
        await _antigravityRuntime
            .DidNotReceive()
            .SendPromptAsync(Arg.Any<SendPromptRequest>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SendPromptAsync_WithEmptyPrompt_ShouldReturnFailure()
    {
        var result = await _orchestrator.SendPromptAsync(new SendPromptRequest("sess-03", "   "));

        Assert.True(result.IsFailure);
        await _sessionStore.DidNotReceive().GetSessionAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(AgentSessionState.Idle)]
    [InlineData(AgentSessionState.Running)]
    [InlineData(AgentSessionState.Completed)]
    [InlineData(AgentSessionState.Faulted)]
    public async Task ResolvePermissionAsync_WhenSessionIsNotWaitingPermission_ShouldBlockWithoutCallingRuntime(
        AgentSessionState state)
    {
        var session = CreateSession("sess-04", state);
        _sessionStore.GetSessionAsync("sess-04", Arg.Any<CancellationToken>()).Returns(session);

        var decision = new PermissionDecisionRequest("sess-04", "perm-1", Approved: true);
        var result = await _orchestrator.ResolvePermissionAsync(decision);

        Assert.True(result.IsFailure);
        Assert.Contains("not waiting for permission", result.Error, StringComparison.OrdinalIgnoreCase);
        await _antigravityRuntime
            .DidNotReceive()
            .ResolvePermissionAsync(Arg.Any<PermissionDecisionRequest>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ResolvePermissionAsync_WhenNoPendingPermissionExists_ShouldBlockWithoutCallingRuntime()
    {
        var session = CreateSession("sess-05", AgentSessionState.WaitingPermission);
        _sessionStore.GetSessionAsync("sess-05", Arg.Any<CancellationToken>()).Returns(session);
        _sessionStore
            .GetPendingPermissionAsync("sess-05", "perm-missing", Arg.Any<CancellationToken>())
            .Returns((PermissionRequestDto?)null);

        var decision = new PermissionDecisionRequest("sess-05", "perm-missing", Approved: true);
        var result = await _orchestrator.ResolvePermissionAsync(decision);

        Assert.True(result.IsFailure);
        Assert.Contains("perm-missing", result.Error, StringComparison.Ordinal);
        await _antigravityRuntime
            .DidNotReceive()
            .ResolvePermissionAsync(Arg.Any<PermissionDecisionRequest>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ResolvePermissionAsync_WhenApproved_ShouldResolveRemovePendingAndTransitionToRunning()
    {
        var session = CreateSession("sess-06", AgentSessionState.WaitingPermission);
        var pending = CreatePermission("perm-approve", "sess-06");
        var decision = new PermissionDecisionRequest("sess-06", "perm-approve", Approved: true, RememberForSession: true);
        var resolvedAt = BaseUtc.AddMinutes(5);
        _timeProvider.SetUtcNow(resolvedAt);

        _sessionStore.GetSessionAsync("sess-06", Arg.Any<CancellationToken>()).Returns(session);
        _sessionStore.GetPendingPermissionAsync("sess-06", "perm-approve", Arg.Any<CancellationToken>()).Returns(pending);
        _sessionStore.GetPendingPermissionsAsync("sess-06", Arg.Any<CancellationToken>())
            .Returns(Array.Empty<PermissionRequestDto>());
        _antigravityRuntime.ResolvePermissionAsync(decision, Arg.Any<CancellationToken>()).Returns(Result.Success());

        var result = await _orchestrator.ResolvePermissionAsync(decision);

        Assert.True(result.IsSuccess);
        await _antigravityRuntime.Received(1).ResolvePermissionAsync(decision, Arg.Any<CancellationToken>());
        await _sessionStore.Received(1).RemovePendingPermissionAsync("sess-06", "perm-approve", Arg.Any<CancellationToken>());
        await _sessionStore.Received(1).SaveSessionAsync(
            Arg.Is<AgentSessionDto>(s =>
                s.SessionId == "sess-06" &&
                s.State == AgentSessionState.Running &&
                s.UpdatedAtUtc == resolvedAt),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ResolvePermissionAsync_WhenDenied_ShouldResolveRemovePendingAndTransitionToIdle()
    {
        var session = CreateSession("sess-07", AgentSessionState.WaitingPermission);
        var pending = CreatePermission("perm-deny", "sess-07");
        var decision = new PermissionDecisionRequest("sess-07", "perm-deny", Approved: false);
        var resolvedAt = BaseUtc.AddMinutes(6);
        _timeProvider.SetUtcNow(resolvedAt);

        _sessionStore.GetSessionAsync("sess-07", Arg.Any<CancellationToken>()).Returns(session);
        _sessionStore.GetPendingPermissionAsync("sess-07", "perm-deny", Arg.Any<CancellationToken>()).Returns(pending);
        _sessionStore.GetPendingPermissionsAsync("sess-07", Arg.Any<CancellationToken>())
            .Returns(Array.Empty<PermissionRequestDto>());
        _antigravityRuntime.ResolvePermissionAsync(decision, Arg.Any<CancellationToken>()).Returns(Result.Success());

        var result = await _orchestrator.ResolvePermissionAsync(decision);

        Assert.True(result.IsSuccess);
        await _antigravityRuntime.Received(1).ResolvePermissionAsync(decision, Arg.Any<CancellationToken>());
        await _sessionStore.Received(1).RemovePendingPermissionAsync("sess-07", "perm-deny", Arg.Any<CancellationToken>());
        await _sessionStore.Received(1).SaveSessionAsync(
            Arg.Is<AgentSessionDto>(s =>
                s.SessionId == "sess-07" &&
                s.State == AgentSessionState.Idle &&
                s.UpdatedAtUtc == resolvedAt),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ResolvePermissionAsync_WhenAdditionalPermissionsRemain_ShouldStayWaitingPermission()
    {
        var session = CreateSession("sess-08", AgentSessionState.WaitingPermission);
        var first = CreatePermission("perm-1", "sess-08");
        var second = CreatePermission("perm-2", "sess-08");
        var decision = new PermissionDecisionRequest("sess-08", "perm-1", Approved: true);

        _sessionStore.GetSessionAsync("sess-08", Arg.Any<CancellationToken>()).Returns(session);
        _sessionStore.GetPendingPermissionAsync("sess-08", "perm-1", Arg.Any<CancellationToken>()).Returns(first);
        _sessionStore.GetPendingPermissionsAsync("sess-08", Arg.Any<CancellationToken>())
            .Returns(new[] { second });
        _antigravityRuntime.ResolvePermissionAsync(decision, Arg.Any<CancellationToken>()).Returns(Result.Success());

        var result = await _orchestrator.ResolvePermissionAsync(decision);

        Assert.True(result.IsSuccess);
        await _sessionStore.Received(1).SaveSessionAsync(
            Arg.Is<AgentSessionDto>(s => s.State == AgentSessionState.WaitingPermission),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task CancelTurnAsync_WhenRunning_ShouldCancelOnRuntimeAndTransitionToIdle()
    {
        var session = CreateSession("sess-09", AgentSessionState.Running);
        var cancelledAt = BaseUtc.AddMinutes(8);
        _timeProvider.SetUtcNow(cancelledAt);

        _sessionStore.GetSessionAsync("sess-09", Arg.Any<CancellationToken>()).Returns(session);
        _sessionStore.GetPendingPermissionsAsync("sess-09", Arg.Any<CancellationToken>())
            .Returns(Array.Empty<PermissionRequestDto>());
        _antigravityRuntime.CancelTurnAsync("sess-09", Arg.Any<CancellationToken>()).Returns(Result.Success());

        var result = await _orchestrator.CancelTurnAsync("sess-09");

        Assert.True(result.IsSuccess);
        await _antigravityRuntime.Received(1).CancelTurnAsync("sess-09", Arg.Any<CancellationToken>());
        await _sessionStore.Received(1).SaveSessionAsync(
            Arg.Is<AgentSessionDto>(s =>
                s.SessionId == "sess-09" &&
                s.State == AgentSessionState.Idle &&
                s.UpdatedAtUtc == cancelledAt),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task CancelTurnAsync_WhenWaitingPermission_ShouldCancelAndClearPendingPermissions()
    {
        var session = CreateSession("sess-10", AgentSessionState.WaitingPermission);
        var pending = CreatePermission("perm-stale", "sess-10");

        _sessionStore.GetSessionAsync("sess-10", Arg.Any<CancellationToken>()).Returns(session);
        _sessionStore.GetPendingPermissionsAsync("sess-10", Arg.Any<CancellationToken>())
            .Returns(new[] { pending });
        _antigravityRuntime.CancelTurnAsync("sess-10", Arg.Any<CancellationToken>()).Returns(Result.Success());

        var result = await _orchestrator.CancelTurnAsync("sess-10");

        Assert.True(result.IsSuccess);
        await _antigravityRuntime.Received(1).CancelTurnAsync("sess-10", Arg.Any<CancellationToken>());
        await _sessionStore.Received(1).RemovePendingPermissionAsync("sess-10", "perm-stale", Arg.Any<CancellationToken>());
        await _sessionStore.Received(1).SaveSessionAsync(
            Arg.Is<AgentSessionDto>(s => s.State == AgentSessionState.Idle),
            Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(AgentSessionState.Idle)]
    [InlineData(AgentSessionState.Completed)]
    [InlineData(AgentSessionState.Faulted)]
    public async Task CancelTurnAsync_WhenNoActiveTurn_ShouldReturnFailureWithoutCallingRuntime(
        AgentSessionState state)
    {
        var session = CreateSession("sess-11", state);
        _sessionStore.GetSessionAsync("sess-11", Arg.Any<CancellationToken>()).Returns(session);

        var result = await _orchestrator.CancelTurnAsync("sess-11");

        Assert.True(result.IsFailure);
        await _antigravityRuntime
            .DidNotReceive()
            .CancelTurnAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ResumeSessionAsync_AndReadEventsAsync_ShouldDelegateToMatchingRuntime()
    {
        var initial = CreateSession("sess-12", AgentSessionState.Idle);
        var resumed = initial with { ExternalSessionId = "acp-42", UpdatedAtUtc = BaseUtc.AddMinutes(10) };

        _sessionStore.GetSessionAsync("sess-12", Arg.Any<CancellationToken>()).Returns(initial);
        _antigravityRuntime
            .ResumeSessionAsync("sess-12", Arg.Any<CancellationToken>())
            .Returns(Result<AgentSessionDto>.Success(resumed));
        _antigravityRuntime
            .ReadEventsAsync("sess-12", Arg.Any<CancellationToken>())
            .Returns(CreateEventStream("sess-12"));

        var resumeResult = await _orchestrator.ResumeSessionAsync("sess-12");
        Assert.True(resumeResult.IsSuccess);
        Assert.Equal("acp-42", resumeResult.Value.ExternalSessionId);
        await _sessionStore.Received(1).SaveSessionAsync(resumed, Arg.Any<CancellationToken>());

        var streamResult = await _orchestrator.ReadEventsAsync("sess-12");
        Assert.True(streamResult.IsSuccess);

        var events = new List<AgentEventDto>();
        await foreach (var evt in streamResult.Value)
        {
            events.Add(evt);
        }

        Assert.Single(events);
        Assert.Equal(AgentEventKind.TextDelta, events[0].Kind);
    }

    [Fact]
    public async Task FullLifecycle_CreatePromptPermissionApproveDenyAndCancel_ShouldEnforceStateTransitions()
    {
        var store = new InMemorySessionStore();
        var runtime = Substitute.For<IAgentRuntime>();
        runtime.Provider.Returns(AgentProvider.Antigravity);

        var createdSession = CreateSession("sess-lifecycle", AgentSessionState.Idle);
        runtime.StartSessionAsync(Arg.Any<CreateSessionRequest>(), Arg.Any<CancellationToken>())
            .Returns(Result<AgentSessionDto>.Success(createdSession));
        runtime.SendPromptAsync(Arg.Any<SendPromptRequest>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success());
        runtime.ResolvePermissionAsync(Arg.Any<PermissionDecisionRequest>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success());
        runtime.CancelTurnAsync("sess-lifecycle", Arg.Any<CancellationToken>())
            .Returns(Result.Success());

        var orchestrator = new SessionOrchestrator([runtime], store, _timeProvider);

        // 1. Create session (Idle)
        var createResult = await orchestrator.CreateSessionAsync(
            new CreateSessionRequest("ubuntu-hub-01", AgentProvider.Antigravity, "/srv/repos/RafeStation"));
        Assert.True(createResult.IsSuccess);
        Assert.Equal(AgentSessionState.Idle, (await store.GetSessionAsync("sess-lifecycle"))!.State);

        // 2. Send prompt (Idle -> Running)
        var promptResult = await orchestrator.SendPromptAsync(
            new SendPromptRequest("sess-lifecycle", "Run dotnet test"));
        Assert.True(promptResult.IsSuccess);
        Assert.Equal(AgentSessionState.Running, (await store.GetSessionAsync("sess-lifecycle"))!.State);

        // 3. Block permission approval when no permission is pending
        var prematureApprove = await orchestrator.ResolvePermissionAsync(
            new PermissionDecisionRequest("sess-lifecycle", "perm-none", Approved: true));
        Assert.True(prematureApprove.IsFailure);
        await runtime.DidNotReceive()
            .ResolvePermissionAsync(Arg.Any<PermissionDecisionRequest>(), Arg.Any<CancellationToken>());

        // 4. Register pending permission (Running -> WaitingPermission) and approve (-> Running)
        var perm1 = CreatePermission("perm-1", "sess-lifecycle");
        Assert.True((await orchestrator.RegisterPermissionRequestAsync(perm1)).IsSuccess);
        Assert.Equal(AgentSessionState.WaitingPermission, (await store.GetSessionAsync("sess-lifecycle"))!.State);

        var approveResult = await orchestrator.ResolvePermissionAsync(
            new PermissionDecisionRequest("sess-lifecycle", "perm-1", Approved: true));
        Assert.True(approveResult.IsSuccess);
        Assert.Equal(AgentSessionState.Running, (await store.GetSessionAsync("sess-lifecycle"))!.State);
        Assert.Empty(await store.GetPendingPermissionsAsync("sess-lifecycle"));

        // 5. Register second permission and deny (-> Idle)
        var perm2 = CreatePermission("perm-2", "sess-lifecycle");
        Assert.True((await orchestrator.RegisterPermissionRequestAsync(perm2)).IsSuccess);
        Assert.Equal(AgentSessionState.WaitingPermission, (await store.GetSessionAsync("sess-lifecycle"))!.State);

        var denyResult = await orchestrator.ResolvePermissionAsync(
            new PermissionDecisionRequest("sess-lifecycle", "perm-2", Approved: false));
        Assert.True(denyResult.IsSuccess);
        Assert.Equal(AgentSessionState.Idle, (await store.GetSessionAsync("sess-lifecycle"))!.State);

        // 6. Send follow-up prompt (Idle -> Running) and cancel active turn (-> Idle)
        Assert.True((await orchestrator.SendPromptAsync(
            new SendPromptRequest("sess-lifecycle", "Start long build"))).IsSuccess);
        Assert.Equal(AgentSessionState.Running, (await store.GetSessionAsync("sess-lifecycle"))!.State);

        var cancelResult = await orchestrator.CancelTurnAsync("sess-lifecycle");
        Assert.True(cancelResult.IsSuccess);
        Assert.Equal(AgentSessionState.Idle, (await store.GetSessionAsync("sess-lifecycle"))!.State);
    }

    private static AgentSessionDto CreateSession(string sessionId, AgentSessionState state) =>
        new(
            SessionId: sessionId,
            NodeId: "ubuntu-hub-01",
            Provider: AgentProvider.Antigravity,
            WorkingDirectory: "/srv/repos/RafeStation",
            State: state,
            CreatedAtUtc: BaseUtc,
            UpdatedAtUtc: BaseUtc,
            Title: "Test Session");

    private static PermissionRequestDto CreatePermission(string requestId, string sessionId) =>
        new(
            RequestId: requestId,
            SessionId: sessionId,
            ToolName: "run_command",
            Description: "Run shell command",
            CommandOrPath: "dotnet test RafeStation.sln",
            RequestedAtUtc: BaseUtc.AddMinutes(3));

    private static async IAsyncEnumerable<AgentEventDto> CreateEventStream(
        string sessionId,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        yield return new AgentEventDto(sessionId, 1, AgentEventKind.TextDelta, "Hello from agent", BaseUtc);
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        private DateTimeOffset _utcNow = utcNow;

        public void SetUtcNow(DateTimeOffset value) => _utcNow = value;

        public override DateTimeOffset GetUtcNow() => _utcNow;
    }

    private sealed class InMemorySessionStore : ISessionStore
    {
        private readonly Dictionary<string, AgentSessionDto> _sessions = new(StringComparer.Ordinal);
        private readonly Dictionary<string, List<PermissionRequestDto>> _permissions = new(StringComparer.Ordinal);

        public Task<AgentSessionDto?> GetSessionAsync(string sessionId, CancellationToken cancellationToken = default) =>
            Task.FromResult(_sessions.GetValueOrDefault(sessionId));

        public Task<IReadOnlyList<AgentSessionDto>> ListSessionsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<AgentSessionDto>>(_sessions.Values.ToArray());

        public Task SaveSessionAsync(AgentSessionDto session, CancellationToken cancellationToken = default)
        {
            _sessions[session.SessionId] = session;
            return Task.CompletedTask;
        }

        public Task<bool> RemoveSessionAsync(string sessionId, CancellationToken cancellationToken = default)
        {
            _permissions.Remove(sessionId);
            return Task.FromResult(_sessions.Remove(sessionId));
        }

        public Task<PermissionRequestDto?> GetPendingPermissionAsync(
            string sessionId,
            string requestId,
            CancellationToken cancellationToken = default)
        {
            var found = _permissions.TryGetValue(sessionId, out var list)
                ? list.FirstOrDefault(p => string.Equals(p.RequestId, requestId, StringComparison.Ordinal))
                : null;
            return Task.FromResult(found);
        }

        public Task<IReadOnlyList<PermissionRequestDto>> GetPendingPermissionsAsync(
            string sessionId,
            CancellationToken cancellationToken = default)
        {
            IReadOnlyList<PermissionRequestDto> result = _permissions.TryGetValue(sessionId, out var list)
                ? list.ToArray()
                : Array.Empty<PermissionRequestDto>();
            return Task.FromResult(result);
        }

        public Task AddPendingPermissionAsync(
            PermissionRequestDto permissionRequest,
            CancellationToken cancellationToken = default)
        {
            if (!_permissions.TryGetValue(permissionRequest.SessionId, out var list))
            {
                list = [];
                _permissions[permissionRequest.SessionId] = list;
            }

            list.Add(permissionRequest);
            return Task.CompletedTask;
        }

        public Task<bool> RemovePendingPermissionAsync(
            string sessionId,
            string requestId,
            CancellationToken cancellationToken = default)
        {
            if (!_permissions.TryGetValue(sessionId, out var list))
            {
                return Task.FromResult(false);
            }

            var removed = list.RemoveAll(p => string.Equals(p.RequestId, requestId, StringComparison.Ordinal)) > 0;
            return Task.FromResult(removed);
        }
    }
}
