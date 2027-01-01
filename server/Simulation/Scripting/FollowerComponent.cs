namespace SandboxMmo.Server.Simulation.Scripting;

public sealed class FollowerComponent
{
    public const int MaxKvKeys = 32;
    public const int MaxLogEntries = 8;

    public const string DefaultStarterScript = """
-- Sandboxed Follower Script (Lua)
-- Defends home, harvests nearby wood, and builds a defensive wall!
function on_tick()
  local me = ctx.self()
  local home = ctx.home()

  -- 1. Retreat home if low HP
  if (me.hp / me.maxHp) < 0.35 then
    act.moveTo(home.x, home.y)
    act.say("Retreating!")
    return
  end

  -- 2. Defend against nearby hostiles
  local enemies = ctx.scanEntities(8, "hostile")
  if #enemies > 0 then
    local target = enemies[1]
    if target.dist <= 1.8 then
      act.attack(target.id)
    else
      act.moveTo(target.x, target.y)
    end
    return
  end

  -- 3. If carrying wood, build a wall near home (requires Build module)
  if me.wood >= 2 then
    local wx = math.floor(home.x) + 2
    local wy = math.floor(home.y)
    local dist = math.sqrt((wx + 0.5 - me.x)^2 + (wy + 0.5 - me.y)^2)
    if dist <= 2.2 then
      act.build(wx, wy, 104)
      act.say("Wall built!")
    else
      act.moveTo(wx + 0.5, wy + 0.5)
    end
    return
  end

  -- 4. Otherwise harvest nearest tree
  local trees = ctx.scanTiles(12, "wood")
  if #trees > 0 then
    local tree = trees[1]
    if tree.dist <= 1.8 then
      act.harvest(tree.x, tree.y)
    else
      act.moveTo(tree.x + 0.5, tree.y + 0.5)
    end
    return
  end

  -- 5. Idle near owner
  local owner = ctx.owner()
  if owner then
    local dx = owner.x - me.x
    local dy = owner.y - me.y
    if (dx * dx + dy * dy) > 9 then
      act.moveTo(owner.x, owner.y)
    end
  end
end
""";

    public IScriptVm Vm { get; } = new MoonSharpVm();
    public string LuaSource { get; set; } = DefaultStarterScript;
    public string? BlockGraphJson { get; set; }
    public ScriptTier Tier { get; set; } = ScriptTier.Tactical;
    public bool EnablePathfinding { get; set; }
    public bool EnableBuildModule { get; set; } = true;

    public int BandwidthCost { get; set; }
    public bool IsThrottled { get; set; }
    public bool IsFaulted { get; set; }
    public int ConsecutiveFaults { get; set; }
    public string? LastError { get; set; }
    public int LastInstructionsUsed { get; set; }
    public int InstructionBudget => Tier switch
    {
        ScriptTier.Reflex    => 600,
        ScriptTier.Tactical  => 1800,
        ScriptTier.Commander => 4000,
        _                    => 600
    };

    public int BaseTickStride => Tier switch
    {
        ScriptTier.Reflex    => 10, // 2 Hz
        ScriptTier.Tactical  => 5,  // 4 Hz
        ScriptTier.Commander => 4,  // 5 Hz
        _                    => 10
    };

    public float HomeX { get; set; }
    public float HomeY { get; set; }
    public int HomeFloor { get; set; }
    public int WoodCarried { get; set; }
    public int DeathCount { get; set; } // Two-death rule: 1st death respawns at home, 2nd death leaves revivable corpse!
    public uint LastHarvestTick { get; set; }
    public uint LastSayTick { get; set; }
    public uint LastTradeTick { get; set; }
    public uint LastSubSpawnTick { get; set; }
    public float LastAnimaEventMilestone { get; set; }

    // Manual RTS Command Override (pauses autonomous script until order finishes or player hits Resume Script!)
    public bool HasManualOrder { get; set; }
    public float ManualMoveX { get; set; }
    public float ManualMoveY { get; set; }
    public ulong ManualAttackTargetId { get; set; }
    public bool ManualHoldPosition { get; set; }

    public Dictionary<string, object> MemoryKv { get; } = new(StringComparer.Ordinal);
    public Queue<string> RecentLogs { get; } = new();
    public FollowerCommandBuffer ActiveIntent;

    public string StatusLabel =>
        IsFaulted ? "FAULTED"
        : HasManualOrder ? "MANUAL"
        : IsThrottled ? "THROTTLED"
        : "RUNNING";

    public void ClearManualOrder()
    {
        HasManualOrder = false;
        ManualAttackTargetId = 0;
        ManualHoldPosition = false;
    }

    public void AddLog(string line)
    {
        RecentLogs.Enqueue(line);
        while (RecentLogs.Count > MaxLogEntries)
        {
            RecentLogs.Dequeue();
        }
    }
}
