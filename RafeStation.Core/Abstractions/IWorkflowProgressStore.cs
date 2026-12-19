using RafeStation.Contracts.Orchestration;
using RafeStation.Core.Common;

namespace RafeStation.Core.Abstractions;

/// <summary>
/// Persistence port for reading and atomically storing workflow state snapshots (<c>progress.json</c>).
/// </summary>
public interface IWorkflowProgressStore
{
    /// <summary>
    /// Loads a persisted <see cref="WorkflowProgressDto"/> snapshot from the target workspace.
    /// </summary>
    /// <param name="workspacePath">Root filesystem path of the project workspace.</param>
    /// <param name="progressRelativePath">Workspace-relative path to the progress file.</param>
    /// <param name="cancellationToken">Token used to cancel the read operation.</param>
    /// <returns>A result containing the deserialized progress snapshot on success.</returns>
    Task<Result<WorkflowProgressDto>> LoadAsync(
        string workspacePath,
        string progressRelativePath,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Persists a <see cref="WorkflowProgressDto"/> snapshot to the target workspace.
    /// </summary>
    /// <param name="workspacePath">Root filesystem path of the project workspace.</param>
    /// <param name="progressRelativePath">Workspace-relative path to the progress file.</param>
    /// <param name="progress">Workflow progress snapshot to persist.</param>
    /// <param name="cancellationToken">Token used to cancel the write operation.</param>
    /// <returns>A result indicating whether persistence succeeded.</returns>
    Task<Result> SaveAsync(
        string workspacePath,
        string progressRelativePath,
        WorkflowProgressDto progress,
        CancellationToken cancellationToken = default);
}
