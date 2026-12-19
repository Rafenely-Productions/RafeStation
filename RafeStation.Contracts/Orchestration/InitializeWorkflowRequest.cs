using RafeStation.Contracts.Sessions;

namespace RafeStation.Contracts.Orchestration;

/// <summary>
/// Request payload to initialize a deterministic workflow from a project's Markdown plan.
/// </summary>
/// <param name="ProjectName">Name of the target project.</param>
/// <param name="WorkspacePath">Root filesystem path of the target project workspace.</param>
/// <param name="BranchName">Git working branch designated for implementation.</param>
/// <param name="PlanMarkdownContent">Optional inline Markdown plan content; when omitted, the plan is read from <paramref name="PlanRelativePath"/>.</param>
/// <param name="PlanRelativePath">Workspace-relative path to the plan Markdown file. Defaults to <c>docs/PLAN.md</c>.</param>
/// <param name="ProgressRelativePath">Workspace-relative path where workflow state is persisted. Defaults to <c>.agent/state/progress.json</c>.</param>
/// <param name="PreferredProvider">Agent runtime provider to dispatch for workflow steps. Defaults to <see cref="AgentProvider.Antigravity"/>.</param>
/// <param name="MaxConsecutiveFailures">Circuit breaker threshold for consecutive failures before blocking. Defaults to <c>2</c>.</param>
public sealed record InitializeWorkflowRequest(
    string ProjectName,
    string WorkspacePath,
    string BranchName,
    string? PlanMarkdownContent = null,
    string PlanRelativePath = "docs/PLAN.md",
    string ProgressRelativePath = ".agent/state/progress.json",
    AgentProvider PreferredProvider = AgentProvider.Antigravity,
    int MaxConsecutiveFailures = 2);
