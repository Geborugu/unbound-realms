using SandboxMmo.Server.Data;
using SandboxMmo.Server.Net;
using SandboxMmo.Server.Simulation.Combat;
using SandboxMmo.Server.Simulation.Ecs;
using SandboxMmo.Server.Simulation.Spatial;

namespace SandboxMmo.Server.Simulation.Ai;

public sealed class GoblinAiSystem
{
    public const uint GoblinFactionId = 200;

    private readonly GameDataCatalog _catalog;
    private readonly Random _rng = new(4242);
    private readonly List<Entity> _neighborScratch = new(64);

    // Defensive barricade offsets around goblin camp (6, 7)
    private static readonly (int Dx, int Dy)[] CampBarricadeOffsets =
    [
        (2, 0), (2, 1), (0, 2), (1, 2)
    ];

    public GoblinAiSystem(GameDataCatalog catalog)
    {
        _catalog = catalog;
    }

    public void UpdateGoblin(
        Entity goblin,
        uint tick,
        Chunk32 chunk,
        GridPathfinder pathfinder,
        SpatialHashGrid spatialGrid,
        IReadOnlyDictionary<ulong, Entity> allEntities,
        List<WorldItem> worldItems,
        IReadOnlyList<ActiveTelegraph> activeTelegraphs,
        TransformationService transformService,
        List<TileChange> tickTileChanges,
        List<WorldEventDto> tickEvents,
        Action<Entity, Entity> executeMeleeAttack,
        Action<Entity, int, int> executeWallAttack,
        Action<Entity, string, float, float> executeCastAbility)
    {
        var mem = goblin.Memory;
        if (mem is null) return;

        // 0. Immediate Telegraph Dodge Reflex (for goblins who remember the spell or fear the caster!)
        if (TryDodgeThreateningTelegraph(goblin, mem, tick, activeTelegraphs, tickEvents))
        {
            return;
        }

        // Staggered cognitive & perception evaluation (~6 Hz at 30 Hz sim)
        bool thinkThisTick = (goblin.Id % 5) == (tick % 5);
        if (thinkThisTick)
        {
            spatialGrid.QueryRadius(goblin.Transform.X, goblin.Transform.Y, goblin.Stats.SightRange, _neighborScratch);
            RunPerception(goblin, mem, tick, chunk, _neighborScratch, tickEvents);
            TryNemesisEvolution(goblin, mem, tick, chunk, transformService, tickTileChanges, tickEvents);
            ChooseUtilityGoal(goblin, mem, tick, chunk, _neighborScratch, worldItems, tickTileChanges, tickEvents);
        }

        // Continuous A*-guided execution of chosen goal
        ExecuteCurrentGoal(goblin, mem, tick, chunk, pathfinder, allEntities, worldItems, tickTileChanges, tickEvents,
            executeMeleeAttack, executeWallAttack, executeCastAbility);
    }

    private static bool TryDodgeThreateningTelegraph(
        Entity goblin,
        MemoryComponent mem,
        uint tick,
        IReadOnlyList<ActiveTelegraph> activeTelegraphs,
        List<WorldEventDto> tickEvents)
    {
        float gx = goblin.Transform.X;
        float gy = goblin.Transform.Y;

        foreach (var tel in activeTelegraphs)
        {
            if (tel.FactionId == goblin.Identity.FactionId) continue;
            if (!tel.ContainsPoint(gx, gy, goblin.Transform.Radius + 0.35f)) continue;

            bool remembersSpell = mem.HasObservedAbility(tel.AbilityHash);
            bool highFear = mem.GetEffectiveFear(tel.CasterId, tick) >= 70f;
            bool isHobgoblin = goblin.Body.ArchetypeId.Equals("hobgoblin", StringComparison.OrdinalIgnoreCase);

            if (!remembersSpell && !highFear && !isHobgoblin) continue;

            // Compute escape vector: perpendicular to cone axis, or radially away from circle center
            float escX, escY;
            if (tel.Shape == "cone")
            {
                float dirX = MathF.Cos(tel.YawRad);
                float dirY = MathF.Sin(tel.YawRad);
                float relX = gx - tel.X;
                float relY = gy - tel.Y;
                float cross = dirX * relY - dirY * relX;
                float sign = cross >= 0f ? 1f : -1f;
                escX = -dirY * sign;
                escY = dirX * sign;
            }
            else
            {
                escX = gx - tel.X;
                escY = gy - tel.Y;
                float len = MathF.Sqrt(escX * escX + escY * escY);
                if (len < 0.05f) { escX = 1f; escY = 0f; }
                else { escX /= len; escY /= len; }
            }

            if (mem.CurrentGoal != "dodge")
            {
                tickEvents.Add(new WorldEventDto(
                    "emote", "goblin_dodge", goblin.Id, [gx, gy, goblin.Transform.Z],
                    $"{goblin.Identity.DisplayName} remembered that spell and dodged!"));
            }

            mem.CurrentGoal = "dodge";
            goblin.Input.MoveX = escX;
            goblin.Input.MoveY = escY;
            goblin.Input.AimYaw = MathF.Atan2(escY, escX);
            return true;
        }

        return false;
    }

    private static void TryNemesisEvolution(
        Entity goblin,
        MemoryComponent mem,
        uint tick,
        Chunk32 chunk,
        TransformationService transformService,
        List<TileChange> tickTileChanges,
        List<WorldEventDto> tickEvents)
    {
        if (!goblin.Body.ArchetypeId.Equals("goblin", StringComparison.OrdinalIgnoreCase)) return;
        if (!mem.HasNemesisVeteranStatus(out _)) return;

        if (transformService.TryTransform(goblin, "hobgoblin", chunk, tickTileChanges, out _))
        {
            goblin.Identity.DisplayName = $"Warlord {goblin.Identity.DisplayName}";
            goblin.Stats.Hp = goblin.Stats.MaxHp;
            mem.HasUrgentGossip = true;
            tickEvents.Add(new WorldEventDto(
                "transform", "hobgoblin", goblin.Id,
                [goblin.Transform.X, goblin.Transform.Y, goblin.Transform.Z],
                $"NEMESIS EVOLUTION: {goblin.Identity.DisplayName} rose as a Hobgoblin!"));
        }
    }

    private void RunPerception(
        Entity goblin,
        MemoryComponent mem,
        uint tick,
        Chunk32 chunk,
        List<Entity> nearbyEntities,
        List<WorldEventDto> tickEvents)
    {
        float gx = goblin.Transform.X;
        float gy = goblin.Transform.Y;

        // 1. Perceive nearby entities via O(1) spatial hash query
        for (int i = 0; i < nearbyEntities.Count; i++)
        {
            var other = nearbyEntities[i];
            if (other.Id == goblin.Id) continue;
            if (other.Identity.FactionId == goblin.Identity.FactionId) continue;

            float dx = other.Transform.X - gx;
            float dy = other.Transform.Y - gy;
            float distSq = dx * dx + dy * dy;

            // Apex predator recognition (Dragon!)
            if (other.Body.ArchetypeId.Equals("dragon", StringComparison.OrdinalIgnoreCase))
            {
                float currentFear = mem.GetEffectiveFear(other.Id, tick);
                if (currentFear < 170f)
                {
                    bool firstSpotting = currentFear < 60f;
                    mem.RecordSocialEvent(
                        other.Id,
                        trustDelta: -15,
                        fearDelta: 65,
                        MemoryVerb.SawApexPredator,
                        (short)other.Transform.X,
                        (short)other.Transform.Y,
                        tick,
                        familiarityGain: 15);
                    mem.RecordEpisode(
                        MemoryVerb.SawApexPredator,
                        other.Id,
                        (short)other.Transform.X,
                        (short)other.Transform.Y,
                        (sbyte)Math.Round(other.Transform.Z),
                        tick,
                        importance: 245,
                        contextTag: 1,
                        confidence: 1000);
                    mem.HasUrgentGossip = true;
                    if (firstSpotting)
                    {
                        tickEvents.Add(new WorldEventDto(
                            "emote", "goblin_terrified", goblin.Id,
                            [gx, gy, goblin.Transform.Z],
                            $"{goblin.Identity.DisplayName} spotted a DRAGON!"));
                    }
                }
            }

            // Organic Sparing detection: wounded by this entity, still nearby, not attacked for 7s
            if (mem.LastAttackerId == other.Id &&
                goblin.Stats.Hp < goblin.Stats.MaxHp * 0.70f &&
                tick > mem.LastDamagedTick + 140 &&
                distSq < 81f)
            {
                int slot = mem.FindSocialSlot(other.Id);
                bool alreadySpared = slot >= 0 && (mem.Social[slot].Flags & SocialFlags.SparedMyLife) != 0;
                if (!alreadySpared)
                {
                    mem.RecordSocialEvent(
                        other.Id,
                        trustDelta: 30,
                        fearDelta: -25,
                        MemoryVerb.SparedBy,
                        (short)other.Transform.X,
                        (short)other.Transform.Y,
                        tick,
                        addFlags: SocialFlags.SparedMyLife);
                    mem.RecordEpisode(
                        MemoryVerb.SparedBy,
                        other.Id,
                        (short)gx,
                        (short)gy,
                        1,
                        tick,
                        importance: 205);
                    mem.LastAttackerId = 0;
                    tickEvents.Add(new WorldEventDto(
                        "emote", "goblin_spared", goblin.Id,
                        [gx, gy, goblin.Transform.Z],
                        $"{goblin.Identity.DisplayName} remembers you spared its life"));
                }
            }
        }

        // 2. Perceive nearby player-built structures (throttled to ~1 Hz per goblin to keep 1,000+ mobs fast)
        if (((tick + goblin.Id) % 30) >= 5) return;

        int scanR = 7;
        int minX = Math.Max(0, (int)gx - scanR);
        int maxX = Math.Min(Chunk32.Size - 1, (int)gx + scanR);
        int minY = Math.Max(0, (int)gy - scanR);
        int maxY = Math.Min(Chunk32.Size - 1, (int)gy + scanR);

        for (int ty = minY; ty <= maxY; ty++)
        {
            for (int tx = minX; tx <= maxX; tx++)
            {
                ushort tid = chunk.GetTile(tx, ty, 1);
                if (tid != 104) continue; // wood_wall

                // Ignore goblin's own camp barricades near home
                if (Math.Abs(tx - mem.HomeX) <= 3 && Math.Abs(ty - mem.HomeY) <= 3) continue;

                bool hadBefore = mem.TryFindRecentEpisode(MemoryVerb.SawStructure, out var prev) &&
                                 prev.ContextTag == 104 &&
                                 Math.Abs(prev.TileX - tx) <= 2 &&
                                 Math.Abs(prev.TileY - ty) <= 2;

                mem.RecordEpisode(
                    MemoryVerb.SawStructure,
                    0,
                    (short)tx,
                    (short)ty,
                    1,
                    tick,
                    importance: 215,
                    contextTag: 104,
                    confidence: 1000);

                if (!hadBefore)
                {
                    mem.HasUrgentGossip = true;
                }
                return; // Cap per-scan structure recording cost
            }
        }
    }

    private void ChooseUtilityGoal(
        Entity goblin,
        MemoryComponent mem,
        uint tick,
        Chunk32 chunk,
        List<Entity> nearbyEntities,
        List<WorldItem> worldItems,
        List<TileChange> tickTileChanges,
        List<WorldEventDto> tickEvents)
    {
        float gx = goblin.Transform.X;
        float gy = goblin.Transform.Y;
        float hpRatio = goblin.Stats.MaxHp > 0 ? goblin.Stats.Hp / goblin.Stats.MaxHp : 1f;

        // Gather local social/spatial context from O(1) spatial hash results
        Entity? nearestOutsider = null;
        float nearestOutsiderDist = float.MaxValue;
        Entity? nearestKin = null;
        float nearestKinDist = float.MaxValue;
        int nearbyKinCount = 0;

        for (int i = 0; i < nearbyEntities.Count; i++)
        {
            var other = nearbyEntities[i];
            if (other.Id == goblin.Id) continue;
            float dist = MathF.Sqrt(DistSq(gx, gy, other.Transform.X, other.Transform.Y));
            if (other.Identity.FactionId == goblin.Identity.FactionId)
            {
                if (dist < 10f) nearbyKinCount++;
                if (dist < nearestKinDist)
                {
                    nearestKinDist = dist;
                    nearestKin = other;
                }
            }
            else if (dist <= goblin.Stats.SightRange && dist < nearestOutsiderDist)
            {
                nearestOutsiderDist = dist;
                nearestOutsider = other;
            }
        }

        WorldItem? nearestMeat = null;
        float nearestMeatDist = float.MaxValue;
        foreach (var item in worldItems)
        {
            if (item.ItemKey != "meat") continue;
            float dist = MathF.Sqrt(DistSq(gx, gy, item.X, item.Y));
            if (dist <= 11f && dist < nearestMeatDist)
            {
                nearestMeatDist = dist;
                nearestMeat = item;
            }
        }

        float trust = nearestOutsider is not null ? mem.GetEffectiveTrust(nearestOutsider.Id, tick) : 0f;
        float fear = nearestOutsider is not null ? mem.GetEffectiveFear(nearestOutsider.Id, tick) : 0f;

        // ============================================================
        // Utility Scoring (Normalized [0..1] candidates)
        // ============================================================
        string bestGoal = "patrol";
        float bestScore = 0.18f;
        float goalX = mem.GoalX;
        float goalY = mem.GoalY;
        ulong targetId = 0;

        // 1. FLEE: High fear OR low HP near a non-ally outsider
        if (nearestOutsider is not null && trust < 25f)
        {
            float prox = Math.Clamp(1f - nearestOutsiderDist / goblin.Stats.SightRange, 0f, 1f);
            float fearScore = (fear / 255f) * (0.65f + 0.5f * prox);
            float lowHpScore = hpRatio < 0.42f ? (1f - hpRatio) * 1.05f : 0f;
            float fleeScore = Math.Max(fearScore, lowHpScore);
            if (fleeScore > bestScore && fleeScore > 0.48f)
            {
                bestScore = fleeScore;
                bestGoal = "flee";
                // Flee away from threat, biased toward home camp
                float awayX = gx - nearestOutsider.Transform.X;
                float awayY = gy - nearestOutsider.Transform.Y;
                float len = MathF.Sqrt(awayX * awayX + awayY * awayY);
                if (len < 0.01f) { awayX = 1f; awayY = 0f; len = 1f; }
                goalX = Math.Clamp(gx * 0.5f + mem.HomeX * 0.5f + (awayX / len) * 5f, 1.5f, Chunk32.Size - 1.5f);
                goalY = Math.Clamp(gy * 0.5f + mem.HomeY * 0.5f + (awayY / len) * 5f, 1.5f, Chunk32.Size - 1.5f);
                targetId = nearestOutsider.Id;
            }
        }

        // 2. EAT FOOD: Smelled dropped meat nearby (can override mild hostility!)
        if (nearestMeat is not null && fear < 175f)
        {
            float eatScore = 0.84f - (fear / 255f) * 0.35f;
            if (eatScore > bestScore)
            {
                bestScore = eatScore;
                bestGoal = "eat";
                goalX = nearestMeat.X;
                goalY = nearestMeat.Y;
                targetId = nearestMeat.Id;
            }
        }

        // 3. GOSSIP: Urgent news to share with a tribe member
        if (nearestKin is not null && mem.HasUrgentGossip && tick > mem.LastGossipTick + 100 && bestGoal != "flee")
        {
            float gossipScore = 0.78f;
            if (gossipScore > bestScore)
            {
                bestScore = gossipScore;
                bestGoal = "gossip";
                goalX = nearestKin.Transform.X;
                goalY = nearestKin.Transform.Y;
                targetId = nearestKin.Id;
            }
        }

        // 4. FOLLOW PATRON / ALLY: Trust >= +35
        if (nearestOutsider is not null && trust >= 35f && fear < 130f)
        {
            float allyScore = 0.68f;
            if (allyScore > bestScore)
            {
                bestScore = allyScore;
                bestGoal = "ally";
                goalX = nearestOutsider.Transform.X;
                goalY = nearestOutsider.Transform.Y;
                targetId = nearestOutsider.Id;
            }
        }

        // 5. ATTACK OUTSIDER: Hostile (Trust < -15), brave enough, healthy enough
        if (nearestOutsider is not null && trust < -15f && fear < 135f && hpRatio >= 0.35f)
        {
            float hostility = Math.Clamp((-trust) / 100f, 0.2f, 1f);
            float packBonus = Math.Clamp(0.65f + nearbyKinCount * 0.15f, 0.65f, 1.1f);
            float prox = Math.Clamp(1f - nearestOutsiderDist / goblin.Stats.SightRange, 0.1f, 1f);
            float attackScore = hostility * packBonus * (1f - fear / 280f) * (0.55f + 0.45f * prox);
            if (attackScore > bestScore)
            {
                bestScore = attackScore;
                bestGoal = "attack";
                goalX = nearestOutsider.Transform.X;
                goalY = nearestOutsider.Transform.Y;
                targetId = nearestOutsider.Id;
            }
        }

        // 6. RAID REMEMBERED PLAYER WALL: Knows player fort location, not terrified
        if (fear < 120f && hpRatio > 0.5f &&
            mem.TryFindRecentEpisode(MemoryVerb.SawStructure, out var wallEp) &&
            wallEp.ContextTag == 104 &&
            chunk.GetTile(wallEp.TileX, wallEp.TileY, 1) == 104)
        {
            float raidScore = 0.52f + (nearbyKinCount >= 1 ? 0.12f : 0f);
            if (raidScore > bestScore)
            {
                bestScore = raidScore;
                bestGoal = "raid";
                goalX = wallEp.TileX + 0.5f;
                goalY = wallEp.TileY + 0.5f;
                targetId = 0;
            }
        }

        // 7. BUILD CAMP BARRICADE: Tribe experienced trauma recently -> fortify home camp!
        if (mem.HasRecentTrauma(tick) && tick > mem.LastBuildTick + 160 && bestScore < 0.55f)
        {
            foreach (var (odx, ody) in CampBarricadeOffsets)
            {
                int bx = mem.HomeX + odx;
                int by = mem.HomeY + ody;
                if (chunk.InBounds(bx, by) && chunk.GetTile(bx, by, 1) == 0 && chunk.GetTile(bx, by, 0) != 2)
                {
                    bestScore = 0.54f;
                    bestGoal = "build_camp";
                    goalX = bx + 0.5f;
                    goalY = by + 0.5f;
                    targetId = 0;
                    break;
                }
            }
        }

        // 8. PATROL / SCOUT: Pick a new wander point if idle or reached previous waypoint
        if (bestGoal == "patrol")
        {
            float distGoal = MathF.Sqrt(DistSq(gx, gy, mem.GoalX, mem.GoalY));
            if (mem.GoalX < 0.5f || distGoal < 1.2f || _rng.NextDouble() < 0.12)
            {
                // Alternate between sticking near camp and scouting toward center of chunk
                bool scoutCenter = _rng.NextDouble() < 0.55;
                float cx = scoutCenter ? 15f : mem.HomeX;
                float cy = scoutCenter ? 15f : mem.HomeY;
                goalX = Math.Clamp(cx + (float)(_rng.NextDouble() * 14.0 - 7.0), 2f, Chunk32.Size - 2f);
                goalY = Math.Clamp(cy + (float)(_rng.NextDouble() * 14.0 - 7.0), 2f, Chunk32.Size - 2f);
            }
        }

        if (bestGoal == "flee" && mem.CurrentGoal != "flee")
        {
            tickEvents.Add(new WorldEventDto("emote", "goblin_flee", goblin.Id, [gx, gy, goblin.Transform.Z]));
        }

        mem.CurrentGoal = bestGoal;
        mem.GoalX = goalX;
        mem.GoalY = goalY;
        mem.GoalTargetId = targetId;
    }

    private void ExecuteCurrentGoal(
        Entity goblin,
        MemoryComponent mem,
        uint tick,
        Chunk32 chunk,
        GridPathfinder pathfinder,
        IReadOnlyDictionary<ulong, Entity> allEntities,
        List<WorldItem> worldItems,
        List<TileChange> tickTileChanges,
        List<WorldEventDto> tickEvents,
        Action<Entity, Entity> executeMeleeAttack,
        Action<Entity, int, int> executeWallAttack,
        Action<Entity, string, float, float> executeCastAbility)
    {
        float gx = goblin.Transform.X;
        float gy = goblin.Transform.Y;

        // Refresh dynamic target coordinates if chasing/following an entity
        if (mem.GoalTargetId != 0 &&
            (mem.CurrentGoal is "attack" or "gossip" or "ally") &&
            allEntities.TryGetValue(mem.GoalTargetId, out var targetEnt))
        {
            mem.GoalX = targetEnt.Transform.X;
            mem.GoalY = targetEnt.Transform.Y;
        }

        float dx = mem.GoalX - gx;
        float dy = mem.GoalY - gy;
        float dist = MathF.Sqrt(dx * dx + dy * dy);

        // Goal-specific arrival actions
        switch (mem.CurrentGoal)
        {
            case "eat":
            {
                var meat = worldItems.FirstOrDefault(i => i.Id == mem.GoalTargetId);
                if (meat is null)
                {
                    mem.CurrentGoal = "patrol";
                    break;
                }
                if (dist <= 1.25f)
                {
                    worldItems.Remove(meat);
                    goblin.Stats.Hp = MathF.Min(goblin.Stats.MaxHp, goblin.Stats.Hp + 25f);
                    if (meat.OwnerEntityId is ulong feederId)
                    {
                        ref var rec = ref mem.RecordSocialEvent(
                            feederId,
                            trustDelta: 45,
                            fearDelta: -40,
                            MemoryVerb.FedBy,
                            (short)gx,
                            (short)gy,
                            tick,
                            addFlags: SocialFlags.GaveFood);
                        mem.RecordEpisode(MemoryVerb.FedBy, feederId, (short)gx, (short)gy, 1, tick, importance: 205);
                        mem.HasUrgentGossip = true;
                        string stance = rec.Trust >= 35 ? "ALLY" : rec.Trust >= 0 ? "NEUTRAL" : "CAUTIOUS";
                        tickEvents.Add(new WorldEventDto(
                            "emote", "goblin_fed", goblin.Id, [gx, gy, goblin.Transform.Z],
                            $"{goblin.Identity.DisplayName} ate your meat! (Trust: {rec.Trust} -> {stance})"));
                    }
                    mem.CurrentGoal = "patrol";
                    goblin.Input.MoveX = 0;
                    goblin.Input.MoveY = 0;
                    return;
                }
                break;
            }

            case "gossip":
            {
                if (allEntities.TryGetValue(mem.GoalTargetId, out var kin) && kin.Memory is not null && dist <= 2.6f)
                {
                    int shared = MemoryComponent.TransferGossip(mem, kin.Memory, tick);
                    MemoryComponent.TransferGossip(kin.Memory, mem, tick);
                    mem.HasUrgentGossip = false;
                    mem.LastGossipTick = tick;
                    kin.Memory.LastGossipTick = tick;
                    if (shared > 0)
                    {
                        tickEvents.Add(new WorldEventDto(
                            "emote", "goblin_gossip", goblin.Id, [gx, gy, goblin.Transform.Z],
                            $"{goblin.Identity.DisplayName} gossiped with {kin.Identity.DisplayName}"));
                    }
                    mem.CurrentGoal = "patrol";
                    goblin.Input.MoveX = 0;
                    goblin.Input.MoveY = 0;
                    return;
                }
                break;
            }

            case "attack":
            {
                if (allEntities.TryGetValue(mem.GoalTargetId, out var victim))
                {
                    // Hobgoblin Nemesis casts ranged Q War Firebolt at mid-range!
                    if (goblin.Body.ArchetypeId.Equals("hobgoblin", StringComparison.OrdinalIgnoreCase) &&
                        dist >= 2.8f && dist <= 8.5f)
                    {
                        executeCastAbility(goblin, "q", victim.Transform.X, victim.Transform.Y);
                    }

                    float reach = goblin.Transform.Radius + victim.Transform.Radius + 0.85f;
                    if (dist <= reach)
                    {
                        goblin.Input.MoveX = 0;
                        goblin.Input.MoveY = 0;
                        goblin.Input.AimYaw = MathF.Atan2(dy, dx);
                        if (tick >= goblin.NextAttackAllowedTick)
                        {
                            executeMeleeAttack(goblin, victim);
                            goblin.NextAttackAllowedTick = tick + 18;
                        }
                        return;
                    }
                }
                break;
            }

            case "raid":
            {
                int wx = (int)MathF.Floor(mem.GoalX);
                int wy = (int)MathF.Floor(mem.GoalY);
                if (chunk.GetTile(wx, wy, 1) != 104)
                {
                    mem.CurrentGoal = "patrol";
                    break;
                }
                if (dist <= 1.65f)
                {
                    goblin.Input.MoveX = 0;
                    goblin.Input.MoveY = 0;
                    goblin.Input.AimYaw = MathF.Atan2(dy, dx);
                    if (tick >= goblin.NextAttackAllowedTick)
                    {
                        executeWallAttack(goblin, wx, wy);
                        goblin.NextAttackAllowedTick = tick + 20;
                    }
                    return;
                }
                break;
            }

            case "build_camp":
            {
                int bx = (int)MathF.Floor(mem.GoalX);
                int by = (int)MathF.Floor(mem.GoalY);
                if (dist <= 1.9f && dist >= 0.9f)
                {
                    if (chunk.GetTile(bx, by, 1) == 0 && chunk.SetTile(bx, by, 1, 104))
                    {
                        tickTileChanges.Add(new TileChange(bx, by, 1, 104));
                        mem.LastBuildTick = tick;
                        tickEvents.Add(new WorldEventDto(
                            "tile_build", "goblin_barricade", goblin.Id, [bx + 0.5f, by + 0.5f, 1f],
                            $"{goblin.Identity.DisplayName} fortified the goblin camp!"));
                    }
                    mem.CurrentGoal = "patrol";
                    goblin.Input.MoveX = 0;
                    goblin.Input.MoveY = 0;
                    return;
                }
                break;
            }

            case "ally":
            {
                // Maintain polite escort distance (~2.8 tiles) from patron
                if (dist <= 2.8f)
                {
                    goblin.Input.MoveX = 0;
                    goblin.Input.MoveY = 0;
                    goblin.Input.AimYaw = MathF.Atan2(dy, dx);
                    return;
                }
                break;
            }
        }

        // A* obstacle-avoiding steering toward GoalX, GoalY (routes smoothly around trees, boulders, walls & water!)
        if (dist > 0.35f)
        {
            float speedScale = mem.CurrentGoal switch
            {
                "flee"   => 1.0f,
                "attack" => 0.95f,
                "eat"    => 0.90f,
                "gossip" => 0.85f,
                "patrol" => 0.55f,
                _        => 0.78f
            };
            bool canSwim = (goblin.Body.Movement & MovementModes.Swim) != 0;
            var (steerX, steerY) = pathfinder.ComputeSteerDirection(
                chunk, goblin.Path, tick, gx, gy, mem.GoalX, mem.GoalY,
                goblin.Transform.Radius, isFlying: false, canSwim: canSwim);

            goblin.Input.MoveX = steerX * speedScale;
            goblin.Input.MoveY = steerY * speedScale;
            if (MathF.Abs(steerX) + MathF.Abs(steerY) > 0.01f)
            {
                goblin.Input.AimYaw = MathF.Atan2(steerY, steerX);
            }
        }
        else
        {
            goblin.Input.MoveX = 0;
            goblin.Input.MoveY = 0;
        }
    }

    private static float DistSq(float x1, float y1, float x2, float y2)
    {
        float dx = x1 - x2;
        float dy = y1 - y2;
        return dx * dx + dy * dy;
    }
}
