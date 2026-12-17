using Rafenely.UI.Foundation.Abstractions;

namespace RafeStation.Client.Settings;

/// <summary>
/// Modular settings section injected into the Foundation <c>/settings</c> page
/// for configuring and verifying the RafeStation Host URL and Bearer API token.
/// </summary>
public sealed class HostConnectionSettingSection : ISettingSection
{
    /// <inheritdoc />
    public string Title => "Conexión con el Host";

    /// <inheritdoc />
    public string? Description =>
        "Configura la dirección del servicio RafeStation.Host y el token Bearer compartido.";

    /// <inheritdoc />
    public int Order => 10;

    /// <inheritdoc />
    public Type ComponentType => typeof(HostConnectionSettingEditor);
}
