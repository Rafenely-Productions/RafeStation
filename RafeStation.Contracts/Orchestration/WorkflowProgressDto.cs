using RafeStation.Contracts.Sessions;

namespace RafeStation.Contracts.Orchestration;

/// <summary>
/// Persistent deterministic progress snapshot for a plan-driven agent workflow.
/// </summary>
/// <param name="WorkflowId">Unique identifier of the workflow instance.</param>
/// <param name="ProjectName">Name of the target project being orchestrated.</param>
/// <param name="WorkspacePath">Root filesystem path of the project workspace.</param>
/// <param name="BranchName">Git working branch associated with the workflow.</param>
/// <param name="PreferredProvider">Agent runtime provider used to execute workflow roles.</param>
/// <param name="State">Current lifecycle state of the workflow.</param>
/// <param name="IsPlanApproved">Indicates whether a human has explicitly approved the plan for execution.</param>
/// <param name="ApprovedBy">Optional identity of the human approver.</param>
/// <param name="ApprovedAtUtc">Optional UTC timestamp when the plan was approved.</param>
/// <param name="CurrentPhaseNumber">Optional ordinal number of the active or next target phase.</param>
/// <param name="ConsecutiveFailureCount">Count of consecutive step failures tracked by the circuit breaker.</param>
/// <param name="MaxConsecutiveFailures">Maximum consecutive failures allowed before transitioning to <see cref="WorkflowState.Blocked"/>.</param>
/// <param name="LastSessionId">Optional identifier of the most recent agent session dispatched.</param>
/// <param name="LastRoleExecuted">Optional role identifier of the most recently dispatched agent role.</param>
/// <param name="LastError">Optional error summary from the most recent failure.</param>
/// <param name="LastCommitSha">Optional Git commit SHA recorded at the last green checkpoint.</param>
/// <param name="CreatedAtUtc">UTC timestamp when the workflow was initialized.</param>
/// <param name="UpdatedAtUtc">UTC timestamp when the workflow snapshot was last updated.</param>
/// <param name="Phases">Ordered list of phases parsed from the project plan.</param>
public sealed record WorkflowProgressDto(
    string WorkflowId,
    string ProjectName,
    string WorkspacePath,
    string BranchName,
    AgentProvider PreferredProvider,
    WorkflowState State,
    bool IsPlanApproved,
    string? ApprovedBy,
    DateTimeOffset? ApprovedAtUtc,
    int? CurrentPhaseNumber,
    int ConsecutiveFailureCount,
    int MaxConsecutiveFailures,
    string? LastSessionId,
    string? LastRoleExecuted,
    string? LastError,
    string? LastCommitSha,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    IReadOnlyList<PlanPhaseDto> Phases);
