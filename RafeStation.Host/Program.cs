var builder = WebApplication.CreateBuilder(args);

builder.Services.AddSignalR();

var app = builder.Build();

app.MapGet("/health", () => Results.Ok(new { status = "ok", service = "RafeStation.Host" }));

app.Run();

/// <summary>
/// Entry point type exposed for integration testing.
/// </summary>
public partial class Program;
