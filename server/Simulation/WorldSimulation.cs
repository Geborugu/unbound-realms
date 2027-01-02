using System.Text.Json;
using SandboxMmo.Server.Data;
using SandboxMmo.Server.Net;
using SandboxMmo.Server.Simulation.Ai;
using SandboxMmo.Server.Simulation.Combat;
using SandboxMmo.Server.Simulation.Debug;
using SandboxMmo.Server.Simulation.Economy;
using SandboxMmo.Server.Simulation.Ecs;
using SandboxMmo.Server.Simulation.Persistence;
using SandboxMmo.Server.Simulation.Scripting;
using SandboxMmo.Server.Simulation.Spatial;
using SandboxMmo.Server.Simulation.Structures;

namespace SandboxMmo.Server.Simulation;

public sealed class WorldSimulation
{
    public const int TickRateHz = 30;
    public const float FixedDeltaSeconds = 1f / TickRateHz;

    private static readonly string[] GoblinNames = ["Grub", "Snaggle", "Krik", "Vex", "Runt", "Skab", "Gnaw", "Brik"];

    private readonly GameDataCatalog _catalog;
    private readonly WebSocketGateway _gateway;
    private readonly TransformationService _transformService;
    private readonly EvolutionTreeService _evolutionTree;
    private readonly GoblinAiSystem _goblinAi;
    private readonly FollowerScheduler _followerScheduler;
    private readonly GridPathfinder _pathfinder;
    private readonly WorldStructureManager _structures = new();
    private readonly TradeAndShopService _tradeService;
    private readonly SpatialHashGrid _spatialGrid = new();
    private readonly List<Entity> _sepScratch = new(32);
    private Chunk32 _chunk;
    private readonly string? _snapshotPath;
    private readonly Dictionary<ulong, Entity> _entities = new();
    private readonly Dictionary<string, SavedPlayerDto> _offlinePlayers = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<ulong, string> _onlineAccountKeys = new();
    private readonly Dictionary<ulong, HashSet<ulong>> _playerVisibleEntities = new();
    private readonly Dictionary<(int X, int Y), int> _tileHp = new();
    private readonly List<WorldItem> _worldItems = new();
    private readonly List<ActiveProjectile> _projectiles = new();
    private readonly List<ActiveTelegraph> _telegraphs = new();

    private readonly List<TileChange> _tickTileChanges = new();
    private readonly bool _enableDebugConsole;
    private readonly List<WorldEventDto> _tickEvents = new();
    private readonly List<ulong> _tickDeadEntities = new();
    private bool _itemsDirty;
    private uint _tick;
    private float _wildernessAnimaPool;
    private ulong _nextItemId = 50000;
    private ulong _nextCombatObjId = 80000;

    public uint CurrentTick => _tick;
    public int EntityCount => _entities.Count;
    public IReadOnlyDictionary<ulong, Entity> Entities => _entities;
    public IReadOnlyList<WorldItem> WorldItems => _worldItems;

    public WorldSimulation(GameDataCatalog catalog, WebSocketGateway gateway, string? snapshotPath = null, bool spawnStarterPack = true, bool enableDebugConsole = true)
    {
        _catalog = catalog;
        _gateway = gateway;
        _snapshotPath = snapshotPath;
        _enableDebugConsole = enableDebugConsole;
        _transformService = new TransformationService(catalog);
        _evolutionTree = new EvolutionTreeService(catalog);
        _goblinAi = new GoblinAiSystem(catalog);
        _followerScheduler = new FollowerScheduler(catalog);
        _pathfinder = new GridPathfinder(catalog);
        _tradeService = new TradeAndShopService(catalog);
        _chunk = Chunk32.CreateStarterEmptyChunk();

        if (!string.IsNullOrEmpty(snapshotPath) && TryLoadSnapshot(snapshotPath))
        {
            return;
        }

        if (spawnStarterPack)
        {
            SpawnGoblinPack();
            SpawnDungeonGuardians();
        }
    }

    public bool SaveSnapshot(string? pathOverride = null)
    {
        string? path = pathOverride ?? _snapshotPath;
        if (string.IsNullOrEmpty(path)) return false;
        WorldSnapshotService.SaveAtomic(
            path, _tick, _wildernessAnimaPool, _nextItemId, _chunk,
            _entities, _offlinePlayers, _onlineAccountKeys,
            _structures, _tradeService, _worldItems);
        return true;
    }

    public bool TryLoadSnapshot(string filePath)
    {
        var snap = WorldSnapshotService.TryLoad(filePath);
        if (snap is null) return false;

        _chunk = new Chunk32(0, 0);
        if (snap.LayersRle is { Count: > 0 })
        {
            foreach (var kv in snap.LayersRle)
            {
                WorldSnapshotService.DecodeRleIntoLayer(_chunk, kv.Key, kv.Value);
            }
        }
        else
        {
            var fresh = Chunk32.CreateStarterEmptyChunk();
            _chunk = fresh;
            WorldSnapshotService.DecodeRleIntoLayer(_chunk, 0, snap.Z0Rle);
            WorldSnapshotService.DecodeRleIntoLayer(_chunk, 1, snap.Z1Rle);
        }
        _tick = snap.Tick;
        _wildernessAnimaPool = snap.WildernessAnimaPool;
        _nextItemId = Math.Max(50000, snap.NextItemId);
        ulong maxEntityId = Math.Max(1000, snap.NextEntityId);

        if (snap.Structures is { Count: > 0 })
        {
            _structures.RestoreStructures(
                snap.Structures.Select(s => new StructureRecord
                {
                    Id = s.Id, Type = s.Type, Floor = s.Floor, X = s.X, Y = s.Y,
                    Width = s.Width, Height = s.Height, OwnerId = s.OwnerId,
                    FactionId = s.FactionId, OwnerName = s.OwnerName, IsOpen = s.IsOpen,
                    Hp = s.Hp, MaxHp = s.MaxHp, ClaimRadius = s.ClaimRadius
                }),
                snap.NextStructureId);
        }

        if (snap.Shops is { Count: > 0 })
        {
            _tradeService.RestoreShops(
                snap.Shops.Select(s => new ShopListing
                {
                    MerchantEntityId = s.MerchantEntityId,
                    BuyItem = s.BuyItem, BuyQty = s.BuyQty,
                    SellItem = s.SellItem, SellQty = s.SellQty,
                    Enabled = s.Enabled
                }));
        }

        _offlinePlayers.Clear();
        if (snap.Players is { Count: > 0 })
        {
            foreach (var p in snap.Players)
            {
                _offlinePlayers[p.AccountKey] = p;
                _gateway.RegisterPersistedAccount(p.AccountKey, p.EntityId);
                if (p.EntityId > maxEntityId) maxEntityId = p.EntityId;
            }
        }

        if (snap.Followers is { Count: > 0 })
        {
            foreach (var f in snap.Followers)
            {
                string arch = _catalog.Archetypes.ContainsKey(f.ArchetypeId) ? f.ArchetypeId : "slime";
                var ent = SpawnEntity(f.EntityId, f.DisplayName, arch, BrainKind.LuaFollower, f.FactionId, f.X, f.Y, f.Z);
                ent.Identity.OwnerEntityId = f.OwnerEntityId;
                ent.Identity.RootOwnerEntityId = f.RootOwnerEntityId;
                ent.Identity.ChainDepth = f.ChainDepth;
                ent.Transform.Floor = f.Floor;
                ent.Stats.Hp = Math.Clamp(f.Hp, 1f, ent.Stats.MaxHp);
                ent.Stats.Mp = Math.Clamp(f.Mp, 0f, ent.Stats.MaxMp);
                ent.Stats.Anima = Math.Max(0f, f.Anima);
                ent.Stats.PassiveOverdriveOn = f.PassiveOn;
                foreach (var kv in f.Inventory) ent.Inventory.Add(kv.Key, kv.Value);
                ent.Equipment.WeaponItemId = string.IsNullOrWhiteSpace(f.EquippedWeapon) ? null : f.EquippedWeapon;
                ent.Equipment.ArmorItemId = string.IsNullOrWhiteSpace(f.EquippedArmor) ? null : f.EquippedArmor;
                WorldSnapshotService.ApplyProgressionAndMacros(
                    ent, f.Progression, f.SlotAbilities, f.Macros, f.CustomizedMacroSlots, _catalog);

                var tier = f.Tier switch
                {
                    1 => ScriptTier.Reflex,
                    3 => ScriptTier.Commander,
                    _ => ScriptTier.Tactical
                };
                var fc = new FollowerComponent
                {
                    HomeX = f.HomeX,
                    HomeY = f.HomeY,
                    HomeFloor = f.HomeFloor,
                    DeathCount = f.DeathCount,
                    WoodCarried = ent.Inventory.GetCount("wood"),
                    Tier = tier,
                    EnablePathfinding = f.EnablePathfinding,
                    EnableBuildModule = f.EnableBuild
                };
                if (f.MemoryKv is { Count: > 0 })
                {
                    foreach (var kv in f.MemoryKv)
                    {
                        var norm = WorldSnapshotService.NormalizeKvValue(kv.Value);
                        if (norm is not null) fc.MemoryKv[kv.Key] = norm;
                    }
                }
                ent.Follower = fc;
                _followerScheduler.UploadScript(ent, f.LuaSource, f.BlockGraphJson, tier, f.EnablePathfinding, f.EnableBuild, out _);
                if (f.EntityId > maxEntityId) maxEntityId = f.EntityId;
            }
        }

        foreach (var mob in snap.Mobs)
        {
            string arch = _catalog.Archetypes.ContainsKey(mob.ArchetypeId) ? mob.ArchetypeId : "goblin";
            ulong id = _gateway.AllocateEntityId();
            var ent = SpawnEntity(id, mob.Name, arch, BrainKind.UtilityAi, mob.FactionId, mob.X, mob.Y, mob.Z);
            ent.Transform.Floor = mob.Floor;
            ent.Stats.Hp = Math.Clamp(mob.Hp, 1f, ent.Stats.MaxHp);
            ent.Stats.Anima = Math.Max(0f, mob.Anima);
            if (mob.Inventory is { Count: > 0 })
            {
                foreach (var kv in mob.Inventory) ent.Inventory.Add(kv.Key, kv.Value);
            }
            ent.Equipment.WeaponItemId = string.IsNullOrWhiteSpace(mob.EquippedWeapon) ? null : mob.EquippedWeapon;
            ent.Equipment.ArmorItemId = string.IsNullOrWhiteSpace(mob.EquippedArmor) ? null : mob.EquippedArmor;
            if (id > maxEntityId) maxEntityId = id;

            var mem = new MemoryComponent
            {
                HomeX = mob.HomeX,
                HomeY = mob.HomeY,
                GoalX = mob.X,
                GoalY = mob.Y
            };

            for (int i = 0; i < Math.Min(mob.Social.Count, MemoryComponent.SocialCapacity); i++)
            {
                var s = mob.Social[i];
                mem.Social[i] = new SocialRecord
                {
                    TargetId = s.TargetId,
                    LastUpdatedTick = s.LastUpdatedTick,
                    LastSeenX = s.LastSeenX,
                    LastSeenY = s.LastSeenY,
                    Trust = s.Trust,
                    Fear = s.Fear,
                    Familiarity = s.Familiarity,
                    LastVerb = (MemoryVerb)s.LastVerb,
                    Flags = (SocialFlags)s.Flags,
                    InteractionCount = s.InteractionCount
                };
            }

            for (int i = 0; i < Math.Min(mob.Episodes.Count, MemoryComponent.EpisodeCapacity); i++)
            {
                var ep = mob.Episodes[i];
                mem.Episodes[i] = new EpisodicMemory
                {
                    SubjectId = ep.SubjectId,
                    Tick = ep.Tick,
                    TileX = ep.TileX,
                    TileY = ep.TileY,
                    TileZ = ep.TileZ,
                    Verb = (MemoryVerb)ep.Verb,
                    Importance = ep.Importance,
                    ContextTag = ep.ContextTag,
                    PayloadId = ep.PayloadId,
                    Confidence = ep.Confidence
                };
                mem.EpisodeWriteCursor = (byte)((i + 1) % MemoryComponent.EpisodeCapacity);
            }

            ent.Memory = mem;
        }

        _worldItems.Clear();
        if (snap.WorldItems is { Count: > 0 })
        {
            foreach (var it in snap.WorldItems)
            {
                _worldItems.Add(new WorldItem
                {
                    Id = it.Id,
                    ItemKey = it.ItemKey,
                    X = it.X,
                    Y = it.Y,
                    Z = it.Z,
                    Floor = it.Floor,
                    OwnerEntityId = it.OwnerEntityId,
                    SourceName = it.SourceName,
                    CreatedTick = it.CreatedTick,
                    AnimaAmount = it.AnimaAmount,
                    LootItems = it.LootItems is not null ? new Dictionary<string, int>(it.LootItems) : null,
                    CorpseSnapshot = it.CorpseSnapshot
                });
                if (it.Id >= _nextItemId) _nextItemId = it.Id + 1;
            }
            _itemsDirty = true;
        }

        _gateway.EnsureNextEntityIdAbove(maxEntityId);
        _followerScheduler.RecalculateOwnerBudgets(_entities);
        return true;
    }

    public void ResetWorld()
    {
        _chunk = Chunk32.CreateStarterEmptyChunk();
        _tileHp.Clear();
        _structures.Clear();
        _tradeService.Clear();
        _offlinePlayers.Clear();
        _worldItems.Clear();
        _projectiles.Clear();
        _telegraphs.Clear();

        _gateway.ClearPersistedAccounts();
        foreach (var kv in _onlineAccountKeys)
        {
            _gateway.RegisterPersistedAccount(kv.Value, kv.Key);
        }

        var nonPlayers = _entities.Values.Where(e => e.Identity.Brain != BrainKind.PlayerControlled).Select(e => e.Id).ToList();
        foreach (ulong id in nonPlayers)
        {
            if (_entities.Remove(id))
            {
                _gateway.Broadcast(Opcode.EntityDespawn, _tick, new EntityDespawnPayload(id, "reset"));
            }
        }

        SpawnGoblinPack();
        SpawnDungeonGuardians();
        _gateway.Broadcast(Opcode.ChunkSnapshot, _tick, BuildChunkSnapshot(_chunk));
        _itemsDirty = true;

        if (!string.IsNullOrEmpty(_snapshotPath) && File.Exists(_snapshotPath))
        {
            File.Delete(_snapshotPath);
        }
    }

    /// <summary>
    /// Headless stress benchmark helper: spawns N memory-driven goblins and M sandboxed Lua followers directly.
    /// </summary>
    public void SpawnStressPopulation(int goblinCount, int followerCount)
    {
        var rng = new Random(1337);
        ulong syntheticOwnerId = _gateway.AllocateEntityId();
        var syntheticOwner = SpawnEntity(syntheticOwnerId, "BenchOwner", "dragon", BrainKind.PlayerControlled, 999, 16f, 16f, 1f);
        syntheticOwner.Stats.PowerBudgetMax = 100_000;

        for (int i = 0; i < goblinCount; i++)
        {
            ulong id = _gateway.AllocateEntityId();
            float x = 1.5f + (float)rng.NextDouble() * (Chunk32.Size - 3f);
            float y = 1.5f + (float)rng.NextDouble() * (Chunk32.Size - 3f);
            var g = SpawnEntity(id, $"Gob-{i}", "goblin", BrainKind.UtilityAi, GoblinAiSystem.GoblinFactionId, x, y, 1f);
            var mem = new MemoryComponent { HomeX = 6, HomeY = 7, GoalX = x, GoalY = y };
            mem.RecordEpisode(MemoryVerb.SawStructure, 0, 6, 7, 0, _tick, 190, 105, 0, 1000);
            mem.RecordEpisode(MemoryVerb.FoundResource, 0, 4, 4, 0, _tick, 150, 101, 0, 950);
            g.Memory = mem;
        }

        const string benchLua = """
            function on_tick()
              local me = ctx.self()
              local enemies = ctx.scanEntities(6, "hostile")
              if #enemies > 0 then
                if enemies[1].dist <= me.attackRange then act.attack(enemies[1].id)
                else act.moveTo(enemies[1].x, enemies[1].y) end
                return
              end
              local trees = ctx.scanTiles(8, "wood")
              if #trees > 0 then act.moveTo(trees[1].x + 0.5, trees[1].y + 0.5) end
            end
            """;

        for (int i = 0; i < followerCount; i++)
        {
            ulong id = _gateway.AllocateEntityId();
            float x = 2.0f + (float)rng.NextDouble() * (Chunk32.Size - 4f);
            float y = 2.0f + (float)rng.NextDouble() * (Chunk32.Size - 4f);
            var f = SpawnEntity(id, $"Bot-{i}", "slime", BrainKind.LuaFollower, 999, x, y, 1f);
            f.Identity.OwnerEntityId = syntheticOwnerId;
            f.Follower = new FollowerComponent
            {
                HomeX = x,
                HomeY = y,
                Tier = ScriptTier.Reflex,
                EnableBuildModule = true
            };
            _followerScheduler.UploadScript(f, benchLua, null, ScriptTier.Reflex, false, true, out _);
        }

        _followerScheduler.RecalculateOwnerBudgets(_entities);
    }

    public void Step()
    {
        _tick++;
        _tickTileChanges.Clear();
        _tickEvents.Clear();
        _tickDeadEntities.Clear();

        ProcessConnections();
        ProcessInboundMessages();
        SimulateEntities();
        SimulateProjectilesAndTelegraphs();
        ProcessDeathsAndPickups();
        FlushNetworkDeltas();

        // Periodic background autosave every 30s when persistence is enabled
        if (!string.IsNullOrEmpty(_snapshotPath) && _tick % 900 == 0)
        {
            SaveSnapshot();
        }
    }

    public void SpawnGoblinPack()
    {
        int existingGoblins = _entities.Values.Count(e => e.Identity.Brain == BrainKind.UtilityAi && e.Transform.Floor == 0);
        int toSpawn = Math.Max(0, 8 - existingGoblins);
        if (toSpawn == 0) return;

        // 2 distinct tribes on the 64x64 harsh wilderness: NW Forest Camp (12,12) & SE Ruin Camp (51,50)
        (float X, float Y, short Hx, short Hy, float Anima)[] campSpawns =
        [
            (11.5f, 13.5f, 12, 12, 85f), (13.5f, 13.5f, 12, 12, 95f),
            (14.2f, 11.5f, 12, 12, 110f), (10.5f, 10.5f, 12, 12, 80f),
            (50.5f, 51.5f, 51, 50, 120f), (52.5f, 51.5f, 51, 50, 135f),
            (49.5f, 49.0f, 51, 50, 115f), (52.5f, 48.5f, 51, 50, 150f)
        ];

        for (int i = 0; i < toSpawn; i++)
        {
            int idx = (existingGoblins + i) % GoblinNames.Length;
            ulong id = _gateway.AllocateEntityId();
            var (sx, sy, hx, hy, anima) = campSpawns[idx];

            var goblin = SpawnEntity(
                id,
                displayName: GoblinNames[idx],
                archetypeId: "goblin",
                brain: BrainKind.UtilityAi,
                factionId: GoblinAiSystem.GoblinFactionId,
                x: sx,
                y: sy,
                z: 1.0f);
            goblin.Stats.Anima = anima;

            var mem = new MemoryComponent
            {
                HomeX = hx,
                HomeY = hy,
                DefaultStrangerTrust = -25,
                GoalX = sx,
                GoalY = sy
            };

            mem.RecordEpisode(MemoryVerb.SawStructure, 0, hx, hy, 0, _tick, importance: 190, contextTag: 105, confidence: 1000);
            goblin.Memory = mem;
        }
    }

    public void SpawnDungeonGuardians()
    {
        // B1 (-1) Guardians (West Crypt + East Mine Vault)
        if (_entities.Values.Count(e => e.Identity.Brain == BrainKind.UtilityAi && e.Transform.Floor == -1) < 4)
        {
            (string Name, string Arch, float X, float Y, short Hx, short Hy, float Anima, string? Weapon, string? Armor)[] b1Spawns =
            [
                ("Crypt Knight-1", "skeleton",       18.5f, 32.5f, 20, 32, 160f, null, null),
                ("Crypt Knight-2", "skeleton",       22.5f, 32.5f, 20, 32, 160f, null, null),
                ("Vault Raider",   "hobgoblin",      20.5f, 34.5f, 20, 32, 210f, "stone_blade", null),
                ("Cavern Slime-1", "predator_slime", 41.5f, 31.5f, 43, 32, 180f, null, null),
                ("Cavern Slime-2", "predator_slime", 44.5f, 31.5f, 43, 32, 180f, null, null),
                ("Crypt Lichling", "bone_mage",      43.5f, 33.5f, 43, 32, 240f, null, null)
            ];

            foreach (var sp in b1Spawns)
            {
                if (_entities.Values.Any(e => e.Transform.Floor == -1 && e.Identity.DisplayName == sp.Name)) continue;
                var ent = SpawnEntity(_gateway.AllocateEntityId(), sp.Name, sp.Arch, BrainKind.UtilityAi, GoblinAiSystem.GoblinFactionId, sp.X, sp.Y, 1.0f);
                ent.Transform.Floor = -1;
                ent.Stats.Anima = sp.Anima;
                ent.Equipment.WeaponItemId = sp.Weapon;
                ent.Equipment.ArmorItemId = sp.Armor;
                ent.Memory = new MemoryComponent { HomeX = sp.Hx, HomeY = sp.Hy, DefaultStrangerTrust = -45, GoalX = sp.X, GoalY = sp.Y };
                ent.Memory.RecordEpisode(MemoryVerb.SawStructure, 0, sp.Hx, sp.Hy, -1, _tick, importance: 180, contextTag: 105, confidence: 1000);
            }
        }

        // B2 (-2) Deep Abyssal Vault Boss & Acolytes
        if (!_entities.Values.Any(e => e.Identity.Brain == BrainKind.UtilityAi && e.Transform.Floor == -2))
        {
            var boss = SpawnEntity(_gateway.AllocateEntityId(), "Abyssal Warlord", "ogre_warlord", BrainKind.UtilityAi, GoblinAiSystem.GoblinFactionId, 42.5f, 31.5f, 1.0f);
            boss.Transform.Floor = -2;
            boss.Stats.Anima = 550f;
            boss.Equipment.WeaponItemId = "siege_hammer";
            boss.Equipment.ArmorItemId = "iron_plate";
            boss.Inventory.Add("gold", 8);
            boss.Inventory.Add("blood_vial", 2);
            boss.Memory = new MemoryComponent { HomeX = 42, HomeY = 33, DefaultStrangerTrust = -55, GoalX = 42.5f, GoalY = 31.5f };
            boss.Memory.RecordEpisode(MemoryVerb.SawStructure, 0, 42, 33, -2, _tick, importance: 190, contextTag: 105, confidence: 1000);

            (string Name, float X, float Y)[] acolytes = [("Abyssal Mage-1", 39.5f, 33.5f), ("Abyssal Mage-2", 45.5f, 33.5f)];
            foreach (var ac in acolytes)
            {
                var mage = SpawnEntity(_gateway.AllocateEntityId(), ac.Name, "bone_mage", BrainKind.UtilityAi, GoblinAiSystem.GoblinFactionId, ac.X, ac.Y, 1.0f);
                mage.Transform.Floor = -2;
                mage.Stats.Anima = 260f;
                mage.Memory = new MemoryComponent { HomeX = 42, HomeY = 33, DefaultStrangerTrust = -50, GoalX = ac.X, GoalY = ac.Y };
            }
        }
    }

    private void ProcessConnections()
    {
        while (_gateway.TryDequeueLeft(out var left) && left is not null)
        {
            ulong leftId = left.EntityId;
            _playerVisibleEntities.Remove(leftId);
            _tradeService.RemoveShop(leftId);

            bool isPersistent = _onlineAccountKeys.Remove(leftId, out var accKey) && !string.IsNullOrWhiteSpace(accKey);
            if (_entities.TryGetValue(leftId, out var leavingPlayer))
            {
                if (isPersistent)
                {
                    // Offline Empire: save player profile & KEEP all owned followers alive and working!
                    _offlinePlayers[accKey!] = WorldSnapshotService.CapturePlayerDto(leavingPlayer, accKey!);
                }
                _entities.Remove(leftId);
                _gateway.Broadcast(Opcode.EntityDespawn, _tick, new EntityDespawnPayload(leftId, "disconnected"));
            }

            if (isPersistent)
            {
                _followerScheduler.RecalculateOwnerBudgets(_entities);
            }
            else
            {
                // Anonymous ephemeral sessions despawn followers cleanly (keeps automated tests isolated)
                var owned = _entities.Values
                    .Where(e => IsOwnedByPlayer(e, leftId))
                    .Select(e => e.Id)
                    .ToList();
                foreach (ulong fid in owned)
                {
                    _tradeService.RemoveShop(fid);
                    if (_entities.Remove(fid))
                    {
                        _gateway.Broadcast(Opcode.EntityDespawn, _tick, new EntityDespawnPayload(fid, "owner_left"));
                    }
                }
            }
        }

        while (_gateway.TryDequeueJoined(out var joined) && joined is not null)
        {
            ulong joinedId = joined.EntityId;
            Entity player;
            string? welcomeBackMsg = null;

            if (!string.IsNullOrWhiteSpace(joined.AccountKey) &&
                _offlinePlayers.Remove(joined.AccountKey, out var saved))
            {
                string arch = _catalog.Archetypes.ContainsKey(saved.ArchetypeId) ? saved.ArchetypeId : "human";
                string displayName = !string.IsNullOrWhiteSpace(joined.DisplayName) ? joined.DisplayName : saved.DisplayName;
                player = SpawnEntity(
                    saved.EntityId,
                    displayName: displayName,
                    archetypeId: arch,
                    brain: BrainKind.PlayerControlled,
                    factionId: saved.FactionId,
                    x: saved.X,
                    y: saved.Y,
                    z: saved.Z);
                player.Transform.Floor = saved.Floor;
                player.Stats.Hp = Math.Clamp(saved.Hp, 1f, player.Stats.MaxHp);
                player.Stats.Mp = Math.Clamp(saved.Mp, 0f, player.Stats.MaxMp);
                player.Stats.Anima = Math.Max(0f, saved.Anima);
                player.Stats.PassiveOverdriveOn = saved.PassiveOn;
                foreach (var kv in saved.Inventory) player.Inventory.Add(kv.Key, kv.Value);
                player.Equipment.WeaponItemId = string.IsNullOrWhiteSpace(saved.EquippedWeapon) ? null : saved.EquippedWeapon;
                player.Equipment.ArmorItemId = string.IsNullOrWhiteSpace(saved.EquippedArmor) ? null : saved.EquippedArmor;
                WorldSnapshotService.ApplyProgressionAndMacros(
                    player, saved.Progression, saved.SlotAbilities, saved.Macros, saved.CustomizedMacroSlots, _catalog);

                _onlineAccountKeys[player.Id] = joined.AccountKey;
                _followerScheduler.RecalculateOwnerBudgets(_entities);

                int aliveFollowers = _entities.Values.Count(e => e.Follower is not null && IsOwnedByPlayer(e, player.Id) && e.Stats.Hp > 0);
                int ownClaims = _structures.Claims.Count(c => c.FactionId == player.Identity.FactionId);
                welcomeBackMsg = $"Welcome back, {player.Identity.DisplayName}! {aliveFollowers} follower(s) & {ownClaims} claim(s) active.";
            }
            else
            {
                player = SpawnEntity(
                    joinedId,
                    displayName: !string.IsNullOrWhiteSpace(joined.DisplayName) ? joined.DisplayName : $"Wanderer-{joinedId % 1000}",
                    archetypeId: "human",
                    brain: BrainKind.PlayerControlled,
                    factionId: (uint)joinedId,
                    x: 32.5f,
                    y: 32.5f,
                    z: 1.0f);
                player.Stats.Anima = 260f;
                player.Inventory.Add("wood", 20);
                player.Inventory.Add("stone", 20);
                player.Inventory.Add("gold", 30);
                player.Inventory.Add("meat", 2);

                if (!string.IsNullOrWhiteSpace(joined.AccountKey))
                {
                    _onlineAccountKeys[player.Id] = joined.AccountKey;
                }
            }

            _playerVisibleEntities[player.Id] = new HashSet<ulong> { player.Id };

            _gateway.SendTo(player.Id, Opcode.Welcome, _tick,
                new WelcomePayload(player.Id, TickRateHz, Chunk32.Size, BuildItemDefDtos()));
            _gateway.SendTo(player.Id, Opcode.ChunkSnapshot, _tick, BuildChunkSnapshot(_chunk));
            _gateway.SendTo(player.Id, Opcode.EntitySpawn, _tick, BuildEntitySpawn(player));
            _gateway.SendTo(player.Id, Opcode.WorldItemSync, _tick, BuildWorldItemsPayloadForPlayer(player));
            player.AppearanceDirty = false;
            MarkBaselineSent(player);
            SendCombatState(player);
            SendFollowerTelemetry(player);

            if (welcomeBackMsg is not null)
            {
                _tickEvents.Add(new WorldEventDto("notice", "welcome_back", player.Id,
                    [player.Transform.X, player.Transform.Y, 1f], welcomeBackMsg, Color: "#7ee787", Floor: player.Transform.Floor));
            }
        }
    }

    private void ProcessInboundMessages()
    {
        while (_gateway.TryDequeueInbound(out var msg) && msg is not null)
        {
            if (!_entities.TryGetValue(msg.EntityId, out var entity)) continue;

            if (msg.Op == Opcode.UploadScript)
            {
                HandleUploadScript(entity, msg.Data);
                continue;
            }

            if (msg.Op == Opcode.RtsCommand)
            {
                HandleRtsCommand(entity, msg.Data);
                continue;
            }

            if (msg.Op == Opcode.SaveMacro)
            {
                HandleSaveMacro(entity, msg.Data);
                continue;
            }

            if (msg.Op == Opcode.TradeAction)
            {
                HandleTradeAction(entity, msg.Data);
                continue;
            }

            if (msg.Op == Opcode.DebugCommand)
            {
                HandleDebugCommand(entity, msg.Data);
                continue;
            }

            if (msg.Op != Opcode.PlayerInput) continue;

            var input = msg.Data.Deserialize<PlayerInputPayload>();
            if (input is null) continue;

            // Only update ManualMove when this packet is a keyboard steering packet (no discrete action)
            if (string.IsNullOrWhiteSpace(input.Action))
            {
                entity.Input.ManualMoveX = Math.Clamp(input.Dx, -1f, 1f);
                entity.Input.ManualMoveY = Math.Clamp(input.Dy, -1f, 1f);
                entity.Input.MoveZ = Math.Clamp(input.Dz, -1f, 1f);

                if (MathF.Abs(entity.Input.ManualMoveX) > 0.05f || MathF.Abs(entity.Input.ManualMoveY) > 0.05f)
                {
                    entity.Combat.ClearMoveGoal();
                    entity.Combat.AutoTargetId = 0;
                    entity.Combat.CancelWindup();
                    entity.Path.Clear();
                }
            }

            if (float.IsFinite(input.Yaw))
            {
                entity.Input.AimYaw = input.Yaw;
            }

            if (!string.IsNullOrWhiteSpace(input.Action))
            {
                if (entity.ActionQueue.Count < 8)
                {
                    entity.ActionQueue.Enqueue(new QueuedAction(
                        input.Action,
                        input.Arg,
                        input.TileX,
                        input.TileY,
                        input.WorldX,
                        input.WorldY));
                }
            }
        }
    }

    private void SimulateEntities()
    {
        _spatialGrid.Rebuild(_entities.Values);
        var snapshot = _entities.Values.ToList();
        foreach (var entity in snapshot)
        {
            if (entity.Stats.Hp <= 0) continue;

            SimulateAnimaPassiveUpkeep(entity);

            if (entity.Identity.Brain == BrainKind.UtilityAi)
            {
                int itemsBefore = _worldItems.Count;
                _goblinAi.UpdateGoblin(
                    entity,
                    _tick,
                    _chunk,
                    _pathfinder,
                    _spatialGrid,
                    _entities,
                    _worldItems,
                    _telegraphs,
                    _transformService,
                    _tickTileChanges,
                    _tickEvents,
                    ExecuteAutoAttackImpact,
                    ExecuteWallAttack,
                    ExecuteCastAbility,
                    _tradeService);
                if (_worldItems.Count != itemsBefore)
                {
                    _itemsDirty = true;
                }
            }
            else if (entity.Identity.Brain == BrainKind.LuaFollower)
            {
                _followerScheduler.UpdateFollower(
                    entity,
                    _tick,
                    _chunk,
                    _pathfinder,
                    _spatialGrid,
                    _entities,
                    _telegraphs,
                    _tickTileChanges,
                    _tickEvents,
                    FireFollowerAutoAttack,
                    ExecuteCastAbility,
                    ExecuteCastSkillById,
                    ExecuteFollowerSacrifice,
                    (creator, arch, seed) => TrySpawnFollowerFrom(creator, arch, seed),
                    _structures,
                    _tradeService,
                    ExecuteEntityTalk,
                    ExecuteEntityOfferTrade,
                    ExecuteEntityTransferItem,
                    ExecuteEntityCraft,
                    ExecuteEntityEquip,
                    ExecuteEntityUseItem,
                    GetWeaponSiegeMult,
                    ExecuteEntityUseStairs,
                    ExecuteEntityToggleDoor);
            }
            else
            {
                HandlePendingActions(entity);
                SimulatePlayerCombatAndWaypoint(entity);
            }

            SimulateMovement(entity);
        }

        ResolveEntitySeparation(snapshot);
        HandleUnsupportedUpperFloorFall();

        // Closed-loop Wilderness Anima Tax redistribution: feeds distant wild goblins so empires fuel wilderness danger!
        if (_tick % 450 == 0 && _wildernessAnimaPool >= 25f)
        {
            var wildGoblins = _entities.Values.Where(e => e.Identity.Brain == BrainKind.UtilityAi && e.Stats.Hp > 0).ToList();
            if (wildGoblins.Count > 0)
            {
                float grant = MathF.Min(40f, _wildernessAnimaPool);
                _wildernessAnimaPool -= grant;
                var lucky = wildGoblins[(int)(_tick % (uint)wildGoblins.Count)];
                lucky.Stats.Anima += grant;
                lucky.Stats.MaxHp += 8f;
                lucky.Stats.Hp = MathF.Min(lucky.Stats.MaxHp, lucky.Stats.Hp + 8f);
                lucky.Stats.AttackPower += 1f;
                _evolutionTree.TryEvaluateAutomaticEvolution(lucky, "on_anima_gain", _chunk, _transformService, _tickTileChanges, _tickEvents, out _);
            }
        }
    }

    private void SimulateAnimaPassiveUpkeep(Entity entity)
    {
        if (entity.Stats.IsGodMode)
        {
            entity.Stats.Hp = entity.Stats.MaxHp;
            entity.Stats.Mp = entity.Stats.MaxMp;
            entity.Stats.Anima = MathF.Max(entity.Stats.Anima, 9999f);
        }

        // Bleed DoT ticking every 0.5s (15 ticks)
        if (_tick < entity.Combat.BleedUntilTick && _tick >= entity.Combat.NextBleedTick && entity.Combat.BleedDps > 0f && !entity.Stats.IsGodMode)
        {
            entity.Combat.NextBleedTick = _tick + 15;
            float bleedDmg = MathF.Max(1f, MathF.Round(entity.Combat.BleedDps * 0.5f));
            Entity attacker = _entities.TryGetValue(entity.Combat.BleedAttackerId, out var a) ? a : entity;
            ApplyDamageToVictim(attacker, entity, bleedDmg, "bleed_tick", null);
            if (entity.Stats.Hp <= 0f) return;
        }

        // Natural MP regeneration every tick for all living entities
        if (entity.Stats.Mp < entity.Stats.MaxMp)
        {
            entity.Stats.Mp = MathF.Min(entity.Stats.MaxMp, entity.Stats.Mp + entity.Stats.MpRegenPerSec * FixedDeltaSeconds);
        }

        // Temporary Food Buff regeneration (applies even when Overdrive Passive is OFF!)
        if (_tick < entity.Combat.FoodBuffUntilTick)
        {
            if (entity.Combat.FoodHpRegen > 0f && entity.Stats.Hp < entity.Stats.MaxHp)
            {
                entity.Stats.Hp = MathF.Min(entity.Stats.MaxHp, entity.Stats.Hp + entity.Combat.FoodHpRegen * FixedDeltaSeconds);
            }
            if (entity.Combat.FoodMpRegen > 0f && entity.Stats.Mp < entity.Stats.MaxMp)
            {
                entity.Stats.Mp = MathF.Min(entity.Stats.MaxMp, entity.Stats.Mp + entity.Combat.FoodMpRegen * FixedDeltaSeconds);
            }
        }

        if (!entity.Stats.PassiveOverdriveOn) return;

        float drainPerSec = entity.Stats.PassiveDrainPerSec > 0f ? entity.Stats.PassiveDrainPerSec : 8f;
        float drainThisTick = drainPerSec * FixedDeltaSeconds;

        if (entity.Stats.Anima <= drainThisTick)
        {
            entity.Stats.Anima = 0f;
            entity.Stats.PassiveOverdriveOn = false;
            if (entity.Identity.Brain == BrainKind.PlayerControlled)
            {
                _tickEvents.Add(new WorldEventDto("notice", "anima_depleted", entity.Id,
                    [entity.Transform.X, entity.Transform.Y, entity.Transform.Z],
                    $"Anima depleted — {entity.Stats.PassiveName} turned OFF!"));
            }
            return;
        }

        entity.Stats.Anima -= drainThisTick;

        // Race-signature overpowered passives!
        if (entity.Body.ActiveTraits.Contains("vampiric_regen"))
        {
            // Crimson Vampire signature: extreme Blood Regeneration!
            float regenPerSec = entity.Body.ArchetypeId == "vampire" ? 48f : 26f;
            if (entity.Stats.Hp < entity.Stats.MaxHp)
            {
                entity.Stats.Hp = MathF.Min(entity.Stats.MaxHp, entity.Stats.Hp + regenPerSec * FixedDeltaSeconds);
            }
        }
        else if (entity.Body.ActiveTraits.Contains("abyssal_mp_well"))
        {
            // Arch-Lich signature: extreme MP generation (+ cooldown reduction on casts!)
            if (entity.Stats.Mp < entity.Stats.MaxMp)
            {
                entity.Stats.Mp = MathF.Min(entity.Stats.MaxMp, entity.Stats.Mp + 48f * FixedDeltaSeconds);
            }
        }
        else
        {
            float regenPerSec = entity.Body.ArchetypeId == "dragon" ? 42f : 14f;
            if (entity.Stats.Hp < entity.Stats.MaxHp)
            {
                entity.Stats.Hp = MathF.Min(entity.Stats.MaxHp, entity.Stats.Hp + regenPerSec * FixedDeltaSeconds);
            }
        }
    }

    private void ResolveEntitySeparation(List<Entity> snapshot)
    {
        for (int i = 0; i < snapshot.Count; i++)
        {
            var a = snapshot[i];
            if (a.Stats.Hp <= 0 || a.Transform.Z >= 1.8f) continue;

            _spatialGrid.QueryRadius(a.Transform.X, a.Transform.Y, a.Transform.Radius + 1.25f, _sepScratch);
            for (int j = 0; j < _sepScratch.Count; j++)
            {
                var b = _sepScratch[j];
                if (b.Id <= a.Id || b.Stats.Hp <= 0 || b.Transform.Z >= 1.8f || b.Transform.Floor != a.Transform.Floor) continue;

                float dx = b.Transform.X - a.Transform.X;
                float dy = b.Transform.Y - a.Transform.Y;
                float minDist = (a.Transform.Radius + b.Transform.Radius) * 0.92f;
                float dSq = dx * dx + dy * dy;
                if (dSq >= minDist * minDist) continue;

                float dist = MathF.Sqrt(dSq);
                float nx, ny;
                if (dist < 0.001f)
                {
                    nx = 1f;
                    ny = 0f;
                    dist = 0.001f;
                }
                else
                {
                    nx = dx / dist;
                    ny = dy / dist;
                }

                float push = (minDist - dist) * 0.35f;
                float ax = Math.Clamp(a.Transform.X - nx * push, a.Transform.Radius + 0.05f, Chunk32.Size - a.Transform.Radius - 0.05f);
                float ay = Math.Clamp(a.Transform.Y - ny * push, a.Transform.Radius + 0.05f, Chunk32.Size - a.Transform.Radius - 0.05f);
                if (CanOccupy(a, ax, ay, false))
                {
                    a.Transform.X = ax;
                    a.Transform.Y = ay;
                }

                float bx = Math.Clamp(b.Transform.X + nx * push, b.Transform.Radius + 0.05f, Chunk32.Size - b.Transform.Radius - 0.05f);
                float by = Math.Clamp(b.Transform.Y + ny * push, b.Transform.Radius + 0.05f, Chunk32.Size - b.Transform.Radius - 0.05f);
                if (CanOccupy(b, bx, by, false))
                {
                    b.Transform.X = bx;
                    b.Transform.Y = by;
                }
            }
        }
    }

    private void HandlePendingActions(Entity entity)
    {
        while (entity.ActionQueue.TryDequeue(out var act))
        {
            HandleSingleAction(entity, act);
        }
    }

    private void HandleSingleAction(Entity entity, QueuedAction queued)
    {
        string action = queued.Action;
        string? arg = queued.Arg;
        int tx = queued.TileX;
        int ty = queued.TileY;
        float wx = queued.WorldX;
        float wy = queued.WorldY;

        switch (action)
        {
            // Albion Right-Click Ground: move to waypoint (cancels attack backswing for orb-walking!)
            case "move_to":
            {
                entity.Combat.AutoTargetId = 0;
                entity.Combat.CancelWindup();
                entity.Combat.AttackMoveActive = false;
                entity.Combat.HasMoveGoal = true;
                entity.Combat.MoveGoalX = Math.Clamp(wx, 0.6f, Chunk32.Size - 0.6f);
                entity.Combat.MoveGoalY = Math.Clamp(wy, 0.6f, Chunk32.Size - 0.6f);
                entity.Path.Clear();
                break;
            }

            // LoL/Albion Right-Click Enemy: lock auto-attack target!
            case "attack_target":
            {
                if (ulong.TryParse(arg, out ulong targetId) &&
                    targetId != entity.Id &&
                    _entities.TryGetValue(targetId, out var target) &&
                    target.Stats.Hp > 0 &&
                    target.Transform.Floor == entity.Transform.Floor)
                {
                    entity.Combat.AutoTargetId = targetId;
                    entity.Combat.ClearMoveGoal();
                    entity.Path.Clear();
                    SendCombatState(entity);
                }
                break;
            }

            // LoL Attack-Move (A + Left-Click): walk toward cursor, auto-locking nearest hostile!
            case "attack_move":
            {
                entity.Combat.AutoTargetId = 0;
                entity.Combat.HasMoveGoal = true;
                entity.Combat.AttackMoveActive = true;
                entity.Combat.MoveGoalX = Math.Clamp(wx, 0.6f, Chunk32.Size - 0.6f);
                entity.Combat.MoveGoalY = Math.Clamp(wy, 0.6f, Chunk32.Size - 0.6f);
                entity.Path.Clear();
                break;
            }

            // LoL Stop command (S key)
            case "stop":
            {
                entity.Combat.ClearMoveGoal();
                entity.Combat.AutoTargetId = 0;
                entity.Combat.CancelWindup();
                entity.Path.Clear();
                break;
            }

            // Q / W / E Composable Abilities
            case "cast" when !string.IsNullOrWhiteSpace(arg):
            {
                ExecuteCastAbility(entity, arg, wx, wy);
                break;
            }

            case "morph" when !string.IsNullOrWhiteSpace(arg):
            {
                if (entity.Progression.EvolutionLocked)
                {
                    _tickEvents.Add(new WorldEventDto(
                        "notice", "evo_locked", entity.Id,
                        [entity.Transform.X, entity.Transform.Y, entity.Transform.Z],
                        $"Your {entity.Body.ArchetypeId} evolution is permanent and one-way!"));
                    break;
                }
                if (_transformService.TryTransform(entity, arg, _chunk, _tickTileChanges, out var failReason))
                {
                    _tickEvents.Add(new WorldEventDto(
                        "transform", entity.Body.ArchetypeId, entity.Id,
                        [entity.Transform.X, entity.Transform.Y, entity.Transform.Z],
                        $"Morphed into {entity.Body.ArchetypeId}"));
                    SendCombatState(entity);
                }
                else if (failReason is not null)
                {
                    _tickEvents.Add(new WorldEventDto(
                        "notice", "transform_blocked", entity.Id,
                        [entity.Transform.X, entity.Transform.Y, entity.Transform.Z],
                        failReason));
                }
                break;
            }

            case "evolve":
            {
                _tickEvents.Add(new WorldEventDto(
                    "notice", "evo_auto", entity.Id,
                    [entity.Transform.X, entity.Transform.Y, 1f],
                    "Evolutions trigger AUTOMATICALLY through hidden world actions — discover them by playing or decoding Memory Shards!"));
                break;
            }

            case "unlock_child" when !string.IsNullOrWhiteSpace(arg):
            {
                TryUnlockChildSkill(entity, arg);
                break;
            }

            case "copy_skill":
            {
                TryCopyTargetSkill(entity, arg);
                break;
            }

            case "toggle_fly":
            {
                ToggleFlight(entity);
                break;
            }

            case "toggle_passive":
            {
                if (!entity.Stats.PassiveOverdriveOn && entity.Stats.Anima < 5f)
                {
                    _tickEvents.Add(new WorldEventDto("notice", "no_anima", entity.Id,
                        [entity.Transform.X, entity.Transform.Y, entity.Transform.Z],
                        "Not enough Anima to activate Overdrive Passive!"));
                }
                else
                {
                    entity.Stats.PassiveOverdriveOn = !entity.Stats.PassiveOverdriveOn;
                    SendCombatState(entity);
                    _tickEvents.Add(new WorldEventDto("buff", "passive_toggle", entity.Id,
                        [entity.Transform.X, entity.Transform.Y, entity.Transform.Z],
                        entity.Stats.PassiveOverdriveOn ? "Overdrive Passive ON (draining Anima!)" : "Overdrive Passive OFF",
                        Color: entity.Stats.PassiveOverdriveOn ? "#ff5555" : "#8b949e"));
                }
                break;
            }

            case "revive_corpse":
            {
                TryReviveNearbyFollowerCorpse(entity);
                break;
            }

            case "drop_meat":
            {
                DropMeatFrom(entity, entity.Transform.X + MathF.Cos(entity.Transform.YawRad) * 1.1f,
                    entity.Transform.Y + MathF.Sin(entity.Transform.YawRad) * 1.1f);
                break;
            }

            case "barter":
            {
                TryBarterWithNearbyGoblin(entity);
                break;
            }

            case "respawn_goblins":
            {
                SpawnGoblinPack();
                SpawnDungeonGuardians();
                _tickEvents.Add(new WorldEventDto(
                    "notice", "respawn", entity.Id,
                    [entity.Transform.X, entity.Transform.Y, entity.Transform.Z],
                    "Wild tribes & dungeon guardians reinforced!"));
                break;
            }

            case "save_world":
            {
                bool saved = SaveSnapshot();
                _tickEvents.Add(new WorldEventDto(
                    "notice", "save_world", entity.Id,
                    [entity.Transform.X, entity.Transform.Y, entity.Transform.Z],
                    saved ? "Saved world & goblin memories to JSON snapshot!" : "Persistence disabled (--no-save)"));
                break;
            }

            case "reset_world":
            {
                ResetWorld();
                _tickEvents.Add(new WorldEventDto(
                    "notice", "reset_world", entity.Id,
                    [entity.Transform.X, entity.Transform.Y, entity.Transform.Z],
                    "World reset to fresh starter chunk!"));
                break;
            }

            case "summon_follower":
            {
                TrySpawnFollowerFrom(entity, string.IsNullOrWhiteSpace(arg) ? "slime" : arg, 80f);
                break;
            }

            case "dismiss_follower":
            {
                var owned = _entities.Values.LastOrDefault(e => IsOwnedByPlayer(e, entity.Id));
                if (owned is not null && _entities.Remove(owned.Id))
                {
                    _tradeService.RemoveShop(owned.Id);
                    _gateway.Broadcast(Opcode.EntityDespawn, _tick, new EntityDespawnPayload(owned.Id, "dismissed"));
                    _followerScheduler.RecalculateOwnerBudgets(_entities);
                    SendFollowerTelemetry(entity);
                    _tickEvents.Add(new WorldEventDto(
                        "notice", "follower_dismissed", entity.Id,
                        [entity.Transform.X, entity.Transform.Y, entity.Transform.Z],
                        $"Dismissed {owned.Identity.DisplayName}"));
                }
                break;
            }

            case "build_wall":
            case "build_structure":
            {
                if (!IsInTileRange(entity, tx, ty, 5.2f))
                {
                    _tickEvents.Add(new WorldEventDto("notice", "build_range", entity.Id,
                        [entity.Transform.X, entity.Transform.Y, entity.Transform.Z], "Move closer to build there!"));
                    break;
                }
                string structType = action == "build_wall" ? "wood_wall" : (string.IsNullOrWhiteSpace(arg) ? "wood_wall" : arg);
                if (_structures.TryPlaceStructure(entity, structType, tx, ty, _chunk, _catalog, _tickTileChanges, _tickEvents, out var failReason))
                {
                    SendCombatState(entity);
                }
                else if (failReason is not null)
                {
                    _tickEvents.Add(new WorldEventDto("notice", "build_blocked", entity.Id,
                        [entity.Transform.X, entity.Transform.Y, entity.Transform.Z], failReason, Color: "#ff7b72"));
                }
                break;
            }

            case "dig_tile":
            case "break_tile":
            {
                TryBreakTile(entity, tx, ty);
                break;
            }

            case "craft" when !string.IsNullOrWhiteSpace(arg):
            {
                ExecuteEntityCraft(entity, arg);
                break;
            }

            case "equip_item" when !string.IsNullOrWhiteSpace(arg):
            {
                ExecuteEntityEquip(entity, arg);
                break;
            }

            case "use_item" when !string.IsNullOrWhiteSpace(arg):
            {
                ExecuteEntityUseItem(entity, arg);
                break;
            }

            case "interact":
            case "toggle_door":
            case "use_stairs":
            {
                string? stairsErr = null;
                // Stairs take priority when standing on/adjacent to stairs
                if (action != "toggle_door" &&
                    _structures.TryUseStairs(entity, _chunk, _tickEvents, out _, out stairsErr,
                        tx > 0 || ty > 0 ? tx : null, tx > 0 || ty > 0 ? ty : null))
                {
                    entity.AppearanceDirty = true;
                    SendCombatState(entity);
                    break;
                }
                else if (action == "use_stairs" && stairsErr is not null)
                {
                    _tickEvents.Add(new WorldEventDto("notice", "stairs_blocked", entity.Id,
                        [entity.Transform.X, entity.Transform.Y, entity.Transform.Z], stairsErr));
                    break;
                }

                int? htx = tx > 0 || ty > 0 ? tx : null;
                int? hty = tx > 0 || ty > 0 ? ty : null;
                if (_structures.TryToggleDoorOrGate(entity, htx, hty, _chunk, _tickTileChanges, _tickEvents, out var doorErr))
                {
                    break;
                }

                // If no stairs/door in range, talk to the nearest NPC Follower on the same floor!
                if (action == "interact")
                {
                    Entity? nearbyNpc = null;
                    float bestDSq = 5.2f * 5.2f;
                    foreach (var cand in _entities.Values)
                    {
                        if (cand.Id == entity.Id || cand.Follower is null || cand.Stats.Hp <= 0) continue;
                        if (cand.Transform.Floor != entity.Transform.Floor) continue;
                        float dSq = DistSq(entity.Transform.X, entity.Transform.Y, cand.Transform.X, cand.Transform.Y);
                        if (dSq < bestDSq)
                        {
                            bestDSq = dSq;
                            nearbyNpc = cand;
                        }
                    }
                    if (nearbyNpc is not null)
                    {
                        ExecuteEntityTalk(entity, nearbyNpc.Id, "Hello");
                        break;
                    }
                }

                if (doorErr is not null)
                {
                    _tickEvents.Add(new WorldEventDto("notice", "interact_blocked", entity.Id,
                        [entity.Transform.X, entity.Transform.Y, entity.Transform.Z], doorErr, Color: "#ff7b72"));
                }
                break;
            }
        }
    }

    private void SimulatePlayerCombatAndWaypoint(Entity player)
    {
        var combat = player.Combat;

        // Always reset effective per-tick steering first so server steering NEVER masquerades as manual input!
        player.Input.MoveX = 0f;
        player.Input.MoveY = 0f;

        // If manual arrow keys are currently held, steer directly and return
        if (MathF.Abs(player.Input.ManualMoveX) > 0.05f || MathF.Abs(player.Input.ManualMoveY) > 0.05f)
        {
            player.Input.MoveX = player.Input.ManualMoveX;
            player.Input.MoveY = player.Input.ManualMoveY;
            return;
        }

        bool isFlying = player.Transform.Z >= 1.8f && (player.Body.Movement & MovementModes.Fly) != 0;
        bool canSwim = (player.Body.Movement & MovementModes.Swim) != 0;
        bool canCrush = player.Body.ActiveTraits.Contains("siege_crusher");

        // Attack-Move auto-acquires nearest hostile within sight/attack envelope
        if (combat.AttackMoveActive && combat.AutoTargetId == 0)
        {
            var acquired = FindNearestHostile(player, MathF.Max(player.Stats.AttackRange + 3.0f, 7.5f));
            if (acquired is not null)
            {
                combat.AutoTargetId = acquired.Id;
                player.Path.Clear();
            }
        }

        // LoL Auto-Attack State Machine
        if (combat.AutoTargetId != 0)
        {
            if (!_entities.TryGetValue(combat.AutoTargetId, out var target) ||
                target.Stats.Hp <= 0 ||
                target.Transform.Floor != player.Transform.Floor)
            {
                combat.AutoTargetId = 0;
                combat.CancelWindup();
                player.Path.Clear();
            }
            else
            {
                float dx = target.Transform.X - player.Transform.X;
                float dy = target.Transform.Y - player.Transform.Y;
                float dist = MathF.Sqrt(dx * dx + dy * dy);
                float reach = player.Stats.AttackRange + target.Transform.Radius;

                player.Input.AimYaw = MathF.Atan2(dy, dx);

                if (combat.AttackPhase == AutoAttackPhase.Windup)
                {
                    if (_tick >= combat.WindupCompleteTick)
                    {
                        combat.AttackPhase = AutoAttackPhase.Idle;
                        combat.NextAutoAllowedTick = _tick + (uint)player.Stats.AttackCooldownTicks;
                        FireAutoAttack(player, target);
                    }
                    return;
                }

                if (dist <= reach)
                {
                    if (_tick >= combat.NextAutoAllowedTick)
                    {
                        combat.AttackPhase = AutoAttackPhase.Windup;
                        combat.WindupCompleteTick = _tick + (uint)player.Stats.AttackWindupTicks;
                    }
                    return;
                }

                // Out of range -> chase target dynamically using A* obstacle avoidance!
                var (sx, sy) = _pathfinder.ComputeSteerDirection(
                    _chunk, player.Path, _tick,
                    player.Transform.X, player.Transform.Y,
                    target.Transform.X, target.Transform.Y,
                    player.Transform.Radius, isFlying, canSwim, canCrush, player.Transform.Floor);
                player.Input.MoveX = sx;
                player.Input.MoveY = sy;
                return;
            }
        }

        // Albion Right-Click Move Waypoint steering (A* obstacle-avoiding!)
        if (combat.HasMoveGoal)
        {
            float dx = combat.MoveGoalX - player.Transform.X;
            float dy = combat.MoveGoalY - player.Transform.Y;
            float dist = MathF.Sqrt(dx * dx + dy * dy);
            int gtx = (int)MathF.Floor(combat.MoveGoalX);
            int gty = (int)MathF.Floor(combat.MoveGoalY);
            bool goalIsVoid = player.Transform.Floor > 0 && _chunk.GetGround(gtx, gty, player.Transform.Floor) == 0;
            bool goalTileSolid = !isFlying && !canCrush &&
                (goalIsVoid || _catalog.IsTileSolid(_chunk.GetStruct(gtx, gty, player.Transform.Floor)));
            float arriveDist = goalTileSolid ? (player.Transform.Radius + 0.72f) : 0.25f;

            if (dist <= arriveDist)
            {
                combat.ClearMoveGoal();
                player.Path.Clear();
            }
            else
            {
                var (sx, sy) = _pathfinder.ComputeSteerDirection(
                    _chunk, player.Path, _tick,
                    player.Transform.X, player.Transform.Y,
                    combat.MoveGoalX, combat.MoveGoalY,
                    player.Transform.Radius, isFlying, canSwim, canCrush, player.Transform.Floor);

                // Stop cleanly at upper-floor platform edge when player clicks far out into empty void!
                if (goalIsVoid && player.Transform.Floor > 0 && MathF.Abs(sx) + MathF.Abs(sy) > 0.05f)
                {
                    int aheadX = (int)MathF.Floor(player.Transform.X + sx * (player.Transform.Radius + 0.18f));
                    int aheadY = (int)MathF.Floor(player.Transform.Y + sy * (player.Transform.Radius + 0.18f));
                    if (_chunk.GetGround(aheadX, aheadY, player.Transform.Floor) == 0)
                    {
                        combat.ClearMoveGoal();
                        player.Path.Clear();
                        return;
                    }
                }

                player.Input.MoveX = sx;
                player.Input.MoveY = sy;
                if (MathF.Abs(sx) + MathF.Abs(sy) > 0.01f)
                {
                    player.Input.AimYaw = MathF.Atan2(sy, sx);
                }
            }
        }
    }

    private void FireFollowerAutoAttack(Entity follower, Entity target)
    {
        follower.Combat.NextAutoAllowedTick = _tick + (uint)follower.Stats.AttackCooldownTicks;
        FireAutoAttack(follower, target);
    }

    private void FireAutoAttack(Entity attacker, Entity target)
    {
        if (attacker.Stats.AutoProjectileSpeed > 0.1f)
        {
            // LoL-style homing ranged auto-attack bolt!
            float dx = target.Transform.X - attacker.Transform.X;
            float dy = target.Transform.Y - attacker.Transform.Y;
            float len = MathF.Max(0.01f, MathF.Sqrt(dx * dx + dy * dy));
            _projectiles.Add(new ActiveProjectile
            {
                Id = ++_nextCombatObjId,
                OwnerId = attacker.Id,
                FactionId = attacker.Identity.FactionId,
                AbilityId = "auto_attack",
                X = attacker.Transform.X,
                Y = attacker.Transform.Y,
                Z = attacker.Transform.Z,
                Floor = attacker.Transform.Floor,
                Vx = (dx / len) * attacker.Stats.AutoProjectileSpeed,
                Vy = (dy / len) * attacker.Stats.AutoProjectileSpeed,
                Speed = attacker.Stats.AutoProjectileSpeed,
                Radius = 0.24f,
                RemainingDist = attacker.Stats.AttackRange + 4f,
                Color = attacker.Body.ArchetypeId == "slime" ? "#40c4ff" : "#e6edf3",
                IsHomingAuto = true,
                HomingTargetId = target.Id,
                AutoDamage = GetEffectiveAttackPower(attacker)
            });
        }
        else
        {
            ExecuteAutoAttackImpact(attacker, target);
        }
    }

    private void ExecuteCastAbility(Entity caster, string slotOrMacroId, float targetX, float targetY)
    {
        ExecuteCastMacro(caster, slotOrMacroId, targetX, targetY);
    }

    private void ExecuteCastMacro(Entity caster, string slotOrMacroId, float targetX, float targetY)
    {
        if (caster.Combat.IsExecutingMacro || caster.Stats.Hp <= 0f) return;

        // 1. Check custom or default Spell Macro on this slot/id
        if (caster.Combat.Macros.TryGetValue(slotOrMacroId, out var macro) && macro.Steps.Count > 0)
        {
            caster.Combat.IsExecutingMacro = true;
            try
            {
                foreach (string stepSkillId in macro.Steps.Take(5))
                {
                    if (caster.Stats.Hp <= 0f) break;
                    ExecuteCastSkillById(caster, stepSkillId, targetX, targetY);
                }
            }
            finally
            {
                caster.Combat.IsExecutingMacro = false;
            }
            return;
        }

        // 2. Fallback to slot ability mapping or direct skill ID
        if (caster.Combat.SlotAbilities.TryGetValue(slotOrMacroId, out var slotAid))
        {
            ExecuteCastSkillById(caster, slotAid, targetX, targetY);
        }
        else if (_catalog.Abilities.ContainsKey(slotOrMacroId))
        {
            ExecuteCastSkillById(caster, slotOrMacroId, targetX, targetY);
        }
    }

    private CastModifierSnapshot ConsumeQueuedModifiers(Entity caster)
    {
        if (caster.Combat.QueuedModifiers.Count == 0)
        {
            return CastModifierSnapshot.Identity;
        }

        float dmgMult = 1f;
        float cdMult = 1f;
        float lifesteal = 0f;
        int splitCount = 1;
        bool addSlow = false;
        float rangeMult = 1f;
        int chainBounces = 0;
        float structMult = 1f;

        foreach (string modId in caster.Combat.QueuedModifiers)
        {
            if (!_catalog.Abilities.TryGetValue(modId, out var modDef)) continue;
            dmgMult *= modDef.ModDamageMult;
            cdMult *= modDef.ModCdMult;
            lifesteal += modDef.ModLifesteal;
            splitCount = Math.Max(splitCount, modDef.ModSplitCount);
            if (modDef.ModAddSlow) addSlow = true;
            rangeMult *= modDef.ModRangeMult;
            chainBounces = Math.Min(3, chainBounces + modDef.ModChainBounces);
            if (modDef.ModStructureMult > 0f) structMult *= modDef.ModStructureMult;
        }

        caster.Combat.QueuedModifiers.Clear();
        return new CastModifierSnapshot(dmgMult, MathF.Max(0.35f, cdMult), Math.Clamp(lifesteal, 0f, 0.75f), Math.Clamp(splitCount, 1, 3), addSlow, rangeMult, chainBounces, structMult);
    }

    private void ExecuteCastSkillById(Entity caster, string abilityId, float targetX, float targetY)
    {
        if (!_catalog.Abilities.TryGetValue(abilityId, out var def)) return;

        if (caster.Combat.AbilityReadyTick.TryGetValue(abilityId, out var readyTick) && _tick < readyTick)
        {
            return;
        }

        // TRUE ENTITY SYMMETRY: Players, Followers, AND Wild Mobs ALL pay Anima + MP costs!
        float animaCost = def.AnimaCost > 0f ? def.AnimaCost : 10f;
        float mpCost = def.MpCost;
        if (caster.Stats.Anima < animaCost)
        {
            if (caster.Identity.Brain == BrainKind.PlayerControlled)
            {
                _tickEvents.Add(new WorldEventDto("notice", "no_anima", caster.Id,
                    [caster.Transform.X, caster.Transform.Y, caster.Transform.Z],
                    $"Need {(int)animaCost} Anima to cast {def.Name}!"));
            }
            return;
        }
        if (mpCost > 0f && caster.Stats.Mp < mpCost)
        {
            if (caster.Identity.Brain == BrainKind.PlayerControlled)
            {
                _tickEvents.Add(new WorldEventDto("notice", "no_mp", caster.Id,
                    [caster.Transform.X, caster.Transform.Y, caster.Transform.Z],
                    $"Need {(int)mpCost} MP to cast {def.Name}!"));
            }
            return;
        }

        caster.Stats.Anima -= animaCost;
        if (mpCost > 0f) caster.Stats.Mp = MathF.Max(0f, caster.Stats.Mp - mpCost);

        // Next-Cast Modifier skills queue onto the entity's modifier stack instead of firing immediately!
        if (def.Kind.Equals("Modifier", StringComparison.OrdinalIgnoreCase) || def.Delivery == "SelfModifier")
        {
            if (caster.Combat.QueuedModifiers.Count < 4 &&
                !caster.Combat.QueuedModifiers.Contains(def.Id, StringComparer.OrdinalIgnoreCase))
            {
                caster.Combat.QueuedModifiers.Add(def.Id);
            }
            uint modCdTicks = (uint)Math.Max(4, (int)MathF.Round(def.CooldownSec * TickRateHz));
            caster.Combat.AbilityReadyTick[abilityId] = _tick + modCdTicks;
            if (def.Category.Equals("Magic", StringComparison.OrdinalIgnoreCase))
                caster.Progression.MagicCastsTotal++;
            caster.Progression.AddMastery(def.Id, 14f);
            _tickEvents.Add(new WorldEventDto("buff", def.Id, caster.Id,
                [caster.Transform.X, caster.Transform.Y, caster.Transform.Z],
                Color: def.Color));
            _evolutionTree.TryEvaluateAutomaticEvolution(caster, "on_cast", _chunk, _transformService, _tickTileChanges, _tickEvents, out _);
            return;
        }

        // Active Skill: Consume any queued Next-Cast Modifiers!
        var mods = ConsumeQueuedModifiers(caster);

        // Aim toward cursor/target
        float dx = targetX - caster.Transform.X;
        float dy = targetY - caster.Transform.Y;
        float dist = MathF.Sqrt(dx * dx + dy * dy);
        float yaw = dist > 0.05f ? MathF.Atan2(dy, dx) : caster.Transform.YawRad;
        caster.Transform.YawRad = yaw;
        caster.Input.AimYaw = yaw;

        // Arch-Lich signature passive reduces ability cooldowns by 45%, stacked with Quickened Cast!
        bool lichOverdrive = caster.Stats.PassiveOverdriveOn && caster.Body.ActiveTraits.Contains("abyssal_mp_well");
        float cdMult = (lichOverdrive ? 0.55f : 1.0f) * mods.CdMult;
        uint cdTicks = (uint)Math.Max(4, (int)MathF.Round(def.CooldownSec * cdMult * TickRateHz));
        caster.Combat.AbilityReadyTick[abilityId] = _tick + cdTicks;
        caster.Combat.CancelWindup();

        // Symmetric Cast Counters & Skill Mastery (ALL entities!)
        if (def.Category.Equals("Magic", StringComparison.OrdinalIgnoreCase))
            caster.Progression.MagicCastsTotal++;
        else if (def.Category.Equals("Weapon", StringComparison.OrdinalIgnoreCase))
            caster.Progression.WeaponCastsTotal++;

        float prevMastery = caster.Progression.GetMastery(def.Id);
        float newMastery = caster.Progression.AddMastery(def.Id, 14f);
        if (prevMastery < 100f && newMastery >= 100f && !string.IsNullOrEmpty(def.ChildSkillId))
        {
            if (caster.Identity.Brain == BrainKind.PlayerControlled)
            {
                _tickEvents.Add(new WorldEventDto("notice", "skill_mastered", caster.Id,
                    [caster.Transform.X, caster.Transform.Y, caster.Transform.Z],
                    $"MASTERED {def.Name} (100%)! Open [K] Skills to unlock child skill!", Color: "#f0c674"));
            }
            else if (caster.Stats.Anima >= def.ChildUnlockAnima &&
                _catalog.Abilities.TryGetValue(def.ChildSkillId, out var aiChild))
            {
                // AI mobs & followers auto-unlock child skills when they earn them!
                caster.Stats.Anima -= def.ChildUnlockAnima;
                caster.Progression.UnlockedChildSkills.Add(aiChild.Id);
                caster.Progression.KnownSkills.Add(aiChild.Id);
                caster.Combat.SlotAbilities["q"] = aiChild.Id;
            }
        }

        var payloads = def.Payloads ?? [];

        switch (def.Delivery)
        {
            case "MeleeArc":
            {
                float halfArc = (def.ArcDeg * MathF.PI / 180f) * 0.5f;
                _tickEvents.Add(new WorldEventDto("ability_arc", def.Id, caster.Id,
                    [caster.Transform.X, caster.Transform.Y, caster.Transform.Z], Color: def.Color));
                foreach (var target in _entities.Values.ToList())
                {
                    if (target.Id == caster.Id || target.Stats.Hp <= 0) continue;
                    if (target.Transform.Floor != caster.Transform.Floor) continue;
                    if (target.Identity.FactionId == caster.Identity.FactionId) continue;
                    float tx = target.Transform.X - caster.Transform.X;
                    float ty = target.Transform.Y - caster.Transform.Y;
                    float td = MathF.Sqrt(tx * tx + ty * ty);
                    if (td > def.Range * mods.RangeMult + target.Transform.Radius) continue;
                    float diff = MathF.Abs(NormalizeAngle(MathF.Atan2(ty, tx) - yaw));
                    if (diff <= halfArc + 0.2f)
                    {
                        ApplyPayloads(caster, target, payloads, def.Id, null, caster.Transform.X, caster.Transform.Y,
                            mods.DamageMult, mods.LifestealRatio, mods.AddSlow, mods.ChainBounces, mods.StructureMult);
                    }
                }
                break;
            }

            case "Projectile":
            {
                int count = mods.SplitCount;
                float spreadRad = 0.22f;
                for (int i = 0; i < count; i++)
                {
                    float offset = count == 1 ? 0f : (i - (count - 1) * 0.5f) * spreadRad;
                    float shotYaw = yaw + offset;
                    _projectiles.Add(new ActiveProjectile
                    {
                        Id = ++_nextCombatObjId,
                        OwnerId = caster.Id,
                        FactionId = caster.Identity.FactionId,
                        AbilityId = def.Id,
                        X = caster.Transform.X + MathF.Cos(shotYaw) * (caster.Transform.Radius + 0.25f),
                        Y = caster.Transform.Y + MathF.Sin(shotYaw) * (caster.Transform.Radius + 0.25f),
                        Z = caster.Transform.Z,
                        Floor = caster.Transform.Floor,
                        Vx = MathF.Cos(shotYaw) * def.Speed,
                        Vy = MathF.Sin(shotYaw) * def.Speed,
                        Speed = def.Speed,
                        Radius = def.Radius,
                        RemainingDist = def.Range * mods.RangeMult,
                        Color = def.Color,
                        DamageMult = mods.DamageMult,
                        LifestealRatio = mods.LifestealRatio,
                        AddSlow = mods.AddSlow,
                        ChainBounces = mods.ChainBounces,
                        StructureMult = mods.StructureMult,
                        Payloads = payloads
                    });
                }
                break;
            }

            case "TelegraphCone":
            {
                uint telTicks = (uint)Math.Max(4, (int)MathF.Round(def.TelegraphSec * TickRateHz));
                _telegraphs.Add(new ActiveTelegraph
                {
                    Id = ++_nextCombatObjId,
                    CasterId = caster.Id,
                    FactionId = caster.Identity.FactionId,
                    AbilityId = def.Id,
                    AbilityHash = ActiveTelegraph.HashAbilityId(def.Id),
                    Shape = "cone",
                    X = caster.Transform.X,
                    Y = caster.Transform.Y,
                    Z = caster.Transform.Z,
                    Floor = caster.Transform.Floor,
                    YawRad = yaw,
                    Range = def.Range * mods.RangeMult,
                    ArcRad = def.ArcDeg * MathF.PI / 180f,
                    Radius = def.Range * mods.RangeMult,
                    StartTick = _tick,
                    DetonateTick = _tick + telTicks,
                    Color = def.Color,
                    DamageMult = mods.DamageMult,
                    LifestealRatio = mods.LifestealRatio,
                    AddSlow = mods.AddSlow,
                    ChainBounces = mods.ChainBounces,
                    StructureMult = mods.StructureMult,
                    Payloads = payloads
                });
                break;
            }

            case "TelegraphCircle":
            {
                float clampedDist = MathF.Min(def.Range * mods.RangeMult, dist);
                float cx = Math.Clamp(caster.Transform.X + MathF.Cos(yaw) * clampedDist, 1f, Chunk32.Size - 1f);
                float cy = Math.Clamp(caster.Transform.Y + MathF.Sin(yaw) * clampedDist, 1f, Chunk32.Size - 1f);
                uint telTicks = (uint)Math.Max(4, (int)MathF.Round(def.TelegraphSec * TickRateHz));
                _telegraphs.Add(new ActiveTelegraph
                {
                    Id = ++_nextCombatObjId,
                    CasterId = caster.Id,
                    FactionId = caster.Identity.FactionId,
                    AbilityId = def.Id,
                    AbilityHash = ActiveTelegraph.HashAbilityId(def.Id),
                    Shape = "circle",
                    X = cx,
                    Y = cy,
                    Z = 1.0f,
                    Floor = caster.Transform.Floor,
                    YawRad = yaw,
                    Range = def.Range * mods.RangeMult,
                    Radius = def.Radius,
                    StartTick = _tick,
                    DetonateTick = _tick + telTicks,
                    Color = def.Color,
                    DamageMult = mods.DamageMult,
                    LifestealRatio = mods.LifestealRatio,
                    AddSlow = mods.AddSlow,
                    ChainBounces = mods.ChainBounces,
                    StructureMult = mods.StructureMult,
                    Payloads = payloads
                });
                break;
            }

            case "SelfDash":
            {
                float dashDist = MathF.Min(def.Range, MathF.Max(2.2f, dist));
                float stepX = MathF.Cos(yaw);
                float stepY = MathF.Sin(yaw);
                bool isFlying = caster.Transform.Z >= 1.8f;
                for (int s = 0; s < 8; s++)
                {
                    float nx = Math.Clamp(caster.Transform.X + stepX * (dashDist / 8f), caster.Transform.Radius + 0.1f, Chunk32.Size - caster.Transform.Radius - 0.1f);
                    float ny = Math.Clamp(caster.Transform.Y + stepY * (dashDist / 8f), caster.Transform.Radius + 0.1f, Chunk32.Size - caster.Transform.Radius - 0.1f);
                    if (!CanOccupy(caster, nx, ny, isFlying)) break;
                    caster.Transform.X = nx;
                    caster.Transform.Y = ny;
                }
                caster.Combat.ClearMoveGoal();
                ApplySelfPayloads(caster, payloads, def.Color);

                // Optional impact damage on landing (e.g., Slime Gel Bounce)
                if (payloads.Any(p => p.Type == "Damage"))
                {
                    foreach (var target in _entities.Values.ToList())
                    {
                        if (target.Id == caster.Id || target.Stats.Hp <= 0) continue;
                        if (target.Transform.Floor != caster.Transform.Floor) continue;
                        if (target.Identity.FactionId == caster.Identity.FactionId) continue;
                        if (DistSq(caster.Transform.X, caster.Transform.Y, target.Transform.X, target.Transform.Y) <=
                            (def.Radius * mods.RangeMult + target.Transform.Radius) * (def.Radius * mods.RangeMult + target.Transform.Radius))
                        {
                            ApplyPayloads(caster, target, payloads, def.Id, null, caster.Transform.X, caster.Transform.Y,
                                mods.DamageMult, mods.LifestealRatio, mods.AddSlow, mods.ChainBounces, mods.StructureMult);
                        }
                    }
                }
                _tickEvents.Add(new WorldEventDto("dash", def.Id, caster.Id,
                    [caster.Transform.X, caster.Transform.Y, caster.Transform.Z], Color: def.Color, Floor: caster.Transform.Floor));
                break;
            }

            case "SelfBuff":
            {
                ApplySelfPayloads(caster, payloads, def.Color);
                _tickEvents.Add(new WorldEventDto("buff", def.Id, caster.Id,
                    [caster.Transform.X, caster.Transform.Y, caster.Transform.Z],
                    Message: $"{def.Name}!", Color: def.Color, Floor: caster.Transform.Floor));
                break;
            }

            case "RadialPulse":
            {
                _tickEvents.Add(new WorldEventDto("radial_pulse", def.Id, caster.Id,
                    [caster.Transform.X, caster.Transform.Y, caster.Transform.Z], Color: def.Color, Floor: caster.Transform.Floor));
                foreach (var target in _entities.Values.ToList())
                {
                    if (target.Id == caster.Id || target.Stats.Hp <= 0) continue;
                    if (target.Transform.Floor != caster.Transform.Floor) continue;
                    if (target.Identity.FactionId == caster.Identity.FactionId) continue;
                    if (DistSq(caster.Transform.X, caster.Transform.Y, target.Transform.X, target.Transform.Y) <=
                        (def.Range * mods.RangeMult + target.Transform.Radius) * (def.Range * mods.RangeMult + target.Transform.Radius))
                    {
                        ApplyPayloads(caster, target, payloads, def.Id, null, caster.Transform.X, caster.Transform.Y,
                            mods.DamageMult, mods.LifestealRatio, mods.AddSlow, mods.ChainBounces, mods.StructureMult);
                    }
                }
                break;
            }

            case "FlightToggleOrSlam":
            {
                if (caster.Transform.Z < 1.8f)
                {
                    ToggleFlight(caster);
                }
                else
                {
                    // Dive Bomb from flight -> telegraphed crater slam at cursor!
                    float clampedDist = MathF.Min(def.Range, dist);
                    float cx = Math.Clamp(caster.Transform.X + MathF.Cos(yaw) * clampedDist, 1.5f, Chunk32.Size - 1.5f);
                    float cy = Math.Clamp(caster.Transform.Y + MathF.Sin(yaw) * clampedDist, 1.5f, Chunk32.Size - 1.5f);
                    uint telTicks = (uint)Math.Max(4, (int)MathF.Round(def.TelegraphSec * TickRateHz));
                    _telegraphs.Add(new ActiveTelegraph
                    {
                        Id = ++_nextCombatObjId,
                        CasterId = caster.Id,
                        FactionId = caster.Identity.FactionId,
                        AbilityId = def.Id,
                        AbilityHash = ActiveTelegraph.HashAbilityId(def.Id),
                        Shape = "circle",
                        X = cx,
                        Y = cy,
                        Z = 1.0f,
                        Floor = caster.Transform.Floor,
                        YawRad = yaw,
                        Range = def.Range,
                        Radius = def.Radius,
                        StartTick = _tick,
                        DetonateTick = _tick + telTicks,
                        Color = def.Color,
                        IsDiveSlam = true,
                        DamageMult = mods.DamageMult,
                        LifestealRatio = mods.LifestealRatio,
                        AddSlow = mods.AddSlow,
                        Payloads = payloads
                    });
                }
                break;
            }

            case "SpawnItem":
            {
                float clampedDist = MathF.Min(def.Range, dist);
                float ix = Math.Clamp(caster.Transform.X + MathF.Cos(yaw) * clampedDist, 1f, Chunk32.Size - 1f);
                float iy = Math.Clamp(caster.Transform.Y + MathF.Sin(yaw) * clampedDist, 1f, Chunk32.Size - 1f);
                DropMeatFrom(caster, ix, iy);
                break;
            }

            case "RallyCommand":
            {
                ApplySelfPayloads(caster, payloads, def.Color);
                _tickEvents.Add(new WorldEventDto("radial_pulse", def.Id, caster.Id,
                    [caster.Transform.X, caster.Transform.Y, caster.Transform.Z],
                    Message: $"{caster.Identity.DisplayName} sounded a Rally Cry!", Color: def.Color, Floor: caster.Transform.Floor));
                foreach (var ally in _entities.Values)
                {
                    if (ally.Id == caster.Id || ally.Transform.Floor != caster.Transform.Floor) continue;
                    bool isFriendly = ally.Identity.FactionId == caster.Identity.FactionId ||
                        (ally.Memory is not null && ally.Memory.GetEffectiveTrust(caster.Id, _tick) >= 30f);
                    if (!isFriendly) continue;
                    if (DistSq(caster.Transform.X, caster.Transform.Y, ally.Transform.X, ally.Transform.Y) <= def.Range * def.Range)
                    {
                        ally.Combat.SpeedBoostFactor = 1.35f;
                        ally.Combat.SpeedBoostUntilTick = _tick + 60;
                    }
                }
                break;
            }
        }

        // Evaluate automatic cast-triggered evolutions symmetrically for ALL entities!
        _evolutionTree.TryEvaluateAutomaticEvolution(caster, "on_cast", _chunk, _transformService, _tickTileChanges, _tickEvents, out _);
    }

    private void SimulateProjectilesAndTelegraphs()
    {
        // 1. Projectiles
        for (int i = _projectiles.Count - 1; i >= 0; i--)
        {
            var p = _projectiles[i];
            if (p.IsHomingAuto && _entities.TryGetValue(p.HomingTargetId, out var homingTarget) && homingTarget.Stats.Hp > 0)
            {
                float dx = homingTarget.Transform.X - p.X;
                float dy = homingTarget.Transform.Y - p.Y;
                float d = MathF.Max(0.01f, MathF.Sqrt(dx * dx + dy * dy));
                p.Vx = (dx / d) * p.Speed;
                p.Vy = (dy / d) * p.Speed;
            }

            float prevX = p.X;
            float prevY = p.Y;
            float step = p.Speed * FixedDeltaSeconds;
            p.X += p.Vx * FixedDeltaSeconds;
            p.Y += p.Vy * FixedDeltaSeconds;
            p.RemainingDist -= step;

            bool remove = p.RemainingDist <= 0f || p.X < 0 || p.X >= Chunk32.Size || p.Y < 0 || p.Y >= Chunk32.Size;

            // Solid wall/structure hit for non-homing skillshots
            if (!remove && !p.IsHomingAuto)
            {
                int tx = (int)MathF.Floor(p.X);
                int ty = (int)MathF.Floor(p.Y);
                ushort tid = _chunk.GetStruct(tx, ty, p.Floor);
                if (tid != 0 && _catalog.IsTileSolid(tid))
                {
                    if (_entities.TryGetValue(p.OwnerId, out var ownerWall))
                    {
                        ExecuteWallAttack(ownerWall, tx, ty, p.StructureMult);
                    }
                    remove = true;
                }
            }

            // Swept segment-vs-circle hit detection (prevents fast projectiles from tunneling through small hitboxes!)
            if (!remove)
            {
                _entities.TryGetValue(p.OwnerId, out var owner);
                foreach (var victim in _entities.Values.ToList())
                {
                    if (victim.Id == p.OwnerId || victim.Stats.Hp <= 0) continue;
                    if (victim.Transform.Floor != p.Floor) continue;
                    if (victim.Identity.FactionId == p.FactionId) continue;
                    if (p.IsHomingAuto && victim.Id != p.HomingTargetId) continue;

                    float hitR = p.Radius + victim.Transform.Radius;
                    if (DistPointToSegmentSq(victim.Transform.X, victim.Transform.Y, prevX, prevY, p.X, p.Y) <= hitR * hitR)
                    {
                        if (p.IsHomingAuto && owner is not null)
                        {
                            ExecuteAutoAttackImpact(owner, victim);
                        }
                        else if (owner is not null)
                        {
                            ApplyPayloads(owner, victim, p.Payloads, p.AbilityId, null, p.X, p.Y,
                                p.DamageMult, p.LifestealRatio, p.AddSlow, p.ChainBounces, p.StructureMult);
                        }
                        remove = true;
                        break;
                    }
                }
            }

            if (remove)
            {
                _projectiles.RemoveAt(i);
            }
        }

        // 2. Telegraphs detonation
        for (int i = _telegraphs.Count - 1; i >= 0; i--)
        {
            var tel = _telegraphs[i];
            if (_tick < tel.DetonateTick) continue;

            _entities.TryGetValue(tel.CasterId, out var caster);

            // Dragon Dive Bomb shatters walls & trees in crater and lands cleanly without getting stuck inside boulders!
            if (tel.IsDiveSlam && caster is not null)
            {
                int slamLayer = Chunk32.StructLayer(tel.Floor);
                int minX = Math.Max(0, (int)MathF.Floor(tel.X - tel.Radius));
                int maxX = Math.Min(Chunk32.Size - 1, (int)MathF.Floor(tel.X + tel.Radius));
                int minY = Math.Max(0, (int)MathF.Floor(tel.Y - tel.Radius));
                int maxY = Math.Min(Chunk32.Size - 1, (int)MathF.Floor(tel.Y + tel.Radius));
                for (int ty = minY; ty <= maxY; ty++)
                {
                    for (int tx = minX; tx <= maxX; tx++)
                    {
                        ushort tid = _chunk.GetStruct(tx, ty, tel.Floor);
                        if ((tid == 104 || tid == 101) &&
                            DistSq(tel.X, tel.Y, tx + 0.5f, ty + 0.5f) <= tel.Radius * tel.Radius)
                        {
                            _chunk.SetStruct(tx, ty, tel.Floor, 0);
                            _tileHp.Remove((tx, ty));
                            _tickTileChanges.Add(new TileChange(tx, ty, slamLayer, 0));
                        }
                    }
                }

                // Find nearest unobstructed landing spot around crater center on the exact telegraph floor
                float landX = tel.X;
                float landY = tel.Y;
                if (_chunk.GetOverlappingSolidTiles(landX, landY, caster.Transform.Radius, _catalog, tel.Floor).Count > 0)
                {
                    for (float r = 0.6f; r <= 3.5f; r += 0.6f)
                    {
                        bool found = false;
                        for (int a = 0; a < 8; a++)
                        {
                            float ang = a * (MathF.PI / 4f);
                            float cx = Math.Clamp(tel.X + MathF.Cos(ang) * r, caster.Transform.Radius + 0.1f, Chunk32.Size - caster.Transform.Radius - 0.1f);
                            float cy = Math.Clamp(tel.Y + MathF.Sin(ang) * r, caster.Transform.Radius + 0.1f, Chunk32.Size - caster.Transform.Radius - 0.1f);
                            if (_chunk.GetOverlappingSolidTiles(cx, cy, caster.Transform.Radius, _catalog, tel.Floor).Count == 0)
                            {
                                landX = cx;
                                landY = cy;
                                found = true;
                                break;
                            }
                        }
                        if (found) break;
                    }
                }

                caster.Transform.X = landX;
                caster.Transform.Y = landY;
                caster.Transform.Z = 1.0f;
                caster.Transform.IsGrounded = true;
                caster.Combat.ClearMoveGoal();
            }

            _tickEvents.Add(new WorldEventDto(
                tel.IsDiveSlam ? "screen_shake" : "telegraph_detonate",
                tel.AbilityId,
                tel.CasterId,
                [tel.X, tel.Y, tel.Z],
                Color: tel.Color,
                Floor: tel.Floor));

            if (caster is not null)
            {
                // Siege damage against walls, doors, 3x1 gates & Claim Totems from Fireball / Meteor / Siege Breaker!
                float payloadStructMult = tel.Payloads.Length > 0 ? tel.Payloads.Max(p => p.StructureMult) : 1f;
                float effStructMult = payloadStructMult * tel.StructureMult;
                if (tel.StructureMult > 1.05f || payloadStructMult >= 1.5f)
                {
                    int minX = Math.Max(0, (int)MathF.Floor(tel.X - tel.Radius));
                    int maxX = Math.Min(Chunk32.Size - 1, (int)MathF.Floor(tel.X + tel.Radius));
                    int minY = Math.Max(0, (int)MathF.Floor(tel.Y - tel.Radius));
                    int maxY = Math.Min(Chunk32.Size - 1, (int)MathF.Floor(tel.Y + tel.Radius));
                    for (int ty = minY; ty <= maxY; ty++)
                    {
                        for (int tx = minX; tx <= maxX; tx++)
                        {
                            ushort tid = _chunk.GetStruct(tx, ty, tel.Floor);
                            if (tid is 104 or 106 or 108 or 113 && tel.ContainsPoint(tx + 0.5f, ty + 0.5f, 0.35f))
                            {
                                ExecuteWallAttack(caster, tx, ty, effStructMult);
                            }
                        }
                    }
                }

                foreach (var victim in _entities.Values.ToList())
                {
                    if (victim.Id == caster.Id || victim.Stats.Hp <= 0) continue;
                    if (victim.Transform.Floor != tel.Floor) continue;
                    if (victim.Identity.FactionId == tel.FactionId) continue;
                    if (tel.ContainsPoint(victim.Transform.X, victim.Transform.Y, victim.Transform.Radius))
                    {
                        ApplyPayloads(caster, victim, tel.Payloads, tel.AbilityId, tel.AbilityHash, tel.X, tel.Y,
                            tel.DamageMult, tel.LifestealRatio, tel.AddSlow, tel.ChainBounces, tel.StructureMult);
                    }
                }
            }

            _telegraphs.RemoveAt(i);
        }
    }

    private void ApplySelfPayloads(Entity caster, AbilityPayloadDef[] payloads, string color)
    {
        foreach (var p in payloads)
        {
            uint durTicks = (uint)Math.Max(10, (int)MathF.Round(p.DurationSec * TickRateHz));
            switch (p.Type)
            {
                case "SpeedBoost":
                    caster.Combat.SpeedBoostFactor = MathF.Max(1f, p.Factor);
                    caster.Combat.SpeedBoostUntilTick = _tick + durTicks;
                    break;
                case "ShieldArmor":
                    caster.Combat.BonusArmor = p.Amount;
                    caster.Combat.BonusArmorUntilTick = _tick + durTicks;
                    break;
                case "HealSelf":
                    caster.Stats.Hp = MathF.Min(caster.Stats.MaxHp, caster.Stats.Hp + p.Amount);
                    _tickEvents.Add(new WorldEventDto("heal_num", "heal", caster.Id,
                        [caster.Transform.X, caster.Transform.Y, caster.Transform.Z], Value: p.Amount, Color: "#7ee787"));
                    break;
            }
        }
    }

    private float GetAbilityPowerMultiplier(Entity attacker, string abilityId)
    {
        float mastery = attacker.Progression.GetMastery(abilityId);
        float mult = 1f + 0.40f * (mastery / 100f);
        if (attacker.Stats.PassiveOverdriveOn && attacker.Body.ActiveTraits.Contains("abyssal_mp_well"))
        {
            mult *= 1.35f;
        }
        else if (attacker.Stats.PassiveOverdriveOn)
        {
            mult *= 1.15f;
        }
        return mult;
    }

    private void ApplyPayloads(
        Entity attacker,
        Entity victim,
        AbilityPayloadDef[] payloads,
        string abilityId,
        ushort? telegraphHash,
        float originX,
        float originY,
        float modDamageMult = 1f,
        float modLifesteal = 0f,
        bool modAddSlow = false,
        int modChainBounces = 0,
        float modStructureMult = 1f)
    {
        _ = modStructureMult;
        float powerMult = GetAbilityPowerMultiplier(attacker, abilityId) * modDamageMult;
        bool appliedSlow = false;
        foreach (var p in payloads)
        {
            switch (p.Type)
            {
                case "Damage":
                {
                    bool fireImmune = p.Element == "fire" && victim.Body.ActiveTraits.Contains("fire_immunity");
                    float armor = GetEffectiveArmor(victim);
                    float raw = p.Amount * powerMult;
                    float dmg = fireImmune ? 0f : MathF.Max(2f, MathF.Round(raw - armor * 0.25f));
                    ApplyDamageToVictim(attacker, victim, dmg, abilityId, telegraphHash);
                    if (modLifesteal > 0f && dmg > 0f && attacker.Stats.Hp > 0f)
                    {
                        float steal = MathF.Max(2f, MathF.Round(dmg * modLifesteal));
                        attacker.Stats.Hp = MathF.Min(attacker.Stats.MaxHp, attacker.Stats.Hp + steal);
                        _tickEvents.Add(new WorldEventDto("heal_num", "lifesteal", attacker.Id,
                            [attacker.Transform.X, attacker.Transform.Y, attacker.Transform.Z], Value: steal, Color: "#ff4d6d"));
                    }
                    // Chain Bounce modifier: lightning leaps to nearby hostiles!
                    if (modChainBounces > 0 && dmg > 0f)
                    {
                        float bounceDmg = MathF.Max(2f, MathF.Round(dmg * 0.65f));
                        var bounceTargets = _entities.Values
                            .Where(e => e.Id != attacker.Id && e.Id != victim.Id && e.Stats.Hp > 0f &&
                                        e.Transform.Floor == victim.Transform.Floor &&
                                        e.Identity.FactionId != attacker.Identity.FactionId &&
                                        DistSq(victim.Transform.X, victim.Transform.Y, e.Transform.X, e.Transform.Y) <= 5.5f * 5.5f)
                            .OrderBy(e => DistSq(victim.Transform.X, victim.Transform.Y, e.Transform.X, e.Transform.Y))
                            .Take(modChainBounces)
                            .ToList();
                        foreach (var bt in bounceTargets)
                        {
                            _tickEvents.Add(new WorldEventDto("chain_arc", abilityId, attacker.Id,
                                [victim.Transform.X, victim.Transform.Y, bt.Transform.X, bt.Transform.Y],
                                Color: "#ffbe0b", Floor: victim.Transform.Floor));
                            ApplyDamageToVictim(attacker, bt, bounceDmg, "chain_arc", null);
                        }
                    }
                    break;
                }
                case "Bleed":
                {
                    uint durTicks = (uint)Math.Max(30, (int)MathF.Round(p.DurationSec * TickRateHz));
                    victim.Combat.BleedDps = MathF.Max(victim.Combat.BleedDps, p.Amount);
                    victim.Combat.BleedUntilTick = _tick + durTicks;
                    victim.Combat.BleedAttackerId = attacker.Id;
                    if (victim.Combat.NextBleedTick < _tick) victim.Combat.NextBleedTick = _tick + 15;
                    _tickEvents.Add(new WorldEventDto("emote", "BLEEDING", victim.Id,
                        [victim.Transform.X, victim.Transform.Y, victim.Transform.Z], Color: "#ff4d6d", Floor: victim.Transform.Floor));
                    break;
                }
                case "HealSelf":
                {
                    float heal = MathF.Round(p.Amount * powerMult);
                    attacker.Stats.Hp = MathF.Min(attacker.Stats.MaxHp, attacker.Stats.Hp + heal);
                    _tickEvents.Add(new WorldEventDto("heal_num", "lifesteal", attacker.Id,
                        [attacker.Transform.X, attacker.Transform.Y, attacker.Transform.Z], Value: heal, Color: "#ff4d6d"));
                    break;
                }
                case "Knockback":
                {
                    float dx = victim.Transform.X - originX;
                    float dy = victim.Transform.Y - originY;
                    float len = MathF.Max(0.05f, MathF.Sqrt(dx * dx + dy * dy));
                    victim.Combat.KnockVx += (dx / len) * p.Force;
                    victim.Combat.KnockVy += (dy / len) * p.Force;
                    break;
                }
                case "Slow":
                {
                    appliedSlow = true;
                    uint durTicks = (uint)Math.Max(10, (int)MathF.Round(p.DurationSec * TickRateHz));
                    victim.Combat.SlowFactor = Math.Clamp(p.Factor, 0.25f, 1f);
                    victim.Combat.SlowUntilTick = _tick + durTicks;
                    _tickEvents.Add(new WorldEventDto("emote", "SLOWED", victim.Id,
                        [victim.Transform.X, victim.Transform.Y, victim.Transform.Z], Color: "#7ee787"));
                    break;
                }
                case "FearSpike":
                {
                    if (victim.Memory is not null)
                    {
                        victim.Memory.RecordSocialEvent(attacker.Id, -10, (int)p.Amount,
                            MemoryVerb.AttackedBy, (short)attacker.Transform.X, (short)attacker.Transform.Y, _tick);
                        victim.Memory.HasUrgentGossip = true;
                    }
                    break;
                }
            }
        }

        if (modAddSlow && !appliedSlow && victim.Stats.Hp > 0f)
        {
            victim.Combat.SlowFactor = 0.55f;
            victim.Combat.SlowUntilTick = _tick + 75;
            _tickEvents.Add(new WorldEventDto("emote", "SLOWED", victim.Id,
                [victim.Transform.X, victim.Transform.Y, victim.Transform.Z], Color: "#4cc9f0"));
        }
    }

    private void ExecuteAutoAttackImpact(Entity attacker, Entity victim)
    {
        float armor = GetEffectiveArmor(victim);
        bool vampOverdrive = attacker.Stats.PassiveOverdriveOn && attacker.Body.ActiveTraits.Contains("vampiric_regen");
        float power = GetEffectiveAttackPower(attacker) * (vampOverdrive ? 1.35f : attacker.Stats.PassiveOverdriveOn ? 1.25f : 1.0f);
        float dmg = MathF.Max(2f, MathF.Round(power - armor * 0.25f));
        string vfxKey = attacker.Body.ArchetypeId == "dragon" ? "fire_breath"
            : attacker.Body.ArchetypeId is "vampire" or "vampire_spawn" ? "blood_siphon"
            : "attack_slash";
        ApplyDamageToVictim(attacker, victim, dmg, vfxKey, null);

        if (vampOverdrive && dmg > 0f && attacker.Stats.Hp > 0f)
        {
            float steal = MathF.Max(2f, MathF.Round(dmg * 0.25f));
            attacker.Stats.Hp = MathF.Min(attacker.Stats.MaxHp, attacker.Stats.Hp + steal);
            _tickEvents.Add(new WorldEventDto("heal_num", "lifesteal", attacker.Id,
                [attacker.Transform.X, attacker.Transform.Y, attacker.Transform.Z], Value: steal, Color: "#ff4d6d"));
        }
    }

    private void ApplyDamageToVictim(Entity attacker, Entity victim, float dmg, string vfxKey, ushort? observedTelegraphHash)
    {
        if (victim.Stats.IsGodMode) return;
        victim.Stats.Hp = MathF.Max(0f, victim.Stats.Hp - dmg);
        _tickEvents.Add(new WorldEventDto(
            "attack_hit", vfxKey, victim.Id,
            [victim.Transform.X, victim.Transform.Y, victim.Transform.Z],
            Value: dmg,
            Color: dmg >= 40 ? "#ff7b00" : "#ff5555",
            Floor: victim.Transform.Floor));

        if (victim.Memory is { } mem)
        {
            bool attackerIsApex = attacker.Body.ArchetypeId is "dragon" or "vampire" or "lich" or "ogre_warlord" or "demon_slime";
            bool victimFearless = victim.Body.ArchetypeId is "skeleton" or "lesser_undead" or "bone_mage" or "lich" or "ogre_warlord" or "dragon" or "vampire" or "demon_slime";
            float dmgRatio = victim.Stats.MaxHp > 0f ? dmg / victim.Stats.MaxHp : 0.1f;
            int fearGain = attackerIsApex && !victimFearless
                ? 55
                : victimFearless
                    ? (attacker.Body.ArchetypeId == "dragon" && victim.Body.ArchetypeId != "dragon" ? 15 : 0)
                    : (int)Math.Clamp(MathF.Round(dmgRatio * 28f), 3, 14);
            mem.RecordSocialEvent(
                attacker.Id,
                trustDelta: -32,
                fearDelta: fearGain,
                MemoryVerb.AttackedBy,
                (short)attacker.Transform.X,
                (short)attacker.Transform.Y,
                _tick,
                familiarityGain: 18);

            mem.RecordEpisode(
                MemoryVerb.AmbushLocation,
                attacker.Id,
                (short)victim.Transform.X,
                (short)victim.Transform.Y,
                (sbyte)victim.Transform.Floor,
                _tick,
                importance: 225,
                confidence: 1000);

            // Goblin remembers surviving a telegraphed spell so it will DODGE it next time!
            if (observedTelegraphHash is ushort hash && victim.Stats.Hp > 0f)
            {
                mem.RecordEpisode(
                    MemoryVerb.ObservedAbility,
                    attacker.Id,
                    (short)victim.Transform.X,
                    (short)victim.Transform.Y,
                    (sbyte)victim.Transform.Floor,
                    _tick,
                    importance: 230,
                    payloadId: hash,
                    confidence: 1000);
            }

            mem.LastDamagedTick = _tick;
            mem.LastAttackerId = attacker.Id;
            mem.HasUrgentGossip = true;

            foreach (var witness in _entities.Values)
            {
                if (witness.Id == victim.Id || witness.Memory is null) continue;
                if (witness.Transform.Floor != victim.Transform.Floor) continue;
                if (witness.Identity.FactionId != victim.Identity.FactionId) continue;
                if (DistSq(witness.Transform.X, witness.Transform.Y, victim.Transform.X, victim.Transform.Y) <= 100f)
                {
                    bool witnessFearless = witness.Body.ArchetypeId is "skeleton" or "lesser_undead" or "bone_mage" or "lich" or "ogre_warlord" or "dragon" or "vampire" or "demon_slime";
                    witness.Memory.RecordSocialEvent(
                        attacker.Id,
                        trustDelta: -14,
                        fearDelta: witnessFearless ? 0 : (attackerIsApex ? 28 : 5),
                        MemoryVerb.AttackedBy,
                        (short)attacker.Transform.X,
                        (short)attacker.Transform.Y,
                        _tick,
                        familiarityGain: 8);
                }
            }
        }

        if (victim.Stats.Hp <= 0f)
        {
            HandleEntityDeath(victim, attacker);
        }
    }

    private void ExecuteWallAttack(Entity attacker, int tx, int ty) =>
        ExecuteWallAttack(attacker, tx, ty, 1f);

    private void ExecuteWallAttack(Entity attacker, int tx, int ty, float extraStructMult)
    {
        int dmg = (int)MathF.Round(MathF.Max(15f, GetEffectiveAttackPower(attacker) * 2f) * GetWeaponSiegeMult(attacker) * MathF.Max(0.5f, extraStructMult));
        if (_structures.TryDigOrDamageTile(attacker, tx, ty, attacker.Transform.Floor, dmg, _chunk, _catalog, _tickTileChanges, _tickEvents, out _))
        {
            HandleUnsupportedUpperFloorFall(attacker);
        }
    }

    private void HandleEntityDeath(Entity victim, Entity killer)
    {
        victim.Progression.DeathsTotal++;

        // 1. TRUE ENTITY SYMMETRY — Kill & Blood tracking + Automatic Kill Evolution on ALL killers (Players, Followers, AND Wild Mobs!)
        if (killer.Id != victim.Id && killer.Stats.Hp > 0f)
        {
            killer.Progression.KillsTotal++;
            bool livingNonUndead = victim.Body.ArchetypeId is not ("slime" or "predator_slime" or "demon_slime" or "skeleton" or "lesser_undead" or "bone_mage" or "lich");
            if (livingNonUndead)
            {
                killer.Progression.BloodConsumed++;
                if (killer.Identity.Brain == BrainKind.PlayerControlled && !killer.Progression.EvolutionLocked)
                {
                    _tickEvents.Add(new WorldEventDto(
                        "notice", "blood_drank", killer.Id,
                        [victim.Transform.X, victim.Transform.Y, 1f],
                        $"Drank Blood ({killer.Progression.BloodConsumed}) | Kills: {killer.Progression.KillsTotal}",
                        Color: "#e63946"));
                }
            }

            if (_evolutionTree.TryEvaluateAutomaticEvolution(killer, "on_kill", _chunk, _transformService, _tickTileChanges, _tickEvents, out _))
            {
                if (killer.Identity.Brain == BrainKind.PlayerControlled)
                    SendCombatState(killer);
            }
        }

        // 2. AUTOMATIC DEATH EVOLUTION — Evaluated symmetrically on ANY dying entity (Player, Follower, OR Wild Mob!)
        if (_evolutionTree.TryEvaluateAutomaticEvolution(victim, "on_death", _chunk, _transformService, _tickTileChanges, _tickEvents, out _))
        {
            if (victim.Identity.Brain == BrainKind.PlayerControlled)
                SendCombatState(victim);
            return;
        }

        // 3. Player Death — Full-Loot Harsh Wilderness: drops 70% Anima + Full Inventory Loot Bag!
        if (victim.Identity.Brain == BrainKind.PlayerControlled)
        {
            DropInventoryLootBag(victim);
            float lostAnima = MathF.Floor(victim.Stats.Anima * 0.70f);
            if (lostAnima >= 5f)
            {
                SpawnAnimaOrb(victim.Transform.X, victim.Transform.Y, lostAnima, $"{victim.Identity.DisplayName}'s Anima", victim.Id, victim.Transform.Floor);
            }
            victim.Stats.Anima = MathF.Max(60f, victim.Stats.Anima - lostAnima);
            victim.Stats.PassiveOverdriveOn = false;
            victim.Stats.Hp = victim.Stats.MaxHp;
            victim.Stats.Mp = victim.Stats.MaxMp;
            victim.Transform.X = 32.5f;
            victim.Transform.Y = 32.5f;
            victim.Transform.Z = 1.0f;
            victim.Transform.Floor = 0;
            victim.Combat.ClearMoveGoal();
            victim.Combat.AutoTargetId = 0;
            victim.Path.Clear();
            SendCombatState(victim);
            _tickEvents.Add(new WorldEventDto(
                "notice", "player_respawn", victim.Id,
                [32.5f, 32.5f, 1f],
                $"Slain by {killer.Identity.DisplayName}! Dropped {(int)lostAnima} Anima + inventory (full-loot)."));

            NotifyFollowersOwnerDied(victim.Id);
            return;
        }

        // 2. Follower Two-Death Rule: 1st death drops loot bag + 40% Anima & respawns at base; 2nd death drops loot bag + revivable corpse!
        if (victim.Identity.Brain == BrainKind.LuaFollower && victim.Follower is { } fc)
        {
            DropInventoryLootBag(victim);
            if (fc.DeathCount == 0)
            {
                fc.DeathCount = 1;
                float lostAnima = MathF.Floor(victim.Stats.Anima * 0.40f);
                if (lostAnima >= 5f)
                {
                    SpawnAnimaOrb(victim.Transform.X, victim.Transform.Y, lostAnima, $"{victim.Identity.DisplayName}'s Anima", victim.Id, victim.Transform.Floor);
                }
                victim.Stats.Anima = MathF.Max(10f, victim.Stats.Anima - lostAnima);
                victim.Stats.PassiveOverdriveOn = false;
                victim.Stats.Hp = MathF.Round(victim.Stats.MaxHp * 0.60f);
                victim.Transform.X = fc.HomeX;
                victim.Transform.Y = fc.HomeY;
                victim.Transform.Z = 1.0f;
                victim.Transform.Floor = fc.HomeFloor;
                fc.ClearManualOrder();
                victim.Path.Clear();
                fc.AddLog($"Died (1/2)! Lost {(int)lostAnima} Anima, respawned at base.");
                _tickEvents.Add(new WorldEventDto(
                    "notice", "follower_first_death", victim.Identity.RootOwnerEntityId ?? victim.Identity.OwnerEntityId ?? victim.Id,
                    [fc.HomeX, fc.HomeY, 1f],
                    $"{victim.Identity.DisplayName} suffered 1st Death (-{(int)lostAnima} Anima) & respawned at base! Next death leaves a corpse!",
                    Floor: fc.HomeFloor));

                DispatchFollowerEvent(victim, "on_first_death");
                NotifyFollowersOwnerDied(victim.Id);
                return;
            }

            // 2nd Death: Permanently removed from active roster, leaves physical revivable corpse!
            _tickDeadEntities.Add(victim.Id);
            float animaAtDeath = MathF.Max(50f, victim.Stats.Anima);
            float reviveCost = MathF.Max(50f, MathF.Ceiling(animaAtDeath * 0.50f));
            ulong rootId = victim.Identity.RootOwnerEntityId ?? victim.Identity.OwnerEntityId ?? 0;
            _worldItems.Add(new WorldItem
            {
                Id = ++_nextItemId,
                ItemKey = "follower_corpse",
                X = victim.Transform.X,
                Y = victim.Transform.Y,
                Z = 1.0f,
                Floor = victim.Transform.Floor,
                OwnerEntityId = rootId,
                SourceName = $"{victim.Identity.DisplayName} Corpse (Revive: {(int)reviveCost} Anima)",
                CreatedTick = _tick,
                AnimaAmount = reviveCost,
                CorpseSnapshot = new FallenFollowerSnapshot(
                    victim.Identity.DisplayName,
                    victim.Body.ArchetypeId,
                    victim.Identity.OwnerEntityId ?? rootId,
                    rootId,
                    victim.Identity.ChainDepth,
                    victim.Identity.FactionId,
                    fc.HomeX,
                    fc.HomeY,
                    animaAtDeath,
                    fc.LuaSource,
                    fc.BlockGraphJson,
                    fc.Tier,
                    fc.EnablePathfinding,
                    fc.EnableBuildModule,
                    fc.HomeFloor)
            });
            _itemsDirty = true;
            _tickEvents.Add(new WorldEventDto(
                "loot_spawn", "follower_corpse", rootId != 0 ? rootId : victim.Id,
                [victim.Transform.X, victim.Transform.Y, 1f],
                $"{victim.Identity.DisplayName} DIED (2/2)! Reach its corpse & press [E] / Revive ({(int)reviveCost} Anima)!",
                Floor: victim.Transform.Floor));

            NotifyFollowersOwnerDied(victim.Id);
            return;
        }

        // 3. Wild Mob Death: drops 100% Anima Orb + Meat/Blood Vial (living mobs) + Loot Bag + Memory Shard!
        _tickDeadEntities.Add(victim.Id);
        bool mobLivingNonUndead = victim.Body.ArchetypeId is not ("slime" or "predator_slime" or "demon_slime" or "skeleton" or "lesser_undead" or "bone_mage" or "lich");
        if (mobLivingNonUndead)
        {
            victim.Inventory.Add("meat", 1);
            victim.Inventory.Add("blood_vial", 1);
        }
        DropInventoryLootBag(victim);
        if (victim.Stats.Anima >= 5f)
        {
            SpawnAnimaOrb(victim.Transform.X, victim.Transform.Y, victim.Stats.Anima, $"{victim.Identity.DisplayName}'s Anima", null, victim.Transform.Floor);
        }

        foreach (var witness in _entities.Values)
        {
            if (witness.Id == victim.Id || witness.Memory is null) continue;
            if (witness.Transform.Floor != victim.Transform.Floor) continue;
            if (witness.Identity.FactionId != victim.Identity.FactionId) continue;
            if (DistSq(witness.Transform.X, witness.Transform.Y, victim.Transform.X, victim.Transform.Y) <= 144f)
            {
                bool witnessFearless = witness.Body.ArchetypeId is "skeleton" or "lesser_undead" or "bone_mage" or "lich" or "ogre_warlord" or "dragon" or "vampire" or "demon_slime";
                witness.Memory.RecordSocialEvent(
                    killer.Id,
                    trustDelta: -45,
                    fearDelta: witnessFearless ? 0 : 22,
                    MemoryVerb.KinKilledBy,
                    (short)killer.Transform.X,
                    (short)killer.Transform.Y,
                    _tick,
                    familiarityGain: 25);
                witness.Memory.RecordEpisode(
                    MemoryVerb.KinKilledBy,
                    killer.Id,
                    (short)victim.Transform.X,
                    (short)victim.Transform.Y,
                    (sbyte)victim.Transform.Floor,
                    _tick,
                    importance: 235,
                    confidence: 1000);
                witness.Memory.HasUrgentGossip = true;
            }
        }

        if (victim.Memory is { } mem)
        {
            var intel = mem.ExtractMemoryShardIntel(3);
            string? evoRumor = _evolutionTree.GetRumorForArchetype(victim.Body.ArchetypeId);
            if (!string.IsNullOrWhiteSpace(evoRumor))
            {
                intel.Add(new MemoryShardEntry(
                    "rumor",
                    (int)victim.Transform.X,
                    (int)victim.Transform.Y,
                    victim.Transform.Floor,
                    _tick,
                    255,
                    1000,
                    evoRumor));
            }
            if (intel.Count > 0)
            {
                _worldItems.Add(new WorldItem
                {
                    Id = ++_nextItemId,
                    ItemKey = "memory_shard",
                    X = victim.Transform.X,
                    Y = victim.Transform.Y,
                    Z = 1.0f,
                    Floor = victim.Transform.Floor,
                    SourceName = $"{victim.Identity.DisplayName}'s Corpse",
                    CreatedTick = _tick,
                    IntelEntries = intel
                });
                _itemsDirty = true;
                _tickEvents.Add(new WorldEventDto(
                    "loot_spawn", "memory_shard", victim.Id,
                    [victim.Transform.X, victim.Transform.Y, 1f],
                    $"{victim.Identity.DisplayName} dropped {(int)victim.Stats.Anima} Anima + Memory Shard!"));
            }
        }
    }

    private void DropInventoryLootBag(Entity victim)
    {
        var bag = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var parts = new List<string>();
        foreach (var kv in victim.Inventory.Items)
        {
            if (kv.Value <= 0) continue;
            bag[kv.Key] = kv.Value;
            parts.Add(kv.Value > 1 ? $"{kv.Value} {kv.Key}" : kv.Key);
        }
        victim.Inventory.Items.Clear();

        // Full-loot gear drops: equipped weapon & armor ALWAYS fall into the physical loot bag!
        if (!string.IsNullOrEmpty(victim.Equipment.WeaponItemId))
        {
            string w = victim.Equipment.WeaponItemId;
            bag[w] = bag.TryGetValue(w, out var wc) ? wc + 1 : 1;
            parts.Add(w);
            victim.Equipment.WeaponItemId = null;
        }
        if (!string.IsNullOrEmpty(victim.Equipment.ArmorItemId))
        {
            string a = victim.Equipment.ArmorItemId;
            bag[a] = bag.TryGetValue(a, out var ac) ? ac + 1 : 1;
            parts.Add(a);
            victim.Equipment.ArmorItemId = null;
        }

        if (victim.Follower is not null) victim.Follower.WoodCarried = 0;
        if (bag.Count == 0) return;

        string summary = parts.Count <= 3 ? string.Join(", ", parts) : $"{parts[0]}, {parts[1]} +{parts.Count - 2}";
        string label = $"Loot Bag ({summary})";
        _worldItems.Add(new WorldItem
        {
            Id = ++_nextItemId,
            ItemKey = "loot_bag",
            X = Math.Clamp(victim.Transform.X + 0.35f, 1f, Chunk32.Size - 1f),
            Y = Math.Clamp(victim.Transform.Y + 0.2f, 1f, Chunk32.Size - 1f),
            Z = 1.0f,
            Floor = victim.Transform.Floor,
            OwnerEntityId = victim.Id,
            SourceName = label,
            CreatedTick = _tick,
            LootItems = bag
        });
        _itemsDirty = true;
        _tickEvents.Add(new WorldEventDto(
            "loot_spawn", "loot_bag", victim.Id,
            [victim.Transform.X, victim.Transform.Y, 1f],
            $"{victim.Identity.DisplayName} dropped {label}!", Color: "#f0c674"));
    }

    private void SpawnAnimaOrb(float x, float y, float amount, string label, ulong? droppedByEntityId = null, int floor = 0)
    {
        _worldItems.Add(new WorldItem
        {
            Id = ++_nextItemId,
            ItemKey = "anima_orb",
            X = Math.Clamp(x, 1f, Chunk32.Size - 1f),
            Y = Math.Clamp(y, 1f, Chunk32.Size - 1f),
            Z = 1.0f,
            Floor = floor,
            OwnerEntityId = droppedByEntityId,
            AnimaAmount = MathF.Round(amount),
            SourceName = label,
            CreatedTick = _tick
        });
        _itemsDirty = true;
    }

    private void TryReviveNearbyFollowerCorpse(Entity player)
    {
        WorldItem? best = null;
        float bestDistSq = 4.5f * 4.5f;
        foreach (var item in _worldItems)
        {
            if (item.ItemKey != "follower_corpse" || item.CorpseSnapshot is null) continue;
            if (item.Floor != player.Transform.Floor) continue;
            if (item.CorpseSnapshot.RootOwnerId != player.Id && item.CorpseSnapshot.OwnerId != player.Id) continue;
            float dSq = DistSq(player.Transform.X, player.Transform.Y, item.X, item.Y);
            if (dSq < bestDistSq)
            {
                bestDistSq = dSq;
                best = item;
            }
        }

        if (best?.CorpseSnapshot is null)
        {
            _tickEvents.Add(new WorldEventDto("notice", "revive_none", player.Id,
                [player.Transform.X, player.Transform.Y, 1f],
                "Walk closer to a fallen follower's corpse to revive it!"));
            return;
        }

        float cost = best.AnimaAmount;
        if (player.Stats.Anima < cost)
        {
            _tickEvents.Add(new WorldEventDto("notice", "no_anima", player.Id,
                [best.X, best.Y, 1f],
                $"Need {(int)cost} Anima to revive {best.CorpseSnapshot.Name} (you have {(int)player.Stats.Anima})!"));
            return;
        }

        player.Stats.Anima -= cost;
        var snap = best.CorpseSnapshot;
        ulong fid = _gateway.AllocateEntityId();
        var revived = SpawnEntity(fid, snap.Name, snap.ArchetypeId, BrainKind.LuaFollower, snap.FactionId, best.X, best.Y, 1.0f);
        revived.Identity.OwnerEntityId = _entities.ContainsKey(snap.OwnerId) ? snap.OwnerId : player.Id;
        revived.Identity.RootOwnerEntityId = player.Id;
        revived.Identity.ChainDepth = revived.Identity.OwnerEntityId == player.Id ? (byte)1 : snap.ChainDepth;
        revived.Transform.Floor = best.Floor;
        revived.Stats.Anima = MathF.Round(snap.AnimaAtDeath * 0.50f);
        revived.Follower = new FollowerComponent
        {
            HomeX = snap.HomeX,
            HomeY = snap.HomeY,
            HomeFloor = snap.HomeFloor,
            Tier = snap.Tier,
            EnablePathfinding = snap.EnablePathfinding,
            EnableBuildModule = snap.EnableBuild,
            DeathCount = 0
        };
        _followerScheduler.UploadScript(revived, snap.LuaSource, snap.BlockGraphJson, snap.Tier, snap.EnablePathfinding, snap.EnableBuild, out _);
        _followerScheduler.RecalculateOwnerBudgets(_entities);

        _worldItems.Remove(best);
        _itemsDirty = true;
        SendFollowerTelemetry(player);
        SendCombatState(player);
        _tickEvents.Add(new WorldEventDto("transform", "revive_follower", player.Id,
            [revived.Transform.X, revived.Transform.Y, 1f],
            $"Revived {revived.Identity.DisplayName} for {(int)cost} Anima!", Color: "#f0c674"));
    }

    private void ToggleFlight(Entity entity)
    {
        if ((entity.Body.Movement & MovementModes.Fly) == 0) return;
        bool currentlyFlying = entity.Transform.Z >= 1.8f;
        if (currentlyFlying)
        {
            var overlaps = _chunk.GetOverlappingSolidTiles(
                entity.Transform.X, entity.Transform.Y, entity.Transform.Radius, _catalog, entity.Transform.Floor);
            if (overlaps.Count == 0)
            {
                entity.Transform.Z = 1.0f;
                entity.Transform.IsGrounded = true;
            }
        }
        else
        {
            if (entity.Transform.Floor < 0)
            {
                _tickEvents.Add(new WorldEventDto("notice", "flight_blocked", entity.Id,
                    [entity.Transform.X, entity.Transform.Y, entity.Transform.Z],
                    "Cannot fly underground!", Color: "#ff7b72", Floor: entity.Transform.Floor));
                return;
            }
            entity.Transform.Z = 2.4f;
            entity.Transform.IsGrounded = false;
        }
    }

    private void DropMeatFrom(Entity entity, float x, float y)
    {
        float dropX = Math.Clamp(x, 1f, Chunk32.Size - 1f);
        float dropY = Math.Clamp(y, 1f, Chunk32.Size - 1f);
        _worldItems.Add(new WorldItem
        {
            Id = ++_nextItemId,
            ItemKey = "meat",
            X = dropX,
            Y = dropY,
            Z = 1.0f,
            Floor = entity.Transform.Floor,
            OwnerEntityId = entity.Id,
            SourceName = entity.Identity.DisplayName,
            CreatedTick = _tick
        });
        _itemsDirty = true;
        _tickEvents.Add(new WorldEventDto(
            "item_drop", "meat", entity.Id, [dropX, dropY, 1f],
            "Dropped Smoked Meat (goblins can smell it!)", Floor: entity.Transform.Floor));
    }

    private Entity? FindNearestHostile(Entity searcher, float radius)
    {
        Entity? best = null;
        float bestDistSq = radius * radius;
        foreach (var candidate in _entities.Values)
        {
            if (candidate.Id == searcher.Id || candidate.Stats.Hp <= 0) continue;
            if (candidate.Transform.Floor != searcher.Transform.Floor) continue;
            if (candidate.Identity.FactionId == searcher.Identity.FactionId) continue;
            if (candidate.Memory is not null && candidate.Memory.GetEffectiveTrust(searcher.Id, _tick) >= 25f) continue;

            float dSq = DistSq(searcher.Transform.X, searcher.Transform.Y, candidate.Transform.X, candidate.Transform.Y);
            if (dSq < bestDistSq)
            {
                bestDistSq = dSq;
                best = candidate;
            }
        }
        return best;
    }

    private void TryBarterWithNearbyGoblin(Entity player)
    {
        Entity? bestGoblin = null;
        float bestDistSq = 4.5f * 4.5f;

        foreach (var candidate in _entities.Values)
        {
            if (candidate.Memory is null || candidate.Stats.Hp <= 0) continue;
            if (candidate.Transform.Floor != player.Transform.Floor) continue;
            float dSq = DistSq(player.Transform.X, player.Transform.Y, candidate.Transform.X, candidate.Transform.Y);
            if (dSq < bestDistSq)
            {
                bestDistSq = dSq;
                bestGoblin = candidate;
            }
        }

        if (bestGoblin?.Memory is null)
        {
            _tickEvents.Add(new WorldEventDto("notice", "barter_none", player.Id,
                [player.Transform.X, player.Transform.Y, 1f], "No goblin close enough to barter with."));
            return;
        }

        float trust = bestGoblin.Memory.GetEffectiveTrust(player.Id, _tick);
        if (trust < 15f)
        {
            _tickEvents.Add(new WorldEventDto("notice", "barter_refused", player.Id,
                [bestGoblin.Transform.X, bestGoblin.Transform.Y, 1f],
                $"{bestGoblin.Identity.DisplayName} doesn't trust you yet (Trust: {(int)trust}). Drop meat [F] first!"));
            return;
        }

        bestGoblin.Memory.RecordSocialEvent(
            player.Id,
            trustDelta: 15,
            fearDelta: -15,
            MemoryVerb.TradedWith,
            (short)player.Transform.X,
            (short)player.Transform.Y,
            _tick);

        var intel = bestGoblin.Memory.ExtractMemoryShardIntel(4);
        SendIntelReveal(player.Id, $"{bestGoblin.Identity.DisplayName} (Barter)", intel);
        _tickEvents.Add(new WorldEventDto(
            "emote", "goblin_barter", bestGoblin.Id,
            [bestGoblin.Transform.X, bestGoblin.Transform.Y, 1f],
            $"{bestGoblin.Identity.DisplayName} shared {intel.Count} map memories!"));
    }

    private void ProcessDeathsAndPickups()
    {
        foreach (ulong deadId in _tickDeadEntities)
        {
            _tradeService.RemoveShop(deadId);
            if (_entities.Remove(deadId))
            {
                foreach (var vis in _playerVisibleEntities.Values)
                {
                    vis.Remove(deadId);
                }
                _gateway.Broadcast(Opcode.EntityDespawn, _tick, new EntityDespawnPayload(deadId, "died"));
                _followerScheduler.RecalculateOwnerBudgets(_entities);
            }
        }

        for (int i = _worldItems.Count - 1; i >= 0; i--)
        {
            var item = _worldItems[i];
            if (item.ItemKey == "anima_orb")
            {
                // TRUE ENTITY SYMMETRY: Players, Followers, AND Wild Mobs absorb dropped Anima orbs (3s anti-self-pickup grace!)
                foreach (var ent in _entities.Values)
                {
                    if (ent.Stats.Hp <= 0 || ent.Transform.Floor != item.Floor) continue;
                    if (item.OwnerEntityId == ent.Id && _tick < item.CreatedTick + 90) continue;
                    float pickupR = ent.Transform.Radius + 1.15f;
                    if (DistSq(ent.Transform.X, ent.Transform.Y, item.X, item.Y) <= pickupR * pickupR)
                    {
                        ent.Stats.Anima += item.AnimaAmount;
                        _tickEvents.Add(new WorldEventDto(
                            "heal_num", "anima_gain", ent.Id,
                            [item.X, item.Y, 1f],
                            Value: item.AnimaAmount,
                            Color: "#f0c674"));
                        _evolutionTree.TryEvaluateAutomaticEvolution(ent, "on_anima_gain", _chunk, _transformService, _tickTileChanges, _tickEvents, out _);
                        _worldItems.RemoveAt(i);
                        _itemsDirty = true;
                        break;
                    }
                }
                continue;
            }

            if (item.ItemKey == "loot_bag" && item.LootItems is { Count: > 0 })
            {
                // Full-loot physical bag: Players AND Followers can scoop dropped items!
                foreach (var ent in _entities.Values)
                {
                    if (ent.Stats.Hp <= 0 || ent.Transform.Floor != item.Floor) continue;
                    if (item.OwnerEntityId == ent.Id && _tick < item.CreatedTick + 90) continue;
                    float pickupR = ent.Transform.Radius + 1.15f;
                    if (DistSq(ent.Transform.X, ent.Transform.Y, item.X, item.Y) <= pickupR * pickupR)
                    {
                        foreach (var kv in item.LootItems)
                        {
                            ent.Inventory.Add(kv.Key, kv.Value);
                        }
                        if (ent.Follower is not null)
                        {
                            ent.Follower.WoodCarried = ent.Inventory.GetCount("wood");
                            ent.Follower.AddLog($"Looted {item.SourceName}!");
                        }
                        if (ent.Identity.Brain == BrainKind.PlayerControlled)
                        {
                            SendCombatState(ent);
                        }
                        _tickEvents.Add(new WorldEventDto(
                            "notice", "loot_pickup", ent.Id,
                            [item.X, item.Y, 1f],
                            $"Looted {item.SourceName}!", Color: "#7ee787"));
                        _worldItems.RemoveAt(i);
                        _itemsDirty = true;
                        break;
                    }
                }
                continue;
            }

            if (item.ItemKey != "memory_shard") continue;

            foreach (var ent in _entities.Values)
            {
                if (ent.Identity.Brain != BrainKind.PlayerControlled) continue;
                if (ent.Transform.Floor != item.Floor) continue;
                float pickupR = ent.Transform.Radius + 0.9f;
                if (DistSq(ent.Transform.X, ent.Transform.Y, item.X, item.Y) <= pickupR * pickupR)
                {
                    if (item.IntelEntries is { Count: > 0 })
                    {
                        SendIntelReveal(ent.Id, item.SourceName, item.IntelEntries);
                        _tickEvents.Add(new WorldEventDto(
                            "notice", "intel_collected", ent.Id,
                            [item.X, item.Y, 1f],
                            $"Decoded Memory Shard from {item.SourceName} ({item.IntelEntries.Count} pins)!"));
                    }
                    _worldItems.RemoveAt(i);
                    _itemsDirty = true;
                    break;
                }
            }
        }
    }

    private void SendIntelReveal(ulong playerId, string sourceName, List<MemoryShardEntry> entries)
    {
        var dtos = entries.Select(e => new MapIntelEntryDto(
            e.Verb, e.X, e.Y, e.Z, e.Tick, e.Importance, e.Confidence, e.Label, e.Z)).ToList();
        _gateway.SendTo(playerId, Opcode.MapIntelReveal, _tick, new MapIntelRevealPayload(sourceName, dtos));
    }

    private void HandleUnsupportedUpperFloorFall(Entity? causer = null)
    {
        bool anyNeedCheck = false;
        foreach (var ent in _entities.Values)
        {
            if (ent.Transform.Floor > 0 && ent.Stats.Hp > 0f && ent.Transform.Z < 1.8f &&
                _chunk.GetGround((int)MathF.Floor(ent.Transform.X), (int)MathF.Floor(ent.Transform.Y), ent.Transform.Floor) == 0)
            {
                anyNeedCheck = true;
                break;
            }
        }

        if (anyNeedCheck)
        {
            var list = _entities.Values.ToList();
            foreach (var ent in list)
            {
                if (ent.Transform.Floor <= 0 || ent.Stats.Hp <= 0f || ent.Transform.Z >= 1.8f) continue;
                int tx = (int)MathF.Floor(ent.Transform.X);
                int ty = (int)MathF.Floor(ent.Transform.Y);
                if (_chunk.GetGround(tx, ty, ent.Transform.Floor) != 0) continue;

                int startFloor = ent.Transform.Floor;
                int landFloor = startFloor;
                while (landFloor > 0 && _chunk.GetGround(tx, ty, landFloor) == 0)
                {
                    landFloor--;
                }

                float lx = ent.Transform.X;
                float ly = ent.Transform.Y;
                bool IsSafeSpot(int sx, int sy, int fl)
                {
                    if (!_chunk.InBounds(sx, sy)) return false;
                    if (fl == 0 && _chunk.GetGround(sx, sy, 0) == 2) return false;
                    if (fl > 0 && _chunk.GetGround(sx, sy, fl) == 0) return false;
                    return !_catalog.IsTileSolid(_chunk.GetStruct(sx, sy, fl));
                }

                if (!IsSafeSpot(tx, ty, landFloor))
                {
                    bool found = false;
                    for (int r = 1; r <= 2 && !found; r++)
                    {
                        for (int dy = -r; dy <= r && !found; dy++)
                        {
                            for (int dx = -r; dx <= r && !found; dx++)
                            {
                                if (IsSafeSpot(tx + dx, ty + dy, landFloor))
                                {
                                    lx = tx + dx + 0.5f;
                                    ly = ty + dy + 0.5f;
                                    found = true;
                                }
                            }
                        }
                    }
                    if (!found)
                    {
                        landFloor = 0;
                        lx = 32.5f;
                        ly = 32.5f;
                    }
                }

                ent.Transform.Floor = landFloor;
                ent.Transform.X = lx;
                ent.Transform.Y = ly;
                ent.Path.Clear();
                ent.Combat.ClearMoveGoal();
                ent.AppearanceDirty = true;

                int floorsFallen = Math.Max(1, startFloor - landFloor);
                float fallDmg = 25f * floorsFallen;
                if (!ent.Stats.IsGodMode)
                {
                    ent.Stats.Hp = MathF.Max(0f, ent.Stats.Hp - fallDmg);
                }

                _tickEvents.Add(new WorldEventDto(
                    "attack_hit", "collapse_fall", ent.Id, [lx, ly, 1f],
                    Value: (int)fallDmg, Color: "#ff5555", Floor: landFloor));
                _tickEvents.Add(new WorldEventDto(
                    "notice", "collapse_fall", ent.Id, [lx, ly, 1f],
                    $"{ent.Identity.DisplayName} fell to {WorldStructureManager.FormatFloorName(landFloor)} as the floor collapsed! (-{(int)fallDmg} HP)",
                    Color: "#ff5555", Floor: landFloor));

                if (ent.Stats.Hp <= 0f)
                {
                    HandleEntityDeath(ent, causer ?? ent);
                }
                else if (ent.Identity.Brain == BrainKind.PlayerControlled)
                {
                    SendCombatState(ent);
                }
            }
        }

        foreach (var item in _worldItems)
        {
            if (item.Floor <= 0) continue;
            int ix = (int)MathF.Floor(item.X);
            int iy = (int)MathF.Floor(item.Y);
            if (_chunk.GetGround(ix, iy, item.Floor) != 0) continue;
            while (item.Floor > 0 && _chunk.GetGround(ix, iy, item.Floor) == 0)
            {
                item.Floor--;
            }
            _itemsDirty = true;
        }
    }

    private void TryBreakTile(Entity entity, int tx, int ty)
    {
        if (!IsInTileRange(entity, tx, ty, 4.5f)) return;
        int dmg = (int)MathF.Round(50f * GetWeaponSiegeMult(entity));
        if (_structures.TryDigOrDamageTile(entity, tx, ty, entity.Transform.Floor, dmg, _chunk, _catalog, _tickTileChanges, _tickEvents, out var failReason))
        {
            HandleUnsupportedUpperFloorFall(entity);
            SendCombatState(entity);
        }
        else if (failReason is not null)
        {
            _tickEvents.Add(new WorldEventDto("notice", "dig_blocked", entity.Id,
                [entity.Transform.X, entity.Transform.Y, entity.Transform.Z], failReason, Color: "#ff7b72"));
        }
    }

    private float GetEffectiveAttackPower(Entity entity)
    {
        float weaponBonus = !string.IsNullOrEmpty(entity.Equipment.WeaponItemId) &&
            _catalog.Items.TryGetValue(entity.Equipment.WeaponItemId, out var w) ? w.BonusAttack : 0f;
        return entity.Stats.AttackPower + weaponBonus + entity.Combat.GetEffectiveFoodBonusAttack(_tick);
    }

    private float GetEffectiveArmor(Entity entity)
    {
        float armorBonus = !string.IsNullOrEmpty(entity.Equipment.ArmorItemId) &&
            _catalog.Items.TryGetValue(entity.Equipment.ArmorItemId, out var a) ? a.BonusArmor : 0f;
        return entity.Stats.Armor + entity.Combat.GetEffectiveBonusArmor(_tick) + armorBonus;
    }

    private float GetWeaponSiegeMult(Entity entity)
    {
        if (!string.IsNullOrEmpty(entity.Equipment.WeaponItemId) &&
            _catalog.Items.TryGetValue(entity.Equipment.WeaponItemId, out var w) && w.SiegeMult > 0f)
        {
            return w.SiegeMult;
        }
        return 1f;
    }

    private void ExecuteEntityCraft(Entity actor, string itemId)
    {
        bool ok = CraftingService.TryCraft(actor, itemId, _catalog, out var msg);
        if (actor.Identity.Brain == BrainKind.PlayerControlled)
        {
            _tickEvents.Add(new WorldEventDto("notice", ok ? "craft_ok" : "craft_fail", actor.Id,
                [actor.Transform.X, actor.Transform.Y, 1f], msg, Color: ok ? "#7ee787" : "#ff7b72"));
            if (ok) SendCombatState(actor);
        }
        else if (ok && actor.Identity.RootOwnerEntityId is ulong oid && _entities.TryGetValue(oid, out var owner))
        {
            SendFollowerTelemetry(owner);
        }
    }

    private void ExecuteEntityEquip(Entity actor, string itemId)
    {
        bool ok = CraftingService.TryEquip(actor, itemId, _catalog, out var msg);
        if (actor.Identity.Brain == BrainKind.PlayerControlled)
        {
            _tickEvents.Add(new WorldEventDto("notice", ok ? "equip_ok" : "equip_fail", actor.Id,
                [actor.Transform.X, actor.Transform.Y, 1f], msg, Color: ok ? "#4cc9f0" : "#ff7b72"));
            if (ok) SendCombatState(actor);
        }
        else if (ok && actor.Identity.RootOwnerEntityId is ulong oid && _entities.TryGetValue(oid, out var owner))
        {
            SendFollowerTelemetry(owner);
        }
    }

    private void ExecuteEntityUseItem(Entity actor, string itemId)
    {
        bool ok = CraftingService.TryUseItem(actor, itemId, _tick, TickRateHz, _catalog, out bool gainedBlood, out var msg);
        if (actor.Identity.Brain == BrainKind.PlayerControlled)
        {
            _tickEvents.Add(new WorldEventDto("notice", ok ? "use_ok" : "use_fail", actor.Id,
                [actor.Transform.X, actor.Transform.Y, 1f], msg, Color: ok ? (gainedBlood ? "#e63946" : "#7ee787") : "#ff7b72"));
        }

        if (ok && gainedBlood)
        {
            _evolutionTree.TryEvaluateAutomaticEvolution(actor, "on_kill", _chunk, _transformService, _tickTileChanges, _tickEvents, out _);
        }

        if (ok)
        {
            if (actor.Identity.Brain == BrainKind.PlayerControlled)
            {
                SendCombatState(actor);
            }
            else if (actor.Identity.RootOwnerEntityId is ulong oid && _entities.TryGetValue(oid, out var owner))
            {
                SendFollowerTelemetry(owner);
            }
        }
    }

    private void ExecuteEntityUseStairs(Entity actor, int? hintTx, int? hintTy)
    {
        if (_structures.TryUseStairs(actor, _chunk, _tickEvents, out int newFloor, out var err, hintTx, hintTy))
        {
            actor.AppearanceDirty = true;
            if (actor.Follower is not null)
            {
                actor.Follower.AddLog($"Moved to {WorldStructureManager.FormatFloorName(newFloor)}");
                if (actor.Identity.RootOwnerEntityId is ulong oid && _entities.TryGetValue(oid, out var owner))
                {
                    SendFollowerTelemetry(owner);
                }
            }
            if (actor.Identity.Brain == BrainKind.PlayerControlled) SendCombatState(actor);
        }
        else if (err is not null && actor.Follower is not null)
        {
            actor.Follower.AddLog($"Stairs: {err}");
        }
    }

    private void ExecuteEntityToggleDoor(Entity actor, int? hintTx, int? hintTy)
    {
        if (_structures.TryToggleDoorOrGate(actor, hintTx, hintTy, _chunk, _tickTileChanges, _tickEvents, out var err))
        {
            actor.Follower?.AddLog("Toggled door/gate");
        }
        else if (err is not null && actor.Follower is not null)
        {
            actor.Follower.AddLog($"Door: {err}");
        }
    }

    private void HandleDebugCommand(Entity player, JsonElement data)
    {
        if (!_enableDebugConsole)
        {
            _gateway.SendTo(player.Id, Opcode.DebugResponse, _tick,
                new DebugResponsePayload(["Debug console is disabled (--no-debug)."], false));
            return;
        }
        var req = data.Deserialize<DebugCommandPayload>();
        if (req is null) return;

        var res = DebugCommandService.Execute(
            player, req.Command, _tick, _catalog, _chunk, _transformService, _evolutionTree, _entities,
            (arch, sx, sy, floor) =>
            {
                var mob = SpawnEntity(_gateway.AllocateEntityId(), $"Spawn-{arch}", arch, BrainKind.UtilityAi, GoblinAiSystem.GoblinFactionId, sx, sy, 1.0f);
                mob.Transform.Floor = floor;
                mob.Stats.Anima = 100f;
                mob.Memory = new MemoryComponent { HomeX = (short)sx, HomeY = (short)sy, DefaultStrangerTrust = -35, GoalX = sx, GoalY = sy };
                return mob;
            },
            () => SaveSnapshot(),
            ResetWorld,
            _tickTileChanges,
            _tickEvents);

        _gateway.SendTo(player.Id, Opcode.DebugResponse, _tick, res);
        SendCombatState(player);
        SendFollowerTelemetry(player);
    }

    private List<ItemDefDto> BuildItemDefDtos() =>
        _catalog.Items.Values.Select(it => new ItemDefDto(
            it.Id, it.Name, it.Category, it.Color, it.Description,
            it.BonusAttack, it.BonusArmor, it.SiegeMult,
            it.HealHp, it.RestoreMp, it.BuffDurationSec, it.BloodGain,
            it.Recipe)).ToList();

    private void SimulateMovement(Entity entity)
    {
        float ix = entity.Input.MoveX;
        float iy = entity.Input.MoveY;
        float magSq = ix * ix + iy * iy;
        if (magSq > 1f)
        {
            float inv = 1f / MathF.Sqrt(magSq);
            ix *= inv;
            iy *= inv;
        }

        entity.Transform.YawRad = entity.Input.AimYaw;

        bool isFlying = entity.Transform.Z >= 1.8f && (entity.Body.Movement & MovementModes.Fly) != 0;
        float speed = entity.Stats.MoveSpeed * entity.Combat.GetMoveSpeedMultiplier(_tick) *
            (entity.Stats.PassiveOverdriveOn ? 1.15f : 1.0f);

        if (!isFlying)
        {
            ushort ground = _chunk.GetGround((int)entity.Transform.X, (int)entity.Transform.Y, entity.Transform.Floor);
            if (_catalog.IsTileSwimmable(ground))
            {
                speed *= (entity.Body.Movement & MovementModes.Swim) != 0 ? 0.65f : 0.35f;
            }
        }
        else
        {
            speed *= 1.25f;
        }

        float vx = ix * speed + entity.Combat.KnockVx;
        float vy = iy * speed + entity.Combat.KnockVy;
        entity.Combat.KnockVx *= 0.72f;
        entity.Combat.KnockVy *= 0.72f;
        if (MathF.Abs(entity.Combat.KnockVx) < 0.05f) entity.Combat.KnockVx = 0f;
        if (MathF.Abs(entity.Combat.KnockVy) < 0.05f) entity.Combat.KnockVy = 0f;

        entity.Transform.Vx = vx;
        entity.Transform.Vy = vy;

        float r = entity.Transform.Radius;
        float minCoord = r + 0.02f;
        float maxCoord = Chunk32.Size - r - 0.02f;

        float nextX = Math.Clamp(entity.Transform.X + vx * FixedDeltaSeconds, minCoord, maxCoord);
        if (CanOccupy(entity, nextX, entity.Transform.Y, isFlying))
        {
            entity.Transform.X = nextX;
        }

        float nextY = Math.Clamp(entity.Transform.Y + vy * FixedDeltaSeconds, minCoord, maxCoord);
        if (CanOccupy(entity, entity.Transform.X, nextY, isFlying))
        {
            entity.Transform.Y = nextY;
        }

        bool moving = magSq > 0.01f;
        entity.Appearance.ActionState = entity.Combat.AttackPhase == AutoAttackPhase.Windup
            ? "windup"
            : isFlying
                ? (moving ? "fly_move" : "fly_idle")
                : (moving ? "move" : "idle");
    }

    private bool CanOccupy(Entity entity, float x, float y, bool isFlying)
    {
        if (isFlying) return true;

        int floor = entity.Transform.Floor;
        var overlaps = _chunk.GetOverlappingSolidTiles(x, y, entity.Transform.Radius, _catalog, floor);
        if (overlaps.Count == 0) return true;

        bool canCrush = entity.Body.ActiveTraits.Contains("siege_crusher");
        if (!canCrush) return false;

        foreach (var (_, _, tileId) in overlaps)
        {
            if (tileId == 0 || !_catalog.HasTileTag(tileId, "crushable"))
            {
                return false;
            }
        }

        int layer = Chunk32.StructLayer(floor);
        foreach (var (tx, ty, _) in overlaps)
        {
            if (_chunk.SetStruct(tx, ty, floor, 0))
            {
                _tileHp.Remove((tx, ty));
                _tickTileChanges.Add(new TileChange(tx, ty, layer, 0));
                _tickEvents.Add(new WorldEventDto("tile_crush", "wood_wall", entity.Id, [tx + 0.5f, ty + 0.5f, 1f]));
            }
        }
        return true;
    }

    private static bool IsOwnedByPlayer(Entity entity, ulong playerId) =>
        entity.Identity.RootOwnerEntityId == playerId || entity.Identity.OwnerEntityId == playerId;

    private bool IsEntityVisibleToPlayer(Entity player, Entity target, List<Entity> visionSources)
    {
        if (target.Id == player.Id || IsOwnedByPlayer(target, player.Id)) return true;
        for (int i = 0; i < visionSources.Count; i++)
        {
            var src = visionSources[i];
            if (src.Transform.Floor != target.Transform.Floor) continue;
            float r = MathF.Max(10f, src.Stats.SightRange);
            if (DistSq(src.Transform.X, src.Transform.Y, target.Transform.X, target.Transform.Y) <= r * r)
            {
                return true;
            }
        }
        return false;
    }

    private bool IsPointVisibleToPlayer(float x, float y, int floor, List<Entity> visionSources)
    {
        for (int i = 0; i < visionSources.Count; i++)
        {
            var src = visionSources[i];
            if (src.Transform.Floor != floor) continue;
            float r = MathF.Max(10f, src.Stats.SightRange);
            if (DistSq(src.Transform.X, src.Transform.Y, x, y) <= r * r)
            {
                return true;
            }
        }
        return false;
    }

    private List<Entity> CollectVisionSources(Entity player)
    {
        var sources = new List<Entity>(8) { player };
        foreach (var ent in _entities.Values)
        {
            if (IsOwnedByPlayer(ent, player.Id) && ent.Stats.Hp > 0)
            {
                sources.Add(ent);
            }
        }
        return sources;
    }

    private void FlushNetworkDeltas()
    {
        if (_gateway.ConnectedSessionCount == 0)
        {
            _itemsDirty = false;
            return;
        }

        if (_tickTileChanges.Count > 0)
        {
            var dtos = _tickTileChanges
                .Select(c => new TileDeltaDto(c.X, c.Y, c.Z, c.TileId))
                .ToList();
            _gateway.Broadcast(Opcode.TileDeltaBatch, _tick, new TileDeltaBatchPayload(dtos));
        }

        // Precompute changed entity deltas once per tick
        var changedDeltas = new Dictionary<ulong, EntityDeltaDto>();
        var morphedEntities = new HashSet<ulong>();
        foreach (var entity in _entities.Values)
        {
            if (entity.AppearanceDirty)
            {
                morphedEntities.Add(entity.Id);
                entity.AppearanceDirty = false;
                MarkBaselineSent(entity);
                continue;
            }

            bool posChanged =
                MathF.Abs(entity.Transform.X - entity.LastSentX) > 0.005f ||
                MathF.Abs(entity.Transform.Y - entity.LastSentY) > 0.005f ||
                MathF.Abs(entity.Transform.Z - entity.LastSentZ) > 0.005f;
            bool floorChanged = entity.Transform.Floor != entity.LastSentFloor;
            bool yawChanged = MathF.Abs(entity.Transform.YawRad - entity.LastSentYaw) > 0.03f;
            bool hpChanged = MathF.Abs(entity.Stats.Hp - entity.LastSentHp) > 0.01f;
            bool animaChanged = MathF.Abs(entity.Stats.Anima - entity.LastSentAnima) >= 1.0f;
            bool passiveChanged = entity.Stats.PassiveOverdriveOn != entity.LastSentPassive;
            bool stateChanged = entity.Appearance.ActionState != entity.LastSentState;
            string currentGoal = entity.Memory?.CurrentGoal
                ?? (entity.Follower is not null ? $"lua:{entity.Follower.StatusLabel.ToLowerInvariant()}" : string.Empty);
            bool goalChanged = currentGoal != entity.LastSentAiGoal;

            if (posChanged || floorChanged || yawChanged || hpChanged || animaChanged || passiveChanged || stateChanged || goalChanged)
            {
                changedDeltas[entity.Id] = new EntityDeltaDto(
                    Id: entity.Id,
                    X: posChanged ? MathF.Round(entity.Transform.X, 3) : null,
                    Y: posChanged ? MathF.Round(entity.Transform.Y, 3) : null,
                    Z: posChanged ? MathF.Round(entity.Transform.Z, 3) : null,
                    Yaw: yawChanged ? MathF.Round(entity.Transform.YawRad, 3) : null,
                    Hp: hpChanged ? MathF.Round(entity.Stats.Hp, 1) : null,
                    State: stateChanged ? entity.Appearance.ActionState : null,
                    AiGoal: goalChanged ? currentGoal : null,
                    Anima: animaChanged ? MathF.Round(entity.Stats.Anima, 0) : null,
                    PassiveOn: passiveChanged ? entity.Stats.PassiveOverdriveOn : null,
                    Floor: floorChanged ? entity.Transform.Floor : null
                );
                MarkBaselineSent(entity);
            }
        }

        // Strict Server-Authoritative Shared Vision Fog-of-War delivery per player!
        bool hasActiveCombatFx = _projectiles.Count > 0 || _telegraphs.Count > 0;
        foreach (var player in _entities.Values)
        {
            if (player.Identity.Brain != BrainKind.PlayerControlled) continue;
            if (!_playerVisibleEntities.TryGetValue(player.Id, out var knownVisible))
            {
                knownVisible = new HashSet<ulong>();
                _playerVisibleEntities[player.Id] = knownVisible;
            }

            var visionSources = CollectVisionSources(player);
            var playerDeltas = new List<EntityDeltaDto>();

            // 1. Check visibility transitions & deltas for all active entities
            foreach (var entity in _entities.Values)
            {
                bool visibleNow = IsEntityVisibleToPlayer(player, entity, visionSources);
                bool wasVisible = knownVisible.Contains(entity.Id);

                if (visibleNow && (!wasVisible || morphedEntities.Contains(entity.Id)))
                {
                    knownVisible.Add(entity.Id);
                    _gateway.SendTo(player.Id, Opcode.EntitySpawn, _tick, BuildEntitySpawn(entity));
                }
                else if (!visibleNow && wasVisible)
                {
                    knownVisible.Remove(entity.Id);
                    _gateway.SendTo(player.Id, Opcode.EntityDespawn, _tick, new EntityDespawnPayload(entity.Id, "fog_hidden"));
                }
                else if (visibleNow && changedDeltas.TryGetValue(entity.Id, out var dto))
                {
                    playerDeltas.Add(dto);
                }
            }

            if (playerDeltas.Count > 0)
            {
                _gateway.SendTo(player.Id, Opcode.EntityDeltaBatch, _tick, new EntityDeltaBatchPayload(playerDeltas));
            }

            // 2. Filter WorldEvents through shared floor-aware vision (always deliver player's own notices!)
            if (_tickEvents.Count > 0)
            {
                var visibleEvents = _tickEvents
                    .Where(ev => ev.SourceId == player.Id || ev.Type == "notice" || IsPointVisibleToPlayer(ev.Pos[0], ev.Pos[1], ev.Floor ?? player.Transform.Floor, visionSources))
                    .ToList();
                if (visibleEvents.Count > 0)
                {
                    _gateway.SendTo(player.Id, Opcode.WorldEventBatch, _tick, new WorldEventBatchPayload(visibleEvents));
                }
            }

            // 3. Filter WorldItems per player (on change or every 10 ticks as vision moves)
            if (_itemsDirty || _tick % 10 == 0)
            {
                _gateway.SendTo(player.Id, Opcode.WorldItemSync, _tick, BuildWorldItemsPayloadForPlayer(player, visionSources));
            }

            // 4. Combat state sync (projectiles/telegraphs filtered by vision)
            if (hasActiveCombatFx || _tick % 4 == 0)
            {
                SendCombatState(player, visionSources);
            }

            // 5. AI mind inspector (ONLY for goblins currently inside Shared Vision!) + Follower Telemetry
            if (_tick % 10 == 0)
            {
                var summaries = _entities.Values
                    .Where(e => e.Memory is not null && knownVisible.Contains(e.Id))
                    .Take(12)
                    .Select(g => new AiMindSummaryDto(
                        Id: g.Id,
                        Name: g.Identity.DisplayName,
                        Hp: (int)MathF.Ceiling(g.Stats.Hp),
                        MaxHp: (int)MathF.Ceiling(g.Stats.MaxHp),
                        Goal: g.Memory!.CurrentGoal,
                        Trust: (int)MathF.Round(g.Memory.GetEffectiveTrust(player.Id, _tick)),
                        Fear: (int)MathF.Round(g.Memory.GetEffectiveFear(player.Id, _tick)),
                        MemoryCount: g.Memory.CountActiveEpisodes(),
                        Weapon: g.Equipment.WeaponItemId,
                        Armor: g.Equipment.ArmorItemId
                    )).ToList();

                _gateway.SendTo(player.Id, Opcode.AiDebugSnapshot, _tick, new AiDebugSnapshotPayload(summaries));
                SendFollowerTelemetry(player);
            }
        }

        _itemsDirty = false;
    }

    private void SendCombatState(Entity player, List<Entity>? visionSources = null)
    {
        visionSources ??= CollectVisionSources(player);

        var projDtos = _projectiles
            .Where(p => IsPointVisibleToPlayer(p.X, p.Y, p.Floor, visionSources))
            .Select(p => new ProjectileDto(
                p.Id, MathF.Round(p.X, 2), MathF.Round(p.Y, 2),
                MathF.Round(p.Vx, 2), MathF.Round(p.Vy, 2), p.Radius, p.Color, p.Floor))
            .ToList();

        var telDtos = _telegraphs
            .Where(t => IsPointVisibleToPlayer(t.X, t.Y, t.Floor, visionSources))
            .Select(t =>
            {
                float total = Math.Max(1f, t.DetonateTick - t.StartTick);
                float prog = Math.Clamp((_tick - t.StartTick) / total, 0f, 1f);
                return new TelegraphDto(
                    t.Id, t.Shape, MathF.Round(t.X, 2), MathF.Round(t.Y, 2),
                    MathF.Round(t.YawRad, 3), t.Range, MathF.Round(t.ArcRad, 3), t.Radius,
                    MathF.Round(prog, 2), t.Color, t.Floor);
            }).ToList();

        var slotDtos = new List<AbilitySlotDto>();
        foreach (string slot in new[] { "q", "w", "e", "r" })
        {
            if (player.Combat.Macros.TryGetValue(slot, out var macro) && macro.Steps.Count > 0)
            {
                string primaryId = macro.Steps[^1];
                if (!_catalog.Abilities.TryGetValue(primaryId, out var pdef)) continue;
                float rem = 0f;
                if (player.Combat.AbilityReadyTick.TryGetValue(primaryId, out var readyTick) && readyTick > _tick)
                {
                    rem = MathF.Round((readyTick - _tick) / (float)TickRateHz, 1);
                }
                float totalAnima = 0f;
                float totalMp = 0f;
                foreach (var stepId in macro.Steps)
                {
                    if (_catalog.Abilities.TryGetValue(stepId, out var sdef))
                    {
                        totalAnima += sdef.AnimaCost;
                        totalMp += sdef.MpCost;
                    }
                }
                float mastery = MathF.Round(player.Progression.GetMastery(pdef.Id), 0);
                string? childName = !string.IsNullOrEmpty(pdef.ChildSkillId) && _catalog.Abilities.TryGetValue(pdef.ChildSkillId, out var cdef)
                    ? cdef.Name
                    : null;
                bool canUnlock = !string.IsNullOrEmpty(pdef.ChildSkillId) &&
                    mastery >= 100f &&
                    player.Stats.Anima >= pdef.ChildUnlockAnima &&
                    !player.Progression.UnlockedChildSkills.Contains(pdef.ChildSkillId);

                slotDtos.Add(new AbilitySlotDto(
                    slot.ToUpperInvariant(), pdef.Id, macro.Name, rem, pdef.CooldownSec, pdef.Color,
                    mastery, totalAnima, totalMp, pdef.ChildSkillId, childName, pdef.ChildUnlockAnima, canUnlock));
            }
            else if (player.Combat.SlotAbilities.TryGetValue(slot, out var aid) &&
                _catalog.Abilities.TryGetValue(aid, out var def))
            {
                float rem = 0f;
                if (player.Combat.AbilityReadyTick.TryGetValue(aid, out var readyTick) && readyTick > _tick)
                {
                    rem = MathF.Round((readyTick - _tick) / (float)TickRateHz, 1);
                }
                float mastery = MathF.Round(player.Progression.GetMastery(def.Id), 0);
                string? childName = !string.IsNullOrEmpty(def.ChildSkillId) && _catalog.Abilities.TryGetValue(def.ChildSkillId, out var cdef)
                    ? cdef.Name
                    : null;
                bool canUnlock = !string.IsNullOrEmpty(def.ChildSkillId) &&
                    mastery >= 100f &&
                    player.Stats.Anima >= def.ChildUnlockAnima &&
                    !player.Progression.UnlockedChildSkills.Contains(def.ChildSkillId);

                slotDtos.Add(new AbilitySlotDto(
                    slot.ToUpperInvariant(), def.Id, def.Name, rem, def.CooldownSec, def.Color,
                    mastery, def.AnimaCost, def.MpCost, def.ChildSkillId, childName, def.ChildUnlockAnima, canUnlock));
            }
        }

        var knownSkillDtos = player.Progression.KnownSkills
            .Select(sid => _catalog.Abilities.TryGetValue(sid, out var sdef) ? sdef : null)
            .Where(sdef => sdef is not null)
            .Select(sdef =>
            {
                float mastery = MathF.Round(player.Progression.GetMastery(sdef!.Id), 0);
                string? childName = !string.IsNullOrEmpty(sdef.ChildSkillId) && _catalog.Abilities.TryGetValue(sdef.ChildSkillId, out var cdef)
                    ? cdef.Name
                    : null;
                bool canUnlock = !string.IsNullOrEmpty(sdef.ChildSkillId) &&
                    mastery >= 100f &&
                    player.Stats.Anima >= sdef.ChildUnlockAnima &&
                    !player.Progression.UnlockedChildSkills.Contains(sdef.ChildSkillId);
                return new KnownSkillDto(
                    sdef.Id, sdef.Name, sdef.Category, sdef.Kind,
                    sdef.AnimaCost, sdef.MpCost, sdef.CooldownSec, mastery, sdef.Color,
                    sdef.ChildSkillId, childName, sdef.ChildUnlockAnima, canUnlock);
            })
            .OrderBy(k => k.Category)
            .ThenBy(k => k.Kind)
            .ThenBy(k => k.Name)
            .ToList();

        var macroDtos = player.Combat.Macros.Values
            .OrderBy(m => m.SlotKey)
            .Select(m =>
            {
                float a = 0f, mp = 0f;
                foreach (var sid in m.Steps)
                {
                    if (_catalog.Abilities.TryGetValue(sid, out var sd)) { a += sd.AnimaCost; mp += sd.MpCost; }
                }
                return new MacroDto(m.Id, m.Name, m.SlotKey.ToUpperInvariant(), [.. m.Steps], a, mp);
            })
            .ToList();

        var evoTreeDtos = _evolutionTree.BuildSpoilerFreeTree(player);

        float[]? goal = player.Combat.HasMoveGoal
            ? [MathF.Round(player.Combat.MoveGoalX, 2), MathF.Round(player.Combat.MoveGoalY, 2)]
            : null;

        _gateway.SendTo(player.Id, Opcode.CombatStateSync, _tick,
            new CombatStateSyncPayload(
                projDtos, telDtos, slotDtos, player.Combat.AutoTargetId, player.Stats.AttackRange, goal,
                MathF.Round(player.Stats.Anima, 1), player.Stats.PassiveOverdriveOn,
                player.Stats.PassiveDrainPerSec, MathF.Round(_wildernessAnimaPool, 0),
                MathF.Round(player.Stats.Mp, 1), MathF.Round(player.Stats.MaxMp, 0),
                player.Stats.PassiveName, player.Progression.BloodConsumed,
                player.Progression.KillsTotal, player.Progression.MagicCastsTotal,
                player.Progression.EvolutionLocked, player.Body.ArchetypeId,
                [.. player.Progression.UnlockedFollowers], [.. player.Combat.QueuedModifiers],
                knownSkillDtos, macroDtos, evoTreeDtos,
                new Dictionary<string, int>(player.Inventory.Items),
                player.Transform.Floor,
                _structures.BuildClaimDtos(),
                _tradeService.GetAllShops(_entities),
                player.Equipment.WeaponItemId,
                player.Equipment.ArmorItemId,
                _tick < player.Combat.FoodBuffUntilTick ? player.Combat.FoodBuffName : null,
                _tick < player.Combat.FoodBuffUntilTick ? MathF.Round((player.Combat.FoodBuffUntilTick - _tick) / (float)TickRateHz, 1) : 0f));
    }

    private void ExecuteEntityTalk(Entity speaker, ulong targetId, string message)
    {
        if (speaker.Id == targetId) return;
        if (!_entities.TryGetValue(targetId, out var target) || target.Stats.Hp <= 0) return;
        if (speaker.Transform.Floor != target.Transform.Floor) return;
        if (DistSq(speaker.Transform.X, speaker.Transform.Y, target.Transform.X, target.Transform.Y) > 5.8f * 5.8f)
        {
            if (speaker.Identity.Brain == BrainKind.PlayerControlled)
            {
                _tickEvents.Add(new WorldEventDto("notice", "talk_far", speaker.Id,
                    [speaker.Transform.X, speaker.Transform.Y, 1f], "Walk closer to talk to that NPC."));
            }
            return;
        }

        string relation = speaker.Identity.FactionId == target.Identity.FactionId ? "ally" : "outsider";
        string? reply = null;

        if (target.Follower is not null)
        {
            reply = _followerScheduler.DispatchTalkEvent(
                target, speaker.Id, message, relation,
                _tick, _chunk, _pathfinder, _spatialGrid, _entities, _telegraphs, _structures, _tradeService);
        }

        ShopDto? shopDto = _tradeService.GetAllShops(_entities).FirstOrDefault(s => s.MerchantId == target.Id);
        string finalReply = !string.IsNullOrWhiteSpace(reply)
            ? reply!
            : shopDto is not null
                ? $"Welcome! Offering {shopDto.BuyQty} {shopDto.BuyItem} -> {shopDto.SellQty} {shopDto.SellItem} ({shopDto.Stock} left)."
                : "...";

        if (!string.IsNullOrWhiteSpace(reply))
        {
            _tickEvents.Add(new WorldEventDto("emote", finalReply, target.Id,
                [target.Transform.X, target.Transform.Y, 1f], Color: "#f0c674"));
        }

        if (speaker.Identity.Brain == BrainKind.PlayerControlled)
        {
            bool isOwner = IsOwnedByPlayer(target, speaker.Id);
            _gateway.SendTo(speaker.Id, Opcode.NpcDialogue, _tick, new NpcDialoguePayload(
                target.Id,
                target.Identity.DisplayName,
                finalReply,
                isOwner,
                shopDto,
                isOwner ? new Dictionary<string, int>(target.Inventory.Items) : null));
        }
    }

    private void ExecuteEntityOfferTrade(Entity customer, ulong merchantId, string offerItemRaw, int offerQty)
    {
        if (customer.Id == merchantId) return;
        if (!_entities.TryGetValue(merchantId, out var merchant) || merchant.Stats.Hp <= 0)
        {
            if (customer.Identity.Brain == BrainKind.PlayerControlled)
                _tickEvents.Add(new WorldEventDto("notice", "trade_missing", customer.Id,
                    [customer.Transform.X, customer.Transform.Y, 1f], "Merchant not found."));
            return;
        }
        if (customer.Transform.Floor != merchant.Transform.Floor ||
            DistSq(customer.Transform.X, customer.Transform.Y, merchant.Transform.X, merchant.Transform.Y) > 5.8f * 5.8f)
        {
            if (customer.Identity.Brain == BrainKind.PlayerControlled)
                _tickEvents.Add(new WorldEventDto("notice", "trade_far", customer.Id,
                    [customer.Transform.X, customer.Transform.Y, 1f], "Move closer on the same floor to trade!"));
            return;
        }
        if (!_tradeService.IsValidItem(offerItemRaw) || offerQty <= 0)
        {
            if (customer.Identity.Brain == BrainKind.PlayerControlled)
                _tickEvents.Add(new WorldEventDto("notice", "trade_invalid", customer.Id,
                    [customer.Transform.X, customer.Transform.Y, 1f], "Invalid trade item or quantity."));
            return;
        }
        string offerItem = offerItemRaw.Trim().ToLowerInvariant();
        if (customer.Inventory.GetCount(offerItem) < offerQty)
        {
            if (customer.Identity.Brain == BrainKind.PlayerControlled)
                _tickEvents.Add(new WorldEventDto("notice", "trade_funds", customer.Id,
                    [customer.Transform.X, customer.Transform.Y, 1f], $"You don't have {offerQty} {offerItem}."));
            return;
        }

        string relation = customer.Identity.FactionId == merchant.Identity.FactionId ? "ally" : "outsider";
        if (merchant.Follower is not null)
        {
            var (accepted, giveItem, giveQty, replySay) = _followerScheduler.DispatchTradeOfferEvent(
                merchant, customer.Id, offerItem, offerQty, relation,
                _tick, _chunk, _pathfinder, _spatialGrid, _entities, _telegraphs, _structures, _tradeService);

            if (accepted && !string.IsNullOrEmpty(giveItem) && giveQty > 0)
            {
                if (merchant.Inventory.GetCount(giveItem) < giveQty)
                {
                    if (customer.Identity.Brain == BrainKind.PlayerControlled)
                        _tickEvents.Add(new WorldEventDto("notice", "trade_stock", customer.Id,
                            [merchant.Transform.X, merchant.Transform.Y, 1f],
                            $"{merchant.Identity.DisplayName} accepted but lacks {giveQty} {giveItem} stock!"));
                    return;
                }

                customer.Inventory.TryConsume(offerItem, offerQty);
                merchant.Inventory.Add(offerItem, offerQty);
                merchant.Inventory.TryConsume(giveItem, giveQty);
                customer.Inventory.Add(giveItem, giveQty);

                if (customer.Follower is not null)
                {
                    customer.Follower.WoodCarried = customer.Inventory.GetCount("wood");
                    customer.Follower.AddLog($"Bought {giveQty} {giveItem} for {offerQty} {offerItem} from {merchant.Identity.DisplayName}!");
                }
                merchant.Follower.WoodCarried = merchant.Inventory.GetCount("wood");
                merchant.Follower.AddLog($"Sold {giveQty} {giveItem} for {offerQty} {offerItem} to {customer.Identity.DisplayName}!");

                _tickEvents.Add(new WorldEventDto("emote", replySay ?? $"+{giveQty} {giveItem}", merchant.Id,
                    [merchant.Transform.X, merchant.Transform.Y, 1f],
                    $"{customer.Identity.DisplayName} traded {offerQty} {offerItem} -> {giveQty} {giveItem} with {merchant.Identity.DisplayName}!",
                    Color: "#7ee787"));

                SyncTradeParticipants(customer, merchant);
                return;
            }
        }

        // Fallback to static shop listing if merchant script did not explicitly accept
        if (_tradeService.TryGetShop(merchant.Id, out var shop) &&
            shop is not null &&
            shop.BuyItem.Equals(offerItem, StringComparison.OrdinalIgnoreCase) &&
            offerQty >= shop.BuyQty)
        {
            bool ok = _tradeService.TryExecuteShopPurchase(customer, merchant, out var msg);
            if (ok)
            {
                if (customer.Follower is not null) customer.Follower.WoodCarried = customer.Inventory.GetCount("wood");
                _tickEvents.Add(new WorldEventDto("emote", "trade_ok", merchant.Id,
                    [merchant.Transform.X, merchant.Transform.Y, 1f], msg, Color: "#7ee787"));
                SyncTradeParticipants(customer, merchant);
            }
            else if (customer.Identity.Brain == BrainKind.PlayerControlled)
            {
                _tickEvents.Add(new WorldEventDto("notice", "trade_fail", customer.Id,
                    [merchant.Transform.X, merchant.Transform.Y, 1f], msg, Color: "#ff7b72"));
            }
            return;
        }

        if (customer.Identity.Brain == BrainKind.PlayerControlled)
        {
            _tickEvents.Add(new WorldEventDto("notice", "trade_declined", customer.Id,
                [merchant.Transform.X, merchant.Transform.Y, 1f],
                $"{merchant.Identity.DisplayName} declined {offerQty} {offerItem}."));
        }
    }

    private void ExecuteEntityTransferItem(Entity sender, ulong recipientId, string itemRaw, int qty)
    {
        if (sender.Id == recipientId || qty <= 0 || !_tradeService.IsValidItem(itemRaw)) return;
        if (!_entities.TryGetValue(recipientId, out var recipient) || recipient.Stats.Hp <= 0) return;
        if (sender.Identity.FactionId != recipient.Identity.FactionId) return;
        if (sender.Transform.Floor != recipient.Transform.Floor) return;
        if (DistSq(sender.Transform.X, sender.Transform.Y, recipient.Transform.X, recipient.Transform.Y) > 5.8f * 5.8f) return;

        string item = itemRaw.Trim().ToLowerInvariant();
        int moved = Math.Min(qty, sender.Inventory.GetCount(item));
        if (moved <= 0) return;

        sender.Inventory.TryConsume(item, moved);
        recipient.Inventory.Add(item, moved);
        if (sender.Follower is not null)
        {
            sender.Follower.WoodCarried = sender.Inventory.GetCount("wood");
            sender.Follower.AddLog($"Delivered {moved} {item} to {recipient.Identity.DisplayName}");
        }
        if (recipient.Follower is not null)
        {
            recipient.Follower.WoodCarried = recipient.Inventory.GetCount("wood");
            recipient.Follower.AddLog($"Received {moved} {item} from {sender.Identity.DisplayName}");
        }

        _tickEvents.Add(new WorldEventDto("emote", $"Delivered {moved} {item}", sender.Id,
            [recipient.Transform.X, recipient.Transform.Y, 1f], Color: "#4cc9f0"));
        SyncTradeParticipants(sender, recipient);
    }

    private void SyncTradeParticipants(Entity a, Entity b)
    {
        if (a.Identity.Brain == BrainKind.PlayerControlled) SendCombatState(a);
        if (b.Identity.Brain == BrainKind.PlayerControlled) SendCombatState(b);
        if (a.Identity.RootOwnerEntityId is ulong aOwnerId && _entities.TryGetValue(aOwnerId, out var aOwner))
            SendFollowerTelemetry(aOwner);
        if (b.Identity.RootOwnerEntityId is ulong bOwnerId && _entities.TryGetValue(bOwnerId, out var bOwner))
            SendFollowerTelemetry(bOwner);
    }

    private void HandleTradeAction(Entity player, JsonElement data)
    {
        var req = data.Deserialize<TradeActionPayload>();
        if (req is null || req.TargetId == 0) return;
        if (!_entities.TryGetValue(req.TargetId, out var merchant) || merchant.Stats.Hp <= 0)
        {
            _tickEvents.Add(new WorldEventDto("notice", "trade_missing", player.Id,
                [player.Transform.X, player.Transform.Y, 1f], "NPC not found."));
            return;
        }

        string act = req.Action.Trim().ToLowerInvariant();
        if (act == "talk")
        {
            ExecuteEntityTalk(player, merchant.Id, string.IsNullOrWhiteSpace(req.Message) ? "Hello" : req.Message);
            return;
        }

        if (act == "buy_shop")
        {
            if (_tradeService.TryGetShop(merchant.Id, out var shop) && shop is not null)
            {
                ExecuteEntityOfferTrade(player, merchant.Id, shop.BuyItem, shop.BuyQty);
            }
            else
            {
                _tickEvents.Add(new WorldEventDto("notice", "trade_fail", player.Id,
                    [merchant.Transform.X, merchant.Transform.Y, 1f], $"{merchant.Identity.DisplayName} has no listed offer — try bartering directly!"));
            }
            return;
        }

        if (act == "offer_trade")
        {
            ExecuteEntityOfferTrade(player, merchant.Id, req.Item, req.Qty);
            return;
        }

        if (act is "stock_follower" or "take_follower")
        {
            if (!IsOwnedByPlayer(merchant, player.Id))
            {
                _tickEvents.Add(new WorldEventDto("notice", "trade_owner", player.Id,
                    [player.Transform.X, player.Transform.Y, 1f], "Only the owner can stock or withdraw from a follower."));
                return;
            }
            bool ok = _tradeService.TryOwnerStockTransfer(player, merchant, req.Item, req.Qty, deposit: act == "stock_follower", out var msg);
            _tickEvents.Add(new WorldEventDto("notice", ok ? "trade_stock_ok" : "trade_stock_fail", player.Id,
                [merchant.Transform.X, merchant.Transform.Y, 1f], msg, Color: ok ? "#f0c674" : "#ff7b72"));
            if (ok)
            {
                SendCombatState(player);
                SendFollowerTelemetry(player);
            }
        }
    }

    private void HandleSaveMacro(Entity player, JsonElement data)
    {
        var req = data.Deserialize<SaveMacroPayload>();
        if (req is null || req.Steps.Count == 0) return;

        Entity target = player;
        if (req.FollowerId != 0)
        {
            if (!_entities.TryGetValue(req.FollowerId, out var follower) || !IsOwnedByPlayer(follower, player.Id))
            {
                return;
            }
            target = follower;
        }

        string slot = req.Slot.Trim().ToLowerInvariant();
        if (slot is not ("q" or "w" or "e" or "r")) slot = "r";

        var validSteps = req.Steps
            .Where(s => !string.IsNullOrWhiteSpace(s) && _catalog.Abilities.ContainsKey(s))
            .Take(5)
            .ToList();
        if (validSteps.Count == 0) return;

        string cleanName = string.IsNullOrWhiteSpace(req.Name) ? $"Macro {slot.ToUpperInvariant()}" : req.Name.Trim();
        if (cleanName.Length > 20) cleanName = cleanName[..20];

        target.Combat.Macros[slot] = new SpellMacroDef(
            Id: string.IsNullOrWhiteSpace(req.Id) ? slot : req.Id,
            Name: cleanName,
            SlotKey: slot,
            Steps: validSteps);
        target.Combat.CustomizedMacroSlots.Add(slot);

        // Grant steps to follower so it can execute owner-assigned macros cleanly
        foreach (var sid in validSteps)
        {
            target.Progression.KnownSkills.Add(sid);
            target.Progression.SkillMastery.TryAdd(sid, 0f);
        }

        if (target.Id == player.Id)
        {
            SendCombatState(player);
        }

        _tickEvents.Add(new WorldEventDto(
            "notice", "macro_saved", player.Id,
            [target.Transform.X, target.Transform.Y, 1f],
            $"Saved [{slot.ToUpperInvariant()}] Macro '{cleanName}' ({validSteps.Count} steps) on {target.Identity.DisplayName}!",
            Color: "#f0c674"));
    }

    private void HandleRtsCommand(Entity player, JsonElement data)
    {
        var req = data.Deserialize<RtsCommandPayload>();
        if (req is null || req.UnitIds.Count == 0) return;

        var ownedUnits = new List<Entity>();
        foreach (ulong uid in req.UnitIds)
        {
            if (_entities.TryGetValue(uid, out var u) && u.Follower is not null && IsOwnedByPlayer(u, player.Id) && u.Stats.Hp > 0)
            {
                ownedUnits.Add(u);
            }
        }
        if (ownedUnits.Count == 0) return;

        for (int i = 0; i < ownedUnits.Count; i++)
        {
            var f = ownedUnits[i];
            var fc = f.Follower!;
            switch (req.Command)
            {
                case "move":
                {
                    float angle = ownedUnits.Count == 1 ? 0f : (i * MathF.PI * 2f) / ownedUnits.Count;
                    float spread = ownedUnits.Count == 1 ? 0f : 0.85f;
                    fc.HasManualOrder = true;
                    fc.ManualHoldPosition = false;
                    fc.ManualAttackTargetId = 0;
                    fc.ManualMoveX = Math.Clamp(req.WorldX + MathF.Cos(angle) * spread, 1f, Chunk32.Size - 1f);
                    fc.ManualMoveY = Math.Clamp(req.WorldY + MathF.Sin(angle) * spread, 1f, Chunk32.Size - 1f);
                    f.Path.Clear();
                    fc.AddLog($"RTS Move -> ({(int)fc.ManualMoveX},{(int)fc.ManualMoveY})");
                    break;
                }
                case "attack":
                {
                    if (req.TargetId != 0 && req.TargetId != f.Id && _entities.ContainsKey(req.TargetId))
                    {
                        fc.HasManualOrder = true;
                        fc.ManualHoldPosition = false;
                        fc.ManualAttackTargetId = req.TargetId;
                        f.Path.Clear();
                        fc.AddLog($"RTS Attack -> #{req.TargetId}");
                    }
                    break;
                }
                case "hold":
                {
                    fc.HasManualOrder = true;
                    fc.ManualHoldPosition = true;
                    fc.ManualAttackTargetId = 0;
                    f.Path.Clear();
                    fc.AddLog("RTS Hold Position");
                    break;
                }
                case "resume":
                {
                    fc.ClearManualOrder();
                    f.Path.Clear();
                    fc.AddLog("Resumed autonomous Lua script");
                    break;
                }
                case "toggle_passive":
                {
                    if (!f.Stats.PassiveOverdriveOn && f.Stats.Anima >= 5f)
                    {
                        f.Stats.PassiveOverdriveOn = true;
                        fc.AddLog("Overdrive Passive ON");
                    }
                    else
                    {
                        f.Stats.PassiveOverdriveOn = false;
                        fc.AddLog("Overdrive Passive OFF");
                    }
                    break;
                }
            }

            DispatchFollowerEvent(f, "on_command", req.Command, req.WorldX, req.WorldY);
        }

        SendFollowerTelemetry(player);
    }

    private void DispatchFollowerEvent(Entity follower, string eventName, params object[] args)
    {
        if (follower.Follower is null || follower.Stats.Hp <= 0) return;
        _followerScheduler.DispatchEvent(
            follower,
            eventName,
            _tick,
            _chunk,
            _pathfinder,
            _spatialGrid,
            _entities,
            _telegraphs,
            _tickEvents,
            ExecuteFollowerSacrifice,
            (creator, arch, seed) => TrySpawnFollowerFrom(creator, arch, seed),
            _structures,
            args);
    }

    private void NotifyFollowersOwnerDied(ulong deadOwnerId)
    {
        var descendants = _entities.Values
            .Where(e => e.Follower is not null && e.Stats.Hp > 0 &&
                (e.Identity.OwnerEntityId == deadOwnerId || e.Identity.RootOwnerEntityId == deadOwnerId))
            .ToList();
        foreach (var f in descendants)
        {
            DispatchFollowerEvent(f, "on_owner_died", deadOwnerId);
        }
    }

    private void ExecuteFollowerSacrifice(Entity follower)
    {
        if (follower.Stats.Hp <= 0) return;
        follower.Stats.Hp = 0;
        follower.Stats.Anima = 0;
        _tickDeadEntities.Add(follower.Id);
        follower.Follower?.AddLog("SACRIFICED SELF (zero trace left!)");
        ulong rootId = follower.Identity.RootOwnerEntityId ?? follower.Identity.OwnerEntityId ?? follower.Id;
        _tickEvents.Add(new WorldEventDto(
            "notice", "follower_sacrificed", rootId,
            [follower.Transform.X, follower.Transform.Y, 1f],
            $"{follower.Identity.DisplayName} SACRIFICED itself so enemies cannot follow or loot it!",
            Color: "#ff7b00"));
    }

    private void TryUnlockChildSkill(Entity player, string slotOrAbilityId)
    {
        string? targetSlot = null;
        string? parentId = null;

        if (player.Combat.SlotAbilities.TryGetValue(slotOrAbilityId.ToLowerInvariant(), out var bySlot))
        {
            targetSlot = slotOrAbilityId.ToLowerInvariant();
            parentId = bySlot;
        }
        else if (_catalog.Abilities.ContainsKey(slotOrAbilityId))
        {
            parentId = slotOrAbilityId;
            foreach (var kv in player.Combat.SlotAbilities)
            {
                if (kv.Value.Equals(slotOrAbilityId, StringComparison.OrdinalIgnoreCase))
                {
                    targetSlot = kv.Key;
                    break;
                }
            }
        }

        if (parentId is null || !_catalog.Abilities.TryGetValue(parentId, out var parentDef))
        {
            _tickEvents.Add(new WorldEventDto("notice", "child_missing", player.Id,
                [player.Transform.X, player.Transform.Y, 1f], "Skill not known."));
            return;
        }

        if (string.IsNullOrEmpty(parentDef.ChildSkillId) || !_catalog.Abilities.TryGetValue(parentDef.ChildSkillId, out var childDef))
        {
            _tickEvents.Add(new WorldEventDto("notice", "child_none", player.Id,
                [player.Transform.X, player.Transform.Y, 1f], $"{parentDef.Name} has no child evolution skill."));
            return;
        }

        float mastery = player.Progression.GetMastery(parentDef.Id);
        if (mastery < 100f)
        {
            _tickEvents.Add(new WorldEventDto("notice", "child_mastery", player.Id,
                [player.Transform.X, player.Transform.Y, 1f],
                $"Master {parentDef.Name} to 100% first (currently {(int)mastery}%)!"));
            return;
        }

        if (player.Stats.Anima < parentDef.ChildUnlockAnima)
        {
            _tickEvents.Add(new WorldEventDto("notice", "child_anima", player.Id,
                [player.Transform.X, player.Transform.Y, 1f],
                $"Need {(int)parentDef.ChildUnlockAnima} Anima to unlock {childDef.Name}!"));
            return;
        }

        player.Stats.Anima -= parentDef.ChildUnlockAnima;
        player.Progression.UnlockedChildSkills.Add(childDef.Id);
        player.Progression.KnownSkills.Add(childDef.Id);
        player.Progression.SkillMastery.TryAdd(childDef.Id, 0f);
        if (targetSlot is not null)
        {
            player.Combat.SlotAbilities[targetSlot] = childDef.Id;
            if (!player.Combat.CustomizedMacroSlots.Contains(targetSlot))
            {
                player.Combat.Macros[targetSlot] = new SpellMacroDef(targetSlot, childDef.Name, targetSlot, [childDef.Id]);
            }
        }
        SendCombatState(player);
        _tickEvents.Add(new WorldEventDto(
            "transform", "child_skill", player.Id,
            [player.Transform.X, player.Transform.Y, 1f],
            $"UNLOCKED CHILD SKILL: {childDef.Name} (-{(int)parentDef.ChildUnlockAnima} Anima)!",
            Color: childDef.Color));
    }

    private void TryCopyTargetSkill(Entity player, string? targetIdStr)
    {
        const float copyCost = 180f;
        ulong targetId = 0;
        if (!string.IsNullOrWhiteSpace(targetIdStr)) ulong.TryParse(targetIdStr, out targetId);
        if (targetId == 0) targetId = player.Combat.AutoTargetId;

        Entity? target = null;
        if (targetId != 0 && _entities.TryGetValue(targetId, out var explicitTarget) &&
            explicitTarget.Stats.Hp > 0 && explicitTarget.Transform.Floor == player.Transform.Floor)
        {
            target = explicitTarget;
        }
        else
        {
            target = FindNearestHostile(player, 14f);
        }

        if (target is null || target.Id == player.Id)
        {
            _tickEvents.Add(new WorldEventDto("notice", "copy_no_target", player.Id,
                [player.Transform.X, player.Transform.Y, 1f],
                "Target or approach an enemy within 14 tiles to copy its [Q] skill!"));
            return;
        }

        if (DistSq(player.Transform.X, player.Transform.Y, target.Transform.X, target.Transform.Y) > 14f * 14f)
        {
            _tickEvents.Add(new WorldEventDto("notice", "copy_far", player.Id,
                [player.Transform.X, player.Transform.Y, 1f],
                $"Move within 14 tiles of {target.Identity.DisplayName} to copy its skill!"));
            return;
        }

        if (!target.Combat.SlotAbilities.TryGetValue("q", out var copiedId) || !_catalog.Abilities.TryGetValue(copiedId, out var copiedDef))
        {
            _tickEvents.Add(new WorldEventDto("notice", "copy_none", player.Id,
                [player.Transform.X, player.Transform.Y, 1f],
                $"{target.Identity.DisplayName} has no copyable [Q] skill."));
            return;
        }

        if (player.Stats.Anima < copyCost)
        {
            _tickEvents.Add(new WorldEventDto("notice", "copy_anima", player.Id,
                [player.Transform.X, player.Transform.Y, 1f],
                $"Need {(int)copyCost} Anima to copy {copiedDef.Name}!"));
            return;
        }

        player.Stats.Anima -= copyCost;
        player.Combat.SlotAbilities["q"] = copiedDef.Id;
        player.Progression.KnownSkills.Add(copiedDef.Id);
        player.Progression.SkillMastery[copiedDef.Id] = 0f; // Copied skills ALWAYS start at 0% mastery!
        player.Combat.Macros["q"] = new SpellMacroDef("q", copiedDef.Name, "q", [copiedDef.Id]);
        SendCombatState(player);
        _tickEvents.Add(new WorldEventDto(
            "transform", "copy_skill", player.Id,
            [player.Transform.X, player.Transform.Y, 1f],
            $"COPIED [{copiedDef.Name}] from {target.Identity.DisplayName} at 0% Mastery (-{(int)copyCost} Anima)!",
            Color: copiedDef.Color));
    }

    private void TrySpawnFollowerFrom(Entity creator, string archetypeId, float seedAnima)
    {
        if (!_catalog.Archetypes.ContainsKey(archetypeId))
        {
            archetypeId = "slime";
        }

        // Hard ownership chain cap: Player (Depth 0) -> Lieutenant (Depth 1) -> Minion (Depth 2)
        if (creator.Identity.ChainDepth >= 2)
        {
            creator.Follower?.AddLog("Cannot spawn: Max chain depth (2) reached.");
            return;
        }

        ulong rootOwnerId = creator.Identity.RootOwnerEntityId ?? creator.Id;
        _entities.TryGetValue(rootOwnerId, out var rootOwner);

        if (rootOwner is not null && !rootOwner.Progression.UnlockedFollowers.Contains(archetypeId))
        {
            if (creator.Identity.Brain == BrainKind.PlayerControlled)
            {
                _tickEvents.Add(new WorldEventDto("notice", "follower_locked", creator.Id,
                    [creator.Transform.X, creator.Transform.Y, 1f],
                    $"Follower race '{archetypeId}' requires evolving first!"));
            }
            return;
        }

        int totalChainCount = _entities.Values.Count(e => IsOwnedByPlayer(e, rootOwnerId));
        if (totalChainCount >= 8)
        {
            if (creator.Identity.Brain == BrainKind.PlayerControlled)
            {
                _tickEvents.Add(new WorldEventDto("notice", "follower_cap", creator.Id,
                    [creator.Transform.X, creator.Transform.Y, 1f],
                    "Max 8 total followers in chain."));
            }
            else
            {
                creator.Follower?.AddLog("Chain cap (8) reached.");
            }
            return;
        }

        // Scaling Creation Tax: grows with direct follower count AND multiplies by 1.8x at Depth 1 (~36-43% for sub-followers!)
        int directOwnedCount = _entities.Values.Count(e => e.Identity.OwnerEntityId == creator.Id);
        float baseRate = creator.Identity.ChainDepth == 0
            ? (0.10f + 0.02f * directOwnedCount)
            : (0.20f + 0.04f * directOwnedCount);
        float depthMult = creator.Identity.ChainDepth == 0 ? 1.0f : 1.8f;
        float taxAnima = MathF.Ceiling(seedAnima * baseRate * depthMult);
        float totalCost = seedAnima + taxAnima;

        if (creator.Stats.Anima < totalCost)
        {
            if (creator.Identity.Brain == BrainKind.PlayerControlled)
            {
                _tickEvents.Add(new WorldEventDto("notice", "no_anima", creator.Id,
                    [creator.Transform.X, creator.Transform.Y, 1f],
                    $"Need {(int)totalCost} Anima to bind {archetypeId} ({(int)seedAnima} seed + {(int)taxAnima} tax)."));
            }
            else
            {
                creator.Follower?.AddLog($"Need {(int)totalCost} Anima to spawn sub-follower.");
            }
            return;
        }

        creator.Stats.Anima -= totalCost;
        _wildernessAnimaPool += taxAnima;

        ulong fid = _gateway.AllocateEntityId();
        float fx = Math.Clamp(creator.Transform.X + 1.3f, 1.5f, Chunk32.Size - 1.5f);
        float fy = Math.Clamp(creator.Transform.Y + 0.6f, 1.5f, Chunk32.Size - 1.5f);
        byte nextDepth = (byte)(creator.Identity.ChainDepth + 1);
        string prefix = nextDepth >= 2 ? "Sub" : "Thrall";
        string tag = archetypeId[..Math.Min(3, archetypeId.Length)].ToUpperInvariant();

        var follower = SpawnEntity(
            fid,
            displayName: $"{prefix}-{tag}-{totalChainCount + 1}",
            archetypeId: archetypeId,
            brain: BrainKind.LuaFollower,
            factionId: creator.Identity.FactionId,
            x: fx,
            y: fy,
            z: 1.0f);

        follower.Identity.OwnerEntityId = creator.Id;
        follower.Identity.RootOwnerEntityId = rootOwnerId;
        follower.Identity.ChainDepth = nextDepth;
        follower.Transform.Floor = creator.Transform.Floor;
        follower.Stats.Anima = seedAnima;
        follower.Follower = new FollowerComponent
        {
            HomeX = creator.Follower?.HomeX ?? creator.Transform.X,
            HomeY = creator.Follower?.HomeY ?? creator.Transform.Y,
            HomeFloor = creator.Follower?.HomeFloor ?? creator.Transform.Floor,
            Tier = nextDepth >= 2 ? ScriptTier.Reflex : ScriptTier.Tactical,
            EnableBuildModule = true,
            EnablePathfinding = false
        };

        _followerScheduler.UploadScript(
            follower,
            FollowerComponent.DefaultStarterScript,
            blockGraphJson: null,
            follower.Follower.Tier,
            enablePathfinding: false,
            enableBuildModule: true,
            out _);

        _followerScheduler.RecalculateOwnerBudgets(_entities);
        follower.AppearanceDirty = true;
        creator.Follower?.AddLog($"Spawned {follower.Identity.DisplayName} (-{(int)totalCost} Anima, {(int)taxAnima} tax)");

        if (rootOwner is not null)
        {
            SendFollowerTelemetry(rootOwner);
            SendCombatState(rootOwner);
        }

        _tickEvents.Add(new WorldEventDto(
            "transform", "summon_follower", rootOwnerId,
            [fx, fy, 1f],
            $"{creator.Identity.DisplayName} bound {follower.Identity.DisplayName} [D{nextDepth}] (-{(int)totalCost} Anima; {(int)taxAnima} taxed to wild mobs)!"));
    }

    private void HandleUploadScript(Entity player, JsonElement data)
    {
        var req = data.Deserialize<UploadScriptPayload>();
        if (req is null) return;

        if (!_entities.TryGetValue(req.FollowerId, out var follower) ||
            follower.Follower is null ||
            !IsOwnedByPlayer(follower, player.Id))
        {
            _tickEvents.Add(new WorldEventDto(
                "notice", "script_error", player.Id,
                [player.Transform.X, player.Transform.Y, player.Transform.Z],
                "Follower not found or not owned by you."));
            return;
        }

        var tier = req.Tier switch
        {
            1 => ScriptTier.Reflex,
            3 => ScriptTier.Commander,
            _ => ScriptTier.Tactical
        };

        bool ok = _followerScheduler.UploadScript(
            follower,
            req.LuaSource,
            req.BlockGraphJson,
            tier,
            req.EnablePathfinding,
            req.EnableBuild,
            out var err);

        _followerScheduler.RecalculateOwnerBudgets(_entities);
        SendFollowerTelemetry(player);

        _tickEvents.Add(new WorldEventDto(
            "notice", ok ? "script_ok" : "script_error", player.Id,
            [follower.Transform.X, follower.Transform.Y, follower.Transform.Z],
            ok
                ? $"Uploaded Lua to {follower.Identity.DisplayName} ({follower.Follower.BandwidthCost} BW)"
                : $"Script error: {err}"));
    }

    private void SendFollowerTelemetry(Entity owner)
    {
        var list = _entities.Values
            .Where(e => e.Follower is not null && IsOwnedByPlayer(e, owner.Id))
            .OrderBy(e => e.Identity.ChainDepth)
            .ThenBy(e => e.Id)
            .Select(e =>
            {
                var fc = e.Follower!;
                return new FollowerTelemetryItemDto(
                    Id: e.Id,
                    Name: e.Identity.DisplayName,
                    Archetype: e.Body.ArchetypeId,
                    Depth: e.Identity.ChainDepth,
                    ParentId: e.Identity.OwnerEntityId ?? owner.Id,
                    Status: fc.StatusLabel,
                    Tier: (int)fc.Tier,
                    EnablePathfinding: fc.EnablePathfinding,
                    EnableBuild: fc.EnableBuildModule,
                    BandwidthCost: fc.BandwidthCost,
                    InstrUsed: fc.LastInstructionsUsed,
                    InstrBudget: fc.InstructionBudget,
                    Wood: fc.WoodCarried,
                    Anima: (int)MathF.Floor(e.Stats.Anima),
                    Mp: (int)MathF.Floor(e.Stats.Mp),
                    MaxMp: (int)MathF.Ceiling(e.Stats.MaxMp),
                    Deaths: fc.DeathCount,
                    PassiveOn: e.Stats.PassiveOverdriveOn,
                    LastError: fc.LastError,
                    LuaSource: fc.LuaSource,
                    BlockGraphJson: fc.BlockGraphJson,
                    Logs: [.. fc.RecentLogs],
                    Stone: e.Inventory.GetCount("stone"),
                    Gold: e.Inventory.GetCount("gold"),
                    Floor: e.Transform.Floor);
            })
            .ToList();

        _gateway.SendTo(owner.Id, Opcode.FollowerTelemetry, _tick,
            new FollowerTelemetryPayload(owner.Stats.PowerBudgetUsed, owner.Stats.PowerBudgetMax, list));
    }

    private Entity SpawnEntity(
        ulong id, string displayName, string archetypeId, BrainKind brain,
        uint factionId, float x, float y, float z)
    {
        var entity = new Entity
        {
            Identity = new IdentityComponent
            {
                EntityId = id,
                DisplayName = displayName,
                FactionId = factionId,
                Brain = brain
            },
            Transform = new TransformComponent
            {
                X = x,
                Y = y,
                Z = z,
                IsGrounded = z <= 1.01f
            }
        };

        entity.Appearance.PaletteSeed = (uint)(id * 2654435761u);
        var def = _catalog.Archetypes[archetypeId];
        _transformService.ApplyArchetypeUnchecked(entity, def);
        _entities[id] = entity;
        return entity;
    }

    private WorldItemSyncPayload BuildWorldItemsPayloadForPlayer(Entity player, List<Entity>? visionSources = null)
    {
        visionSources ??= CollectVisionSources(player);
        var visible = _worldItems
            .Where(i =>
                (i.ItemKey == "follower_corpse" && i.OwnerEntityId == player.Id) ||
                IsPointVisibleToPlayer(i.X, i.Y, i.Floor, visionSources))
            .Select(i => new WorldItemDto(
                i.Id, i.ItemKey, MathF.Round(i.X, 2), MathF.Round(i.Y, 2), i.Z,
                (int)MathF.Round(i.AnimaAmount), i.SourceName, i.Floor))
            .ToList();
        return new WorldItemSyncPayload(visible);
    }

    private static bool IsInTileRange(Entity entity, int tx, int ty, float maxRange)
    {
        float dx = entity.Transform.X - (tx + 0.5f);
        float dy = entity.Transform.Y - (ty + 0.5f);
        return dx * dx + dy * dy <= maxRange * maxRange;
    }

    private static float DistSq(float x1, float y1, float x2, float y2)
    {
        float dx = x1 - x2;
        float dy = y1 - y2;
        return dx * dx + dy * dy;
    }

    private static float DistPointToSegmentSq(float px, float py, float ax, float ay, float bx, float by)
    {
        float abx = bx - ax;
        float aby = by - ay;
        float lenSq = abx * abx + aby * aby;
        if (lenSq < 0.00001f) return DistSq(px, py, ax, ay);
        float t = Math.Clamp(((px - ax) * abx + (py - ay) * aby) / lenSq, 0f, 1f);
        float cx = ax + abx * t;
        float cy = ay + aby * t;
        return DistSq(px, py, cx, cy);
    }

    private static float NormalizeAngle(float a)
    {
        while (a > MathF.PI) a -= MathF.PI * 2f;
        while (a < -MathF.PI) a += MathF.PI * 2f;
        return a;
    }

    private static void MarkBaselineSent(Entity entity)
    {
        entity.LastSentX = entity.Transform.X;
        entity.LastSentY = entity.Transform.Y;
        entity.LastSentZ = entity.Transform.Z;
        entity.LastSentFloor = entity.Transform.Floor;
        entity.LastSentYaw = entity.Transform.YawRad;
        entity.LastSentHp = entity.Stats.Hp;
        entity.LastSentAnima = entity.Stats.Anima;
        entity.LastSentPassive = entity.Stats.PassiveOverdriveOn;
        entity.LastSentState = entity.Appearance.ActionState;
        entity.LastSentAiGoal = entity.Memory?.CurrentGoal
            ?? (entity.Follower is not null ? $"lua:{entity.Follower.StatusLabel.ToLowerInvariant()}" : string.Empty);
    }

    private static ChunkSnapshotPayload BuildChunkSnapshot(Chunk32 chunk)
    {
        var layers = chunk.LayerIndices
            .Select(z => new ChunkLayerDto(z, chunk.EncodeLayerRle(z)))
            .ToList();
        return new ChunkSnapshotPayload(chunk.ChunkX, chunk.ChunkY, Chunk32.Size, layers);
    }

    private static EntitySpawnPayload BuildEntitySpawn(Entity entity) => new(
        Id: entity.Id,
        X: MathF.Round(entity.Transform.X, 3),
        Y: MathF.Round(entity.Transform.Y, 3),
        Z: MathF.Round(entity.Transform.Z, 3),
        Yaw: MathF.Round(entity.Transform.YawRad, 3),
        Radius: entity.Transform.Radius,
        Height: entity.Transform.Height,
        Archetype: entity.Body.ArchetypeId,
        Asset: entity.Appearance.AssetKey,
        Palette: entity.Appearance.PaletteSeed,
        Scale: entity.Appearance.VisualScale,
        Tags: [.. entity.Appearance.VisualTags],
        Faction: entity.Identity.FactionId,
        Hp: MathF.Round(entity.Stats.Hp, 1),
        MaxHp: entity.Stats.MaxHp,
        Name: entity.Identity.DisplayName,
        AiGoal: entity.Memory?.CurrentGoal
            ?? (entity.Follower is not null ? $"lua:{entity.Follower.StatusLabel.ToLowerInvariant()}" : null),
        OwnerId: entity.Identity.OwnerEntityId,
        RootOwnerId: entity.Identity.RootOwnerEntityId,
        Depth: entity.Identity.ChainDepth,
        SightRange: entity.Stats.SightRange,
        Anima: MathF.Round(entity.Stats.Anima, 0),
        PassiveOn: entity.Stats.PassiveOverdriveOn,
        Floor: entity.Transform.Floor
    );
}
