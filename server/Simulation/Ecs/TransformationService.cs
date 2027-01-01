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

        // If grounded at Z1, validate clearance against solid Z1 tiles
        if (entity.Transform.Z < 1.8f)
        {
            var blocking = chunk.GetOverlappingSolidTiles(entity.Transform.X, entity.Transform.Y, newRadius, _catalog);
            foreach (var (tx, ty, tileId) in blocking)
            {
                bool crushable = _catalog.HasTileTag(tileId, "crushable");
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
                    chunk.SetTile(tx, ty, 1, 0);
                    crushedTiles.Add(new TileChange(tx, ty, 1, 0));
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

        // Swap Q/W/E composable abilities cleanly from archetype data
        entity.Combat.SlotAbilities.Clear();
        if (def.Abilities is { Length: > 0 })
        {
            string[] slotNames = ["q", "w", "e"];
            for (int i = 0; i < Math.Min(slotNames.Length, def.Abilities.Length); i++)
            {
                string aid = def.Abilities[i];
                entity.Combat.SlotAbilities[slotNames[i]] = aid;
                entity.Progression.SkillMastery.TryAdd(aid, 0f);
            }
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
