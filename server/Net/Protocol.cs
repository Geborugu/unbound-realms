using System.Text.Json;
using System.Text.Json.Serialization;

namespace SandboxMmo.Server.Net;

public static class Opcode
{
    public const ushort Welcome          = 0x00;
    public const ushort ChunkSnapshot    = 0x01;
    public const ushort TileDeltaBatch   = 0x02;
    public const ushort EntitySpawn      = 0x03;
    public const ushort EntityDeltaBatch = 0x04;
    public const ushort EntityDespawn    = 0x05;
    public const ushort WorldEventBatch  = 0x06;
    public const ushort FollowerTelemetry = 0x07;
    public const ushort MapIntelReveal   = 0x08;
    public const ushort WorldItemSync    = 0x09;
    public const ushort AiDebugSnapshot  = 0x0A;
    public const ushort CombatStateSync  = 0x0B;
    public const ushort NpcDialogue      = 0x0C;
    public const ushort DebugResponse    = 0x0D;

    // Client -> Server
    public const ushort PlayerInput      = 0x10;
    public const ushort UploadScript     = 0x11;
    public const ushort RtsCommand       = 0x12;
    public const ushort SaveMacro        = 0x13;
    public const ushort TradeAction      = 0x14;
    public const ushort DebugCommand     = 0x15;
}

public sealed record PacketEnvelope(
    [property: JsonPropertyName("op")] ushort Op,
    [property: JsonPropertyName("tick")] uint Tick,
    [property: JsonPropertyName("seq")] uint Seq,
    [property: JsonPropertyName("d")] object? Data
);

public sealed record ItemDefDto(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("category")] string Category,
    [property: JsonPropertyName("color")] string Color,
    [property: JsonPropertyName("desc")] string Description,
    [property: JsonPropertyName("bonusAtk")] float BonusAttack = 0f,
    [property: JsonPropertyName("bonusArmor")] float BonusArmor = 0f,
    [property: JsonPropertyName("siegeMult")] float SiegeMult = 1f,
    [property: JsonPropertyName("healHp")] float HealHp = 0f,
    [property: JsonPropertyName("restoreMp")] float RestoreMp = 0f,
    [property: JsonPropertyName("buffSec")] float BuffDurationSec = 0f,
    [property: JsonPropertyName("bloodGain")] int BloodGain = 0,
    [property: JsonPropertyName("recipe")] Dictionary<string, int>? Recipe = null
);

public sealed record WelcomePayload(
    [property: JsonPropertyName("selfId")] ulong SelfId,
    [property: JsonPropertyName("tickRate")] int TickRate,
    [property: JsonPropertyName("chunkSize")] int ChunkSize,
    [property: JsonPropertyName("items")] List<ItemDefDto>? Items = null
);

public sealed record ChunkLayerDto(
    [property: JsonPropertyName("z")] int Z,
    [property: JsonPropertyName("rle")] List<int[]> Rle
);

public sealed record ChunkSnapshotPayload(
    [property: JsonPropertyName("cx")] int Cx,
    [property: JsonPropertyName("cy")] int Cy,
    [property: JsonPropertyName("size")] int Size,
    [property: JsonPropertyName("layers")] List<ChunkLayerDto> Layers
);

public sealed record TileDeltaDto(
    [property: JsonPropertyName("x")] int X,
    [property: JsonPropertyName("y")] int Y,
    [property: JsonPropertyName("z")] int Z,
    [property: JsonPropertyName("tileId")] ushort TileId
);

public sealed record TileDeltaBatchPayload(
    [property: JsonPropertyName("t")] List<TileDeltaDto> Tiles
);

public sealed record EntitySpawnPayload(
    [property: JsonPropertyName("id")] ulong Id,
    [property: JsonPropertyName("x")] float X,
    [property: JsonPropertyName("y")] float Y,
    [property: JsonPropertyName("z")] float Z,
    [property: JsonPropertyName("yaw")] float Yaw,
    [property: JsonPropertyName("r")] float Radius,
    [property: JsonPropertyName("h")] float Height,
    [property: JsonPropertyName("archetype")] string Archetype,
    [property: JsonPropertyName("asset")] string Asset,
    [property: JsonPropertyName("palette")] uint Palette,
    [property: JsonPropertyName("scale")] float Scale,
    [property: JsonPropertyName("tags")] List<string> Tags,
    [property: JsonPropertyName("faction")] uint Faction,
    [property: JsonPropertyName("hp")] float Hp,
    [property: JsonPropertyName("maxHp")] float MaxHp,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("ai")] string? AiGoal = null,
    [property: JsonPropertyName("owner")] ulong? OwnerId = null,
    [property: JsonPropertyName("rootOwner")] ulong? RootOwnerId = null,
    [property: JsonPropertyName("depth")] int Depth = 0,
    [property: JsonPropertyName("sight")] float SightRange = 14f,
    [property: JsonPropertyName("anima")] float Anima = 0f,
    [property: JsonPropertyName("passive")] bool PassiveOn = false,
    [property: JsonPropertyName("floor")] int Floor = 0
);

public sealed record EntityDeltaDto(
    [property: JsonPropertyName("id")] ulong Id,
    [property: JsonPropertyName("x")] float? X = null,
    [property: JsonPropertyName("y")] float? Y = null,
    [property: JsonPropertyName("z")] float? Z = null,
    [property: JsonPropertyName("yaw")] float? Yaw = null,
    [property: JsonPropertyName("hp")] float? Hp = null,
    [property: JsonPropertyName("st")] string? State = null,
    [property: JsonPropertyName("ai")] string? AiGoal = null,
    [property: JsonPropertyName("anima")] float? Anima = null,
    [property: JsonPropertyName("passive")] bool? PassiveOn = null,
    [property: JsonPropertyName("floor")] int? Floor = null
);

public sealed record EntityDeltaBatchPayload(
    [property: JsonPropertyName("e")] List<EntityDeltaDto> Entities
);

public sealed record EntityDespawnPayload(
    [property: JsonPropertyName("id")] ulong Id,
    [property: JsonPropertyName("reason")] string Reason
);

public sealed record WorldEventDto(
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("key")] string Key,
    [property: JsonPropertyName("src")] ulong SourceId,
    [property: JsonPropertyName("pos")] float[] Pos,
    [property: JsonPropertyName("msg")] string? Message = null,
    [property: JsonPropertyName("val")] float? Value = null,
    [property: JsonPropertyName("color")] string? Color = null,
    [property: JsonPropertyName("floor")] int? Floor = null
);

public sealed record WorldEventBatchPayload(
    [property: JsonPropertyName("ev")] List<WorldEventDto> Events
);

public sealed record MapIntelEntryDto(
    [property: JsonPropertyName("verb")] string Verb,
    [property: JsonPropertyName("x")] int X,
    [property: JsonPropertyName("y")] int Y,
    [property: JsonPropertyName("z")] int Z,
    [property: JsonPropertyName("tick")] uint Tick,
    [property: JsonPropertyName("imp")] int Importance,
    [property: JsonPropertyName("conf")] int Confidence,
    [property: JsonPropertyName("label")] string Label,
    [property: JsonPropertyName("floor")] int Floor = 0
);

public sealed record MapIntelRevealPayload(
    [property: JsonPropertyName("source")] string SourceName,
    [property: JsonPropertyName("entries")] List<MapIntelEntryDto> Entries
);

public sealed record WorldItemDto(
    [property: JsonPropertyName("id")] ulong Id,
    [property: JsonPropertyName("key")] string Key,
    [property: JsonPropertyName("x")] float X,
    [property: JsonPropertyName("y")] float Y,
    [property: JsonPropertyName("z")] float Z,
    [property: JsonPropertyName("anima")] int Anima = 0,
    [property: JsonPropertyName("label")] string? Label = null,
    [property: JsonPropertyName("floor")] int Floor = 0
);

public sealed record WorldItemSyncPayload(
    [property: JsonPropertyName("items")] List<WorldItemDto> Items
);

public sealed record AiMindSummaryDto(
    [property: JsonPropertyName("id")] ulong Id,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("hp")] int Hp,
    [property: JsonPropertyName("maxHp")] int MaxHp,
    [property: JsonPropertyName("goal")] string Goal,
    [property: JsonPropertyName("trust")] int Trust,
    [property: JsonPropertyName("fear")] int Fear,
    [property: JsonPropertyName("memories")] int MemoryCount,
    [property: JsonPropertyName("weapon")] string? Weapon = null,
    [property: JsonPropertyName("armor")] string? Armor = null
);

public sealed record AiDebugSnapshotPayload(
    [property: JsonPropertyName("mobs")] List<AiMindSummaryDto> Mobs
);

public sealed record FollowerTelemetryItemDto(
    [property: JsonPropertyName("id")] ulong Id,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("archetype")] string Archetype,
    [property: JsonPropertyName("depth")] int Depth,
    [property: JsonPropertyName("parentId")] ulong ParentId,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("tier")] int Tier,
    [property: JsonPropertyName("pathfinding")] bool EnablePathfinding,
    [property: JsonPropertyName("build")] bool EnableBuild,
    [property: JsonPropertyName("bw")] int BandwidthCost,
    [property: JsonPropertyName("instr")] int InstrUsed,
    [property: JsonPropertyName("budget")] int InstrBudget,
    [property: JsonPropertyName("wood")] int Wood,
    [property: JsonPropertyName("anima")] int Anima,
    [property: JsonPropertyName("mp")] int Mp,
    [property: JsonPropertyName("maxMp")] int MaxMp,
    [property: JsonPropertyName("deaths")] int Deaths,
    [property: JsonPropertyName("passive")] bool PassiveOn,
    [property: JsonPropertyName("err")] string? LastError,
    [property: JsonPropertyName("lua")] string LuaSource,
    [property: JsonPropertyName("blocks")] string? BlockGraphJson,
    [property: JsonPropertyName("logs")] List<string> Logs,
    [property: JsonPropertyName("stone")] int Stone = 0,
    [property: JsonPropertyName("gold")] int Gold = 0,
    [property: JsonPropertyName("floor")] int Floor = 0
);

public sealed record FollowerTelemetryPayload(
    [property: JsonPropertyName("powerUsed")] int PowerUsed,
    [property: JsonPropertyName("powerMax")] int PowerMax,
    [property: JsonPropertyName("followers")] List<FollowerTelemetryItemDto> Followers
);

public sealed record ProjectileDto(
    [property: JsonPropertyName("id")] ulong Id,
    [property: JsonPropertyName("x")] float X,
    [property: JsonPropertyName("y")] float Y,
    [property: JsonPropertyName("vx")] float Vx,
    [property: JsonPropertyName("vy")] float Vy,
    [property: JsonPropertyName("r")] float Radius,
    [property: JsonPropertyName("color")] string Color,
    [property: JsonPropertyName("floor")] int Floor = 0
);

public sealed record TelegraphDto(
    [property: JsonPropertyName("id")] ulong Id,
    [property: JsonPropertyName("shape")] string Shape,
    [property: JsonPropertyName("x")] float X,
    [property: JsonPropertyName("y")] float Y,
    [property: JsonPropertyName("yaw")] float Yaw,
    [property: JsonPropertyName("range")] float Range,
    [property: JsonPropertyName("arc")] float ArcRad,
    [property: JsonPropertyName("r")] float Radius,
    [property: JsonPropertyName("prog")] float Progress,
    [property: JsonPropertyName("color")] string Color,
    [property: JsonPropertyName("floor")] int Floor = 0
);

public sealed record ClaimDto(
    [property: JsonPropertyName("id")] ulong Id,
    [property: JsonPropertyName("ownerId")] ulong OwnerId,
    [property: JsonPropertyName("faction")] uint FactionId,
    [property: JsonPropertyName("ownerName")] string OwnerName,
    [property: JsonPropertyName("floor")] int Floor,
    [property: JsonPropertyName("x")] int X,
    [property: JsonPropertyName("y")] int Y,
    [property: JsonPropertyName("r")] float Radius,
    [property: JsonPropertyName("hp")] int Hp,
    [property: JsonPropertyName("maxHp")] int MaxHp
);

public sealed record ShopDto(
    [property: JsonPropertyName("merchantId")] ulong MerchantId,
    [property: JsonPropertyName("name")] string MerchantName,
    [property: JsonPropertyName("floor")] int Floor,
    [property: JsonPropertyName("x")] float X,
    [property: JsonPropertyName("y")] float Y,
    [property: JsonPropertyName("buyItem")] string BuyItem,
    [property: JsonPropertyName("buyQty")] int BuyQty,
    [property: JsonPropertyName("sellItem")] string SellItem,
    [property: JsonPropertyName("sellQty")] int SellQty,
    [property: JsonPropertyName("stock")] int Stock
);

public sealed record NpcDialoguePayload(
    [property: JsonPropertyName("merchantId")] ulong MerchantId,
    [property: JsonPropertyName("name")] string MerchantName,
    [property: JsonPropertyName("reply")] string Reply,
    [property: JsonPropertyName("isOwner")] bool IsOwner,
    [property: JsonPropertyName("shop")] ShopDto? Shop = null,
    [property: JsonPropertyName("inventory")] Dictionary<string, int>? MerchantInventory = null
);

public sealed class TradeActionPayload
{
    [JsonPropertyName("action")] public string Action { get; set; } = string.Empty; // "talk" | "buy_shop" | "offer_trade" | "stock_follower" | "take_follower"
    [JsonPropertyName("targetId")] public ulong TargetId { get; set; }
    [JsonPropertyName("item")] public string Item { get; set; } = string.Empty;
    [JsonPropertyName("qty")] public int Qty { get; set; }
    [JsonPropertyName("msg")] public string? Message { get; set; }
}

public sealed class DebugCommandPayload
{
    [JsonPropertyName("cmd")] public string Command { get; set; } = string.Empty;
}

public sealed record DebugResponsePayload(
    [property: JsonPropertyName("lines")] List<string> Lines,
    [property: JsonPropertyName("ok")] bool Ok = true
);

public sealed record AbilitySlotDto(
    [property: JsonPropertyName("slot")] string Slot,
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("cd")] float CooldownRem,
    [property: JsonPropertyName("maxCd")] float MaxCooldown,
    [property: JsonPropertyName("color")] string Color,
    [property: JsonPropertyName("mastery")] float Mastery = 0f,
    [property: JsonPropertyName("animaCost")] float AnimaCost = 10f,
    [property: JsonPropertyName("mpCost")] float MpCost = 8f,
    [property: JsonPropertyName("childId")] string? ChildId = null,
    [property: JsonPropertyName("childName")] string? ChildName = null,
    [property: JsonPropertyName("childCost")] float ChildCost = 0f,
    [property: JsonPropertyName("canUnlock")] bool CanUnlockChild = false
);

public sealed record KnownSkillDto(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("category")] string Category,
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("animaCost")] float AnimaCost,
    [property: JsonPropertyName("mpCost")] float MpCost,
    [property: JsonPropertyName("cd")] float CooldownSec,
    [property: JsonPropertyName("mastery")] float Mastery,
    [property: JsonPropertyName("color")] string Color,
    [property: JsonPropertyName("childId")] string? ChildId = null,
    [property: JsonPropertyName("childName")] string? ChildName = null,
    [property: JsonPropertyName("childCost")] float ChildCost = 0f,
    [property: JsonPropertyName("canUnlock")] bool CanUnlock = false
);

public sealed record MacroDto(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("slot")] string Slot,
    [property: JsonPropertyName("steps")] List<string> Steps,
    [property: JsonPropertyName("totalAnima")] float TotalAnima,
    [property: JsonPropertyName("totalMp")] float TotalMp
);

public sealed record EvolutionNodeDto(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("displayName")] string DisplayName,
    [property: JsonPropertyName("tier")] int Tier,
    [property: JsonPropertyName("unlocked")] bool Unlocked,
    [property: JsonPropertyName("isCurrent")] bool IsCurrent,
    [property: JsonPropertyName("fromId")] string? FromId = null
);

public sealed record CombatStateSyncPayload(
    [property: JsonPropertyName("proj")] List<ProjectileDto> Projectiles,
    [property: JsonPropertyName("tel")] List<TelegraphDto> Telegraphs,
    [property: JsonPropertyName("slots")] List<AbilitySlotDto> AbilitySlots,
    [property: JsonPropertyName("autoId")] ulong AutoTargetId,
    [property: JsonPropertyName("atkRange")] float AttackRange,
    [property: JsonPropertyName("moveGoal")] float[]? MoveGoal,
    [property: JsonPropertyName("anima")] float Anima,
    [property: JsonPropertyName("passiveOn")] bool PassiveOn,
    [property: JsonPropertyName("passiveDrain")] float PassiveDrain,
    [property: JsonPropertyName("wildAnima")] float WildernessAnimaPool,
    [property: JsonPropertyName("mp")] float Mp = 0f,
    [property: JsonPropertyName("maxMp")] float MaxMp = 80f,
    [property: JsonPropertyName("passiveName")] string PassiveName = "Overdrive",
    [property: JsonPropertyName("blood")] int Blood = 0,
    [property: JsonPropertyName("kills")] int Kills = 0,
    [property: JsonPropertyName("magicCasts")] int MagicCasts = 0,
    [property: JsonPropertyName("evoLocked")] bool EvolutionLocked = false,
    [property: JsonPropertyName("archetype")] string Archetype = "human",
    [property: JsonPropertyName("unlockedFollowers")] List<string>? UnlockedFollowers = null,
    [property: JsonPropertyName("queuedMods")] List<string>? QueuedModifiers = null,
    [property: JsonPropertyName("knownSkills")] List<KnownSkillDto>? KnownSkills = null,
    [property: JsonPropertyName("macros")] List<MacroDto>? Macros = null,
    [property: JsonPropertyName("evoTree")] List<EvolutionNodeDto>? EvolutionTree = null,
    [property: JsonPropertyName("inventory")] Dictionary<string, int>? Inventory = null,
    [property: JsonPropertyName("currentFloor")] int CurrentFloor = 0,
    [property: JsonPropertyName("claims")] List<ClaimDto>? Claims = null,
    [property: JsonPropertyName("shops")] List<ShopDto>? Shops = null,
    [property: JsonPropertyName("weapon")] string? EquippedWeapon = null,
    [property: JsonPropertyName("armor")] string? EquippedArmor = null,
    [property: JsonPropertyName("foodBuff")] string? FoodBuffName = null,
    [property: JsonPropertyName("foodBuffSec")] float FoodBuffSec = 0f
);

public sealed class SaveMacroPayload
{
    [JsonPropertyName("slot")] public string Slot { get; set; } = "r";
    [JsonPropertyName("id")] public string Id { get; set; } = string.Empty;
    [JsonPropertyName("name")] public string Name { get; set; } = "Macro";
    [JsonPropertyName("steps")] public List<string> Steps { get; set; } = new();
    [JsonPropertyName("followerId")] public ulong FollowerId { get; set; }
}

public sealed class RtsCommandPayload
{
    [JsonPropertyName("unitIds")] public List<ulong> UnitIds { get; set; } = new();
    [JsonPropertyName("cmd")] public string Command { get; set; } = string.Empty; // "move" | "attack" | "hold" | "resume" | "toggle_passive"
    [JsonPropertyName("wx")] public float WorldX { get; set; }
    [JsonPropertyName("wy")] public float WorldY { get; set; }
    [JsonPropertyName("targetId")] public ulong TargetId { get; set; }
}

public sealed class UploadScriptPayload
{
    [JsonPropertyName("followerId")] public ulong FollowerId { get; set; }
    [JsonPropertyName("lua")] public string LuaSource { get; set; } = string.Empty;
    [JsonPropertyName("blocks")] public string? BlockGraphJson { get; set; }
    [JsonPropertyName("tier")] public int Tier { get; set; } = 2;
    [JsonPropertyName("pathfinding")] public bool EnablePathfinding { get; set; }
    [JsonPropertyName("build")] public bool EnableBuild { get; set; } = true;
}

public sealed class PlayerInputPayload
{
    [JsonPropertyName("dx")] public float Dx { get; set; }
    [JsonPropertyName("dy")] public float Dy { get; set; }
    [JsonPropertyName("dz")] public float Dz { get; set; }
    [JsonPropertyName("yaw")] public float Yaw { get; set; }
    [JsonPropertyName("act")] public string? Action { get; set; }
    [JsonPropertyName("arg")] public string? Arg { get; set; }
    [JsonPropertyName("tx")] public int TileX { get; set; }
    [JsonPropertyName("ty")] public int TileY { get; set; }
    [JsonPropertyName("wx")] public float WorldX { get; set; }
    [JsonPropertyName("wy")] public float WorldY { get; set; }
}

public interface IPacketSerializer
{
    byte[] Serialize(PacketEnvelope envelope);
    (ushort Op, uint Seq, JsonElement Data)? DeserializeInbound(ReadOnlySpan<byte> payload);
}

public sealed class JsonPacketSerializer : IPacketSerializer
{
    private static readonly JsonSerializerOptions Options = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public byte[] Serialize(PacketEnvelope envelope) =>
        JsonSerializer.SerializeToUtf8Bytes(envelope, Options);

    public (ushort Op, uint Seq, JsonElement Data)? DeserializeInbound(ReadOnlySpan<byte> payload)
    {
        try
        {
            using var doc = JsonDocument.Parse(payload.ToArray());
            var root = doc.RootElement;
            if (!root.TryGetProperty("op", out var opEl)) return null;
            ushort op = opEl.GetUInt16();
            uint seq = root.TryGetProperty("seq", out var seqEl) ? seqEl.GetUInt32() : 0;
            JsonElement data = root.TryGetProperty("d", out var dEl) ? dEl.Clone() : default;
            return (op, seq, data);
        }
        catch
        {
            return null;
        }
    }
}
