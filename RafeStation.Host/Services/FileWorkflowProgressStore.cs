using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using RafeStation.Contracts.Orchestration;
using RafeStation.Core.Abstractions;
using RafeStation.Core.Common;

namespace RafeStation.Host.Services;

/// <summary>
/// Thread-safe, atomic filesystem implementation of <see cref="IWorkflowProgressStore"/>
/// persisting <see cref="WorkflowProgressDto"/> snapshots as indented JSON.
/// </summary>
public sealed class FileWorkflowProgressStore : IWorkflowProgressStore
{
    private static readonly UTF8Encoding Utf8WithoutBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly ConcurrentDictionary<string, SemaphoreSlim> _pathLocks = new(
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    /// <inheritdoc />
    public async Task<Result<WorkflowProgressDto>> LoadAsync(
        string workspacePath,
        string progressRelativePath,
        CancellationToken cancellationToken = default)
    {
        var resolvedPathResult = WorkspacePathGuard.ResolveSafeRelativePath(workspacePath, progressRelativePath);
        if (resolvedPathResult.IsFailure)
        {
            return Result<WorkflowProgressDto>.Failure(resolvedPathResult.Error);
        }

        var fullPath = resolvedPathResult.Value;
        var pathLock = GetPathLock(fullPath);

        await pathLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!File.Exists(fullPath))
            {
                return Result<WorkflowProgressDto>.Failure(
                    $"Workflow progress file '{progressRelativePath}' was not found in workspace '{workspacePath}'.");
            }

            var json = await File.ReadAllTextAsync(fullPath, Encoding.UTF8, cancellationToken)
                .ConfigureAwait(false);

            var progress = JsonSerializer.Deserialize<WorkflowProgressDto>(json, JsonOptions);
            if (progress is null)
            {
                return Result<WorkflowProgressDto>.Failure(
                    $"Workflow progress file '{progressRelativePath}' did not contain a valid JSON object.");
            }

            return Result<WorkflowProgressDto>.Success(progress);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return Result<WorkflowProgressDto>.Failure(
                $"Failed to load workflow progress file '{progressRelativePath}': {ex.Message}");
        }
        finally
        {
            pathLock.Release();
        }
    }

    /// <inheritdoc />
    public async Task<Result> SaveAsync(
        string workspacePath,
        string progressRelativePath,
        WorkflowProgressDto progress,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(progress);

        var resolvedPathResult = WorkspacePathGuard.ResolveSafeRelativePath(workspacePath, progressRelativePath);
        if (resolvedPathResult.IsFailure)
        {
            return Result.Failure(resolvedPathResult.Error);
        }

        var fullPath = resolvedPathResult.Value;
        var pathLock = GetPathLock(fullPath);

        await pathLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        string? tempPath = null;
        try
        {
            var directory = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var json = JsonSerializer.Serialize(progress, JsonOptions);
            var targetDirectory = directory ?? Path.GetTempPath();
            tempPath = Path.Combine(targetDirectory, $".{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.tmp");

            await File.WriteAllTextAsync(tempPath, json, Utf8WithoutBom, cancellationToken)
                .ConfigureAwait(false);

            File.Move(tempPath, fullPath, overwrite: true);
            tempPath = null;

            return Result.Success();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            TryDeleteTempFile(tempPath);
            throw;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            TryDeleteTempFile(tempPath);
            return Result.Failure(
                $"Failed to persist workflow progress file '{progressRelativePath}': {ex.Message}");
        }
        finally
        {
            pathLock.Release();
        }
    }

    private SemaphoreSlim GetPathLock(string normalizedFullPath) =>
        _pathLocks.GetOrAdd(normalizedFullPath, static _ => new SemaphoreSlim(1, 1));

    private static void TryDeleteTempFile(string? tempPath)
    {
        if (string.IsNullOrEmpty(tempPath))
        {
            return;
        }

        try
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }
        catch (IOException)
        {
            // Best-effort cleanup of abandoned temp file.
        }
        catch (UnauthorizedAccessException)
        {
            // Best-effort cleanup of abandoned temp file.
        }
    }
}
