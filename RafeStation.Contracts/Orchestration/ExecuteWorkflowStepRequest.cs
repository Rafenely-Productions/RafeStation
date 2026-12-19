namespace RafeStation.Contracts.Orchestration;

/// <summary>
/// Request payload to execute the next workflow phase or run the independent review step.
/// </summary>
/// <param name="WorkspacePath">Root filesystem path of the project workspace.</param>
/// <param name="ProgressRelativePath">Workspace-relative path of the workflow progress file. Defaults to <c>.agent/state/progress.json</c>.</param>
/// <param name="BranchName">Optional Git branch override applied to the workflow execution context.</param>
public sealed record ExecuteWorkflowStepRequest(
    string WorkspacePath,
    string ProgressRelativePath = ".agent/state/progress.json",
    string? BranchName = null);
