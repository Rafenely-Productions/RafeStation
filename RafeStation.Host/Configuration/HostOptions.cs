using System.Text;
using RafeStation.Contracts.Nodes;

namespace RafeStation.Host.Configuration;

/// <summary>
/// Strongly typed runtime configuration for the RafeStation Host daemon.
/// </summary>
public sealed class HostOptions
{
    /// <summary>
    /// Configuration section name bound to <see cref="HostOptions"/>.
    /// </summary>
    public const string SectionName = "RafeStationHost";

    /// <summary>
    /// Gets or sets the optional explicit identifier of this host node.
    /// When omitted, a normalized identifier is derived from <see cref="NodeName"/>.
    /// </summary>
    public string? NodeId { get; set; }

    /// <summary>
    /// Gets or sets the human-readable display name of this host node.
    /// </summary>
    public string NodeName { get; set; } = Environment.MachineName;

    /// <summary>
    /// Gets or sets the platform/role classification of this host node.
    /// </summary>
    public NodeKind NodeKind { get; set; } = DetectDefaultNodeKind();

    /// <summary>
    /// Gets or sets the optional advertised host address or hostname for this node.
    /// </summary>
    public string? HostAddress { get; set; }

    /// <summary>
    /// Gets or sets the shared Bearer API token required to access protected endpoints and SignalR hubs.
    /// When <see langword="null"/> or empty, authentication enforcement is disabled (intended only for local development).
    /// </summary>
    public string? ApiToken { get; set; }

    /// <summary>
    /// Gets or sets the base URL of the Ollama HTTP server used by RafenIA.
    /// </summary>
    public string OllamaBaseUrl { get; set; } = "http://127.0.0.1:11434";

    /// <summary>
    /// Gets or sets the default Ollama model used by RafenIA when no preferred engine is requested.
    /// </summary>
    public string DefaultOllamaModel { get; set; } = "llama3.2:3b";

    /// <summary>
    /// Gets or sets configuration for the Gemini CLI cloud provider used by RafenIA.
    /// </summary>
    public GeminiCliOptions GeminiCli { get; set; } = new();

    /// <summary>
    /// Gets or sets the executable path or command name for launching the Antigravity CLI (<c>agy</c>).
    /// </summary>
    public string AgyExecutablePath { get; set; } = "agy";

    /// <summary>
    /// Gets or sets the default working directory used when commands or sessions omit a directory.
    /// </summary>
    public string DefaultWorkingDirectory { get; set; } = Environment.CurrentDirectory;

    /// <summary>
    /// Gets or sets an optional filesystem path to the shared RafeStudios Blueprints repository
    /// used as a fallback source for agent role prompt files (<c>roles/&lt;roleId&gt;.md</c>).
    /// </summary>
    public string? BlueprintsPath { get; set; }

    /// <summary>
    /// Resolves the effective display name for this host node.
    /// </summary>
    /// <returns>A non-empty node display name.</returns>
    public string GetEffectiveNodeName() =>
        string.IsNullOrWhiteSpace(NodeName) ? Environment.MachineName : NodeName.Trim();

    /// <summary>
    /// Resolves the effective unique identifier for this host node.
    /// </summary>
    /// <returns>A normalized, non-empty node identifier.</returns>
    public string GetEffectiveNodeId()
    {
        if (!string.IsNullOrWhiteSpace(NodeId))
        {
            return NodeId.Trim();
        }

        var name = GetEffectiveNodeName();
        var builder = new StringBuilder(name.Length);
        var previousWasDash = false;

        foreach (var ch in name.ToLowerInvariant())
        {
            if (char.IsAsciiLetterOrDigit(ch))
            {
                builder.Append(ch);
                previousWasDash = false;
            }
            else if (!previousWasDash && builder.Length > 0)
            {
                builder.Append('-');
                previousWasDash = true;
            }
        }

        var slug = builder.ToString().Trim('-');
        return string.IsNullOrEmpty(slug) ? "rafestation-host" : slug;
    }

    /// <summary>
    /// Resolves the effective advertised host address for this node.
    /// </summary>
    /// <returns>A non-empty hostname or IP address.</returns>
    public string GetEffectiveHostAddress() =>
        string.IsNullOrWhiteSpace(HostAddress) ? Environment.MachineName : HostAddress.Trim();

    /// <summary>
    /// Resolves the effective default working directory, falling back to <see cref="Environment.CurrentDirectory"/>.
    /// </summary>
    /// <returns>A non-empty filesystem path.</returns>
    public string GetEffectiveWorkingDirectory() =>
        string.IsNullOrWhiteSpace(DefaultWorkingDirectory)
            ? Environment.CurrentDirectory
            : Path.GetFullPath(DefaultWorkingDirectory);

    private static NodeKind DetectDefaultNodeKind()
    {
        if (OperatingSystem.IsMacOS())
        {
            return NodeKind.MacNode;
        }

        if (OperatingSystem.IsWindows())
        {
            return NodeKind.WindowsNode;
        }

        return NodeKind.LinuxHub;
    }
}
