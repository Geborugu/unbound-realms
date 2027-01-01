using SandboxMmo.Server.Data;
using SandboxMmo.Server.Simulation.Spatial;

namespace SandboxMmo.Server.Simulation.Ecs;

public sealed class TransformationService
{
    private readonly GameDataCatalog _catalog;

    public TransformationService(GameDataCatalog catalog)
    {
        _catalog = catalog;
    }

    public bool TryTransform(
        Entity entity,
        string targetArchetypeId,
        Chunk32 chunk,
        List<TileChange> crushedTiles,
        out string? failReason)
    {
        failReason = null;
        if (!_catalog.Archetypes.TryGetValue(targetArchetypeId, out var def))
        {
            failReason = $"Unknown archetype '{targetArchetypeId}'.";
            return false;
        }

        float newRadius = def.BaseRadius * entity.Body.Scale;
        bool canCrush = def.InnateTraits.Contains("siege_crusher", StringComparer.OrdinalIgnoreCase);

        // If grounded at Z1, validate clearance against solid tiles on current floor
        if (entity.Transform.Z < 1.8f)
        {
            int floor = entity.Transform.Floor;
            int structLayer = Chunk32.StructLayer(floor);
            var blocking = chunk.GetOverlappingSolidTiles(entity.Transform.X, entity.Transform.Y, newRadius, _catalog, floor);
            foreach (var (tx, ty, tileId) in blocking)
            {
                bool crushable = tileId != 0 && _catalog.HasTileTag(tileId, "crushable");
                if (!canCrush || !crushable)
                {
                    failReason = "Not enough space to transform here.";
                    return false;
                }
            }

            if (canCrush && blocking.Count > 0)
            {
                foreach (var (tx, ty, _) in blocking)
                {
                    chunk.SetTile(tx, ty, structLayer, 0);
                    crushedTiles.Add(new TileChange(tx, ty, structLayer, 0));
                }
            }
        }

        ApplyArchetypeUnchecked(entity, def);
        return true;
    }

    public void ApplyArchetypeUnchecked(Entity entity, ArchetypeDef def)
    {
        float hpRatio = entity.Stats.MaxHp > 0f
            ? Math.Clamp(entity.Stats.Hp / entity.Stats.MaxHp, 0.05f, 1f)
            : 1f;
        float mpRatio = entity.Stats.MaxMp > 0f
            ? Math.Clamp(entity.Stats.Mp / entity.Stats.MaxMp, 0.10f, 1f)
            : 1f;

        entity.Body.ArchetypeId = def.Id;
        entity.Body.Movement = def.MovementFlags;
        entity.Body.Diet = def.DietFlags;
        entity.Body.ActiveTraits.Clear();
        foreach (var trait in def.InnateTraits)
        {
            entity.Body.ActiveTraits.Add(trait);
        }

        entity.Transform.Radius = def.BaseRadius * entity.Body.Scale;
        entity.Transform.Height = def.BaseHeight * entity.Body.Scale;

        // Ground entity if new form cannot fly
        if ((entity.Body.Movement & MovementModes.Fly) == 0 && entity.Transform.Z > 1.0f)
        {
            entity.Transform.Z = 1.0f;
            entity.Transform.IsGrounded = true;
        }

        entity.Stats.MaxHp = def.BaseStats.MaxHp;
        entity.Stats.Hp = MathF.Round(def.BaseStats.MaxHp * hpRatio);
        entity.Stats.MaxMp = MathF.Max(20f, def.BaseStats.MaxMp);
        entity.Stats.Mp = MathF.Round(entity.Stats.MaxMp * mpRatio);
        entity.Stats.MpRegenPerSec = MathF.Max(1f, def.BaseStats.MpRegenPerSec);
        entity.Stats.PassiveName = string.IsNullOrWhiteSpace(def.PassiveName) ? "Overdrive" : def.PassiveName;
        entity.Stats.PassiveDrainPerSec = def.PassiveDrainPerSec > 0f ? def.PassiveDrainPerSec : 8f;
        entity.Stats.MoveSpeed = def.BaseStats.MoveSpeed;
        entity.Stats.Armor = def.BaseStats.Armor;
        entity.Stats.AttackPower = def.BaseStats.AttackPower;
        entity.Stats.AttackRange = MathF.Max(1.2f, def.BaseStats.AttackRange);
        entity.Stats.AttackWindupTicks = Math.Max(1, (int)MathF.Round(def.BaseStats.AttackWindupSec * WorldSimulation.TickRateHz));
        entity.Stats.AttackCooldownTicks = Math.Max(6, (int)MathF.Round(def.BaseStats.AttackCooldownSec * WorldSimulation.TickRateHz));
        entity.Stats.AutoProjectileSpeed = def.BaseStats.AutoProjectileSpeed;
        entity.Stats.CarryCapacity = def.BaseStats.CarryCapacity;
        entity.Stats.SightRange = def.BaseStats.SightRange;
        entity.Stats.PowerBudgetMax = def.BaseStats.PowerBudgetBase;

        // Ensure evolution lineage records the starting archetype once
        if (entity.Progression.EvolutionHistory.Count == 0)
        {
            entity.Progression.EvolutionHistory.Add(def.Id);
        }

        // Grant classless starter composable skills & modifiers identically to ALL entities
        string[] starterSkills =
        [
            "ice_bolt", "empower_next", "frost_infuse", "quicken_next", "arcane_shield",
            "dagger_lunge", "bow_volley", "fireball", "stone_barrier", "necrotic_bolt",
            "chain_bounce", "siege_breaker"
        ];
        foreach (var sid in starterSkills)
        {
            if (_catalog.Abilities.ContainsKey(sid))
            {
                entity.Progression.KnownSkills.Add(sid);
                entity.Progression.SkillMastery.TryAdd(sid, 0f);
            }
        }

        // Swap Q/W/E composable abilities cleanly from archetype data and seed default macros
        entity.Combat.SlotAbilities.Clear();
        if (def.Abilities is { Length: > 0 })
        {
            string[] slotNames = ["q", "w", "e"];
            for (int i = 0; i < Math.Min(slotNames.Length, def.Abilities.Length); i++)
            {
                string aid = def.Abilities[i];
                entity.Combat.SlotAbilities[slotNames[i]] = aid;
                entity.Progression.KnownSkills.Add(aid);
                entity.Progression.SkillMastery.TryAdd(aid, 0f);

                if (!entity.Combat.CustomizedMacroSlots.Contains(slotNames[i]))
                {
                    string display = _catalog.Abilities.TryGetValue(aid, out var adef) ? adef.Name : aid;
                    entity.Combat.Macros[slotNames[i]] = new Combat.SpellMacroDef(
                        Id: slotNames[i],
                        Name: display,
                        SlotKey: slotNames[i],
                        Steps: [aid]);
                }
            }
        }

        // Seed default [R] Anima-Thrifty Combo Macro if not yet customized
        if (!entity.Combat.CustomizedMacroSlots.Contains("r") && !entity.Combat.Macros.ContainsKey("r"))
        {
            entity.Combat.Macros["r"] = new Combat.SpellMacroDef(
                Id: "r",
                Name: "Frost Burst",
                SlotKey: "r",
                Steps: ["empower_next", "frost_infuse", "ice_bolt"]);
        }

        entity.Combat.CancelWindup();

        entity.Appearance.AssetKey = def.AssetKey;
        entity.Appearance.VisualScale = entity.Body.Scale;
        entity.Appearance.VisualTags.Clear();
        foreach (var trait in def.InnateTraits)
        {
            entity.Appearance.VisualTags.Add(trait);
        }

        entity.AppearanceDirty = true;
    }
}
