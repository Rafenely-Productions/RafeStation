using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using RafeStation.Host.Configuration;
using RafeStation.Host.Security;

namespace RafeStation.Tests.Host;

public sealed class BearerTokenAuthenticationMiddlewareTests
{
    private const string ValidToken = "super-secret-rafestation-token-2026";

    [Theory]
    [InlineData("/hubs/station")]
    [InlineData("/hubs/station/negotiate")]
    [InlineData("/api/nodes")]
    public async Task InvokeAsync_WithoutToken_ShouldReturn401AndNotInvokeNext(string path)
    {
        var nextCalled = false;
        var middleware = CreateMiddleware(ValidToken, () => nextCalled = true);
        var context = CreateHttpContext(path);

        await middleware.InvokeAsync(context);

        Assert.False(nextCalled);
        Assert.Equal(StatusCodes.Status401Unauthorized, context.Response.StatusCode);
        Assert.Contains("Bearer", context.Response.Headers.WWWAuthenticate.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Bearer wrong-token")]
    [InlineData("Bearer ")]
    [InlineData("Basic dXNlcjpwYXNz")]
    public async Task InvokeAsync_WithInvalidAuthorizationHeader_ShouldReturn401(string authorizationHeader)
    {
        var nextCalled = false;
        var middleware = CreateMiddleware(ValidToken, () => nextCalled = true);
        var context = CreateHttpContext("/hubs/station");
        context.Request.Headers.Authorization = authorizationHeader;

        await middleware.InvokeAsync(context);

        Assert.False(nextCalled);
        Assert.Equal(StatusCodes.Status401Unauthorized, context.Response.StatusCode);
    }

    [Fact]
    public async Task InvokeAsync_WithInvalidQueryToken_ShouldReturn401()
    {
        var nextCalled = false;
        var middleware = CreateMiddleware(ValidToken, () => nextCalled = true);
        var context = CreateHttpContext("/hubs/station", "?access_token=not-the-right-token");

        await middleware.InvokeAsync(context);

        Assert.False(nextCalled);
        Assert.Equal(StatusCodes.Status401Unauthorized, context.Response.StatusCode);
    }

    [Fact]
    public async Task InvokeAsync_WithInvalidAuthorizationHeaderAndValidQueryToken_ShouldReturn401()
    {
        var nextCalled = false;
        var middleware = CreateMiddleware(ValidToken, () => nextCalled = true);
        var context = CreateHttpContext("/hubs/station", $"?access_token={ValidToken}");
        context.Request.Headers.Authorization = "Bearer wrong-token";

        await middleware.InvokeAsync(context);

        Assert.False(nextCalled);
        Assert.Equal(StatusCodes.Status401Unauthorized, context.Response.StatusCode);
    }

    [Fact]
    public async Task InvokeAsync_WithValidBearerHeader_ShouldInvokeNext()
    {
        var nextCalled = false;
        var middleware = CreateMiddleware(ValidToken, () => nextCalled = true);
        var context = CreateHttpContext("/hubs/station");
        context.Request.Headers.Authorization = $"Bearer {ValidToken}";

        await middleware.InvokeAsync(context);

        Assert.True(nextCalled);
        Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);
    }

    [Fact]
    public async Task InvokeAsync_WithValidAccessTokenQueryString_ShouldInvokeNext()
    {
        var nextCalled = false;
        var middleware = CreateMiddleware(ValidToken, () => nextCalled = true);
        var context = CreateHttpContext("/hubs/station", $"?id=abc123&access_token={ValidToken}");

        await middleware.InvokeAsync(context);

        Assert.True(nextCalled);
        Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);
    }

    [Fact]
    public async Task InvokeAsync_OnHealthEndpointWithoutToken_ShouldAllowPublicAccess()
    {
        var nextCalled = false;
        var middleware = CreateMiddleware(ValidToken, () => nextCalled = true);
        var context = CreateHttpContext("/health");

        await middleware.InvokeAsync(context);

        Assert.True(nextCalled);
        Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);
    }

    [Fact]
    public async Task InvokeAsync_WhenApiTokenNotConfigured_ShouldAllowProtectedEndpoint()
    {
        var nextCalled = false;
        var middleware = CreateMiddleware(apiToken: "", () => nextCalled = true);
        var context = CreateHttpContext("/hubs/station");

        await middleware.InvokeAsync(context);

        Assert.True(nextCalled);
        Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);
    }

    private static BearerTokenAuthenticationMiddleware CreateMiddleware(string? apiToken, Action onNext)
    {
        var options = Options.Create(new HostOptions { ApiToken = apiToken });
        return new BearerTokenAuthenticationMiddleware(
            _ =>
            {
                onNext();
                return Task.CompletedTask;
            },
            options);
    }

    private static DefaultHttpContext CreateHttpContext(string path, string queryString = "")
    {
        var context = new DefaultHttpContext();
        context.Request.Path = path;
        if (!string.IsNullOrEmpty(queryString))
        {
            context.Request.QueryString = new QueryString(queryString);
        }

        context.Response.Body = new MemoryStream();
        return context;
    }
}
