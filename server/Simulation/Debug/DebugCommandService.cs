using SandboxMmo.Server.Data;
using SandboxMmo.Server.Net;
using SandboxMmo.Server.Simulation.Ai;
using SandboxMmo.Server.Simulation.Economy;
using SandboxMmo.Server.Simulation.Ecs;
using SandboxMmo.Server.Simulation.Spatial;

namespace SandboxMmo.Server.Simulation.Debug;

/// <summary>
/// Server-authoritative debug/developer console commands (disable in production with --no-debug).
/// </summary>
public static class DebugCommandService
{
    public static DebugResponsePayload Execute(
        Entity player,
        string rawCommand,
        uint tick,
        GameDataCatalog catalog,
        Chunk32 chunk,
        TransformationService transformService,
        EvolutionTreeService evolutionTree,
        IReadOnlyDictionary<ulong, Entity> entities,
        Func<string, float, float, int, Entity> spawnWildMob,
        Func<bool> saveWorld,
        Action resetWorld,
        List<TileChange> tickTileChanges,
        List<WorldEventDto> tickEvents)
    {
        if (string.IsNullOrWhiteSpace(rawCommand))
        {
            return new DebugResponsePayload(["Empty command. Type 'help'."], false);
        }

        var parts = rawCommand.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string cmd = parts[0].ToLowerInvariant();
        string[] args = parts.Length > 1 ? parts[1..] : [];

        switch (cmd)
        {
            case "help":
                return new DebugResponsePayload(
                [
                    "Debug commands:",
                    "  tp <x> <y> [floor]      - Teleport (x/y: 1..62, floor: -2..2)",
                    "  floor <f>               - Jump to floor (-2..2; carves pad underground)",
                    "  anima <+N | N>          - Add or set Anima",
                    "  heal                    - Full HP/MP, clear cooldowns/bleed/slow",
                    "  give <item|all> [qty]   - Give item(s) from catalog",
                    "  equip <itemId>          - Give (if missing) & equip weapon/armor",
                    "  blood <+N | N>          - Modify BloodConsumed & check evolution",
                    "  kills <+N | N>          - Modify KillsTotal & check evolution",
                    "  morph <archetype>       - Force-morph to any archetype",
                    "  spawn <arch> [count]    - Spawn 1..10 wild AI mobs on current floor",
                    "  skill <skillId|all>     - Learn skill(s) (all sets 100% mastery)",
                    "  god                     - Toggle invulnerability + infinite Anima",
                    "  inspect [entityId]      - Inspect self or entity details",
                    "  entities [all]          - List live entities on floor (or all floors)",
                    "  save | reset            - Save snapshot or reset world",
                    "  clear                   - Clear console log (client-side)"
                ]);

            case "tp":
            {
                if (args.Length < 2 || !float.TryParse(args[0], out float tx) || !float.TryParse(args[1], out float ty))
                {
                    return new DebugResponsePayload(["Usage: tp <x> <y> [floor]"], false);
                }
                int targetFloor = player.Transform.Floor;
                if (args.Length >= 3 && int.TryParse(args[2], out int tf))
                {
                    targetFloor = Math.Clamp(tf, Chunk32.MinFloor, Chunk32.MaxFloor);
                }
                float cx = Math.Clamp(tx, 1.2f, Chunk32.Size - 1.2f);
                float cy = Math.Clamp(ty, 1.2f, Chunk32.Size - 1.2f);
                EnsureSafeLanding(cx, cy, targetFloor, chunk, tickTileChanges);
                player.Transform.X = cx;
                player.Transform.Y = cy;
                player.Transform.Floor = targetFloor;
                player.Combat.ClearMoveGoal();
                player.Path.Clear();
                player.AppearanceDirty = true;
                return new DebugResponsePayload([$"Teleported to ({cx:0.0}, {cy:0.0}) Floor {targetFloor}."]);
            }

            case "floor":
            {
                if (args.Length < 1 || !int.TryParse(args[0], out int targetFloor))
                {
                    return new DebugResponsePayload(["Usage: floor <-2..2>"], false);
                }
                targetFloor = Math.Clamp(targetFloor, Chunk32.MinFloor, Chunk32.MaxFloor);
                EnsureSafeLanding(player.Transform.X, player.Transform.Y, targetFloor, chunk, tickTileChanges);
                player.Transform.Floor = targetFloor;
                player.Combat.ClearMoveGoal();
                player.Path.Clear();
                player.AppearanceDirty = true;
                return new DebugResponsePayload([$"Moved to Floor {targetFloor}."]);
            }

            case "anima":
            {
                if (args.Length < 1 || !TryParseDeltaOrAbsolute(args[0], player.Stats.Anima, out float nextAnima))
                {
                    return new DebugResponsePayload(["Usage: anima <+N | -N | N>"], false);
                }
                player.Stats.Anima = MathF.Max(0f, nextAnima);
                return new DebugResponsePayload([$"Anima is now {(int)player.Stats.Anima}."]);
            }

            case "heal":
            {
                player.Stats.Hp = player.Stats.MaxHp;
                player.Stats.Mp = player.Stats.MaxMp;
                player.Combat.AbilityReadyTick.Clear();
                player.Combat.SlowUntilTick = 0;
                player.Combat.BleedUntilTick = 0;
                return new DebugResponsePayload([$"Healed to {player.Stats.Hp}/{player.Stats.MaxHp} HP, {player.Stats.Mp}/{player.Stats.MaxMp} MP. Cooldowns & debuffs cleared."]);
            }

            case "give":
            {
                if (args.Length < 1)
                {
                    return new DebugResponsePayload(["Usage: give <itemId|all> [qty]"], false);
                }
                string id = args[0].ToLowerInvariant();
                if (id == "all")
                {
                    foreach (var it in catalog.Items.Values)
                    {
                        player.Inventory.Add(it.Id, it.Category == "material" ? 20 : 2);
                    }
                    return new DebugResponsePayload([$"Granted all {catalog.Items.Count} catalog items."]);
                }
                if (!catalog.Items.TryGetValue(id, out var def))
                {
                    return new DebugResponsePayload([$"Unknown item '{id}'. Valid: {string.Join(", ", catalog.Items.Keys)}"], false);
                }
                int qty = args.Length >= 2 && int.TryParse(args[1], out var q) ? Math.Clamp(q, 1, 999) : 1;
                player.Inventory.Add(def.Id, qty);
                return new DebugResponsePayload([$"Added {qty}x {def.Name} (total: {player.Inventory.GetCount(def.Id)})."]);
            }

            case "equip":
            {
                if (args.Length < 1)
                {
                    return new DebugResponsePayload(["Usage: equip <itemId>"], false);
                }
                string id = args[0].ToLowerInvariant();
                if (!catalog.Items.TryGetValue(id, out var def))
                {
                    return new DebugResponsePayload([$"Unknown item '{id}'."], false);
                }
                if (player.Inventory.GetCount(def.Id) <= 0)
                {
                    player.Inventory.Add(def.Id, 1);
                }
                bool ok = CraftingService.TryEquip(player, def.Id, catalog, out var msg);
                return new DebugResponsePayload([msg], ok);
            }

            case "blood":
            {
                if (args.Length < 1 || !TryParseDeltaOrAbsolute(args[0], player.Progression.BloodConsumed, out float next))
                {
                    return new DebugResponsePayload(["Usage: blood <+N | N>"], false);
                }
                player.Progression.BloodConsumed = Math.Max(0, (int)next);
                bool evo = evolutionTree.TryEvaluateAutomaticEvolution(player, "on_kill", chunk, transformService, tickTileChanges, tickEvents, out var def);
                return new DebugResponsePayload(
                    evo ? [$"Blood = {player.Progression.BloodConsumed} -> AUTO-EVOLVED into {def!.DisplayName}!"] : [$"Blood = {player.Progression.BloodConsumed}."]);
            }

            case "kills":
            {
                if (args.Length < 1 || !TryParseDeltaOrAbsolute(args[0], player.Progression.KillsTotal, out float next))
                {
                    return new DebugResponsePayload(["Usage: kills <+N | N>"], false);
                }
                player.Progression.KillsTotal = Math.Max(0, (int)next);
                bool evo = evolutionTree.TryEvaluateAutomaticEvolution(player, "on_kill", chunk, transformService, tickTileChanges, tickEvents, out var def);
                return new DebugResponsePayload(
                    evo ? [$"Kills = {player.Progression.KillsTotal} -> AUTO-EVOLVED into {def!.DisplayName}!"] : [$"Kills = {player.Progression.KillsTotal}."]);
            }

            case "morph":
            {
                if (args.Length < 1)
                {
                    return new DebugResponsePayload([$"Usage: morph <arch>. Valid: {string.Join(", ", catalog.Archetypes.Keys)}"], false);
                }
                string arch = args[0].ToLowerInvariant();
                if (!catalog.Archetypes.TryGetValue(arch, out var def))
                {
                    return new DebugResponsePayload([$"Unknown archetype '{arch}'."], false);
                }
                player.Progression.EvolutionLocked = false;
                transformService.ApplyArchetypeUnchecked(player, def);
                player.Stats.Hp = player.Stats.MaxHp;
                player.Stats.Mp = player.Stats.MaxMp;
                return new DebugResponsePayload([$"Force-morphed into {def.DisplayName} ({def.Id})."]);
            }

            case "spawn":
            {
                if (args.Length < 1)
                {
                    return new DebugResponsePayload(["Usage: spawn <archetype> [count]"], false);
                }
                string arch = args[0].ToLowerInvariant();
                if (!catalog.Archetypes.ContainsKey(arch))
                {
                    return new DebugResponsePayload([$"Unknown archetype '{arch}'."], false);
                }
                int count = args.Length >= 2 && int.TryParse(args[1], out var c) ? Math.Clamp(c, 1, 10) : 1;
                var spawned = new List<string>();
                for (int i = 0; i < count; i++)
                {
                    float ang = (i * MathF.PI * 2f) / Math.Max(1, count);
                    float sx = Math.Clamp(player.Transform.X + MathF.Cos(ang) * 2.2f, 1.5f, Chunk32.Size - 1.5f);
                    float sy = Math.Clamp(player.Transform.Y + MathF.Sin(ang) * 2.2f, 1.5f, Chunk32.Size - 1.5f);
                    var mob = spawnWildMob(arch, sx, sy, player.Transform.Floor);
                    spawned.Add($"#{mob.Id} ({mob.Body.ArchetypeId})");
                }
                return new DebugResponsePayload([$"Spawned {count}x {arch} on Floor {player.Transform.Floor}: {string.Join(", ", spawned)}"]);
            }

            case "skill":
            {
                if (args.Length < 1)
                {
                    return new DebugResponsePayload(["Usage: skill <skillId|all>"], false);
                }
                string sid = args[0].ToLowerInvariant();
                if (sid == "all")
                {
                    foreach (var ab in catalog.Abilities.Values)
                    {
                        player.Progression.KnownSkills.Add(ab.Id);
                        player.Progression.SkillMastery[ab.Id] = 100f;
                    }
                    return new DebugResponsePayload([$"Learned all {catalog.Abilities.Count} skills at 100% mastery!"]);
                }
                if (!catalog.Abilities.TryGetValue(sid, out var def))
                {
                    return new DebugResponsePayload([$"Unknown skill '{sid}'."], false);
                }
                player.Progression.KnownSkills.Add(def.Id);
                player.Progression.SkillMastery[def.Id] = 100f;
                return new DebugResponsePayload([$"Learned {def.Name} ({def.Id}) at 100% mastery."]);
            }

            case "god":
            {
                player.Stats.IsGodMode = !player.Stats.IsGodMode;
                if (player.Stats.IsGodMode)
                {
                    player.Stats.Hp = player.Stats.MaxHp;
                    player.Stats.Mp = player.Stats.MaxMp;
                    player.Stats.Anima = MathF.Max(player.Stats.Anima, 9999f);
                }
                return new DebugResponsePayload([$"God Mode: {(player.Stats.IsGodMode ? "ON (invulnerable + 9999+ Anima)" : "OFF")}."]);
            }

            case "inspect":
            {
                Entity? target = player;
                if (args.Length >= 1 && ulong.TryParse(args[0], out ulong tid))
                {
                    entities.TryGetValue(tid, out target);
                }
                if (target is null)
                {
                    return new DebugResponsePayload(["Entity not found."], false);
                }
                var lines = new List<string>
                {
                    $"[{target.Id}] {target.Identity.DisplayName} ({target.Body.ArchetypeId}) brain={target.Identity.Brain} faction={target.Identity.FactionId}",
                    $"  pos=({target.Transform.X:0.00},{target.Transform.Y:0.00},z={target.Transform.Z:0.0}) floor={target.Transform.Floor} r={target.Transform.Radius:0.00}",
                    $"  hp={target.Stats.Hp:0}/{target.Stats.MaxHp:0} mp={target.Stats.Mp:0}/{target.Stats.MaxMp:0} anima={target.Stats.Anima:0} god={target.Stats.IsGodMode}",
                    $"  gear: weapon={target.Equipment.WeaponItemId ?? "none"} armor={target.Equipment.ArmorItemId ?? "none"} | kills={target.Progression.KillsTotal} blood={target.Progression.BloodConsumed}",
                    $"  inv: {(target.Inventory.Items.Count == 0 ? "empty" : string.Join(", ", target.Inventory.Items.Select(kv => $"{kv.Key}:{kv.Value}")))}"
                };
                if (target.Memory is { } mem)
                {
                    lines.Add($"  ai: goal={mem.CurrentGoal} trust={mem.GetEffectiveTrust(player.Id, tick):0} fear={mem.GetEffectiveFear(player.Id, tick):0} mems={mem.CountActiveEpisodes()}");
                }
                if (target.Follower is { } fc)
                {
                    lines.Add($"  follower: status={fc.StatusLabel} depth={target.Identity.ChainDepth} deaths={fc.DeathCount}/2 bw={fc.BandwidthCost}");
                }
                return new DebugResponsePayload(lines);
            }

            case "entities":
            {
                bool allFloors = args.Length >= 1 && args[0].Equals("all", StringComparison.OrdinalIgnoreCase);
                var list = entities.Values
                    .Where(e => allFloors || e.Transform.Floor == player.Transform.Floor)
                    .OrderBy(e => e.Transform.Floor)
                    .ThenBy(e => e.Id)
                    .Take(30)
                    .Select(e => $"  #{e.Id} {e.Identity.DisplayName} [{e.Body.ArchetypeId}] F{e.Transform.Floor} ({e.Transform.X:0.0},{e.Transform.Y:0.0}) HP:{e.Stats.Hp:0}/{e.Stats.MaxHp:0}")
                    .ToList();
                list.Insert(0, $"Entities ({list.Count}{(allFloors ? " across all floors" : $" on Floor {player.Transform.Floor}")}):");
                return new DebugResponsePayload(list);
            }

            case "save":
            {
                bool ok = saveWorld();
                return new DebugResponsePayload([ok ? "World snapshot saved." : "Persistence disabled (--no-save)."], ok);
            }

            case "reset":
            {
                resetWorld();
                return new DebugResponsePayload(["World reset to starter chunk!"]);
            }

            default:
                return new DebugResponsePayload([$"Unknown command '{cmd}'. Type 'help'."], false);
        }
    }

    private static bool TryParseDeltaOrAbsolute(string raw, float current, out float result)
    {
        if (raw.StartsWith('+') || raw.StartsWith('-'))
        {
            if (float.TryParse(raw, out float delta))
            {
                result = current + delta;
                return true;
            }
            result = current;
            return false;
        }
        return float.TryParse(raw, out result);
    }

    private static void EnsureSafeLanding(float x, float y, int floor, Chunk32 chunk, List<TileChange> tileChanges)
    {
        int cx = (int)MathF.Floor(x);
        int cy = (int)MathF.Floor(y);
        if (floor == 0) return;

        int gLayer = Chunk32.GroundLayer(floor);
        int sLayer = Chunk32.StructLayer(floor);
        ushort fillGround = floor < 0 ? (ushort)5 : (ushort)4;
        for (int dy = -1; dy <= 1; dy++)
        {
            for (int dx = -1; dx <= 1; dx++)
            {
                int tx = cx + dx;
                int ty = cy + dy;
                if (!chunk.InBounds(tx, ty)) continue;
                if (chunk.GetGround(tx, ty, floor) == 0)
                {
                    chunk.SetGround(tx, ty, floor, fillGround);
                    tileChanges.Add(new TileChange(tx, ty, gLayer, fillGround));
                }
                if (floor < 0 && chunk.GetStruct(tx, ty, floor) == 110)
                {
                    chunk.SetStruct(tx, ty, floor, 0);
                    tileChanges.Add(new TileChange(tx, ty, sLayer, 0));
                }
            }
        }
    }
}
