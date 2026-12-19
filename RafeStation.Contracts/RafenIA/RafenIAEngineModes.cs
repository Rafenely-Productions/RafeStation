namespace RafeStation.Contracts.RafenIA;

/// <summary>
/// Normalization and formatting helpers for <see cref="RafenIAEngineMode"/> wire values and engine labels.
/// </summary>
public static class RafenIAEngineModes
{
    /// <summary>
    /// Wire identifier for <see cref="RafenIAEngineMode.Auto"/>.
    /// </summary>
    public const string Auto = "auto";

    /// <summary>
    /// Wire identifier for <see cref="RafenIAEngineMode.Local"/>.
    /// </summary>
    public const string Local = "local";

    /// <summary>
    /// Wire identifier for <see cref="RafenIAEngineMode.Cloud"/>.
    /// </summary>
    public const string Cloud = "cloud";

    /// <summary>
    /// Suffix appended to <see cref="RafenIAMessageDto.EngineUsed"/> when <see cref="RafenIAEngineMode.Auto"/>
    /// falls back from cloud to the local inference engine.
    /// </summary>
    public const string FallbackSuffix = " (fallback)";

    private const string FallbackMarker = "(fallback)";

    /// <summary>
    /// Parses a preferred engine string into a <see cref="RafenIAEngineMode"/> without throwing.
    /// Accepts case-insensitive aliases (<c>auto</c>, <c>local</c>, <c>ollama</c>, <c>cloud</c>, <c>gemini</c>)
    /// and safely defaults unknown, empty, or <see langword="null"/> values to <see cref="RafenIAEngineMode.Auto"/>.
    /// </summary>
    /// <param name="preferredEngine">Raw preferred engine value from <see cref="RafenIAQueryRequest.PreferredEngine"/>.</param>
    /// <returns>The normalized <see cref="RafenIAEngineMode"/>.</returns>
    public static RafenIAEngineMode Parse(string? preferredEngine)
    {
        if (string.IsNullOrWhiteSpace(preferredEngine))
        {
            return RafenIAEngineMode.Auto;
        }

        var normalized = preferredEngine.Trim();

        if (string.Equals(normalized, Auto, StringComparison.OrdinalIgnoreCase))
        {
            return RafenIAEngineMode.Auto;
        }

        if (string.Equals(normalized, Local, StringComparison.OrdinalIgnoreCase)
            || string.Equals(normalized, "ollama", StringComparison.OrdinalIgnoreCase))
        {
            return RafenIAEngineMode.Local;
        }

        if (string.Equals(normalized, Cloud, StringComparison.OrdinalIgnoreCase)
            || string.Equals(normalized, "gemini", StringComparison.OrdinalIgnoreCase))
        {
            return RafenIAEngineMode.Cloud;
        }

        return RafenIAEngineMode.Auto;
    }

    /// <summary>
    /// Converts a <see cref="RafenIAEngineMode"/> to its canonical lowercase wire identifier.
    /// </summary>
    /// <param name="mode">Routing mode to format.</param>
    /// <returns><c>"auto"</c>, <c>"local"</c>, or <c>"cloud"</c>.</returns>
    public static string ToWireValue(RafenIAEngineMode mode) => mode switch
    {
        RafenIAEngineMode.Local => Local,
        RafenIAEngineMode.Cloud => Cloud,
        _ => Auto
    };

    /// <summary>
    /// Determines whether an <see cref="RafenIAMessageDto.EngineUsed"/> label indicates a fallback execution.
    /// </summary>
    /// <param name="engineUsed">Engine identifier reported by RafenIA.</param>
    /// <returns><see langword="true"/> when the label contains the fallback marker; otherwise <see langword="false"/>.</returns>
    public static bool IsFallbackEngine(string? engineUsed) =>
        !string.IsNullOrWhiteSpace(engineUsed)
        && engineUsed.Contains(FallbackMarker, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Appends <see cref="FallbackSuffix"/> to an engine label unless it already carries the fallback marker.
    /// </summary>
    /// <param name="engineLabel">Base engine label (for example, <c>ollama:llama3.2:3b</c>).</param>
    /// <returns>The engine label suffixed with <see cref="FallbackSuffix"/>.</returns>
    public static string WithFallbackSuffix(string engineLabel)
    {
        var trimmed = string.IsNullOrWhiteSpace(engineLabel) ? "local" : engineLabel.Trim();
        return IsFallbackEngine(trimmed)
            ? trimmed
            : $"{trimmed}{FallbackSuffix}";
    }
}
