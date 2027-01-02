using SandboxMmo.Server.Data;
using SandboxMmo.Server.Net;
using SandboxMmo.Server.Simulation.Combat;
using SandboxMmo.Server.Simulation.Economy;
using SandboxMmo.Server.Simulation.Ecs;
using SandboxMmo.Server.Simulation.Spatial;

namespace SandboxMmo.Server.Simulation.Ai;

public sealed class GoblinAiSystem
{
    public const uint GoblinFactionId = 200;

    private readonly GameDataCatalog _catalog;
    private readonly Random _rng = new(4242);
    private readonly List<Entity> _neighborScratch = new(64);

    // Defensive barricade offsets around goblin camp home tile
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
        Action<Entity, string, float, float> executeCastAbility,
        TradeAndShopService? tradeService = null)
    {
        var mem = goblin.Memory;
        if (mem is null) return;

        // 0. Immediate Telegraph Dodge Reflex (for goblins who remember the spell, fear the caster, or evolved)
        if (TryDodgeThreateningTelegraph(goblin, mem, tick, activeTelegraphs, tickEvents))
        {
            return;
        }

        // Staggered cognitive, scavenging & perception evaluation (~6 Hz at 30 Hz sim)
        // NOTE: Evolution is evaluated symmetrically for ALL entities by EvolutionTreeService in WorldSimulation!
        bool thinkThisTick = (goblin.Id % 5) == (tick % 5);
        if (thinkThisTick)
        {
            MaintainGearAndConsumables(goblin, tick, tickEvents);
            spatialGrid.QueryRadius(goblin.Transform.X, goblin.Transform.Y, MathF.Max(goblin.Stats.SightRange, 13f), _neighborScratch);
            RunPerception(goblin, mem, tick, chunk, _neighborScratch, tickEvents);
            ChooseUtilityGoal(goblin, mem, tick, chunk, _neighborScratch, worldItems, allEntities, tradeService, tickEvents);
        }

        // Continuous A*-guided execution of chosen goal
        ExecuteCurrentGoal(goblin, mem, tick, chunk, pathfinder, allEntities, worldItems, tickTileChanges, tickEvents,
            executeMeleeAttack, executeWallAttack, executeCastAbility);
    }

    private void MaintainGearAndConsumables(Entity goblin, uint tick, List<WorldEventDto> tickEvents)
    {
        if (goblin.Inventory.Items.Count == 0) return;

        // 1. Auto-equip strictly better weapons from scavenged loot bags!
        float curWeaponScore = ScoreWeapon(goblin.Equipment.WeaponItemId);
        string? bestWeaponId = null;
        float bestWeaponScore = curWeaponScore;

        // 2. Auto-equip strictly better armor!
        float curArmorScore = ScoreArmor(goblin.Equipment.ArmorItemId);
        string? bestArmorId = null;
        float bestArmorScore = curArmorScore;

        string? healItemId = null;
        float hpRatio = goblin.Stats.MaxHp > 0f ? goblin.Stats.Hp / goblin.Stats.MaxHp : 1f;

        foreach (var (itemId, qty) in goblin.Inventory.Items)
        {
            if (qty <= 0 || !_catalog.Items.TryGetValue(itemId, out var def)) continue;

            if (def.Category.Equals("weapon", StringComparison.OrdinalIgnoreCase))
            {
                float s = def.BonusAttack + (def.SiegeMult - 1f) * 10f;
                if (s > bestWeaponScore)
                {
                    bestWeaponScore = s;
                    bestWeaponId = def.Id;
                }
            }
            else if (def.Category.Equals("armor", StringComparison.OrdinalIgnoreCase))
            {
                if (def.BonusArmor > bestArmorScore)
                {
                    bestArmorScore = def.BonusArmor;
                    bestArmorId = def.Id;
                }
            }
            else if (hpRatio < 0.62f &&
                     (def.Category.Equals("food", StringComparison.OrdinalIgnoreCase) ||
                      def.Id.Equals("blood_vial", StringComparison.OrdinalIgnoreCase)))
            {
                healItemId ??= def.Id;
            }
        }

        if (bestWeaponId is not null && CraftingService.TryEquip(goblin, bestWeaponId, _catalog, out _))
        {
            string weaponName = CraftingService.GetItemName(bestWeaponId, _catalog);
            tickEvents.Add(new WorldEventDto(
                "emote", "mob_equip", goblin.Id, [goblin.Transform.X, goblin.Transform.Y, goblin.Transform.Z],
                $"{goblin.Identity.DisplayName} equipped {weaponName}!", Color: "#ff9e64", Floor: goblin.Transform.Floor));
        }

        if (bestArmorId is not null && CraftingService.TryEquip(goblin, bestArmorId, _catalog, out _))
        {
            string armorName = CraftingService.GetItemName(bestArmorId, _catalog);
            tickEvents.Add(new WorldEventDto(
                "emote", "mob_equip", goblin.Id, [goblin.Transform.X, goblin.Transform.Y, goblin.Transform.Z],
                $"{goblin.Identity.DisplayName} put on {armorName}!", Color: "#c9d1d9", Floor: goblin.Transform.Floor));
        }

        if (healItemId is not null &&
            CraftingService.TryUseItem(goblin, healItemId, tick, WorldSimulation.TickRateHz, _catalog, out _, out _))
        {
            string itemName = CraftingService.GetItemName(healItemId, _catalog);
            tickEvents.Add(new WorldEventDto(
                "emote", "mob_heal", goblin.Id, [goblin.Transform.X, goblin.Transform.Y, goblin.Transform.Z],
                $"{goblin.Identity.DisplayName} devoured {itemName}!", Color: "#7ee787", Floor: goblin.Transform.Floor));
        }
    }

    private float ScoreWeapon(string? itemId)
    {
        if (string.IsNullOrEmpty(itemId) || !_catalog.Items.TryGetValue(itemId, out var def)) return 0f;
        return def.BonusAttack + (def.SiegeMult - 1f) * 10f;
    }

    private float ScoreArmor(string? itemId)
    {
        if (string.IsNullOrEmpty(itemId) || !_catalog.Items.TryGetValue(itemId, out var def)) return 0f;
        return def.BonusArmor;
    }

    private float GetWeaponSiegeMult(Entity entity)
    {
        if (!string.IsNullOrEmpty(entity.Equipment.WeaponItemId) &&
            _catalog.Items.TryGetValue(entity.Equipment.WeaponItemId, out var def) &&
            def.SiegeMult > 0f)
        {
            return def.SiegeMult;
        }
        return 1f;
    }

    private static bool IsFearless(Entity mob) =>
        mob.Body.ArchetypeId is "skeleton" or "lesser_undead" or "bone_mage" or "lich" or "ogre_warlord" or "dragon" or "vampire" or "demon_slime";

    private bool IsTileWalkableForMob(Entity mob, int tx, int ty, int floor, Chunk32 chunk)
    {
        if (!chunk.InBounds(tx, ty)) return false;
        ushort g = chunk.GetGround(tx, ty, floor);
        if (floor == 0 && g == 2 && (mob.Body.Movement & MovementModes.Swim) == 0) return false;
        if (floor > 0 && g == 0) return false;
        return !_catalog.IsTileSolid(chunk.GetStruct(tx, ty, floor));
    }

    private bool TryFindEscapeTile(
        Entity goblin,
        float threatX,
        float threatY,
        int floor,
        Chunk32 chunk,
        out float escX,
        out float escY)
    {
        escX = goblin.Transform.X;
        escY = goblin.Transform.Y;
        float gx = goblin.Transform.X;
        float gy = goblin.Transform.Y;
        float curDist = MathF.Sqrt(DistSq(gx, gy, threatX, threatY));
        float baseAngle = MathF.Atan2(gy - threatY, gx - threatX);
        if (curDist < 0.01f) baseAngle = 0f;

        ReadOnlySpan<float> angleOffsetsDeg = [0f, 25f, -25f, 55f, -55f, 85f, -85f, 115f, -115f, 145f, -145f, 180f];
        ReadOnlySpan<float> radii = [6.0f, 4.0f, 2.5f];
        ReadOnlySpan<(int Dx, int Dy)> cardinal = [(1, 0), (-1, 0), (0, 1), (0, -1)];

        bool found = false;
        float bestScore = float.MinValue;
        float bestX = gx, bestY = gy;
        float bestThreatDist = curDist;

        for (int a = 0; a < angleOffsetsDeg.Length; a++)
        {
            float rad = baseAngle + angleOffsetsDeg[a] * (MathF.PI / 180f);
            float cos = MathF.Cos(rad);
            float sin = MathF.Sin(rad);
            for (int r = 0; r < radii.Length; r++)
            {
                float d = radii[r];
                float cx = Math.Clamp(gx + cos * d, 1.5f, Chunk32.Size - 1.5f);
                float cy = Math.Clamp(gy + sin * d, 1.5f, Chunk32.Size - 1.5f);
                int tx = (int)MathF.Floor(cx);
                int ty = (int)MathF.Floor(cy);
                if (!IsTileWalkableForMob(goblin, tx, ty, floor, chunk)) continue;

                float mx = gx + cos * (d * 0.5f);
                float my = gy + sin * (d * 0.5f);
                bool midClear = IsTileWalkableForMob(goblin, (int)MathF.Floor(mx), (int)MathF.Floor(my), floor, chunk);

                int openNbrs = 0;
                for (int n = 0; n < cardinal.Length; n++)
                {
                    if (IsTileWalkableForMob(goblin, tx + cardinal[n].Dx, ty + cardinal[n].Dy, floor, chunk))
                    {
                        openNbrs++;
                    }
                }

                float dThreat = MathF.Sqrt(DistSq(tx + 0.5f, ty + 0.5f, threatX, threatY));
                float score = dThreat + (midClear ? 1.5f : 0f) + openNbrs * 0.45f;
                if (score > bestScore)
                {
                    bestScore = score;
                    bestX = tx + 0.5f;
                    bestY = ty + 0.5f;
                    bestThreatDist = dThreat;
                    found = true;
                }
            }
        }

        if (found && bestThreatDist >= curDist + 1.5f)
        {
            escX = bestX;
            escY = bestY;
            return true;
        }
        return false;
    }

    private static bool IsApexThreat(Entity observer, Entity other)
    {
        string otherArch = other.Body.ArchetypeId;
        if (observer.Body.ArchetypeId.Equals("ogre_warlord", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        return otherArch.Equals("dragon", StringComparison.OrdinalIgnoreCase) ||
               otherArch.Equals("vampire", StringComparison.OrdinalIgnoreCase) ||
               otherArch.Equals("lich", StringComparison.OrdinalIgnoreCase) ||
               otherArch.Equals("ogre_warlord", StringComparison.OrdinalIgnoreCase) ||
               otherArch.Equals("demon_slime", StringComparison.OrdinalIgnoreCase);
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
            if (tel.Floor != goblin.Transform.Floor) continue;
            if (!tel.ContainsPoint(gx, gy, goblin.Transform.Radius + 0.35f)) continue;

            bool remembersSpell = mem.HasObservedAbility(tel.AbilityHash);
            bool highFear = mem.GetEffectiveFear(tel.CasterId, tick) >= 70f;
            bool isEvolved = goblin.Body.ArchetypeId is "hobgoblin" or "ogre_warlord";

            if (!remembersSpell && !highFear && !isEvolved) continue;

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
                    $"{goblin.Identity.DisplayName} remembered that spell and dodged!", Floor: goblin.Transform.Floor));
            }

            mem.CurrentGoal = "dodge";
            goblin.Input.MoveX = escX;
            goblin.Input.MoveY = escY;
            goblin.Input.AimYaw = MathF.Atan2(escY, escX);
            return true;
        }

        return false;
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
        int floor = goblin.Transform.Floor;

        // 1. Perceive nearby entities via O(1) spatial hash query
        for (int i = 0; i < nearbyEntities.Count; i++)
        {
            var other = nearbyEntities[i];
            if (other.Id == goblin.Id || other.Stats.Hp <= 0) continue;
            if (other.Identity.FactionId == goblin.Identity.FactionId) continue;
            if (other.Transform.Floor != floor) continue;

            float dx = other.Transform.X - gx;
            float dy = other.Transform.Y - gy;
            float distSq = dx * dx + dy * dy;
            if (distSq > goblin.Stats.SightRange * goblin.Stats.SightRange) continue;

            // Apex predator recognition (Dragon, Crimson Vampire, Arch-Lich, Ogre Warlord, Demon Slime)
            if (IsApexThreat(goblin, other))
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
                        (sbyte)floor,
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
                            $"{goblin.Identity.DisplayName} spotted an APEX {other.Body.ArchetypeId.ToUpperInvariant()}!",
                            Color: "#ff5555", Floor: floor));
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
                        (sbyte)floor,
                        tick,
                        importance: 205);
                    mem.LastAttackerId = 0;
                    tickEvents.Add(new WorldEventDto(
                        "emote", "goblin_spared", goblin.Id,
                        [gx, gy, goblin.Transform.Z],
                        $"{goblin.Identity.DisplayName} remembers you spared its life",
                        Floor: floor));
                }
            }
        }

        // 2. Floor-aware multi-structure scan (throttled ~1 Hz per mob for 1,000+ mob scale)
        if (((tick + goblin.Id) % 30) >= 5) return;

        int scanR = 8;
        int minX = Math.Max(0, (int)gx - scanR);
        int maxX = Math.Min(Chunk32.Size - 1, (int)gx + scanR);
        int minY = Math.Max(0, (int)gy - scanR);
        int maxY = Math.Min(Chunk32.Size - 1, (int)gy + scanR);

        int bestX = -1, bestY = -1;
        ushort bestTid = 0;
        byte bestImportance = 0;

        for (int ty = minY; ty <= maxY; ty++)
        {
            for (int tx = minX; tx <= maxX; tx++)
            {
                ushort tid = chunk.GetStruct(tx, ty, floor);
                if (tid is not (104 or 106 or 108 or 113)) continue;

                // Ignore goblin's own camp barricades near home on surface
                if (tid == 104 && floor == 0 && Math.Abs(tx - mem.HomeX) <= 3 && Math.Abs(ty - mem.HomeY) <= 3)
                {
                    continue;
                }

                byte imp = tid switch
                {
                    113 => 240, // Claim Totem
                    108 => 225, // Castle Gate
                    106 => 220, // Wood Door
                    _   => 215  // Wood Wall
                };

                if (imp > bestImportance)
                {
                    bestImportance = imp;
                    bestTid = tid;
                    bestX = tx;
                    bestY = ty;
                }
            }
        }

        if (bestTid != 0)
        {
            bool hadBefore = mem.TryFindRecentEpisode(MemoryVerb.SawStructure, out var prev) &&
                             prev.ContextTag == (byte)bestTid &&
                             prev.TileZ == floor &&
                             Math.Abs(prev.TileX - bestX) <= 2 &&
                             Math.Abs(prev.TileY - bestY) <= 2;

            mem.RecordEpisode(
                MemoryVerb.SawStructure,
                0,
                (short)bestX,
                (short)bestY,
                (sbyte)floor,
                tick,
                importance: bestImportance,
                contextTag: (byte)bestTid,
                confidence: 1000);

            if (!hadBefore)
            {
                mem.HasUrgentGossip = true;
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
        IReadOnlyDictionary<ulong, Entity> allEntities,
        TradeAndShopService? tradeService,
        List<WorldEventDto> tickEvents)
    {
        float gx = goblin.Transform.X;
        float gy = goblin.Transform.Y;
        int floor = goblin.Transform.Floor;
        float hpRatio = goblin.Stats.MaxHp > 0 ? goblin.Stats.Hp / goblin.Stats.MaxHp : 1f;

        Entity? mostFearedThreat = null;
        float maxFear = 0f;
        float fearedDist = float.MaxValue;

        Entity? bestHostileTarget = null;
        float bestAttackScore = 0f;

        Entity? nearestAllyPlayer = null;
        float nearestAllyDist = float.MaxValue;
        float allyTrust = 0f;
        float allyFear = 0f;

        Entity? nearestKin = null;
        float nearestKinDist = float.MaxValue;
        int nearbyKinCount = 0;

        for (int i = 0; i < nearbyEntities.Count; i++)
        {
            var other = nearbyEntities[i];
            if (other.Id == goblin.Id || other.Stats.Hp <= 0 || other.Transform.Floor != floor) continue;
            float dist = MathF.Sqrt(DistSq(gx, gy, other.Transform.X, other.Transform.Y));

            if (other.Identity.FactionId == goblin.Identity.FactionId)
            {
                if (dist < 13f) nearbyKinCount++;
                if (dist < nearestKinDist)
                {
                    nearestKinDist = dist;
                    nearestKin = other;
                }
                continue;
            }

            if (dist > goblin.Stats.SightRange) continue;

            float trust = mem.GetEffectiveTrust(other.Id, tick);
            float fear = mem.GetEffectiveFear(other.Id, tick);

            if (trust < 25f && (fear > maxFear || (fear == maxFear && dist < fearedDist)))
            {
                maxFear = fear;
                fearedDist = dist;
                mostFearedThreat = other;
            }

            if (trust >= 35f && dist < nearestAllyDist)
            {
                nearestAllyDist = dist;
                nearestAllyPlayer = other;
                allyTrust = trust;
                allyFear = fear;
            }

            bool isApexOther = IsApexThreat(goblin, other);
            if (trust < -15f && (fear < 160f || (!isApexOther && tick < mem.CorneredUntilTick)) && (hpRatio >= 0.15f || tick < mem.CorneredUntilTick || IsFearless(goblin)))
            {
                float hostility = Math.Clamp((-trust) / 100f, 0.25f, 1f);
                float packBonus = Math.Clamp(0.65f + nearbyKinCount * 0.14f, 0.65f, 1.15f);
                float prox = Math.Clamp(1f - dist / goblin.Stats.SightRange, 0.1f, 1f);
                float score = hostility * packBonus * (1f - fear / 280f) * (0.55f + 0.45f * prox);

                // Prefer vulnerable Shopkeepers, loaded Caravans, and wounded targets!
                if (tradeService is not null && tradeService.TryGetShop(other.Id, out _))
                {
                    score += 0.25f;
                }
                if (other.Follower is not null && other.Inventory.Items.Values.Sum() >= 2)
                {
                    score += 0.18f;
                }
                if (other.Stats.MaxHp > 0f && (other.Stats.Hp / other.Stats.MaxHp) < 0.55f)
                {
                    score += 0.15f;
                }

                if (score > bestAttackScore)
                {
                    bestAttackScore = score;
                    bestHostileTarget = other;
                }
            }
        }

        WorldItem? nearestMeat = null;
        float nearestMeatDist = float.MaxValue;
        WorldItem? bestLoot = null;
        float bestLootScore = 0f;

        foreach (var item in worldItems)
        {
            if (item.Floor != floor) continue;
            float dist = MathF.Sqrt(DistSq(gx, gy, item.X, item.Y));
            if (item.ItemKey == "meat")
            {
                if (dist <= 11f && dist < nearestMeatDist)
                {
                    nearestMeatDist = dist;
                    nearestMeat = item;
                }
            }
            else if (item.ItemKey is "loot_bag" or "anima_orb" && dist <= 13f)
            {
                if (item.OwnerEntityId == goblin.Id && tick < item.CreatedTick + 90) continue;
                float prox = Math.Clamp(1f - dist / 13f, 0.1f, 1f);
                float ls = (item.ItemKey == "loot_bag" ? 0.86f : 0.80f) * (0.85f + 0.15f * prox);
                if (ls > bestLootScore)
                {
                    bestLootScore = ls;
                    bestLoot = item;
                }
            }
        }

        // ============================================================
        // Utility Scoring
        // ============================================================
        string bestGoal = "patrol";
        float bestScore = 0.18f;
        float goalX = mem.GoalX;
        float goalY = mem.GoalY;
        ulong targetId = 0;

        // 1. FLEE: Apex panic OR sustained severe morale break / very low HP (respecting Fearless & Cornered Last Stand!)
        if (mostFearedThreat is not null && !IsFearless(goblin) && tick >= mem.CorneredUntilTick)
        {
            float prox = Math.Clamp(1f - fearedDist / goblin.Stats.SightRange, 0f, 1f);
            bool isApex = IsApexThreat(goblin, mostFearedThreat);
            float fleeScore = 0f;
            if (isApex)
            {
                fleeScore = (maxFear / 255f) * (0.75f + 0.45f * prox);
            }
            else if (maxFear >= 115f || (hpRatio < 0.24f && nearbyKinCount == 0) || hpRatio < 0.16f)
            {
                float packCourage = MathF.Min(0.32f, nearbyKinCount * 0.14f);
                float fearScore = maxFear >= 115f ? ((maxFear - 80f) / 175f) * (0.65f + 0.35f * prox) - packCourage : 0f;
                float lowHpScore = hpRatio < 0.24f ? (0.28f - hpRatio) * 3.2f - packCourage * 0.6f : 0f;
                fleeScore = Math.Max(fearScore, lowHpScore);
            }

            if (fleeScore > bestScore && fleeScore > 0.55f)
            {
                if (TryFindEscapeTile(goblin, mostFearedThreat.Transform.X, mostFearedThreat.Transform.Y, floor, chunk, out float escX, out float escY))
                {
                    bestScore = fleeScore;
                    bestGoal = "flee";
                    goalX = escX;
                    goalY = escY;
                    targetId = mostFearedThreat.Id;
                }
                else if (mostFearedThreat.Transform.Z < 1.8f)
                {
                    // Cornered with nowhere to flee -> desperate Last Stand!
                    mem.CorneredUntilTick = tick + 120;
                    bestScore = 0.92f;
                    bestGoal = "attack";
                    goalX = mostFearedThreat.Transform.X;
                    goalY = mostFearedThreat.Transform.Y;
                    targetId = mostFearedThreat.Id;
                    tickEvents.Add(new WorldEventDto("emote", "goblin_cornered", goblin.Id, [gx, gy, goblin.Transform.Z],
                        $"{goblin.Identity.DisplayName} is cornered and fights back!", Color: "#ff9e64", Floor: floor));
                }
            }
        }

        // 2. EAT FOOD: Smelled dropped meat nearby (can override mild hostility!)
        if (nearestMeat is not null && maxFear < 175f)
        {
            float eatScore = 0.84f - (maxFear / 255f) * 0.35f;
            if (eatScore > bestScore)
            {
                bestScore = eatScore;
                bestGoal = "eat";
                goalX = nearestMeat.X;
                goalY = nearestMeat.Y;
                targetId = nearestMeat.Id;
            }
        }

        // 3. SCAVENGE: Loot bags (weapons/armor/food!) & Anima orbs
        if (bestLoot is not null && maxFear < 160f && hpRatio >= 0.30f)
        {
            if (bestLootScore > bestScore)
            {
                bestScore = bestLootScore;
                bestGoal = "scavenge";
                goalX = bestLoot.X;
                goalY = bestLoot.Y;
                targetId = bestLoot.Id;
            }
        }

        // 4. GOSSIP: Urgent news to share with a tribe member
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

        // 5. FOLLOW PATRON / ALLY: Trust >= +35
        if (nearestAllyPlayer is not null && allyTrust >= 35f && allyFear < 130f)
        {
            float allyScore = 0.68f;
            if (allyScore > bestScore)
            {
                bestScore = allyScore;
                bestGoal = "ally";
                goalX = nearestAllyPlayer.Transform.X;
                goalY = nearestAllyPlayer.Transform.Y;
                targetId = nearestAllyPlayer.Id;
            }
        }

        // 6. RALLY RESPONSE: Join a pack warcry called by kin/leader!
        if (tick < mem.RallyUntilTick && hpRatio >= 0.40f && maxFear < 140f)
        {
            if (mem.RallyKind == "attack" && mem.RallyTargetId != 0 &&
                allEntities.TryGetValue(mem.RallyTargetId, out var rTarget) &&
                rTarget.Stats.Hp > 0 && rTarget.Transform.Floor == floor &&
                DistSq(gx, gy, rTarget.Transform.X, rTarget.Transform.Y) <= 20f * 20f)
            {
                float rallyAtkScore = 0.78f;
                if (rallyAtkScore > bestScore)
                {
                    bestScore = rallyAtkScore;
                    bestGoal = "attack";
                    goalX = rTarget.Transform.X;
                    goalY = rTarget.Transform.Y;
                    targetId = rTarget.Id;
                }
            }
            else if (mem.RallyKind == "raid")
            {
                int rwx = (int)MathF.Floor(mem.RallyX);
                int rwy = (int)MathF.Floor(mem.RallyY);
                if (chunk.InBounds(rwx, rwy) && chunk.GetStruct(rwx, rwy, floor) is 104 or 106 or 108 or 113)
                {
                    float rallyRaidScore = 0.70f;
                    if (rallyRaidScore > bestScore)
                    {
                        bestScore = rallyRaidScore;
                        bestGoal = "raid";
                        goalX = rwx + 0.5f;
                        goalY = rwy + 0.5f;
                        targetId = 0;
                    }
                }
            }
        }

        // 7. ATTACK HOSTILE OUTSIDER (smart target pick!)
        if (bestHostileTarget is not null && bestAttackScore > bestScore)
        {
            bestScore = bestAttackScore;
            bestGoal = "attack";
            goalX = bestHostileTarget.Transform.X;
            goalY = bestHostileTarget.Transform.Y;
            targetId = bestHostileTarget.Id;
        }

        // 8. RAID REMEMBERED PLAYER STRUCTURE (Claim Totem > Castle Gate > Door > Wall; siege weapon bonus!)
        if (maxFear < 120f && hpRatio > 0.45f && mem.TryFindBestRaidStructure(floor, chunk, out var raidEp))
        {
            ushort rTid = chunk.GetStruct(raidEp.TileX, raidEp.TileY, floor);
            float baseRaid = rTid is 113 or 108 ? 0.68f : 0.56f;
            float packBonus = nearbyKinCount >= 1 ? 0.12f : 0f;
            float siegeBonus = GetWeaponSiegeMult(goblin) >= 2.0f ? 0.22f : 0f;
            float raidScore = baseRaid + packBonus + siegeBonus;
            if (raidScore > bestScore)
            {
                bestScore = raidScore;
                bestGoal = "raid";
                goalX = raidEp.TileX + 0.5f;
                goalY = raidEp.TileY + 0.5f;
                targetId = 0;
            }
        }

        // 9. BUILD CAMP BARRICADE: Tribe experienced trauma recently -> fortify home camp!
        if (mem.HasRecentTrauma(tick) && tick > mem.LastBuildTick + 160 && bestScore < 0.55f)
        {
            int structLayer = Chunk32.StructLayer(floor);
            foreach (var (odx, ody) in CampBarricadeOffsets)
            {
                int bx = mem.HomeX + odx;
                int by = mem.HomeY + ody;
                if (chunk.InBounds(bx, by) &&
                    chunk.GetStruct(bx, by, floor) == 0 &&
                    !(floor == 0 && chunk.GetGround(bx, by, 0) == 2))
                {
                    bestScore = 0.54f;
                    bestGoal = "build_camp";
                    goalX = bx + 0.5f;
                    goalY = by + 0.5f;
                    targetId = 0;
                    _ = structLayer;
                    break;
                }
            }
        }

        // 10. PATROL / SCOUT (always pick walkable tiles so mobs never steer into solid rock/water!)
        if (bestGoal == "patrol")
        {
            float distGoal = MathF.Sqrt(DistSq(gx, gy, mem.GoalX, mem.GoalY));
            if (mem.GoalX < 0.5f || distGoal < 1.2f || _rng.NextDouble() < 0.10 ||
                !IsTileWalkableForMob(goblin, (int)MathF.Floor(mem.GoalX), (int)MathF.Floor(mem.GoalY), floor, chunk))
            {
                bool picked = false;
                for (int attempt = 0; attempt < 8; attempt++)
                {
                    float cx, cy;
                    if (floor < 0)
                    {
                        cx = Math.Clamp(mem.HomeX + (float)(_rng.NextDouble() * 10.0 - 5.0), 2f, Chunk32.Size - 2f);
                        cy = Math.Clamp(mem.HomeY + (float)(_rng.NextDouble() * 10.0 - 5.0), 2f, Chunk32.Size - 2f);
                    }
                    else
                    {
                        bool scoutCenter = _rng.NextDouble() < 0.55;
                        float baseCx = scoutCenter ? 32f : mem.HomeX;
                        float baseCy = scoutCenter ? 32f : mem.HomeY;
                        cx = Math.Clamp(baseCx + (float)(_rng.NextDouble() * 28.0 - 14.0), 2f, Chunk32.Size - 2f);
                        cy = Math.Clamp(baseCy + (float)(_rng.NextDouble() * 28.0 - 14.0), 2f, Chunk32.Size - 2f);
                    }
                    if (IsTileWalkableForMob(goblin, (int)MathF.Floor(cx), (int)MathF.Floor(cy), floor, chunk))
                    {
                        goalX = (int)MathF.Floor(cx) + 0.5f;
                        goalY = (int)MathF.Floor(cy) + 0.5f;
                        picked = true;
                        break;
                    }
                }
                if (!picked)
                {
                    goalX = mem.HomeX + 0.5f;
                    goalY = mem.HomeY + 0.5f;
                }
            }
        }

        // Pack Warcry: tribe leaders or mobs with kin nearby rally the pack on attack/raid!
        bool isLeader = goblin.Body.ArchetypeId is "hobgoblin" or "ogre_warlord";
        if (bestGoal is "attack" or "raid" &&
            (isLeader || nearbyKinCount >= 1) &&
            tick > mem.LastRallyShoutTick + 180)
        {
            BroadcastPackRally(goblin, mem, bestGoal, targetId, goalX, goalY, nearbyEntities, tick, tickEvents);
        }

        if (bestGoal == "flee" && mem.CurrentGoal != "flee")
        {
            tickEvents.Add(new WorldEventDto("emote", "goblin_flee", goblin.Id, [gx, gy, goblin.Transform.Z], Floor: floor));
        }

        mem.CurrentGoal = bestGoal;
        mem.GoalX = goalX;
        mem.GoalY = goalY;
        mem.GoalTargetId = targetId;
    }

    private static void BroadcastPackRally(
        Entity caller,
        MemoryComponent callerMem,
        string kind,
        ulong targetId,
        float x,
        float y,
        List<Entity> nearbyEntities,
        uint tick,
        List<WorldEventDto> tickEvents)
    {
        callerMem.LastRallyShoutTick = tick;
        int rallied = 0;
        for (int i = 0; i < nearbyEntities.Count; i++)
        {
            var kin = nearbyEntities[i];
            if (kin.Id == caller.Id || kin.Stats.Hp <= 0 || kin.Memory is null) continue;
            if (kin.Identity.FactionId != caller.Identity.FactionId) continue;
            if (kin.Transform.Floor != caller.Transform.Floor) continue;
            if (DistSq(caller.Transform.X, caller.Transform.Y, kin.Transform.X, kin.Transform.Y) > 13f * 13f) continue;

            kin.Memory.RallyKind = kind;
            kin.Memory.RallyTargetId = targetId;
            kin.Memory.RallyX = x;
            kin.Memory.RallyY = y;
            kin.Memory.RallyUntilTick = tick + 180;
            rallied++;
        }

        if (rallied > 0)
        {
            tickEvents.Add(new WorldEventDto(
                "emote", "warcry", caller.Id,
                [caller.Transform.X, caller.Transform.Y, caller.Transform.Z],
                $"WARCRY! {caller.Identity.DisplayName} rallies the tribe!",
                Color: "#ff6e40", Floor: caller.Transform.Floor));
        }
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
        int floor = goblin.Transform.Floor;

        // Smart Anima Overdrive upkeep management
        if (mem.CurrentGoal == "attack")
        {
            if (goblin.Stats.Anima >= 55f) goblin.Stats.PassiveOverdriveOn = true;
            else if (goblin.Stats.Anima < 25f) goblin.Stats.PassiveOverdriveOn = false;
        }
        else if (goblin.Stats.PassiveOverdriveOn)
        {
            goblin.Stats.PassiveOverdriveOn = false;
        }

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

        // Anti-Stuck Watchdog: detect mobs rubbing against walls & turn cornered flee into Last Stand!
        if (mem.LastProgressTick == 0)
        {
            mem.LastProgressX = gx;
            mem.LastProgressY = gy;
            mem.LastProgressTick = tick;
        }
        else
        {
            float movedSq = DistSq(gx, gy, mem.LastProgressX, mem.LastProgressY);
            if (movedSq >= 0.28f * 0.28f)
            {
                mem.LastProgressX = gx;
                mem.LastProgressY = gy;
                mem.LastProgressTick = tick;
            }
            else if (dist > 0.85f && tick >= mem.LastProgressTick + 24)
            {
                goblin.Path.Clear();
                if (mem.CurrentGoal == "flee")
                {
                    if (allEntities.TryGetValue(mem.GoalTargetId, out var threat) && threat.Stats.Hp > 0 && threat.Transform.Floor == floor)
                    {
                        if (TryFindEscapeTile(goblin, threat.Transform.X, threat.Transform.Y, floor, chunk, out float ex, out float ey) &&
                            DistSq(ex, ey, mem.GoalX, mem.GoalY) > 1.2f * 1.2f)
                        {
                            mem.GoalX = ex;
                            mem.GoalY = ey;
                        }
                        else if (threat.Transform.Z < 1.8f)
                        {
                            mem.CorneredUntilTick = tick + 120;
                            mem.CurrentGoal = "attack";
                            mem.GoalX = threat.Transform.X;
                            mem.GoalY = threat.Transform.Y;
                            tickEvents.Add(new WorldEventDto("emote", "goblin_cornered", goblin.Id, [gx, gy, goblin.Transform.Z],
                                $"{goblin.Identity.DisplayName} is cornered and fights back!", Color: "#ff9e64", Floor: floor));
                        }
                    }
                    else
                    {
                        mem.CurrentGoal = "patrol";
                    }
                }
                else if (mem.CurrentGoal == "patrol")
                {
                    mem.GoalX = mem.HomeX + 0.5f + (float)(_rng.NextDouble() * 4.0 - 2.0);
                    mem.GoalY = mem.HomeY + 0.5f + (float)(_rng.NextDouble() * 4.0 - 2.0);
                }
                mem.LastProgressX = gx;
                mem.LastProgressY = gy;
                mem.LastProgressTick = tick;
                dx = mem.GoalX - gx;
                dy = mem.GoalY - gy;
                dist = MathF.Sqrt(dx * dx + dy * dy);
            }
        }

        // Goal-specific arrival & combat actions
        float steerTargetX = mem.GoalX;
        float steerTargetY = mem.GoalY;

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
                        mem.RecordEpisode(MemoryVerb.FedBy, feederId, (short)gx, (short)gy, (sbyte)floor, tick, importance: 205);
                        mem.HasUrgentGossip = true;
                        string stance = rec.Trust >= 35 ? "ALLY" : rec.Trust >= 0 ? "NEUTRAL" : "CAUTIOUS";
                        tickEvents.Add(new WorldEventDto(
                            "emote", "goblin_fed", goblin.Id, [gx, gy, goblin.Transform.Z],
                            $"{goblin.Identity.DisplayName} ate your meat! (Trust: {rec.Trust} -> {stance})",
                            Floor: floor));
                    }
                    mem.CurrentGoal = "patrol";
                    goblin.Input.MoveX = 0;
                    goblin.Input.MoveY = 0;
                    return;
                }
                break;
            }

            case "scavenge":
            {
                var item = worldItems.FirstOrDefault(i => i.Id == mem.GoalTargetId);
                if (item is null || item.Floor != floor)
                {
                    mem.CurrentGoal = "patrol";
                    break;
                }
                steerTargetX = item.X;
                steerTargetY = item.Y;
                break;
            }

            case "gossip":
            {
                if (allEntities.TryGetValue(mem.GoalTargetId, out var kin) && kin.Memory is not null && dist <= 2.6f)
                {
                    int shared = MemoryComponent.TransferGossip(mem, kin.Memory, tick, listenerFearless: IsFearless(kin));
                    MemoryComponent.TransferGossip(kin.Memory, mem, tick, listenerFearless: IsFearless(goblin));
                    mem.HasUrgentGossip = false;
                    mem.LastGossipTick = tick;
                    kin.Memory.LastGossipTick = tick;
                    if (shared > 0)
                    {
                        tickEvents.Add(new WorldEventDto(
                            "emote", "goblin_gossip", goblin.Id, [gx, gy, goblin.Transform.Z],
                            $"{goblin.Identity.DisplayName} gossiped with {kin.Identity.DisplayName}",
                            Floor: floor));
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
                if (allEntities.TryGetValue(mem.GoalTargetId, out var victim) && victim.Stats.Hp > 0f)
                {
                    // Symmetric skill casting: ANY wild mob with enough Anima & MP can fire [Q] at mid-range!
                    if (goblin.Stats.Anima >= 35f && goblin.Stats.Mp >= 10f && dist >= 2.4f && dist <= 8.5f)
                    {
                        executeCastAbility(goblin, "q", victim.Transform.X, victim.Transform.Y);
                    }
                    if (goblin.Stats.Anima >= 45f && goblin.Stats.Mp >= 12f && dist >= 1.5f && dist <= 6.5f &&
                        goblin.Body.ArchetypeId is "hobgoblin" or "ogre_warlord")
                    {
                        executeCastAbility(goblin, "w", victim.Transform.X, victim.Transform.Y);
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

                    // Pack flanking offset so squads surround targets instead of stacking single-file!
                    if (dist > reach && dist < 5.5f)
                    {
                        int lane = (int)(goblin.Id % 3) - 1; // -1, 0, +1
                        if (lane != 0)
                        {
                            float baseAng = MathF.Atan2(gy - victim.Transform.Y, gx - victim.Transform.X);
                            float flankAng = baseAng + lane * (MathF.PI / 4f);
                            steerTargetX = Math.Clamp(victim.Transform.X + MathF.Cos(flankAng) * 1.1f, 1f, Chunk32.Size - 1f);
                            steerTargetY = Math.Clamp(victim.Transform.Y + MathF.Sin(flankAng) * 1.1f, 1f, Chunk32.Size - 1f);
                        }
                    }
                }
                else
                {
                    mem.CurrentGoal = "patrol";
                }
                break;
            }

            case "raid":
            {
                int wx = (int)MathF.Floor(mem.GoalX);
                int wy = (int)MathF.Floor(mem.GoalY);
                if (!chunk.InBounds(wx, wy) || chunk.GetStruct(wx, wy, floor) is not (104 or 106 or 108 or 113))
                {
                    mem.CurrentGoal = "patrol";
                    break;
                }
                if (dist <= 1.75f)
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
                    int layer = Chunk32.StructLayer(floor);
                    if (chunk.GetStruct(bx, by, floor) == 0 && chunk.SetStruct(bx, by, floor, 104))
                    {
                        tickTileChanges.Add(new TileChange(bx, by, layer, 104));
                        mem.LastBuildTick = tick;
                        tickEvents.Add(new WorldEventDto(
                            "tile_build", "goblin_barricade", goblin.Id, [bx + 0.5f, by + 0.5f, 1f],
                            $"{goblin.Identity.DisplayName} fortified the goblin camp!",
                            Floor: floor));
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

        // A* obstacle-avoiding steering toward target
        if (dist > 0.35f)
        {
            float speedScale = mem.CurrentGoal switch
            {
                "flee"     => 1.0f,
                "attack"   => 0.96f,
                "scavenge" => 0.95f,
                "eat"      => 0.90f,
                "gossip"   => 0.85f,
                "raid"     => 0.85f,
                "patrol"   => 0.55f,
                _          => 0.78f
            };
            bool canSwim = (goblin.Body.Movement & MovementModes.Swim) != 0;
            var (steerX, steerY) = pathfinder.ComputeSteerDirection(
                chunk, goblin.Path, tick, gx, gy, steerTargetX, steerTargetY,
                goblin.Transform.Radius, isFlying: false, canSwim: canSwim, false, floor);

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
