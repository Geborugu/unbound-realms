using SandboxMmo.Server.Data;
using SandboxMmo.Server.Net;
using SandboxMmo.Server.Simulation.Combat;
using SandboxMmo.Server.Simulation.Economy;
using SandboxMmo.Server.Simulation.Ecs;
using SandboxMmo.Server.Simulation.Spatial;
using SandboxMmo.Server.Simulation.Structures;

namespace SandboxMmo.Server.Simulation.Scripting;

public sealed class FollowerScheduler
{
    private readonly GameDataCatalog _catalog;
    private readonly List<Entity> _scanScratch = new(64);

    public FollowerScheduler(GameDataCatalog catalog)
    {
        _catalog = catalog;
    }

    public static int CalculateBandwidthCost(Entity follower, FollowerComponent fc)
    {
        int baseArchetypeCost = follower.Body.ArchetypeId.ToLowerInvariant() switch
        {
            "slime"         => 8,
            "goblin"        => 14,
            "vampire_spawn" => 18,
            "skeleton"      => 18,
            "human"         => 20,
            "vampire"       => 30,
            "lich"          => 32,
            "dragon"        => 65,
            _               => 12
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
            ulong? budgetOwnerId = ent.Identity.RootOwnerEntityId ?? ent.Identity.OwnerEntityId;
            if (ent.Follower is null || budgetOwnerId is not ulong ownerId) continue;
            ent.Follower.BandwidthCost = CalculateBandwidthCost(ent, ent.Follower);
            if (entities.TryGetValue(ownerId, out var owner))
            {
                owner.Stats.PowerBudgetUsed += ent.Follower.BandwidthCost;
            }
        }

        foreach (var ent in entities.Values)
        {
            ulong? budgetOwnerId = ent.Identity.RootOwnerEntityId ?? ent.Identity.OwnerEntityId;
            if (ent.Follower is null || budgetOwnerId is not ulong ownerId) continue;
            bool ownerExists = entities.TryGetValue(ownerId, out var owner);
            ent.Follower.IsThrottled = !ownerExists || owner!.Stats.PowerBudgetUsed > owner.Stats.PowerBudgetMax;
        }
    }

    public bool UploadScript(
        Entity follower,
        string luaSource,
        string? blockGraphJson,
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
        fc.BlockGraphJson = blockGraphJson is { Length: <= 16 * 1024 } ? blockGraphJson : null;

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

    public void DispatchEvent(
        Entity follower,
        string eventName,
        uint tick,
        Chunk32 chunk,
        GridPathfinder pathfinder,
        SpatialHashGrid spatialGrid,
        IReadOnlyDictionary<ulong, Entity> allEntities,
        IReadOnlyList<ActiveTelegraph> activeTelegraphs,
        List<WorldEventDto> tickEvents,
        Action<Entity> executeSacrifice,
        Action<Entity, string, float> executeSpawnSubFollower,
        WorldStructureManager? structures = null,
        params object[] args)
    {
        var fc = follower.Follower;
        if (fc is null || fc.IsFaulted || follower.Stats.Hp <= 0) return;

        var bridge = new HostBridge(follower, fc, chunk, pathfinder, spatialGrid, _scanScratch, allEntities, activeTelegraphs, _catalog, tick, structures);
        var result = fc.Vm.ExecuteEvent(eventName, bridge, fc.InstructionBudget, args);
        if (!result.Success)
        {
            fc.AddLog($"[EVT {eventName} ERR] {result.Error}");
            return;
        }

        // Apply urgent event intents immediately so reactions happen on the exact tick!
        if (fc.ActiveIntent.WantSacrifice)
        {
            fc.ActiveIntent.WantSacrifice = false;
            executeSacrifice(follower);
            return;
        }

        if (fc.ActiveIntent.SetPassiveOn is bool wantPassive)
        {
            follower.Stats.PassiveOverdriveOn = wantPassive && follower.Stats.Anima > 2f;
            fc.ActiveIntent.SetPassiveOn = null;
        }

        if (!string.IsNullOrEmpty(fc.ActiveIntent.SayMessage))
        {
            fc.AddLog($"[{eventName}] say: {fc.ActiveIntent.SayMessage}");
            tickEvents.Add(new WorldEventDto(
                "emote", fc.ActiveIntent.SayMessage, follower.Id,
                [follower.Transform.X, follower.Transform.Y, follower.Transform.Z], Color: "#f0c674"));
            fc.ActiveIntent.SayMessage = null;
        }

        if (fc.ActiveIntent.WantSpawnSubFollower && !string.IsNullOrEmpty(fc.ActiveIntent.SpawnArchetype))
        {
            string arch = fc.ActiveIntent.SpawnArchetype;
            float seed = fc.ActiveIntent.SpawnSeedAnima;
            fc.ActiveIntent.WantSpawnSubFollower = false;
            fc.ActiveIntent.SpawnArchetype = null;
            if (tick >= fc.LastSubSpawnTick + 90)
            {
                fc.LastSubSpawnTick = tick;
                executeSpawnSubFollower(follower, arch, seed);
            }
        }
    }

    public string? DispatchTalkEvent(
        Entity targetFollower,
        ulong speakerId,
        string message,
        string relation,
        uint tick,
        Chunk32 chunk,
        GridPathfinder pathfinder,
        SpatialHashGrid spatialGrid,
        IReadOnlyDictionary<ulong, Entity> allEntities,
        IReadOnlyList<ActiveTelegraph> activeTelegraphs,
        WorldStructureManager? structures,
        TradeAndShopService? tradeService)
    {
        var fc = targetFollower.Follower;
        if (fc is null || fc.IsFaulted || targetFollower.Stats.Hp <= 0) return null;

        fc.ActiveIntent.SayMessage = null;
        var bridge = new HostBridge(targetFollower, fc, chunk, pathfinder, spatialGrid, _scanScratch, allEntities, activeTelegraphs, _catalog, tick, structures, tradeService);
        var result = fc.Vm.ExecuteEvent("on_talk", bridge, fc.InstructionBudget, speakerId, message, relation);
        if (!result.Success)
        {
            fc.AddLog($"[EVT on_talk ERR] {result.Error}");
            return null;
        }

        string? reply = fc.ActiveIntent.SayMessage;
        fc.ActiveIntent.SayMessage = null;
        if (!string.IsNullOrEmpty(reply))
        {
            fc.AddLog($"[on_talk] {reply}");
        }
        return reply;
    }

    public (bool Accepted, string? GiveItem, int GiveQty, string? ReplySay) DispatchTradeOfferEvent(
        Entity follower,
        ulong buyerId,
        string offerItem,
        int offerQty,
        string relation,
        uint tick,
        Chunk32 chunk,
        GridPathfinder pathfinder,
        SpatialHashGrid spatialGrid,
        IReadOnlyDictionary<ulong, Entity> allEntities,
        IReadOnlyList<ActiveTelegraph> activeTelegraphs,
        WorldStructureManager? structures,
        TradeAndShopService? tradeService)
    {
        var fc = follower.Follower;
        if (fc is null || fc.IsFaulted || follower.Stats.Hp <= 0) return (false, null, 0, null);

        fc.ActiveIntent.HasTradeAccept = false;
        fc.ActiveIntent.TradeGiveItem = null;
        fc.ActiveIntent.TradeGiveQty = 0;
        fc.ActiveIntent.SayMessage = null;

        var bridge = new HostBridge(follower, fc, chunk, pathfinder, spatialGrid, _scanScratch, allEntities, activeTelegraphs, _catalog, tick, structures, tradeService);
        var result = fc.Vm.ExecuteEvent("on_trade_offer", bridge, fc.InstructionBudget, buyerId, offerItem, offerQty, relation);
        if (!result.Success)
        {
            fc.AddLog($"[EVT on_trade_offer ERR] {result.Error}");
            return (false, null, 0, null);
        }

        string? replySay = fc.ActiveIntent.SayMessage;
        fc.ActiveIntent.SayMessage = null;

        if (fc.ActiveIntent.HasTradeAccept && !string.IsNullOrEmpty(fc.ActiveIntent.TradeGiveItem) && fc.ActiveIntent.TradeGiveQty > 0)
        {
            string item = fc.ActiveIntent.TradeGiveItem;
            int qty = fc.ActiveIntent.TradeGiveQty;
            fc.ActiveIntent.HasTradeAccept = false;
            fc.ActiveIntent.TradeGiveItem = null;
            fc.ActiveIntent.TradeGiveQty = 0;
            return (true, item, qty, replySay);
        }

        return (false, null, 0, replySay);
    }

    public void UpdateFollower(
        Entity follower,
        uint tick,
        Chunk32 chunk,
        GridPathfinder pathfinder,
        SpatialHashGrid spatialGrid,
        IReadOnlyDictionary<ulong, Entity> allEntities,
        IReadOnlyList<ActiveTelegraph> activeTelegraphs,
        List<TileChange> tickTileChanges,
        List<WorldEventDto> tickEvents,
        Action<Entity, Entity> executeAutoAttack,
        Action<Entity, string, float, float> executeCastAbility,
        Action<Entity, string, float, float> executeCastSkill,
        Action<Entity> executeSacrifice,
        Action<Entity, string, float> executeSpawnSubFollower,
        WorldStructureManager? structures = null,
        TradeAndShopService? tradeService = null,
        Action<Entity, ulong, string>? executeTalk = null,
        Action<Entity, ulong, string, int>? executeOfferTrade = null,
        Action<Entity, ulong, string, int>? executeTransferItem = null,
        Action<Entity, string>? executeCraft = null,
        Action<Entity, string>? executeEquip = null,
        Action<Entity, string>? executeUseItem = null,
        Func<Entity, float>? getSiegeMult = null,
        Action<Entity, int?, int?>? executeUseStairs = null,
        Action<Entity, int?, int?>? executeToggleDoor = null)
    {
        var fc = follower.Follower;
        if (fc is null) return;

        // Check on_anima_reached(anima) milestone trigger (every 150 Anima crossed!)
        float currentMilestone = MathF.Floor(follower.Stats.Anima / 150f) * 150f;
        if (currentMilestone >= 150f && currentMilestone > fc.LastAnimaEventMilestone && !fc.IsFaulted)
        {
            fc.LastAnimaEventMilestone = currentMilestone;
            DispatchEvent(follower, "on_anima_reached", tick, chunk, pathfinder, spatialGrid,
                allEntities, activeTelegraphs, tickEvents, executeSacrifice, executeSpawnSubFollower,
                structures, follower.Stats.Anima);
            if (follower.Stats.Hp <= 0) return;
        }

        // Manual RTS Command Override takes clean priority over Lua script until completed or resumed!
        if (fc.HasManualOrder)
        {
            ExecuteManualRtsOrder(follower, fc, tick, chunk, pathfinder, allEntities, executeAutoAttack);
            return;
        }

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
            var bridge = new HostBridge(follower, fc, chunk, pathfinder, spatialGrid, _scanScratch, allEntities, activeTelegraphs, _catalog, tick, structures, tradeService);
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
                        "notice", "script_faulted", follower.Identity.RootOwnerEntityId ?? follower.Identity.OwnerEntityId ?? follower.Id,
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

        // Authoritative Command-Buffer execution at 30 Hz
        ExecuteIntent(follower, fc, tick, chunk, pathfinder, allEntities, tickTileChanges, tickEvents,
            executeAutoAttack, executeCastAbility, executeCastSkill, executeSacrifice, executeSpawnSubFollower,
            structures, tradeService, executeTalk, executeOfferTrade, executeTransferItem,
            executeCraft, executeEquip, executeUseItem, getSiegeMult, executeUseStairs, executeToggleDoor);
    }

    private static void ExecuteManualRtsOrder(
        Entity follower,
        FollowerComponent fc,
        uint tick,
        Chunk32 chunk,
        GridPathfinder pathfinder,
        IReadOnlyDictionary<ulong, Entity> allEntities,
        Action<Entity, Entity> executeAutoAttack)
    {
        follower.Input.MoveX = 0;
        follower.Input.MoveY = 0;
        if (fc.ManualHoldPosition) return;

        bool isFlying = follower.Transform.Z >= 1.8f;
        bool canSwim = (follower.Body.Movement & MovementModes.Swim) != 0;

        if (fc.ManualAttackTargetId != 0)
        {
            if (!allEntities.TryGetValue(fc.ManualAttackTargetId, out var target) ||
                target.Stats.Hp <= 0 ||
                target.Transform.Floor != follower.Transform.Floor)
            {
                fc.ClearManualOrder();
                follower.Path.Clear();
                return;
            }

            float dx = target.Transform.X - follower.Transform.X;
            float dy = target.Transform.Y - follower.Transform.Y;
            float dist = MathF.Sqrt(dx * dx + dy * dy);
            float reach = follower.Stats.AttackRange + target.Transform.Radius;
            follower.Input.AimYaw = MathF.Atan2(dy, dx);

            if (dist <= reach)
            {
                if (tick >= follower.Combat.NextAutoAllowedTick)
                {
                    executeAutoAttack(follower, target);
                }
                return;
            }

            var (sx, sy) = pathfinder.ComputeSteerDirection(
                chunk, follower.Path, tick,
                follower.Transform.X, follower.Transform.Y,
                target.Transform.X, target.Transform.Y,
                follower.Transform.Radius, isFlying, canSwim, false, follower.Transform.Floor);
            follower.Input.MoveX = sx;
            follower.Input.MoveY = sy;
            return;
        }

        // Manual RTS Move-To waypoint
        float mdx = fc.ManualMoveX - follower.Transform.X;
        float mdy = fc.ManualMoveY - follower.Transform.Y;
        float mdist = MathF.Sqrt(mdx * mdx + mdy * mdy);
        if (mdist <= 0.35f)
        {
            // Arrived cleanly — hold at destination until player resumes Lua script or issues new order
            fc.ManualHoldPosition = true;
            follower.Path.Clear();
            return;
        }

        var (mx, my) = pathfinder.ComputeSteerDirection(
            chunk, follower.Path, tick,
            follower.Transform.X, follower.Transform.Y,
            fc.ManualMoveX, fc.ManualMoveY,
            follower.Transform.Radius, isFlying, canSwim, false, follower.Transform.Floor);
        follower.Input.MoveX = mx;
        follower.Input.MoveY = my;
        if (MathF.Abs(mx) + MathF.Abs(my) > 0.01f)
        {
            follower.Input.AimYaw = MathF.Atan2(my, mx);
        }
    }

    private void ExecuteIntent(
        Entity follower,
        FollowerComponent fc,
        uint tick,
        Chunk32 chunk,
        GridPathfinder pathfinder,
        IReadOnlyDictionary<ulong, Entity> allEntities,
        List<TileChange> tickTileChanges,
        List<WorldEventDto> tickEvents,
        Action<Entity, Entity> executeAutoAttack,
        Action<Entity, string, float, float> executeCastAbility,
        Action<Entity, string, float, float> executeCastSkill,
        Action<Entity> executeSacrifice,
        Action<Entity, string, float> executeSpawnSubFollower,
        WorldStructureManager? structures,
        TradeAndShopService? tradeService,
        Action<Entity, ulong, string>? executeTalk,
        Action<Entity, ulong, string, int>? executeOfferTrade,
        Action<Entity, ulong, string, int>? executeTransferItem,
        Action<Entity, string>? executeCraft,
        Action<Entity, string>? executeEquip,
        Action<Entity, string>? executeUseItem,
        Func<Entity, float>? getSiegeMult,
        Action<Entity, int?, int?>? executeUseStairs,
        Action<Entity, int?, int?>? executeToggleDoor)
    {
        ref var intent = ref fc.ActiveIntent;

        // 0a. Self-sacrifice intent (vaporizes self cleanly so raiders cannot loot or track home!)
        if (intent.WantSacrifice)
        {
            intent.WantSacrifice = false;
            executeSacrifice(follower);
            return;
        }

        // 0a-2. Automated Merchant Shop registration from Lua/Blocks
        if (intent.HasShopConfig && tradeService is not null &&
            !string.IsNullOrEmpty(intent.ShopBuyItem) && !string.IsNullOrEmpty(intent.ShopSellItem))
        {
            tradeService.SetShopListing(follower.Id, intent.ShopBuyItem, intent.ShopBuyQty, intent.ShopSellItem, intent.ShopSellQty);
            intent.HasShopConfig = false;
        }

        // 0a-3. Follower-to-Follower Dialogue, Shopping & Item Delivery (throttled cleanly!)
        if (intent.HasTalk && executeTalk is not null && intent.TalkTargetId != 0)
        {
            ulong tid = intent.TalkTargetId;
            string msg = intent.TalkMessage ?? "Hello";
            intent.HasTalk = false;
            if (tick >= fc.LastSayTick + 30)
            {
                fc.LastSayTick = tick;
                executeTalk(follower, tid, msg);
            }
        }
        if (intent.HasOfferTrade && executeOfferTrade is not null &&
            intent.TradeTargetId != 0 && !string.IsNullOrEmpty(intent.OfferItem) && intent.OfferQty > 0)
        {
            ulong tid = intent.TradeTargetId;
            string item = intent.OfferItem;
            int qty = intent.OfferQty;
            intent.HasOfferTrade = false;
            if (tick >= fc.LastTradeTick + 25)
            {
                fc.LastTradeTick = tick;
                executeOfferTrade(follower, tid, item, qty);
            }
        }
        if (intent.HasTransferItem && executeTransferItem is not null &&
            intent.TransferTargetId != 0 && !string.IsNullOrEmpty(intent.TransferItem) && intent.TransferQty > 0)
        {
            ulong tid = intent.TransferTargetId;
            string item = intent.TransferItem;
            int qty = intent.TransferQty;
            intent.HasTransferItem = false;
            if (tick >= fc.LastTradeTick + 20)
            {
                fc.LastTradeTick = tick;
                executeTransferItem(follower, tid, item, qty);
            }
        }

        // 0a-4. Crafter Follower Crafting, Equipping & Consumables (throttled cleanly!)
        if (intent.HasCraft && executeCraft is not null && !string.IsNullOrEmpty(intent.CraftItemId))
        {
            string itemId = intent.CraftItemId;
            intent.HasCraft = false;
            if (tick >= fc.LastTradeTick + 30)
            {
                fc.LastTradeTick = tick;
                executeCraft(follower, itemId);
            }
        }
        if (intent.HasEquip && executeEquip is not null && !string.IsNullOrEmpty(intent.EquipItemId))
        {
            string itemId = intent.EquipItemId;
            intent.HasEquip = false;
            if (tick >= fc.LastTradeTick + 15)
            {
                fc.LastTradeTick = tick;
                executeEquip(follower, itemId);
            }
        }
        if (intent.HasUseItem && executeUseItem is not null && !string.IsNullOrEmpty(intent.UseItemId))
        {
            string itemId = intent.UseItemId;
            intent.HasUseItem = false;
            if (tick >= fc.LastTradeTick + 15)
            {
                fc.LastTradeTick = tick;
                executeUseItem(follower, itemId);
            }
        }

        // 0a-5. Multi-Floor Follower Navigation (Stairs & Door/Gate Toggling)
        if (intent.HasUseStairs && executeUseStairs is not null)
        {
            int? stx = intent.StairsTx;
            int? sty = intent.StairsTy;
            intent.HasUseStairs = false;
            if (tick >= fc.LastTradeTick + 30)
            {
                fc.LastTradeTick = tick;
                executeUseStairs(follower, stx, sty);
                return;
            }
        }
        if (intent.HasToggleDoor && executeToggleDoor is not null)
        {
            int? dtx = intent.DoorTx;
            int? dty = intent.DoorTy;
            intent.HasToggleDoor = false;
            if (tick >= fc.LastTradeTick + 25)
            {
                fc.LastTradeTick = tick;
                executeToggleDoor(follower, dtx, dty);
            }
        }

        // 0b. Sub-follower spawning intent (throttled to every 90 ticks = 3s)
        if (intent.WantSpawnSubFollower && !string.IsNullOrEmpty(intent.SpawnArchetype))
        {
            string arch = intent.SpawnArchetype;
            float seed = intent.SpawnSeedAnima;
            intent.WantSpawnSubFollower = false;
            intent.SpawnArchetype = null;
            if (tick >= fc.LastSubSpawnTick + 90)
            {
                fc.LastSubSpawnTick = tick;
                executeSpawnSubFollower(follower, arch, seed);
            }
        }

        // 0c. Passive toggle intent from Lua/Blocks
        if (intent.SetPassiveOn is bool wantPassive)
        {
            follower.Stats.PassiveOverdriveOn = wantPassive && follower.Stats.Anima > 2f;
            intent.SetPassiveOn = null;
        }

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
                bool isFlying = follower.Transform.Z >= 1.8f;
                bool canSwim = (follower.Body.Movement & MovementModes.Swim) != 0;
                var (sx, sy) = pathfinder.ComputeSteerDirection(
                    chunk, follower.Path, tick,
                    follower.Transform.X, follower.Transform.Y,
                    intent.MoveToX, intent.MoveToY,
                    follower.Transform.Radius, isFlying, canSwim, false, follower.Transform.Floor);
                follower.Input.MoveX = sx;
                follower.Input.MoveY = sy;
                if (MathF.Abs(sx) + MathF.Abs(sy) > 0.01f)
                {
                    follower.Input.AimYaw = MathF.Atan2(sy, sx);
                }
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
                if (allEntities.TryGetValue(intent.TargetEntityId, out var target) &&
                    target.Stats.Hp > 0 &&
                    target.Transform.Floor == follower.Transform.Floor)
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

            case "cast_skill":
            {
                if (!string.IsNullOrEmpty(intent.CastSlot))
                {
                    executeCastSkill(follower, intent.CastSlot, intent.CastTargetX, intent.CastTargetY);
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
                    ushort tid = chunk.GetStruct(tx, ty, follower.Transform.Floor);
                    if (_catalog.HasTileTag(tid, "resource"))
                    {
                        fc.LastHarvestTick = tick;
                        if (follower.Inventory.GetCount("wood") < 10)
                        {
                            follower.Inventory.Add("wood", 1);
                        }
                        int wood = follower.Inventory.GetCount("wood");
                        fc.WoodCarried = wood;
                        fc.AddLog($"Harvested wood ({wood})");
                        tickEvents.Add(new WorldEventDto("tile_harvest", "wood", follower.Id, [tx + 0.5f, ty + 0.5f, 1f]));
                    }
                }
                break;
            }

            case "dig":
            {
                if (!fc.EnableBuildModule || structures is null) break;
                int tx = intent.TargetTileX;
                int ty = intent.TargetTileY;
                if (!chunk.InBounds(tx, ty)) break;
                float dx = (tx + 0.5f) - follower.Transform.X;
                float dy = (ty + 0.5f) - follower.Transform.Y;
                if (dx * dx + dy * dy <= 2.8f * 2.8f && tick >= fc.LastHarvestTick + 18)
                {
                    fc.LastHarvestTick = tick;
                    int digDmg = (int)MathF.Round(50f * (getSiegeMult?.Invoke(follower) ?? 1f));
                    structures.TryDigOrDamageTile(follower, tx, ty, follower.Transform.Floor, digDmg, chunk, _catalog, tickTileChanges, tickEvents, out _);
                }
                break;
            }

            case "build":
            {
                if (!fc.EnableBuildModule) break;
                if (follower.Inventory.GetCount("wood") < 2) break;
                int tx = intent.TargetTileX;
                int ty = intent.TargetTileY;
                int floor = follower.Transform.Floor;
                if (!chunk.InBounds(tx, ty)) break;
                if (structures is not null && structures.IsInsideHostileClaim(tx + 0.5f, ty + 0.5f, floor, follower.Identity.FactionId, out _)) break;
                if (chunk.GetStruct(tx, ty, floor) != 0 || (floor == 0 && chunk.GetGround(tx, ty, floor) == 2)) break;

                float dx = (tx + 0.5f) - follower.Transform.X;
                float dy = (ty + 0.5f) - follower.Transform.Y;
                if (dx * dx + dy * dy <= 2.6f * 2.6f && dx * dx + dy * dy >= 0.7f * 0.7f)
                {
                    ushort tileId = intent.BuildTileId == 104 ? (ushort)104 : (ushort)104;
                    int layer = Chunk32.StructLayer(floor);
                    if (chunk.SetStruct(tx, ty, floor, tileId))
                    {
                        follower.Inventory.TryConsume("wood", 2);
                        fc.WoodCarried = follower.Inventory.GetCount("wood");
                        tickTileChanges.Add(new TileChange(tx, ty, layer, tileId));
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
        private readonly GridPathfinder _pathfinder;
        private readonly SpatialHashGrid _spatialGrid;
        private readonly List<Entity> _scanScratch;
        private readonly IReadOnlyDictionary<ulong, Entity> _entities;
        private readonly IReadOnlyList<ActiveTelegraph> _telegraphs;
        private readonly GameDataCatalog _catalog;
        private readonly uint _tick;
        private readonly WorldStructureManager? _structures;
        private readonly TradeAndShopService? _tradeService;

        public int VirtualInstructionsCharged { get; private set; }

        public HostBridge(
            Entity follower,
            FollowerComponent fc,
            Chunk32 chunk,
            GridPathfinder pathfinder,
            SpatialHashGrid spatialGrid,
            List<Entity> scanScratch,
            IReadOnlyDictionary<ulong, Entity> entities,
            IReadOnlyList<ActiveTelegraph> telegraphs,
            GameDataCatalog catalog,
            uint tick,
            WorldStructureManager? structures = null,
            TradeAndShopService? tradeService = null)
        {
            _follower = follower;
            _fc = fc;
            _chunk = chunk;
            _pathfinder = pathfinder;
            _spatialGrid = spatialGrid;
            _scanScratch = scanScratch;
            _entities = entities;
            _telegraphs = telegraphs;
            _catalog = catalog;
            _tick = tick;
            _structures = structures;
            _tradeService = tradeService;
        }

        public void ChargeVirtualInstructions(int amount) => VirtualInstructionsCharged += amount;

        public (ulong Id, float X, float Y, float Z, float Hp, float MaxHp, float Mp, float MaxMp, int Wood, bool AttackReady, float AttackRange, float Anima, bool PassiveOn, int Deaths, int SubFollowerCount, int Depth, int Kills, int Blood, string Archetype, int Floor, int Stone, int Gold, string Weapon, string Armor) GetSelf()
        {
            int subCount = 0;
            foreach (var ent in _entities.Values)
            {
                if (ent.Identity.OwnerEntityId == _follower.Id && ent.Stats.Hp > 0) subCount++;
            }
            return (_follower.Id, _follower.Transform.X, _follower.Transform.Y, _follower.Transform.Z,
                _follower.Stats.Hp, _follower.Stats.MaxHp, _follower.Stats.Mp, _follower.Stats.MaxMp,
                _follower.Inventory.GetCount("wood"), _tick >= _follower.Combat.NextAutoAllowedTick, _follower.Stats.AttackRange,
                _follower.Stats.Anima, _follower.Stats.PassiveOverdriveOn, _fc.DeathCount,
                subCount, _follower.Identity.ChainDepth, _follower.Progression.KillsTotal,
                _follower.Progression.BloodConsumed, _follower.Body.ArchetypeId,
                _follower.Transform.Floor, _follower.Inventory.GetCount("stone"), _follower.Inventory.GetCount("gold"),
                _follower.Equipment.WeaponItemId ?? "", _follower.Equipment.ArmorItemId ?? "");
        }

        public (float X, float Y, float Z, int Floor) GetHome() => (_fc.HomeX, _fc.HomeY, 1.0f, _fc.HomeFloor);

        public (ulong Id, float X, float Y, float Z, bool Online, int Floor)? GetOwner()
        {
            if (_follower.Identity.OwnerEntityId is not ulong ownerId) return null;
            if (!_entities.TryGetValue(ownerId, out var owner)) return null;
            return (owner.Id, owner.Transform.X, owner.Transform.Y, owner.Transform.Z, true, owner.Transform.Floor);
        }

        public List<ScannedEntityInfo> ScanEntities(float radius, string? relationFilter)
        {
            var results = new List<ScannedEntityInfo>();
            _spatialGrid.QueryRadius(_follower.Transform.X, _follower.Transform.Y, radius, _scanScratch);
            for (int i = 0; i < _scanScratch.Count; i++)
            {
                var other = _scanScratch[i];
                if (other.Id == _follower.Id || other.Stats.Hp <= 0) continue;
                if (other.Transform.Floor != _follower.Transform.Floor) continue;
                float dx = other.Transform.X - _follower.Transform.X;
                float dy = other.Transform.Y - _follower.Transform.Y;
                float dSq = dx * dx + dy * dy;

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

            int floor = _follower.Transform.Floor;
            int structLayer = Chunk32.StructLayer(floor);
            for (int ty = minY; ty <= maxY; ty++)
            {
                for (int tx = minX; tx <= maxX; tx++)
                {
                    ushort tid = _chunk.GetStruct(tx, ty, floor);
                    if (tid == 0) continue;
                    if (!string.IsNullOrEmpty(tileTag) && !_catalog.HasTileTag(tid, tileTag)) continue;
                    float dx = (tx + 0.5f) - _follower.Transform.X;
                    float dy = (ty + 0.5f) - _follower.Transform.Y;
                    float dist = MathF.Sqrt(dx * dx + dy * dy);
                    if (dist > radius) continue;
                    string key = _catalog.Tiles.TryGetValue(tid, out var def) ? def.Key : "unknown";
                    results.Add(new ScannedTileInfo(tx, ty, structLayer, tid, key, dist));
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
                if (tel.Floor != _follower.Transform.Floor) continue;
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

            bool canSwim = (_follower.Body.Movement & MovementModes.Swim) != 0;
            bool isFlying = _follower.Transform.Z >= 1.8f;
            return _pathfinder.ComputeSteerDirection(
                _chunk, _follower.Path, _tick,
                _follower.Transform.X, _follower.Transform.Y,
                targetX, targetY,
                _follower.Transform.Radius, isFlying, canSwim, false, _follower.Transform.Floor);
        }

        public int GetInventoryCount(string itemId) =>
            _follower.Inventory.GetCount(itemId);

        public bool IsTrespasser(ulong entityId) =>
            _structures is not null &&
            _entities.TryGetValue(entityId, out var target) &&
            target.Stats.Hp > 0 &&
            _structures.IsTrespasser(_follower, target);

        public bool InOwnClaim() =>
            _structures is not null && _structures.IsInOwnClaim(_follower);

        public List<ScannedShopInfo> ScanShops(float radius)
        {
            var results = new List<ScannedShopInfo>();
            if (_tradeService is null) return results;

            float rSq = radius * radius;
            foreach (var shop in _tradeService.GetAllShops(_entities))
            {
                if (shop.MerchantId == _follower.Id || shop.Floor != _follower.Transform.Floor) continue;
                if (!_entities.TryGetValue(shop.MerchantId, out var merchant) || merchant.Stats.Hp <= 0) continue;
                float dx = merchant.Transform.X - _follower.Transform.X;
                float dy = merchant.Transform.Y - _follower.Transform.Y;
                float dSq = dx * dx + dy * dy;
                if (dSq > rSq) continue;
                string rel = merchant.Identity.FactionId == _follower.Identity.FactionId ? "ally" : "outsider";
                results.Add(new ScannedShopInfo(
                    shop.MerchantId, shop.MerchantName, merchant.Transform.X, merchant.Transform.Y,
                    MathF.Sqrt(dSq), rel, shop.BuyItem, shop.BuyQty, shop.SellItem, shop.SellQty, shop.Stock));
            }
            results.Sort((a, b) => a.Dist.CompareTo(b.Dist));
            if (results.Count > 12) results.RemoveRange(12, results.Count - 12);
            return results;
        }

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

        public void ActCastMacro(string slotOrId, float tx, float ty)
        {
            _fc.ActiveIntent.PrimaryAction = "cast";
            _fc.ActiveIntent.CastSlot = slotOrId;
            _fc.ActiveIntent.CastTargetX = tx;
            _fc.ActiveIntent.CastTargetY = ty;
        }

        public void ActCastSkill(string skillId, float tx, float ty)
        {
            _fc.ActiveIntent.PrimaryAction = "cast_skill";
            _fc.ActiveIntent.CastSlot = skillId;
            _fc.ActiveIntent.CastTargetX = tx;
            _fc.ActiveIntent.CastTargetY = ty;
        }

        public void ActHarvest(int tx, int ty)
        {
            _fc.ActiveIntent.PrimaryAction = "harvest";
            _fc.ActiveIntent.TargetTileX = tx;
            _fc.ActiveIntent.TargetTileY = ty;
        }

        public void ActDig(int tx, int ty)
        {
            _fc.ActiveIntent.PrimaryAction = "dig";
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

        public void ActSetPassive(bool enabled)
        {
            _fc.ActiveIntent.SetPassiveOn = enabled;
        }

        public void ActSpawnFollower(string archetype, float seedAnima)
        {
            _fc.ActiveIntent.WantSpawnSubFollower = true;
            _fc.ActiveIntent.SpawnArchetype = archetype;
            _fc.ActiveIntent.SpawnSeedAnima = seedAnima;
        }

        public void ActSacrifice()
        {
            _fc.ActiveIntent.WantSacrifice = true;
        }

        public void ActSetShop(string buyItem, int buyQty, string sellItem, int sellQty)
        {
            _fc.ActiveIntent.HasShopConfig = true;
            _fc.ActiveIntent.ShopBuyItem = buyItem;
            _fc.ActiveIntent.ShopBuyQty = buyQty;
            _fc.ActiveIntent.ShopSellItem = sellItem;
            _fc.ActiveIntent.ShopSellQty = sellQty;
        }

        public void ActTradeAccept(string giveItem, int giveQty)
        {
            _fc.ActiveIntent.HasTradeAccept = true;
            _fc.ActiveIntent.TradeGiveItem = giveItem;
            _fc.ActiveIntent.TradeGiveQty = giveQty;
        }

        public void ActTalk(ulong targetId, string message)
        {
            _fc.ActiveIntent.HasTalk = true;
            _fc.ActiveIntent.TalkTargetId = targetId;
            _fc.ActiveIntent.TalkMessage = message;
        }

        public void ActOfferTrade(ulong targetId, string offerItem, int offerQty)
        {
            _fc.ActiveIntent.HasOfferTrade = true;
            _fc.ActiveIntent.TradeTargetId = targetId;
            _fc.ActiveIntent.OfferItem = offerItem;
            _fc.ActiveIntent.OfferQty = offerQty;
        }

        public void ActTransferItem(ulong targetId, string item, int qty)
        {
            _fc.ActiveIntent.HasTransferItem = true;
            _fc.ActiveIntent.TransferTargetId = targetId;
            _fc.ActiveIntent.TransferItem = item;
            _fc.ActiveIntent.TransferQty = qty;
        }

        public void ActCraft(string itemId)
        {
            _fc.ActiveIntent.HasCraft = true;
            _fc.ActiveIntent.CraftItemId = itemId;
        }

        public void ActEquip(string itemId)
        {
            _fc.ActiveIntent.HasEquip = true;
            _fc.ActiveIntent.EquipItemId = itemId;
        }

        public void ActUseItem(string itemId)
        {
            _fc.ActiveIntent.HasUseItem = true;
            _fc.ActiveIntent.UseItemId = itemId;
        }

        public void ActUseStairs(int? tx, int? ty)
        {
            _fc.ActiveIntent.HasUseStairs = true;
            _fc.ActiveIntent.StairsTx = tx;
            _fc.ActiveIntent.StairsTy = ty;
        }

        public void ActToggleDoor(int? tx, int? ty)
        {
            _fc.ActiveIntent.HasToggleDoor = true;
            _fc.ActiveIntent.DoorTx = tx;
            _fc.ActiveIntent.DoorTy = ty;
        }
    }
}
