namespace RafeStation.Contracts.Terminal;

/// <summary>
/// Represents an incremental output chunk streamed from a remote terminal execution.
/// </summary>
/// <param name="ExecutionId">Unique identifier of the terminal command execution.</param>
/// <param name="Text">Standard output or standard error chunk text.</param>
/// <param name="IsError"><see langword="true"/> if this chunk originated from standard error.</param>
/// <param name="IsCompleted"><see langword="true"/> if this chunk signals command completion.</param>
/// <param name="ExitCode">Process exit code, populated when <paramref name="IsCompleted"/> is <see langword="true"/>.</param>
public sealed record TerminalOutputChunk(
    string ExecutionId,
    string Text,
    bool IsError = false,
    bool IsCompleted = false,
    int? ExitCode = null);
