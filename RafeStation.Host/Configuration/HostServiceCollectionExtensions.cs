using Microsoft.Extensions.DependencyInjection.Extensions;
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

        services.AddHttpClient<IRafenIAService, OllamaRafenIAService>();

        services.AddSingleton<IAgentRuntime, AcpAgentRuntime>();
        services.AddSingleton<SessionOrchestrator>();

        services.AddSignalR();

        return services;
    }
}
