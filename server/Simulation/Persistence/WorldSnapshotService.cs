using System.Text.Json;
using SandboxMmo.Server.Data;
using SandboxMmo.Server.Simulation.Ai;
using SandboxMmo.Server.Simulation.Combat;
using SandboxMmo.Server.Simulation.Economy;
using SandboxMmo.Server.Simulation.Ecs;
using SandboxMmo.Server.Simulation.Scripting;
using SandboxMmo.Server.Simulation.Spatial;
using SandboxMmo.Server.Simulation.Structures;

namespace SandboxMmo.Server.Simulation.Persistence;

public sealed record SavedSocialDto(
    ulong TargetId,
    uint LastUpdatedTick,
    short LastSeenX,
    short LastSeenY,
    sbyte Trust,
    byte Fear,
    byte Familiarity,
    byte LastVerb,
    ushort Flags,
    ushort InteractionCount
);

public sealed record SavedEpisodeDto(
    ulong SubjectId,
    uint Tick,
    short TileX,
    short TileY,
    sbyte TileZ,
    byte Verb,
    byte Importance,
    byte ContextTag,
    ushort PayloadId,
    ushort Confidence
);

public sealed record SavedMobDto(
    ulong Id,
    string Name,
    string ArchetypeId,
    uint FactionId,
    float X,
    float Y,
    float Z,
    float Hp,
    short HomeX,
    short HomeY,
    List<SavedSocialDto> Social,
    List<SavedEpisodeDto> Episodes,
    int Floor = 0,
    float Anima = 100f,
    Dictionary<string, int>? Inventory = null,
    string? EquippedWeapon = null,
    string? EquippedArmor = null
);

public sealed record SavedMacroDto(
    string Id,
    string Name,
    string SlotKey,
    List<string> Steps
);

public sealed record SavedProgressionDto(
    bool EvolutionLocked,
    int BloodConsumed,
    int KillsTotal,
    int DeathsTotal,
    int MagicCastsTotal,
    int WeaponCastsTotal,
    List<string> UnlockedFollowers,
    List<string> KnownSkills,
    Dictionary<string, float> SkillMastery,
    List<string> UnlockedChildSkills,
    List<string> EvolutionHistory,
    List<string> DiscoveredEvolutions
);

public sealed record SavedPlayerDto(
    string AccountKey,
    ulong EntityId,
    string DisplayName,
    uint FactionId,
    string ArchetypeId,
    float X,
    float Y,
    float Z,
    int Floor,
    float Hp,
    float Mp,
    float Anima,
    bool PassiveOn,
    Dictionary<string, int> Inventory,
    SavedProgressionDto Progression,
    Dictionary<string, string> SlotAbilities,
    List<SavedMacroDto> Macros,
    List<string> CustomizedMacroSlots,
    string? EquippedWeapon = null,
    string? EquippedArmor = null
);

public sealed record SavedFollowerDto(
    ulong EntityId,
    string DisplayName,
    string ArchetypeId,
    uint FactionId,
    ulong? OwnerEntityId,
    ulong? RootOwnerEntityId,
    byte ChainDepth,
    float X,
    float Y,
    float Z,
    int Floor,
    float Hp,
    float Mp,
    float Anima,
    bool PassiveOn,
    Dictionary<string, int> Inventory,
    float HomeX,
    float HomeY,
    int HomeFloor,
    int DeathCount,
    string LuaSource,
    string? BlockGraphJson,
    byte Tier,
    bool EnablePathfinding,
    bool EnableBuild,
    Dictionary<string, object>? MemoryKv,
    SavedProgressionDto Progression,
    Dictionary<string, string> SlotAbilities,
    List<SavedMacroDto> Macros,
    List<string> CustomizedMacroSlots,
    string? EquippedWeapon = null,
    string? EquippedArmor = null
);

public sealed record SavedStructureDto(
    ulong Id,
    string Type,
    int Floor,
    int X,
    int Y,
    int Width,
    int Height,
    ulong OwnerId,
    uint FactionId,
    string OwnerName,
    bool IsOpen,
    int Hp,
    int MaxHp,
    float ClaimRadius
);

public sealed record SavedShopDto(
    ulong MerchantEntityId,
    string BuyItem,
    int BuyQty,
    string SellItem,
    int SellQty,
    bool Enabled
);

public sealed record SavedWorldItemDto(
    ulong Id,
    string ItemKey,
    float X,
    float Y,
    float Z,
    int Floor,
    ulong? OwnerEntityId,
    string SourceName,
    uint CreatedTick,
    float AnimaAmount,
    Dictionary<string, int>? LootItems,
    FallenFollowerSnapshot? CorpseSnapshot
);

public sealed record WorldSnapshotDto(
    int Version,
    uint Tick,
    List<int[]> Z0Rle,
    List<int[]> Z1Rle,
    List<SavedMobDto> Mobs,
    Dictionary<int, List<int[]>>? LayersRle = null,
    float WildernessAnimaPool = 0f,
    ulong NextEntityId = 1000,
    ulong NextStructureId = 1000,
    ulong NextItemId = 50000,
    List<SavedPlayerDto>? Players = null,
    List<SavedFollowerDto>? Followers = null,
    List<SavedStructureDto>? Structures = null,
    List<SavedShopDto>? Shops = null,
    List<SavedWorldItemDto>? WorldItems = null
);

public static class WorldSnapshotService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    public static SavedProgressionDto CaptureProgression(ProgressionComponent p) => new(
        p.EvolutionLocked,
        p.BloodConsumed,
        p.KillsTotal,
        p.DeathsTotal,
        p.MagicCastsTotal,
        p.WeaponCastsTotal,
        [.. p.UnlockedFollowers],
        [.. p.KnownSkills],
        new Dictionary<string, float>(p.SkillMastery, StringComparer.OrdinalIgnoreCase),
        [.. p.UnlockedChildSkills],
        [.. p.EvolutionHistory],
        [.. p.DiscoveredEvolutions]);

    public static List<SavedMacroDto> CaptureMacros(CombatStateComponent c) =>
        c.Macros.Values.Select(m => new SavedMacroDto(m.Id, m.Name, m.SlotKey, [.. m.Steps])).ToList();

    public static SavedPlayerDto CapturePlayerDto(Entity player, string accountKey) => new(
        accountKey,
        player.Id,
        player.Identity.DisplayName,
        player.Identity.FactionId,
        player.Body.ArchetypeId,
        MathF.Round(player.Transform.X, 3),
        MathF.Round(player.Transform.Y, 3),
        MathF.Round(player.Transform.Z, 3),
        player.Transform.Floor,
        MathF.Round(player.Stats.Hp, 1),
        MathF.Round(player.Stats.Mp, 1),
        MathF.Round(player.Stats.Anima, 1),
        player.Stats.PassiveOverdriveOn,
        new Dictionary<string, int>(player.Inventory.Items, StringComparer.OrdinalIgnoreCase),
        CaptureProgression(player.Progression),
        new Dictionary<string, string>(player.Combat.SlotAbilities, StringComparer.OrdinalIgnoreCase),
        CaptureMacros(player.Combat),
        [.. player.Combat.CustomizedMacroSlots],
        player.Equipment.WeaponItemId,
        player.Equipment.ArmorItemId);

    public static void ApplyProgressionAndMacros(
        Entity entity,
        SavedProgressionDto? prog,
        Dictionary<string, string>? slotAbilities,
        List<SavedMacroDto>? macros,
        List<string>? customSlots,
        GameDataCatalog catalog)
    {
        if (prog is not null)
        {
            entity.Progression.EvolutionLocked = prog.EvolutionLocked;
            entity.Progression.BloodConsumed = prog.BloodConsumed;
            entity.Progression.KillsTotal = prog.KillsTotal;
            entity.Progression.DeathsTotal = prog.DeathsTotal;
            entity.Progression.MagicCastsTotal = prog.MagicCastsTotal;
            entity.Progression.WeaponCastsTotal = prog.WeaponCastsTotal;

            if (prog.UnlockedFollowers is { Count: > 0 })
            {
                entity.Progression.UnlockedFollowers.Clear();
                foreach (var f in prog.UnlockedFollowers) entity.Progression.UnlockedFollowers.Add(f);
            }
            foreach (var s in prog.KnownSkills)
            {
                if (catalog.Abilities.ContainsKey(s)) entity.Progression.KnownSkills.Add(s);
            }
            foreach (var kv in prog.SkillMastery)
            {
                if (catalog.Abilities.ContainsKey(kv.Key)) entity.Progression.SkillMastery[kv.Key] = kv.Value;
            }
            foreach (var cs in prog.UnlockedChildSkills) entity.Progression.UnlockedChildSkills.Add(cs);
            if (prog.EvolutionHistory is { Count: > 0 })
            {
                entity.Progression.EvolutionHistory.Clear();
                entity.Progression.EvolutionHistory.AddRange(prog.EvolutionHistory);
            }
            foreach (var de in prog.DiscoveredEvolutions) entity.Progression.DiscoveredEvolutions.Add(de);
        }

        if (slotAbilities is { Count: > 0 })
        {
            entity.Combat.SlotAbilities.Clear();
            foreach (var kv in slotAbilities)
            {
                if (catalog.Abilities.ContainsKey(kv.Value)) entity.Combat.SlotAbilities[kv.Key] = kv.Value;
            }
        }
        if (customSlots is not null)
        {
            entity.Combat.CustomizedMacroSlots.Clear();
            foreach (var s in customSlots) entity.Combat.CustomizedMacroSlots.Add(s);
        }
        if (macros is { Count: > 0 })
        {
            foreach (var m in macros)
            {
                var steps = m.Steps.Where(catalog.Abilities.ContainsKey).Take(5).ToList();
                if (steps.Count > 0)
                {
                    entity.Combat.Macros[m.SlotKey] = new SpellMacroDef(m.Id, m.Name, m.SlotKey, steps);
                }
            }
        }
    }

    public static object? NormalizeKvValue(object? val)
    {
        if (val is JsonElement je)
        {
            return je.ValueKind switch
            {
                JsonValueKind.Number => je.GetDouble(),
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                JsonValueKind.String => je.GetString(),
                _ => null
            };
        }
        return val;
    }

    public static void SaveAtomic(
        string filePath,
        uint tick,
        float wildernessAnimaPool,
        ulong nextItemId,
        Chunk32 chunk,
        IReadOnlyDictionary<ulong, Entity> entities,
        IReadOnlyDictionary<string, SavedPlayerDto> offlinePlayers,
        IReadOnlyDictionary<ulong, string> onlineAccountKeys,
        WorldStructureManager structures,
        TradeAndShopService tradeService,
        IReadOnlyList<WorldItem> worldItems)
    {
        var mobs = new List<SavedMobDto>();
        var followers = new List<SavedFollowerDto>();
        var playersByAccount = new Dictionary<string, SavedPlayerDto>(StringComparer.OrdinalIgnoreCase);

        foreach (var kv in offlinePlayers)
        {
            playersByAccount[kv.Key] = kv.Value;
        }

        ulong maxEntityId = 1000;
        foreach (var ent in entities.Values)
        {
            if (ent.Id > maxEntityId) maxEntityId = ent.Id;

            if (ent.Identity.Brain == BrainKind.PlayerControlled &&
                onlineAccountKeys.TryGetValue(ent.Id, out var accKey) &&
                !string.IsNullOrWhiteSpace(accKey))
            {
                playersByAccount[accKey] = CapturePlayerDto(ent, accKey);
                continue;
            }

            if (ent.Identity.Brain == BrainKind.LuaFollower && ent.Follower is { } fc && ent.Stats.Hp > 0)
            {
                followers.Add(new SavedFollowerDto(
                    ent.Id,
                    ent.Identity.DisplayName,
                    ent.Body.ArchetypeId,
                    ent.Identity.FactionId,
                    ent.Identity.OwnerEntityId,
                    ent.Identity.RootOwnerEntityId,
                    ent.Identity.ChainDepth,
                    MathF.Round(ent.Transform.X, 3),
                    MathF.Round(ent.Transform.Y, 3),
                    MathF.Round(ent.Transform.Z, 3),
                    ent.Transform.Floor,
                    MathF.Round(ent.Stats.Hp, 1),
                    MathF.Round(ent.Stats.Mp, 1),
                    MathF.Round(ent.Stats.Anima, 1),
                    ent.Stats.PassiveOverdriveOn,
                    new Dictionary<string, int>(ent.Inventory.Items, StringComparer.OrdinalIgnoreCase),
                    fc.HomeX,
                    fc.HomeY,
                    fc.HomeFloor,
                    fc.DeathCount,
                    fc.LuaSource,
                    fc.BlockGraphJson,
                    (byte)fc.Tier,
                    fc.EnablePathfinding,
                    fc.EnableBuildModule,
                    fc.MemoryKv.Count > 0 ? new Dictionary<string, object>(fc.MemoryKv) : null,
                    CaptureProgression(ent.Progression),
                    new Dictionary<string, string>(ent.Combat.SlotAbilities, StringComparer.OrdinalIgnoreCase),
                    CaptureMacros(ent.Combat),
                    [.. ent.Combat.CustomizedMacroSlots],
                    ent.Equipment.WeaponItemId,
                    ent.Equipment.ArmorItemId));
                continue;
            }

            if (ent.Identity.Brain != BrainKind.UtilityAi || ent.Memory is null || ent.Stats.Hp <= 0)
            {
                continue;
            }

            var social = new List<SavedSocialDto>();
            for (int i = 0; i < MemoryComponent.SocialCapacity; i++)
            {
                var s = ent.Memory.Social[i];
                if (s.TargetId == 0) continue;
                social.Add(new SavedSocialDto(
                    s.TargetId, s.LastUpdatedTick, s.LastSeenX, s.LastSeenY,
                    s.Trust, s.Fear, s.Familiarity, (byte)s.LastVerb, (ushort)s.Flags, s.InteractionCount));
            }

            var episodes = new List<SavedEpisodeDto>();
            for (int i = 0; i < MemoryComponent.EpisodeCapacity; i++)
            {
                var ep = ent.Memory.Episodes[i];
                if (ep.Verb == MemoryVerb.None) continue;
                episodes.Add(new SavedEpisodeDto(
                    ep.SubjectId, ep.Tick, ep.TileX, ep.TileY, ep.TileZ,
                    (byte)ep.Verb, ep.Importance, ep.ContextTag, ep.PayloadId, ep.Confidence));
            }

            mobs.Add(new SavedMobDto(
                ent.Id,
                ent.Identity.DisplayName,
                ent.Body.ArchetypeId,
                ent.Identity.FactionId,
                MathF.Round(ent.Transform.X, 3),
                MathF.Round(ent.Transform.Y, 3),
                MathF.Round(ent.Transform.Z, 3),
                MathF.Round(ent.Stats.Hp, 1),
                ent.Memory.HomeX,
                ent.Memory.HomeY,
                social,
                episodes,
                ent.Transform.Floor,
                MathF.Round(ent.Stats.Anima, 1),
                ent.Inventory.Items.Count > 0 ? new Dictionary<string, int>(ent.Inventory.Items) : null,
                ent.Equipment.WeaponItemId,
                ent.Equipment.ArmorItemId));
        }

        foreach (var p in playersByAccount.Values)
        {
            if (p.EntityId > maxEntityId) maxEntityId = p.EntityId;
        }

        var savedStructures = structures.Structures
            .Select(s => new SavedStructureDto(
                s.Id, s.Type, s.Floor, s.X, s.Y, s.Width, s.Height,
                s.OwnerId, s.FactionId, s.OwnerName, s.IsOpen, s.Hp, s.MaxHp, s.ClaimRadius))
            .ToList();

        var savedShops = tradeService.Listings
            .Where(s => s.Enabled)
            .Select(s => new SavedShopDto(s.MerchantEntityId, s.BuyItem, s.BuyQty, s.SellItem, s.SellQty, s.Enabled))
            .ToList();

        var savedItems = worldItems
            .Where(i => i.ItemKey is "follower_corpse" or "loot_bag" or "anima_orb" or "meat")
            .Select(i => new SavedWorldItemDto(
                i.Id, i.ItemKey, MathF.Round(i.X, 3), MathF.Round(i.Y, 3), i.Z, i.Floor,
                i.OwnerEntityId, i.SourceName, i.CreatedTick, i.AnimaAmount,
                i.LootItems is not null ? new Dictionary<string, int>(i.LootItems) : null,
                i.CorpseSnapshot))
            .ToList();

        var layersRle = new Dictionary<int, List<int[]>>();
        foreach (int layerZ in chunk.LayerIndices)
        {
            layersRle[layerZ] = chunk.EncodeLayerRle(layerZ);
        }

        var snapshot = new WorldSnapshotDto(
            Version: 3,
            Tick: tick,
            Z0Rle: chunk.EncodeLayerRle(0),
            Z1Rle: chunk.EncodeLayerRle(1),
            Mobs: mobs,
            LayersRle: layersRle,
            WildernessAnimaPool: MathF.Round(wildernessAnimaPool, 1),
            NextEntityId: maxEntityId,
            NextStructureId: structures.NextStructureId,
            NextItemId: nextItemId,
            Players: [.. playersByAccount.Values],
            Followers: followers,
            Structures: savedStructures,
            Shops: savedShops,
            WorldItems: savedItems);

        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        string tmpPath = filePath + ".tmp";
        File.WriteAllText(tmpPath, JsonSerializer.Serialize(snapshot, JsonOptions));
        File.Move(tmpPath, filePath, overwrite: true);
    }

    public static WorldSnapshotDto? TryLoad(string filePath)
    {
        if (!File.Exists(filePath)) return null;
        try
        {
            return JsonSerializer.Deserialize<WorldSnapshotDto>(File.ReadAllText(filePath));
        }
        catch
        {
            return null;
        }
    }

    public static void DecodeRleIntoLayer(Chunk32 chunk, int z, List<int[]> rle)
    {
        int idx = 0;
        int total = Chunk32.Size * Chunk32.Size;
        foreach (var pair in rle)
        {
            if (pair.Length < 2) continue;
            ushort tileId = (ushort)pair[0];
            int count = pair[1];
            for (int c = 0; c < count && idx < total; c++, idx++)
            {
                chunk.SetTile(idx % Chunk32.Size, idx / Chunk32.Size, z, tileId);
            }
        }
    }
}
