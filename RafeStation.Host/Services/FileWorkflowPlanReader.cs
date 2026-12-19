using System.Text;
using RafeStation.Core.Abstractions;
using RafeStation.Core.Common;

namespace RafeStation.Host.Services;

/// <summary>
/// Filesystem implementation of <see cref="IWorkflowPlanReader"/> that safely reads <c>PLAN.md</c>
/// documents inside a workspace boundary.
/// </summary>
public sealed class FileWorkflowPlanReader : IWorkflowPlanReader
{
    /// <inheritdoc />
    public async Task<Result<string>> ReadPlanAsync(
        string workspacePath,
        string planRelativePath,
        CancellationToken cancellationToken = default)
    {
        var resolvedPathResult = WorkspacePathGuard.ResolveSafeRelativePath(workspacePath, planRelativePath);
        if (resolvedPathResult.IsFailure)
        {
            return Result<string>.Failure(resolvedPathResult.Error);
        }

        var fullPath = resolvedPathResult.Value;
        if (!File.Exists(fullPath))
        {
            return Result<string>.Failure(
                $"Plan file '{planRelativePath}' was not found in workspace '{workspacePath}'.");
        }

        try
        {
            var content = await File.ReadAllTextAsync(fullPath, Encoding.UTF8, cancellationToken)
                .ConfigureAwait(false);
            return Result<string>.Success(content);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Result<string>.Failure($"Failed to read plan file '{planRelativePath}': {ex.Message}");
        }
    }
}
