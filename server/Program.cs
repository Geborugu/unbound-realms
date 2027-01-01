using SandboxMmo.Server.Data;
using SandboxMmo.Server.Net;
using SandboxMmo.Server.Simulation;

var builder = WebApplication.CreateBuilder(args);
if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ASPNETCORE_URLS")))
{
    builder.WebHost.UseUrls("http://localhost:5050");
}

// Resolve shared /data directory from repo root
var dataDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "data"));
if (!Directory.Exists(dataDir))
{
    dataDir = Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), "..", "data"));
}
if (!Directory.Exists(dataDir))
{
    dataDir = Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), "data"));
}

var catalog = GameDataCatalog.LoadFromDirectory(dataDir);
var serializer = new JsonPacketSerializer();
var gateway = new WebSocketGateway(serializer);
var simulation = new WorldSimulation(catalog, gateway);

builder.Services.AddSingleton(catalog);
builder.Services.AddSingleton<IPacketSerializer>(serializer);
builder.Services.AddSingleton(gateway);
builder.Services.AddSingleton(simulation);
builder.Services.AddHostedService<WorldTickHostedService>();

var app = builder.Build();
app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(20) });

app.MapGet("/health", () => Results.Ok(new
{
    status = "ok",
    tick = simulation.CurrentTick,
    entities = simulation.EntityCount,
    archetypes = catalog.Archetypes.Keys
}));

app.Map("/ws", async (HttpContext ctx) =>
{
    if (!ctx.WebSockets.IsWebSocketRequest)
    {
        ctx.Response.StatusCode = StatusCodes.Status400BadRequest;
        return;
    }

    using var socket = await ctx.WebSockets.AcceptWebSocketAsync();
    await gateway.HandleConnectionAsync(socket, ctx.RequestAborted);
});

app.Run();

public sealed class WorldTickHostedService : BackgroundService
{
    private readonly WorldSimulation _simulation;
    private readonly ILogger<WorldTickHostedService> _logger;

    public WorldTickHostedService(WorldSimulation simulation, ILogger<WorldTickHostedService> logger)
    {
        _simulation = simulation;
        _logger = logger;
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // High-precision Stopwatch fixed-timestep loop eliminates Windows 15.6ms PeriodicTimer jitter
        return Task.Factory.StartNew(() =>
        {
            _logger.LogInformation("SandboxMmo server simulation started at {Hz} Hz.", WorldSimulation.TickRateHz);
            double tickMs = 1000.0 / WorldSimulation.TickRateHz;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            double nextTickMs = sw.Elapsed.TotalMilliseconds;

            while (!stoppingToken.IsCancellationRequested)
            {
                double now = sw.Elapsed.TotalMilliseconds;
                if (now >= nextTickMs)
                {
                    _simulation.Step();
                    nextTickMs += tickMs;
                    // Prevent spiral of death if paused/debugged
                    if (now - nextTickMs > tickMs * 4)
                    {
                        nextTickMs = now + tickMs;
                    }
                }
                else
                {
                    double remaining = nextTickMs - now;
                    if (remaining > 3.0)
                    {
                        Thread.Sleep((int)(remaining - 2.0));
                    }
                    else
                    {
                        Thread.SpinWait(200);
                    }
                }
            }
            _logger.LogInformation("SandboxMmo server simulation stopped.");
        }, stoppingToken, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }
}
