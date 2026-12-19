using RafeStation.Core.Common;

namespace RafeStation.Host.Services;

/// <summary>
/// Shared path-safety helper ensuring workflow files and role definitions can never escape
/// their designated root directory via path traversal, rooted paths, or invalid role identifiers.
/// </summary>
internal static class WorkspacePathGuard
{
    private static readonly char[] PathSeparators = ['/', '\\'];

    /// <summary>
    /// Validates a role identifier to allow only ASCII letters, digits, hyphens, and underscores.
    /// </summary>
    /// <param name="roleId">Candidate role identifier.</param>
    /// <returns>A result containing the validated role identifier on success.</returns>
    public static Result<string> ValidateRoleId(string? roleId)
    {
        if (string.IsNullOrWhiteSpace(roleId))
        {
            return Result<string>.Failure("RoleId is required.");
        }

        foreach (var ch in roleId)
        {
            if (!char.IsAsciiLetterOrDigit(ch) && ch is not ('-' or '_'))
            {
                return Result<string>.Failure(
                    $"Invalid role identifier '{roleId}'. Only ASCII letters, digits, hyphens, and underscores are allowed.");
            }
        }

        return Result<string>.Success(roleId);
    }

    /// <summary>
    /// Resolves a workspace-relative path and verifies that the normalized full path remains strictly
    /// inside <paramref name="workspacePath"/>.
    /// </summary>
    /// <param name="workspacePath">Root directory that bounds file access.</param>
    /// <param name="relativePath">Relative path within <paramref name="workspacePath"/>.</param>
    /// <returns>A result containing the verified canonical full path on success.</returns>
    public static Result<string> ResolveSafeRelativePath(string? workspacePath, string? relativePath)
    {
        if (string.IsNullOrWhiteSpace(workspacePath))
        {
            return Result<string>.Failure("WorkspacePath is required.");
        }

        if (string.IsNullOrWhiteSpace(relativePath))
        {
            return Result<string>.Failure("Relative path is required.");
        }

        var trimmedRoot = workspacePath.Trim();
        var trimmedRelative = relativePath.Trim();

        if (trimmedRoot.Contains('\0', StringComparison.Ordinal) ||
            trimmedRelative.Contains('\0', StringComparison.Ordinal))
        {
            return Result<string>.Failure("Paths cannot contain null characters.");
        }

        if (Path.IsPathRooted(trimmedRelative) ||
            trimmedRelative.StartsWith('/') ||
            trimmedRelative.StartsWith('\\') ||
            (trimmedRelative.Length >= 2 && trimmedRelative[1] == ':'))
        {
            return Result<string>.Failure(
                $"Path '{relativePath}' must be relative to the workspace root.");
        }

        var segments = trimmedRelative.Split(PathSeparators, StringSplitOptions.None);
        foreach (var segment in segments)
        {
            if (string.Equals(segment, "..", StringComparison.Ordinal))
            {
                return Result<string>.Failure(
                    $"Path '{relativePath}' is not allowed because it traverses outside the workspace root.");
            }
        }

        try
        {
            var fullRoot = Path.GetFullPath(trimmedRoot);
            var normalizedRoot = TrimTrailingSeparators(fullRoot);
            var rootPrefix = normalizedRoot.EndsWith(Path.DirectorySeparatorChar)
                ? normalizedRoot
                : normalizedRoot + Path.DirectorySeparatorChar;

            var platformRelative = trimmedRelative
                .Replace('\\', Path.DirectorySeparatorChar)
                .Replace('/', Path.DirectorySeparatorChar);

            var combinedFullPath = Path.GetFullPath(Path.Combine(normalizedRoot, platformRelative));
            var comparison = OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal;

            if (!combinedFullPath.StartsWith(rootPrefix, comparison))
            {
                return Result<string>.Failure(
                    $"Resolved path '{relativePath}' escapes the configured workspace root.");
            }

            return Result<string>.Success(combinedFullPath);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return Result<string>.Failure($"Invalid filesystem path: {ex.Message}");
        }
    }

    private static string TrimTrailingSeparators(string fullPath)
    {
        var pathRoot = Path.GetPathRoot(fullPath);
        if (string.Equals(fullPath, pathRoot, StringComparison.Ordinal))
        {
            return fullPath;
        }

        return fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }
}
