using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Rafenely.UI.Foundation.Abstractions;
using RafeStation.Client.Services;
using RafeStation.Client.Settings;

namespace RafeStation.Client;

/// <summary>
/// Dependency injection registration extensions for the RafeStation Blazor client layer.
/// </summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registers the RafeStation SignalR client (<see cref="IStationClient"/>) and modular
    /// settings sections (such as <see cref="HostConnectionSettingSection"/>) for DI consumers.
    /// </summary>
    /// <param name="services">The service collection to configure.</param>
    /// <returns>The configured <see cref="IServiceCollection"/> for chaining.</returns>
    public static IServiceCollection AddRafeStationClient(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<IStationClient, SignalRStationClient>();
        services.TryAddEnumerable(ServiceDescriptor.Transient<ISettingSection, HostConnectionSettingSection>());

        return services;
    }
}
