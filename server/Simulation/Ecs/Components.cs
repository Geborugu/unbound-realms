namespace SandboxMmo.Server.Simulation.Ecs;

[Flags]
public enum MovementModes : ushort
{
    None   = 0,
    Walk   = 1 << 0,
    Swim   = 1 << 1,
    Fly    = 1 << 2,
    Burrow = 1 << 3,
    Climb  = 1 << 4
}

[Flags]
public enum DietFlags : ushort
{
    None    = 0,
    Plant   = 1 << 0,
    Meat    = 1 << 1,
    Corpse  = 1 << 2,
    Mineral = 1 << 3,
    Mana    = 1 << 4
}

public enum BrainKind : byte
{
    PlayerControlled = 0,
    UtilityAi        = 1,
    LuaFollower      = 2
}

public sealed class IdentityComponent
{
    public ulong EntityId { get; init; }
    public string DisplayName { get; set; } = string.Empty;
    public uint FactionId { get; set; }
    public ulong? OwnerEntityId { get; set; }
    public ulong? RootOwnerEntityId { get; set; }
    public byte ChainDepth { get; set; } // 0 = player/wild, 1 = direct follower, 2 = sub-follower
    public BrainKind Brain { get; set; }
}

public struct TransformComponent
{
    public float X;
    public float Y;
    public float Z;
    public int Floor;
    public float Vx;
    public float Vy;
    public float Vz;
    public float YawRad;
    public float Radius;
    public float Height;
    public bool IsGrounded;
}

public sealed class BodyComponent
{
    public string ArchetypeId { get; set; } = "human";
    public float Scale { get; set; } = 1.0f;
    public MovementModes Movement { get; set; }
    public DietFlags Diet { get; set; }
    public HashSet<string> ActiveTraits { get; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class VitalsAndStatsComponent
{
    public float MaxHp { get; set; }
    public float Hp { get; set; }
    public float MaxMp { get; set; } = 80f;
    public float Mp { get; set; } = 80f;
    public float MpRegenPerSec { get; set; } = 5f;
    public float MoveSpeed { get; set; }
    public float Armor { get; set; }
    public float AttackPower { get; set; }
    public float AttackRange { get; set; } = 1.8f;
    public int AttackWindupTicks { get; set; } = 3;
    public int AttackCooldownTicks { get; set; } = 14;
    public float AutoProjectileSpeed { get; set; }
    public float CarryCapacity { get; set; }
    public float SightRange { get; set; }

    // Universal Resource: Anima (replaces XP/levels/mana/power currency)
    public float Anima { get; set; } = 250f;
    public bool PassiveOverdriveOn { get; set; }
    public string PassiveName { get; set; } = "Adrenaline Overdrive";
    public float PassiveDrainPerSec { get; set; } = 8f;

    public int PowerBudgetMax { get; set; }
    public int PowerBudgetUsed { get; set; }
    public bool IsGodMode { get; set; }
}

public sealed class InventoryComponent
{
    public Dictionary<string, int> Items { get; } = new(StringComparer.OrdinalIgnoreCase);

    public int GetCount(string itemId) =>
        Items.TryGetValue(itemId, out var count) ? count : 0;

    public void Add(string itemId, int amount)
    {
        if (amount <= 0 || string.IsNullOrWhiteSpace(itemId)) return;
        Items[itemId] = GetCount(itemId) + amount;
    }

    public bool TryConsume(string itemId, int amount)
    {
        if (amount <= 0) return true;
        int cur = GetCount(itemId);
        if (cur < amount) return false;
        int next = cur - amount;
        if (next == 0) Items.Remove(itemId);
        else Items[itemId] = next;
        return true;
    }
}

public sealed class ProgressionComponent
{
    public bool EvolutionLocked { get; set; }
    public int BloodConsumed { get; set; }
    public int KillsTotal { get; set; }
    public int DeathsTotal { get; set; }
    public int MagicCastsTotal { get; set; }
    public int WeaponCastsTotal { get; set; }
    public HashSet<string> UnlockedFollowers { get; } = new(StringComparer.OrdinalIgnoreCase) { "slime", "goblin" };
    public HashSet<string> KnownSkills { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, float> SkillMastery { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> UnlockedChildSkills { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> EvolutionHistory { get; } = new();
    public HashSet<string> DiscoveredEvolutions { get; } = new(StringComparer.OrdinalIgnoreCase);

    public float GetMastery(string abilityId) =>
        SkillMastery.TryGetValue(abilityId, out var val) ? val : 0f;

    public float AddMastery(string abilityId, float delta)
    {
        float next = Math.Clamp(GetMastery(abilityId) + delta, 0f, 100f);
        SkillMastery[abilityId] = next;
        return next;
    }
}

public sealed class AppearanceComponent
{
    public string AssetKey { get; set; } = "archetype:human";
    public uint PaletteSeed { get; set; }
    public float VisualScale { get; set; } = 1.0f;
    public string ActionState { get; set; } = "idle";
    public List<string> VisualTags { get; } = new();
}

public readonly record struct QueuedAction(
    string Action,
    string? Arg,
    int TileX,
    int TileY,
    float WorldX,
    float WorldY
);

public struct InputBuffer
{
    // Strictly written ONLY by client keyboard (arrow key) packets — never overwritten by server steering!
    public float ManualMoveX;
    public float ManualMoveY;

    // Effective per-tick movement vector consumed by SimulateMovement()
    public float MoveX;
    public float MoveY;
    public float MoveZ;
    public float AimYaw;
}

public sealed class EquipmentComponent
{
    public string? WeaponItemId { get; set; }
    public string? ArmorItemId { get; set; }
}

public sealed class Entity
{
    public ulong Id => Identity.EntityId;
    public IdentityComponent Identity { get; init; } = new();
    public TransformComponent Transform;
    public BodyComponent Body { get; } = new();
    public VitalsAndStatsComponent Stats { get; } = new();
    public InventoryComponent Inventory { get; } = new();
    public EquipmentComponent Equipment { get; } = new();
    public ProgressionComponent Progression { get; } = new();
    public AppearanceComponent Appearance { get; } = new();
    public Combat.CombatStateComponent Combat { get; } = new();
    public Spatial.PathCache Path { get; } = new();
    public Ai.MemoryComponent? Memory { get; set; }
    public Scripting.FollowerComponent? Follower { get; set; }
    public InputBuffer Input;
    public Queue<QueuedAction> ActionQueue { get; } = new();

    // Combat cooldowns
    public uint NextAttackAllowedTick { get; set; }

    // Network delta tracking
    public bool AppearanceDirty { get; set; } = true;
    public float LastSentX { get; set; } = float.NaN;
    public float LastSentY { get; set; } = float.NaN;
    public float LastSentZ { get; set; } = float.NaN;
    public int LastSentFloor { get; set; } = int.MinValue;
    public float LastSentYaw { get; set; } = float.NaN;
    public float LastSentHp { get; set; } = float.NaN;
    public float LastSentAnima { get; set; } = float.NaN;
    public bool LastSentPassive { get; set; }
    public string LastSentState { get; set; } = string.Empty;
    public string LastSentAiGoal { get; set; } = string.Empty;
}
