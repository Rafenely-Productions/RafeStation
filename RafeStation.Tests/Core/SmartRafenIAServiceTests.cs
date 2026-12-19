using System.Runtime.CompilerServices;
using NSubstitute;
using RafeStation.Contracts.RafenIA;
using RafeStation.Core.Abstractions;
using RafeStation.Core.Common;
using RafeStation.Core.Services;

namespace RafeStation.Tests.Core;

public sealed class SmartRafenIAServiceTests
{
    private const string LocalEngine = "ollama:llama3.2:3b";
    private const string CloudEngine = "gemini:gemini-3.5-flash-lite";
    private static readonly DateTimeOffset BaseUtc = new(2026, 12, 19, 15, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan DefaultCooldown = TimeSpan.FromSeconds(60);

    [Theory]
    [InlineData(null, RafenIAEngineMode.Auto)]
    [InlineData("", RafenIAEngineMode.Auto)]
    [InlineData("   ", RafenIAEngineMode.Auto)]
    [InlineData("auto", RafenIAEngineMode.Auto)]
    [InlineData(" AUTO ", RafenIAEngineMode.Auto)]
    [InlineData("unknown-engine", RafenIAEngineMode.Auto)]
    [InlineData("local", RafenIAEngineMode.Local)]
    [InlineData("LOCAL", RafenIAEngineMode.Local)]
    [InlineData(" ollama ", RafenIAEngineMode.Local)]
    [InlineData("cloud", RafenIAEngineMode.Cloud)]
    [InlineData("CLOUD", RafenIAEngineMode.Cloud)]
    [InlineData(" gemini ", RafenIAEngineMode.Cloud)]
    public void RafenIAEngineModes_Parse_ShouldNormalizeAliasesAndFallbackSafely(
        string? raw,
        RafenIAEngineMode expected)
    {
        Assert.Equal(expected, RafenIAEngineModes.Parse(raw));
    }

    [Fact]
    public async Task Auto_WhenCloudHealthy_ShouldReturnCloudResponseWithoutCallingLocal()
    {
        var time = new FakeTimeProvider(BaseUtc);
        var cooldown = new RafenIACloudCooldownTracker(time);
        var local = CreateLocalProvider();
        var cloud = CreateCloudProvider(
            isEnabled: true,
            handler: (_, ct) => YieldAsync(
            [
                new RafenIAMessageDto("assistant", "Estado: ", CloudEngine, time.GetUtcNow()),
                new RafenIAMessageDto("assistant", "óptimo.", CloudEngine, time.GetUtcNow())
            ], ct));

        var sut = CreateRouter(local, cloud, cooldown, time);

        var messages = await CollectAsync(sut.QueryStreamAsync(new RafenIAQueryRequest("Ping", PreferredEngine: "auto")));

        Assert.Equal(2, messages.Count);
        Assert.Equal("Estado: ", messages[0].Content);
        Assert.Equal("óptimo.", messages[1].Content);
        Assert.All(messages, m => Assert.Equal(CloudEngine, m.EngineUsed));
        Assert.False(cooldown.IsInCooldown());

        cloud.Received(1).QueryAsync(Arg.Any<RafenIAQueryRequest>(), Arg.Any<CancellationToken>());
        local.DidNotReceive().QueryAsync(Arg.Any<RafenIAQueryRequest>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("Gemini CLI falló: 503 UNAVAILABLE", false)]
    [InlineData("Gemini CLI falló: 429 RESOURCE_EXHAUSTED", false)]
    [InlineData("Gemini CLI agotó el tiempo de espera (20s).", true)]
    [InlineData("Gemini CLI terminó con código de salida 1.", false)]
    public async Task Auto_WhenCloudFailsBeforeEmittingContent_ShouldActivateCooldownAndFallbackToLocal(
        string failureMessage,
        bool isTimeout)
    {
        var time = new FakeTimeProvider(BaseUtc);
        var cooldown = new RafenIACloudCooldownTracker(time);
        var local = CreateLocalProvider(
            handler: (_, ct) => YieldAsync(
                [new RafenIAMessageDto("assistant", "Respuesta local de respaldo.", LocalEngine, time.GetUtcNow())],
                ct));
        var cloud = CreateCloudProvider(
            isEnabled: true,
            handler: (_, ct) => ThrowBeforeContentAsync(
                new RafenIAProviderException("gemini", failureMessage, isTimeout),
                ct));

        var sut = CreateRouter(local, cloud, cooldown, time);

        var messages = await CollectAsync(sut.QueryStreamAsync(new RafenIAQueryRequest("Estado", PreferredEngine: "auto")));

        var reply = Assert.Single(messages);
        Assert.Equal("assistant", reply.Role);
        Assert.Equal("Respuesta local de respaldo.", reply.Content);
        Assert.Equal($"{LocalEngine} (fallback)", reply.EngineUsed);
        Assert.True(cooldown.IsInCooldown());
        Assert.Equal(DefaultCooldown, cooldown.GetRemainingCooldown());

        cloud.Received(1).QueryAsync(Arg.Any<RafenIAQueryRequest>(), Arg.Any<CancellationToken>());
        local.Received(1).QueryAsync(Arg.Any<RafenIAQueryRequest>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Auto_WhenCloudReturnsEmptyStream_ShouldActivateCooldownAndFallbackToLocal()
    {
        var time = new FakeTimeProvider(BaseUtc);
        var cooldown = new RafenIACloudCooldownTracker(time);
        var local = CreateLocalProvider(
            handler: (_, ct) => YieldAsync(
                [new RafenIAMessageDto("assistant", "Respaldo Ollama.", LocalEngine, time.GetUtcNow())],
                ct));
        var cloud = CreateCloudProvider(
            isEnabled: true,
            handler: (_, ct) => YieldAsync(
                [new RafenIAMessageDto("assistant", "   ", CloudEngine, time.GetUtcNow())],
                ct));

        var sut = CreateRouter(local, cloud, cooldown, time);

        var messages = await CollectAsync(sut.QueryStreamAsync(new RafenIAQueryRequest("Estado", PreferredEngine: "auto")));

        var reply = Assert.Single(messages);
        Assert.Equal("Respaldo Ollama.", reply.Content);
        Assert.Equal($"{LocalEngine} (fallback)", reply.EngineUsed);
        Assert.True(cooldown.IsInCooldown());
        local.Received(1).QueryAsync(Arg.Any<RafenIAQueryRequest>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Auto_WhenInCooldown_ShouldSkipCloudDirectlyAndRecoverAfterCooldownExpires()
    {
        var time = new FakeTimeProvider(BaseUtc);
        var cooldown = new RafenIACloudCooldownTracker(time);
        var cloudAttempts = 0;

        var local = CreateLocalProvider(
            handler: (_, ct) => YieldAsync(
                [new RafenIAMessageDto("assistant", "Local rápido.", LocalEngine, time.GetUtcNow())],
                ct));
        var cloud = CreateCloudProvider(
            isEnabled: true,
            handler: (_, ct) =>
            {
                cloudAttempts++;
                if (cloudAttempts == 1)
                {
                    return ThrowBeforeContentAsync(new RafenIAProviderException("gemini", "503 UNAVAILABLE"), ct);
                }

                return YieldAsync(
                    [new RafenIAMessageDto("assistant", "Cloud recuperado.", CloudEngine, time.GetUtcNow())],
                    ct);
            });

        var sut = CreateRouter(local, cloud, cooldown, time);

        // 1. First Auto call triggers Cloud failure -> activates 60s cooldown and falls back to Local.
        var firstReply = Assert.Single(await CollectAsync(sut.QueryStreamAsync(new RafenIAQueryRequest("Turno 1", "auto"))));
        Assert.Equal($"{LocalEngine} (fallback)", firstReply.EngineUsed);
        Assert.Equal(1, cloudAttempts);
        Assert.True(cooldown.IsInCooldown());

        // 2. Advance 30s (still in cooldown) -> skips Cloud completely (0 new Cloud calls).
        time.Advance(TimeSpan.FromSeconds(30));
        Assert.Equal(TimeSpan.FromSeconds(30), cooldown.GetRemainingCooldown());

        var secondReply = Assert.Single(await CollectAsync(sut.QueryStreamAsync(new RafenIAQueryRequest("Turno 2", "auto"))));
        Assert.Equal("Local rápido.", secondReply.Content);
        Assert.Equal($"{LocalEngine} (fallback)", secondReply.EngineUsed);
        Assert.Equal(1, cloudAttempts);

        // 3. Advance 31s more (past 60s cooldown) -> retries Cloud and recovers.
        time.Advance(TimeSpan.FromSeconds(31));
        Assert.False(cooldown.IsInCooldown());
        Assert.Equal(TimeSpan.Zero, cooldown.GetRemainingCooldown());

        var thirdReply = Assert.Single(await CollectAsync(sut.QueryStreamAsync(new RafenIAQueryRequest("Turno 3", "auto"))));
        Assert.Equal("Cloud recuperado.", thirdReply.Content);
        Assert.Equal(CloudEngine, thirdReply.EngineUsed);
        Assert.Equal(2, cloudAttempts);
    }

    [Fact]
    public async Task Auto_WhenCloudDisabled_ShouldRouteDirectlyToLocalWithFallbackLabel()
    {
        var time = new FakeTimeProvider(BaseUtc);
        var cooldown = new RafenIACloudCooldownTracker(time);
        var local = CreateLocalProvider(
            handler: (_, ct) => YieldAsync(
                [new RafenIAMessageDto("assistant", "Solo Ollama.", LocalEngine, time.GetUtcNow())],
                ct));
        var cloud = CreateCloudProvider(isEnabled: false);

        var sut = CreateRouter(local, cloud, cooldown, time);

        var reply = Assert.Single(await CollectAsync(sut.QueryStreamAsync(new RafenIAQueryRequest("Hola", "auto"))));

        Assert.Equal("Solo Ollama.", reply.Content);
        Assert.Equal($"{LocalEngine} (fallback)", reply.EngineUsed);
        Assert.False(cooldown.IsInCooldown());
        cloud.DidNotReceive().QueryAsync(Arg.Any<RafenIAQueryRequest>(), Arg.Any<CancellationToken>());
        local.Received(1).QueryAsync(Arg.Any<RafenIAQueryRequest>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Auto_WhenCancelledByUser_ShouldPropagateOperationCanceledWithoutCooldownOrFallback()
    {
        var time = new FakeTimeProvider(BaseUtc);
        var cooldown = new RafenIACloudCooldownTracker(time);
        using var cts = new CancellationTokenSource();

        var local = CreateLocalProvider();
        var cloud = CreateCloudProvider(
            isEnabled: true,
            handler: (_, ct) => CancelDuringStreamAsync(cts, ct));

        var sut = CreateRouter(local, cloud, cooldown, time);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await CollectAsync(sut.QueryStreamAsync(new RafenIAQueryRequest("Consulta larga", "auto"), cts.Token));
        });

        Assert.False(cooldown.IsInCooldown());
        local.DidNotReceive().QueryAsync(Arg.Any<RafenIAQueryRequest>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Auto_WhenCloudFailsAfterEmittingContent_ShouldActivateCooldownAndNotFallbackOrMixLocal()
    {
        var time = new FakeTimeProvider(BaseUtc);
        var cooldown = new RafenIACloudCooldownTracker(time);
        var local = CreateLocalProvider(
            handler: (_, ct) => YieldAsync(
                [new RafenIAMessageDto("assistant", "Texto de Ollama que NO debe mezclarse.", LocalEngine, time.GetUtcNow())],
                ct));
        var cloud = CreateCloudProvider(
            isEnabled: true,
            handler: (_, ct) => YieldThenThrowAsync(
                new RafenIAMessageDto("assistant", "Inicio desde Gemini...", CloudEngine, time.GetUtcNow()),
                new RafenIAProviderException("gemini", "503 stream interrupted"),
                ct));

        var sut = CreateRouter(local, cloud, cooldown, time);

        var messages = await CollectAsync(sut.QueryStreamAsync(new RafenIAQueryRequest("Analiza logs", "auto")));

        Assert.Equal(2, messages.Count);
        Assert.Equal("assistant", messages[0].Role);
        Assert.Equal("Inicio desde Gemini...", messages[0].Content);
        Assert.Equal(CloudEngine, messages[0].EngineUsed);

        Assert.Equal("system", messages[1].Role);
        Assert.Contains("503 stream interrupted", messages[1].Content, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(CloudEngine, messages[1].EngineUsed);

        Assert.True(cooldown.IsInCooldown());
        local.DidNotReceive().QueryAsync(Arg.Any<RafenIAQueryRequest>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("local")]
    [InlineData("ollama")]
    [InlineData("LOCAL")]
    [InlineData("  Ollama  ")]
    public async Task LocalMode_ShouldRouteDirectlyToLocalWithoutTouchingCloudOrCooldown(string preferredEngine)
    {
        var time = new FakeTimeProvider(BaseUtc);
        var cooldown = Substitute.For<IRafenIACloudCooldownTracker>();
        var local = CreateLocalProvider(
            handler: (_, ct) => YieldAsync(
                [new RafenIAMessageDto("assistant", "Directo local.", LocalEngine, time.GetUtcNow())],
                ct));
        var cloud = CreateCloudProvider(isEnabled: true);

        var sut = CreateRouter(local, cloud, cooldown, time);

        var reply = Assert.Single(await CollectAsync(
            sut.QueryStreamAsync(new RafenIAQueryRequest("Ping", PreferredEngine: preferredEngine))));

        Assert.Equal("Directo local.", reply.Content);
        Assert.Equal(LocalEngine, reply.EngineUsed);
        Assert.DoesNotContain("(fallback)", reply.EngineUsed, StringComparison.OrdinalIgnoreCase);

        cloud.DidNotReceive().QueryAsync(Arg.Any<RafenIAQueryRequest>(), Arg.Any<CancellationToken>());
        cooldown.DidNotReceive().IsInCooldown();
        cooldown.DidNotReceive().RecordFailure(Arg.Any<TimeSpan>());
        local.Received(1).QueryAsync(Arg.Any<RafenIAQueryRequest>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("cloud")]
    [InlineData("gemini")]
    [InlineData("CLOUD")]
    [InlineData("  Gemini  ")]
    public async Task CloudMode_WhenHealthy_ShouldRouteDirectlyToCloud(string preferredEngine)
    {
        var time = new FakeTimeProvider(BaseUtc);
        var cooldown = new RafenIACloudCooldownTracker(time);
        var local = CreateLocalProvider();
        var cloud = CreateCloudProvider(
            isEnabled: true,
            handler: (_, ct) => YieldAsync(
                [new RafenIAMessageDto("assistant", "Directo Gemini.", CloudEngine, time.GetUtcNow())],
                ct));

        var sut = CreateRouter(local, cloud, cooldown, time);

        var reply = Assert.Single(await CollectAsync(
            sut.QueryStreamAsync(new RafenIAQueryRequest("Ping", PreferredEngine: preferredEngine))));

        Assert.Equal("Directo Gemini.", reply.Content);
        Assert.Equal(CloudEngine, reply.EngineUsed);
        Assert.False(cooldown.IsInCooldown());
        local.DidNotReceive().QueryAsync(Arg.Any<RafenIAQueryRequest>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task CloudMode_WhenDisabled_ShouldEmitControlledErrorWithoutFallingBackToLocal()
    {
        var time = new FakeTimeProvider(BaseUtc);
        var cooldown = new RafenIACloudCooldownTracker(time);
        var local = CreateLocalProvider();
        var cloud = CreateCloudProvider(isEnabled: false);

        var sut = CreateRouter(local, cloud, cooldown, time);

        var error = Assert.Single(await CollectAsync(
            sut.QueryStreamAsync(new RafenIAQueryRequest("Hola", PreferredEngine: "cloud"))));

        Assert.Equal("system", error.Role);
        Assert.Contains("deshabilitado", error.Content, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(CloudEngine, error.EngineUsed);
        Assert.False(cooldown.IsInCooldown());

        cloud.DidNotReceive().QueryAsync(Arg.Any<RafenIAQueryRequest>(), Arg.Any<CancellationToken>());
        local.DidNotReceive().QueryAsync(Arg.Any<RafenIAQueryRequest>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task CloudMode_WhenCloudFails_ShouldRecordCooldownAndEmitErrorWithoutFallingBackToLocal()
    {
        var time = new FakeTimeProvider(BaseUtc);
        var cooldown = new RafenIACloudCooldownTracker(time);
        var local = CreateLocalProvider();
        var cloud = CreateCloudProvider(
            isEnabled: true,
            handler: (_, ct) => ThrowBeforeContentAsync(
                new RafenIAProviderException("gemini", "429 RESOURCE_EXHAUSTED"),
                ct));

        var sut = CreateRouter(local, cloud, cooldown, time);

        var error = Assert.Single(await CollectAsync(
            sut.QueryStreamAsync(new RafenIAQueryRequest("Hola", PreferredEngine: "gemini"))));

        Assert.Equal("system", error.Role);
        Assert.Contains("429 RESOURCE_EXHAUSTED", error.Content, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(CloudEngine, error.EngineUsed);
        Assert.True(cooldown.IsInCooldown());

        local.DidNotReceive().QueryAsync(Arg.Any<RafenIAQueryRequest>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("desconocido")]
    public async Task PreferredEngine_NullEmptyOrUnknown_ShouldNormalizeToAuto(string? preferredEngine)
    {
        var time = new FakeTimeProvider(BaseUtc);
        var cooldown = new RafenIACloudCooldownTracker(time);
        var local = CreateLocalProvider();
        var cloud = CreateCloudProvider(
            isEnabled: true,
            handler: (_, ct) => YieldAsync(
                [new RafenIAMessageDto("assistant", "Vía Auto -> Cloud.", CloudEngine, time.GetUtcNow())],
                ct));

        var sut = CreateRouter(local, cloud, cooldown, time);

        var reply = Assert.Single(await CollectAsync(
            sut.QueryStreamAsync(new RafenIAQueryRequest("Hola", PreferredEngine: preferredEngine))));

        Assert.Equal(CloudEngine, reply.EngineUsed);
        cloud.Received(1).QueryAsync(Arg.Any<RafenIAQueryRequest>(), Arg.Any<CancellationToken>());
        local.DidNotReceive().QueryAsync(Arg.Any<RafenIAQueryRequest>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public void CooldownTracker_ResetAndConcurrentRecordFailure_ShouldBeThreadSafe()
    {
        var time = new FakeTimeProvider(BaseUtc);
        var tracker = new RafenIACloudCooldownTracker(time);

        Parallel.For(0, 32, i =>
        {
            tracker.RecordFailure(TimeSpan.FromSeconds(10 + i));
        });

        Assert.True(tracker.IsInCooldown());
        Assert.Equal(TimeSpan.FromSeconds(41), tracker.GetRemainingCooldown());

        tracker.Reset();
        Assert.False(tracker.IsInCooldown());
        Assert.Equal(TimeSpan.Zero, tracker.GetRemainingCooldown());
    }

    [Fact]
    public async Task GetAvailableEnginesAsync_ShouldReturnEnabledProviderLabels()
    {
        var time = new FakeTimeProvider(BaseUtc);
        var cooldown = new RafenIACloudCooldownTracker(time);
        var local = CreateLocalProvider(isEnabled: true);
        var cloud = CreateCloudProvider(isEnabled: true);

        var bothEnabled = CreateRouter(local, cloud, cooldown, time);
        Assert.Equal([CloudEngine, LocalEngine], await bothEnabled.GetAvailableEnginesAsync());

        var cloudDisabled = CreateRouter(local, CreateCloudProvider(isEnabled: false), cooldown, time);
        Assert.Equal([LocalEngine], await cloudDisabled.GetAvailableEnginesAsync());
    }

    private static SmartRafenIAService CreateRouter(
        IRafenIALocalProvider local,
        IRafenIACloudProvider cloud,
        IRafenIACloudCooldownTracker cooldown,
        FakeTimeProvider time) =>
        new(local, cloud, cooldown, new RafenIARoutingOptions(DefaultCooldown), time);

    private static IRafenIALocalProvider CreateLocalProvider(
        bool isEnabled = true,
        Func<RafenIAQueryRequest, CancellationToken, IAsyncEnumerable<RafenIAMessageDto>>? handler = null)
    {
        var provider = Substitute.For<IRafenIALocalProvider>();
        provider.ProviderId.Returns("ollama");
        provider.EngineLabel.Returns(LocalEngine);
        provider.IsEnabled.Returns(isEnabled);

        if (handler is not null)
        {
            provider.QueryAsync(Arg.Any<RafenIAQueryRequest>(), Arg.Any<CancellationToken>())
                .Returns(ci => handler(ci.ArgAt<RafenIAQueryRequest>(0), ci.ArgAt<CancellationToken>(1)));
        }

        return provider;
    }

    private static IRafenIACloudProvider CreateCloudProvider(
        bool isEnabled = true,
        Func<RafenIAQueryRequest, CancellationToken, IAsyncEnumerable<RafenIAMessageDto>>? handler = null)
    {
        var provider = Substitute.For<IRafenIACloudProvider>();
        provider.ProviderId.Returns("gemini");
        provider.EngineLabel.Returns(CloudEngine);
        provider.IsEnabled.Returns(isEnabled);

        if (handler is not null)
        {
            provider.QueryAsync(Arg.Any<RafenIAQueryRequest>(), Arg.Any<CancellationToken>())
                .Returns(ci => handler(ci.ArgAt<RafenIAQueryRequest>(0), ci.ArgAt<CancellationToken>(1)));
        }

        return provider;
    }

    private static async Task<List<RafenIAMessageDto>> CollectAsync(IAsyncEnumerable<RafenIAMessageDto> stream)
    {
        var list = new List<RafenIAMessageDto>();
        await foreach (var item in stream)
        {
            list.Add(item);
        }

        return list;
    }

    private static async IAsyncEnumerable<RafenIAMessageDto> YieldAsync(
        IEnumerable<RafenIAMessageDto> items,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await Task.Yield();
        foreach (var item in items)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return item;
        }
    }

    private static async IAsyncEnumerable<RafenIAMessageDto> ThrowBeforeContentAsync(
        Exception exception,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        throw exception;
#pragma warning disable CS0162
        yield break;
#pragma warning restore CS0162
    }

    private static async IAsyncEnumerable<RafenIAMessageDto> YieldThenThrowAsync(
        RafenIAMessageDto firstChunk,
        Exception exception,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        yield return firstChunk;
        await Task.Yield();
        throw exception;
    }

    private static async IAsyncEnumerable<RafenIAMessageDto> CancelDuringStreamAsync(
        CancellationTokenSource cts,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await cts.CancelAsync();
        cancellationToken.ThrowIfCancellationRequested();
        yield break;
    }
}
