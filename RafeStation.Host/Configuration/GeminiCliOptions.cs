namespace RafeStation.Host.Configuration;

/// <summary>
/// Strongly typed configuration for the Gemini CLI cloud inference provider used by RafenIA.
/// Bound under <c>RafeStationHost:GeminiCli</c> (and Linux environment variables <c>RafeStationHost__GeminiCli__*</c>).
/// </summary>
public sealed class GeminiCliOptions
{
    /// <summary>
    /// Default executable name for invoking Gemini CLI.
    /// </summary>
    public const string DefaultExecutablePath = "gemini";

    /// <summary>
    /// Default Gemini model identifier used by RafenIA cloud routing.
    /// </summary>
    public const string DefaultModel = "gemini-3.5-flash-lite";

    /// <summary>
    /// Default process timeout in seconds.
    /// </summary>
    public const int DefaultTimeoutSeconds = 20;

    /// <summary>
    /// Default cloud cooldown duration in seconds after a failure.
    /// </summary>
    public const int DefaultCooldownSecondsAfterFailure = 60;

    /// <summary>
    /// Gets or sets a value indicating whether Gemini CLI cloud routing is enabled.
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Gets or sets the executable path or command name used to launch Gemini CLI.
    /// </summary>
    public string ExecutablePath { get; set; } = DefaultExecutablePath;

    /// <summary>
    /// Gets or sets the Gemini model passed via <c>-m</c>.
    /// </summary>
    public string Model { get; set; } = DefaultModel;

    /// <summary>
    /// Gets or sets the maximum execution duration in seconds before terminating the Gemini CLI process tree.
    /// </summary>
    public int TimeoutSeconds { get; set; } = DefaultTimeoutSeconds;

    /// <summary>
    /// Gets or sets the cooldown window in seconds applied in <c>Auto</c> mode after a Gemini CLI failure.
    /// </summary>
    public int CooldownSecondsAfterFailure { get; set; } = DefaultCooldownSecondsAfterFailure;

    /// <summary>
    /// Gets or sets the optional working directory for Gemini CLI execution.
    /// When empty or missing, an isolated scratch directory under <see cref="Path.GetTempPath"/> is created and used.
    /// </summary>
    public string? WorkingDirectory { get; set; }

    /// <summary>
    /// Resolves the effective executable path, defaulting to <see cref="DefaultExecutablePath"/>.
    /// </summary>
    /// <returns>A non-empty executable path or command name.</returns>
    public string GetEffectiveExecutablePath() =>
        string.IsNullOrWhiteSpace(ExecutablePath) ? DefaultExecutablePath : ExecutablePath.Trim();

    /// <summary>
    /// Resolves the effective Gemini model identifier, defaulting to <see cref="DefaultModel"/>.
    /// </summary>
    /// <returns>A non-empty Gemini model name.</returns>
    public string GetEffectiveModel() =>
        string.IsNullOrWhiteSpace(Model) ? DefaultModel : Model.Trim();

    /// <summary>
    /// Resolves the effective execution timeout, defaulting to <see cref="DefaultTimeoutSeconds"/> seconds when non-positive.
    /// </summary>
    /// <returns>A positive <see cref="TimeSpan"/> timeout.</returns>
    public TimeSpan GetEffectiveTimeout() =>
        TimeSpan.FromSeconds(TimeoutSeconds > 0 ? TimeoutSeconds : DefaultTimeoutSeconds);

    /// <summary>
    /// Resolves the effective cooldown duration applied after cloud failures.
    /// </summary>
    /// <returns>A non-negative <see cref="TimeSpan"/> cooldown duration.</returns>
    public TimeSpan GetEffectiveCooldown() =>
        TimeSpan.FromSeconds(CooldownSecondsAfterFailure >= 0
            ? CooldownSecondsAfterFailure
            : DefaultCooldownSecondsAfterFailure);
}
