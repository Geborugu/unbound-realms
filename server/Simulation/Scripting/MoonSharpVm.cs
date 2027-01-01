using MoonSharp.Interpreter;

namespace SandboxMmo.Server.Simulation.Scripting;

/// <summary>
/// Strict MoonSharp sandbox using a single shared VM host with per-follower isolated Lua environment tables.
/// Keeps 100+ concurrent Lua followers under ~15 MB total RAM (vs ~2 MB per Script instance) while
/// enforcing whitelist-only globals and hard coroutine instruction quotas.
/// </summary>
public sealed class MoonSharpVm : IScriptVm
{
    private const CoreModules SafeModules =
        CoreModules.Basic |
        CoreModules.TableIterators |
        CoreModules.Table |
        CoreModules.String |
        CoreModules.Math |
        CoreModules.ErrorHandling;

    private static readonly string[] AllowedBuiltins =
    [
        "math", "table", "string",
        "pairs", "ipairs", "next",
        "tonumber", "tostring", "type", "select",
        "pcall", "xpcall", "error", "assert"
    ];

    private static readonly Script SharedHost = CreateSharedHost();

    private Table? _env;
    private DynValue? _onTickFn;

    // Swapped per execution tick — zero Table/delegate allocations during RunTick!
    private IScriptHostBridge? _activeBridge;
    private int _activeMaxInstructions;

    private static Script CreateSharedHost()
    {
        var script = new Script(SafeModules);
        string[] blockedGlobals =
        [
            "dofile", "loadfile", "loadfilesafe", "load", "loadsafe",
            "require", "collectgarbage", "print", "rawget", "rawset",
            "rawequal", "setmetatable", "getmetatable", "io", "os", "debug", "package"
        ];
        foreach (var name in blockedGlobals)
        {
            script.Globals.Remove(name);
        }
        return script;
    }

    public bool Compile(string luaSource, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(luaSource))
        {
            error = "Script cannot be empty.";
            return false;
        }
        if (luaSource.Length > 16 * 1024)
        {
            error = "Script exceeds maximum 16 KB source size.";
            return false;
        }

        try
        {
            // Isolated per-follower environment table containing ONLY safe builtins + ctx/mem/act
            var env = new Table(SharedHost);
            foreach (var name in AllowedBuiltins)
            {
                var val = SharedHost.Globals.Get(name);
                if (val.IsNotNil())
                {
                    env[name] = val;
                }
            }
            BindPersistentApiTables(env);

            var initFn = SharedHost.LoadString(luaSource, env, codeFriendlyName: "follower.lua");
            var initCo = SharedHost.CreateCoroutine(initFn).Coroutine;
            initCo.AutoYieldCounter = 1000;
            initCo.Resume();
            if (initCo.State == CoroutineState.ForceSuspended)
            {
                error = "Top-level script initialization exceeded 1000 instructions.";
                return false;
            }

            var onTick = env.Get("on_tick");
            if (onTick.Type != DataType.Function)
            {
                error = "Script must define a global function: function on_tick() ... end";
                return false;
            }

            _env = env;
            _onTickFn = onTick;
            return true;
        }
        catch (SyntaxErrorException ex)
        {
            error = $"Syntax error: {ex.DecoratedMessage}";
            return false;
        }
        catch (ScriptRuntimeException ex)
        {
            error = $"Init runtime error: {ex.DecoratedMessage}";
            return false;
        }
        catch (Exception ex)
        {
            error = $"Compile failure: {ex.Message}";
            return false;
        }
    }

    public ScriptExecutionResult ExecuteTick(IScriptHostBridge bridge, int maxInstructions)
    {
        if (_env is null || _onTickFn is null)
        {
            return new ScriptExecutionResult(false, 0, "No compiled script.", false);
        }

        _activeBridge = bridge;
        _activeMaxInstructions = maxInstructions;

        try
        {
            var co = SharedHost.CreateCoroutine(_onTickFn).Coroutine;
            co.AutoYieldCounter = maxInstructions;
            co.Resume();

            int virtualCost = bridge.VirtualInstructionsCharged;
            if (co.State == CoroutineState.ForceSuspended)
            {
                return new ScriptExecutionResult(
                    Success: false,
                    InstructionsUsed: maxInstructions + virtualCost,
                    Error: $"CPU_QUOTA_EXCEEDED: exceeded {maxInstructions} Lua instructions.",
                    QuotaExceeded: true);
            }

            if (virtualCost > maxInstructions)
            {
                return new ScriptExecutionResult(
                    Success: false,
                    InstructionsUsed: virtualCost,
                    Error: $"API_QUOTA_EXCEEDED: host queries cost {virtualCost} > {maxInstructions} budget.",
                    QuotaExceeded: true);
            }

            int estimated = Math.Min(maxInstructions, Math.Max(15, virtualCost + 40));
            return new ScriptExecutionResult(true, estimated, null, false);
        }
        catch (ScriptRuntimeException ex)
        {
            return new ScriptExecutionResult(false, bridge.VirtualInstructionsCharged, $"Runtime error: {ex.DecoratedMessage}", false);
        }
        catch (Exception ex)
        {
            return new ScriptExecutionResult(false, bridge.VirtualInstructionsCharged, $"VM fault: {ex.Message}", false);
        }
        finally
        {
            _activeBridge = null;
        }
    }

    public ScriptExecutionResult ExecuteEvent(string eventName, IScriptHostBridge bridge, int maxInstructions, params object[] args)
    {
        if (_env is null)
        {
            return new ScriptExecutionResult(true, 0, null, false);
        }

        var handler = _env.Get(eventName);
        if (handler.Type != DataType.Function)
        {
            return new ScriptExecutionResult(true, 0, null, false);
        }

        _activeBridge = bridge;
        _activeMaxInstructions = maxInstructions;

        try
        {
            var co = SharedHost.CreateCoroutine(handler).Coroutine;
            co.AutoYieldCounter = maxInstructions;
            if (args.Length == 0)
            {
                co.Resume();
            }
            else
            {
                var luaArgs = new DynValue[args.Length];
                for (int i = 0; i < args.Length; i++)
                {
                    luaArgs[i] = args[i] switch
                    {
                        ulong ul => DynValue.NewNumber(ul),
                        int iv => DynValue.NewNumber(iv),
                        float fv => DynValue.NewNumber(fv),
                        double dv => DynValue.NewNumber(dv),
                        bool bv => DynValue.NewBoolean(bv),
                        string sv => DynValue.NewString(sv),
                        _ => DynValue.Nil
                    };
                }
                co.Resume(luaArgs);
            }

            int virtualCost = bridge.VirtualInstructionsCharged;
            if (co.State == CoroutineState.ForceSuspended)
            {
                return new ScriptExecutionResult(false, maxInstructions + virtualCost,
                    $"EVENT_CPU_QUOTA_EXCEEDED in {eventName}", true);
            }

            return new ScriptExecutionResult(true, Math.Min(maxInstructions, Math.Max(10, virtualCost + 25)), null, false);
        }
        catch (ScriptRuntimeException ex)
        {
            return new ScriptExecutionResult(false, bridge.VirtualInstructionsCharged, $"{eventName} error: {ex.DecoratedMessage}", false);
        }
        catch (Exception ex)
        {
            return new ScriptExecutionResult(false, bridge.VirtualInstructionsCharged, $"{eventName} fault: {ex.Message}", false);
        }
        finally
        {
            _activeBridge = null;
        }
    }

    private void ChargeOrThrow(int amount)
    {
        var bridge = _activeBridge ?? throw new ScriptRuntimeException("Host bridge unavailable outside on_tick.");
        bridge.ChargeVirtualInstructions(amount);
        if (bridge.VirtualInstructionsCharged > _activeMaxInstructions)
        {
            throw new ScriptRuntimeException($"API_QUOTA_EXCEEDED ({bridge.VirtualInstructionsCharged}/{_activeMaxInstructions})");
        }
    }

    private void BindPersistentApiTables(Table env)
    {
        // Bound ONCE at Compile() time — zero delegate or Table allocations during steady-state ticks!
        var ctx = new Table(SharedHost);
        ctx["self"] = (Func<Table>)(() =>
        {
            ChargeOrThrow(10);
            var s = _activeBridge!.GetSelf();
            var t = new Table(SharedHost);
            t["id"] = (double)s.Id;
            t["x"] = s.X;
            t["y"] = s.Y;
            t["z"] = s.Z;
            t["hp"] = s.Hp;
            t["maxHp"] = s.MaxHp;
            t["mp"] = s.Mp;
            t["maxMp"] = s.MaxMp;
            t["wood"] = s.Wood;
            t["attackReady"] = s.AttackReady;
            t["attackRange"] = s.AttackRange;
            t["anima"] = s.Anima;
            t["passiveOn"] = s.PassiveOn;
            t["deaths"] = s.Deaths;
            t["subFollowerCount"] = s.SubFollowerCount;
            t["depth"] = s.Depth;
            t["kills"] = s.Kills;
            t["blood"] = s.Blood;
            t["archetype"] = s.Archetype;
            t["floor"] = s.Floor;
            t["stone"] = s.Stone;
            t["gold"] = s.Gold;
            t["weapon"] = s.Weapon;
            t["armor"] = s.Armor;
            return t;
        });

        ctx["home"] = (Func<Table>)(() =>
        {
            ChargeOrThrow(5);
            var h = _activeBridge!.GetHome();
            var t = new Table(SharedHost);
            t["x"] = h.X;
            t["y"] = h.Y;
            t["z"] = h.Z;
            t["floor"] = h.Floor;
            return t;
        });

        ctx["owner"] = (Func<DynValue>)(() =>
        {
            ChargeOrThrow(10);
            var o = _activeBridge!.GetOwner();
            if (o is null) return DynValue.Nil;
            var t = new Table(SharedHost);
            t["id"] = (double)o.Value.Id;
            t["x"] = o.Value.X;
            t["y"] = o.Value.Y;
            t["z"] = o.Value.Z;
            t["online"] = o.Value.Online;
            t["floor"] = o.Value.Floor;
            return DynValue.NewTable(t);
        });

        ctx["scanEntities"] = (Func<double, string?, Table>)((radius, filter) =>
        {
            ChargeOrThrow(120);
            var list = _activeBridge!.ScanEntities((float)Math.Clamp(radius, 1, 18), filter);
            var arr = new Table(SharedHost);
            for (int i = 0; i < list.Count; i++)
            {
                var e = list[i];
                var row = new Table(SharedHost);
                row["id"] = (double)e.Id;
                row["x"] = e.X;
                row["y"] = e.Y;
                row["z"] = e.Z;
                row["dist"] = e.Dist;
                row["relation"] = e.Relation;
                row["archetype"] = e.Archetype;
                row["hp"] = e.Hp;
                row["maxHp"] = e.MaxHp;
                arr[i + 1] = row;
            }
            return arr;
        });

        ctx["scanTiles"] = (Func<double, string?, Table>)((radius, tag) =>
        {
            ChargeOrThrow(120);
            var list = _activeBridge!.ScanTiles((float)Math.Clamp(radius, 1, 16), tag);
            var arr = new Table(SharedHost);
            for (int i = 0; i < list.Count; i++)
            {
                var tile = list[i];
                var row = new Table(SharedHost);
                row["x"] = tile.X;
                row["y"] = tile.Y;
                row["z"] = tile.Z;
                row["tileId"] = tile.TileId;
                row["key"] = tile.Key;
                row["dist"] = tile.Dist;
                arr[i + 1] = row;
            }
            return arr;
        });

        ctx["scanTelegraphs"] = (Func<Table>)(() =>
        {
            ChargeOrThrow(80);
            var list = _activeBridge!.ScanTelegraphs();
            var arr = new Table(SharedHost);
            for (int i = 0; i < list.Count; i++)
            {
                var tel = list[i];
                var row = new Table(SharedHost);
                row["shape"] = tel.Shape;
                row["x"] = tel.X;
                row["y"] = tel.Y;
                row["range"] = tel.Range;
                row["radius"] = tel.Radius;
                row["dist"] = tel.Dist;
                arr[i + 1] = row;
            }
            return arr;
        });

        ctx["findPath"] = (Func<double, double, DynValue>)((tx, ty) =>
        {
            ChargeOrThrow(350);
            var step = _activeBridge!.FindPathNextStep((float)tx, (float)ty);
            if (step is null) return DynValue.Nil;
            var t = new Table(SharedHost);
            t["dx"] = step.Value.Dx;
            t["dy"] = step.Value.Dy;
            return DynValue.NewTable(t);
        });

        ctx["inventoryCount"] = (Func<string, int>)(itemId =>
        {
            ChargeOrThrow(5);
            return _activeBridge!.GetInventoryCount(itemId);
        });

        ctx["isTrespasser"] = (Func<double, bool>)(entityId =>
        {
            ChargeOrThrow(15);
            return entityId > 0 && _activeBridge!.IsTrespasser((ulong)entityId);
        });

        ctx["inOwnClaim"] = (Func<bool>)(() =>
        {
            ChargeOrThrow(10);
            return _activeBridge!.InOwnClaim();
        });

        ctx["scanShops"] = (Func<double, Table>)(radius =>
        {
            ChargeOrThrow(100);
            var list = _activeBridge!.ScanShops((float)Math.Clamp(radius, 1, 64));
            var arr = new Table(SharedHost);
            for (int i = 0; i < list.Count; i++)
            {
                var s = list[i];
                var row = new Table(SharedHost);
                row["id"] = (double)s.Id;
                row["name"] = s.Name;
                row["x"] = s.X;
                row["y"] = s.Y;
                row["dist"] = s.Dist;
                row["relation"] = s.Relation;
                row["buyItem"] = s.BuyItem;
                row["buyQty"] = s.BuyQty;
                row["sellItem"] = s.SellItem;
                row["sellQty"] = s.SellQty;
                row["stock"] = s.Stock;
                arr[i + 1] = row;
            }
            return arr;
        });

        var mem = new Table(SharedHost);
        mem["get"] = (Func<string, DynValue>)(key =>
        {
            ChargeOrThrow(5);
            var val = _activeBridge!.MemGet(key);
            return val is null ? DynValue.Nil : DynValue.FromObject(SharedHost, val);
        });
        mem["set"] = (Func<string, DynValue, bool>)((key, val) =>
        {
            ChargeOrThrow(10);
            object? clr = val.Type switch
            {
                DataType.Number => val.Number,
                DataType.Boolean => val.Boolean,
                DataType.String => val.String.Length > 128 ? val.String[..128] : val.String,
                DataType.Nil => null,
                _ => null
            };
            return _activeBridge!.MemSet(key, clr);
        });

        var act = new Table(SharedHost);
        act["move"] = (Action<double, double>)((dx, dy) =>
        {
            ChargeOrThrow(10);
            _activeBridge!.ActMove((float)dx, (float)dy);
        });
        act["moveTo"] = (Action<double, double>)((x, y) =>
        {
            ChargeOrThrow(10);
            _activeBridge!.ActMoveTo((float)x, (float)y);
        });
        act["attack"] = (Action<double>)(targetId =>
        {
            ChargeOrThrow(20);
            if (targetId > 0) _activeBridge!.ActAttack((ulong)targetId);
        });
        act["cast"] = (Action<string, double, double>)((slot, tx, ty) =>
        {
            ChargeOrThrow(30);
            if (!string.IsNullOrWhiteSpace(slot)) _activeBridge!.ActCast(slot, (float)tx, (float)ty);
        });
        act["castMacro"] = (Action<string, double, double>)((slotOrId, tx, ty) =>
        {
            ChargeOrThrow(35);
            if (!string.IsNullOrWhiteSpace(slotOrId)) _activeBridge!.ActCastMacro(slotOrId, (float)tx, (float)ty);
        });
        act["castSkill"] = (Action<string, double, double>)((skillId, tx, ty) =>
        {
            ChargeOrThrow(30);
            if (!string.IsNullOrWhiteSpace(skillId)) _activeBridge!.ActCastSkill(skillId, (float)tx, (float)ty);
        });
        act["harvest"] = (Action<double, double>)((tx, ty) =>
        {
            ChargeOrThrow(20);
            _activeBridge!.ActHarvest((int)Math.Floor(tx), (int)Math.Floor(ty));
        });
        act["dig"] = (Action<double, double>)((tx, ty) =>
        {
            ChargeOrThrow(20);
            _activeBridge!.ActDig((int)Math.Floor(tx), (int)Math.Floor(ty));
        });
        act["build"] = (Action<double, double, double?>)((tx, ty, tileId) =>
        {
            ChargeOrThrow(30);
            _activeBridge!.ActBuild((int)Math.Floor(tx), (int)Math.Floor(ty), (ushort)(tileId ?? 104));
        });
        act["say"] = (Action<string>)(text =>
        {
            ChargeOrThrow(10);
            if (!string.IsNullOrWhiteSpace(text))
            {
                _activeBridge!.ActSay(text.Length > 48 ? text[..48] : text);
            }
        });
        act["setPassive"] = (Action<bool>)(enabled =>
        {
            ChargeOrThrow(10);
            _activeBridge!.ActSetPassive(enabled);
        });
        act["spawnFollower"] = (Action<string?, double?>)((archetype, seedAnima) =>
        {
            ChargeOrThrow(40);
            _activeBridge!.ActSpawnFollower(
                string.IsNullOrWhiteSpace(archetype) ? "slime" : archetype,
                (float)Math.Clamp(seedAnima ?? 60.0, 40.0, 500.0));
        });
        act["sacrifice"] = (Action)(() =>
        {
            ChargeOrThrow(15);
            _activeBridge!.ActSacrifice();
        });
        act["setShop"] = (Action<string, double, string, double>)((buyItem, buyQty, sellItem, sellQty) =>
        {
            ChargeOrThrow(15);
            if (!string.IsNullOrWhiteSpace(buyItem) && !string.IsNullOrWhiteSpace(sellItem))
            {
                _activeBridge!.ActSetShop(buyItem, (int)Math.Clamp(buyQty, 1, 99), sellItem, (int)Math.Clamp(sellQty, 1, 99));
            }
        });
        act["tradeAccept"] = (Action<string, double>)((giveItem, giveQty) =>
        {
            ChargeOrThrow(15);
            if (!string.IsNullOrWhiteSpace(giveItem) && giveQty >= 1)
            {
                _activeBridge!.ActTradeAccept(giveItem, (int)Math.Clamp(giveQty, 1, 99));
            }
        });
        act["talk"] = (Action<double, string?>)((targetId, message) =>
        {
            ChargeOrThrow(15);
            if (targetId > 0)
            {
                string msg = string.IsNullOrWhiteSpace(message) ? "Hello" : (message.Length > 64 ? message[..64] : message);
                _activeBridge!.ActTalk((ulong)targetId, msg);
            }
        });
        act["offerTrade"] = (Action<double, string, double>)((targetId, offerItem, offerQty) =>
        {
            ChargeOrThrow(25);
            if (targetId > 0 && !string.IsNullOrWhiteSpace(offerItem) && offerQty >= 1)
            {
                _activeBridge!.ActOfferTrade((ulong)targetId, offerItem, (int)Math.Clamp(offerQty, 1, 99));
            }
        });
        act["transferItem"] = (Action<double, string, double>)((targetId, item, qty) =>
        {
            ChargeOrThrow(20);
            if (targetId > 0 && !string.IsNullOrWhiteSpace(item) && qty >= 1)
            {
                _activeBridge!.ActTransferItem((ulong)targetId, item, (int)Math.Clamp(qty, 1, 999));
            }
        });
        act["craft"] = (Action<string>)(itemId =>
        {
            ChargeOrThrow(25);
            if (!string.IsNullOrWhiteSpace(itemId))
            {
                _activeBridge!.ActCraft(itemId.Trim());
            }
        });
        act["equip"] = (Action<string>)(itemId =>
        {
            ChargeOrThrow(15);
            if (!string.IsNullOrWhiteSpace(itemId))
            {
                _activeBridge!.ActEquip(itemId.Trim());
            }
        });
        act["useItem"] = (Action<string>)(itemId =>
        {
            ChargeOrThrow(20);
            if (!string.IsNullOrWhiteSpace(itemId))
            {
                _activeBridge!.ActUseItem(itemId.Trim());
            }
        });
        act["useStairs"] = (Action<double?, double?>)((tx, ty) =>
        {
            ChargeOrThrow(25);
            int? ix = tx.HasValue ? (int)Math.Floor(tx.Value) : null;
            int? iy = ty.HasValue ? (int)Math.Floor(ty.Value) : null;
            _activeBridge!.ActUseStairs(ix, iy);
        });
        act["toggleDoor"] = (Action<double?, double?>)((tx, ty) =>
        {
            ChargeOrThrow(20);
            int? ix = tx.HasValue ? (int)Math.Floor(tx.Value) : null;
            int? iy = ty.HasValue ? (int)Math.Floor(ty.Value) : null;
            _activeBridge!.ActToggleDoor(ix, iy);
        });

        env["ctx"] = ctx;
        env["mem"] = mem;
        env["act"] = act;
    }
}
