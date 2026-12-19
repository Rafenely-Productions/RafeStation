using RafeStation.Contracts.Sessions;

namespace RafeStation.Contracts.Orchestration;

/// <summary>
/// Request payload to dispatch any registered role prompt (for example <c>05-improver</c>)
/// in a clean, isolated agent session.
/// </summary>
/// <param name="WorkspacePath">Root filesystem path of the project workspace.</param>
/// <param name="RoleId">Safe role identifier corresponding to <c>.agent/roles/&lt;roleId&gt;.md</c>.</param>
/// <param name="TaskPrompt">Task-specific instruction delivered alongside the role prompt.</param>
/// <param name="PreferredProvider">Agent runtime provider to execute the role session.</param>
/// <param name="ProgressRelativePath">Optional workspace-relative progress file path to stamp with the latest role execution metadata.</param>
public sealed record DispatchCustomRoleRequest(
    string WorkspacePath,
    string RoleId,
    string TaskPrompt,
    AgentProvider PreferredProvider = AgentProvider.Antigravity,
    string? ProgressRelativePath = null);
