using System.Reflection;
using Bunit;
using Microsoft.AspNetCore.SignalR.Client;
using NSubstitute;

namespace RafeStation.Tests;

public sealed class ArchitectureTests
{
    [Fact]
    public void Contracts_ShouldHaveZeroProjectAndExternalNuGetReferences()
    {
        var contractsAssembly = Assembly.Load("RafeStation.Contracts");
        var nonSystemReferences = contractsAssembly
            .GetReferencedAssemblies()
            .Select(r => r.Name)
            .Where(name => !string.IsNullOrEmpty(name) && !IsSystemOrRuntimeFacadeAssembly(name))
            .ToArray();

        Assert.Empty(nonSystemReferences);
    }

    [Fact]
    public void Core_ShouldOnlyReferenceContractsAndSystemAssemblies()
    {
        var coreAssembly = Assembly.Load("RafeStation.Core");
        var nonSystemReferences = coreAssembly
            .GetReferencedAssemblies()
            .Select(r => r.Name)
            .Where(name => !string.IsNullOrEmpty(name) && !IsSystemOrRuntimeFacadeAssembly(name))
            .ToArray();

        Assert.All(
            nonSystemReferences,
            name => Assert.Equal("RafeStation.Contracts", name));
    }

    private static bool IsSystemOrRuntimeFacadeAssembly(string assemblyName) =>
        // Exclude BCL/runtime facades (Coverlet IL instrumentation injects a reference to netstandard during coverage runs).
        assemblyName.StartsWith("System.", StringComparison.Ordinal)
        || string.Equals(assemblyName, "netstandard", StringComparison.Ordinal)
        || string.Equals(assemblyName, "mscorlib", StringComparison.Ordinal);

    [Fact]
    public void Client_ShouldNotReferenceHostOrMauiAssemblies()
    {
        var clientAssembly = Assembly.Load("RafeStation.Client");
        var references = clientAssembly
            .GetReferencedAssemblies()
            .Select(r => r.Name)
            .Where(name => !string.IsNullOrEmpty(name))
            .ToArray();

        Assert.DoesNotContain(references, name => string.Equals(name, "RafeStation.Host", StringComparison.Ordinal));
        Assert.DoesNotContain(references, name => name!.StartsWith("Microsoft.Maui", StringComparison.Ordinal));
        Assert.Contains("RafeStation.Contracts", references);
        Assert.Contains("RafeStation.Core", references);
        Assert.Contains("Rafenely.UI.Foundation", references);
    }

    [Fact]
    public async Task TestTooling_ShouldSupportSignalRClientBunitAndNSubstitute()
    {
        var serviceProvider = Substitute.For<IServiceProvider>();
        serviceProvider.GetService(typeof(string)).Returns("ready");
        Assert.Equal("ready", serviceProvider.GetService(typeof(string)));

        await using var bunitContext = new BunitContext();
        Assert.NotNull(bunitContext.Services);

        await using var connection = new HubConnectionBuilder()
            .WithUrl("http://localhost:5000/hubs/station")
            .Build();
        Assert.Equal(HubConnectionState.Disconnected, connection.State);
    }
}
