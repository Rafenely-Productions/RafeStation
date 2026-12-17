using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Rafenely.UI.Foundation;
using Rafenely.UI.Foundation.Abstractions;
using RafeStation.Client.Pages;
using RafeStation.Client.Services;
using RafeStation.Contracts.Nodes;
using RafeStation.Contracts.Sessions;

namespace RafeStation.Tests.Client;

public sealed class StationHomeTests : BunitContext
{
    [Fact]
    public void StationHome_ShouldRenderConnectionStatusNodesAndAllSessionStateBadges()
    {
        var now = DateTimeOffset.UtcNow;
        var stationClient = Substitute.For<IStationClient>();
        stationClient.State.Returns(StationConnectionState.Connected);
        stationClient.HostUrl.Returns("http://rafestation-hub-vnjh-1501:5050");

        stationClient.GetNodesAsync(Arg.Any<CancellationToken>()).Returns(
        [
            new NodeInfoDto("ubuntu-hub", "Ubuntu 24/7", NodeKind.LinuxHub, "10.0.0.10", NodeStatus.Online, now, ["agy", "ollama"]),
            new NodeInfoDto("macbook-air", "MacBook Air", NodeKind.MacNode, "10.0.0.11", NodeStatus.Busy, now, ["xcode", "dotnet"])
        ]);

        stationClient.GetSessionsAsync(Arg.Any<CancellationToken>()).Returns(
        [
            new AgentSessionDto("sess-idle", "ubuntu-hub", AgentProvider.Antigravity, "/srv/a", AgentSessionState.Idle, now, now.AddMinutes(1), "Idle Task"),
            new AgentSessionDto("sess-run", "ubuntu-hub", AgentProvider.Antigravity, "/srv/b", AgentSessionState.Running, now, now.AddMinutes(2), "Running Task"),
            new AgentSessionDto("sess-perm", "ubuntu-hub", AgentProvider.ClaudeCode, "/srv/c", AgentSessionState.WaitingPermission, now, now.AddMinutes(3), "Permission Task"),
            new AgentSessionDto("sess-done", "macbook-air", AgentProvider.Codex, "/srv/d", AgentSessionState.Completed, now, now.AddMinutes(4), "Completed Task"),
            new AgentSessionDto("sess-err", "macbook-air", AgentProvider.CustomCli, "/srv/e", AgentSessionState.Faulted, now, now.AddMinutes(5), "Faulted Task", LastError: "Process exited")
        ]);

        Services.AddRafenelyUI();
        Services.AddSingleton(stationClient);

        var cut = Render<StationHome>();

        Assert.Equal("Connected", cut.Find("[data-connection-state]").GetAttribute("data-connection-state"));
        Assert.Equal("2", cut.Find("[data-testid='nodes-count']").TextContent.Trim());
        Assert.Equal("5", cut.Find("[data-testid='sessions-count']").TextContent.Trim());

        Assert.Contains("Ubuntu 24/7", cut.Markup);
        Assert.Contains("MacBook Air", cut.Markup);
        Assert.Contains("ollama", cut.Markup);

        foreach (var state in Enum.GetValues<AgentSessionState>())
        {
            var badge = cut.Find($"[data-session-state='{state}']");
            Assert.Equal(state.ToString(), badge.TextContent.Trim());
        }

        Assert.Contains("Process exited", cut.Markup);
    }

    [Fact]
    public async Task StationHome_CreateSessionForm_ShouldCreateSessionAndNavigateToSessionConsole()
    {
        var now = DateTimeOffset.UtcNow;
        var stationClient = Substitute.For<IStationClient>();
        stationClient.State.Returns(StationConnectionState.Connected);

        stationClient.GetNodesAsync(Arg.Any<CancellationToken>()).Returns(
        [
            new NodeInfoDto("ubuntu-hub", "Ubuntu 24/7", NodeKind.LinuxHub, "10.0.0.10", NodeStatus.Online, now, ["agy"])
        ]);
        stationClient.GetSessionsAsync(Arg.Any<CancellationToken>()).Returns([]);

        var createdSession = new AgentSessionDto(
            SessionId: "sess-created-42",
            NodeId: "ubuntu-hub",
            Provider: AgentProvider.Antigravity,
            WorkingDirectory: "/home/ubuntu/workspace",
            State: AgentSessionState.Running,
            CreatedAtUtc: now,
            UpdatedAtUtc: now,
            Title: "Despliegue Nocturno");

        stationClient
            .CreateSessionAsync(Arg.Any<CreateSessionRequest>(), Arg.Any<CancellationToken>())
            .Returns(createdSession);

        Services.AddRafenelyUI();
        Services.AddSingleton(stationClient);

        var cut = Render<StationHome>();

        cut.Find("[data-testid='create-session-workdir']").Input("/home/ubuntu/workspace");
        cut.Find("[data-testid='create-session-title']").Input("Despliegue Nocturno");
        cut.Find("[data-testid='create-session-prompt']").Input("Verifica estado de Docker");

        await cut.Find("[data-testid='create-session-form']").SubmitAsync();

        await stationClient.Received(1).CreateSessionAsync(
            Arg.Is<CreateSessionRequest>(r =>
                r.NodeId == "ubuntu-hub" &&
                r.Provider == AgentProvider.Antigravity &&
                r.WorkingDirectory == "/home/ubuntu/workspace" &&
                r.Title == "Despliegue Nocturno" &&
                r.InitialPrompt == "Verifica estado de Docker"),
            Arg.Any<CancellationToken>());

        var navigation = Services.GetRequiredService<NavigationManager>();
        Assert.EndsWith("/session/sess-created-42", navigation.Uri, StringComparison.Ordinal);

        var feedback = Services.GetRequiredService<IAppFeedbackService>();
        Assert.Contains(feedback.ActiveToasts, t => t.Level == ToastLevel.Success);
    }
}
