using RafeStation.Contracts.Orchestration;
using RafeStation.Core.Common;

namespace RafeStation.Core.Abstractions;

/// <summary>
/// Deterministic, zero-token workflow orchestration engine coordinating plan parsing, human approval gates,
/// isolated phase execution, circuit breaker protection, independent review, and custom role dispatch.
/// </summary>
public interface IWorkflowOrchestrator
{
    /// <summary>
    /// Initializes a workflow by reading and parsing the project plan and persisting initial progress state.
    /// </summary>
    /// <param name="request">Initialization parameters including workspace, branch, and plan source.</param>
    /// <param name="cancellationToken">Token used to cancel the operation.</param>
    /// <returns>A result containing the newly persisted <see cref="WorkflowProgressDto"/>.</returns>
    Task<Result<WorkflowProgressDto>> InitializeAsync(
        InitializeWorkflowRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Loads the current persisted progress snapshot for a workflow.
    /// </summary>
    /// <param name="workspacePath">Root filesystem path of the project workspace.</param>
    /// <param name="progressRelativePath">Workspace-relative path to the progress file.</param>
    /// <param name="cancellationToken">Token used to cancel the operation.</param>
    /// <returns>A result containing the persisted <see cref="WorkflowProgressDto"/>.</returns>
    Task<Result<WorkflowProgressDto>> GetProgressAsync(
        string workspacePath,
        string progressRelativePath = ".agent/state/progress.json",
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Records explicit human approval of the plan and transitions the workflow into phase execution.
    /// </summary>
    /// <param name="request">Plan approval request containing approver identity and workspace.</param>
    /// <param name="cancellationToken">Token used to cancel the operation.</param>
    /// <returns>A result containing the updated <see cref="WorkflowProgressDto"/>.</returns>
    Task<Result<WorkflowProgressDto>> ApprovePlanAsync(
        ApproveWorkflowPlanRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Executes the next pending or failed phase in a clean, isolated <see cref="IAgentRuntime"/> session.
    /// </summary>
    /// <param name="request">Step execution parameters identifying workspace, progress path, and optional branch.</param>
    /// <param name="cancellationToken">Token used to cancel the phase execution.</param>
    /// <returns>A result containing the step outcome and updated workflow progress.</returns>
    Task<Result<WorkflowStepResultDto>> ExecuteNextPhaseAsync(
        ExecuteWorkflowStepRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Executes the independent read-only review role in a clean session once all implementation phases are complete.
    /// </summary>
    /// <param name="request">Review execution parameters identifying workspace, progress path, and optional branch.</param>
    /// <param name="cancellationToken">Token used to cancel the review execution.</param>
    /// <returns>A result containing the review outcome and updated workflow progress.</returns>
    Task<Result<WorkflowStepResultDto>> RunReviewAsync(
        ExecuteWorkflowStepRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Dispatches any registered custom role prompt (such as <c>05-improver</c>) in a clean agent session.
    /// </summary>
    /// <param name="request">Custom role dispatch parameters.</param>
    /// <param name="cancellationToken">Token used to cancel the role execution.</param>
    /// <returns>A result containing the role execution outcome.</returns>
    Task<Result<WorkflowStepResultDto>> DispatchRoleAsync(
        DispatchCustomRoleRequest request,
        CancellationToken cancellationToken = default);
}
