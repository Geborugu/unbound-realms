export type ConditionKind =
  | "self_hp_lt"
  | "anima_lt"
  | "anima_gt"
  | "telegraph_near"
  | "enemy_within"
  | "wood_gte"
  | "tree_within"
  | "owner_far"
  | "on_owner_died"
  | "on_first_death"
  | "on_anima_reached"
  | "on_command"
  | "always";

export type ActionKind =
  | "flee_home"
  | "dodge_telegraph"
  | "passive_on"
  | "passive_off"
  | "attack_nearest"
  | "kite_nearest"
  | "cast_q_nearest"
  | "cast_macro_r"
  | "cast_ice_burst"
  | "cast_w_self"
  | "cast_e_self"
  | "harvest_wood"
  | "build_wall_home"
  | "follow_owner"
  | "spawn_sub_slime"
  | "spawn_sub_goblin"
  | "sacrifice_self";

export interface BlockRule {
  id: string;
  condition: ConditionKind;
  value: number;
  action: ActionKind;
  say?: string;
}

export interface BlockGraph {
  version: 1;
  rules: BlockRule[];
}

export interface ConditionMeta {
  kind: ConditionKind;
  label: string;
  hasValue: boolean;
  defaultValue: number;
  unit: string;
  color: string;
}

export interface ActionMeta {
  kind: ActionKind;
  label: string;
  requiresBuild?: boolean;
  color: string;
}

export const CONDITION_CATALOG: ConditionMeta[] = [
  { kind: "self_hp_lt", label: "My HP % <", hasValue: true, defaultValue: 35, unit: "%", color: "#ff7b72" },
  { kind: "anima_lt", label: "My Anima <", hasValue: true, defaultValue: 40, unit: "anima", color: "#f0c674" },
  { kind: "anima_gt", label: "My Anima >", hasValue: true, defaultValue: 150, unit: "anima", color: "#f0c674" },
  { kind: "telegraph_near", label: "Spell Danger <", hasValue: true, defaultValue: 2, unit: "tiles", color: "#ff9e64" },
  { kind: "enemy_within", label: "Enemy within", hasValue: true, defaultValue: 8, unit: "tiles", color: "#f85149" },
  { kind: "wood_gte", label: "Wood carried >=", hasValue: true, defaultValue: 2, unit: "wood", color: "#d29922" },
  { kind: "tree_within", label: "Tree within", hasValue: true, defaultValue: 12, unit: "tiles", color: "#7ee787" },
  { kind: "owner_far", label: "Owner farther >", hasValue: true, defaultValue: 3, unit: "tiles", color: "#58a6ff" },
  { kind: "on_owner_died", label: "EVENT: Owner Died", hasValue: false, defaultValue: 0, unit: "", color: "#e63946" },
  { kind: "on_first_death", label: "EVENT: My 1st Death", hasValue: false, defaultValue: 0, unit: "", color: "#ff7b00" },
  { kind: "on_anima_reached", label: "EVENT: Anima Milestone", hasValue: false, defaultValue: 0, unit: "", color: "#f0c674" },
  { kind: "on_command", label: "EVENT: RTS Command", hasValue: false, defaultValue: 0, unit: "", color: "#00f5d4" },
  { kind: "always", label: "Always (Else)", hasValue: false, defaultValue: 0, unit: "", color: "#8b949e" },
];

export const ACTION_CATALOG: ActionMeta[] = [
  { kind: "flee_home", label: "Flee to Home", color: "#ff7b72" },
  { kind: "dodge_telegraph", label: "Dodge Incoming Spell", color: "#ff9e64" },
  { kind: "passive_on", label: "Turn Overdrive Passive ON", color: "#ff5555" },
  { kind: "passive_off", label: "Turn Overdrive Passive OFF", color: "#8b949e" },
  { kind: "attack_nearest", label: "Auto-Attack Nearest Enemy", color: "#f85149" },
  { kind: "kite_nearest", label: "Orb-Walk / Kite Enemy", color: "#bc8cff" },
  { kind: "cast_q_nearest", label: "Cast [Q] at Nearest Enemy", color: "#f0c674" },
  { kind: "cast_macro_r", label: "Cast [R] Spell Macro at Enemy", color: "#c77dff" },
  { kind: "cast_ice_burst", label: "Combo: Empower+Frost+Ice Bolt", color: "#4cc9f0" },
  { kind: "cast_w_self", label: "Cast [W] Mobility / Utility", color: "#58a6ff" },
  { kind: "cast_e_self", label: "Cast [E] Signature", color: "#79c0ff" },
  { kind: "harvest_wood", label: "Harvest Nearest Tree", requiresBuild: true, color: "#7ee787" },
  { kind: "build_wall_home", label: "Build Wood Wall near Home", requiresBuild: true, color: "#d29922" },
  { kind: "follow_owner", label: "Follow Owner", color: "#58a6ff" },
  { kind: "spawn_sub_slime", label: "Spawn Sub-Slime (60A + Tax)", color: "#40c4ff" },
  { kind: "spawn_sub_goblin", label: "Spawn Sub-Goblin (60A + Tax)", color: "#7ee787" },
  { kind: "sacrifice_self", label: "Sacrifice Self (Leave No Trace)", color: "#e63946" },
];

export interface BlockTemplate {
  name: string;
  category: "Survival" | "Combat" | "Sandbox" | "Events";
  rule: Omit<BlockRule, "id">;
}

export const BLOCK_PALETTE: BlockTemplate[] = [
  {
    name: "Retreat Low HP",
    category: "Survival",
    rule: { condition: "self_hp_lt", value: 35, action: "flee_home", say: "Retreating!" },
  },
  {
    name: "Dodge AOE Spell",
    category: "Survival",
    rule: { condition: "telegraph_near", value: 2, action: "dodge_telegraph", say: "Dodging!" },
  },
  {
    name: "Save Anima (Passive OFF)",
    category: "Survival",
    rule: { condition: "anima_lt", value: 40, action: "passive_off", say: "Saving Anima" },
  },
  {
    name: "Combat Overdrive (ON)",
    category: "Combat",
    rule: { condition: "enemy_within", value: 7, action: "passive_on" },
  },
  {
    name: "Cast [Q] Skill",
    category: "Combat",
    rule: { condition: "enemy_within", value: 7, action: "cast_q_nearest" },
  },
  {
    name: "Fire [R] Macro",
    category: "Combat",
    rule: { condition: "enemy_within", value: 9, action: "cast_macro_r" },
  },
  {
    name: "Frost Burst Combo",
    category: "Combat",
    rule: { condition: "enemy_within", value: 9, action: "cast_ice_burst" },
  },
  {
    name: "Orb-Walk Kite",
    category: "Combat",
    rule: { condition: "enemy_within", value: 8, action: "kite_nearest" },
  },
  {
    name: "Auto-Attack",
    category: "Combat",
    rule: { condition: "enemy_within", value: 8, action: "attack_nearest" },
  },
  {
    name: "Build Fort Wall",
    category: "Sandbox",
    rule: { condition: "wood_gte", value: 2, action: "build_wall_home", say: "Wall built!" },
  },
  {
    name: "Harvest Timber",
    category: "Sandbox",
    rule: { condition: "tree_within", value: 12, action: "harvest_wood" },
  },
  {
    name: "Escort Owner",
    category: "Sandbox",
    rule: { condition: "owner_far", value: 3, action: "follow_owner" },
  },
  {
    name: "Auto-Spawn Sub-Slime",
    category: "Events",
    rule: { condition: "anima_gt", value: 150, action: "spawn_sub_slime", say: "Spawning sub!" },
  },
  {
    name: "Owner Died -> Sacrifice",
    category: "Events",
    rule: { condition: "on_owner_died", value: 0, action: "sacrifice_self", say: "No trace!" },
  },
  {
    name: "Owner Died -> Flee Home",
    category: "Events",
    rule: { condition: "on_owner_died", value: 0, action: "flee_home", say: "Master fell!" },
  },
  {
    name: "1st Death -> Passive OFF",
    category: "Events",
    rule: { condition: "on_first_death", value: 0, action: "passive_off", say: "Saved Anima!" },
  },
];

let nextBlockSeq = 1;
export function makeRuleId(): string {
  return `blk_${Date.now().toString(36)}_${nextBlockSeq++}`;
}

export function createDefaultHarvesterGraph(): BlockGraph {
  return {
    version: 1,
    rules: [
      { id: makeRuleId(), condition: "self_hp_lt", value: 35, action: "flee_home", say: "Retreating!" },
      { id: makeRuleId(), condition: "enemy_within", value: 8, action: "attack_nearest" },
      { id: makeRuleId(), condition: "wood_gte", value: 2, action: "build_wall_home", say: "Wall built!" },
      { id: makeRuleId(), condition: "tree_within", value: 12, action: "harvest_wood" },
      { id: makeRuleId(), condition: "owner_far", value: 3, action: "follow_owner" },
    ],
  };
}

export function createKiterGraph(): BlockGraph {
  return {
    version: 1,
    rules: [
      { id: makeRuleId(), condition: "telegraph_near", value: 2, action: "dodge_telegraph", say: "Dodging!" },
      { id: makeRuleId(), condition: "self_hp_lt", value: 30, action: "cast_w_self" },
      { id: makeRuleId(), condition: "enemy_within", value: 7, action: "cast_q_nearest" },
      { id: makeRuleId(), condition: "enemy_within", value: 9, action: "kite_nearest" },
      { id: makeRuleId(), condition: "owner_far", value: 3, action: "follow_owner" },
    ],
  };
}

export function createEmpireLieutenantGraph(): BlockGraph {
  return {
    version: 1,
    rules: [
      { id: makeRuleId(), condition: "on_owner_died", value: 0, action: "sacrifice_self", say: "For the Master!" },
      { id: makeRuleId(), condition: "on_first_death", value: 0, action: "passive_off", say: "Conserving Anima!" },
      { id: makeRuleId(), condition: "anima_gt", value: 140, action: "spawn_sub_slime", say: "Spawning minion!" },
      { id: makeRuleId(), condition: "enemy_within", value: 8, action: "attack_nearest" },
      { id: makeRuleId(), condition: "owner_far", value: 4, action: "follow_owner" },
    ],
  };
}

export function isEventCondition(cond: ConditionKind): boolean {
  return cond === "on_owner_died" || cond === "on_first_death" || cond === "on_anima_reached" || cond === "on_command";
}

export function graphRequiresBuildModule(graph: BlockGraph): boolean {
  return graph.rules.some((r) => r.action === "harvest_wood" || r.action === "build_wall_home");
}

function escapeLuaString(s: string): string {
  return s.replace(/\\/g, "\\\\").replace(/"/g, '\\"').replace(/\r?\n/g, " ").slice(0, 44);
}

function emitActionLines(rule: BlockRule, indent: string): string[] {
  const lines: string[] = [];
  const sayLine = rule.say?.trim() ? `${indent}act.say("${escapeLuaString(rule.say.trim())}")` : null;

  switch (rule.action) {
    case "flee_home":
      lines.push(`${indent}act.moveTo(home.x, home.y)`);
      if (sayLine) lines.push(sayLine);
      break;

    case "dodge_telegraph":
      lines.push(`${indent}if #tels > 0 then`);
      lines.push(`${indent}  act.move(me.x - tels[1].x, me.y - tels[1].y)`);
      if (sayLine) lines.push(`  ${sayLine}`);
      lines.push(`${indent}end`);
      break;

    case "passive_on":
      lines.push(`${indent}act.setPassive(true)`);
      if (sayLine) lines.push(sayLine);
      break;

    case "passive_off":
      lines.push(`${indent}act.setPassive(false)`);
      if (sayLine) lines.push(sayLine);
      break;

    case "attack_nearest":
      lines.push(`${indent}if #enemies > 0 then`);
      lines.push(`${indent}  local t = enemies[1]`);
      lines.push(`${indent}  if t.dist <= me.attackRange then act.attack(t.id)`);
      lines.push(`${indent}  else act.moveTo(t.x, t.y) end`);
      if (sayLine) lines.push(`  ${sayLine}`);
      lines.push(`${indent}end`);
      break;

    case "kite_nearest":
      lines.push(`${indent}if #enemies > 0 then`);
      lines.push(`${indent}  local t = enemies[1]`);
      lines.push(`${indent}  if me.attackReady and t.dist <= me.attackRange then`);
      lines.push(`${indent}    act.attack(t.id)`);
      lines.push(`${indent}  elseif t.dist < me.attackRange * 0.78 then`);
      lines.push(`${indent}    act.move(me.x - t.x, me.y - t.y)`);
      lines.push(`${indent}  else`);
      lines.push(`${indent}    act.moveTo(t.x, t.y)`);
      lines.push(`${indent}  end`);
      if (sayLine) lines.push(`  ${sayLine}`);
      lines.push(`${indent}end`);
      break;

    case "cast_q_nearest":
      lines.push(`${indent}if #enemies > 0 then`);
      lines.push(`${indent}  act.cast("q", enemies[1].x, enemies[1].y)`);
      if (sayLine) lines.push(`  ${sayLine}`);
      lines.push(`${indent}end`);
      break;

    case "cast_macro_r":
      lines.push(`${indent}if #enemies > 0 then`);
      lines.push(`${indent}  act.castMacro("r", enemies[1].x, enemies[1].y)`);
      if (sayLine) lines.push(`  ${sayLine}`);
      lines.push(`${indent}end`);
      break;

    case "cast_ice_burst":
      lines.push(`${indent}if #enemies > 0 then`);
      lines.push(`${indent}  act.castSkill("empower_next", enemies[1].x, enemies[1].y)`);
      lines.push(`${indent}  act.castSkill("frost_infuse", enemies[1].x, enemies[1].y)`);
      lines.push(`${indent}  act.castSkill("ice_bolt", enemies[1].x, enemies[1].y)`);
      if (sayLine) lines.push(`  ${sayLine}`);
      lines.push(`${indent}end`);
      break;

    case "cast_w_self":
      lines.push(`${indent}act.cast("w", home.x, home.y)`);
      if (sayLine) lines.push(sayLine);
      break;

    case "cast_e_self":
      lines.push(`${indent}act.cast("e", me.x, me.y)`);
      if (sayLine) lines.push(sayLine);
      break;

    case "harvest_wood":
      lines.push(`${indent}if #trees > 0 then`);
      lines.push(`${indent}  local tr = trees[1]`);
      lines.push(`${indent}  if tr.dist <= 1.8 then act.harvest(tr.x, tr.y)`);
      lines.push(`${indent}  else act.moveTo(tr.x + 0.5, tr.y + 0.5) end`);
      if (sayLine) lines.push(`  ${sayLine}`);
      lines.push(`${indent}end`);
      break;

    case "build_wall_home":
      lines.push(`${indent}local wx, wy = math.floor(home.x) + 2, math.floor(home.y)`);
      lines.push(`${indent}local d = math.sqrt((wx + 0.5 - me.x)^2 + (wy + 0.5 - me.y)^2)`);
      lines.push(`${indent}if d <= 2.2 then`);
      lines.push(`${indent}  act.build(wx, wy, 104)`);
      if (sayLine) lines.push(`  ${sayLine}`);
      lines.push(`${indent}else`);
      lines.push(`${indent}  act.moveTo(wx + 0.5, wy + 0.5)`);
      lines.push(`${indent}end`);
      break;

    case "follow_owner":
      lines.push(`${indent}if owner then`);
      lines.push(`${indent}  act.moveTo(owner.x, owner.y)`);
      if (sayLine) lines.push(`  ${sayLine}`);
      lines.push(`${indent}end`);
      break;

    case "spawn_sub_slime":
      lines.push(`${indent}if me.depth < 2 and me.subFollowerCount < 2 then`);
      lines.push(`${indent}  act.spawnFollower("slime", 60)`);
      if (sayLine) lines.push(`  ${sayLine}`);
      lines.push(`${indent}end`);
      break;

    case "spawn_sub_goblin":
      lines.push(`${indent}if me.depth < 2 and me.subFollowerCount < 2 then`);
      lines.push(`${indent}  act.spawnFollower("goblin", 60)`);
      if (sayLine) lines.push(`  ${sayLine}`);
      lines.push(`${indent}end`);
      break;

    case "sacrifice_self":
      if (sayLine) lines.push(sayLine);
      lines.push(`${indent}act.sacrifice()`);
      break;
  }

  return lines;
}

/**
 * Deterministically compiles a visual BlockGraph AST into clean, idiomatic Lua 5.2
 * that runs on the exact same MoonSharp server runtime as hand-written scripts.
 */
export function transpileBlockGraphToLua(graph: BlockGraph): string {
  const tickRules = graph.rules.filter((r) => !isEventCondition(r.condition));
  const eventRules = graph.rules.filter((r) => isEventCondition(r.condition));

  const needsEnemies = tickRules.some(
    (r) =>
      r.condition === "enemy_within" ||
      r.action === "attack_nearest" ||
      r.action === "kite_nearest" ||
      r.action === "cast_q_nearest" ||
      r.action === "cast_macro_r" ||
      r.action === "cast_ice_burst"
  );
  const needsTrees = tickRules.some((r) => r.condition === "tree_within" || r.action === "harvest_wood");
  const needsTels = tickRules.some((r) => r.condition === "telegraph_near" || r.action === "dodge_telegraph");
  const needsOwner = tickRules.some((r) => r.condition === "owner_far" || r.action === "follow_owner");

  const maxEnemyR = Math.min(
    16,
    Math.max(8, ...tickRules.filter((r) => r.condition === "enemy_within").map((r) => Number(r.value) || 8))
  );
  const maxTreeR = Math.min(
    16,
    Math.max(10, ...tickRules.filter((r) => r.condition === "tree_within").map((r) => Number(r.value) || 12))
  );

  const out: string[] = [
    "-- Auto-compiled from Visual Block Graph v1",
    "-- Server executes this exact Lua inside the MoonSharp sandbox.",
    "function on_tick()",
    "  local me = ctx.self()",
    "  local home = ctx.home()",
  ];

  if (needsOwner) out.push("  local owner = ctx.owner()");
  if (needsTels) out.push("  local tels = ctx.scanTelegraphs()");
  if (needsEnemies) out.push(`  local enemies = ctx.scanEntities(${maxEnemyR}, "hostile")`);
  if (needsTrees) out.push(`  local trees = ctx.scanTiles(${maxTreeR}, "wood")`);

  if (tickRules.length === 0) {
    out.push("  -- Add tick blocks to define loop behavior");
  }

  for (let i = 0; i < tickRules.length; i++) {
    const r = tickRules[i];
    const v = Number.isFinite(r.value) ? r.value : 0;
    out.push("");
    out.push(`  -- Rule ${i + 1}: ${r.condition} -> ${r.action}`);

    let condExpr: string | null = null;
    switch (r.condition) {
      case "self_hp_lt":
        condExpr = `(me.hp / me.maxHp) < ${(Math.max(1, Math.min(99, v)) / 100).toFixed(2)}`;
        break;
      case "anima_lt":
        condExpr = `me.anima < ${Math.max(0, v).toFixed(0)}`;
        break;
      case "anima_gt":
        condExpr = `me.anima > ${Math.max(0, v).toFixed(0)}`;
        break;
      case "telegraph_near":
        condExpr = `#tels > 0 and tels[1].dist <= (tels[1].radius + ${Math.max(0.5, v).toFixed(1)})`;
        break;
      case "enemy_within":
        condExpr = `#enemies > 0 and enemies[1].dist <= ${Math.max(1, v).toFixed(1)}`;
        break;
      case "wood_gte":
        condExpr = `me.wood >= ${Math.max(1, Math.floor(v))}`;
        break;
      case "tree_within":
        condExpr = `#trees > 0 and trees[1].dist <= ${Math.max(1, v).toFixed(1)}`;
        break;
      case "owner_far": {
        const d = Math.max(1, v);
        condExpr = `owner ~= nil and ((owner.x - me.x)^2 + (owner.y - me.y)^2) > ${(d * d).toFixed(1)}`;
        break;
      }
      case "always":
        condExpr = null;
        break;
    }

    if (condExpr) {
      out.push(`  if ${condExpr} then`);
      out.push(...emitActionLines(r, "    "));
      if (
        r.action !== "cast_q_nearest" &&
        r.action !== "cast_macro_r" &&
        r.action !== "cast_ice_burst" &&
        r.action !== "passive_on" &&
        r.action !== "passive_off" &&
        r.action !== "spawn_sub_slime" &&
        r.action !== "spawn_sub_goblin"
      ) {
        out.push("    return");
      }
      out.push("  end");
    } else {
      out.push(...emitActionLines(r, "  "));
      out.push("  return");
    }
  }

  out.push("end");

  // Emit Event-Driven Triggers as top-level Lua callbacks!
  const eventGroups: Record<string, { sig: string; rules: BlockRule[] }> = {
    on_owner_died: { sig: "function on_owner_died(deadOwnerId)", rules: [] },
    on_first_death: { sig: "function on_first_death()", rules: [] },
    on_anima_reached: { sig: "function on_anima_reached(anima)", rules: [] },
    on_command: { sig: "function on_command(cmd, x, y)", rules: [] },
  };
  for (const er of eventRules) {
    eventGroups[er.condition]?.rules.push(er);
  }

  for (const key of Object.keys(eventGroups)) {
    const grp = eventGroups[key];
    if (grp.rules.length === 0) continue;
    out.push("");
    out.push(grp.sig);
    out.push("  local me = ctx.self()");
    out.push("  local home = ctx.home()");
    for (const er of grp.rules) {
      out.push(...emitActionLines(er, "  "));
    }
    out.push("end");
  }

  return out.join("\n");
}
