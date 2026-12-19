namespace RafeStation.Contracts.Orchestration;

/// <summary>
/// Outcome snapshot returned after executing a workflow phase, independent review, or custom role dispatch.
/// </summary>
/// <param name="Progress">Updated workflow progress snapshot when associated with a persisted workflow; otherwise <see langword="null"/>.</param>
/// <param name="ExecutedRoleId">Role identifier executed for this step.</param>
/// <param name="ExecutedPhaseNumber">Optional 1-based phase number executed; <see langword="null"/> for review or custom role steps.</param>
/// <param name="SessionId">Optional agent session identifier created for this step.</param>
/// <param name="OutputSummary">Aggregated assistant text output produced during the session.</param>
/// <param name="Succeeded">Indicates whether the executed step completed without errors.</param>
/// <param name="ErrorMessage">Optional error description when <paramref name="Succeeded"/> is <see langword="false"/>.</param>
public sealed record WorkflowStepResultDto(
    WorkflowProgressDto? Progress,
    string ExecutedRoleId,
    int? ExecutedPhaseNumber,
    string? SessionId,
    string OutputSummary,
    bool Succeeded,
    string? ErrorMessage = null);
