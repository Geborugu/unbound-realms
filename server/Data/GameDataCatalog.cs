using System.Text.Json;
using System.Text.Json.Serialization;
using SandboxMmo.Server.Simulation.Ecs;

namespace SandboxMmo.Server.Data;

public sealed record BaseStatsDef(
    float MaxHp,
    float MoveSpeed,
    float Armor,
    float AttackPower,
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
    string[] InnateTraits
)
{
    [JsonIgnore]
    public MovementModes MovementFlags { get; set; }

    [JsonIgnore]
    public DietFlags DietFlags { get; set; }
}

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
    public IReadOnlyDictionary<ushort, TileDef> Tiles { get; }

    private GameDataCatalog(
        Dictionary<string, ArchetypeDef> archetypes,
        Dictionary<ushort, TileDef> tiles)
    {
        Archetypes = archetypes;
        Tiles = tiles;
    }

    public static GameDataCatalog LoadFromDirectory(string dataDir)
    {
        var archetypesPath = Path.Combine(dataDir, "archetypes.json");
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

        var tileRoot = JsonSerializer.Deserialize<TileFileRoot>(
            File.ReadAllText(tilesPath), JsonOptions)
            ?? throw new InvalidOperationException($"Failed to load {tilesPath}");

        var tiles = tileRoot.Tiles.ToDictionary(t => t.Id);
        return new GameDataCatalog(archetypes, tiles);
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
    private sealed record TileFileRoot(List<TileDef> Tiles);
}
