using System.Diagnostics;
using System.Runtime.InteropServices;
using SandboxMmo.Server.Data;
using SandboxMmo.Server.Net;
using SandboxMmo.Server.Simulation;
using SandboxMmo.Server.Simulation.Ai;

namespace SandboxMmo.Server.Benchmarks;

public static class StressBenchmarkRunner
{
    public static int Run(string dataDir, int goblins = 1000, int followers = 100, int ticks = 120)
    {
        Console.WriteLine("=====================================================================");
        Console.WriteLine($" UNBOUND REALMS — HEADLESS STRESS BENCHMARK ({goblins} Goblins + {followers} Lua)");
        Console.WriteLine("=====================================================================");

        int socialBytes = Marshal.SizeOf<SocialRecord>();
        int episodeBytes = Marshal.SizeOf<EpisodicMemory>();
        Console.WriteLine($"Struct Sizes: SocialRecord={socialBytes}B (x16={socialBytes * 16}B), EpisodicMemory={episodeBytes}B (x16={episodeBytes * 16}B)");

        var catalog = GameDataCatalog.LoadFromDirectory(dataDir);
        var serializer = new JsonPacketSerializer();
        var gateway = new WebSocketGateway(serializer);

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        long memBefore = GC.GetTotalMemory(true);

        var swSpawn = Stopwatch.StartNew();
        var sim = new WorldSimulation(catalog, gateway, snapshotPath: null, spawnStarterPack: false);
        sim.SpawnStressPopulation(goblins, followers);
        swSpawn.Stop();

        GC.Collect();
        long memAfterSpawn = GC.GetTotalMemory(true);
        double ramUsedMb = (memAfterSpawn - memBefore) / (1024.0 * 1024.0);
        double totalManagedMb = memAfterSpawn / (1024.0 * 1024.0);

        Console.WriteLine($"Spawned {sim.EntityCount} entities in {swSpawn.ElapsedMilliseconds} ms");
        Console.WriteLine($"Delta Managed RAM: {ramUsedMb:F2} MB | Total Managed Heap: {totalManagedMb:F2} MB");

        // Warmup 10 ticks for JIT & MoonSharp hot paths
        for (int i = 0; i < 10; i++)
        {
            sim.Step();
        }

        var tickSamplesMs = new double[ticks];
        var swTick = new Stopwatch();
        for (int i = 0; i < ticks; i++)
        {
            swTick.Restart();
            sim.Step();
            swTick.Stop();
            tickSamplesMs[i] = swTick.Elapsed.TotalMilliseconds;
        }

        Array.Sort(tickSamplesMs);
        double avg = tickSamplesMs.Average();
        double p50 = tickSamplesMs[ticks / 2];
        double p95 = tickSamplesMs[(int)(ticks * 0.95)];
        double max = tickSamplesMs[^1];
        double budget30Hz = 1000.0 / WorldSimulation.TickRateHz;
        double budget20Hz = 50.0;

        Console.WriteLine($"Simulated {ticks} ticks ({sim.EntityCount} active entities):");
        Console.WriteLine($"  Avg Tick : {avg:F2} ms  (30Hz budget: {budget30Hz:F1} ms | 20Hz budget: {budget20Hz:F1} ms)");
        Console.WriteLine($"  P50 Tick : {p50:F2} ms");
        Console.WriteLine($"  P95 Tick : {p95:F2} ms");
        Console.WriteLine($"  Max Tick : {max:F2} ms");
        Console.WriteLine($"  Status   : {(avg < 15.0 && totalManagedMb < 150.0 ? "PASS (Under 15ms/tick & 150MB RAM!)" : "OVER TARGET")}");
        Console.WriteLine("=====================================================================");

        return avg < budget30Hz && totalManagedMb < 150.0 ? 0 : 1;
    }
}
