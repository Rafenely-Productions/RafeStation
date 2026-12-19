namespace RafeStation.Contracts.Orchestration;

/// <summary>
/// Represents the lifecycle state of a deterministic plan-driven workflow.
/// </summary>
public enum WorkflowState
{
    /// <summary>
    /// Initial draft state before the plan is ready for approval.
    /// </summary>
    Draft = 0,

    /// <summary>
    /// Plan has been parsed and persisted, awaiting explicit human approval before any code execution.
    /// </summary>
    WaitingApproval = 1,

    /// <summary>
    /// Plan is approved and phases are being executed sequentially.
    /// </summary>
    ExecutingPhase = 2,

    /// <summary>
    /// All implementation phases have completed and the workflow is ready for independent review.
    /// </summary>
    Reviewing = 3,

    /// <summary>
    /// Implementation phases and independent review have completed successfully.
    /// </summary>
    Completed = 4,

    /// <summary>
    /// Execution is halted by the circuit breaker after reaching the maximum consecutive failure limit.
    /// </summary>
    Blocked = 5,

    /// <summary>
    /// Workflow execution has been explicitly cancelled.
    /// </summary>
    Cancelled = 6
}
