using Microsoft.Extensions.Options;
using RafeStation.Core.Abstractions;
using RafeStation.Host.Configuration;
using RafeStation.Host.Hubs;
using RafeStation.Host.Security;
using HostOptions = RafeStation.Host.Configuration.HostOptions;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddRafeStationHost(builder.Configuration);

var app = builder.Build();

app.UseMiddleware<BearerTokenAuthenticationMiddleware>();

app.MapGet("/health", async (
    INodeRegistry nodeRegistry,
    IOptions<HostOptions> hostOptions,
    TimeProvider timeProvider,
    CancellationToken cancellationToken) =>
{
    var nodeId = hostOptions.Value.GetEffectiveNodeId();
    var localNode = await nodeRegistry.GetNodeAsync(nodeId, cancellationToken);
    var timestampUtc = timeProvider.GetUtcNow();

    return Results.Ok(new
    {
        status = "ok",
        service = "RafeStation.Host",
        timestampUtc,
        node = localNode is null
            ? null
            : new
            {
                id = localNode.Id,
                name = localNode.Name,
                kind = localNode.Kind.ToString(),
                status = localNode.Status.ToString(),
                lastSeenUtc = localNode.LastSeenUtc
            }
    });
});

app.MapHub<StationHub>("/hubs/station");

app.Run();

/// <summary>
/// Entry point type exposed for integration testing.
/// </summary>
public partial class Program;
