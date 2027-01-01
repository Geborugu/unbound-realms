using System.Text.Json;
using SandboxMmo.Server.Data;
using SandboxMmo.Server.Net;
using SandboxMmo.Server.Simulation.Ai;
using SandboxMmo.Server.Simulation.Combat;
using SandboxMmo.Server.Simulation.Ecs;
using SandboxMmo.Server.Simulation.Persistence;
using SandboxMmo.Server.Simulation.Scripting;
using SandboxMmo.Server.Simulation.Spatial;

namespace SandboxMmo.Server.Simulation;

public sealed class WorldSimulation
{
    public const int TickRateHz = 30;
    public const float FixedDeltaSeconds = 1f / TickRateHz;

    private static readonly string[] GoblinNames = ["Grub", "Snaggle", "Krik", "Vex", "Runt", "Skab", "Gnaw", "Brik"];

    private readonly GameDataCatalog _catalog;
    private readonly WebSocketGateway _gateway;
    private readonly TransformationService _transformService;
    private readonly GoblinAiSystem _goblinAi;
    private readonly FollowerScheduler _followerScheduler;
    private readonly GridPathfinder _pathfinder;
    private readonly SpatialHashGrid _spatialGrid = new();
    private readonly List<Entity> _sepScratch = new(32);
    private Chunk32 _chunk;
    private readonly string? _snapshotPath;
    private readonly Dictionary<ulong, Entity> _entities = new();
    private readonly Dictionary<ulong, HashSet<ulong>> _playerVisibleEntities = new();
    private readonly Dictionary<(int X, int Y), int> _tileHp = new();
    private readonly List<WorldItem> _worldItems = new();
    private readonly List<ActiveProjectile> _projectiles = new();
    private readonly List<ActiveTelegraph> _telegraphs = new();

    private readonly List<TileChange> _tickTileChanges = new();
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

    public WorldSimulation(GameDataCatalog catalog, WebSocketGateway gateway, string? snapshotPath = null, bool spawnStarterPack = true)
    {
        _catalog = catalog;
        _gateway = gateway;
        _snapshotPath = snapshotPath;
        _transformService = new TransformationService(catalog);
        _goblinAi = new GoblinAiSystem(catalog);
        _followerScheduler = new FollowerScheduler(catalog);
        _pathfinder = new GridPathfinder(catalog);
        _chunk = Chunk32.CreateStarterEmptyChunk();

        if (!string.IsNullOrEmpty(snapshotPath) && TryLoadSnapshot(snapshotPath))
        {
            return;
        }

        if (spawnStarterPack)
        {
            SpawnGoblinPack();
        }
    }

    public bool SaveSnapshot(string? pathOverride = null)
    {
        string? path = pathOverride ?? _snapshotPath;
        if (string.IsNullOrEmpty(path)) return false;
        WorldSnapshotService.SaveAtomic(path, _tick, _chunk, _entities);
        return true;
    }

    public bool TryLoadSnapshot(string filePath)
    {
        var snap = WorldSnapshotService.TryLoad(filePath);
        if (snap is null) return false;

        _chunk = new Chunk32(0, 0);
        WorldSnapshotService.DecodeRleIntoLayer(_chunk, 0, snap.Z0Rle);
        WorldSnapshotService.DecodeRleIntoLayer(_chunk, 1, snap.Z1Rle);
        _tick = snap.Tick;

        foreach (var mob in snap.Mobs)
        {
            string arch = _catalog.Archetypes.ContainsKey(mob.ArchetypeId) ? mob.ArchetypeId : "goblin";
            ulong id = _gateway.AllocateEntityId();
            var ent = SpawnEntity(id, mob.Name, arch, BrainKind.UtilityAi, mob.FactionId, mob.X, mob.Y, mob.Z);
            ent.Stats.Hp = Math.Clamp(mob.Hp, 1f, ent.Stats.MaxHp);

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

        return true;
    }

    public void ResetWorld()
    {
        _chunk = Chunk32.CreateStarterEmptyChunk();
        _tileHp.Clear();
        _worldItems.Clear();
        _projectiles.Clear();
        _telegraphs.Clear();

        var nonPlayers = _entities.Values.Where(e => e.Identity.Brain != BrainKind.PlayerControlled).Select(e => e.Id).ToList();
        foreach (ulong id in nonPlayers)
        {
            if (_entities.Remove(id))
            {
                _gateway.Broadcast(Opcode.EntityDespawn, _tick, new EntityDespawnPayload(id, "reset"));
            }
        }

        SpawnGoblinPack();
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
            mem.RecordEpisode(MemoryVerb.SawStructure, 0, 6, 7, 1, _tick, 190, 105, 0, 1000);
            mem.RecordEpisode(MemoryVerb.FoundResource, 0, 4, 4, 1, _tick, 150, 101, 0, 950);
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
    }

    public void SpawnGoblinPack()
    {
        int existingGoblins = _entities.Values.Count(e => e.Identity.Brain == BrainKind.UtilityAi);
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

            mem.RecordEpisode(MemoryVerb.SawStructure, 0, hx, hy, 1, _tick, importance: 190, contextTag: 105, confidence: 1000);
            goblin.Memory = mem;
        }
    }

    private void ProcessConnections()
    {
        while (_gateway.TryDequeueLeft(out ulong leftId))
        {
            _playerVisibleEntities.Remove(leftId);
            if (_entities.Remove(leftId))
            {
                _gateway.Broadcast(Opcode.EntityDespawn, _tick, new EntityDespawnPayload(leftId, "disconnected"));
            }

            var owned = _entities.Values.Where(e => e.Identity.OwnerEntityId == leftId).Select(e => e.Id).ToList();
            foreach (ulong fid in owned)
            {
                if (_entities.Remove(fid))
                {
                    _gateway.Broadcast(Opcode.EntityDespawn, _tick, new EntityDespawnPayload(fid, "owner_left"));
                }
            }
        }

        while (_gateway.TryDequeueJoined(out ulong joinedId))
        {
            var player = SpawnEntity(
                joinedId,
                displayName: $"Wanderer-{joinedId % 1000}",
                archetypeId: "human",
                brain: BrainKind.PlayerControlled,
                factionId: (uint)joinedId,
                x: 32.5f,
                y: 32.5f,
                z: 1.0f);
            player.Stats.Anima = 260f;

            _playerVisibleEntities[joinedId] = new HashSet<ulong> { joinedId };

            _gateway.SendTo(joinedId, Opcode.Welcome, _tick,
                new WelcomePayload(joinedId, TickRateHz, Chunk32.Size));
            _gateway.SendTo(joinedId, Opcode.ChunkSnapshot, _tick, BuildChunkSnapshot(_chunk));
            _gateway.SendTo(joinedId, Opcode.EntitySpawn, _tick, BuildEntitySpawn(player));
            _gateway.SendTo(joinedId, Opcode.WorldItemSync, _tick, BuildWorldItemsPayloadForPlayer(player));
            player.AppearanceDirty = false;
            MarkBaselineSent(player);
            SendCombatState(player);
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
                    ExecuteCastAbility);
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
                    ExecuteCastAbility);
            }
            else
            {
                HandlePendingActions(entity);
                SimulatePlayerCombatAndWaypoint(entity);
            }

            SimulateMovement(entity);
        }

        ResolveEntitySeparation(snapshot);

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
            }
        }
    }

    private void SimulateAnimaPassiveUpkeep(Entity entity)
    {
        if (!entity.Stats.PassiveOverdriveOn) return;

        float drainPerSec = entity.Body.ArchetypeId == "dragon" ? 14f : 8f;
        entity.Stats.PassiveDrainPerSec = drainPerSec;
        float drainThisTick = drainPerSec * FixedDeltaSeconds;

        if (entity.Stats.Anima <= drainThisTick)
        {
            entity.Stats.Anima = 0f;
            entity.Stats.PassiveOverdriveOn = false;
            if (entity.Identity.Brain == BrainKind.PlayerControlled)
            {
                _tickEvents.Add(new WorldEventDto("notice", "anima_depleted", entity.Id,
                    [entity.Transform.X, entity.Transform.Y, entity.Transform.Z],
                    "Anima depleted — Overdrive Passive turned OFF!"));
            }
            return;
        }

        entity.Stats.Anima -= drainThisTick;
        float regenPerSec = entity.Body.ArchetypeId == "dragon" ? 42f : 14f;
        if (entity.Stats.Hp < entity.Stats.MaxHp)
        {
            entity.Stats.Hp = MathF.Min(entity.Stats.MaxHp, entity.Stats.Hp + regenPerSec * FixedDeltaSeconds);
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
                if (b.Id <= a.Id || b.Stats.Hp <= 0 || b.Transform.Z >= 1.8f) continue;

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
                    target.Stats.Hp > 0)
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
                _tickEvents.Add(new WorldEventDto(
                    "notice", "respawn", entity.Id,
                    [entity.Transform.X, entity.Transform.Y, entity.Transform.Z],
                    "Goblin pack reinforced to 5"));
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
                SummonFollowerFor(entity, string.IsNullOrWhiteSpace(arg) ? "slime" : arg);
                break;
            }

            case "dismiss_follower":
            {
                var owned = _entities.Values.LastOrDefault(e => e.Identity.OwnerEntityId == entity.Id);
                if (owned is not null && _entities.Remove(owned.Id))
                {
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
            {
                if (!IsInTileRange(entity, tx, ty, 4.5f)) break;
                if (!_chunk.InBounds(tx, ty)) break;
                if (_chunk.GetTile(tx, ty, 1) != 0) break;
                if (_chunk.GetTile(tx, ty, 0) == 2) break;

                float dx = entity.Transform.X - (tx + 0.5f);
                float dy = entity.Transform.Y - (ty + 0.5f);
                if (MathF.Abs(dx) < 0.5f + entity.Transform.Radius &&
                    MathF.Abs(dy) < 0.5f + entity.Transform.Radius &&
                    entity.Transform.Z < 1.8f)
                {
                    break;
                }

                if (_chunk.SetTile(tx, ty, 1, 104))
                {
                    _tileHp[(tx, ty)] = 60;
                    _tickTileChanges.Add(new TileChange(tx, ty, 1, 104));
                    _tickEvents.Add(new WorldEventDto("tile_build", "wood_wall", entity.Id, [tx + 0.5f, ty + 0.5f, 1f]));
                }
                break;
            }

            case "break_tile":
            {
                TryBreakTile(entity, tx, ty);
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
            if (!_entities.TryGetValue(combat.AutoTargetId, out var target) || target.Stats.Hp <= 0)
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
                    player.Transform.Radius, isFlying, canSwim, canCrush);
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
            bool goalTileSolid = !isFlying && !canCrush &&
                _catalog.IsTileSolid(_chunk.GetTile((int)combat.MoveGoalX, (int)combat.MoveGoalY, 1));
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
                    player.Transform.Radius, isFlying, canSwim, canCrush);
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
                Vx = (dx / len) * attacker.Stats.AutoProjectileSpeed,
                Vy = (dy / len) * attacker.Stats.AutoProjectileSpeed,
                Speed = attacker.Stats.AutoProjectileSpeed,
                Radius = 0.24f,
                RemainingDist = attacker.Stats.AttackRange + 4f,
                Color = attacker.Body.ArchetypeId == "slime" ? "#40c4ff" : "#e6edf3",
                IsHomingAuto = true,
                HomingTargetId = target.Id,
                AutoDamage = attacker.Stats.AttackPower
            });
        }
        else
        {
            ExecuteAutoAttackImpact(attacker, target);
        }
    }

    private void ExecuteCastAbility(Entity caster, string slot, float targetX, float targetY)
    {
        if (!caster.Combat.SlotAbilities.TryGetValue(slot, out var abilityId)) return;
        if (!_catalog.Abilities.TryGetValue(abilityId, out var def)) return;

        if (caster.Combat.AbilityReadyTick.TryGetValue(abilityId, out var readyTick) && _tick < readyTick)
        {
            return;
        }

        // Active skills cost Anima (universal resource!)
        float animaCost = caster.Body.ArchetypeId == "dragon" ? 24f : 12f;
        if (caster.Identity.Brain != BrainKind.UtilityAi)
        {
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
            caster.Stats.Anima -= animaCost;
        }

        // Aim toward cursor/target
        float dx = targetX - caster.Transform.X;
        float dy = targetY - caster.Transform.Y;
        float dist = MathF.Sqrt(dx * dx + dy * dy);
        float yaw = dist > 0.05f ? MathF.Atan2(dy, dx) : caster.Transform.YawRad;
        caster.Transform.YawRad = yaw;
        caster.Input.AimYaw = yaw;

        uint cdTicks = (uint)Math.Max(4, (int)MathF.Round(def.CooldownSec * TickRateHz));
        caster.Combat.AbilityReadyTick[abilityId] = _tick + cdTicks;
        caster.Combat.CancelWindup();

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
                    if (target.Identity.FactionId == caster.Identity.FactionId) continue;
                    float tx = target.Transform.X - caster.Transform.X;
                    float ty = target.Transform.Y - caster.Transform.Y;
                    float td = MathF.Sqrt(tx * tx + ty * ty);
                    if (td > def.Range + target.Transform.Radius) continue;
                    float diff = MathF.Abs(NormalizeAngle(MathF.Atan2(ty, tx) - yaw));
                    if (diff <= halfArc + 0.2f)
                    {
                        ApplyPayloads(caster, target, payloads, def.Id, null, caster.Transform.X, caster.Transform.Y);
                    }
                }
                break;
            }

            case "Projectile":
            {
                _projectiles.Add(new ActiveProjectile
                {
                    Id = ++_nextCombatObjId,
                    OwnerId = caster.Id,
                    FactionId = caster.Identity.FactionId,
                    AbilityId = def.Id,
                    X = caster.Transform.X + MathF.Cos(yaw) * (caster.Transform.Radius + 0.25f),
                    Y = caster.Transform.Y + MathF.Sin(yaw) * (caster.Transform.Radius + 0.25f),
                    Z = caster.Transform.Z,
                    Vx = MathF.Cos(yaw) * def.Speed,
                    Vy = MathF.Sin(yaw) * def.Speed,
                    Speed = def.Speed,
                    Radius = def.Radius,
                    RemainingDist = def.Range,
                    Color = def.Color,
                    Payloads = payloads
                });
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
                    YawRad = yaw,
                    Range = def.Range,
                    ArcRad = def.ArcDeg * MathF.PI / 180f,
                    Radius = def.Range,
                    StartTick = _tick,
                    DetonateTick = _tick + telTicks,
                    Color = def.Color,
                    Payloads = payloads
                });
                break;
            }

            case "TelegraphCircle":
            {
                float clampedDist = MathF.Min(def.Range, dist);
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
                    YawRad = yaw,
                    Range = def.Range,
                    Radius = def.Radius,
                    StartTick = _tick,
                    DetonateTick = _tick + telTicks,
                    Color = def.Color,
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
                        if (target.Identity.FactionId == caster.Identity.FactionId) continue;
                        if (DistSq(caster.Transform.X, caster.Transform.Y, target.Transform.X, target.Transform.Y) <=
                            (def.Radius + target.Transform.Radius) * (def.Radius + target.Transform.Radius))
                        {
                            ApplyPayloads(caster, target, payloads, def.Id, null, caster.Transform.X, caster.Transform.Y);
                        }
                    }
                }
                _tickEvents.Add(new WorldEventDto("dash", def.Id, caster.Id,
                    [caster.Transform.X, caster.Transform.Y, caster.Transform.Z], Color: def.Color));
                break;
            }

            case "SelfBuff":
            {
                ApplySelfPayloads(caster, payloads, def.Color);
                _tickEvents.Add(new WorldEventDto("buff", def.Id, caster.Id,
                    [caster.Transform.X, caster.Transform.Y, caster.Transform.Z],
                    Message: $"{def.Name}!", Color: def.Color));
                break;
            }

            case "RadialPulse":
            {
                _tickEvents.Add(new WorldEventDto("radial_pulse", def.Id, caster.Id,
                    [caster.Transform.X, caster.Transform.Y, caster.Transform.Z], Color: def.Color));
                foreach (var target in _entities.Values.ToList())
                {
                    if (target.Id == caster.Id || target.Stats.Hp <= 0) continue;
                    if (target.Identity.FactionId == caster.Identity.FactionId) continue;
                    if (DistSq(caster.Transform.X, caster.Transform.Y, target.Transform.X, target.Transform.Y) <=
                        (def.Range + target.Transform.Radius) * (def.Range + target.Transform.Radius))
                    {
                        ApplyPayloads(caster, target, payloads, def.Id, null, caster.Transform.X, caster.Transform.Y);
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
                        YawRad = yaw,
                        Range = def.Range,
                        Radius = def.Radius,
                        StartTick = _tick,
                        DetonateTick = _tick + telTicks,
                        Color = def.Color,
                        IsDiveSlam = true,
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
                    Message: $"{caster.Identity.DisplayName} sounded a Rally Cry!", Color: def.Color));
                foreach (var ally in _entities.Values)
                {
                    if (ally.Id == caster.Id) continue;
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

            // Solid wall hit for non-homing skillshots
            if (!remove && !p.IsHomingAuto)
            {
                int tx = (int)MathF.Floor(p.X);
                int ty = (int)MathF.Floor(p.Y);
                ushort tid = _chunk.GetTile(tx, ty, 1);
                if (tid != 0 && _catalog.IsTileSolid(tid))
                {
                    if (tid == 104 && _entities.TryGetValue(p.OwnerId, out var ownerWall))
                    {
                        ExecuteWallAttack(ownerWall, tx, ty);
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
                            ApplyPayloads(owner, victim, p.Payloads, p.AbilityId, null, p.X, p.Y);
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
                int minX = Math.Max(0, (int)MathF.Floor(tel.X - tel.Radius));
                int maxX = Math.Min(Chunk32.Size - 1, (int)MathF.Floor(tel.X + tel.Radius));
                int minY = Math.Max(0, (int)MathF.Floor(tel.Y - tel.Radius));
                int maxY = Math.Min(Chunk32.Size - 1, (int)MathF.Floor(tel.Y + tel.Radius));
                for (int ty = minY; ty <= maxY; ty++)
                {
                    for (int tx = minX; tx <= maxX; tx++)
                    {
                        ushort tid = _chunk.GetTile(tx, ty, 1);
                        if ((tid == 104 || tid == 101) &&
                            DistSq(tel.X, tel.Y, tx + 0.5f, ty + 0.5f) <= tel.Radius * tel.Radius)
                        {
                            _chunk.SetTile(tx, ty, 1, 0);
                            _tileHp.Remove((tx, ty));
                            _tickTileChanges.Add(new TileChange(tx, ty, 1, 0));
                        }
                    }
                }

                // Find nearest unobstructed landing spot around crater center
                float landX = tel.X;
                float landY = tel.Y;
                if (_chunk.GetOverlappingSolidTiles(landX, landY, caster.Transform.Radius, _catalog).Count > 0)
                {
                    for (float r = 0.6f; r <= 3.5f; r += 0.6f)
                    {
                        bool found = false;
                        for (int a = 0; a < 8; a++)
                        {
                            float ang = a * (MathF.PI / 4f);
                            float cx = Math.Clamp(tel.X + MathF.Cos(ang) * r, caster.Transform.Radius + 0.1f, Chunk32.Size - caster.Transform.Radius - 0.1f);
                            float cy = Math.Clamp(tel.Y + MathF.Sin(ang) * r, caster.Transform.Radius + 0.1f, Chunk32.Size - caster.Transform.Radius - 0.1f);
                            if (_chunk.GetOverlappingSolidTiles(cx, cy, caster.Transform.Radius, _catalog).Count == 0)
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
                Color: tel.Color));

            if (caster is not null)
            {
                foreach (var victim in _entities.Values.ToList())
                {
                    if (victim.Id == caster.Id || victim.Stats.Hp <= 0) continue;
                    if (victim.Identity.FactionId == tel.FactionId) continue;
                    if (tel.ContainsPoint(victim.Transform.X, victim.Transform.Y, victim.Transform.Radius))
                    {
                        ApplyPayloads(caster, victim, tel.Payloads, tel.AbilityId, tel.AbilityHash, tel.X, tel.Y);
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

    private void ApplyPayloads(
        Entity attacker,
        Entity victim,
        AbilityPayloadDef[] payloads,
        string abilityId,
        ushort? telegraphHash,
        float originX,
        float originY)
    {
        foreach (var p in payloads)
        {
            switch (p.Type)
            {
                case "Damage":
                {
                    bool fireImmune = p.Element == "fire" && victim.Body.ActiveTraits.Contains("fire_immunity");
                    float armor = victim.Stats.Armor + victim.Combat.GetEffectiveBonusArmor(_tick);
                    float dmg = fireImmune ? 0f : MathF.Max(2f, MathF.Round(p.Amount - armor * 0.25f));
                    ApplyDamageToVictim(attacker, victim, dmg, abilityId, telegraphHash);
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
    }

    private void ExecuteAutoAttackImpact(Entity attacker, Entity victim)
    {
        float armor = victim.Stats.Armor + victim.Combat.GetEffectiveBonusArmor(_tick);
        float power = attacker.Stats.AttackPower * (attacker.Stats.PassiveOverdriveOn ? 1.25f : 1.0f);
        float dmg = MathF.Max(2f, MathF.Round(power - armor * 0.25f));
        string vfxKey = attacker.Body.ArchetypeId == "dragon" ? "fire_breath" : "attack_slash";
        ApplyDamageToVictim(attacker, victim, dmg, vfxKey, null);
    }

    private void ApplyDamageToVictim(Entity attacker, Entity victim, float dmg, string vfxKey, ushort? observedTelegraphHash)
    {
        victim.Stats.Hp = MathF.Max(0f, victim.Stats.Hp - dmg);
        _tickEvents.Add(new WorldEventDto(
            "attack_hit", vfxKey, victim.Id,
            [victim.Transform.X, victim.Transform.Y, victim.Transform.Z],
            Value: dmg,
            Color: dmg >= 40 ? "#ff7b00" : "#ff5555"));

        if (victim.Memory is { } mem)
        {
            bool attackerIsDragon = attacker.Body.ArchetypeId == "dragon";
            mem.RecordSocialEvent(
                attacker.Id,
                trustDelta: -32,
                fearDelta: attackerIsDragon ? 75 : 42,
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
                1,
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
                    1,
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
                if (witness.Identity.FactionId != victim.Identity.FactionId) continue;
                if (DistSq(witness.Transform.X, witness.Transform.Y, victim.Transform.X, victim.Transform.Y) <= 100f)
                {
                    witness.Memory.RecordSocialEvent(
                        attacker.Id,
                        trustDelta: -14,
                        fearDelta: 18,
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

    private void ExecuteWallAttack(Entity attacker, int tx, int ty)
    {
        ushort tileId = _chunk.GetTile(tx, ty, 1);
        if (tileId != 104) return;

        int hp = _tileHp.TryGetValue((tx, ty), out var cur) ? cur : 60;
        hp -= (int)MathF.Max(15f, attacker.Stats.AttackPower * 2f);
        if (hp <= 0)
        {
            _tileHp.Remove((tx, ty));
            if (_chunk.SetTile(tx, ty, 1, 0))
            {
                _tickTileChanges.Add(new TileChange(tx, ty, 1, 0));
                _tickEvents.Add(new WorldEventDto(
                    "tile_break", "wood_wall", attacker.Id, [tx + 0.5f, ty + 0.5f, 1f],
                    $"{attacker.Identity.DisplayName} smashed a player wall!"));
            }
        }
        else
        {
            _tileHp[(tx, ty)] = hp;
            _tickEvents.Add(new WorldEventDto("attack_hit", "wall_hit", attacker.Id, [tx + 0.5f, ty + 0.5f, 1f]));
        }
    }

    private void HandleEntityDeath(Entity victim, Entity killer)
    {
        // 1. Player Death — Full-Loot Harsh Wilderness: drops 70% Anima!
        if (victim.Identity.Brain == BrainKind.PlayerControlled)
        {
            float lostAnima = MathF.Floor(victim.Stats.Anima * 0.70f);
            if (lostAnima >= 5f)
            {
                SpawnAnimaOrb(victim.Transform.X, victim.Transform.Y, lostAnima, $"{victim.Identity.DisplayName}'s Anima");
            }
            victim.Stats.Anima = MathF.Max(60f, victim.Stats.Anima - lostAnima);
            victim.Stats.PassiveOverdriveOn = false;
            victim.Stats.Hp = victim.Stats.MaxHp;
            victim.Transform.X = 32.5f;
            victim.Transform.Y = 32.5f;
            victim.Transform.Z = 1.0f;
            victim.Combat.ClearMoveGoal();
            victim.Combat.AutoTargetId = 0;
            victim.Path.Clear();
            _tickEvents.Add(new WorldEventDto(
                "notice", "player_respawn", victim.Id,
                [32.5f, 32.5f, 1f],
                $"Slain by {killer.Identity.DisplayName}! Dropped {(int)lostAnima} Anima (70% full-loot)."));
            return;
        }

        // 2. Follower Two-Death Rule: 1st death loses 40% Anima & respawns at base; 2nd death leaves revivable corpse!
        if (victim.Identity.Brain == BrainKind.LuaFollower && victim.Follower is { } fc)
        {
            if (fc.DeathCount == 0)
            {
                fc.DeathCount = 1;
                float lostAnima = MathF.Floor(victim.Stats.Anima * 0.40f);
                if (lostAnima >= 5f)
                {
                    SpawnAnimaOrb(victim.Transform.X, victim.Transform.Y, lostAnima, $"{victim.Identity.DisplayName}'s Anima");
                }
                victim.Stats.Anima = MathF.Max(10f, victim.Stats.Anima - lostAnima);
                victim.Stats.PassiveOverdriveOn = false;
                victim.Stats.Hp = MathF.Round(victim.Stats.MaxHp * 0.60f);
                victim.Transform.X = fc.HomeX;
                victim.Transform.Y = fc.HomeY;
                victim.Transform.Z = 1.0f;
                fc.ClearManualOrder();
                victim.Path.Clear();
                fc.AddLog($"Died (1/2)! Lost {(int)lostAnima} Anima, respawned at base.");
                _tickEvents.Add(new WorldEventDto(
                    "notice", "follower_first_death", victim.Identity.OwnerEntityId ?? victim.Id,
                    [fc.HomeX, fc.HomeY, 1f],
                    $"{victim.Identity.DisplayName} suffered 1st Death (-{(int)lostAnima} Anima) & respawned at base! Next death leaves a corpse!"));
                return;
            }

            // 2nd Death: Permanently removed from active roster, leaves physical revivable corpse!
            _tickDeadEntities.Add(victim.Id);
            float animaAtDeath = MathF.Max(50f, victim.Stats.Anima);
            float reviveCost = MathF.Max(50f, MathF.Ceiling(animaAtDeath * 0.50f));
            _worldItems.Add(new WorldItem
            {
                Id = ++_nextItemId,
                ItemKey = "follower_corpse",
                X = victim.Transform.X,
                Y = victim.Transform.Y,
                Z = 1.0f,
                OwnerEntityId = victim.Identity.OwnerEntityId,
                SourceName = $"{victim.Identity.DisplayName} Corpse (Revive: {(int)reviveCost} Anima)",
                CreatedTick = _tick,
                AnimaAmount = reviveCost,
                CorpseSnapshot = new FallenFollowerSnapshot(
                    victim.Identity.DisplayName,
                    victim.Body.ArchetypeId,
                    victim.Identity.OwnerEntityId ?? 0,
                    victim.Identity.FactionId,
                    fc.HomeX,
                    fc.HomeY,
                    animaAtDeath,
                    fc.LuaSource,
                    fc.BlockGraphJson,
                    fc.Tier,
                    fc.EnablePathfinding,
                    fc.EnableBuildModule)
            });
            _itemsDirty = true;
            _tickEvents.Add(new WorldEventDto(
                "loot_spawn", "follower_corpse", victim.Identity.OwnerEntityId ?? victim.Id,
                [victim.Transform.X, victim.Transform.Y, 1f],
                $"{victim.Identity.DisplayName} DIED (2/2)! Reach its corpse & press [E] / Revive ({(int)reviveCost} Anima)!"));
            return;
        }

        // 3. Wild Mob Death: drops 100% Anima Orb + Memory Shard!
        _tickDeadEntities.Add(victim.Id);
        if (victim.Stats.Anima >= 5f)
        {
            SpawnAnimaOrb(victim.Transform.X, victim.Transform.Y, victim.Stats.Anima, $"{victim.Identity.DisplayName}'s Anima");
        }

        foreach (var witness in _entities.Values)
        {
            if (witness.Id == victim.Id || witness.Memory is null) continue;
            if (witness.Identity.FactionId != victim.Identity.FactionId) continue;
            if (DistSq(witness.Transform.X, witness.Transform.Y, victim.Transform.X, victim.Transform.Y) <= 144f)
            {
                witness.Memory.RecordSocialEvent(
                    killer.Id,
                    trustDelta: -45,
                    fearDelta: 60,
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
                    1,
                    _tick,
                    importance: 235,
                    confidence: 1000);
                witness.Memory.HasUrgentGossip = true;
            }
        }

        if (victim.Memory is { } mem)
        {
            var intel = mem.ExtractMemoryShardIntel(3);
            if (intel.Count > 0)
            {
                _worldItems.Add(new WorldItem
                {
                    Id = ++_nextItemId,
                    ItemKey = "memory_shard",
                    X = victim.Transform.X,
                    Y = victim.Transform.Y,
                    Z = 1.0f,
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

    private void SpawnAnimaOrb(float x, float y, float amount, string label)
    {
        _worldItems.Add(new WorldItem
        {
            Id = ++_nextItemId,
            ItemKey = "anima_orb",
            X = Math.Clamp(x, 1f, Chunk32.Size - 1f),
            Y = Math.Clamp(y, 1f, Chunk32.Size - 1f),
            Z = 1.0f,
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
            if (item.CorpseSnapshot.OwnerId != player.Id) continue;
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
        revived.Identity.OwnerEntityId = player.Id;
        revived.Stats.Anima = MathF.Round(snap.AnimaAtDeath * 0.50f);
        revived.Follower = new FollowerComponent
        {
            HomeX = snap.HomeX,
            HomeY = snap.HomeY,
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
                entity.Transform.X, entity.Transform.Y, entity.Transform.Radius, _catalog);
            if (overlaps.Count == 0)
            {
                entity.Transform.Z = 1.0f;
                entity.Transform.IsGrounded = true;
            }
        }
        else
        {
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
            OwnerEntityId = entity.Id,
            SourceName = entity.Identity.DisplayName,
            CreatedTick = _tick
        });
        _itemsDirty = true;
        _tickEvents.Add(new WorldEventDto(
            "item_drop", "meat", entity.Id, [dropX, dropY, 1f],
            "Dropped Smoked Meat (goblins can smell it!)"));
    }

    private Entity? FindNearestHostile(Entity searcher, float radius)
    {
        Entity? best = null;
        float bestDistSq = radius * radius;
        foreach (var candidate in _entities.Values)
        {
            if (candidate.Id == searcher.Id || candidate.Stats.Hp <= 0) continue;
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
                // Both Players and Followers absorb dropped Anima orbs (followers grow on their own!)
                foreach (var ent in _entities.Values)
                {
                    if (ent.Identity.Brain == BrainKind.UtilityAi || ent.Stats.Hp <= 0) continue;
                    float pickupR = ent.Transform.Radius + 1.05f;
                    if (DistSq(ent.Transform.X, ent.Transform.Y, item.X, item.Y) <= pickupR * pickupR)
                    {
                        ent.Stats.Anima += item.AnimaAmount;
                        _tickEvents.Add(new WorldEventDto(
                            "heal_num", "anima_gain", ent.Id,
                            [item.X, item.Y, 1f],
                            Value: item.AnimaAmount,
                            Color: "#f0c674"));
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
            e.Verb, e.X, e.Y, e.Z, e.Tick, e.Importance, e.Confidence, e.Label)).ToList();
        _gateway.SendTo(playerId, Opcode.MapIntelReveal, _tick, new MapIntelRevealPayload(sourceName, dtos));
    }

    private void TryBreakTile(Entity entity, int tx, int ty)
    {
        if (!IsInTileRange(entity, tx, ty, 4.5f)) return;
        ushort existing = _chunk.GetTile(tx, ty, 1);
        if (existing == 0) return;
        if (_catalog.Tiles.TryGetValue(existing, out var def) && def.Destructible)
        {
            if (_chunk.SetTile(tx, ty, 1, 0))
            {
                _tileHp.Remove((tx, ty));
                _tickTileChanges.Add(new TileChange(tx, ty, 1, 0));
                _tickEvents.Add(new WorldEventDto("tile_break", def.Key, entity.Id, [tx + 0.5f, ty + 0.5f, 1f]));
            }
        }
    }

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
            ushort ground = _chunk.GetTile((int)entity.Transform.X, (int)entity.Transform.Y, 0);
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

        var overlaps = _chunk.GetOverlappingSolidTiles(x, y, entity.Transform.Radius, _catalog);
        if (overlaps.Count == 0) return true;

        bool canCrush = entity.Body.ActiveTraits.Contains("siege_crusher");
        if (!canCrush) return false;

        foreach (var (_, _, tileId) in overlaps)
        {
            if (!_catalog.HasTileTag(tileId, "crushable"))
            {
                return false;
            }
        }

        foreach (var (tx, ty, _) in overlaps)
        {
            if (_chunk.SetTile(tx, ty, 1, 0))
            {
                _tileHp.Remove((tx, ty));
                _tickTileChanges.Add(new TileChange(tx, ty, 1, 0));
                _tickEvents.Add(new WorldEventDto("tile_crush", "wood_wall", entity.Id, [tx + 0.5f, ty + 0.5f, 1f]));
            }
        }
        return true;
    }

    private bool IsEntityVisibleToPlayer(Entity player, Entity target, List<Entity> visionSources)
    {
        if (target.Id == player.Id || target.Identity.OwnerEntityId == player.Id) return true;
        for (int i = 0; i < visionSources.Count; i++)
        {
            var src = visionSources[i];
            float r = MathF.Max(10f, src.Stats.SightRange);
            if (DistSq(src.Transform.X, src.Transform.Y, target.Transform.X, target.Transform.Y) <= r * r)
            {
                return true;
            }
        }
        return false;
    }

    private bool IsPointVisibleToPlayer(float x, float y, List<Entity> visionSources)
    {
        for (int i = 0; i < visionSources.Count; i++)
        {
            var src = visionSources[i];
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
        var sources = new List<Entity>(6) { player };
        foreach (var ent in _entities.Values)
        {
            if (ent.Identity.OwnerEntityId == player.Id && ent.Stats.Hp > 0)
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
            bool yawChanged = MathF.Abs(entity.Transform.YawRad - entity.LastSentYaw) > 0.03f;
            bool hpChanged = MathF.Abs(entity.Stats.Hp - entity.LastSentHp) > 0.01f;
            bool animaChanged = MathF.Abs(entity.Stats.Anima - entity.LastSentAnima) >= 1.0f;
            bool passiveChanged = entity.Stats.PassiveOverdriveOn != entity.LastSentPassive;
            bool stateChanged = entity.Appearance.ActionState != entity.LastSentState;
            string currentGoal = entity.Memory?.CurrentGoal
                ?? (entity.Follower is not null ? $"lua:{entity.Follower.StatusLabel.ToLowerInvariant()}" : string.Empty);
            bool goalChanged = currentGoal != entity.LastSentAiGoal;

            if (posChanged || yawChanged || hpChanged || animaChanged || passiveChanged || stateChanged || goalChanged)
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
                    PassiveOn: passiveChanged ? entity.Stats.PassiveOverdriveOn : null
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

            // 2. Filter WorldEvents through shared vision (always deliver player's own notices!)
            if (_tickEvents.Count > 0)
            {
                var visibleEvents = _tickEvents
                    .Where(ev => ev.SourceId == player.Id || ev.Type == "notice" || IsPointVisibleToPlayer(ev.Pos[0], ev.Pos[1], visionSources))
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
                        MemoryCount: g.Memory.CountActiveEpisodes()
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
            .Where(p => IsPointVisibleToPlayer(p.X, p.Y, visionSources))
            .Select(p => new ProjectileDto(
                p.Id, MathF.Round(p.X, 2), MathF.Round(p.Y, 2),
                MathF.Round(p.Vx, 2), MathF.Round(p.Vy, 2), p.Radius, p.Color))
            .ToList();

        var telDtos = _telegraphs
            .Where(t => IsPointVisibleToPlayer(t.X, t.Y, visionSources))
            .Select(t =>
            {
                float total = Math.Max(1f, t.DetonateTick - t.StartTick);
                float prog = Math.Clamp((_tick - t.StartTick) / total, 0f, 1f);
                return new TelegraphDto(
                    t.Id, t.Shape, MathF.Round(t.X, 2), MathF.Round(t.Y, 2),
                    MathF.Round(t.YawRad, 3), t.Range, MathF.Round(t.ArcRad, 3), t.Radius,
                    MathF.Round(prog, 2), t.Color);
            }).ToList();

        var slotDtos = new List<AbilitySlotDto>();
        foreach (string slot in new[] { "q", "w", "e" })
        {
            if (!player.Combat.SlotAbilities.TryGetValue(slot, out var aid)) continue;
            if (!_catalog.Abilities.TryGetValue(aid, out var def)) continue;
            float rem = 0f;
            if (player.Combat.AbilityReadyTick.TryGetValue(aid, out var readyTick) && readyTick > _tick)
            {
                rem = MathF.Round((readyTick - _tick) / (float)TickRateHz, 1);
            }
            slotDtos.Add(new AbilitySlotDto(slot.ToUpperInvariant(), def.Id, def.Name, rem, def.CooldownSec, def.Color));
        }

        float[]? goal = player.Combat.HasMoveGoal
            ? [MathF.Round(player.Combat.MoveGoalX, 2), MathF.Round(player.Combat.MoveGoalY, 2)]
            : null;

        _gateway.SendTo(player.Id, Opcode.CombatStateSync, _tick,
            new CombatStateSyncPayload(
                projDtos, telDtos, slotDtos, player.Combat.AutoTargetId, player.Stats.AttackRange, goal,
                MathF.Round(player.Stats.Anima, 1), player.Stats.PassiveOverdriveOn,
                player.Body.ArchetypeId == "dragon" ? 14f : 8f, MathF.Round(_wildernessAnimaPool, 0)));
    }

    private void HandleRtsCommand(Entity player, JsonElement data)
    {
        var req = data.Deserialize<RtsCommandPayload>();
        if (req is null || req.UnitIds.Count == 0) return;

        var ownedUnits = new List<Entity>();
        foreach (ulong uid in req.UnitIds)
        {
            if (_entities.TryGetValue(uid, out var u) && u.Follower is not null && u.Identity.OwnerEntityId == player.Id && u.Stats.Hp > 0)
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
                    // Spread squad slightly in a clean ring formation around clicked destination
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
        }

        SendFollowerTelemetry(player);
    }

    private void SummonFollowerFor(Entity owner, string archetypeId)
    {
        if (!_catalog.Archetypes.ContainsKey(archetypeId))
        {
            archetypeId = "slime";
        }

        int ownedCount = _entities.Values.Count(e => e.Identity.OwnerEntityId == owner.Id);
        if (ownedCount >= 6)
        {
            _tickEvents.Add(new WorldEventDto(
                "notice", "follower_cap", owner.Id,
                [owner.Transform.X, owner.Transform.Y, owner.Transform.Z],
                "Max 6 followers active in vertical slice."));
            return;
        }

        // Anima-seeded follower creation + scaling Creation Tax -> Wilderness Anima Pool!
        const float seedAnima = 80f;
        float taxRate = 0.10f + 0.02f * ownedCount;
        float taxAnima = MathF.Ceiling(seedAnima * taxRate);
        float totalCost = seedAnima + taxAnima;

        if (owner.Stats.Anima < totalCost)
        {
            _tickEvents.Add(new WorldEventDto(
                "notice", "no_anima", owner.Id,
                [owner.Transform.X, owner.Transform.Y, owner.Transform.Z],
                $"Need {(int)totalCost} Anima to bind follower ({(int)seedAnima} seed + {(int)taxAnima} tax). Hunt wild goblins!"));
            return;
        }

        owner.Stats.Anima -= totalCost;
        _wildernessAnimaPool += taxAnima;

        ulong fid = _gateway.AllocateEntityId();
        float fx = Math.Clamp(owner.Transform.X + 1.4f, 1.5f, Chunk32.Size - 1.5f);
        float fy = Math.Clamp(owner.Transform.Y + 0.6f, 1.5f, Chunk32.Size - 1.5f);

        var follower = SpawnEntity(
            fid,
            displayName: $"Thrall-{archetypeId[..Math.Min(3, archetypeId.Length)].ToUpperInvariant()}-{ownedCount + 1}",
            archetypeId: archetypeId,
            brain: BrainKind.LuaFollower,
            factionId: owner.Identity.FactionId,
            x: fx,
            y: fy,
            z: 1.0f);

        follower.Identity.OwnerEntityId = owner.Id;
        follower.Stats.Anima = seedAnima;
        follower.Follower = new FollowerComponent
        {
            HomeX = owner.Transform.X,
            HomeY = owner.Transform.Y,
            Tier = ScriptTier.Tactical,
            EnableBuildModule = true,
            EnablePathfinding = false
        };

        _followerScheduler.UploadScript(
            follower,
            FollowerComponent.DefaultStarterScript,
            blockGraphJson: null,
            ScriptTier.Tactical,
            enablePathfinding: false,
            enableBuildModule: true,
            out _);

        _followerScheduler.RecalculateOwnerBudgets(_entities);
        follower.AppearanceDirty = true;
        SendFollowerTelemetry(owner);
        SendCombatState(owner);

        _tickEvents.Add(new WorldEventDto(
            "transform", "summon_follower", owner.Id,
            [fx, fy, 1f],
            $"Bound {follower.Identity.DisplayName} (-{(int)totalCost} Anima; {(int)taxAnima} taxed to wild mobs)!"));
    }

    private void HandleUploadScript(Entity player, JsonElement data)
    {
        var req = data.Deserialize<UploadScriptPayload>();
        if (req is null) return;

        if (!_entities.TryGetValue(req.FollowerId, out var follower) ||
            follower.Follower is null ||
            follower.Identity.OwnerEntityId != player.Id)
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
            .Where(e => e.Follower is not null && e.Identity.OwnerEntityId == owner.Id)
            .Select(e =>
            {
                var fc = e.Follower!;
                return new FollowerTelemetryItemDto(
                    Id: e.Id,
                    Name: e.Identity.DisplayName,
                    Archetype: e.Body.ArchetypeId,
                    Status: fc.StatusLabel,
                    Tier: (int)fc.Tier,
                    EnablePathfinding: fc.EnablePathfinding,
                    EnableBuild: fc.EnableBuildModule,
                    BandwidthCost: fc.BandwidthCost,
                    InstrUsed: fc.LastInstructionsUsed,
                    InstrBudget: fc.InstructionBudget,
                    Wood: fc.WoodCarried,
                    Anima: (int)MathF.Floor(e.Stats.Anima),
                    Deaths: fc.DeathCount,
                    PassiveOn: e.Stats.PassiveOverdriveOn,
                    LastError: fc.LastError,
                    LuaSource: fc.LuaSource,
                    BlockGraphJson: fc.BlockGraphJson,
                    Logs: [.. fc.RecentLogs]);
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
                IsPointVisibleToPlayer(i.X, i.Y, visionSources))
            .Select(i => new WorldItemDto(
                i.Id, i.ItemKey, MathF.Round(i.X, 2), MathF.Round(i.Y, 2), i.Z,
                (int)MathF.Round(i.AnimaAmount), i.SourceName))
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
        SightRange: entity.Stats.SightRange,
        Anima: MathF.Round(entity.Stats.Anima, 0),
        PassiveOn: entity.Stats.PassiveOverdriveOn
    );
}
