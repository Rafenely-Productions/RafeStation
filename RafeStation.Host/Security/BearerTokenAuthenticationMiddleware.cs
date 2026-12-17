using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using HostOptions = RafeStation.Host.Configuration.HostOptions;

namespace RafeStation.Host.Security;

/// <summary>
/// Middleware that protects SignalR hubs and API endpoints with a shared Bearer token,
/// accepting tokens via the <c>Authorization: Bearer &lt;token&gt;</c> header or the
/// <c>?access_token=&lt;token&gt;</c> query string required by SignalR WebSockets while keeping <c>/health</c> public.
/// </summary>
public sealed class BearerTokenAuthenticationMiddleware
{
    private const string HealthEndpointPath = "/health";
    private const string BearerPrefix = "Bearer ";
    private const string AccessTokenQueryKey = "access_token";

    private readonly RequestDelegate _next;
    private readonly IOptions<HostOptions> _options;

    /// <summary>
    /// Initializes a new instance of the <see cref="BearerTokenAuthenticationMiddleware"/> class.
    /// </summary>
    /// <param name="next">Next middleware in the ASP.NET Core request pipeline.</param>
    /// <param name="options">Host configuration providing the configured <see cref="HostOptions.ApiToken"/>.</param>
    public BearerTokenAuthenticationMiddleware(
        RequestDelegate next,
        IOptions<HostOptions> options)
    {
        ArgumentNullException.ThrowIfNull(next);
        ArgumentNullException.ThrowIfNull(options);

        _next = next;
        _options = options;
    }

    /// <summary>
    /// Validates the incoming HTTP request token before forwarding to downstream endpoints.
    /// </summary>
    /// <param name="context">Current HTTP request context.</param>
    public async Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (IsPublicHealthEndpoint(context.Request.Path))
        {
            await _next(context);
            return;
        }

        var expectedToken = _options.Value.ApiToken;
        if (string.IsNullOrWhiteSpace(expectedToken))
        {
            await _next(context);
            return;
        }

        var providedToken = ExtractToken(context.Request);
        if (string.IsNullOrEmpty(providedToken) || !TokensMatchConstantTime(expectedToken, providedToken))
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            context.Response.Headers.WWWAuthenticate = "Bearer realm=\"RafeStation\"";
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync("{\"error\":\"Unauthorized\"}", context.RequestAborted);
            return;
        }

        await _next(context);
    }

    private static bool IsPublicHealthEndpoint(PathString path) =>
        path.Equals(HealthEndpointPath, StringComparison.OrdinalIgnoreCase);

    private static string? ExtractToken(HttpRequest request)
    {
        if (request.Headers.TryGetValue("Authorization", out var authorizationValues) &&
            authorizationValues.Count > 0)
        {
            var headerValue = authorizationValues[0];
            if (!string.IsNullOrEmpty(headerValue) &&
                headerValue.StartsWith(BearerPrefix, StringComparison.OrdinalIgnoreCase))
            {
                var token = headerValue[BearerPrefix.Length..].Trim();
                return string.IsNullOrEmpty(token) ? null : token;
            }

            // Authorization header was explicitly supplied in a non-Bearer format; do not fall back to query string.
            return null;
        }

        if (request.Query.TryGetValue(AccessTokenQueryKey, out var queryTokenValues) &&
            queryTokenValues.Count > 0)
        {
            var queryToken = queryTokenValues[0]?.Trim();
            return string.IsNullOrEmpty(queryToken) ? null : queryToken;
        }

        return null;
    }

    private static bool TokensMatchConstantTime(string expectedToken, string providedToken)
    {
        var expectedHash = SHA256.HashData(Encoding.UTF8.GetBytes(expectedToken));
        var providedHash = SHA256.HashData(Encoding.UTF8.GetBytes(providedToken));
        return CryptographicOperations.FixedTimeEquals(expectedHash, providedHash);
    }
}
