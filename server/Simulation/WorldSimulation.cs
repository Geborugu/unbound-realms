using System.Text.Json;
using SandboxMmo.Server.Data;
using SandboxMmo.Server.Net;
using SandboxMmo.Server.Simulation.Ai;
using SandboxMmo.Server.Simulation.Ecs;
using SandboxMmo.Server.Simulation.Scripting;
using SandboxMmo.Server.Simulation.Spatial;

namespace SandboxMmo.Server.Simulation;

public sealed class WorldSimulation
{
    public const int TickRateHz = 20;
    public const float FixedDeltaSeconds = 1f / TickRateHz;

    private static readonly string[] GoblinNames = ["Grub", "Snaggle", "Krik", "Vex", "Runt"];

    private readonly GameDataCatalog _catalog;
    private readonly WebSocketGateway _gateway;
    private readonly TransformationService _transformService;
    private readonly GoblinAiSystem _goblinAi;
    private readonly FollowerScheduler _followerScheduler;
    private readonly Chunk32 _chunk;
    private readonly Dictionary<ulong, Entity> _entities = new();
    private readonly Dictionary<(int X, int Y), int> _tileHp = new();
    private readonly List<WorldItem> _worldItems = new();

    private readonly List<TileChange> _tickTileChanges = new();
    private readonly List<WorldEventDto> _tickEvents = new();
    private readonly List<ulong> _tickDeadEntities = new();
    private bool _itemsDirty;
    private uint _tick;
    private ulong _nextItemId = 50000;

    public uint CurrentTick => _tick;
    public int EntityCount => _entities.Count;
    public IReadOnlyDictionary<ulong, Entity> Entities => _entities;
    public IReadOnlyList<WorldItem> WorldItems => _worldItems;

    public WorldSimulation(GameDataCatalog catalog, WebSocketGateway gateway)
    {
        _catalog = catalog;
        _gateway = gateway;
        _transformService = new TransformationService(catalog);
        _goblinAi = new GoblinAiSystem(catalog);
        _followerScheduler = new FollowerScheduler(catalog);
        _chunk = Chunk32.CreateStarterEmptyChunk();

        SpawnGoblinPack();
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
        ProcessDeathsAndPickups();
        FlushNetworkDeltas();
    }

    public void SpawnGoblinPack()
    {
        // Only respawn missing slots up to 5 active goblins
        int existingGoblins = _entities.Values.Count(e => e.Identity.Brain == BrainKind.UtilityAi);
        int toSpawn = Math.Max(0, 5 - existingGoblins);
        if (toSpawn == 0) return;

        (float X, float Y)[] campSpawns =
        [
            (5.5f, 8.5f), (7.5f, 8.5f), (8.2f, 6.5f), (6.5f, 9.5f), (9.0f, 7.8f)
        ];

        for (int i = 0; i < toSpawn; i++)
        {
            int idx = (existingGoblins + i) % GoblinNames.Length;
            ulong id = _gateway.AllocateEntityId();
            var (sx, sy) = campSpawns[idx];

            var goblin = SpawnEntity(
                id,
                displayName: GoblinNames[idx],
                archetypeId: "goblin",
                brain: BrainKind.UtilityAi,
                factionId: GoblinAiSystem.GoblinFactionId,
                x: sx,
                y: sy,
                z: 1.0f);

            var mem = new MemoryComponent
            {
                HomeX = 6,
                HomeY = 7,
                DefaultStrangerTrust = -25,
                GoalX = sx,
                GoalY = sy
            };

            // Seed authentic tribal memories so Memory Shards carry real camp & resource intel
            mem.RecordEpisode(MemoryVerb.SawStructure, 0, 6, 7, 1, _tick, importance: 190, contextTag: 105, confidence: 1000);
            mem.RecordEpisode(MemoryVerb.FoundResource, 0, 4, 4, 1, _tick, importance: 145, contextTag: 101, confidence: 950);
            mem.RecordEpisode(MemoryVerb.FoundResource, 0, 7, 5, 1, _tick, importance: 155, contextTag: 102, confidence: 950);
            goblin.Memory = mem;

            if (_tick > 0)
            {
                _gateway.Broadcast(Opcode.EntitySpawn, _tick, BuildEntitySpawn(goblin));
                goblin.AppearanceDirty = false;
                MarkBaselineSent(goblin);
            }
        }
    }

    private void ProcessConnections()
    {
        while (_gateway.TryDequeueLeft(out ulong leftId))
        {
            if (_entities.Remove(leftId))
            {
                _gateway.Broadcast(Opcode.EntityDespawn, _tick, new EntityDespawnPayload(leftId, "disconnected"));
            }

            // Dismiss followers owned by disconnected session during local MVP dev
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
                x: 16.5f,
                y: 16.5f,
                z: 1.0f);

            _gateway.SendTo(joinedId, Opcode.Welcome, _tick,
                new WelcomePayload(joinedId, TickRateHz, Chunk32.Size));
            _gateway.SendTo(joinedId, Opcode.ChunkSnapshot, _tick, BuildChunkSnapshot(_chunk));

            foreach (var existing in _entities.Values)
            {
                if (existing.Id == joinedId) continue;
                _gateway.SendTo(joinedId, Opcode.EntitySpawn, _tick, BuildEntitySpawn(existing));
            }

            _gateway.SendTo(joinedId, Opcode.WorldItemSync, _tick, BuildWorldItemsPayload());

            _gateway.Broadcast(Opcode.EntitySpawn, _tick, BuildEntitySpawn(player));
            player.AppearanceDirty = false;
            MarkBaselineSent(player);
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

            if (msg.Op != Opcode.PlayerInput) continue;

            var input = msg.Data.Deserialize<PlayerInputPayload>();
            if (input is null) continue;

            entity.Input.MoveX = Math.Clamp(input.Dx, -1f, 1f);
            entity.Input.MoveY = Math.Clamp(input.Dy, -1f, 1f);
            entity.Input.MoveZ = Math.Clamp(input.Dz, -1f, 1f);
            if (float.IsFinite(input.Yaw))
            {
                entity.Input.AimYaw = input.Yaw;
            }

            if (!string.IsNullOrWhiteSpace(input.Action))
            {
                entity.Input.PendingAction = input.Action;
                entity.Input.PendingActionArg = input.Arg;
                entity.Input.TargetTileX = input.TileX;
                entity.Input.TargetTileY = input.TileY;
                entity.Input.TargetWorldX = input.WorldX;
                entity.Input.TargetWorldY = input.WorldY;
            }
        }
    }

    private void SimulateEntities()
    {
        var snapshot = _entities.Values.ToList();
        foreach (var entity in snapshot)
        {
            if (entity.Stats.Hp <= 0) continue;

            if (entity.Identity.Brain == BrainKind.UtilityAi)
            {
                int itemsBefore = _worldItems.Count;
                _goblinAi.UpdateGoblin(
                    entity,
                    _tick,
                    _chunk,
                    _entities,
                    _worldItems,
                    _tickTileChanges,
                    _tickEvents,
                    ExecuteMeleeAttack,
                    ExecuteWallAttack);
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
                    _entities,
                    _tickTileChanges,
                    _tickEvents,
                    ExecuteMeleeAttack);
            }
            else
            {
                HandlePendingAction(entity);
            }

            SimulateMovement(entity);
        }
    }

    private void HandlePendingAction(Entity entity)
    {
        string? action = entity.Input.PendingAction;
        if (string.IsNullOrEmpty(action)) return;

        string? arg = entity.Input.PendingActionArg;
        int tx = entity.Input.TargetTileX;
        int ty = entity.Input.TargetTileY;
        float wx = entity.Input.TargetWorldX;
        float wy = entity.Input.TargetWorldY;
        entity.Input.PendingAction = null;
        entity.Input.PendingActionArg = null;

        switch (action)
        {
            case "morph" when !string.IsNullOrWhiteSpace(arg):
            {
                if (_transformService.TryTransform(entity, arg, _chunk, _tickTileChanges, out var failReason))
                {
                    _tickEvents.Add(new WorldEventDto(
                        "transform", entity.Body.ArchetypeId, entity.Id,
                        [entity.Transform.X, entity.Transform.Y, entity.Transform.Z],
                        $"Morphed into {entity.Body.ArchetypeId}"));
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
                if ((entity.Body.Movement & MovementModes.Fly) != 0)
                {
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
                break;
            }

            case "primary_click":
            {
                // If clicking near an enemy/creature in attack reach -> attack it; otherwise break tile
                var target = FindAttackTargetNear(entity, wx, wy);
                if (target is not null)
                {
                    if (_tick >= entity.NextAttackAllowedTick)
                    {
                        ExecuteMeleeAttack(entity, target);
                        entity.NextAttackAllowedTick = _tick + 10; // 0.5s player attack cooldown
                    }
                }
                else
                {
                    TryBreakTile(entity, tx, ty);
                }
                break;
            }

            case "attack":
            {
                var target = FindAttackTargetNear(entity, wx, wy);
                if (target is not null && _tick >= entity.NextAttackAllowedTick)
                {
                    ExecuteMeleeAttack(entity, target);
                    entity.NextAttackAllowedTick = _tick + 10;
                }
                break;
            }

            case "drop_meat":
            {
                float dropX = Math.Clamp(entity.Transform.X + MathF.Cos(entity.Transform.YawRad) * 1.1f, 1f, Chunk32.Size - 1f);
                float dropY = Math.Clamp(entity.Transform.Y + MathF.Sin(entity.Transform.YawRad) * 1.1f, 1f, Chunk32.Size - 1f);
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
                if (!IsInTileRange(entity, tx, ty, 3.8f)) break;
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

    private Entity? FindAttackTargetNear(Entity attacker, float cursorX, float cursorY)
    {
        float maxReach = attacker.Body.ArchetypeId == "dragon" ? 4.5f : 2.8f;
        Entity? best = null;
        float bestCursorDistSq = 2.2f * 2.2f;

        foreach (var candidate in _entities.Values)
        {
            if (candidate.Id == attacker.Id || candidate.Stats.Hp <= 0) continue;

            float dAttackerSq = DistSq(attacker.Transform.X, attacker.Transform.Y, candidate.Transform.X, candidate.Transform.Y);
            float reach = maxReach + attacker.Transform.Radius + candidate.Transform.Radius;
            if (dAttackerSq > reach * reach) continue;

            float dCursorSq = DistSq(cursorX, cursorY, candidate.Transform.X, candidate.Transform.Y);
            if (dCursorSq < bestCursorDistSq)
            {
                bestCursorDistSq = dCursorSq;
                best = candidate;
            }
        }

        return best;
    }

    private void ExecuteMeleeAttack(Entity attacker, Entity victim)
    {
        float rawDmg = attacker.Stats.AttackPower;
        float mitigated = MathF.Max(2f, rawDmg - victim.Stats.Armor * 0.25f);
        victim.Stats.Hp = MathF.Max(0f, victim.Stats.Hp - mitigated);

        string vfxKey = attacker.Body.ArchetypeId == "dragon" ? "fire_breath" : "attack_slash";
        _tickEvents.Add(new WorldEventDto(
            "attack_hit", vfxKey, attacker.Id,
            [victim.Transform.X, victim.Transform.Y, victim.Transform.Z]));

        // Update victim's memory if autonomous AI
        if (victim.Memory is { } mem)
        {
            bool attackerIsDragon = attacker.Body.ArchetypeId == "dragon";
            mem.RecordSocialEvent(
                attacker.Id,
                trustDelta: -35,
                fearDelta: attackerIsDragon ? 80 : 45,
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

            mem.LastDamagedTick = _tick;
            mem.LastAttackerId = attacker.Id;
            mem.HasUrgentGossip = true;

            // Nearby kin witnessing the attack react socially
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
        if (victim.Identity.Brain == BrainKind.PlayerControlled)
        {
            // Players respawn at center clearing with full HP
            victim.Stats.Hp = victim.Stats.MaxHp;
            victim.Transform.X = 16.5f;
            victim.Transform.Y = 16.5f;
            victim.Transform.Z = 1.0f;
            _tickEvents.Add(new WorldEventDto(
                "notice", "player_respawn", victim.Id,
                [16.5f, 16.5f, 1f],
                $"Defeated by {killer.Identity.DisplayName} — respawned at clearing"));
            return;
        }

        _tickDeadEntities.Add(victim.Id);

        // Nearby tribe members suffer severe KinKilledBy trauma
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

        // Drop authentic Memory Shard containing the slain mob's real observed intel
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
                    $"{victim.Identity.DisplayName} dropped a Memory Shard!"));
            }
        }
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
                _gateway.Broadcast(Opcode.EntityDespawn, _tick, new EntityDespawnPayload(deadId, "died"));
            }
        }

        // Players automatically pick up Memory Shards when walking over them
        for (int i = _worldItems.Count - 1; i >= 0; i--)
        {
            var item = _worldItems[i];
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
        if (!IsInTileRange(entity, tx, ty, 3.8f)) return;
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
        float speed = entity.Stats.MoveSpeed;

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

        float vx = ix * speed;
        float vy = iy * speed;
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
        entity.Appearance.ActionState = isFlying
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

    private void FlushNetworkDeltas()
    {
        if (_tickTileChanges.Count > 0)
        {
            var dtos = _tickTileChanges
                .Select(c => new TileDeltaDto(c.X, c.Y, c.Z, c.TileId))
                .ToList();
            _gateway.Broadcast(Opcode.TileDeltaBatch, _tick, new TileDeltaBatchPayload(dtos));
        }

        if (_itemsDirty)
        {
            _gateway.Broadcast(Opcode.WorldItemSync, _tick, BuildWorldItemsPayload());
            _itemsDirty = false;
        }

        var deltas = new List<EntityDeltaDto>();
        foreach (var entity in _entities.Values)
        {
            if (entity.AppearanceDirty)
            {
                _gateway.Broadcast(Opcode.EntitySpawn, _tick, BuildEntitySpawn(entity));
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
            bool stateChanged = entity.Appearance.ActionState != entity.LastSentState;
            string currentGoal = entity.Memory?.CurrentGoal
                ?? (entity.Follower is not null ? $"lua:{entity.Follower.StatusLabel.ToLowerInvariant()}" : string.Empty);
            bool goalChanged = currentGoal != entity.LastSentAiGoal;

            if (posChanged || yawChanged || hpChanged || stateChanged || goalChanged)
            {
                deltas.Add(new EntityDeltaDto(
                    Id: entity.Id,
                    X: posChanged ? MathF.Round(entity.Transform.X, 3) : null,
                    Y: posChanged ? MathF.Round(entity.Transform.Y, 3) : null,
                    Z: posChanged ? MathF.Round(entity.Transform.Z, 3) : null,
                    Yaw: yawChanged ? MathF.Round(entity.Transform.YawRad, 3) : null,
                    Hp: hpChanged ? MathF.Round(entity.Stats.Hp, 1) : null,
                    State: stateChanged ? entity.Appearance.ActionState : null,
                    AiGoal: goalChanged ? currentGoal : null
                ));
                MarkBaselineSent(entity);
            }
        }

        if (deltas.Count > 0)
        {
            _gateway.Broadcast(Opcode.EntityDeltaBatch, _tick, new EntityDeltaBatchPayload(deltas));
        }

        if (_tickEvents.Count > 0)
        {
            _gateway.Broadcast(Opcode.WorldEventBatch, _tick, new WorldEventBatchPayload([.. _tickEvents]));
        }

        // 2 Hz per-player AI mind inspector snapshot (shows each goblin's Trust/Fear toward this player)
        if (_tick % 10 == 0)
        {
            var goblins = _entities.Values.Where(e => e.Memory is not null).ToList();
            foreach (var player in _entities.Values)
            {
                if (player.Identity.Brain != BrainKind.PlayerControlled) continue;
                var summaries = goblins.Select(g => new AiMindSummaryDto(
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
    }

    private void SummonFollowerFor(Entity owner, string archetypeId)
    {
        if (!_catalog.Archetypes.ContainsKey(archetypeId))
        {
            archetypeId = "slime";
        }

        int ownedCount = _entities.Values.Count(e => e.Identity.OwnerEntityId == owner.Id);
        if (ownedCount >= 4)
        {
            _tickEvents.Add(new WorldEventDto(
                "notice", "follower_cap", owner.Id,
                [owner.Transform.X, owner.Transform.Y, owner.Transform.Z],
                "Max 4 followers active in vertical slice."));
            return;
        }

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
            ScriptTier.Tactical,
            enablePathfinding: false,
            enableBuildModule: true,
            out _);

        _followerScheduler.RecalculateOwnerBudgets(_entities);
        _gateway.Broadcast(Opcode.EntitySpawn, _tick, BuildEntitySpawn(follower));
        follower.AppearanceDirty = false;
        MarkBaselineSent(follower);
        SendFollowerTelemetry(owner);

        _tickEvents.Add(new WorldEventDto(
            "transform", "summon_follower", owner.Id,
            [fx, fy, 1f],
            $"Bound {follower.Identity.DisplayName} ({follower.Follower.BandwidthCost} BW) — press [L] to edit Lua!"));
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
                    LastError: fc.LastError,
                    LuaSource: fc.LuaSource,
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

    private WorldItemSyncPayload BuildWorldItemsPayload() =>
        new(_worldItems.Select(i => new WorldItemDto(i.Id, i.ItemKey, MathF.Round(i.X, 2), MathF.Round(i.Y, 2), i.Z)).ToList());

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

    private static void MarkBaselineSent(Entity entity)
    {
        entity.LastSentX = entity.Transform.X;
        entity.LastSentY = entity.Transform.Y;
        entity.LastSentZ = entity.Transform.Z;
        entity.LastSentYaw = entity.Transform.YawRad;
        entity.LastSentHp = entity.Stats.Hp;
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
            ?? (entity.Follower is not null ? $"lua:{entity.Follower.StatusLabel.ToLowerInvariant()}" : null)
    );
}
