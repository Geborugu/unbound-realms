using System.Text.Json;
using System.Text.Json.Serialization;
using SandboxMmo.Server.Simulation.Ecs;

namespace SandboxMmo.Server.Data;

public sealed record BaseStatsDef(
    float MaxHp,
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
    string[] Abilities,
    string[] InnateTraits
)
{
    [JsonIgnore]
    public MovementModes MovementFlags { get; set; }

    [JsonIgnore]
    public DietFlags DietFlags { get; set; }
}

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
    float Range = 0f,
    float ArcDeg = 90f,
    float Radius = 0.5f,
    float Speed = 12f,
    float TelegraphSec = 0f,
    string? ItemKey = null,
    string Color = "#ffffff",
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

public sealed class GameDataCatalog
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public IReadOnlyDictionary<string, ArchetypeDef> Archetypes { get; }
    public IReadOnlyDictionary<string, AbilityDef> Abilities { get; }
    public IReadOnlyDictionary<ushort, TileDef> Tiles { get; }

    private GameDataCatalog(
        Dictionary<string, ArchetypeDef> archetypes,
        Dictionary<string, AbilityDef> abilities,
        Dictionary<ushort, TileDef> tiles)
    {
        Archetypes = archetypes;
        Abilities = abilities;
        Tiles = tiles;
    }

    public static GameDataCatalog LoadFromDirectory(string dataDir)
    {
        var archetypesPath = Path.Combine(dataDir, "archetypes.json");
        var abilitiesPath = Path.Combine(dataDir, "abilities.json");
        var tilesPath = Path.Combine(dataDir, "tiles.json");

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

        var abilityRoot = JsonSerializer.Deserialize<AbilityFileRoot>(
            File.ReadAllText(abilitiesPath), JsonOptions)
            ?? throw new InvalidOperationException($"Failed to load {abilitiesPath}");

        var abilities = new Dictionary<string, AbilityDef>(abilityRoot.Abilities, StringComparer.OrdinalIgnoreCase);

        var tileRoot = JsonSerializer.Deserialize<TileFileRoot>(
            File.ReadAllText(tilesPath), JsonOptions)
            ?? throw new InvalidOperationException($"Failed to load {tilesPath}");

        var tiles = tileRoot.Tiles.ToDictionary(t => t.Id);
        return new GameDataCatalog(archetypes, abilities, tiles);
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
    private sealed record AbilityFileRoot(Dictionary<string, AbilityDef> Abilities);
    private sealed record TileFileRoot(List<TileDef> Tiles);
}
