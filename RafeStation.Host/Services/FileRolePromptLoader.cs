using System.Text;
using Microsoft.Extensions.Options;
using RafeStation.Core.Abstractions;
using RafeStation.Core.Common;
using HostOptions = RafeStation.Host.Configuration.HostOptions;

namespace RafeStation.Host.Services;

/// <summary>
/// Filesystem implementation of <see cref="IRolePromptLoader"/> that resolves role prompts first
/// from <c>&lt;workspace&gt;/.agent/roles/&lt;roleId&gt;.md</c> and falls back to
/// <c>&lt;BlueprintsPath&gt;/roles/&lt;roleId&gt;.md</c> when configured.
/// </summary>
public sealed class FileRolePromptLoader : IRolePromptLoader
{
    private readonly IOptions<HostOptions> _hostOptions;

    /// <summary>
    /// Initializes a new instance of the <see cref="FileRolePromptLoader"/> class.
    /// </summary>
    /// <param name="hostOptions">Host configuration supplying the optional <see cref="HostOptions.BlueprintsPath"/> fallback.</param>
    public FileRolePromptLoader(IOptions<HostOptions> hostOptions)
    {
        ArgumentNullException.ThrowIfNull(hostOptions);
        _hostOptions = hostOptions;
    }

    /// <inheritdoc />
    public async Task<Result<string>> LoadRolePromptAsync(
        string workspacePath,
        string roleId,
        CancellationToken cancellationToken = default)
    {
        var roleIdResult = WorkspacePathGuard.ValidateRoleId(roleId);
        if (roleIdResult.IsFailure)
        {
            return Result<string>.Failure(roleIdResult.Error);
        }

        var safeRoleId = roleIdResult.Value;
        var workspaceRoleRelativePath = Path.Combine(".agent", "roles", $"{safeRoleId}.md");
        var localPathResult = WorkspacePathGuard.ResolveSafeRelativePath(workspacePath, workspaceRoleRelativePath);
        if (localPathResult.IsFailure)
        {
            return Result<string>.Failure(localPathResult.Error);
        }

        if (File.Exists(localPathResult.Value))
        {
            return await ReadRoleFileAsync(localPathResult.Value, safeRoleId, cancellationToken)
                .ConfigureAwait(false);
        }

        var blueprintsPath = _hostOptions.Value.BlueprintsPath;
        if (!string.IsNullOrWhiteSpace(blueprintsPath))
        {
            var blueprintRoleRelativePath = Path.Combine("roles", $"{safeRoleId}.md");
            var fallbackPathResult = WorkspacePathGuard.ResolveSafeRelativePath(
                blueprintsPath,
                blueprintRoleRelativePath);
            if (fallbackPathResult.IsFailure)
            {
                return Result<string>.Failure(fallbackPathResult.Error);
            }

            if (File.Exists(fallbackPathResult.Value))
            {
                return await ReadRoleFileAsync(fallbackPathResult.Value, safeRoleId, cancellationToken)
                    .ConfigureAwait(false);
            }
        }

        return Result<string>.Failure(
            $"Role prompt '{safeRoleId}.md' was not found in workspace '.agent/roles' or configured BlueprintsPath.");
    }

    private static async Task<Result<string>> ReadRoleFileAsync(
        string fullPath,
        string roleId,
        CancellationToken cancellationToken)
    {
        try
        {
            var content = await File.ReadAllTextAsync(fullPath, Encoding.UTF8, cancellationToken)
                .ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(content))
            {
                return Result<string>.Failure($"Role prompt '{roleId}.md' is empty.");
            }

            return Result<string>.Success(content);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Result<string>.Failure($"Failed to read role prompt '{roleId}.md': {ex.Message}");
        }
    }
}
