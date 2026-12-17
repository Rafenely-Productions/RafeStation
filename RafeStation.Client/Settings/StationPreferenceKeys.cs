namespace RafeStation.Client.Settings;

/// <summary>
/// Preference storage keys and default placeholders used by RafeStation client settings.
/// </summary>
public static class StationPreferenceKeys
{
    /// <summary>
    /// Key used to persist the base URL of the RafeStation Host service.
    /// </summary>
    public const string HostUrl = "rafestation.host.url";

    /// <summary>
    /// Key used to persist the shared Bearer API token used to authenticate against the Host.
    /// </summary>
    public const string ApiToken = "rafestation.host.apiToken";

    /// <summary>
    /// Example placeholder host URL displayed in connection settings.
    /// </summary>
    public const string HostUrlPlaceholder = "http://rafestation-hub-vnjh-1501:5050";
}
