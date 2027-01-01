using SandboxMmo.Server.Data;
using SandboxMmo.Server.Net;
using SandboxMmo.Server.Simulation.Combat;
using SandboxMmo.Server.Simulation.Ecs;
using SandboxMmo.Server.Simulation.Spatial;

namespace SandboxMmo.Server.Simulation.Scripting;

public sealed class FollowerScheduler
{
    private readonly GameDataCatalog _catalog;

    public FollowerScheduler(GameDataCatalog catalog)
    {
        _catalog = catalog;
    }

    public static int CalculateBandwidthCost(Entity follower, FollowerComponent fc)
    {
        int baseArchetypeCost = follower.Body.ArchetypeId.ToLowerInvariant() switch
        {
            "slime"  => 8,
            "goblin" => 14,
            "human"  => 20,
            "dragon" => 65,
            _        => 12
        };

        float traitMult = 1f + 0.15f * follower.Body.ActiveTraits.Count;
        int bodyCost = (int)MathF.Ceiling(baseArchetypeCost * traitMult);

        int cpuTierCost = fc.Tier switch
        {
            ScriptTier.Reflex    => 5,
            ScriptTier.Tactical  => 15,
            ScriptTier.Commander => 35,
            _                    => 5
        };

        int moduleCost = (fc.EnablePathfinding ? 12 : 0) + (fc.EnableBuildModule ? 8 : 0);
        return bodyCost + cpuTierCost + moduleCost;
    }

    public void RecalculateOwnerBudgets(IReadOnlyDictionary<ulong, Entity> entities)
    {
        foreach (var ent in entities.Values)
        {
            ent.Stats.PowerBudgetUsed = 0;
        }

        foreach (var ent in entities.Values)
        {
            if (ent.Follower is null || ent.Identity.OwnerEntityId is not ulong ownerId) continue;
            ent.Follower.BandwidthCost = CalculateBandwidthCost(ent, ent.Follower);
            if (entities.TryGetValue(ownerId, out var owner))
            {
                owner.Stats.PowerBudgetUsed += ent.Follower.BandwidthCost;
            }
        }

        foreach (var ent in entities.Values)
        {
            if (ent.Follower is null || ent.Identity.OwnerEntityId is not ulong ownerId) continue;
            bool ownerExists = entities.TryGetValue(ownerId, out var owner);
            ent.Follower.IsThrottled = !ownerExists || owner!.Stats.PowerBudgetUsed > owner.Stats.PowerBudgetMax;
        }
    }

    public bool UploadScript(
        Entity follower,
        string luaSource,
        ScriptTier tier,
        bool enablePathfinding,
        bool enableBuildModule,
        out string? error)
    {
        var fc = follower.Follower!;
        fc.Tier = tier;
        fc.EnablePathfinding = enablePathfinding;
        fc.EnableBuildModule = enableBuildModule;
        fc.LuaSource = luaSource;

        if (!fc.Vm.Compile(luaSource, out error))
        {
            fc.IsFaulted = true;
            fc.LastError = error;
            fc.AddLog($"[COMPILE ERR] {error}");
            return false;
        }

        fc.IsFaulted = false;
        fc.ConsecutiveFaults = 0;
        fc.LastError = null;
        fc.ActiveIntent.Clear();
        fc.AddLog($"Compiled OK (Tier {tier}, {fc.InstructionBudget}i)");
        return true;
    }

    public void UpdateFollower(
        Entity follower,
        uint tick,
        Chunk32 chunk,
        IReadOnlyDictionary<ulong, Entity> allEntities,
        IReadOnlyList<ActiveTelegraph> activeTelegraphs,
        List<TileChange> tickTileChanges,
        List<WorldEventDto> tickEvents,
        Action<Entity, Entity> executeAutoAttack,
        Action<Entity, string, float, float> executeCastAbility)
    {
        var fc = follower.Follower;
        if (fc is null) return;

        if (fc.IsFaulted)
        {
            follower.Input.MoveX = 0;
            follower.Input.MoveY = 0;
            return;
        }

        // Dynamic throttling: over-budget or offline owner halves clock rate
        int stride = fc.BaseTickStride * (fc.IsThrottled ? 2 : 1);
        bool runScriptThisTick = (follower.Id % (ulong)stride) == (tick % (ulong)stride);

        if (runScriptThisTick)
        {
            fc.ActiveIntent.Clear();
            var bridge = new HostBridge(follower, fc, chunk, allEntities, activeTelegraphs, _catalog, tick);
            var result = fc.Vm.ExecuteTick(bridge, fc.InstructionBudget);
            fc.LastInstructionsUsed = result.InstructionsUsed;

            if (!result.Success)
            {
                fc.ConsecutiveFaults++;
                fc.LastError = result.Error;
                fc.AddLog($"[FAULT {fc.ConsecutiveFaults}/3] {result.Error}");
                if (fc.ConsecutiveFaults >= 3)
                {
                    fc.IsFaulted = true;
                    fc.ActiveIntent.Clear();
                    tickEvents.Add(new WorldEventDto(
                        "notice", "script_faulted", follower.Identity.OwnerEntityId ?? follower.Id,
                        [follower.Transform.X, follower.Transform.Y, follower.Transform.Z],
                        $"{follower.Identity.DisplayName} HALTED: {result.Error}"));
                }
            }
            else
            {
                fc.ConsecutiveFaults = 0;
                fc.LastError = null;
            }
        }

        // Authoritative Command-Buffer execution at 20 Hz
        ExecuteIntent(follower, fc, tick, chunk, allEntities, tickTileChanges, tickEvents, executeAutoAttack, executeCastAbility);
    }

    private void ExecuteIntent(
        Entity follower,
        FollowerComponent fc,
        uint tick,
        Chunk32 chunk,
        IReadOnlyDictionary<ulong, Entity> allEntities,
        List<TileChange> tickTileChanges,
        List<WorldEventDto> tickEvents,
        Action<Entity, Entity> executeAutoAttack,
        Action<Entity, string, float, float> executeCastAbility)
    {
        ref var intent = ref fc.ActiveIntent;

        // 1. Movement steering
        if (intent.HasMoveVec)
        {
            follower.Input.MoveX = Math.Clamp(intent.MoveX, -1f, 1f);
            follower.Input.MoveY = Math.Clamp(intent.MoveY, -1f, 1f);
            if (MathF.Abs(intent.MoveX) + MathF.Abs(intent.MoveY) > 0.01f)
            {
                follower.Input.AimYaw = MathF.Atan2(intent.MoveY, intent.MoveX);
            }
        }
        else if (intent.HasMoveTo)
        {
            float dx = intent.MoveToX - follower.Transform.X;
            float dy = intent.MoveToY - follower.Transform.Y;
            float dist = MathF.Sqrt(dx * dx + dy * dy);
            if (dist > 0.25f)
            {
                follower.Input.MoveX = dx / dist;
                follower.Input.MoveY = dy / dist;
                follower.Input.AimYaw = MathF.Atan2(dy, dx);
            }
            else
            {
                follower.Input.MoveX = 0;
                follower.Input.MoveY = 0;
            }
        }
        else
        {
            follower.Input.MoveX = 0;
            follower.Input.MoveY = 0;
        }

        // 2. Say / telemetry emote (throttled to 1 per 2s)
        if (!string.IsNullOrEmpty(intent.SayMessage) && tick >= fc.LastSayTick + 40)
        {
            fc.LastSayTick = tick;
            fc.AddLog($"say: {intent.SayMessage}");
            tickEvents.Add(new WorldEventDto(
                "emote", intent.SayMessage, follower.Id,
                [follower.Transform.X, follower.Transform.Y, follower.Transform.Z]));
            intent.SayMessage = null;
        }

        // 3. Authoritative Primary Action
        switch (intent.PrimaryAction)
        {
            case "attack":
            {
                if (allEntities.TryGetValue(intent.TargetEntityId, out var target) && target.Stats.Hp > 0)
                {
                    float dx = target.Transform.X - follower.Transform.X;
                    float dy = target.Transform.Y - follower.Transform.Y;
                    float reach = follower.Stats.AttackRange + target.Transform.Radius;
                    if (dx * dx + dy * dy <= reach * reach && tick >= follower.Combat.NextAutoAllowedTick)
                    {
                        follower.Input.AimYaw = MathF.Atan2(dy, dx);
                        executeAutoAttack(follower, target);
                    }
                }
                break;
            }

            case "cast":
            {
                if (!string.IsNullOrEmpty(intent.CastSlot))
                {
                    executeCastAbility(follower, intent.CastSlot, intent.CastTargetX, intent.CastTargetY);
                }
                break;
            }

            case "harvest":
            {
                if (!fc.EnableBuildModule) break;
                int tx = intent.TargetTileX;
                int ty = intent.TargetTileY;
                if (!chunk.InBounds(tx, ty)) break;
                float dx = (tx + 0.5f) - follower.Transform.X;
                float dy = (ty + 0.5f) - follower.Transform.Y;
                if (dx * dx + dy * dy <= 2.4f * 2.4f && tick >= fc.LastHarvestTick + 25)
                {
                    ushort tid = chunk.GetTile(tx, ty, 1);
                    if (_catalog.HasTileTag(tid, "resource"))
                    {
                        fc.LastHarvestTick = tick;
                        fc.WoodCarried = Math.Min(10, fc.WoodCarried + 1);
                        fc.AddLog($"Harvested wood ({fc.WoodCarried})");
                        tickEvents.Add(new WorldEventDto("tile_harvest", "wood", follower.Id, [tx + 0.5f, ty + 0.5f, 1f]));
                    }
                }
                break;
            }

            case "build":
            {
                if (!fc.EnableBuildModule) break;
                if (fc.WoodCarried < 2) break;
                int tx = intent.TargetTileX;
                int ty = intent.TargetTileY;
                if (!chunk.InBounds(tx, ty)) break;
                if (chunk.GetTile(tx, ty, 1) != 0 || chunk.GetTile(tx, ty, 0) == 2) break;

                float dx = (tx + 0.5f) - follower.Transform.X;
                float dy = (ty + 0.5f) - follower.Transform.Y;
                if (dx * dx + dy * dy <= 2.6f * 2.6f && dx * dx + dy * dy >= 0.7f * 0.7f)
                {
                    ushort tileId = intent.BuildTileId == 104 ? (ushort)104 : (ushort)104;
                    if (chunk.SetTile(tx, ty, 1, tileId))
                    {
                        fc.WoodCarried -= 2;
                        tickTileChanges.Add(new TileChange(tx, ty, 1, tileId));
                        fc.AddLog($"Built wood_wall at ({tx},{ty})");
                        tickEvents.Add(new WorldEventDto(
                            "tile_build", "wood_wall", follower.Id, [tx + 0.5f, ty + 0.5f, 1f]));
                    }
                }
                break;
            }
        }
    }

    private sealed class HostBridge : IScriptHostBridge
    {
        private readonly Entity _follower;
        private readonly FollowerComponent _fc;
        private readonly Chunk32 _chunk;
        private readonly IReadOnlyDictionary<ulong, Entity> _entities;
        private readonly IReadOnlyList<ActiveTelegraph> _telegraphs;
        private readonly GameDataCatalog _catalog;
        private readonly uint _tick;

        public int VirtualInstructionsCharged { get; private set; }

        public HostBridge(
            Entity follower,
            FollowerComponent fc,
            Chunk32 chunk,
            IReadOnlyDictionary<ulong, Entity> entities,
            IReadOnlyList<ActiveTelegraph> telegraphs,
            GameDataCatalog catalog,
            uint tick)
        {
            _follower = follower;
            _fc = fc;
            _chunk = chunk;
            _entities = entities;
            _telegraphs = telegraphs;
            _catalog = catalog;
            _tick = tick;
        }

        public void ChargeVirtualInstructions(int amount) => VirtualInstructionsCharged += amount;

        public (ulong Id, float X, float Y, float Z, float Hp, float MaxHp, int Wood, bool AttackReady, float AttackRange) GetSelf() =>
            (_follower.Id, _follower.Transform.X, _follower.Transform.Y, _follower.Transform.Z,
             _follower.Stats.Hp, _follower.Stats.MaxHp, _fc.WoodCarried,
             _tick >= _follower.Combat.NextAutoAllowedTick, _follower.Stats.AttackRange);

        public (float X, float Y, float Z) GetHome() => (_fc.HomeX, _fc.HomeY, 1.0f);

        public (ulong Id, float X, float Y, float Z, bool Online)? GetOwner()
        {
            if (_follower.Identity.OwnerEntityId is not ulong ownerId) return null;
            if (!_entities.TryGetValue(ownerId, out var owner)) return null;
            return (owner.Id, owner.Transform.X, owner.Transform.Y, owner.Transform.Z, true);
        }

        public List<ScannedEntityInfo> ScanEntities(float radius, string? relationFilter)
        {
            var results = new List<ScannedEntityInfo>();
            float rSq = radius * radius;
            foreach (var other in _entities.Values)
            {
                if (other.Id == _follower.Id || other.Stats.Hp <= 0) continue;
                float dx = other.Transform.X - _follower.Transform.X;
                float dy = other.Transform.Y - _follower.Transform.Y;
                float dSq = dx * dx + dy * dy;
                if (dSq > rSq) continue;

                string rel = other.Identity.FactionId == _follower.Identity.FactionId
                    ? "ally"
                    : other.Memory is not null && _follower.Identity.OwnerEntityId is ulong oid &&
                      other.Memory.GetEffectiveTrust(oid, _tick) >= 25f
                        ? "neutral"
                        : "hostile";

                if (!string.IsNullOrEmpty(relationFilter) &&
                    !rel.Equals(relationFilter, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                results.Add(new ScannedEntityInfo(
                    other.Id,
                    other.Transform.X,
                    other.Transform.Y,
                    other.Transform.Z,
                    MathF.Sqrt(dSq),
                    rel,
                    other.Body.ArchetypeId,
                    other.Stats.Hp,
                    other.Stats.MaxHp));
            }

            results.Sort((a, b) => a.Dist.CompareTo(b.Dist));
            if (results.Count > 16) results.RemoveRange(16, results.Count - 16);
            return results;
        }

        public List<ScannedTileInfo> ScanTiles(float radius, string? tileTag)
        {
            var results = new List<ScannedTileInfo>();
            int r = (int)MathF.Ceiling(radius);
            int cx = (int)MathF.Floor(_follower.Transform.X);
            int cy = (int)MathF.Floor(_follower.Transform.Y);
            int minX = Math.Max(0, cx - r);
            int maxX = Math.Min(Chunk32.Size - 1, cx + r);
            int minY = Math.Max(0, cy - r);
            int maxY = Math.Min(Chunk32.Size - 1, cy + r);

            for (int ty = minY; ty <= maxY; ty++)
            {
                for (int tx = minX; tx <= maxX; tx++)
                {
                    ushort tid = _chunk.GetTile(tx, ty, 1);
                    if (tid == 0) continue;
                    if (!string.IsNullOrEmpty(tileTag) && !_catalog.HasTileTag(tid, tileTag)) continue;
                    float dx = (tx + 0.5f) - _follower.Transform.X;
                    float dy = (ty + 0.5f) - _follower.Transform.Y;
                    float dist = MathF.Sqrt(dx * dx + dy * dy);
                    if (dist > radius) continue;
                    string key = _catalog.Tiles.TryGetValue(tid, out var def) ? def.Key : "unknown";
                    results.Add(new ScannedTileInfo(tx, ty, 1, tid, key, dist));
                }
            }

            results.Sort((a, b) => a.Dist.CompareTo(b.Dist));
            if (results.Count > 16) results.RemoveRange(16, results.Count - 16);
            return results;
        }

        public List<ScannedTelegraphInfo> ScanTelegraphs()
        {
            var results = new List<ScannedTelegraphInfo>();
            foreach (var tel in _telegraphs)
            {
                if (tel.FactionId == _follower.Identity.FactionId) continue;
                float dx = tel.X - _follower.Transform.X;
                float dy = tel.Y - _follower.Transform.Y;
                results.Add(new ScannedTelegraphInfo(
                    tel.Shape, tel.X, tel.Y, tel.Range, tel.Radius, MathF.Sqrt(dx * dx + dy * dy)));
            }
            return results;
        }

        public (float Dx, float Dy)? FindPathNextStep(float targetX, float targetY)
        {
            if (!_fc.EnablePathfinding)
            {
                throw new MoonSharp.Interpreter.ScriptRuntimeException("Pathfinding module not enabled on this follower.");
            }

            // Lightweight local obstacle-avoiding step toward target (bounded cost)
            float dx = targetX - _follower.Transform.X;
            float dy = targetY - _follower.Transform.Y;
            float dist = MathF.Sqrt(dx * dx + dy * dy);
            if (dist < 0.25f) return (0f, 0f);

            float nx = dx / dist;
            float ny = dy / dist;
            float probeX = _follower.Transform.X + nx * 0.9f;
            float probeY = _follower.Transform.Y + ny * 0.9f;
            if (_chunk.GetOverlappingSolidTiles(probeX, probeY, _follower.Transform.Radius, _catalog).Count == 0)
            {
                return (nx, ny);
            }

            // Try +/- 60 deg steer around obstacle
            foreach (float angle in new[] { 1.05f, -1.05f, 1.57f, -1.57f })
            {
                float c = MathF.Cos(angle);
                float s = MathF.Sin(angle);
                float rx = nx * c - ny * s;
                float ry = nx * s + ny * c;
                if (_chunk.GetOverlappingSolidTiles(
                    _follower.Transform.X + rx * 0.9f,
                    _follower.Transform.Y + ry * 0.9f,
                    _follower.Transform.Radius, _catalog).Count == 0)
                {
                    return (rx, ry);
                }
            }
            return (nx, ny);
        }

        public int GetInventoryCount(string itemId) =>
            itemId.Equals("wood", StringComparison.OrdinalIgnoreCase) ? _fc.WoodCarried : 0;

        public object? MemGet(string key) =>
            _fc.MemoryKv.TryGetValue(key, out var val) ? val : null;

        public bool MemSet(string key, object? value)
        {
            if (string.IsNullOrEmpty(key) || key.Length > 32) return false;
            if (value is null)
            {
                _fc.MemoryKv.Remove(key);
                return true;
            }
            if (!_fc.MemoryKv.ContainsKey(key) && _fc.MemoryKv.Count >= FollowerComponent.MaxKvKeys)
            {
                return false;
            }
            _fc.MemoryKv[key] = value;
            return true;
        }

        public void ActMove(float dx, float dy)
        {
            _fc.ActiveIntent.HasMoveVec = true;
            _fc.ActiveIntent.MoveX = dx;
            _fc.ActiveIntent.MoveY = dy;
        }

        public void ActMoveTo(float x, float y)
        {
            _fc.ActiveIntent.HasMoveTo = true;
            _fc.ActiveIntent.MoveToX = x;
            _fc.ActiveIntent.MoveToY = y;
        }

        public void ActAttack(ulong targetId)
        {
            _fc.ActiveIntent.PrimaryAction = "attack";
            _fc.ActiveIntent.TargetEntityId = targetId;
        }

        public void ActCast(string slot, float tx, float ty)
        {
            _fc.ActiveIntent.PrimaryAction = "cast";
            _fc.ActiveIntent.CastSlot = slot;
            _fc.ActiveIntent.CastTargetX = tx;
            _fc.ActiveIntent.CastTargetY = ty;
        }

        public void ActHarvest(int tx, int ty)
        {
            _fc.ActiveIntent.PrimaryAction = "harvest";
            _fc.ActiveIntent.TargetTileX = tx;
            _fc.ActiveIntent.TargetTileY = ty;
        }

        public void ActBuild(int tx, int ty, ushort tileId)
        {
            _fc.ActiveIntent.PrimaryAction = "build";
            _fc.ActiveIntent.TargetTileX = tx;
            _fc.ActiveIntent.TargetTileY = ty;
            _fc.ActiveIntent.BuildTileId = tileId;
        }

        public void ActSay(string text)
        {
            _fc.ActiveIntent.SayMessage = text;
        }
    }
}
