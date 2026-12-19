namespace RafeStation.Contracts.RafenIA;

/// <summary>
/// Routing mode selecting how RafenIA chooses between local and cloud inference engines.
/// </summary>
public enum RafenIAEngineMode
{
    /// <summary>
    /// Attempts the cloud inference provider first and automatically falls back to local on failure or cooldown.
    /// </summary>
    Auto = 0,

    /// <summary>
    /// Routes directly to the local Ollama inference provider without contacting cloud or modifying cooldown state.
    /// </summary>
    Local = 1,

    /// <summary>
    /// Routes directly to the cloud Gemini CLI inference provider without silently falling back to local.
    /// </summary>
    Cloud = 2
}
