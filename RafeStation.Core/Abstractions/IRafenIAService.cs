using RafeStation.Contracts.RafenIA;

namespace RafeStation.Core.Abstractions;

/// <summary>
/// Port for orchestrating streaming queries to the RafenIA assistant with engine routing and context enrichment.
/// </summary>
public interface IRafenIAService
{
    /// <summary>
    /// Executes a query against RafenIA and streams response messages asynchronously.
    /// </summary>
    /// <param name="request">Query prompt, optional preferred engine, and context configuration.</param>
    /// <param name="cancellationToken">Token used to cancel streaming.</param>
    /// <returns>An asynchronous stream of <see cref="RafenIAMessageDto"/> items.</returns>
    IAsyncEnumerable<RafenIAMessageDto> QueryStreamAsync(
        RafenIAQueryRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Retrieves the identifiers of inference engines currently available for routing RafenIA queries.
    /// </summary>
    /// <param name="cancellationToken">Token used to cancel the query.</param>
    /// <returns>A read-only list of available engine identifiers.</returns>
    Task<IReadOnlyList<string>> GetAvailableEnginesAsync(
        CancellationToken cancellationToken = default);
}
