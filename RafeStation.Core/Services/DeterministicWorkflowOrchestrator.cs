using System.Text;
using System.Text.RegularExpressions;
using RafeStation.Contracts.Events;
using RafeStation.Contracts.Orchestration;
using RafeStation.Contracts.Sessions;
using RafeStation.Core.Abstractions;
using RafeStation.Core.Common;

namespace RafeStation.Core.Services;

/// <summary>
/// Deterministic, zero-token workflow orchestration engine that coordinates phased execution
/// from <c>PLAN.md</c> and persists state to <c>progress.json</c> while dispatching isolated
/// clean sessions through <see cref="IAgentRuntime"/>.
/// </summary>
public sealed partial class DeterministicWorkflowOrchestrator : IWorkflowOrchestrator
{
    private const string OrchestratorNodeId = "local-orchestrator";

    private readonly IReadOnlyDictionary<AgentProvider, IAgentRuntime> _runtimes;
    private readonly IWorkflowPlanReader _planReader;
    private readonly IWorkflowPlanParser _planParser;
    private readonly IWorkflowProgressStore _progressStore;
    private readonly IRolePromptLoader _rolePromptLoader;
    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// Initializes a new instance of the <see cref="DeterministicWorkflowOrchestrator"/> class.
    /// </summary>
    /// <param name="runtimes">Registered agent runtimes keyed by <see cref="IAgentRuntime.Provider"/>.</param>
    /// <param name="planReader">Port for reading Markdown plan files from a workspace.</param>
    /// <param name="planParser">Deterministic Markdown parser for plan phases.</param>
    /// <param name="progressStore">Persistence store for workflow progress snapshots.</param>
    /// <param name="rolePromptLoader">Loader for role prompt definitions.</param>
    /// <param name="timeProvider">Optional clock abstraction for UTC timestamps.</param>
    /// <exception cref="ArgumentNullException">Thrown when any required dependency is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Thrown when duplicate runtimes are registered for the same <see cref="AgentProvider"/>.</exception>
    public DeterministicWorkflowOrchestrator(
        IEnumerable<IAgentRuntime> runtimes,
        IWorkflowPlanReader planReader,
        IWorkflowPlanParser planParser,
        IWorkflowProgressStore progressStore,
        IRolePromptLoader rolePromptLoader,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(runtimes);
        ArgumentNullException.ThrowIfNull(planReader);
        ArgumentNullException.ThrowIfNull(planParser);
        ArgumentNullException.ThrowIfNull(progressStore);
        ArgumentNullException.ThrowIfNull(rolePromptLoader);

        var runtimeMap = new Dictionary<AgentProvider, IAgentRuntime>();
        foreach (var runtime in runtimes)
        {
            if (runtime is null)
            {
                throw new ArgumentException("Agent runtimes collection cannot contain null entries.", nameof(runtimes));
            }

            if (!runtimeMap.TryAdd(runtime.Provider, runtime))
            {
                throw new ArgumentException(
                    $"Duplicate agent runtime registered for provider '{runtime.Provider}'.",
                    nameof(runtimes));
            }
        }

        _runtimes = runtimeMap;
        _planReader = planReader;
        _planParser = planParser;
        _progressStore = progressStore;
        _rolePromptLoader = rolePromptLoader;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <inheritdoc />
    public async Task<Result<WorkflowProgressDto>> InitializeAsync(
        InitializeWorkflowRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (string.IsNullOrWhiteSpace(request.ProjectName))
        {
            return Result<WorkflowProgressDto>.Failure("ProjectName is required to initialize a workflow.");
        }

        if (string.IsNullOrWhiteSpace(request.WorkspacePath))
        {
            return Result<WorkflowProgressDto>.Failure("WorkspacePath is required to initialize a workflow.");
        }

        if (string.IsNullOrWhiteSpace(request.BranchName))
        {
            return Result<WorkflowProgressDto>.Failure("BranchName is required to initialize a workflow.");
        }

        if (string.IsNullOrWhiteSpace(request.ProgressRelativePath))
        {
            return Result<WorkflowProgressDto>.Failure("ProgressRelativePath is required to initialize a workflow.");
        }

        if (request.MaxConsecutiveFailures < 1)
        {
            return Result<WorkflowProgressDto>.Failure("MaxConsecutiveFailures must be at least 1.");
        }

        string planMarkdown;
        if (!string.IsNullOrWhiteSpace(request.PlanMarkdownContent))
        {
            planMarkdown = request.PlanMarkdownContent;
        }
        else
        {
            if (string.IsNullOrWhiteSpace(request.PlanRelativePath))
            {
                return Result<WorkflowProgressDto>.Failure(
                    "Either PlanMarkdownContent or PlanRelativePath must be provided.");
            }

            var readResult = await _planReader
                .ReadPlanAsync(request.WorkspacePath, request.PlanRelativePath, cancellationToken)
                .ConfigureAwait(false);
            if (readResult.IsFailure)
            {
                return Result<WorkflowProgressDto>.Failure(readResult.Error);
            }

            planMarkdown = readResult.Value;
        }

        var parseResult = _planParser.Parse(planMarkdown);
        if (parseResult.IsFailure)
        {
            return Result<WorkflowProgressDto>.Failure(parseResult.Error);
        }

        var phases = parseResult.Value;
        var allPhasesCompleted = phases.All(static phase =>
            phase.Status is PlanPhaseStatus.Completed or PlanPhaseStatus.Skipped);

        var now = _timeProvider.GetUtcNow();
        var progress = new WorkflowProgressDto(
            WorkflowId: Guid.NewGuid().ToString("N"),
            ProjectName: request.ProjectName.Trim(),
            WorkspacePath: request.WorkspacePath.Trim(),
            BranchName: request.BranchName.Trim(),
            PreferredProvider: request.PreferredProvider,
            State: allPhasesCompleted ? WorkflowState.Completed : WorkflowState.WaitingApproval,
            IsPlanApproved: false,
            ApprovedBy: null,
            ApprovedAtUtc: null,
            CurrentPhaseNumber: null,
            ConsecutiveFailureCount: 0,
            MaxConsecutiveFailures: request.MaxConsecutiveFailures,
            LastSessionId: null,
            LastRoleExecuted: null,
            LastError: null,
            LastCommitSha: null,
            CreatedAtUtc: now,
            UpdatedAtUtc: now,
            Phases: phases);

        var saveResult = await _progressStore
            .SaveAsync(request.WorkspacePath, request.ProgressRelativePath, progress, cancellationToken)
            .ConfigureAwait(false);
        if (saveResult.IsFailure)
        {
            return Result<WorkflowProgressDto>.Failure(saveResult.Error);
        }

        return Result<WorkflowProgressDto>.Success(progress);
    }

    /// <inheritdoc />
    public Task<Result<WorkflowProgressDto>> GetProgressAsync(
        string workspacePath,
        string progressRelativePath = ".agent/state/progress.json",
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(workspacePath))
        {
            return Task.FromResult(Result<WorkflowProgressDto>.Failure("WorkspacePath is required."));
        }

        if (string.IsNullOrWhiteSpace(progressRelativePath))
        {
            return Task.FromResult(Result<WorkflowProgressDto>.Failure("ProgressRelativePath is required."));
        }

        return _progressStore.LoadAsync(workspacePath, progressRelativePath, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<Result<WorkflowProgressDto>> ApprovePlanAsync(
        ApproveWorkflowPlanRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (string.IsNullOrWhiteSpace(request.WorkspacePath))
        {
            return Result<WorkflowProgressDto>.Failure("WorkspacePath is required.");
        }

        if (string.IsNullOrWhiteSpace(request.ApprovedBy))
        {
            return Result<WorkflowProgressDto>.Failure("ApprovedBy is required to approve a workflow plan.");
        }

        if (string.IsNullOrWhiteSpace(request.ProgressRelativePath))
        {
            return Result<WorkflowProgressDto>.Failure("ProgressRelativePath is required.");
        }

        var loadResult = await _progressStore
            .LoadAsync(request.WorkspacePath, request.ProgressRelativePath, cancellationToken)
            .ConfigureAwait(false);
        if (loadResult.IsFailure)
        {
            return Result<WorkflowProgressDto>.Failure(loadResult.Error);
        }

        var progress = loadResult.Value;
        if (progress.State is not (WorkflowState.WaitingApproval or WorkflowState.Draft))
        {
            return Result<WorkflowProgressDto>.Failure(
                $"Workflow plan cannot be approved while in state '{progress.State}'.");
        }

        var now = _timeProvider.GetUtcNow();
        var nextPhase = progress.Phases.FirstOrDefault(static p =>
            p.Status is PlanPhaseStatus.Pending or PlanPhaseStatus.Failed);

        var updatedProgress = progress with
        {
            IsPlanApproved = true,
            ApprovedBy = request.ApprovedBy.Trim(),
            ApprovedAtUtc = now,
            State = WorkflowState.ExecutingPhase,
            CurrentPhaseNumber = nextPhase?.PhaseNumber,
            LastError = null,
            UpdatedAtUtc = now
        };

        var saveResult = await _progressStore
            .SaveAsync(request.WorkspacePath, request.ProgressRelativePath, updatedProgress, cancellationToken)
            .ConfigureAwait(false);
        if (saveResult.IsFailure)
        {
            return Result<WorkflowProgressDto>.Failure(saveResult.Error);
        }

        return Result<WorkflowProgressDto>.Success(updatedProgress);
    }

    /// <inheritdoc />
    public async Task<Result<WorkflowStepResultDto>> ExecuteNextPhaseAsync(
        ExecuteWorkflowStepRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (string.IsNullOrWhiteSpace(request.WorkspacePath))
        {
            return Result<WorkflowStepResultDto>.Failure("WorkspacePath is required.");
        }

        if (string.IsNullOrWhiteSpace(request.ProgressRelativePath))
        {
            return Result<WorkflowStepResultDto>.Failure("ProgressRelativePath is required.");
        }

        var loadResult = await _progressStore
            .LoadAsync(request.WorkspacePath, request.ProgressRelativePath, cancellationToken)
            .ConfigureAwait(false);
        if (loadResult.IsFailure)
        {
            return Result<WorkflowStepResultDto>.Failure(loadResult.Error);
        }

        var progress = loadResult.Value;
        if (!progress.IsPlanApproved || progress.State is WorkflowState.WaitingApproval or WorkflowState.Draft)
        {
            return Result<WorkflowStepResultDto>.Failure(
                "Workflow plan must be explicitly approved before executing any phase.");
        }

        if (progress.State is WorkflowState.Blocked or WorkflowState.Completed or WorkflowState.Cancelled)
        {
            return Result<WorkflowStepResultDto>.Failure(
                $"Workflow cannot execute phases while in state '{progress.State}'.");
        }

        var effectiveBranch = string.IsNullOrWhiteSpace(request.BranchName)
            ? progress.BranchName
            : request.BranchName.Trim();

        var targetPhaseIndex = FindNextExecutablePhaseIndex(progress.Phases);
        if (targetPhaseIndex < 0)
        {
            var reviewingProgress = progress with
            {
                BranchName = effectiveBranch,
                State = WorkflowState.Reviewing,
                CurrentPhaseNumber = null,
                UpdatedAtUtc = _timeProvider.GetUtcNow()
            };

            var reviewingSave = await _progressStore
                .SaveAsync(request.WorkspacePath, request.ProgressRelativePath, reviewingProgress, cancellationToken)
                .ConfigureAwait(false);
            if (reviewingSave.IsFailure)
            {
                return Result<WorkflowStepResultDto>.Failure(reviewingSave.Error);
            }

            return Result<WorkflowStepResultDto>.Success(new WorkflowStepResultDto(
                Progress: reviewingProgress,
                ExecutedRoleId: AgentRoleIds.Orchestrator,
                ExecutedPhaseNumber: null,
                SessionId: null,
                OutputSummary: "All implementation phases are completed. Workflow is ready for independent review.",
                Succeeded: true,
                ErrorMessage: null));
        }

        if (!_runtimes.TryGetValue(progress.PreferredProvider, out var runtime))
        {
            return Result<WorkflowStepResultDto>.Failure(
                $"No agent runtime is registered for provider '{progress.PreferredProvider}'.");
        }

        var rolePromptResult = await _rolePromptLoader
            .LoadRolePromptAsync(progress.WorkspacePath, AgentRoleIds.Builder, cancellationToken)
            .ConfigureAwait(false);
        if (rolePromptResult.IsFailure)
        {
            return Result<WorkflowStepResultDto>.Failure(rolePromptResult.Error);
        }

        var targetPhase = progress.Phases[targetPhaseIndex];
        var phasePrompt = BuildPhasePrompt(
            rolePromptResult.Value,
            progress.ProjectName,
            effectiveBranch,
            targetPhase);

        var sessionTitle = $"{progress.ProjectName} — Phase {targetPhase.PhaseNumber}: {targetPhase.Title}";
        var execution = await RunIsolatedSessionAsync(
            runtime,
            progress.WorkspacePath,
            sessionTitle,
            phasePrompt,
            cancellationToken).ConfigureAwait(false);

        var updatedPhases = progress.Phases.ToArray();
        var now = _timeProvider.GetUtcNow();

        if (!execution.Succeeded)
        {
            updatedPhases[targetPhaseIndex] = targetPhase with { Status = PlanPhaseStatus.Failed };
            var nextFailures = progress.ConsecutiveFailureCount + 1;
            var circuitBreakerTripped = nextFailures >= progress.MaxConsecutiveFailures;

            var failedProgress = progress with
            {
                BranchName = effectiveBranch,
                State = circuitBreakerTripped ? WorkflowState.Blocked : WorkflowState.ExecutingPhase,
                CurrentPhaseNumber = targetPhase.PhaseNumber,
                ConsecutiveFailureCount = nextFailures,
                LastSessionId = execution.SessionId ?? progress.LastSessionId,
                LastRoleExecuted = AgentRoleIds.Builder,
                LastError = execution.ErrorMessage,
                UpdatedAtUtc = now,
                Phases = updatedPhases
            };

            var failedSave = await _progressStore
                .SaveAsync(request.WorkspacePath, request.ProgressRelativePath, failedProgress, cancellationToken)
                .ConfigureAwait(false);
            if (failedSave.IsFailure)
            {
                return Result<WorkflowStepResultDto>.Failure(failedSave.Error);
            }

            return Result<WorkflowStepResultDto>.Success(new WorkflowStepResultDto(
                Progress: failedProgress,
                ExecutedRoleId: AgentRoleIds.Builder,
                ExecutedPhaseNumber: targetPhase.PhaseNumber,
                SessionId: execution.SessionId,
                OutputSummary: execution.OutputSummary,
                Succeeded: false,
                ErrorMessage: execution.ErrorMessage));
        }

        updatedPhases[targetPhaseIndex] = targetPhase with { Status = PlanPhaseStatus.Completed };
        var allCompleted = updatedPhases.All(static p =>
            p.Status is PlanPhaseStatus.Completed or PlanPhaseStatus.Skipped);
        var nextRemainingPhase = updatedPhases.FirstOrDefault(static p =>
            p.Status is PlanPhaseStatus.Pending or PlanPhaseStatus.Failed);

        var succeededProgress = progress with
        {
            BranchName = effectiveBranch,
            State = allCompleted ? WorkflowState.Reviewing : WorkflowState.ExecutingPhase,
            CurrentPhaseNumber = allCompleted ? null : nextRemainingPhase?.PhaseNumber,
            ConsecutiveFailureCount = 0,
            LastSessionId = execution.SessionId,
            LastRoleExecuted = AgentRoleIds.Builder,
            LastError = null,
            UpdatedAtUtc = now,
            Phases = updatedPhases
        };

        var successSave = await _progressStore
            .SaveAsync(request.WorkspacePath, request.ProgressRelativePath, succeededProgress, cancellationToken)
            .ConfigureAwait(false);
        if (successSave.IsFailure)
        {
            return Result<WorkflowStepResultDto>.Failure(successSave.Error);
        }

        return Result<WorkflowStepResultDto>.Success(new WorkflowStepResultDto(
            Progress: succeededProgress,
            ExecutedRoleId: AgentRoleIds.Builder,
            ExecutedPhaseNumber: targetPhase.PhaseNumber,
            SessionId: execution.SessionId,
            OutputSummary: execution.OutputSummary,
            Succeeded: true,
            ErrorMessage: null));
    }

    /// <inheritdoc />
    public async Task<Result<WorkflowStepResultDto>> RunReviewAsync(
        ExecuteWorkflowStepRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (string.IsNullOrWhiteSpace(request.WorkspacePath))
        {
            return Result<WorkflowStepResultDto>.Failure("WorkspacePath is required.");
        }

        if (string.IsNullOrWhiteSpace(request.ProgressRelativePath))
        {
            return Result<WorkflowStepResultDto>.Failure("ProgressRelativePath is required.");
        }

        var loadResult = await _progressStore
            .LoadAsync(request.WorkspacePath, request.ProgressRelativePath, cancellationToken)
            .ConfigureAwait(false);
        if (loadResult.IsFailure)
        {
            return Result<WorkflowStepResultDto>.Failure(loadResult.Error);
        }

        var progress = loadResult.Value;
        if (!progress.IsPlanApproved || progress.State is WorkflowState.WaitingApproval or WorkflowState.Draft)
        {
            return Result<WorkflowStepResultDto>.Failure(
                "Workflow plan must be explicitly approved before running review.");
        }

        if (progress.State is WorkflowState.Blocked or WorkflowState.Completed or WorkflowState.Cancelled)
        {
            return Result<WorkflowStepResultDto>.Failure(
                $"Workflow cannot run review while in state '{progress.State}'.");
        }

        var hasIncompletePhases = progress.Phases.Any(static p =>
            p.Status is not (PlanPhaseStatus.Completed or PlanPhaseStatus.Skipped));
        if (progress.State != WorkflowState.Reviewing || hasIncompletePhases)
        {
            return Result<WorkflowStepResultDto>.Failure(
                "Independent review requires all plan phases to be completed and workflow state to be 'Reviewing'.");
        }

        if (!_runtimes.TryGetValue(progress.PreferredProvider, out var runtime))
        {
            return Result<WorkflowStepResultDto>.Failure(
                $"No agent runtime is registered for provider '{progress.PreferredProvider}'.");
        }

        var rolePromptResult = await _rolePromptLoader
            .LoadRolePromptAsync(progress.WorkspacePath, AgentRoleIds.Reviewer, cancellationToken)
            .ConfigureAwait(false);
        if (rolePromptResult.IsFailure)
        {
            return Result<WorkflowStepResultDto>.Failure(rolePromptResult.Error);
        }

        var effectiveBranch = string.IsNullOrWhiteSpace(request.BranchName)
            ? progress.BranchName
            : request.BranchName.Trim();

        var reviewPrompt = BuildReviewPrompt(
            rolePromptResult.Value,
            progress.ProjectName,
            effectiveBranch);

        var execution = await RunIsolatedSessionAsync(
            runtime,
            progress.WorkspacePath,
            $"{progress.ProjectName} — Independent Review",
            reviewPrompt,
            cancellationToken).ConfigureAwait(false);

        var reviewRejected = execution.Succeeded && IsReviewRejected(execution.OutputSummary);
        var succeeded = execution.Succeeded && !reviewRejected;
        var errorMessage = !execution.Succeeded
            ? execution.ErrorMessage
            : reviewRejected
                ? "Independent reviewer requested changes (REQUEST_CHANGES)."
                : null;

        var now = _timeProvider.GetUtcNow();
        WorkflowProgressDto updatedProgress;
        if (!succeeded)
        {
            var nextFailures = progress.ConsecutiveFailureCount + 1;
            var circuitBreakerTripped = nextFailures >= progress.MaxConsecutiveFailures;

            updatedProgress = progress with
            {
                BranchName = effectiveBranch,
                State = circuitBreakerTripped ? WorkflowState.Blocked : WorkflowState.Reviewing,
                CurrentPhaseNumber = null,
                ConsecutiveFailureCount = nextFailures,
                LastSessionId = execution.SessionId ?? progress.LastSessionId,
                LastRoleExecuted = AgentRoleIds.Reviewer,
                LastError = errorMessage,
                UpdatedAtUtc = now
            };
        }
        else
        {
            updatedProgress = progress with
            {
                BranchName = effectiveBranch,
                State = WorkflowState.Completed,
                CurrentPhaseNumber = null,
                ConsecutiveFailureCount = 0,
                LastSessionId = execution.SessionId,
                LastRoleExecuted = AgentRoleIds.Reviewer,
                LastError = null,
                UpdatedAtUtc = now
            };
        }

        var saveResult = await _progressStore
            .SaveAsync(request.WorkspacePath, request.ProgressRelativePath, updatedProgress, cancellationToken)
            .ConfigureAwait(false);
        if (saveResult.IsFailure)
        {
            return Result<WorkflowStepResultDto>.Failure(saveResult.Error);
        }

        return Result<WorkflowStepResultDto>.Success(new WorkflowStepResultDto(
            Progress: updatedProgress,
            ExecutedRoleId: AgentRoleIds.Reviewer,
            ExecutedPhaseNumber: null,
            SessionId: execution.SessionId,
            OutputSummary: execution.OutputSummary,
            Succeeded: succeeded,
            ErrorMessage: errorMessage));
    }

    /// <inheritdoc />
    public async Task<Result<WorkflowStepResultDto>> DispatchRoleAsync(
        DispatchCustomRoleRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (string.IsNullOrWhiteSpace(request.WorkspacePath))
        {
            return Result<WorkflowStepResultDto>.Failure("WorkspacePath is required.");
        }

        if (!IsValidRoleId(request.RoleId))
        {
            return Result<WorkflowStepResultDto>.Failure(
                $"Invalid role identifier '{request.RoleId}'. Role identifiers must contain only ASCII letters, digits, hyphens, and underscores.");
        }

        if (string.IsNullOrWhiteSpace(request.TaskPrompt))
        {
            return Result<WorkflowStepResultDto>.Failure("TaskPrompt is required to dispatch a role.");
        }

        if (!_runtimes.TryGetValue(request.PreferredProvider, out var runtime))
        {
            return Result<WorkflowStepResultDto>.Failure(
                $"No agent runtime is registered for provider '{request.PreferredProvider}'.");
        }

        var rolePromptResult = await _rolePromptLoader
            .LoadRolePromptAsync(request.WorkspacePath, request.RoleId, cancellationToken)
            .ConfigureAwait(false);
        if (rolePromptResult.IsFailure)
        {
            return Result<WorkflowStepResultDto>.Failure(rolePromptResult.Error);
        }

        var composedPrompt = BuildCustomRolePrompt(rolePromptResult.Value, request.TaskPrompt);
        var execution = await RunIsolatedSessionAsync(
            runtime,
            request.WorkspacePath.Trim(),
            $"Role Dispatch — {request.RoleId}",
            composedPrompt,
            cancellationToken).ConfigureAwait(false);

        WorkflowProgressDto? updatedProgress = null;
        if (!string.IsNullOrWhiteSpace(request.ProgressRelativePath))
        {
            var loadResult = await _progressStore
                .LoadAsync(request.WorkspacePath, request.ProgressRelativePath, cancellationToken)
                .ConfigureAwait(false);
            if (loadResult.IsSuccess)
            {
                updatedProgress = loadResult.Value with
                {
                    LastSessionId = execution.SessionId ?? loadResult.Value.LastSessionId,
                    LastRoleExecuted = request.RoleId,
                    LastError = execution.Succeeded ? null : execution.ErrorMessage,
                    UpdatedAtUtc = _timeProvider.GetUtcNow()
                };

                var saveResult = await _progressStore
                    .SaveAsync(request.WorkspacePath, request.ProgressRelativePath, updatedProgress, cancellationToken)
                    .ConfigureAwait(false);
                if (saveResult.IsFailure)
                {
                    return Result<WorkflowStepResultDto>.Failure(saveResult.Error);
                }
            }
        }

        return Result<WorkflowStepResultDto>.Success(new WorkflowStepResultDto(
            Progress: updatedProgress,
            ExecutedRoleId: request.RoleId,
            ExecutedPhaseNumber: null,
            SessionId: execution.SessionId,
            OutputSummary: execution.OutputSummary,
            Succeeded: execution.Succeeded,
            ErrorMessage: execution.ErrorMessage));
    }

    private static int FindNextExecutablePhaseIndex(IReadOnlyList<PlanPhaseDto> phases)
    {
        for (var i = 0; i < phases.Count; i++)
        {
            if (phases[i].Status is PlanPhaseStatus.Pending or PlanPhaseStatus.Failed)
            {
                return i;
            }
        }

        return -1;
    }

    private static bool IsValidRoleId(string? roleId)
    {
        if (string.IsNullOrWhiteSpace(roleId))
        {
            return false;
        }

        foreach (var ch in roleId)
        {
            if (!char.IsAsciiLetterOrDigit(ch) && ch is not ('-' or '_'))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsReviewRejected(string outputSummary)
    {
        if (string.IsNullOrWhiteSpace(outputSummary))
        {
            return false;
        }

        if (RequestChangesVerdictRegex().IsMatch(outputSummary))
        {
            return true;
        }

        return outputSummary.Contains("REQUEST_CHANGES", StringComparison.OrdinalIgnoreCase) &&
               !outputSummary.Contains("APPROVE", StringComparison.OrdinalIgnoreCase);
    }

    private static string BuildPhasePrompt(
        string builderRolePrompt,
        string projectName,
        string branchName,
        PlanPhaseDto phase)
    {
        var sb = new StringBuilder();
        sb.AppendLine(builderRolePrompt.Trim());
        sb.AppendLine();
        sb.AppendLine("---");
        sb.AppendLine("## Scoped Phase Assignment");
        sb.AppendLine($"- Project: {projectName}");
        sb.AppendLine($"- Branch: {branchName}");
        sb.AppendLine($"- Phase: Phase {phase.PhaseNumber} — {phase.Title}");
        sb.AppendLine();
        sb.AppendLine("### Deliverables");
        if (phase.Deliverables.Count == 0)
        {
            sb.AppendLine("- Complete the deliverables defined for this phase.");
        }
        else
        {
            foreach (var deliverable in phase.Deliverables)
            {
                sb.AppendLine($"- {deliverable}");
            }
        }

        sb.AppendLine();
        sb.AppendLine("### Required Tests");
        if (phase.RequiredTests.Count == 0)
        {
            sb.AppendLine("- Run and verify the full build and automated test suite.");
        }
        else
        {
            foreach (var test in phase.RequiredTests)
            {
                sb.AppendLine($"- {test}");
            }
        }

        sb.AppendLine();
        sb.AppendLine("Scope constraint: Implement ONLY this assigned phase in a clean session. Do not implement deliverables from other phases.");
        return sb.ToString();
    }

    private static string BuildReviewPrompt(
        string reviewerRolePrompt,
        string projectName,
        string branchName)
    {
        var sb = new StringBuilder();
        sb.AppendLine(reviewerRolePrompt.Trim());
        sb.AppendLine();
        sb.AppendLine("---");
        sb.AppendLine("## Independent Clean-Context Audit");
        sb.AppendLine($"- Project: {projectName}");
        sb.AppendLine($"- Branch: {branchName}");
        sb.AppendLine("- Required audit inputs:");
        sb.AppendLine("  - .agent/rules/architecture.md");
        sb.AppendLine("  - docs/PLAN.md");
        sb.AppendLine("  - git diff main..HEAD");
        sb.AppendLine();
        sb.AppendLine("Audit strictly in read-only mode without relying on prior Builder conversation history, and emit a clear APPROVE or REQUEST_CHANGES verdict.");
        return sb.ToString();
    }

    private static string BuildCustomRolePrompt(string rolePrompt, string taskPrompt)
    {
        var sb = new StringBuilder();
        sb.AppendLine(rolePrompt.Trim());
        sb.AppendLine();
        sb.AppendLine("---");
        sb.AppendLine("## Assigned Task");
        sb.AppendLine(taskPrompt.Trim());
        return sb.ToString();
    }

    private static async Task<IsolatedSessionExecution> RunIsolatedSessionAsync(
        IAgentRuntime runtime,
        string workspacePath,
        string sessionTitle,
        string prompt,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        string? sessionId = null;
        var outputBuilder = new StringBuilder();

        try
        {
            var startResult = await runtime.StartSessionAsync(
                new CreateSessionRequest(
                    NodeId: OrchestratorNodeId,
                    Provider: runtime.Provider,
                    WorkingDirectory: workspacePath,
                    Title: sessionTitle),
                cancellationToken).ConfigureAwait(false);

            cancellationToken.ThrowIfCancellationRequested();

            if (startResult.IsFailure)
            {
                return new IsolatedSessionExecution(
                    Succeeded: false,
                    SessionId: null,
                    OutputSummary: string.Empty,
                    ErrorMessage: startResult.Error);
            }

            sessionId = startResult.Value.SessionId;

            var sendResult = await runtime.SendPromptAsync(
                new SendPromptRequest(sessionId, prompt),
                cancellationToken).ConfigureAwait(false);

            cancellationToken.ThrowIfCancellationRequested();

            if (sendResult.IsFailure)
            {
                return new IsolatedSessionExecution(
                    Succeeded: false,
                    SessionId: sessionId,
                    OutputSummary: string.Empty,
                    ErrorMessage: sendResult.Error);
            }

            var turnCompleted = false;
            string? streamError = null;

            await foreach (var agentEvent in runtime.ReadEventsAsync(sessionId, cancellationToken).ConfigureAwait(false))
            {
                cancellationToken.ThrowIfCancellationRequested();

                switch (agentEvent.Kind)
                {
                    case AgentEventKind.TextDelta:
                        outputBuilder.Append(agentEvent.Content);
                        break;

                    case AgentEventKind.Error:
                        streamError = string.IsNullOrWhiteSpace(agentEvent.Content)
                            ? "Agent runtime emitted an unspecified error event."
                            : agentEvent.Content.Trim();
                        break;

                    case AgentEventKind.TurnCompleted:
                        turnCompleted = true;
                        break;
                }

                if (streamError is not null || turnCompleted)
                {
                    break;
                }
            }

            cancellationToken.ThrowIfCancellationRequested();

            var outputSummary = outputBuilder.ToString().Trim();
            if (streamError is not null)
            {
                return new IsolatedSessionExecution(
                    Succeeded: false,
                    SessionId: sessionId,
                    OutputSummary: outputSummary,
                    ErrorMessage: streamError);
            }

            if (!turnCompleted)
            {
                return new IsolatedSessionExecution(
                    Succeeded: false,
                    SessionId: sessionId,
                    OutputSummary: outputSummary,
                    ErrorMessage: "Agent session stream ended without a TurnCompleted event.");
            }

            return new IsolatedSessionExecution(
                Succeeded: true,
                SessionId: sessionId,
                OutputSummary: outputSummary,
                ErrorMessage: null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            cancellationToken.ThrowIfCancellationRequested();

            return new IsolatedSessionExecution(
                Succeeded: false,
                SessionId: sessionId,
                OutputSummary: outputBuilder.ToString().Trim(),
                ErrorMessage: ex.Message);
        }
    }

    [GeneratedRegex(@"^\s*(?:#{1,6}\s*)?(?:\*\*|__)?(?:Veredicto|Verdict)(?:\*\*|__)?\s*:\s*(?:\*\*|__)?REQUEST_CHANGES\b", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex RequestChangesVerdictRegex();

    private sealed record IsolatedSessionExecution(
        bool Succeeded,
        string? SessionId,
        string OutputSummary,
        string? ErrorMessage);
}
