namespace RafeStation.Contracts.RafenIA;

/// <summary>
/// Request payload to query the RafenIA assistant with optional engine routing and note context.
/// </summary>
/// <param name="Prompt">User prompt submitted to RafenIA.</param>
/// <param name="PreferredEngine">Optional preferred inference engine identifier for routing.</param>
/// <param name="IncludeRafeNoteContext"><see langword="true"/> to enrich the prompt with relevant RafeNote context.</param>
public sealed record RafenIAQueryRequest(
    string Prompt,
    string? PreferredEngine = null,
    bool IncludeRafeNoteContext = false);
