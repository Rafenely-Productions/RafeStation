using RafeStation.Core.Common;

namespace RafeStation.Core.Abstractions;

/// <summary>
/// Port for resolving Markdown role prompt templates (such as <c>03-builder</c>, <c>04-reviewer</c>,
/// or custom extensible roles) from a workspace or fallback blueprints directory.
/// </summary>
public interface IRolePromptLoader
{
    /// <summary>
    /// Loads the prompt template text for the specified role identifier.
    /// </summary>
    /// <param name="workspacePath">Root filesystem path of the project workspace.</param>
    /// <param name="roleId">Safe role identifier corresponding to <c>&lt;roleId&gt;.md</c>.</param>
    /// <param name="cancellationToken">Token used to cancel the read operation.</param>
    /// <returns>A result containing the role prompt Markdown text on success.</returns>
    Task<Result<string>> LoadRolePromptAsync(
        string workspacePath,
        string roleId,
        CancellationToken cancellationToken = default);
}
