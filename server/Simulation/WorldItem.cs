using SandboxMmo.Server.Simulation.Ai;
using SandboxMmo.Server.Simulation.Scripting;

namespace SandboxMmo.Server.Simulation;

public sealed record FallenFollowerSnapshot(
    string Name,
    string ArchetypeId,
    ulong OwnerId,
    ulong RootOwnerId,
    byte ChainDepth,
    uint FactionId,
    float HomeX,
    float HomeY,
    float AnimaAtDeath,
    string LuaSource,
    string? BlockGraphJson,
    ScriptTier Tier,
    bool EnablePathfinding,
    bool EnableBuild,
    int HomeFloor = 0
);

public sealed class WorldItem
{
    public ulong Id { get; init; }
    public string ItemKey { get; init; } = string.Empty; // "meat" | "memory_shard" | "anima_orb" | "follower_corpse" | "loot_bag"
    public float X { get; set; }
    public float Y { get; set; }
    public float Z { get; set; } = 1.0f;
    public int Floor { get; set; }
    public ulong? OwnerEntityId { get; init; }
    public string SourceName { get; init; } = string.Empty;
    public uint CreatedTick { get; init; }
    public float AnimaAmount { get; init; }
    public List<MemoryShardEntry>? IntelEntries { get; init; }
    public FallenFollowerSnapshot? CorpseSnapshot { get; init; }
    public Dictionary<string, int>? LootItems { get; init; }
}
