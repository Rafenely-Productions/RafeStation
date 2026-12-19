using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using RafeStation.Core.Abstractions;
using RafeStation.Core.Services;
using RafeStation.Host.Services;

namespace RafeStation.Host.Configuration;

/// <summary>
/// Dependency injection registration helpers for the RafeStation Host daemon.
/// </summary>
public static class HostServiceCollectionExtensions
{
    /// <summary>
    /// Registers strongly typed host options, core service implementations, SignalR, and HTTP clients
    /// required by <c>RafeStation.Host</c>.
    /// </summary>
    /// <param name="services">Target service collection.</param>
    /// <param name="configuration">Application configuration root.</param>
    /// <returns>The same <see cref="IServiceCollection"/> instance for fluent chaining.</returns>
    public static IServiceCollection AddRafeStationHost(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.Configure<HostOptions>(configuration.GetSection(HostOptions.SectionName));
        services.TryAddSingleton(TimeProvider.System);

        services.AddSingleton<ISessionStore, InMemorySessionStore>();
        services.AddSingleton<InMemoryNodeRegistry>();
        services.AddSingleton<INodeRegistry>(static sp => sp.GetRequiredService<InMemoryNodeRegistry>());
        services.AddSingleton<ITerminalRunner, ProcessTerminalRunner>();

        services.AddSingleton<IRafenIACloudCooldownTracker, RafenIACloudCooldownTracker>();
        services.AddHttpClient<IRafenIALocalProvider, OllamaRafenIAService>();
        services.AddSingleton<IRafenIACloudProvider, GeminiCliRafenIAProvider>();
        services.AddTransient<RafenIARoutingOptions>(static sp =>
        {
            var hostOptions = sp.GetRequiredService<IOptions<HostOptions>>().Value;
            var geminiOptions = hostOptions.GeminiCli ?? new GeminiCliOptions();
            return new RafenIARoutingOptions(geminiOptions.GetEffectiveCooldown());
        });
        services.AddTransient<IRafenIAService, SmartRafenIAService>();

        services.AddSingleton<IAgentRuntime, AcpAgentRuntime>();
        services.AddSingleton<SessionOrchestrator>();

        services.AddSingleton<IWorkflowPlanParser, MarkdownPlanParser>();
        services.AddSingleton<IWorkflowPlanReader, FileWorkflowPlanReader>();
        services.AddSingleton<IWorkflowProgressStore, FileWorkflowProgressStore>();
        services.AddSingleton<IRolePromptLoader, FileRolePromptLoader>();
        services.AddSingleton<IWorkflowOrchestrator, DeterministicWorkflowOrchestrator>();

        services.AddSignalR();

        return services;
    }
}
