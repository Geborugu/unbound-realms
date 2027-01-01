using SandboxMmo.Server.Benchmarks;
using SandboxMmo.Server.Data;
using SandboxMmo.Server.Net;
using SandboxMmo.Server.Simulation;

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

// Phase 5 Headless Stress Benchmark Mode: `--benchmark [goblins] [followers] [ticks]`
if (args.Contains("--benchmark", StringComparer.OrdinalIgnoreCase))
{
    int idx = Array.FindIndex(args, a => a.Equals("--benchmark", StringComparison.OrdinalIgnoreCase));
    int goblins = idx + 1 < args.Length && int.TryParse(args[idx + 1], out var g) ? g : 1000;
    int followers = idx + 2 < args.Length && int.TryParse(args[idx + 2], out var f) ? f : 100;
    int ticks = idx + 3 < args.Length && int.TryParse(args[idx + 3], out var t) ? t : 120;
    Environment.Exit(StressBenchmarkRunner.Run(dataDir, goblins, followers, ticks));
    return;
}

var builder = WebApplication.CreateBuilder(args);
if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ASPNETCORE_URLS")))
{
    builder.WebHost.UseUrls("http://localhost:5050");
}

bool disablePersistence = args.Contains("--no-save", StringComparer.OrdinalIgnoreCase)
    || Environment.GetEnvironmentVariable("SANDBOX_NO_SAVE") == "1";
bool enableDebugConsole = !args.Contains("--no-debug", StringComparer.OrdinalIgnoreCase);
string? snapshotPath = disablePersistence ? null : Path.Combine(dataDir, "world_snapshot.json");

var catalog = GameDataCatalog.LoadFromDirectory(dataDir);
var serializer = new JsonPacketSerializer();
var gateway = new WebSocketGateway(serializer);
var simulation = new WorldSimulation(catalog, gateway, snapshotPath, spawnStarterPack: true, enableDebugConsole: enableDebugConsole);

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
    archetypes = catalog.Archetypes.Keys,
    persistence = snapshotPath is not null
}));

app.MapPost("/admin/save", () =>
{
    bool ok = simulation.SaveSnapshot();
    return Results.Ok(new { saved = ok, tick = simulation.CurrentTick, entities = simulation.EntityCount });
});

app.MapPost("/admin/reset", () =>
{
    simulation.ResetWorld();
    return Results.Ok(new { reset = true, tick = simulation.CurrentTick, entities = simulation.EntityCount });
});

app.Map("/ws", async (HttpContext ctx) =>
{
    if (!ctx.WebSockets.IsWebSocketRequest)
    {
        ctx.Response.StatusCode = StatusCodes.Status400BadRequest;
        return;
    }

    using var socket = await ctx.WebSockets.AcceptWebSocketAsync();
    string? account = ctx.Request.Query["account"].FirstOrDefault();
    string? name = ctx.Request.Query["name"].FirstOrDefault();
    await gateway.HandleConnectionAsync(socket, ctx.RequestAborted, account, name);
});

app.Lifetime.ApplicationStopping.Register(() =>
{
    try
    {
        if (simulation.SaveSnapshot())
        {
            Console.WriteLine($"[Persistence] Saved world snapshot at tick {simulation.CurrentTick}.");
        }
    }
    catch (Exception ex)
    {
        Console.WriteLine($"[Persistence] Snapshot save error: {ex.Message}");
    }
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
