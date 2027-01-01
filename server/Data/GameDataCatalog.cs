using System.Text.Json;
using System.Text.Json.Serialization;
using SandboxMmo.Server.Simulation.Ecs;

namespace SandboxMmo.Server.Data;

public sealed record BaseStatsDef(
    float MaxHp,
    float MaxMp,
    float MpRegenPerSec,
    float MoveSpeed,
    float Armor,
    float AttackPower,
    float AttackRange,
    float AttackWindupSec,
    float AttackCooldownSec,
    float AutoProjectileSpeed,
    float CarryCapacity,
    float SightRange,
    int PowerBudgetBase
);

public sealed record ArchetypeDef(
    string Id,
    string DisplayName,
    string AssetKey,
    float BaseRadius,
    float BaseHeight,
    string[] Movement,
    string[] Diet,
    BaseStatsDef BaseStats,
    string PassiveName,
    float PassiveDrainPerSec,
    string[] Abilities,
    string[] InnateTraits
)
{
    [JsonIgnore]
    public MovementModes MovementFlags { get; set; }

    [JsonIgnore]
    public DietFlags DietFlags { get; set; }
}

public sealed record EvolutionDef(
    string Id,
    string[] FromArchetypes,
    string ToArchetype,
    string DisplayName,
    int Tier,
    string Trigger,
    float MinAnima,
    float AnimaCost,
    int MinBlood = 0,
    int MinKills = 0,
    int MinMagicCasts = 0,
    string? RequiredMasterySkillId = null,
    float MinMastery = 0f,
    string[]? UnlocksFollowers = null,
    string[]? UnlocksSkills = null,
    string? RumorHint = null
);

public sealed record AbilityPayloadDef(
    string Type,
    float Amount = 0f,
    float Factor = 1f,
    float Force = 0f,
    float DurationSec = 0f,
    string? Element = null,
    float StructureMult = 1f
);

public sealed record AbilityDef(
    string Id,
    string Name,
    string Slot,
    string Delivery,
    float CooldownSec,
    string Category = "Race",
    string Kind = "Active",
    float AnimaCost = 10f,
    float MpCost = 8f,
    float Range = 0f,
    float ArcDeg = 90f,
    float Radius = 0.5f,
    float Speed = 12f,
    float TelegraphSec = 0f,
    string? ItemKey = null,
    string Color = "#ffffff",
    string? ChildSkillId = null,
    float ChildUnlockAnima = 0f,
    float ModDamageMult = 1f,
    float ModCdMult = 1f,
    float ModLifesteal = 0f,
    int ModSplitCount = 1,
    bool ModAddSlow = false,
    float ModRangeMult = 1f,
    int ModChainBounces = 0,
    float ModStructureMult = 1f,
    AbilityPayloadDef[]? Payloads = null
);

public sealed record TileDef(
    ushort Id,
    string Key,
    int Layer,
    bool Solid,
    bool Swimmable,
    bool Destructible,
    int MaxHp,
    string[] Tags
);

public sealed record ItemDef(
    string Id,
    string Name,
    string Category,
    string Color,
    string Description,
    float BonusAttack = 0f,
    float BonusArmor = 0f,
    float SiegeMult = 1f,
    float HealHp = 0f,
    float RestoreMp = 0f,
    float BuffDurationSec = 0f,
    float BuffAttack = 0f,
    float BuffSpeedMult = 1f,
    float BuffHpRegen = 0f,
    float BuffMpRegen = 0f,
    int BloodGain = 0,
    Dictionary<string, int>? Recipe = null
);

public sealed class GameDataCatalog
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public IReadOnlyDictionary<string, ArchetypeDef> Archetypes { get; }
    public IReadOnlyDictionary<string, EvolutionDef> Evolutions { get; }
    public IReadOnlyDictionary<string, AbilityDef> Abilities { get; }
    public IReadOnlyDictionary<ushort, TileDef> Tiles { get; }
    public IReadOnlyDictionary<string, ItemDef> Items { get; }

    private GameDataCatalog(
        Dictionary<string, ArchetypeDef> archetypes,
        Dictionary<string, EvolutionDef> evolutions,
        Dictionary<string, AbilityDef> abilities,
        Dictionary<ushort, TileDef> tiles,
        Dictionary<string, ItemDef> items)
    {
        Archetypes = archetypes;
        Evolutions = evolutions;
        Abilities = abilities;
        Tiles = tiles;
        Items = items;
    }

    public static GameDataCatalog LoadFromDirectory(string dataDir)
    {
        var archetypesPath = Path.Combine(dataDir, "archetypes.json");
        var evolutionsPath = Path.Combine(dataDir, "evolutions.json");
        var abilitiesPath = Path.Combine(dataDir, "abilities.json");
        var tilesPath = Path.Combine(dataDir, "tiles.json");
        var itemsPath = Path.Combine(dataDir, "items.json");

        var archRoot = JsonSerializer.Deserialize<ArchetypeFileRoot>(
            File.ReadAllText(archetypesPath), JsonOptions)
            ?? throw new InvalidOperationException($"Failed to load {archetypesPath}");

        var archetypes = new Dictionary<string, ArchetypeDef>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, def) in archRoot.Archetypes)
        {
            def.MovementFlags = ParseFlags<MovementModes>(def.Movement);
            def.DietFlags = ParseFlags<DietFlags>(def.Diet);
            archetypes[key] = def;
        }

        var evoRoot = JsonSerializer.Deserialize<EvolutionFileRoot>(
            File.ReadAllText(evolutionsPath), JsonOptions)
            ?? throw new InvalidOperationException($"Failed to load {evolutionsPath}");

        var evolutions = new Dictionary<string, EvolutionDef>(evoRoot.Evolutions, StringComparer.OrdinalIgnoreCase);

        var abilityRoot = JsonSerializer.Deserialize<AbilityFileRoot>(
            File.ReadAllText(abilitiesPath), JsonOptions)
            ?? throw new InvalidOperationException($"Failed to load {abilitiesPath}");

        var abilities = new Dictionary<string, AbilityDef>(abilityRoot.Abilities, StringComparer.OrdinalIgnoreCase);

        var tileRoot = JsonSerializer.Deserialize<TileFileRoot>(
            File.ReadAllText(tilesPath), JsonOptions)
            ?? throw new InvalidOperationException($"Failed to load {tilesPath}");

        var tiles = tileRoot.Tiles.ToDictionary(t => t.Id);

        var items = new Dictionary<string, ItemDef>(StringComparer.OrdinalIgnoreCase);
        if (File.Exists(itemsPath))
        {
            var itemRoot = JsonSerializer.Deserialize<ItemFileRoot>(
                File.ReadAllText(itemsPath), JsonOptions)
                ?? throw new InvalidOperationException($"Failed to load {itemsPath}");
            foreach (var (key, def) in itemRoot.Items)
            {
                items[key] = def;
            }
        }

        return new GameDataCatalog(archetypes, evolutions, abilities, tiles, items);
    }

    public bool IsTileSolid(ushort tileId) =>
        Tiles.TryGetValue(tileId, out var def) && def.Solid;

    public bool IsTileSwimmable(ushort tileId) =>
        Tiles.TryGetValue(tileId, out var def) && def.Swimmable;

    public bool HasTileTag(ushort tileId, string tag) =>
        Tiles.TryGetValue(tileId, out var def) && def.Tags.Contains(tag, StringComparer.OrdinalIgnoreCase);

    private static T ParseFlags<T>(string[] names) where T : struct, Enum
    {
        ulong result = 0;
        foreach (var name in names)
        {
            if (Enum.TryParse<T>(name, ignoreCase: true, out var parsed))
            {
                result |= Convert.ToUInt64(parsed);
            }
        }
        return (T)Enum.ToObject(typeof(T), result);
    }

    private sealed record ArchetypeFileRoot(Dictionary<string, ArchetypeDef> Archetypes);
    private sealed record EvolutionFileRoot(Dictionary<string, EvolutionDef> Evolutions);
    private sealed record AbilityFileRoot(Dictionary<string, AbilityDef> Abilities);
    private sealed record TileFileRoot(List<TileDef> Tiles);
    private sealed record ItemFileRoot(Dictionary<string, ItemDef> Items);
}
