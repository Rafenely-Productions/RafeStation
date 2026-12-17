using System.Runtime.CompilerServices;
using System.Text.Json;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Rafenely.UI.Foundation;
using Rafenely.UI.Foundation.Abstractions;
using RafeStation.Client.Pages;
using RafeStation.Client.Services;
using RafeStation.Contracts.Events;
using RafeStation.Contracts.Sessions;

namespace RafeStation.Tests.Client;

public sealed class SessionConsoleTests : BunitContext
{
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    [Fact]
    public void SessionConsole_ShouldRenderDifferentiatedAgentEventsIncludingCollapsibleThought()
    {
        var now = DateTimeOffset.UtcNow;
        var stationClient = Substitute.For<IStationClient>();
        stationClient.State.Returns(StationConnectionState.Connected);
        stationClient.GetSessionsAsync(Arg.Any<CancellationToken>()).Returns(
        [
            new AgentSessionDto("sess-1", "ubuntu-hub", AgentProvider.Antigravity, "/srv/app", AgentSessionState.Running, now, now, "Inspect Host")
        ]);

        var events = new[]
        {
            new AgentEventDto("sess-1", 1, AgentEventKind.ThoughtDelta, "Analizando ", now),
            new AgentEventDto("sess-1", 2, AgentEventKind.ThoughtDelta, "servicios...", now),
            new AgentEventDto("sess-1", 3, AgentEventKind.ToolCall, "run_command: systemctl status", now),
            new AgentEventDto("sess-1", 4, AgentEventKind.TerminalOutput, "active (running)\n", now),
            new AgentEventDto("sess-1", 5, AgentEventKind.TextDelta, "Todo ", now),
            new AgentEventDto("sess-1", 6, AgentEventKind.TextDelta, "operativo.", now),
            new AgentEventDto("sess-1", 7, AgentEventKind.TurnCompleted, "end_turn", now),
            new AgentEventDto("sess-1", 8, AgentEventKind.Error, "Advertencia menor", now)
        };

        stationClient
            .StreamSessionEventsAsync("sess-1", Arg.Any<CancellationToken>())
            .Returns(_ => YieldItemsAsync(events));

        Services.AddRafenelyUI();
        Services.AddSingleton(stationClient);

        var cut = Render<SessionConsole>(p => p.Add(x => x.SessionId, "sess-1"));

        cut.WaitForAssertion(() =>
        {
            var thoughtDetails = cut.Find("details[data-event-kind='ThoughtDelta']");
            Assert.Contains("Analizando servicios...", thoughtDetails.TextContent);

            Assert.Contains("run_command: systemctl status", cut.Find("[data-event-kind='ToolCall']").TextContent);
            Assert.Contains("active (running)", cut.Find("[data-event-kind='TerminalOutput']").TextContent);
            Assert.Contains("Todo operativo.", cut.Find("[data-event-kind='TextDelta']").TextContent);
            Assert.Contains("end_turn", cut.Find("[data-event-kind='TurnCompleted']").TextContent);
            Assert.Contains("Advertencia menor", cut.Find("[data-event-kind='Error']").TextContent);
        });
    }

    [Fact]
    public async Task SessionConsole_PermissionCards_ShouldHandleApproveApproveForSessionAndDeny()
    {
        var now = DateTimeOffset.UtcNow;
        var stationClient = Substitute.For<IStationClient>();
        stationClient.State.Returns(StationConnectionState.Connected);
        stationClient.GetSessionsAsync(Arg.Any<CancellationToken>()).Returns([]);

        var perm1 = new PermissionRequestDto("perm-1", "sess-perm", "run_command", "Ejecutar diagnóstico", "uptime", now);
        var perm2 = new PermissionRequestDto("perm-2", "sess-perm", "write_file", "Actualizar config", "/etc/app.json", now);
        var perm3 = new PermissionRequestDto("perm-3", "sess-perm", "delete_file", "Eliminar caché", "rm -rf /tmp/cache", now);

        var events = new[]
        {
            new AgentEventDto("sess-perm", 1, AgentEventKind.PermissionRequired, JsonSerializer.Serialize(perm1, WebJson), now),
            new AgentEventDto("sess-perm", 2, AgentEventKind.PermissionRequired, JsonSerializer.Serialize(perm2, WebJson), now),
            new AgentEventDto("sess-perm", 3, AgentEventKind.PermissionRequired, JsonSerializer.Serialize(perm3, WebJson), now)
        };

        stationClient
            .StreamSessionEventsAsync("sess-perm", Arg.Any<CancellationToken>())
            .Returns(_ => YieldItemsAsync(events));

        Services.AddRafenelyUI();
        Services.AddSingleton(stationClient);

        var cut = Render<SessionConsole>(p => p.Add(x => x.SessionId, "sess-perm"));

        cut.WaitForAssertion(() => Assert.Equal(3, cut.FindAll("[data-event-kind='PermissionRequired']").Count));

        await cut.Find("[data-permission-id='perm-1'] [data-permission-action='approve']").ClickAsync();
        await cut.Find("[data-permission-id='perm-2'] [data-permission-action='approve-session']").ClickAsync();
        await cut.Find("[data-permission-id='perm-3'] [data-permission-action='deny']").ClickAsync();

        await stationClient.Received(1).ResolvePermissionAsync(
            new PermissionDecisionRequest("sess-perm", "perm-1", Approved: true, RememberForSession: false),
            Arg.Any<CancellationToken>());

        await stationClient.Received(1).ResolvePermissionAsync(
            new PermissionDecisionRequest("sess-perm", "perm-2", Approved: true, RememberForSession: true),
            Arg.Any<CancellationToken>());

        await stationClient.Received(1).ResolvePermissionAsync(
            new PermissionDecisionRequest("sess-perm", "perm-3", Approved: false, RememberForSession: false),
            Arg.Any<CancellationToken>());

        Assert.Equal("approved", cut.Find("[data-permission-id='perm-1'] [data-permission-status]").GetAttribute("data-permission-status"));
        Assert.Equal("approved-session", cut.Find("[data-permission-id='perm-2'] [data-permission-status]").GetAttribute("data-permission-status"));
        Assert.Equal("denied", cut.Find("[data-permission-id='perm-3'] [data-permission-status]").GetAttribute("data-permission-status"));

        var feedback = Services.GetRequiredService<IAppFeedbackService>();
        Assert.Contains(feedback.ActiveToasts, t => t.Level == ToastLevel.Success);
        Assert.Contains(feedback.ActiveToasts, t => t.Level == ToastLevel.Warning);
    }

    [Fact]
    public async Task SessionConsole_CancelTurnAndSendPrompt_ShouldCallClientAndEmitFeedback()
    {
        var now = DateTimeOffset.UtcNow;
        var stationClient = Substitute.For<IStationClient>();
        stationClient.State.Returns(StationConnectionState.Connected);
        stationClient.GetSessionsAsync(Arg.Any<CancellationToken>()).Returns(
        [
            new AgentSessionDto("sess-ctrl", "ubuntu-hub", AgentProvider.Antigravity, "/srv", AgentSessionState.Running, now, now, "Control")
        ]);
        stationClient
            .StreamSessionEventsAsync("sess-ctrl", Arg.Any<CancellationToken>())
            .Returns(_ => YieldItemsAsync(Array.Empty<AgentEventDto>()));

        Services.AddRafenelyUI();
        Services.AddSingleton(stationClient);

        var cut = Render<SessionConsole>(p => p.Add(x => x.SessionId, "sess-ctrl"));

        await cut.Find("[data-testid='cancel-turn-btn']").ClickAsync();
        await stationClient.Received(1).CancelTurnAsync("sess-ctrl", Arg.Any<CancellationToken>());

        cut.Find("[data-testid='prompt-input']").Input("Genera resumen del sistema");
        await cut.Find("[data-testid='prompt-form']").SubmitAsync();

        await stationClient.Received(1).SendPromptAsync(
            Arg.Is<SendPromptRequest>(r => r.SessionId == "sess-ctrl" && r.Prompt == "Genera resumen del sistema"),
            Arg.Any<CancellationToken>());

        Assert.Contains("Genera resumen del sistema", cut.Find("[data-event-kind='UserPrompt']").TextContent);

        var feedback = Services.GetRequiredService<IAppFeedbackService>();
        Assert.Contains(feedback.ActiveToasts, t => t.Level == ToastLevel.Info);
        Assert.Contains(feedback.ActiveToasts, t => t.Level == ToastLevel.Success);
    }

    private static async IAsyncEnumerable<T> YieldItemsAsync<T>(
        IEnumerable<T> items,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await Task.Yield();
        foreach (var item in items)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return item;
        }
    }
}
