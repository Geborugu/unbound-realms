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
  | "trespasser_near"
  | "on_trade_offer"
  | "on_talk"
  | "shop_within"
  | "gold_gte"
  | "stone_gte"
  | "owner_different_floor"
  | "always";

export type ActionKind =
  | "flee_home"
  | "dodge_telegraph"
  | "passive_on"
  | "passive_off"
  | "attack_nearest"
  | "attack_trespasser"
  | "kite_nearest"
  | "cast_q_nearest"
  | "cast_macro_r"
  | "cast_ice_burst"
  | "cast_w_self"
  | "cast_e_self"
  | "harvest_wood"
  | "dig_rock"
  | "build_wall_home"
  | "run_wood_shop"
  | "accept_wood_trade"
  | "reply_greeting"
  | "buy_wood_from_shop"
  | "deliver_wood_to_owner"
  | "craft_stone_blade"
  | "craft_siege_hammer"
  | "craft_roasted_steak"
  | "craft_blood_vial"
  | "equip_stone_blade"
  | "eat_roasted_steak"
  | "mine_gold_vein"
  | "use_stairs_down"
  | "use_stairs_up"
  | "toggle_nearby_door"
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
  { kind: "trespasser_near", label: "Trespasser in Claim", hasValue: true, defaultValue: 10, unit: "tiles", color: "#ff4d6d" },
  { kind: "on_trade_offer", label: "EVENT: Trade Offer", hasValue: false, defaultValue: 0, unit: "", color: "#f0c674" },
  { kind: "on_talk", label: "EVENT: Someone Talked", hasValue: false, defaultValue: 0, unit: "", color: "#4cc9f0" },
  { kind: "shop_within", label: "NPC Shop within", hasValue: true, defaultValue: 20, unit: "tiles", color: "#f0c674" },
  { kind: "gold_gte", label: "Gold carried >=", hasValue: true, defaultValue: 2, unit: "gold", color: "#f0c674" },
  { kind: "stone_gte", label: "Stone carried >=", hasValue: true, defaultValue: 4, unit: "stone", color: "#8b949e" },
  { kind: "owner_different_floor", label: "Owner on other Floor", hasValue: false, defaultValue: 0, unit: "", color: "#4cc9f0" },
  { kind: "always", label: "Always (Else)", hasValue: false, defaultValue: 0, unit: "", color: "#8b949e" },
];

export const ACTION_CATALOG: ActionMeta[] = [
  { kind: "flee_home", label: "Flee to Home", color: "#ff7b72" },
  { kind: "dodge_telegraph", label: "Dodge Incoming Spell", color: "#ff9e64" },
  { kind: "passive_on", label: "Turn Overdrive Passive ON", color: "#ff5555" },
  { kind: "passive_off", label: "Turn Overdrive Passive OFF", color: "#8b949e" },
  { kind: "attack_nearest", label: "Auto-Attack Nearest Enemy", color: "#f85149" },
  { kind: "attack_trespasser", label: "Warn & Attack Trespasser", color: "#ff4d6d" },
  { kind: "kite_nearest", label: "Orb-Walk / Kite Enemy", color: "#bc8cff" },
  { kind: "cast_q_nearest", label: "Cast [Q] at Nearest Enemy", color: "#f0c674" },
  { kind: "cast_macro_r", label: "Cast [R] Spell Macro at Enemy", color: "#c77dff" },
  { kind: "cast_ice_burst", label: "Combo: Empower+Frost+Ice Bolt", color: "#4cc9f0" },
  { kind: "cast_w_self", label: "Cast [W] Mobility / Utility", color: "#58a6ff" },
  { kind: "cast_e_self", label: "Cast [E] Signature", color: "#79c0ff" },
  { kind: "harvest_wood", label: "Harvest Nearest Tree", requiresBuild: true, color: "#7ee787" },
  { kind: "dig_rock", label: "Dig Underground Rock", requiresBuild: true, color: "#d29922" },
  { kind: "build_wall_home", label: "Build Wood Wall near Home", requiresBuild: true, color: "#d29922" },
  { kind: "run_wood_shop", label: "Run Shop (2 Gold -> 2 Wood)", color: "#f0c674" },
  { kind: "accept_wood_trade", label: "Trade 2 Gold -> Give 2 Wood", color: "#f0c674" },
  { kind: "reply_greeting", label: "Reply with Shop Prices", color: "#4cc9f0" },
  { kind: "buy_wood_from_shop", label: "Buy Wood from Shop (2g)", color: "#f0c674" },
  { kind: "deliver_wood_to_owner", label: "Deliver Wood to Owner", color: "#4cc9f0" },
  { kind: "craft_stone_blade", label: "Craft Stone Blade (3w+4s)", color: "#a5d6ff" },
  { kind: "craft_siege_hammer", label: "Craft Siege Hammer (4w+8s+3g)", color: "#ff9e64" },
  { kind: "craft_roasted_steak", label: "Cook Roasted Steak (2w+2m)", color: "#ff7b72" },
  { kind: "craft_blood_vial", label: "Craft Blood Vial (2m+2g)", color: "#e63946" },
  { kind: "equip_stone_blade", label: "Equip Stone Blade", color: "#79c0ff" },
  { kind: "eat_roasted_steak", label: "Eat Roasted Steak", color: "#ff7b72" },
  { kind: "mine_gold_vein", label: "Mine Nearest Gold Vein", requiresBuild: true, color: "#f0c674" },
  { kind: "use_stairs_down", label: "Use Stairs Down (B1/B2)", color: "#4cc9f0" },
  { kind: "use_stairs_up", label: "Use Stairs Up (Surface)", color: "#f0c674" },
  { kind: "toggle_nearby_door", label: "Toggle Nearby Door / Gate", color: "#7ee787" },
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
  {
    name: "Guard Trespasser",
    category: "Combat",
    rule: { condition: "trespasser_near", value: 10, action: "attack_trespasser", say: "Leave our claim!" },
  },
  {
    name: "Auto-Shop (2g->2w)",
    category: "Sandbox",
    rule: { condition: "always", value: 0, action: "run_wood_shop" },
  },
  {
    name: "Dig Rock",
    category: "Sandbox",
    rule: { condition: "always", value: 0, action: "dig_rock" },
  },
  {
    name: "Craft Stone Blade",
    category: "Sandbox",
    rule: { condition: "wood_gte", value: 3, action: "craft_stone_blade", say: "Forged blade!" },
  },
  {
    name: "Eat Steak (Low HP)",
    category: "Survival",
    rule: { condition: "self_hp_lt", value: 60, action: "eat_roasted_steak", say: "Yum!" },
  },
  {
    name: "Mine Gold Vein",
    category: "Sandbox",
    rule: { condition: "always", value: 0, action: "mine_gold_vein" },
  },
  {
    name: "Use Stairs Down",
    category: "Sandbox",
    rule: { condition: "owner_different_floor", value: 0, action: "use_stairs_down" },
  },
  {
    name: "Toggle Gate/Door",
    category: "Sandbox",
    rule: { condition: "always", value: 0, action: "toggle_nearby_door" },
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

export function createLawGuardGraph(): BlockGraph {
  return {
    version: 1,
    rules: [
      { id: makeRuleId(), condition: "trespasser_near", value: 10, action: "attack_trespasser", say: "Trespasser!" },
      { id: makeRuleId(), condition: "self_hp_lt", value: 25, action: "flee_home", say: "Retreating!" },
      { id: makeRuleId(), condition: "owner_far", value: 5, action: "follow_owner" },
    ],
  };
}

export function createMerchantShopGraph(): BlockGraph {
  return {
    version: 1,
    rules: [
      { id: makeRuleId(), condition: "on_talk", value: 0, action: "reply_greeting", say: "2 Gold for 2 Wood! Ask anytime." },
      { id: makeRuleId(), condition: "on_trade_offer", value: 0, action: "accept_wood_trade", say: "Pleasure!" },
      { id: makeRuleId(), condition: "self_hp_lt", value: 45, action: "flee_home", say: "GUARDS! HELP!" },
      { id: makeRuleId(), condition: "always", value: 0, action: "run_wood_shop" },
    ],
  };
}

export function createCaravanCourierGraph(): BlockGraph {
  return {
    version: 1,
    rules: [
      { id: makeRuleId(), condition: "wood_gte", value: 2, action: "deliver_wood_to_owner", say: "Cargo delivered!" },
      { id: makeRuleId(), condition: "shop_within", value: 24, action: "buy_wood_from_shop", say: "Buying wood!" },
      { id: makeRuleId(), condition: "owner_far", value: 4, action: "follow_owner" },
    ],
  };
}

export function createCrafterShopGraph(): BlockGraph {
  return {
    version: 1,
    rules: [
      { id: makeRuleId(), condition: "on_talk", value: 0, action: "reply_greeting", say: "Fresh Stone Blades! 3 Gold each." },
      { id: makeRuleId(), condition: "self_hp_lt", value: 55, action: "eat_roasted_steak", say: "Healing up!" },
      { id: makeRuleId(), condition: "wood_gte", value: 3, action: "craft_stone_blade", say: "Forged a blade!" },
    ],
  };
}

export function createDeepMinerGraph(): BlockGraph {
  return {
    version: 1,
    rules: [
      { id: makeRuleId(), condition: "self_hp_lt", value: 45, action: "use_stairs_up", say: "Retreating up!" },
      { id: makeRuleId(), condition: "gold_gte", value: 6, action: "use_stairs_up", say: "Hauling gold!" },
      { id: makeRuleId(), condition: "always", value: 0, action: "mine_gold_vein" },
    ],
  };
}

export function isEventCondition(cond: ConditionKind): boolean {
  return (
    cond === "on_owner_died" ||
    cond === "on_first_death" ||
    cond === "on_anima_reached" ||
    cond === "on_command" ||
    cond === "on_trade_offer" ||
    cond === "on_talk"
  );
}

export function graphRequiresBuildModule(graph: BlockGraph): boolean {
  return graph.rules.some(
    (r) =>
      r.action === "harvest_wood" ||
      r.action === "build_wall_home" ||
      r.action === "dig_rock" ||
      r.action === "mine_gold_vein"
  );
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

    case "attack_trespasser":
      lines.push(`${indent}for i = 1, #enemies do`);
      lines.push(`${indent}  local t = enemies[i]`);
      lines.push(`${indent}  if ctx.isTrespasser(t.id) then`);
      if (sayLine) lines.push(`    ${sayLine}`);
      lines.push(`${indent}    if t.dist <= me.attackRange then act.attack(t.id)`);
      lines.push(`${indent}    else act.moveTo(t.x, t.y) end`);
      lines.push(`${indent}    return`);
      lines.push(`${indent}  end`);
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

    case "dig_rock":
      lines.push(`${indent}local rocks = ctx.scanTiles(10, "diggable")`);
      lines.push(`${indent}if #rocks > 0 then`);
      lines.push(`${indent}  local rk = rocks[1]`);
      lines.push(`${indent}  if rk.dist <= 2.2 then act.dig(rk.x, rk.y)`);
      lines.push(`${indent}  else act.moveTo(rk.x + 0.5, rk.y + 0.5) end`);
      if (sayLine) lines.push(`  ${sayLine}`);
      lines.push(`${indent}end`);
      break;

    case "run_wood_shop":
      lines.push(`${indent}act.setShop("gold", 2, "wood", 2)`);
      if (sayLine) lines.push(sayLine);
      break;

    case "accept_wood_trade":
      lines.push(`${indent}if item == "gold" and qty >= 2 then`);
      lines.push(`${indent}  act.tradeAccept("wood", 2)`);
      if (sayLine) lines.push(`  ${sayLine}`);
      lines.push(`${indent}end`);
      break;

    case "reply_greeting":
      lines.push(`${indent}act.say("${escapeLuaString(rule.say?.trim() || "2 Gold for 2 Wood!")}")`);
      break;

    case "buy_wood_from_shop":
      lines.push(`${indent}if #shops > 0 and me.gold >= 2 then`);
      lines.push(`${indent}  local sh = shops[1]`);
      lines.push(`${indent}  if sh.dist <= 4.5 then act.offerTrade(sh.id, "gold", 2)`);
      lines.push(`${indent}  else act.moveTo(sh.x, sh.y) end`);
      if (sayLine) lines.push(`  ${sayLine}`);
      lines.push(`${indent}end`);
      break;

    case "deliver_wood_to_owner":
      lines.push(`${indent}if owner then`);
      lines.push(`${indent}  local od = math.sqrt((owner.x - me.x)^2 + (owner.y - me.y)^2)`);
      lines.push(`${indent}  if od <= 4.5 then act.transferItem(owner.id, "wood", me.wood)`);
      lines.push(`${indent}  else act.moveTo(owner.x, owner.y) end`);
      if (sayLine) lines.push(`  ${sayLine}`);
      lines.push(`${indent}end`);
      break;

    case "craft_stone_blade":
      lines.push(`${indent}if me.wood >= 3 and me.stone >= 4 then`);
      lines.push(`${indent}  act.craft("stone_blade")`);
      lines.push(`${indent}  act.setShop("gold", 3, "stone_blade", 1)`);
      if (sayLine) lines.push(`  ${sayLine}`);
      lines.push(`${indent}end`);
      break;

    case "craft_siege_hammer":
      lines.push(`${indent}if me.wood >= 4 and me.stone >= 8 and me.gold >= 3 then`);
      lines.push(`${indent}  act.craft("siege_hammer")`);
      if (sayLine) lines.push(`  ${sayLine}`);
      lines.push(`${indent}end`);
      break;

    case "craft_roasted_steak":
      lines.push(`${indent}if me.wood >= 2 and ctx.inventoryCount("meat") >= 2 then`);
      lines.push(`${indent}  act.craft("roasted_steak")`);
      if (sayLine) lines.push(`  ${sayLine}`);
      lines.push(`${indent}end`);
      break;

    case "craft_blood_vial":
      lines.push(`${indent}if ctx.inventoryCount("meat") >= 2 and me.gold >= 2 then`);
      lines.push(`${indent}  act.craft("blood_vial")`);
      if (sayLine) lines.push(`  ${sayLine}`);
      lines.push(`${indent}end`);
      break;

    case "equip_stone_blade":
      lines.push(`${indent}if me.weapon == "" and ctx.inventoryCount("stone_blade") >= 1 then`);
      lines.push(`${indent}  act.equip("stone_blade")`);
      if (sayLine) lines.push(`  ${sayLine}`);
      lines.push(`${indent}end`);
      break;

    case "eat_roasted_steak":
      lines.push(`${indent}if ctx.inventoryCount("roasted_steak") >= 1 then`);
      lines.push(`${indent}  act.useItem("roasted_steak")`);
      if (sayLine) lines.push(`  ${sayLine}`);
      lines.push(`${indent}end`);
      break;

    case "mine_gold_vein":
      lines.push(`${indent}local veins = ctx.scanTiles(12, "gold")`);
      lines.push(`${indent}if #veins > 0 then`);
      lines.push(`${indent}  if veins[1].dist <= 2.2 then act.dig(veins[1].x, veins[1].y)`);
      lines.push(`${indent}  else act.moveTo(veins[1].x + 0.5, veins[1].y + 0.5) end`);
      if (sayLine) lines.push(`  ${sayLine}`);
      lines.push(`${indent}end`);
      break;

    case "use_stairs_down":
      lines.push(`${indent}local sd = ctx.scanTiles(12, "stairs_down")`);
      lines.push(`${indent}if #sd > 0 then`);
      lines.push(`${indent}  if sd[1].dist <= 1.8 then act.useStairs(sd[1].x, sd[1].y)`);
      lines.push(`${indent}  else act.moveTo(sd[1].x + 0.5, sd[1].y + 0.5) end`);
      if (sayLine) lines.push(`  ${sayLine}`);
      lines.push(`${indent}end`);
      break;

    case "use_stairs_up":
      lines.push(`${indent}local su = ctx.scanTiles(12, "stairs_up")`);
      lines.push(`${indent}if #su > 0 then`);
      lines.push(`${indent}  if su[1].dist <= 1.8 then act.useStairs(su[1].x, su[1].y)`);
      lines.push(`${indent}  else act.moveTo(su[1].x + 0.5, su[1].y + 0.5) end`);
      if (sayLine) lines.push(`  ${sayLine}`);
      lines.push(`${indent}end`);
      break;

    case "toggle_nearby_door":
      lines.push(`${indent}act.toggleDoor()`);
      if (sayLine) lines.push(sayLine);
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
      r.condition === "trespasser_near" ||
      r.action === "attack_nearest" ||
      r.action === "attack_trespasser" ||
      r.action === "kite_nearest" ||
      r.action === "cast_q_nearest" ||
      r.action === "cast_macro_r" ||
      r.action === "cast_ice_burst"
  );
  const needsTrees = tickRules.some((r) => r.condition === "tree_within" || r.action === "harvest_wood");
  const needsTels = tickRules.some((r) => r.condition === "telegraph_near" || r.action === "dodge_telegraph");
  const needsShops = tickRules.some((r) => r.condition === "shop_within" || r.action === "buy_wood_from_shop");
  const needsOwner = tickRules.some((r) => r.condition === "owner_far" || r.condition === "owner_different_floor" || r.action === "follow_owner" || r.action === "deliver_wood_to_owner");

  const maxEnemyR = Math.min(
    16,
    Math.max(8, ...tickRules.filter((r) => r.condition === "enemy_within").map((r) => Number(r.value) || 8))
  );
  const maxShopR = Math.min(
    64,
    Math.max(20, ...tickRules.filter((r) => r.condition === "shop_within").map((r) => Number(r.value) || 24))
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
  if (needsShops) out.push(`  local shops = ctx.scanShops(${maxShopR})`);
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
      case "trespasser_near":
        condExpr = `#enemies > 0`;
        break;
      case "wood_gte":
        condExpr = `me.wood >= ${Math.max(1, Math.floor(v))}`;
        break;
      case "gold_gte":
        condExpr = `me.gold >= ${Math.max(1, Math.floor(v))}`;
        break;
      case "stone_gte":
        condExpr = `me.stone >= ${Math.max(1, Math.floor(v))}`;
        break;
      case "owner_different_floor":
        condExpr = `owner ~= nil and owner.floor ~= me.floor`;
        break;
      case "shop_within":
        condExpr = `#shops > 0 and shops[1].dist <= ${Math.max(2, v).toFixed(1)}`;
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
    on_trade_offer: { sig: "function on_trade_offer(buyerId, item, qty, relation)", rules: [] },
    on_talk: { sig: "function on_talk(speakerId, msg, relation)", rules: [] },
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
