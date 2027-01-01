using MoonSharp.Interpreter;

namespace SandboxMmo.Server.Simulation.Scripting;

/// <summary>
/// Strict MoonSharp sandbox enforcing whitelist-only globals and hard coroutine instruction quotas.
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

    private Script? _script;
    private DynValue? _onTickFn;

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
            var script = new Script(SafeModules);

            // Strip any remaining unsafe globals from Basic/ErrorHandling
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

            // Compile with an instruction cap on top-level initialization too
            var initFn = script.LoadString(luaSource, codeFriendlyName: "follower.lua");
            var initCo = script.CreateCoroutine(initFn).Coroutine;
            initCo.AutoYieldCounter = 1000;
            initCo.Resume();
            if (initCo.State == CoroutineState.ForceSuspended)
            {
                error = "Top-level script initialization exceeded 1000 instructions.";
                return false;
            }

            var onTick = script.Globals.Get("on_tick");
            if (onTick.Type != DataType.Function)
            {
                error = "Script must define a global function: function on_tick() ... end";
                return false;
            }

            _script = script;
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
        if (_script is null || _onTickFn is null)
        {
            return new ScriptExecutionResult(false, 0, "No compiled script.", false);
        }

        try
        {
            BindApis(_script, bridge, maxInstructions);

            var co = _script.CreateCoroutine(_onTickFn).Coroutine;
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

            // Estimate bytecode instructions from remaining counter + virtual API cost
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
    }

    private static void BindApis(Script script, IScriptHostBridge bridge, int maxInstructions)
    {
        void CheckVirtualQuota(int charge)
        {
            bridge.ChargeVirtualInstructions(charge);
            if (bridge.VirtualInstructionsCharged > maxInstructions)
            {
                throw new ScriptRuntimeException($"API_QUOTA_EXCEEDED ({bridge.VirtualInstructionsCharged}/{maxInstructions})");
            }
        }

        // ctx (read-only world perception)
        var ctx = new Table(script);
        ctx["self"] = (Func<Table>)(() =>
        {
            CheckVirtualQuota(10);
            var s = bridge.GetSelf();
            var t = new Table(script);
            t["id"] = (double)s.Id;
            t["x"] = s.X;
            t["y"] = s.Y;
            t["z"] = s.Z;
            t["hp"] = s.Hp;
            t["maxHp"] = s.MaxHp;
            t["wood"] = s.Wood;
            t["attackReady"] = s.AttackReady;
            t["attackRange"] = s.AttackRange;
            return t;
        });

        ctx["home"] = (Func<Table>)(() =>
        {
            CheckVirtualQuota(5);
            var h = bridge.GetHome();
            var t = new Table(script);
            t["x"] = h.X;
            t["y"] = h.Y;
            t["z"] = h.Z;
            return t;
        });

        ctx["owner"] = (Func<DynValue>)(() =>
        {
            CheckVirtualQuota(10);
            var o = bridge.GetOwner();
            if (o is null) return DynValue.Nil;
            var t = new Table(script);
            t["id"] = (double)o.Value.Id;
            t["x"] = o.Value.X;
            t["y"] = o.Value.Y;
            t["z"] = o.Value.Z;
            t["online"] = o.Value.Online;
            return DynValue.NewTable(t);
        });

        ctx["scanEntities"] = (Func<double, string?, Table>)((radius, filter) =>
        {
            CheckVirtualQuota(120);
            var list = bridge.ScanEntities((float)Math.Clamp(radius, 1, 18), filter);
            var arr = new Table(script);
            for (int i = 0; i < list.Count; i++)
            {
                var e = list[i];
                var row = new Table(script);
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
            CheckVirtualQuota(120);
            var list = bridge.ScanTiles((float)Math.Clamp(radius, 1, 16), tag);
            var arr = new Table(script);
            for (int i = 0; i < list.Count; i++)
            {
                var tile = list[i];
                var row = new Table(script);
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
            CheckVirtualQuota(80);
            var list = bridge.ScanTelegraphs();
            var arr = new Table(script);
            for (int i = 0; i < list.Count; i++)
            {
                var tel = list[i];
                var row = new Table(script);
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
            CheckVirtualQuota(350);
            var step = bridge.FindPathNextStep((float)tx, (float)ty);
            if (step is null) return DynValue.Nil;
            var t = new Table(script);
            t["dx"] = step.Value.Dx;
            t["dy"] = step.Value.Dy;
            return DynValue.NewTable(t);
        });

        ctx["inventoryCount"] = (Func<string, int>)(itemId =>
        {
            CheckVirtualQuota(5);
            return bridge.GetInventoryCount(itemId);
        });

        // mem (persistent bounded KV store)
        var mem = new Table(script);
        mem["get"] = (Func<string, DynValue>)(key =>
        {
            CheckVirtualQuota(5);
            var val = bridge.MemGet(key);
            return val is null ? DynValue.Nil : DynValue.FromObject(script, val);
        });
        mem["set"] = (Func<string, DynValue, bool>)((key, val) =>
        {
            CheckVirtualQuota(10);
            object? clr = val.Type switch
            {
                DataType.Number => val.Number,
                DataType.Boolean => val.Boolean,
                DataType.String => val.String.Length > 128 ? val.String[..128] : val.String,
                DataType.Nil => null,
                _ => null
            };
            return bridge.MemSet(key, clr);
        });

        // act (queued authoritative intents)
        var act = new Table(script);
        act["move"] = (Action<double, double>)((dx, dy) =>
        {
            CheckVirtualQuota(10);
            bridge.ActMove((float)dx, (float)dy);
        });
        act["moveTo"] = (Action<double, double>)((x, y) =>
        {
            CheckVirtualQuota(10);
            bridge.ActMoveTo((float)x, (float)y);
        });
        act["attack"] = (Action<double>)(targetId =>
        {
            CheckVirtualQuota(20);
            if (targetId > 0) bridge.ActAttack((ulong)targetId);
        });
        act["cast"] = (Action<string, double, double>)((slot, tx, ty) =>
        {
            CheckVirtualQuota(30);
            if (!string.IsNullOrWhiteSpace(slot)) bridge.ActCast(slot, (float)tx, (float)ty);
        });
        act["harvest"] = (Action<double, double>)((tx, ty) =>
        {
            CheckVirtualQuota(20);
            bridge.ActHarvest((int)Math.Floor(tx), (int)Math.Floor(ty));
        });
        act["build"] = (Action<double, double, double?>)((tx, ty, tileId) =>
        {
            CheckVirtualQuota(30);
            bridge.ActBuild((int)Math.Floor(tx), (int)Math.Floor(ty), (ushort)(tileId ?? 104));
        });
        act["say"] = (Action<string>)(text =>
        {
            CheckVirtualQuota(10);
            if (!string.IsNullOrWhiteSpace(text))
            {
                bridge.ActSay(text.Length > 48 ? text[..48] : text);
            }
        });

        script.Globals["ctx"] = ctx;
        script.Globals["mem"] = mem;
        script.Globals["act"] = act;
    }
}
