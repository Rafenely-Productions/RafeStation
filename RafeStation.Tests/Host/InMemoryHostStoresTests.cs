using Microsoft.Extensions.Options;
using RafeStation.Contracts.Events;
using RafeStation.Contracts.Nodes;
using RafeStation.Contracts.Sessions;
using RafeStation.Host.Configuration;
using RafeStation.Host.Services;

namespace RafeStation.Tests.Host;

public sealed class InMemoryHostStoresTests
{
    private static readonly DateTimeOffset BaseUtc = new(2026, 12, 9, 19, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task InMemoryNodeRegistry_OnStartup_ShouldAutoRegisterLocalNodeAndSupportHeartbeats()
    {
        var options = Options.Create(new HostOptions
        {
            NodeName = "Ubuntu Hub 01",
            NodeKind = NodeKind.LinuxHub,
            HostAddress = "10.0.0.10"
        });

        var registry = new InMemoryNodeRegistry(options, new FixedTimeProvider(BaseUtc));

        var localNode = await registry.GetNodeAsync(registry.LocalNodeId);
        Assert.NotNull(localNode);
        Assert.Equal("ubuntu-hub-01", localNode.Id);
        Assert.Equal("Ubuntu Hub 01", localNode.Name);
        Assert.Equal(NodeKind.LinuxHub, localNode.Kind);
        Assert.Equal(NodeStatus.Online, localNode.Status);
        Assert.Equal(BaseUtc, localNode.LastSeenUtc);

        var heartbeatAt = BaseUtc.AddSeconds(45);
        var heartbeatResult = await registry.RecordHeartbeatAsync(localNode.Id, NodeStatus.Busy, heartbeatAt);
        Assert.True(heartbeatResult.IsSuccess);
        Assert.Equal(NodeStatus.Busy, heartbeatResult.Value.Status);
        Assert.Equal(heartbeatAt, heartbeatResult.Value.LastSeenUtc);

        var macNode = new NodeInfoDto(
            Id: "macbook-air-01",
            Name: "MacBook Air",
            Kind: NodeKind.MacNode,
            HostAddress: "10.0.0.20",
            Status: NodeStatus.Online,
            LastSeenUtc: BaseUtc,
            Capabilities: ["terminal"]);

        Assert.True((await registry.RegisterAsync(macNode)).IsSuccess);

        var busyNodes = await registry.ListNodesAsync(NodeStatus.Busy);
        Assert.Single(busyNodes);
        Assert.Equal("ubuntu-hub-01", busyNodes[0].Id);

        var allNodes = await registry.ListNodesAsync();
        Assert.Equal(2, allNodes.Count);
    }

    [Fact]
    public async Task InMemorySessionStore_ShouldTrackSessionsStateHistoryAndPendingPermissions()
    {
        var store = new InMemorySessionStore();

        var session = new AgentSessionDto(
            SessionId: "sess-1",
            NodeId: "ubuntu-hub-01",
            Provider: AgentProvider.Antigravity,
            WorkingDirectory: "/srv/repos/RafeStation",
            State: AgentSessionState.Idle,
            CreatedAtUtc: BaseUtc,
            UpdatedAtUtc: BaseUtc,
            Title: "Host phase");

        await store.SaveSessionAsync(session);
        await store.SaveSessionAsync(session with { State = AgentSessionState.Running, UpdatedAtUtc = BaseUtc.AddSeconds(5) });
        await store.SaveSessionAsync(session with { State = AgentSessionState.WaitingPermission, UpdatedAtUtc = BaseUtc.AddSeconds(10) });

        var history = store.GetStateHistory("sess-1");
        Assert.Equal(3, history.Count);
        Assert.Equal(
            [AgentSessionState.Idle, AgentSessionState.Running, AgentSessionState.WaitingPermission],
            history.Select(h => h.State).ToArray());

        var permission = new PermissionRequestDto(
            RequestId: "perm-1",
            SessionId: "sess-1",
            ToolName: "run_command",
            Description: "Run build",
            CommandOrPath: "dotnet build",
            RequestedAtUtc: BaseUtc.AddSeconds(10));

        await store.AddPendingPermissionAsync(permission);
        Assert.Equal(permission, await store.GetPendingPermissionAsync("sess-1", "perm-1"));
        Assert.Single(await store.GetPendingPermissionsAsync("sess-1"));

        Assert.True(await store.RemovePendingPermissionAsync("sess-1", "perm-1"));
        Assert.Empty(await store.GetPendingPermissionsAsync("sess-1"));

        Assert.True(await store.RemoveSessionAsync("sess-1"));
        Assert.Null(await store.GetSessionAsync("sess-1"));
        Assert.Empty(store.GetStateHistory("sess-1"));
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }
}
