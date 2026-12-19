namespace RafeStation.Core.Common;

/// <summary>
/// Exception thrown by a RafenIA provider when inference fails, times out, or returns an invalid process status.
/// </summary>
public sealed class RafenIAProviderException : Exception
{
    /// <summary>
    /// Initializes a new instance of the <see cref="RafenIAProviderException"/> class.
    /// </summary>
    /// <param name="providerId">Identifier of the provider that failed (for example, <c>gemini</c> or <c>ollama</c>).</param>
    /// <param name="message">Concise, user-safe description of the failure.</param>
    /// <param name="isTimeout"><see langword="true"/> if the failure was triggered by a provider timeout.</param>
    /// <param name="innerException">Optional underlying exception.</param>
    public RafenIAProviderException(
        string providerId,
        string message,
        bool isTimeout = false,
        Exception? innerException = null)
        : base(message, innerException)
    {
        ProviderId = string.IsNullOrWhiteSpace(providerId) ? "unknown" : providerId.Trim();
        IsTimeout = isTimeout;
    }

    /// <summary>
    /// Gets the identifier of the provider that failed.
    /// </summary>
    public string ProviderId { get; }

    /// <summary>
    /// Gets a value indicating whether the failure resulted from a provider execution timeout.
    /// </summary>
    public bool IsTimeout { get; }
}
