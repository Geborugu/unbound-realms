using SandboxMmo.Server.Data;

namespace SandboxMmo.Server.Simulation.Combat;

public enum AutoAttackPhase : byte
{
    Idle   = 0,
    Windup = 1
}

public sealed record SpellMacroDef(string Id, string Name, string SlotKey, List<string> Steps);

public readonly record struct CastModifierSnapshot(
    float DamageMult,
    float CdMult,
    float LifestealRatio,
    int SplitCount,
    bool AddSlow,
    float RangeMult,
    int ChainBounces = 0,
    float StructureMult = 1f
)
{
    public static CastModifierSnapshot Identity => new(1f, 1f, 0f, 1, false, 1f, 0, 1f);
}

public sealed class CombatStateComponent
{
    // Albion-style move-to waypoint (WASD cancels it instantly)
    public bool HasMoveGoal { get; set; }
    public float MoveGoalX { get; set; }
    public float MoveGoalY { get; set; }
    public bool AttackMoveActive { get; set; }

    // LoL-style Auto-Attack state machine (supports orb-walking / stutter-stepping)
    public ulong AutoTargetId { get; set; }
    public AutoAttackPhase AttackPhase { get; set; } = AutoAttackPhase.Idle;
    public uint WindupCompleteTick { get; set; }
    public uint NextAutoAllowedTick { get; set; }

    // Knockback impulse & status effects
    public float KnockVx { get; set; }
    public float KnockVy { get; set; }
    public float SlowFactor { get; set; } = 1f;
    public uint SlowUntilTick { get; set; }
    public float SpeedBoostFactor { get; set; } = 1f;
    public uint SpeedBoostUntilTick { get; set; }
    public float BonusArmor { get; set; }
    public uint BonusArmorUntilTick { get; set; }

    // Temporary Food Buff state (never permanent HP/MP!)
    public string? FoodBuffName { get; set; }
    public uint FoodBuffUntilTick { get; set; }
    public float FoodBonusAttack { get; set; }
    public float FoodSpeedMult { get; set; } = 1f;
    public float FoodHpRegen { get; set; }
    public float FoodMpRegen { get; set; }

    // Bleed DoT state
    public float BleedDps { get; set; }
    public uint BleedUntilTick { get; set; }
    public ulong BleedAttackerId { get; set; }
    public uint NextBleedTick { get; set; }

    // Archetype Q/W/E composable ability slots, Spell Macros & Next-Cast Modifiers
    public Dictionary<string, string> SlotAbilities { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, uint> AbilityReadyTick { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> QueuedModifiers { get; } = new();
    public Dictionary<string, SpellMacroDef> Macros { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> CustomizedMacroSlots { get; } = new(StringComparer.OrdinalIgnoreCase);
    public bool IsExecutingMacro { get; set; }

    public float GetMoveSpeedMultiplier(uint tick)
    {
        float mult = 1f;
        if (tick < SlowUntilTick) mult *= SlowFactor;
        if (tick < SpeedBoostUntilTick) mult *= SpeedBoostFactor;
        if (tick < FoodBuffUntilTick && FoodSpeedMult > 0f) mult *= FoodSpeedMult;
        return mult;
    }

    public float GetEffectiveFoodBonusAttack(uint tick) =>
        tick < FoodBuffUntilTick ? FoodBonusAttack : 0f;

    public float GetEffectiveBonusArmor(uint tick) =>
        tick < BonusArmorUntilTick ? BonusArmor : 0f;

    public void ClearMoveGoal()
    {
        HasMoveGoal = false;
        AttackMoveActive = false;
    }

    public void CancelWindup()
    {
        if (AttackPhase == AutoAttackPhase.Windup)
        {
            AttackPhase = AutoAttackPhase.Idle;
        }
    }
}

public sealed class ActiveProjectile
{
    public ulong Id { get; init; }
    public ulong OwnerId { get; init; }
    public uint FactionId { get; init; }
    public string AbilityId { get; init; } = string.Empty;
    public float X { get; set; }
    public float Y { get; set; }
    public float Z { get; set; } = 1.0f;
    public int Floor { get; set; }
    public float Vx { get; set; }
    public float Vy { get; set; }
    public float Speed { get; init; }
    public float Radius { get; init; }
    public float RemainingDist { get; set; }
    public string Color { get; init; } = "#7ee787";
    public bool IsHomingAuto { get; init; }
    public ulong HomingTargetId { get; init; }
    public float AutoDamage { get; init; }
    public float DamageMult { get; init; } = 1f;
    public float LifestealRatio { get; init; }
    public bool AddSlow { get; init; }
    public int ChainBounces { get; init; }
    public float StructureMult { get; init; } = 1f;
    public AbilityPayloadDef[] Payloads { get; init; } = [];
}

public sealed class ActiveTelegraph
{
    public ulong Id { get; init; }
    public ulong CasterId { get; init; }
    public uint FactionId { get; init; }
    public string AbilityId { get; init; } = string.Empty;
    public ushort AbilityHash { get; init; }
    public string Shape { get; init; } = "circle"; // "circle" | "cone"
    public float X { get; init; }
    public float Y { get; init; }
    public float Z { get; init; } = 1.0f;
    public int Floor { get; init; }
    public float YawRad { get; init; }
    public float Range { get; init; }
    public float ArcRad { get; init; }
    public float Radius { get; init; }
    public uint StartTick { get; init; }
    public uint DetonateTick { get; init; }
    public string Color { get; init; } = "#ff7b00";
    public bool IsDiveSlam { get; init; }
    public float DamageMult { get; init; } = 1f;
    public float LifestealRatio { get; init; }
    public bool AddSlow { get; init; }
    public int ChainBounces { get; init; }
    public float StructureMult { get; init; } = 1f;
    public AbilityPayloadDef[] Payloads { get; init; } = [];

    public static ushort HashAbilityId(string id)
    {
        uint h = 2166136261u;
        foreach (char c in id)
        {
            h ^= c;
            h *= 16777619u;
        }
        return (ushort)((h & 0xFFFF) == 0 ? 1 : (h & 0xFFFF));
    }

    public bool ContainsPoint(float px, float py, float entityRadius = 0.35f)
    {
        float dx = px - X;
        float dy = py - Y;
        float dist = MathF.Sqrt(dx * dx + dy * dy);

        if (Shape == "circle")
        {
            return dist <= Radius + entityRadius;
        }

        // Cone check
        if (dist > Range + entityRadius) return false;
        if (dist < 0.2f) return true;
        float angle = MathF.Atan2(dy, dx);
        float diff = MathF.Abs(NormalizeAngle(angle - YawRad));
        return diff <= (ArcRad * 0.5f) + 0.15f;
    }

    private static float NormalizeAngle(float a)
    {
        while (a > MathF.PI) a -= MathF.PI * 2f;
        while (a < -MathF.PI) a += MathF.PI * 2f;
        return a;
    }
}
