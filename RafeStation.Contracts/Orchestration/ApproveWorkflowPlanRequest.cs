namespace RafeStation.Contracts.Orchestration;

/// <summary>
/// Request payload recording explicit human approval of a workflow plan before code execution begins.
/// </summary>
/// <param name="WorkspacePath">Root filesystem path of the project workspace.</param>
/// <param name="ApprovedBy">Name or identifier of the human approving the plan.</param>
/// <param name="ProgressRelativePath">Workspace-relative path of the workflow progress file. Defaults to <c>.agent/state/progress.json</c>.</param>
public sealed record ApproveWorkflowPlanRequest(
    string WorkspacePath,
    string ApprovedBy,
    string ProgressRelativePath = ".agent/state/progress.json");
