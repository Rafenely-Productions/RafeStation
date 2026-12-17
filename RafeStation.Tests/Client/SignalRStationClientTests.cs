using System.Net;
using System.Runtime.CompilerServices;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Rafenely.UI.Foundation.Services;
using RafeStation.Client.Services;
using RafeStation.Client.Settings;
using RafeStation.Contracts.RafenIA;
using RafeStation.Contracts.Terminal;
using RafeStation.Core.Abstractions;

namespace RafeStation.Tests.Client;

public sealed class SignalRStationClientTests
{
    private const string TestToken = "client-integration-bearer-secret";

    [Fact]
    public async Task SignalRStationClient_ShouldCheckHealthConnectWithBearerAuthAndStreamOverHub()
    {
        await using var factory = new ClientTestHostFactory();
        var preferences = new InMemoryPreferencesStore();
        var baseUrl = factory.Server.BaseAddress.ToString().TrimEnd('/');
        preferences.Set(StationPreferenceKeys.HostUrl, baseUrl);
        preferences.Set(StationPreferenceKeys.ApiToken, TestToken);

        await using var client = new SignalRStationClient(
            preferences,
            httpClient: factory.CreateClient(),
            httpMessageHandlerFactory: () => factory.Server.CreateHandler(),
            transports: HttpTransportType.LongPolling);

        var observedStates = new List<StationConnectionState>();
        client.ConnectionStateChanged += state => observedStates.Add(state);

        // 1. /health probe
        var health = await client.CheckHealthAsync(baseUrl);
        Assert.True(health.IsSuccess);
        Assert.Equal("ok", health.Value.Status);
        Assert.Equal("RafeStation.Host", health.Value.Service);
        Assert.Equal("Ubuntu Client Test", health.Value.NodeName);

        // 2. Connect and verify observable state transitions
        await client.ConnectAsync();
        Assert.Equal(StationConnectionState.Connected, client.State);
        Assert.Contains(StationConnectionState.Connecting, observedStates);
        Assert.Contains(StationConnectionState.Connected, observedStates);

        // 3. Typed Hub methods
        var nodes = await client.GetNodesAsync();
        var node = Assert.Single(nodes);
        Assert.Equal("ubuntu-client-test", node.Id);

        var sessions = await client.GetSessionsAsync();
        Assert.Empty(sessions);

        // 4. Streaming Terminal
        var terminalChunks = new List<TerminalOutputChunk>();
        await foreach (var chunk in client.ExecuteTerminalCommandAsync(
            new TerminalCommandRequest(node.Id, "echo client-ok", Path.GetTempPath(), TimeoutSeconds: 10)))
        {
            terminalChunks.Add(chunk);
        }

        Assert.Contains(terminalChunks, c => !c.IsError && c.Text.Contains("client-ok", StringComparison.Ordinal));
        Assert.True(terminalChunks[^1].IsCompleted);
        Assert.Equal(0, terminalChunks[^1].ExitCode);

        // 5. Streaming RafenIA
        var rafenChunks = new List<RafenIAMessageDto>();
        await foreach (var msg in client.QueryRafenIAAsync(new RafenIAQueryRequest("Ping")))
        {
            rafenChunks.Add(msg);
        }

        Assert.Equal(2, rafenChunks.Count);
        Assert.Equal("llama3.2:3b", rafenChunks[0].EngineUsed);

        // 6. Disconnect updates state cleanly
        await client.DisconnectAsync();
        Assert.Equal(StationConnectionState.Disconnected, client.State);
    }

    [Fact]
    public async Task SignalRStationClient_WithInvalidBearerToken_ShouldRejectConnectionAndStayDisconnected()
    {
        await using var factory = new ClientTestHostFactory();
        var preferences = new InMemoryPreferencesStore();
        preferences.Set(StationPreferenceKeys.HostUrl, factory.Server.BaseAddress.ToString().TrimEnd('/'));
        preferences.Set(StationPreferenceKeys.ApiToken, "wrong-token");

        await using var client = new SignalRStationClient(
            preferences,
            httpClient: factory.CreateClient(),
            httpMessageHandlerFactory: () => factory.Server.CreateHandler(),
            transports: HttpTransportType.LongPolling);

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => client.ConnectAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, ex.StatusCode);
        Assert.Equal(StationConnectionState.Disconnected, client.State);
        Assert.False(string.IsNullOrWhiteSpace(client.LastError));
    }

    private sealed class ClientTestHostFactory : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["RafeStationHost:NodeName"] = "Ubuntu Client Test",
                    ["RafeStationHost:NodeKind"] = "LinuxHub",
                    ["RafeStationHost:ApiToken"] = TestToken,
                    ["RafeStationHost:DefaultWorkingDirectory"] = Path.GetTempPath()
                });
            });

            builder.ConfigureServices(services =>
            {
                services.RemoveAll<IRafenIAService>();
                services.AddSingleton<IRafenIAService, FakeRafenIAService>();
            });
        }
    }

    private sealed class FakeRafenIAService : IRafenIAService
    {
        public async IAsyncEnumerable<RafenIAMessageDto> QueryStreamAsync(
            RafenIAQueryRequest request,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();

            var now = DateTimeOffset.UtcNow;
            yield return new RafenIAMessageDto("assistant", "Pong ", "llama3.2:3b", now);
            yield return new RafenIAMessageDto("assistant", "RafeStation.", "llama3.2:3b", now);
        }

        public Task<IReadOnlyList<string>> GetAvailableEnginesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>(["llama3.2:3b"]);
    }
}
