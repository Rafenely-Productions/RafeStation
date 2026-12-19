using RafeStation.Core.Common;

namespace RafeStation.Core.Abstractions;

/// <summary>
/// Read-only port for loading Markdown implementation plan documents from a project workspace.
/// </summary>
public interface IWorkflowPlanReader
{
    /// <summary>
    /// Reads the raw Markdown plan content from a workspace-relative file path.
    /// </summary>
    /// <param name="workspacePath">Root filesystem path of the project workspace.</param>
    /// <param name="planRelativePath">Workspace-relative path to the plan Markdown file.</param>
    /// <param name="cancellationToken">Token used to cancel the read operation.</param>
    /// <returns>A result containing the raw plan Markdown text on success.</returns>
    Task<Result<string>> ReadPlanAsync(
        string workspacePath,
        string planRelativePath,
        CancellationToken cancellationToken = default);
}
