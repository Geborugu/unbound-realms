namespace SandboxMmo.Server.Simulation.Scripting;

public enum ScriptTier : byte
{
    Reflex    = 1, // 2 Hz,  600 instr, +5 BW
    Tactical  = 2, // 4 Hz, 1800 instr, +15 BW
    Commander = 3  // 5 Hz, 4000 instr, +35 BW
}

public struct FollowerCommandBuffer
{
    public bool HasMoveVec;
    public float MoveX;
    public float MoveY;

    public bool HasMoveTo;
    public float MoveToX;
    public float MoveToY;

    public string? PrimaryAction; // "attack" | "harvest" | "dig" | "build" | "cast" | "cast_skill"
    public ulong TargetEntityId;
    public int TargetTileX;
    public int TargetTileY;
    public ushort BuildTileId;
    public string? CastSlot;
    public float CastTargetX;
    public float CastTargetY;

    public string? SayMessage;
    public bool? SetPassiveOn;

    public bool WantSacrifice;
    public bool WantSpawnSubFollower;
    public string? SpawnArchetype;
    public float SpawnSeedAnima;

    public bool HasShopConfig;
    public string? ShopBuyItem;
    public int ShopBuyQty;
    public string? ShopSellItem;
    public int ShopSellQty;

    public bool HasTradeAccept;
    public string? TradeGiveItem;
    public int TradeGiveQty;

    public bool HasTalk;
    public ulong TalkTargetId;
    public string? TalkMessage;

    public bool HasOfferTrade;
    public ulong TradeTargetId;
    public string? OfferItem;
    public int OfferQty;

    public bool HasTransferItem;
    public ulong TransferTargetId;
    public string? TransferItem;
    public int TransferQty;

    public bool HasCraft;
    public string? CraftItemId;

    public bool HasEquip;
    public string? EquipItemId;

    public bool HasUseItem;
    public string? UseItemId;

    public bool HasUseStairs;
    public int? StairsTx;
    public int? StairsTy;

    public bool HasToggleDoor;
    public int? DoorTx;
    public int? DoorTy;

    public void Clear()
    {
        HasMoveVec = false;
        MoveX = 0;
        MoveY = 0;
        HasMoveTo = false;
        MoveToX = 0;
        MoveToY = 0;
        PrimaryAction = null;
        TargetEntityId = 0;
        TargetTileX = 0;
        TargetTileY = 0;
        BuildTileId = 0;
        CastSlot = null;
        CastTargetX = 0;
        CastTargetY = 0;
        SayMessage = null;
        SetPassiveOn = null;
        WantSacrifice = false;
        WantSpawnSubFollower = false;
        SpawnArchetype = null;
        SpawnSeedAnima = 0f;
        HasShopConfig = false;
        ShopBuyItem = null;
        ShopBuyQty = 0;
        ShopSellItem = null;
        ShopSellQty = 0;
        HasTradeAccept = false;
        TradeGiveItem = null;
        TradeGiveQty = 0;
        HasTalk = false;
        TalkTargetId = 0;
        TalkMessage = null;
        HasOfferTrade = false;
        TradeTargetId = 0;
        OfferItem = null;
        OfferQty = 0;
        HasTransferItem = false;
        TransferTargetId = 0;
        TransferItem = null;
        TransferQty = 0;
        HasCraft = false;
        CraftItemId = null;
        HasEquip = false;
        EquipItemId = null;
        HasUseItem = false;
        UseItemId = null;
        HasUseStairs = false;
        StairsTx = null;
        StairsTy = null;
        HasToggleDoor = false;
        DoorTx = null;
        DoorTy = null;
    }
}

public readonly record struct ScriptExecutionResult(
    bool Success,
    int InstructionsUsed,
    string? Error,
    bool QuotaExceeded
);

public sealed record ScannedEntityInfo(
    ulong Id,
    float X,
    float Y,
    float Z,
    float Dist,
    string Relation,
    string Archetype,
    float Hp,
    float MaxHp
);

public sealed record ScannedTileInfo(
    int X,
    int Y,
    int Z,
    ushort TileId,
    string Key,
    float Dist
);

public sealed record ScannedTelegraphInfo(
    string Shape,
    float X,
    float Y,
    float Range,
    float Radius,
    float Dist
);

public sealed record ScannedShopInfo(
    ulong Id,
    string Name,
    float X,
    float Y,
    float Dist,
    string Relation,
    string BuyItem,
    int BuyQty,
    string SellItem,
    int SellQty,
    int Stock
);

public interface IScriptHostBridge
{
    // Read-only world perception (each call charges virtual instructions)
    (ulong Id, float X, float Y, float Z, float Hp, float MaxHp, float Mp, float MaxMp, int Wood, bool AttackReady, float AttackRange, float Anima, bool PassiveOn, int Deaths, int SubFollowerCount, int Depth, int Kills, int Blood, string Archetype, int Floor, int Stone, int Gold, string Weapon, string Armor) GetSelf();
    (float X, float Y, float Z, int Floor) GetHome();
    (ulong Id, float X, float Y, float Z, bool Online, int Floor)? GetOwner();
    List<ScannedEntityInfo> ScanEntities(float radius, string? relationFilter);
    List<ScannedTileInfo> ScanTiles(float radius, string? tileTag);
    List<ScannedTelegraphInfo> ScanTelegraphs();
    List<ScannedShopInfo> ScanShops(float radius);
    (float Dx, float Dy)? FindPathNextStep(float targetX, float targetY);
    int GetInventoryCount(string itemId);
    bool IsTrespasser(ulong entityId);
    bool InOwnClaim();

    // Persistent bounded KV memory
    object? MemGet(string key);
    bool MemSet(string key, object? value);

    // Command buffer intents (never mutate world directly!)
    void ActMove(float dx, float dy);
    void ActMoveTo(float x, float y);
    void ActAttack(ulong targetId);
    void ActCast(string slot, float tx, float ty);
    void ActCastMacro(string slotOrId, float tx, float ty);
    void ActCastSkill(string skillId, float tx, float ty);
    void ActHarvest(int tx, int ty);
    void ActDig(int tx, int ty);
    void ActBuild(int tx, int ty, ushort tileId);
    void ActSay(string text);
    void ActSetPassive(bool enabled);
    void ActSpawnFollower(string archetype, float seedAnima);
    void ActSacrifice();
    void ActSetShop(string buyItem, int buyQty, string sellItem, int sellQty);
    void ActTradeAccept(string giveItem, int giveQty);
    void ActTalk(ulong targetId, string message);
    void ActOfferTrade(ulong targetId, string offerItem, int offerQty);
    void ActTransferItem(ulong targetId, string item, int qty);
    void ActCraft(string itemId);
    void ActEquip(string itemId);
    void ActUseItem(string itemId);
    void ActUseStairs(int? tx, int? ty);
    void ActToggleDoor(int? tx, int? ty);

    // Virtual instruction surcharge tracking
    int VirtualInstructionsCharged { get; }
    void ChargeVirtualInstructions(int amount);
}

public interface IScriptVm
{
    bool Compile(string luaSource, out string? error);
    ScriptExecutionResult ExecuteTick(IScriptHostBridge bridge, int maxInstructions);
    ScriptExecutionResult ExecuteEvent(string eventName, IScriptHostBridge bridge, int maxInstructions, params object[] args);
}
