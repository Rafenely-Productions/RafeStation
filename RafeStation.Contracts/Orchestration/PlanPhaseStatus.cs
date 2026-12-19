namespace RafeStation.Contracts.Orchestration;

/// <summary>
/// Represents the execution status of an individual phase within a workflow plan.
/// </summary>
public enum PlanPhaseStatus
{
    /// <summary>
    /// The phase has not been executed yet.
    /// </summary>
    Pending = 0,

    /// <summary>
    /// The phase is currently being executed by an agent session.
    /// </summary>
    InProgress = 1,

    /// <summary>
    /// The phase completed successfully.
    /// </summary>
    Completed = 2,

    /// <summary>
    /// The most recent execution attempt for this phase failed.
    /// </summary>
    Failed = 3,

    /// <summary>
    /// The phase was intentionally skipped.
    /// </summary>
    Skipped = 4
}
