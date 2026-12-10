using RafeStation.Contracts.Terminal;
using RafeStation.Core.Common;

namespace RafeStation.Core.Abstractions;

/// <summary>
/// Port for executing remote shell commands on managed nodes with asynchronous output streaming and cancellation.
/// </summary>
public interface ITerminalRunner
{
    /// <summary>
    /// Executes a command on the target node and streams output chunks until completion or cancellation.
    /// </summary>
    /// <param name="request">Command specification including node identifier, working directory, and timeout.</param>
    /// <param name="cancellationToken">Token used to cancel the running command and terminate output streaming.</param>
    /// <returns>An asynchronous stream of <see cref="TerminalOutputChunk"/> items.</returns>
    IAsyncEnumerable<TerminalOutputChunk> ExecuteAsync(
        TerminalCommandRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Requests cancellation of an in-flight terminal execution by its execution identifier.
    /// </summary>
    /// <param name="executionId">Unique identifier of the running command execution.</param>
    /// <param name="cancellationToken">Token used to cancel the cancellation request itself.</param>
    /// <returns>A result indicating whether the execution was cancelled.</returns>
    Task<Result> CancelAsync(
        string executionId,
        CancellationToken cancellationToken = default);
}
