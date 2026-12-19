using System.Runtime.CompilerServices;
using NSubstitute;
using RafeStation.Contracts.Events;
using RafeStation.Contracts.Orchestration;
using RafeStation.Contracts.Sessions;
using RafeStation.Core.Abstractions;
using RafeStation.Core.Common;
using RafeStation.Core.Services;

namespace RafeStation.Tests.Core;

public sealed class DeterministicWorkflowOrchestratorTests
{
    private const string Workspace = "/srv/repos/RafeStation";
    private const string ProgressPath = ".agent/state/progress.json";

    private static readonly DateTimeOffset BaseUtc = new(2026, 12, 19, 14, 0, 0, TimeSpan.Zero);

    private readonly IAgentRuntime _runtime;
    private readonly IWorkflowPlanReader _planReader;
    private readonly IWorkflowPlanParser _planParser;
    private readonly IWorkflowProgressStore _progressStore;
    private readonly IRolePromptLoader _rolePromptLoader;
    private readonly FakeTimeProvider _timeProvider;
    private readonly DeterministicWorkflowOrchestrator _orchestrator;

    private WorkflowProgressDto? _persistedProgress;

    public DeterministicWorkflowOrchestratorTests()
    {
        _runtime = Substitute.For<IAgentRuntime>();
        _runtime.Provider.Returns(AgentProvider.Antigravity);

        _planReader = Substitute.For<IWorkflowPlanReader>();
        _planParser = new MarkdownPlanParser();
        _progressStore = Substitute.For<IWorkflowProgressStore>();
        _rolePromptLoader = Substitute.For<IRolePromptLoader>();
        _timeProvider = new FakeTimeProvider(BaseUtc);

        _progressStore
            .SaveAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<WorkflowProgressDto>(), Arg.Any<CancellationToken>())
            .Returns(callInfo =>
            {
                _persistedProgress = callInfo.Arg<WorkflowProgressDto>();
                return Result.Success();
            });

        _progressStore
            .LoadAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(_ => _persistedProgress is null
                ? Result<WorkflowProgressDto>.Failure("Progress file not found.")
                : Result<WorkflowProgressDto>.Success(_persistedProgress));

        _rolePromptLoader
            .LoadRolePromptAsync(Arg.Any<string>(), AgentRoleIds.Builder, Arg.Any<CancellationToken>())
            .Returns(Result<string>.Success("# Role 03 — Builder\nImplement strictly one phase."));

        _rolePromptLoader
            .LoadRolePromptAsync(Arg.Any<string>(), AgentRoleIds.Reviewer, Arg.Any<CancellationToken>())
            .Returns(Result<string>.Success("# Role 04 — Reviewer\nAudit strictly in read-only mode."));

        _orchestrator = new DeterministicWorkflowOrchestrator(
            [_runtime],
            _planReader,
            _planParser,
            _progressStore,
            _rolePromptLoader,
            _timeProvider);
    }

    [Fact]
    public async Task InitializeAsync_ShouldParsePlanAndPersistProgressInWaitingApprovalWithoutApproval()
    {
        _planReader
            .ReadPlanAsync(Workspace, "docs/PLAN.md", Arg.Any<CancellationToken>())
            .Returns(Result<string>.Success(CreateTwoPhasePlanMarkdown()));

        var request = new InitializeWorkflowRequest(
            ProjectName: "RafeStation",
            WorkspacePath: Workspace,
            BranchName: "feat/v2-agent-orchestrator");

        var result = await _orchestrator.InitializeAsync(request);

        Assert.True(result.IsSuccess);
        Assert.Equal(WorkflowState.WaitingApproval, result.Value.State);
        Assert.False(result.Value.IsPlanApproved);
        Assert.Null(result.Value.ApprovedBy);
        Assert.Null(result.Value.ApprovedAtUtc);
        Assert.Equal(0, result.Value.ConsecutiveFailureCount);
        Assert.Equal(2, result.Value.MaxConsecutiveFailures);
        Assert.Equal(2, result.Value.Phases.Count);
        Assert.Equal(BaseUtc, result.Value.CreatedAtUtc);
        Assert.Equal(BaseUtc, result.Value.UpdatedAtUtc);
        Assert.Equal(result.Value, _persistedProgress);

        await _progressStore.Received(1)
            .SaveAsync(Workspace, ProgressPath, result.Value, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task InitializeAsync_WhenAllPhasesAreAlreadyCompleted_ShouldPersistAsCompleted()
    {
        const string completedPlan = """
            ## Fase 1: Contratos
            - [x] Crear DTOs
            - [x] Pruebas: Validar DTOs
            """;

        var result = await _orchestrator.InitializeAsync(new InitializeWorkflowRequest(
            ProjectName: "RafeStation",
            WorkspacePath: Workspace,
            BranchName: "feat/done",
            PlanMarkdownContent: completedPlan));

        Assert.True(result.IsSuccess);
        Assert.Equal(WorkflowState.Completed, result.Value.State);
        Assert.False(result.Value.IsPlanApproved);
        Assert.Single(result.Value.Phases);
        Assert.Equal(PlanPhaseStatus.Completed, result.Value.Phases[0].Status);
    }

    [Fact]
    public async Task ExecuteNextPhaseAsync_BeforePlanApproval_ShouldFailWithoutCallingRuntime()
    {
        await InitializeTwoPhaseWorkflowAsync();

        var result = await _orchestrator.ExecuteNextPhaseAsync(new ExecuteWorkflowStepRequest(Workspace));

        Assert.True(result.IsFailure);
        Assert.Contains("approved", result.Error, StringComparison.OrdinalIgnoreCase);
        await _runtime.DidNotReceive()
            .StartSessionAsync(Arg.Any<CreateSessionRequest>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RunReviewAsync_BeforePlanApproval_ShouldFailWithoutCallingRuntime()
    {
        await InitializeTwoPhaseWorkflowAsync();

        var result = await _orchestrator.RunReviewAsync(new ExecuteWorkflowStepRequest(Workspace));

        Assert.True(result.IsFailure);
        Assert.Contains("approved", result.Error, StringComparison.OrdinalIgnoreCase);
        await _runtime.DidNotReceive()
            .StartSessionAsync(Arg.Any<CreateSessionRequest>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ApprovePlanAsync_ShouldTransitionToExecutingPhaseAndRecordApproverAndTimestamp()
    {
        await InitializeTwoPhaseWorkflowAsync();
        var approvedAt = BaseUtc.AddMinutes(10);
        _timeProvider.SetUtcNow(approvedAt);

        var result = await _orchestrator.ApprovePlanAsync(
            new ApproveWorkflowPlanRequest(Workspace, "ricardoalgo"));

        Assert.True(result.IsSuccess);
        Assert.True(result.Value.IsPlanApproved);
        Assert.Equal("ricardoalgo", result.Value.ApprovedBy);
        Assert.Equal(approvedAt, result.Value.ApprovedAtUtc);
        Assert.Equal(approvedAt, result.Value.UpdatedAtUtc);
        Assert.Equal(WorkflowState.ExecutingPhase, result.Value.State);
        Assert.Equal(1, result.Value.CurrentPhaseNumber);
        Assert.Equal(result.Value, _persistedProgress);
    }

    [Fact]
    public async Task ExecuteNextPhaseAsync_TwoConsecutivePhases_ShouldOpenCleanSessionPerPhaseWithScopedPromptAndTransitionToReviewing()
    {
        await InitializeAndApproveTwoPhaseWorkflowAsync();

        var sentPrompts = new List<SendPromptRequest>();
        var sessionCounter = 0;

        _runtime
            .StartSessionAsync(Arg.Any<CreateSessionRequest>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                var id = $"sess-phase-{++sessionCounter}";
                return Result<AgentSessionDto>.Success(CreateSession(id));
            });

        _runtime
            .SendPromptAsync(Arg.Any<SendPromptRequest>(), Arg.Any<CancellationToken>())
            .Returns(callInfo =>
            {
                sentPrompts.Add(callInfo.Arg<SendPromptRequest>());
                return Result.Success();
            });

        _runtime
            .ReadEventsAsync("sess-phase-1", Arg.Any<CancellationToken>())
            .Returns(CreateEvents(
                new AgentEventDto("sess-phase-1", 1, AgentEventKind.TextDelta, "Phase 1 implemented.", BaseUtc),
                new AgentEventDto("sess-phase-1", 2, AgentEventKind.TurnCompleted, "end_turn", BaseUtc)));

        _runtime
            .ReadEventsAsync("sess-phase-2", Arg.Any<CancellationToken>())
            .Returns(CreateEvents(
                new AgentEventDto("sess-phase-2", 1, AgentEventKind.TextDelta, "Phase 2 implemented.", BaseUtc),
                new AgentEventDto("sess-phase-2", 2, AgentEventKind.TurnCompleted, "end_turn", BaseUtc)));

        // Execute Phase 1
        _timeProvider.Advance(TimeSpan.FromMinutes(3));
        var step1 = await _orchestrator.ExecuteNextPhaseAsync(new ExecuteWorkflowStepRequest(Workspace));

        Assert.True(step1.IsSuccess);
        Assert.True(step1.Value.Succeeded);
        Assert.Equal(AgentRoleIds.Builder, step1.Value.ExecutedRoleId);
        Assert.Equal(1, step1.Value.ExecutedPhaseNumber);
        Assert.Equal("sess-phase-1", step1.Value.SessionId);
        Assert.Equal("Phase 1 implemented.", step1.Value.OutputSummary);
        Assert.NotNull(step1.Value.Progress);
        Assert.Equal(WorkflowState.ExecutingPhase, step1.Value.Progress!.State);
        Assert.Equal(PlanPhaseStatus.Completed, step1.Value.Progress.Phases[0].Status);
        Assert.Equal(PlanPhaseStatus.Pending, step1.Value.Progress.Phases[1].Status);
        Assert.Equal(2, step1.Value.Progress.CurrentPhaseNumber);

        // Execute Phase 2
        _timeProvider.Advance(TimeSpan.FromMinutes(4));
        var step2 = await _orchestrator.ExecuteNextPhaseAsync(new ExecuteWorkflowStepRequest(Workspace));

        Assert.True(step2.IsSuccess);
        Assert.True(step2.Value.Succeeded);
        Assert.Equal(AgentRoleIds.Builder, step2.Value.ExecutedRoleId);
        Assert.Equal(2, step2.Value.ExecutedPhaseNumber);
        Assert.Equal("sess-phase-2", step2.Value.SessionId);
        Assert.Equal("Phase 2 implemented.", step2.Value.OutputSummary);
        Assert.NotNull(step2.Value.Progress);
        Assert.Equal(WorkflowState.Reviewing, step2.Value.Progress!.State);
        Assert.Null(step2.Value.Progress.CurrentPhaseNumber);
        Assert.All(step2.Value.Progress.Phases, p => Assert.Equal(PlanPhaseStatus.Completed, p.Status));

        // Verify clean session per phase (1 StartSessionAsync call per phase)
        await _runtime.Received(2)
            .StartSessionAsync(Arg.Any<CreateSessionRequest>(), Arg.Any<CancellationToken>());
        Assert.Equal(2, sentPrompts.Count);
        Assert.Equal("sess-phase-1", sentPrompts[0].SessionId);
        Assert.Equal("sess-phase-2", sentPrompts[1].SessionId);

        // Phase 2 prompt must contain ONLY Phase 2 context (no Phase 1 deliverables/title)
        var phase2Prompt = sentPrompts[1].Prompt;
        Assert.Contains("Phase 2", phase2Prompt, StringComparison.Ordinal);
        Assert.Contains("Motor de Orquestación", phase2Prompt, StringComparison.Ordinal);
        Assert.Contains("Implementar DeterministicWorkflowOrchestrator", phase2Prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("Contratos Base", phase2Prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("Crear DTOs inmutables", phase2Prompt, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExecuteNextPhaseAsync_CircuitBreaker_ShouldBlockAfterTwoConsecutiveFailuresAndRejectFurtherAttempts()
    {
        await InitializeAndApproveTwoPhaseWorkflowAsync();

        var attempt = 0;
        _runtime
            .StartSessionAsync(Arg.Any<CreateSessionRequest>(), Arg.Any<CancellationToken>())
            .Returns(_ => Result<AgentSessionDto>.Success(CreateSession($"sess-fail-{++attempt}")));
        _runtime
            .SendPromptAsync(Arg.Any<SendPromptRequest>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success());

        // Attempt 1 fails with Error event
        _runtime
            .ReadEventsAsync("sess-fail-1", Arg.Any<CancellationToken>())
            .Returns(CreateEvents(
                new AgentEventDto("sess-fail-1", 1, AgentEventKind.Error, "Build failed: CS0103", BaseUtc)));

        // Attempt 2 fails with missing TurnCompleted
        _runtime
            .ReadEventsAsync("sess-fail-2", Arg.Any<CancellationToken>())
            .Returns(CreateEvents(
                new AgentEventDto("sess-fail-2", 1, AgentEventKind.TextDelta, "Partial output before crash", BaseUtc)));

        var firstFail = await _orchestrator.ExecuteNextPhaseAsync(new ExecuteWorkflowStepRequest(Workspace));
        Assert.True(firstFail.IsSuccess);
        Assert.False(firstFail.Value.Succeeded);
        Assert.Equal("Build failed: CS0103", firstFail.Value.ErrorMessage);
        Assert.NotNull(firstFail.Value.Progress);
        Assert.Equal(1, firstFail.Value.Progress!.ConsecutiveFailureCount);
        Assert.Equal(WorkflowState.ExecutingPhase, firstFail.Value.Progress.State);
        Assert.Equal(PlanPhaseStatus.Failed, firstFail.Value.Progress.Phases[0].Status);

        var secondFail = await _orchestrator.ExecuteNextPhaseAsync(new ExecuteWorkflowStepRequest(Workspace));
        Assert.True(secondFail.IsSuccess);
        Assert.False(secondFail.Value.Succeeded);
        Assert.Contains("TurnCompleted", secondFail.Value.ErrorMessage, StringComparison.Ordinal);
        Assert.NotNull(secondFail.Value.Progress);
        Assert.Equal(2, secondFail.Value.Progress!.ConsecutiveFailureCount);
        Assert.Equal(WorkflowState.Blocked, secondFail.Value.Progress.State);
        Assert.Equal(PlanPhaseStatus.Failed, secondFail.Value.Progress.Phases[0].Status);

        // 3rd attempt while Blocked must fail immediately without calling runtime
        var blockedAttempt = await _orchestrator.ExecuteNextPhaseAsync(new ExecuteWorkflowStepRequest(Workspace));
        Assert.True(blockedAttempt.IsFailure);
        Assert.Contains("Blocked", blockedAttempt.Error, StringComparison.Ordinal);
        await _runtime.Received(2)
            .StartSessionAsync(Arg.Any<CreateSessionRequest>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ExecuteNextPhaseAsync_FailureFollowedBySuccess_ShouldResetConsecutiveFailureCountToZero()
    {
        await InitializeAndApproveTwoPhaseWorkflowAsync();

        var attempt = 0;
        _runtime
            .StartSessionAsync(Arg.Any<CreateSessionRequest>(), Arg.Any<CancellationToken>())
            .Returns(_ => Result<AgentSessionDto>.Success(CreateSession($"sess-rec-{++attempt}")));
        _runtime
            .SendPromptAsync(Arg.Any<SendPromptRequest>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success());

        _runtime
            .ReadEventsAsync("sess-rec-1", Arg.Any<CancellationToken>())
            .Returns(_ => throw new InvalidOperationException("Transient process failure"));

        _runtime
            .ReadEventsAsync("sess-rec-2", Arg.Any<CancellationToken>())
            .Returns(CreateEvents(
                new AgentEventDto("sess-rec-2", 1, AgentEventKind.TextDelta, "Recovered and passed", BaseUtc),
                new AgentEventDto("sess-rec-2", 2, AgentEventKind.TurnCompleted, "end_turn", BaseUtc)));

        var firstFail = await _orchestrator.ExecuteNextPhaseAsync(new ExecuteWorkflowStepRequest(Workspace));
        Assert.True(firstFail.IsSuccess);
        Assert.False(firstFail.Value.Succeeded);
        Assert.Equal(1, firstFail.Value.Progress!.ConsecutiveFailureCount);
        Assert.Equal(WorkflowState.ExecutingPhase, firstFail.Value.Progress.State);

        var recovery = await _orchestrator.ExecuteNextPhaseAsync(new ExecuteWorkflowStepRequest(Workspace));
        Assert.True(recovery.IsSuccess);
        Assert.True(recovery.Value.Succeeded);
        Assert.Equal(0, recovery.Value.Progress!.ConsecutiveFailureCount);
        Assert.Null(recovery.Value.Progress.LastError);
        Assert.Equal(PlanPhaseStatus.Completed, recovery.Value.Progress.Phases[0].Status);
    }

    [Fact]
    public async Task ExecuteNextPhaseAsync_WhenUserCancels_ShouldPropagateOperationCanceledWithoutIncrementingFailuresOrBlocking()
    {
        await InitializeAndApproveTwoPhaseWorkflowAsync();
        var progressBeforeCancel = _persistedProgress!;

        using var cts = new CancellationTokenSource();

        _runtime
            .StartSessionAsync(Arg.Any<CreateSessionRequest>(), Arg.Any<CancellationToken>())
            .Returns(Result<AgentSessionDto>.Success(CreateSession("sess-cancel")));
        _runtime
            .SendPromptAsync(Arg.Any<SendPromptRequest>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success());
        _runtime
            .ReadEventsAsync("sess-cancel", Arg.Any<CancellationToken>())
            .Returns(callInfo => CreateCancellableEvents("sess-cancel", cts, callInfo.Arg<CancellationToken>()));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            _orchestrator.ExecuteNextPhaseAsync(new ExecuteWorkflowStepRequest(Workspace), cts.Token));

        Assert.NotNull(_persistedProgress);
        Assert.Equal(0, _persistedProgress!.ConsecutiveFailureCount);
        Assert.Equal(WorkflowState.ExecutingPhase, _persistedProgress.State);
        Assert.Equal(progressBeforeCancel, _persistedProgress);
    }

    [Fact]
    public async Task RunReviewAsync_WhenPhasesAreStillPending_ShouldReturnFailureWithoutCallingRuntime()
    {
        await InitializeAndApproveTwoPhaseWorkflowAsync();

        var result = await _orchestrator.RunReviewAsync(new ExecuteWorkflowStepRequest(Workspace));

        Assert.True(result.IsFailure);
        Assert.Contains("Reviewing", result.Error, StringComparison.Ordinal);
        await _runtime.DidNotReceive()
            .StartSessionAsync(Arg.Any<CreateSessionRequest>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RunReviewAsync_WhenInReviewingState_ShouldOpenCleanReviewerSessionAndCompleteWorkflow()
    {
        await InitializeAndApproveTwoPhaseWorkflowAsync();

        // Transition persisted snapshot to Reviewing with all phases completed
        _persistedProgress = _persistedProgress! with
        {
            State = WorkflowState.Reviewing,
            CurrentPhaseNumber = null,
            Phases = _persistedProgress.Phases
                .Select(p => p with { Status = PlanPhaseStatus.Completed })
                .ToArray()
        };

        SendPromptRequest? capturedReviewPrompt = null;
        _runtime
            .StartSessionAsync(Arg.Any<CreateSessionRequest>(), Arg.Any<CancellationToken>())
            .Returns(Result<AgentSessionDto>.Success(CreateSession("sess-review-1")));
        _runtime
            .SendPromptAsync(Arg.Any<SendPromptRequest>(), Arg.Any<CancellationToken>())
            .Returns(callInfo =>
            {
                capturedReviewPrompt = callInfo.Arg<SendPromptRequest>();
                return Result.Success();
            });
        _runtime
            .ReadEventsAsync("sess-review-1", Arg.Any<CancellationToken>())
            .Returns(CreateEvents(
                new AgentEventDto("sess-review-1", 1, AgentEventKind.TextDelta, "## Veredicto: APPROVE\n1. Sin hallazgos.", BaseUtc),
                new AgentEventDto("sess-review-1", 2, AgentEventKind.TurnCompleted, "end_turn", BaseUtc)));

        var reviewResult = await _orchestrator.RunReviewAsync(new ExecuteWorkflowStepRequest(Workspace));

        Assert.True(reviewResult.IsSuccess);
        Assert.True(reviewResult.Value.Succeeded);
        Assert.Equal(AgentRoleIds.Reviewer, reviewResult.Value.ExecutedRoleId);
        Assert.Null(reviewResult.Value.ExecutedPhaseNumber);
        Assert.Equal("sess-review-1", reviewResult.Value.SessionId);
        Assert.NotNull(reviewResult.Value.Progress);
        Assert.Equal(WorkflowState.Completed, reviewResult.Value.Progress!.State);
        Assert.Equal(0, reviewResult.Value.Progress.ConsecutiveFailureCount);
        Assert.Equal(AgentRoleIds.Reviewer, reviewResult.Value.Progress.LastRoleExecuted);

        Assert.NotNull(capturedReviewPrompt);
        Assert.Contains(".agent/rules/architecture.md", capturedReviewPrompt!.Prompt, StringComparison.Ordinal);
        Assert.Contains("docs/PLAN.md", capturedReviewPrompt.Prompt, StringComparison.Ordinal);
        Assert.Contains("git diff main..HEAD", capturedReviewPrompt.Prompt, StringComparison.Ordinal);
        await _rolePromptLoader.Received(1)
            .LoadRolePromptAsync(Workspace, AgentRoleIds.Reviewer, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RunReviewAsync_WhenReviewFailsConsecutively_ShouldTripCircuitBreakerToBlocked()
    {
        await InitializeAndApproveTwoPhaseWorkflowAsync();

        _persistedProgress = _persistedProgress! with
        {
            State = WorkflowState.Reviewing,
            CurrentPhaseNumber = null,
            Phases = _persistedProgress.Phases
                .Select(p => p with { Status = PlanPhaseStatus.Completed })
                .ToArray()
        };

        var attempt = 0;
        _runtime
            .StartSessionAsync(Arg.Any<CreateSessionRequest>(), Arg.Any<CancellationToken>())
            .Returns(_ => Result<AgentSessionDto>.Success(CreateSession($"sess-rev-fail-{++attempt}")));
        _runtime
            .SendPromptAsync(Arg.Any<SendPromptRequest>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success());
        _runtime
            .ReadEventsAsync("sess-rev-fail-1", Arg.Any<CancellationToken>())
            .Returns(CreateEvents(
                new AgentEventDto("sess-rev-fail-1", 1, AgentEventKind.TextDelta, "## Veredicto: REQUEST_CHANGES\n1. [BLOCKER] Missing test", BaseUtc),
                new AgentEventDto("sess-rev-fail-1", 2, AgentEventKind.TurnCompleted, "end_turn", BaseUtc)));
        _runtime
            .ReadEventsAsync("sess-rev-fail-2", Arg.Any<CancellationToken>())
            .Returns(CreateEvents(
                new AgentEventDto("sess-rev-fail-2", 1, AgentEventKind.Error, "Reviewer process exited.", BaseUtc)));

        var firstFail = await _orchestrator.RunReviewAsync(new ExecuteWorkflowStepRequest(Workspace));
        Assert.True(firstFail.IsSuccess);
        Assert.False(firstFail.Value.Succeeded);
        Assert.Equal(1, firstFail.Value.Progress!.ConsecutiveFailureCount);
        Assert.Equal(WorkflowState.Reviewing, firstFail.Value.Progress.State);

        var secondFail = await _orchestrator.RunReviewAsync(new ExecuteWorkflowStepRequest(Workspace));
        Assert.True(secondFail.IsSuccess);
        Assert.False(secondFail.Value.Succeeded);
        Assert.Equal(2, secondFail.Value.Progress!.ConsecutiveFailureCount);
        Assert.Equal(WorkflowState.Blocked, secondFail.Value.Progress.State);
    }

    [Fact]
    public async Task DispatchRoleAsync_WithExtensibleCustomRole_ShouldRunCleanSessionAndReturnOutput()
    {
        _rolePromptLoader
            .LoadRolePromptAsync(Workspace, "05-improver", Arg.Any<CancellationToken>())
            .Returns(Result<string>.Success("# Role 05 — Improver\nOptimize performance and test coverage."));

        SendPromptRequest? capturedPrompt = null;
        _runtime
            .StartSessionAsync(Arg.Any<CreateSessionRequest>(), Arg.Any<CancellationToken>())
            .Returns(Result<AgentSessionDto>.Success(CreateSession("sess-improver-1")));
        _runtime
            .SendPromptAsync(Arg.Any<SendPromptRequest>(), Arg.Any<CancellationToken>())
            .Returns(callInfo =>
            {
                capturedPrompt = callInfo.Arg<SendPromptRequest>();
                return Result.Success();
            });
        _runtime
            .ReadEventsAsync("sess-improver-1", Arg.Any<CancellationToken>())
            .Returns(CreateEvents(
                new AgentEventDto("sess-improver-1", 1, AgentEventKind.TextDelta, "Improved parser allocations.", BaseUtc),
                new AgentEventDto("sess-improver-1", 2, AgentEventKind.TurnCompleted, "end_turn", BaseUtc)));

        var result = await _orchestrator.DispatchRoleAsync(new DispatchCustomRoleRequest(
            WorkspacePath: Workspace,
            RoleId: "05-improver",
            TaskPrompt: "Audit parser allocations and suggest improvements.",
            PreferredProvider: AgentProvider.Antigravity));

        Assert.True(result.IsSuccess);
        Assert.True(result.Value.Succeeded);
        Assert.Equal("05-improver", result.Value.ExecutedRoleId);
        Assert.Null(result.Value.ExecutedPhaseNumber);
        Assert.Equal("sess-improver-1", result.Value.SessionId);
        Assert.Equal("Improved parser allocations.", result.Value.OutputSummary);
        Assert.NotNull(capturedPrompt);
        Assert.Contains("Role 05 — Improver", capturedPrompt!.Prompt, StringComparison.Ordinal);
        Assert.Contains("Audit parser allocations", capturedPrompt.Prompt, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("../secret")]
    [InlineData("..\\secret")]
    [InlineData("roles/05-improver")]
    [InlineData("05-improver.md")]
    [InlineData("   ")]
    public async Task DispatchRoleAsync_WithInvalidOrTraversalRoleId_ShouldFailWithoutCallingLoaderOrRuntime(
        string maliciousRoleId)
    {
        var result = await _orchestrator.DispatchRoleAsync(new DispatchCustomRoleRequest(
            WorkspacePath: Workspace,
            RoleId: maliciousRoleId,
            TaskPrompt: "Read secret",
            PreferredProvider: AgentProvider.Antigravity));

        Assert.True(result.IsFailure);
        Assert.Contains("Invalid role identifier", result.Error, StringComparison.Ordinal);
        await _rolePromptLoader.DidNotReceive()
            .LoadRolePromptAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
        await _runtime.DidNotReceive()
            .StartSessionAsync(Arg.Any<CreateSessionRequest>(), Arg.Any<CancellationToken>());
    }

    private async Task InitializeTwoPhaseWorkflowAsync()
    {
        var initResult = await _orchestrator.InitializeAsync(new InitializeWorkflowRequest(
            ProjectName: "RafeStation",
            WorkspacePath: Workspace,
            BranchName: "feat/v2-agent-orchestrator",
            PlanMarkdownContent: CreateTwoPhasePlanMarkdown()));

        Assert.True(initResult.IsSuccess);
    }

    private async Task InitializeAndApproveTwoPhaseWorkflowAsync()
    {
        await InitializeTwoPhaseWorkflowAsync();
        var approveResult = await _orchestrator.ApprovePlanAsync(
            new ApproveWorkflowPlanRequest(Workspace, "ricardoalgo"));
        Assert.True(approveResult.IsSuccess);
    }

    private static string CreateTwoPhasePlanMarkdown() =>
        """
        # Plan RafeStation V2

        ## Fase 1: Contratos Base
        ### Entregables
        - [ ] Crear DTOs inmutables en Contracts
        ### Pruebas
        - [ ] Validar contratos

        ## Fase 2: Motor de Orquestación
        ### Entregables
        - [ ] Implementar DeterministicWorkflowOrchestrator
        ### Pruebas
        - [ ] Pruebas unitarias con NSubstitute
        """;

    private static AgentSessionDto CreateSession(string sessionId) =>
        new(
            SessionId: sessionId,
            NodeId: "local-orchestrator",
            Provider: AgentProvider.Antigravity,
            WorkingDirectory: Workspace,
            State: AgentSessionState.Idle,
            CreatedAtUtc: BaseUtc,
            UpdatedAtUtc: BaseUtc,
            Title: "Workflow Session");

    private static async IAsyncEnumerable<AgentEventDto> CreateEvents(
        params AgentEventDto[] events)
    {
        foreach (var evt in events)
        {
            await Task.Yield();
            yield return evt;
        }
    }

    private static async IAsyncEnumerable<AgentEventDto> CreateCancellableEvents(
        string sessionId,
        CancellationTokenSource cts,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await Task.Yield();
        yield return new AgentEventDto(sessionId, 1, AgentEventKind.TextDelta, "Working...", BaseUtc);
        cts.Cancel();
        cancellationToken.ThrowIfCancellationRequested();
        yield return new AgentEventDto(sessionId, 2, AgentEventKind.TurnCompleted, "end_turn", BaseUtc);
    }
}
