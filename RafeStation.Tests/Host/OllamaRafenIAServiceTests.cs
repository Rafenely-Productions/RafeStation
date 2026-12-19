using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using RafeStation.Contracts.RafenIA;
using RafeStation.Host.Configuration;
using RafeStation.Host.Services;

namespace RafeStation.Tests.Host;

public sealed class OllamaRafenIAServiceTests
{
    private static readonly DateTimeOffset BaseUtc = new(2026, 12, 9, 19, 15, 0, TimeSpan.Zero);

    [Fact]
    public async Task QueryStreamAsync_WithJsonlChunks_ShouldInjectSystemPromptAndStreamMessages()
    {
        string? capturedBody = null;
        Uri? capturedUri = null;

        var handler = new StubHttpMessageHandler(async (request, ct) =>
        {
            capturedUri = request.RequestUri;
            capturedBody = request.Content is not null
                ? await request.Content.ReadAsStringAsync(ct)
                : null;

            var jsonl = string.Join(
                '\n',
                "{\"model\":\"llama3.2:3b\",\"message\":{\"role\":\"assistant\",\"content\":\"Hola \"},\"done\":false}",
                "{\"model\":\"llama3.2:3b\",\"message\":{\"role\":\"assistant\",\"content\":\"desde RafenIA.\"},\"done\":false}",
                "{\"model\":\"llama3.2:3b\",\"message\":{\"role\":\"assistant\",\"content\":\"\"},\"done\":true}");

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(jsonl, Encoding.UTF8, "application/x-ndjson")
            };
        });

        var service = CreateService(handler);
        var messages = new List<RafenIAMessageDto>();

        await foreach (var message in service.QueryStreamAsync(new RafenIAQueryRequest("¿Estado del servidor?")))
        {
            messages.Add(message);
        }

        Assert.Equal(new Uri("http://127.0.0.1:11434/api/chat"), capturedUri);
        Assert.NotNull(capturedBody);

        using (var payloadDoc = JsonDocument.Parse(capturedBody))
        {
            var root = payloadDoc.RootElement;
            Assert.Equal("llama3.2:3b", root.GetProperty("model").GetString());
            Assert.True(root.GetProperty("stream").GetBoolean());

            var payloadMessages = root.GetProperty("messages");
            Assert.Equal(2, payloadMessages.GetArrayLength());
            Assert.Equal("system", payloadMessages[0].GetProperty("role").GetString());
            Assert.Contains("RafenIA", payloadMessages[0].GetProperty("content").GetString(), StringComparison.Ordinal);
            Assert.Equal("user", payloadMessages[1].GetProperty("role").GetString());
            Assert.Equal("¿Estado del servidor?", payloadMessages[1].GetProperty("content").GetString());
        }

        Assert.Equal(2, messages.Count);
        Assert.Equal("assistant", messages[0].Role);
        Assert.Equal("Hola ", messages[0].Content);
        Assert.Equal("ollama:llama3.2:3b", messages[0].EngineUsed);
        Assert.Equal("desde RafenIA.", messages[1].Content);
        Assert.Equal(BaseUtc, messages[0].TimestampUtc);
    }

    [Theory]
    [InlineData("auto")]
    [InlineData("local")]
    [InlineData("ollama")]
    public async Task QueryAsync_WithRoutingModeAsPreferredEngine_ShouldUseDefaultModelAndPrefixEngineLabel(
        string routingMode)
    {
        string? requestedModel = null;

        var handler = new StubHttpMessageHandler(async (request, ct) =>
        {
            var body = await request.Content!.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(body);
            requestedModel = doc.RootElement.GetProperty("model").GetString();

            var jsonl = "{\"model\":\"llama3.2:3b\",\"message\":{\"role\":\"assistant\",\"content\":\"OK\"},\"done\":true}";
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(jsonl, Encoding.UTF8, "application/x-ndjson")
            };
        });

        var service = CreateService(handler);
        Assert.Equal("ollama", service.ProviderId);
        Assert.Equal("ollama:llama3.2:3b", service.EngineLabel);
        Assert.True(service.IsEnabled);

        var messages = new List<RafenIAMessageDto>();
        await foreach (var message in service.QueryAsync(new RafenIAQueryRequest("Ping", PreferredEngine: routingMode)))
        {
            messages.Add(message);
        }

        Assert.Equal("llama3.2:3b", requestedModel);
        var reply = Assert.Single(messages);
        Assert.Equal("ollama:llama3.2:3b", reply.EngineUsed);
    }

    [Fact]
    public async Task QueryStreamAsync_WhenNetworkFails_ShouldYieldControlledErrorMessage()
    {
        var handler = new StubHttpMessageHandler((_, _) =>
            throw new HttpRequestException("Connection refused"));

        var service = CreateService(handler);
        var messages = new List<RafenIAMessageDto>();

        await foreach (var message in service.QueryStreamAsync(new RafenIAQueryRequest("Diagnóstico")))
        {
            messages.Add(message);
        }

        var errorMessage = Assert.Single(messages);
        Assert.Equal("system", errorMessage.Role);
        Assert.Contains("Ollama", errorMessage.Content, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Connection refused", errorMessage.Content, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task QueryStreamAsync_WhenCancelled_ShouldYieldControlledCancellationMessage()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var handler = new StubHttpMessageHandler((_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        });

        var service = CreateService(handler);
        var messages = new List<RafenIAMessageDto>();

        await foreach (var message in service.QueryStreamAsync(new RafenIAQueryRequest("Hola"), cts.Token))
        {
            messages.Add(message);
        }

        var errorMessage = Assert.Single(messages);
        Assert.Equal("system", errorMessage.Role);
        Assert.Contains("cancelada", errorMessage.Content, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task GetAvailableEnginesAsync_ShouldReturnTagsFromOllamaOrFallbackOnError()
    {
        var successHandler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    "{\"models\":[{\"name\":\"llama3.2:3b\"},{\"name\":\"qwen2.5-coder:7b\"}]}",
                    Encoding.UTF8,
                    "application/json")
            }));

        var successService = CreateService(successHandler);
        var engines = await successService.GetAvailableEnginesAsync();
        Assert.Equal(["llama3.2:3b", "qwen2.5-coder:7b"], engines);

        var failingHandler = new StubHttpMessageHandler((_, _) =>
            throw new HttpRequestException("Ollama offline"));
        var fallbackService = CreateService(failingHandler);
        var fallbackEngines = await fallbackService.GetAvailableEnginesAsync();
        Assert.Equal(["llama3.2:3b"], fallbackEngines);
    }

    private static OllamaRafenIAService CreateService(HttpMessageHandler handler)
    {
        var httpClient = new HttpClient(handler);
        var options = Options.Create(new HostOptions
        {
            OllamaBaseUrl = "http://127.0.0.1:11434",
            DefaultOllamaModel = "llama3.2:3b"
        });

        return new OllamaRafenIAService(
            httpClient,
            options,
            NullLogger<OllamaRafenIAService>.Instance,
            new FixedTimeProvider(BaseUtc));
    }

    private sealed class StubHttpMessageHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            handler(request, cancellationToken);
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }
}
