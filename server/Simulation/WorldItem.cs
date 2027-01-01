using SandboxMmo.Server.Simulation.Ai;

namespace SandboxMmo.Server.Simulation;

public sealed class WorldItem
{
    public ulong Id { get; init; }
    public string ItemKey { get; init; } = string.Empty; // "meat" | "memory_shard"
    public float X { get; set; }
    public float Y { get; set; }
    public float Z { get; set; } = 1.0f;
    public ulong? OwnerEntityId { get; init; } // Who dropped this meat / who owns the memory
    public string SourceName { get; init; } = string.Empty;
    public uint CreatedTick { get; init; }
    public List<MemoryShardEntry>? IntelEntries { get; init; }
}
