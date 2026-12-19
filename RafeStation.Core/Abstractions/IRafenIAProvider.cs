using RafeStation.Contracts.RafenIA;

namespace RafeStation.Core.Abstractions;

/// <summary>
/// Port representing a concrete RafenIA inference engine provider capable of streaming responses.
/// </summary>
public interface IRafenIAProvider
{
    /// <summary>
    /// Gets the short unique identifier for this provider (for example, <c>ollama</c> or <c>gemini</c>).
    /// </summary>
    string ProviderId { get; }

    /// <summary>
    /// Gets the canonical engine label reported in <see cref="RafenIAMessageDto.EngineUsed"/>
    /// (for example, <c>ollama:llama3.2:3b</c> or <c>gemini:gemini-3.5-flash-lite</c>).
    /// </summary>
    string EngineLabel { get; }

    /// <summary>
    /// Gets a value indicating whether this provider is currently enabled for query execution.
    /// </summary>
    bool IsEnabled { get; }

    /// <summary>
    /// Executes a query against the underlying inference engine and streams response messages asynchronously.
    /// </summary>
    /// <param name="request">Query prompt, optional routing preference, and context configuration.</param>
    /// <param name="cancellationToken">Token used to cancel streaming.</param>
    /// <returns>An asynchronous stream of <see cref="RafenIAMessageDto"/> items.</returns>
    IAsyncEnumerable<RafenIAMessageDto> QueryAsync(
        RafenIAQueryRequest request,
        CancellationToken cancellationToken = default);
}
