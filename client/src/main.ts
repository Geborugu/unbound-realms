import { SoundEngine } from "./audio/SoundEngine";
import { isEntityOwnedBy, isFollowerOwnedBy, SocketClient } from "./net/SocketClient";
import { MarqueeRect, PixelRenderer } from "./render2d/PixelRenderer";
import { BlockEditor } from "./ui/BlockEditor";

const canvas = document.getElementById("game-canvas") as HTMLCanvasElement;
const minimapCanvas = document.getElementById("minimap-canvas") as HTMLCanvasElement;
const hudAnima = document.getElementById("hud-anima")!;
const hudAnimaBar = document.getElementById("hud-anima-bar");
const hudAnimaFill = document.getElementById("hud-anima-fill");
const hudHpFill = document.getElementById("hud-hp-fill");
const hudHpText = document.getElementById("hud-hp-text");
const hudMpFill = document.getElementById("hud-mp-fill");
const hudMpText = document.getElementById("hud-mp-text");
const hudResources = document.getElementById("hud-resources")!;
const hudFloor = document.getElementById("hud-floor")!;
const btnFloorUp = document.getElementById("btn-floor-up")!;
const btnFloorDown = document.getElementById("btn-floor-down")!;
const hudForm = document.getElementById("hud-form")!;
const buildPaletteEl = document.getElementById("build-palette")!;
const shopModalEl = document.getElementById("shop-modal")!;
const shopModalTitle = document.getElementById("shop-modal-title")!;
const shopDialogueReply = document.getElementById("shop-dialogue-reply")!;
const shopModalBody = document.getElementById("shop-modal-body")!;
const btnCloseShop = document.getElementById("btn-close-shop")!;
const btnShopBuy = document.getElementById("btn-shop-buy")!;
const barterQtyInput = document.getElementById("barter-qty") as HTMLInputElement;
const barterItemSelect = document.getElementById("barter-item") as HTMLSelectElement;
const btnBarterSend = document.getElementById("btn-barter-send")!;
const shopOwnerControls = document.getElementById("shop-owner-controls")!;
const btnShopStockGold = document.getElementById("btn-shop-stock-gold")!;
const btnShopStockWood = document.getElementById("btn-shop-stock-wood")!;
const btnShopStockStone = document.getElementById("btn-shop-stock-stone")!;
const btnShopTakeGold = document.getElementById("btn-shop-take-gold")!;
const btnShopTakeWood = document.getElementById("btn-shop-take-wood")!;
const ownerStockItemSelect = document.getElementById("owner-stock-item") as HTMLSelectElement;
const btnOwnerStockOne = document.getElementById("btn-owner-stock-one")!;
const btnOwnerTakeOne = document.getElementById("btn-owner-take-one")!;
const craftDrawer = document.getElementById("craft-drawer")!;
const craftBuffBanner = document.getElementById("craft-buff-banner")!;
const gearWeaponLabel = document.getElementById("gear-weapon-label")!;
const gearArmorLabel = document.getElementById("gear-armor-label")!;
const btnUnequipWeapon = document.getElementById("btn-unequip-weapon")!;
const btnUnequipArmor = document.getElementById("btn-unequip-armor")!;
const craftInvList = document.getElementById("craft-inv-list")!;
const craftRecipeList = document.getElementById("craft-recipe-list")!;
const hudBw = document.getElementById("hud-bw")!;
const hudStats = document.getElementById("hud-stats")!;
const btnToggleConsole = document.getElementById("btn-toggle-console")!;
const btnToggleMute = document.getElementById("btn-toggle-mute")!;
const debugConsoleEl = document.getElementById("debug-console")!;
const debugLogEl = document.getElementById("debug-log")!;
const debugInputEl = document.getElementById("debug-input") as HTMLInputElement;
const btnDebugRun = document.getElementById("btn-debug-run")!;
const btnDebugClear = document.getElementById("btn-debug-clear")!;
const btnDebugClose = document.getElementById("btn-debug-close")!;
const hudNameInput = document.getElementById("hud-name-input") as HTMLInputElement;
const btnReconnect = document.getElementById("btn-reconnect")!;
const btnNewAcct = document.getElementById("btn-new-acct")!;
const btnCamLock = document.getElementById("btn-cam-lock")!;
const btnEdgeScroll = document.getElementById("btn-edge-scroll")!;
const mobRowsEl = document.getElementById("mob-rows")!;
const intelListEl = document.getElementById("intel-list")!;
const toastRoot = document.getElementById("toast")!;
const abilityBarEl = document.getElementById("ability-bar")!;
const targetFrameEl = document.getElementById("target-frame")!;
const targetTitleEl = document.getElementById("target-title")!;
const targetHpFillEl = document.getElementById("target-hp-fill")!;
const targetMetaEl = document.getElementById("target-meta")!;

// Follower IDE Drawer Elements
const luaDrawer = document.getElementById("lua-drawer")!;
const btnCloseLua = document.getElementById("btn-close-lua")!;
const btnSummonSlime = document.getElementById("btn-summon-slime")!;
const btnSummonGoblin = document.getElementById("btn-summon-goblin")!;
const btnSummonVamp = document.getElementById("btn-summon-vamp")!;
const btnSummonSkel = document.getElementById("btn-summon-skel")!;
const btnDismissFollower = document.getElementById("btn-dismiss-follower")!;
const evoDrawer = document.getElementById("evo-drawer")!;
const evoStatusBanner = document.getElementById("evo-status-banner")!;
const evoSkillsList = document.getElementById("evo-skills-list")!;
const evoTreeList = document.getElementById("evo-tree-list")!;
const btnCopySkill = document.getElementById("btn-copy-skill") as HTMLButtonElement;
const modQueuedPill = document.getElementById("mod-queued-pill")!;
const ktabSkills = document.getElementById("ktab-skills")!;
const ktabMacros = document.getElementById("ktab-macros")!;
const ktabTree = document.getElementById("ktab-tree")!;
const kpaneSkills = document.getElementById("kpane-skills")!;
const kpaneMacros = document.getElementById("kpane-macros")!;
const kpaneTree = document.getElementById("kpane-tree")!;
const macroSlotSelect = document.getElementById("macro-slot-select") as HTMLSelectElement;
const macroNameInput = document.getElementById("macro-name-input") as HTMLInputElement;
const macroChainPreview = document.getElementById("macro-chain-preview")!;
const macroCostPreview = document.getElementById("macro-cost-preview")!;
const macroPickerList = document.getElementById("macro-picker-list")!;
const btnSaveMacro = document.getElementById("btn-save-macro")!;
const btnClearMacro = document.getElementById("btn-clear-macro")!;
const followerSelect = document.getElementById("follower-select") as HTMLSelectElement;
const tierSelect = document.getElementById("tier-select") as HTMLSelectElement;
const chkBuild = document.getElementById("chk-build") as HTMLInputElement;
const chkPath = document.getElementById("chk-path") as HTMLInputElement;
const luaCodeEl = document.getElementById("lua-code") as HTMLTextAreaElement;
const btnUploadLua = document.getElementById("btn-upload-lua")!;
const luaTelemetryEl = document.getElementById("lua-telemetry")!;
const drawerBwLabel = document.getElementById("drawer-bw-label")!;
const drawerBwFill = document.getElementById("drawer-bw-fill")!;
const tabBlocks = document.getElementById("tab-blocks")!;
const tabLua = document.getElementById("tab-lua")!;
const paneBlocks = document.getElementById("pane-blocks")!;
const paneLua = document.getElementById("pane-lua")!;

const PRESET_DEFAULT = `-- Harvester & Base Defender (Anima-Aware)
function on_tick()
  local me = ctx.self()
  local home = ctx.home()
  if me.anima < 35 then act.setPassive(false) end
  if (me.hp / me.maxHp) < 0.35 then
    act.moveTo(home.x, home.y)
    act.say("Retreating!")
    return
  end
  local enemies = ctx.scanEntities(9, "hostile")
  if #enemies > 0 then
    if me.anima > 45 then act.setPassive(true) end
    if enemies[1].dist <= me.attackRange then act.attack(enemies[1].id)
    else act.moveTo(enemies[1].x, enemies[1].y) end
    return
  else
    act.setPassive(false)
  end
  if me.wood >= 2 then
    local wx, wy = math.floor(home.x) + 2, math.floor(home.y)
    local d = math.sqrt((wx + 0.5 - me.x)^2 + (wy + 0.5 - me.y)^2)
    if d <= 2.2 then act.build(wx, wy, 104); act.say("Wall built!")
    else act.moveTo(wx + 0.5, wy + 0.5) end
    return
  end
  local trees = ctx.scanTiles(12, "wood")
  if #trees > 0 then
    if trees[1].dist <= 1.8 then act.harvest(trees[1].x, trees[1].y)
    else act.moveTo(trees[1].x + 0.5, trees[1].y + 0.5) end
  end
end`;

const PRESET_KITER = `-- Anima-Smart Orb-Walk Kiter + Spell Dodger
function on_tick()
  local me = ctx.self()
  local tels = ctx.scanTelegraphs()
  if #tels > 0 and tels[1].dist < (tels[1].radius + 1.2) then
    act.move(me.x - tels[1].x, me.y - tels[1].y)
    act.say("Dodging!")
    return
  end
  local enemies = ctx.scanEntities(10, "hostile")
  if #enemies > 0 then
    act.setPassive(me.anima > 40)
    local e = enemies[1]
    if e.dist <= 6.5 and me.anima >= 20 then act.cast("q", e.x, e.y) end
    if me.attackReady and e.dist <= me.attackRange then act.attack(e.id)
    elseif e.dist < me.attackRange * 0.75 then act.move(me.x - e.x, me.y - e.y)
    else act.moveTo(e.x, e.y) end
    return
  end
  act.setPassive(false)
end`;

const PRESET_EMPIRE = `-- Empire Lieutenant: Spawns Depth-2 Sub-Followers & Reacts to Owner Death!
function on_tick()
  local me = ctx.self()
  if me.depth < 2 and me.anima >= 140 and me.subFollowerCount < 2 then
    act.spawnFollower("slime", 60)
    act.say("Spawning minion!")
    return
  end
  local enemies = ctx.scanEntities(9, "hostile")
  if #enemies > 0 then
    if enemies[1].dist <= me.attackRange then act.attack(enemies[1].id)
    else act.moveTo(enemies[1].x, enemies[1].y) end
    return
  end
  local owner = ctx.owner()
  if owner then act.moveTo(owner.x, owner.y) end
end

function on_owner_died(deadOwnerId)
  act.say("Master fell - no trace!")
  act.sacrifice()
end

function on_first_death()
  act.setPassive(false)
  act.say("1st death - saving Anima!")
end`;

const PRESET_GUARD = `-- Player-Law Guard: Attacks non-allies trespassing inside your Claim Totem!
function on_tick()
  local me = ctx.self()
  local home = ctx.home()
  local enemies = ctx.scanEntities(12, "hostile")
  for i = 1, #enemies do
    local e = enemies[i]
    if ctx.isTrespasser(e.id) then
      act.say("Leave our claim!")
      if e.dist <= me.attackRange then act.attack(e.id)
      else act.moveTo(e.x, e.y) end
      return
    end
  end
  local dx, dy = home.x - me.x, home.y - me.y
  if (dx * dx + dy * dy) > 4 then act.moveTo(home.x, home.y) end
end`;

const PRESET_MERCHANT = `-- Physical NPC Shopkeeper: Talks, charges outsiders more than allies & panics if attacked!
function on_tick()
  local me = ctx.self()
  local home = ctx.home()
  act.setShop("gold", 2, "wood", 2)
  if (me.hp / me.maxHp) < 0.45 then
    act.say("GUARDS! HELP!")
    act.moveTo(home.x, home.y)
  end
end

function on_talk(speakerId, msg, relation)
  if relation == "ally" then
    act.say("Friend price: 1 Gold -> 2 Wood!")
  else
    act.say("Welcome! 2 Gold -> 2 Wood. Stock: " .. ctx.self().wood)
  end
end

function on_trade_offer(buyerId, item, qty, relation)
  local price = (relation == "ally") and 1 or 2
  if item == "gold" and qty >= price then
    act.tradeAccept("wood", 2)
    act.say("Pleasure doing business!")
  end
end`;

const PRESET_COURIER = `-- Autonomous Caravan Courier: Travels to NPC shops, buys wood & delivers home!
function on_tick()
  local me = ctx.self()
  local owner = ctx.owner()
  -- 1. Deliver purchased wood back to owner
  if me.wood >= 2 and owner then
    local od = math.sqrt((owner.x - me.x)^2 + (owner.y - me.y)^2)
    if od <= 4.5 then
      act.transferItem(owner.id, "wood", me.wood)
      act.say("Cargo delivered!")
    else
      act.moveTo(owner.x, owner.y)
    end
    return
  end
  -- 2. Find an NPC shopkeeper & buy wood with gold
  if me.gold >= 2 then
    local shops = ctx.scanShops(48)
    for i = 1, #shops do
      local sh = shops[i]
      if sh.relation ~= "ally" and sh.sellItem == "wood" and sh.stock >= 2 then
        if sh.dist <= 4.5 then
          act.offerTrade(sh.id, "gold", 2)
        else
          act.moveTo(sh.x, sh.y)
        end
        return
      end
    end
  end
  -- 3. Otherwise wait by owner
  if owner then act.moveTo(owner.x, owner.y) end
end`;

const PRESET_CRAFTER = `-- Crafter Shopkeeper: Forges Stone Blades & sells them for 3 Gold each!
function on_tick()
  local me = ctx.self()
  if me.wood >= 3 and me.stone >= 4 then
    act.craft("stone_blade")
  end
  act.setShop("gold", 3, "stone_blade", 1)
  if (me.hp / me.maxHp) < 0.55 and ctx.inventoryCount("roasted_steak") >= 1 then
    act.useItem("roasted_steak")
  end
end

function on_talk(speakerId, msg, relation)
  local stock = ctx.inventoryCount("stone_blade")
  act.say("Fresh Stone Blades! 3 Gold each. Stock: " .. stock)
end

function on_trade_offer(buyerId, item, qty, relation)
  if item == "gold" and qty >= 3 then
    act.tradeAccept("stone_blade", 1)
    act.say("Good blade for a harsh realm!")
  end
end`;

const PRESET_MINER = `-- Deep Miner: Descends stairs to B1/B2, mines Gold Veins & delivers ore to Owner!
function on_tick()
  local me = ctx.self()
  local owner = ctx.owner()
  -- Haul gold back up to surface when carrying 6+ gold
  if me.gold >= 6 then
    if me.floor < 0 then
      local su = ctx.scanTiles(14, "stairs_up")
      if #su > 0 then
        if su[1].dist <= 1.8 then act.useStairs(su[1].x, su[1].y)
        else act.moveTo(su[1].x + 0.5, su[1].y + 0.5) end
        return
      end
    elseif owner and owner.floor == me.floor then
      local d = math.sqrt((owner.x - me.x)^2 + (owner.y - me.y)^2)
      if d <= 4.5 then act.transferItem(owner.id, "gold", me.gold); act.say("Ore delivered!")
      else act.moveTo(owner.x, owner.y) end
      return
    end
  end
  -- Descend into dungeon if on surface
  if me.floor == 0 then
    local sd = ctx.scanTiles(16, "stairs_down")
    if #sd > 0 then
      if sd[1].dist <= 1.8 then act.useStairs(sd[1].x, sd[1].y)
      else act.moveTo(sd[1].x + 0.5, sd[1].y + 0.5) end
      return
    end
  end
  -- Mine nearest gold vein underground
  local veins = ctx.scanTiles(14, "gold")
  if #veins > 0 then
    if veins[1].dist <= 2.2 then act.dig(veins[1].x, veins[1].y)
    else act.moveTo(veins[1].x + 0.5, veins[1].y + 0.5) end
    return
  end
end`;

const PRESET_CRASH = `-- Sandbox Watchdog Test: Infinite Loop!
function on_tick()
  local n = 0
  while true do n = n + 1 end
end`;

function showToast(message: string): void {
  const el = document.createElement("div");
  el.className = "toast-item";
  el.textContent = message;
  toastRoot.appendChild(el);
  while (toastRoot.children.length > 5) {
    toastRoot.firstChild?.remove();
  }
  window.setTimeout(() => el.remove(), 3600);
}

function makeAccountKey(): string {
  return "acct_" + Math.random().toString(36).slice(2, 10) + Date.now().toString(36).slice(-4);
}

let accountKey = localStorage.getItem("unbound_account_key") || "";
if (!accountKey) {
  accountKey = makeAccountKey();
  localStorage.setItem("unbound_account_key", accountKey);
}
let playerName = localStorage.getItem("unbound_player_name") || `Wanderer-${accountKey.slice(-4)}`;
hudNameInput.value = playerName;

const sound = new SoundEngine();
btnToggleMute.textContent = sound.isMuted() ? "SFX: OFF [M]" : "SFX: ON [M]";

const renderer = new PixelRenderer(canvas);
const client = new SocketClient("ws://localhost:5050/ws", showToast);
client.setIdentity(accountKey, playerName);
client.onWorldEvent = (ev) => sound.handleWorldEvent(ev);
client.onDebugResponse = (res) => {
  for (const line of res.lines) {
    appendDebugLine(line, res.ok ? "dbg-ok" : "dbg-err");
  }
};
client.onDialogue = (d) => {
  activeShopMerchantId = d.merchantId;
  shopDialogueReply.textContent = `"${d.reply}"`;
  renderShopModal();
  shopModalEl.style.display = "flex";
};
client.connect();

btnReconnect.addEventListener("click", () => {
  playerName = hudNameInput.value.trim() || `Wanderer-${accountKey.slice(-4)}`;
  hudNameInput.value = playerName;
  localStorage.setItem("unbound_player_name", playerName);
  client.setIdentity(accountKey, playerName);
  client.reconnect();
});

btnNewAcct.addEventListener("click", () => {
  accountKey = makeAccountKey();
  const typed = hudNameInput.value.trim();
  playerName = !typed || typed.startsWith("Wanderer-") ? `Wanderer-${accountKey.slice(-4)}` : typed;
  hudNameInput.value = playerName;
  localStorage.setItem("unbound_account_key", accountKey);
  localStorage.setItem("unbound_player_name", playerName);
  client.setIdentity(accountKey, playerName);
  client.reconnect();
  showToast("Started fresh persistent account!");
});

const keys = new Set<string>();
const mouseScreen = { x: window.innerWidth / 2, y: window.innerHeight / 2 };

// RTS Camera State (Unlocked LoL/RTS camera by default!)
let cameraLocked = false;
let edgeScrollEnabled = false;
let spaceHeld = false;
let middlePanning = false;
let lastPanX = 0;
let lastPanY = 0;
let minimapDragging = false;

// RTS Selection & Control Groups (1..4)
const selectedUnitIds = new Set<number>();
const controlGroups: Map<string, number[]> = new Map();
let lastGroupKey = "";
let lastGroupTime = 0;
let inspectedEntityId: number | null = null;
let hoveredEntityId: number | null = null;

// Marquee box-select state
let leftDragging = false;
let marquee: MarqueeRect | null = null;

// Right-click mode
type RightClickMode = "none" | "attack_entity" | "move_ground";
let rightClickMode: RightClickMode = "none";
let rightDownAtMs = 0;
let rightDownX = 0;
let rightDownY = 0;

let buildMode = false;
let buildType = "wood_wall";
let activeShopMerchantId: number | null = null;
let attackMoveMode = false;
let loadedFollowerId: number | null = null;

function formatFloorLabel(floor: number): string {
  if (floor === 0) return "Surface (0)";
  if (floor > 0) return `${floor + 1}F (+${floor})`;
  return `B${-floor} (${floor})`;
}

function shiftViewedFloor(delta: number): void {
  const next = Math.max(-2, Math.min(2, client.state.viewedFloor + delta));
  if (next !== client.state.viewedFloor) {
    client.state.viewedFloor = next;
    showToast(`Viewing Floor: ${formatFloorLabel(next)}`);
  }
}

function openNearestShop(): void {
  const self = client.state.selfId !== null ? client.state.entities.get(client.state.selfId) : undefined;
  if (!self) return;
  const inspected = inspectedEntityId ? client.state.entities.get(inspectedEntityId) : undefined;
  let targetId: number | null = null;
  if (inspected && inspected.id !== self.id && inspected.floor === self.floor) {
    const dSq = (inspected.renderX - self.renderX) ** 2 + (inspected.renderY - self.renderY) ** 2;
    if (dSq <= 5.8 * 5.8) targetId = inspected.id;
  }
  if (!targetId) {
    let bestDSq = 5.8 * 5.8;
    for (const ent of client.state.entities.values()) {
      if (ent.id === self.id || ent.floor !== self.floor || ent.ownerId === null) continue;
      const dSq = (ent.renderX - self.renderX) ** 2 + (ent.renderY - self.renderY) ** 2;
      if (dSq < bestDSq) {
        bestDSq = dSq;
        targetId = ent.id;
      }
    }
  }
  if (!targetId) {
    showToast("Walk close to an NPC follower and press [H] or [N] to talk!");
    return;
  }
  client.sendTradeAction({ action: "talk", targetId, msg: "Hello" });
}

function renderShopModal(): void {
  if (!activeShopMerchantId) return;
  const ent = client.state.entities.get(activeShopMerchantId);
  const dlg = client.state.activeDialogue?.merchantId === activeShopMerchantId ? client.state.activeDialogue : null;
  const shop = client.state.shops.find((s) => s.merchantId === activeShopMerchantId) ?? dlg?.shop;

  shopModalTitle.textContent = `${dlg?.name ?? ent?.name ?? "NPC"} — Talk & Barter`;
  if (dlg) shopDialogueReply.textContent = `"${dlg.reply}"`;

  if (shop) {
    shopModalBody.innerHTML =
      `Listed: <b style="color:#f0c674">${shop.buyQty} ${shop.buyItem}</b> -&gt; <b style="color:#7ee787">${shop.sellQty} ${shop.sellItem}</b> | Stock: <b>${shop.stock}</b>`;
    btnShopBuy.style.display = "inline-block";
  } else {
    shopModalBody.textContent = "No listed offer — send a direct barter offer below!";
    btnShopBuy.style.display = "none";
  }
  const isOwner = dlg?.isOwner || (ent !== undefined && isFollowerOwnedBy(ent, client.state.selfId));
  shopOwnerControls.style.display = isOwner ? "block" : "none";
  syncItemDropdowns();
}

let lastCatalogDropdownSig = "";
function syncItemDropdowns(): void {
  const catalog = client.state.itemCatalog;
  if (catalog.length === 0) return;
  const sig = catalog.map((c) => c.id).join(",");
  if (sig === lastCatalogDropdownSig) return;
  lastCatalogDropdownSig = sig;
  const opts = catalog.map((c) => `<option value="${c.id}">${c.name}</option>`).join("");
  barterItemSelect.innerHTML = opts;
  ownerStockItemSelect.innerHTML = opts;
}

function isTypingInUi(): boolean {
  const tag = document.activeElement?.tagName;
  return tag === "TEXTAREA" || tag === "INPUT" || tag === "SELECT";
}

function getSelectedOwnedFollowers(): number[] {
  const ids: number[] = [];
  for (const id of selectedUnitIds) {
    const ent = client.state.entities.get(id);
    if (ent && isFollowerOwnedBy(ent, client.state.selfId)) {
      ids.push(id);
    }
  }
  return ids;
}

function isHeroSelected(): boolean {
  if (client.state.selfId === null) return false;
  if (selectedUnitIds.size === 0) return true; // Default to Hero if nothing explicitly selected
  return selectedUnitIds.has(client.state.selfId);
}

function currentAimYaw(): number {
  const self =
    client.state.selfId !== null ? client.state.entities.get(client.state.selfId) : undefined;
  const worldMouse = renderer.screenToWorld(mouseScreen.x, mouseScreen.y);
  return self ? Math.atan2(worldMouse.y - self.renderY, worldMouse.x - self.renderX) : 0;
}

function sendImmediateAction(
  act: string,
  extra?: { arg?: string; tx?: number; ty?: number; wx?: number; wy?: number }
): void {
  client.sendInput({
    dx: 0,
    dy: 0,
    dz: 0,
    yaw: currentAimYaw(),
    act,
    arg: extra?.arg,
    tx: extra?.tx,
    ty: extra?.ty,
    wx: extra?.wx,
    wy: extra?.wy,
  });
}

function setIdeTab(mode: "blocks" | "lua"): void {
  const isBlocks = mode === "blocks";
  tabBlocks.classList.toggle("active", isBlocks);
  tabLua.classList.toggle("active", !isBlocks);
  paneBlocks.style.display = isBlocks ? "flex" : "none";
  paneLua.style.display = isBlocks ? "none" : "flex";
}

tabBlocks.addEventListener("click", () => setIdeTab("blocks"));
tabLua.addEventListener("click", () => setIdeTab("lua"));

const blockEditor = new BlockEditor(paneBlocks, {
  onUploadBlocks: (lua, blockGraphJson, requiresBuild) => {
    const id = Number(followerSelect.value);
    if (!id) {
      showToast("Bind a follower first [B]!");
      return;
    }
    if (requiresBuild && !chkBuild.checked) chkBuild.checked = true;
    luaCodeEl.value = lua;
    client.uploadScript({
      followerId: id,
      lua,
      blocks: blockGraphJson,
      tier: Number(tierSelect.value),
      pathfinding: chkPath.checked,
      build: chkBuild.checked,
    });
  },
  onEjectToLua: (lua) => {
    luaCodeEl.value = lua;
    setIdeTab("lua");
    showToast("Ejected Visual Blocks to editable Lua code!");
  },
});

btnCamLock.addEventListener("click", () => {
  cameraLocked = !cameraLocked;
  btnCamLock.classList.toggle("toggle-on", cameraLocked);
});
btnEdgeScroll.addEventListener("click", () => {
  edgeScrollEnabled = !edgeScrollEnabled;
  btnEdgeScroll.classList.toggle("toggle-on", edgeScrollEnabled);
});
let activeSkillCategory = "ALL";
let macroDraftSteps: string[] = ["empower_next", "frost_infuse", "ice_bolt"];

function setKTab(tab: "skills" | "macros" | "tree"): void {
  ktabSkills.classList.toggle("active", tab === "skills");
  ktabMacros.classList.toggle("active", tab === "macros");
  ktabTree.classList.toggle("active", tab === "tree");
  kpaneSkills.style.display = tab === "skills" ? "flex" : "none";
  kpaneMacros.style.display = tab === "macros" ? "flex" : "none";
  kpaneTree.style.display = tab === "tree" ? "flex" : "none";
  if (tab === "macros") renderMacroComposer();
}

ktabSkills.addEventListener("click", () => setKTab("skills"));
ktabMacros.addEventListener("click", () => setKTab("macros"));
ktabTree.addEventListener("click", () => setKTab("tree"));

document.querySelectorAll<HTMLButtonElement>("#skill-cat-filters .cat-chip").forEach((btn) => {
  btn.addEventListener("click", () => {
    activeSkillCategory = btn.dataset.cat ?? "ALL";
    document.querySelectorAll("#skill-cat-filters .cat-chip").forEach((b) => b.classList.remove("active"));
    btn.classList.add("active");
    lastEvoSkillsSig = "";
    renderEvolutionPanel();
  });
});

function renderMacroComposer(): void {
  const skills = client.state.knownSkills;
  let totalAnima = 0;
  let totalMp = 0;
  macroChainPreview.innerHTML =
    macroDraftSteps.length === 0
      ? '<span class="muted" style="font-size:10px">Empty chain — click skills below to add steps</span>'
      : macroDraftSteps
          .map((sid, idx) => {
            const sk = skills.find((x) => x.id === sid);
            if (sk) {
              totalAnima += sk.animaCost;
              totalMp += sk.mpCost;
            }
            const col = sk?.color ?? "#58a6ff";
            return `<span class="macro-step-chip" style="border-color:${col};color:${col}">${sk?.name ?? sid}<button class="mini-btn danger" data-rm="${idx}" style="padding:0 3px">×</button></span>`;
          })
          .join('<span class="muted" style="align-self:center">-&gt;</span>');
  macroCostPreview.textContent = `Total cost: ${Math.round(totalAnima)} Anima, ${Math.round(totalMp)} MP (${macroDraftSteps.length}/5 steps)`;

  macroChainPreview.querySelectorAll<HTMLButtonElement>("button[data-rm]").forEach((btn) => {
    btn.onclick = () => {
      macroDraftSteps.splice(Number(btn.dataset.rm), 1);
      renderMacroComposer();
    };
  });

  macroPickerList.innerHTML = skills
    .map(
      (sk) =>
        `<button class="palette-chip" data-add-skill="${sk.id}" style="border-color:${sk.color};color:${sk.color}">+ ${sk.name} <span class="muted">(${sk.kind === "Modifier" ? "MOD" : sk.category[0]})</span></button>`
    )
    .join("");
  macroPickerList.querySelectorAll<HTMLButtonElement>("button[data-add-skill]").forEach((btn) => {
    btn.onclick = () => {
      if (macroDraftSteps.length >= 5) {
        showToast("Max 5 steps per macro!");
        return;
      }
      const sid = btn.dataset.addSkill;
      if (sid) {
        macroDraftSteps.push(sid);
        renderMacroComposer();
      }
    };
  });
}

macroSlotSelect.addEventListener("change", () => {
  const slot = macroSlotSelect.value.toUpperCase();
  const existing = client.state.macros.find((m) => m.slot === slot);
  if (existing) {
    macroNameInput.value = existing.name;
    macroDraftSteps = [...existing.steps];
  } else {
    macroNameInput.value = `Macro ${slot}`;
    macroDraftSteps = [];
  }
  renderMacroComposer();
});

btnSaveMacro.addEventListener("click", () => {
  if (macroDraftSteps.length === 0) {
    showToast("Add at least 1 skill step before saving!");
    return;
  }
  client.saveMacro({
    slot: macroSlotSelect.value,
    name: macroNameInput.value.trim() || `Macro ${macroSlotSelect.value.toUpperCase()}`,
    steps: [...macroDraftSteps],
  });
});

btnClearMacro.addEventListener("click", () => {
  macroDraftSteps = [];
  renderMacroComposer();
});

document.getElementById("btn-open-craft")!.addEventListener("click", () => {
  craftDrawer.classList.toggle("open");
  if (craftDrawer.classList.contains("open")) { evoDrawer.classList.remove("open"); lastCraftSig = ""; renderCraftPanel(); }
});
document.getElementById("btn-close-craft")!.addEventListener("click", () => craftDrawer.classList.remove("open"));
btnUnequipWeapon.addEventListener("click", () => sendImmediateAction("equip_item", { arg: "unequip_weapon" }));
btnUnequipArmor.addEventListener("click", () => sendImmediateAction("equip_item", { arg: "unequip_armor" }));
document.getElementById("btn-open-evo")!.addEventListener("click", () => {
  evoDrawer.classList.toggle("open");
  if (evoDrawer.classList.contains("open")) craftDrawer.classList.remove("open");
});
document.getElementById("btn-open-lua")?.addEventListener("click", () => {
  luaDrawer.classList.toggle("open");
});
document.getElementById("btn-close-evo")!.addEventListener("click", () => evoDrawer.classList.remove("open"));
btnCopySkill.addEventListener("click", () => {
  const tid = inspectedEntityId ?? (client.state.autoTargetId || 0);
  sendImmediateAction("copy_skill", { arg: tid ? String(tid) : "" });
});

document.getElementById("btn-save-world")!.addEventListener("click", () => sendImmediateAction("save_world"));
document.getElementById("btn-reset-world")!.addEventListener("click", () => sendImmediateAction("reset_world"));
btnCloseLua.addEventListener("click", () => luaDrawer.classList.remove("open"));
btnSummonSlime.addEventListener("click", () => sendImmediateAction("summon_follower", { arg: "slime" }));
btnSummonGoblin.addEventListener("click", () => sendImmediateAction("summon_follower", { arg: "goblin" }));
btnSummonVamp.addEventListener("click", () => sendImmediateAction("summon_follower", { arg: "vampire_spawn" }));
btnSummonSkel.addEventListener("click", () => sendImmediateAction("summon_follower", { arg: "skeleton" }));
btnDismissFollower.addEventListener("click", () => {
  sendImmediateAction("dismiss_follower");
  loadedFollowerId = null;
});

document.getElementById("preset-default")!.addEventListener("click", () => { luaCodeEl.value = PRESET_DEFAULT; });
document.getElementById("preset-kiter")!.addEventListener("click", () => { luaCodeEl.value = PRESET_KITER; });
document.getElementById("preset-empire")!.addEventListener("click", () => { luaCodeEl.value = PRESET_EMPIRE; });
document.getElementById("preset-guard")!.addEventListener("click", () => { luaCodeEl.value = PRESET_GUARD; });
document.getElementById("preset-merchant")!.addEventListener("click", () => { luaCodeEl.value = PRESET_MERCHANT; });
document.getElementById("preset-courier")!.addEventListener("click", () => { luaCodeEl.value = PRESET_COURIER; });
document.getElementById("preset-crafter")!.addEventListener("click", () => { luaCodeEl.value = PRESET_CRAFTER; });
document.getElementById("preset-miner")!.addEventListener("click", () => { luaCodeEl.value = PRESET_MINER; });
document.getElementById("preset-crash")!.addEventListener("click", () => { luaCodeEl.value = PRESET_CRASH; });

btnFloorUp.addEventListener("click", () => shiftViewedFloor(1));
btnFloorDown.addEventListener("click", () => shiftViewedFloor(-1));

buildPaletteEl.querySelectorAll<HTMLButtonElement>("button[data-build]").forEach((btn) => {
  btn.addEventListener("click", () => {
    buildType = btn.dataset.build ?? "wood_wall";
    buildPaletteEl.querySelectorAll("button[data-build]").forEach((b) => b.classList.remove("active"));
    btn.classList.add("active");
  });
});

btnCloseShop.addEventListener("click", () => { shopModalEl.style.display = "none"; activeShopMerchantId = null; });
btnShopBuy.addEventListener("click", () => {
  if (activeShopMerchantId) client.sendTradeAction({ action: "buy_shop", targetId: activeShopMerchantId });
});
btnBarterSend.addEventListener("click", () => {
  if (!activeShopMerchantId) return;
  const qty = Math.max(1, Math.min(99, Number(barterQtyInput.value) || 1));
  client.sendTradeAction({ action: "offer_trade", targetId: activeShopMerchantId, item: barterItemSelect.value, qty });
});
btnShopStockGold.addEventListener("click", () => {
  if (activeShopMerchantId) client.sendTradeAction({ action: "stock_follower", targetId: activeShopMerchantId, item: "gold", qty: 10 });
});
btnShopStockWood.addEventListener("click", () => {
  if (activeShopMerchantId) client.sendTradeAction({ action: "stock_follower", targetId: activeShopMerchantId, item: "wood", qty: 5 });
});
btnShopStockStone.addEventListener("click", () => {
  if (activeShopMerchantId) client.sendTradeAction({ action: "stock_follower", targetId: activeShopMerchantId, item: "stone", qty: 5 });
});
btnShopTakeGold.addEventListener("click", () => {
  if (activeShopMerchantId) client.sendTradeAction({ action: "take_follower", targetId: activeShopMerchantId, item: "gold", qty: 999 });
});
btnShopTakeWood.addEventListener("click", () => {
  if (activeShopMerchantId) client.sendTradeAction({ action: "take_follower", targetId: activeShopMerchantId, item: "wood", qty: 999 });
});
btnOwnerStockOne.addEventListener("click", () => {
  if (activeShopMerchantId && ownerStockItemSelect.value) {
    client.sendTradeAction({ action: "stock_follower", targetId: activeShopMerchantId, item: ownerStockItemSelect.value, qty: 1 });
  }
});
btnOwnerTakeOne.addEventListener("click", () => {
  if (activeShopMerchantId && ownerStockItemSelect.value) {
    client.sendTradeAction({ action: "take_follower", targetId: activeShopMerchantId, item: ownerStockItemSelect.value, qty: 1 });
  }
});

followerSelect.addEventListener("change", () => {
  const id = Number(followerSelect.value);
  const f = client.state.followerTelemetry?.followers.find((x) => x.id === id);
  if (f) {
    loadedFollowerId = f.id;
    luaCodeEl.value = f.lua;
    blockEditor.loadFromJson(f.blocks);
    tierSelect.value = String(f.tier);
    chkBuild.checked = f.build;
    chkPath.checked = f.pathfinding;
  }
});

btnUploadLua.addEventListener("click", () => {
  const id = Number(followerSelect.value);
  if (!id) {
    showToast("Bind a follower first [B]!");
    return;
  }
  client.uploadScript({
    followerId: id,
    lua: luaCodeEl.value,
    tier: Number(tierSelect.value),
    pathfinding: chkPath.checked,
    build: chkBuild.checked,
  });
});

// Interactive Minimap Click & Drag camera jumping
function jumpCameraToMinimapEvent(e: MouseEvent): void {
  const rect = minimapCanvas.getBoundingClientRect();
  const nx = Math.max(0, Math.min(1, (e.clientX - rect.left) / rect.width));
  const ny = Math.max(0, Math.min(1, (e.clientY - rect.top) / rect.height));
  renderer.camX = nx * client.state.chunkSize;
  renderer.camY = ny * client.state.chunkSize;
  cameraLocked = false;
  btnCamLock.classList.remove("toggle-on");
}

minimapCanvas.addEventListener("mousedown", (e) => {
  e.stopPropagation();
  if (e.button === 0) {
    minimapDragging = true;
    jumpCameraToMinimapEvent(e);
  } else if (e.button === 2) {
    // RTS right-click on minimap sends selected units across the map!
    const rect = minimapCanvas.getBoundingClientRect();
    const wx = Math.max(1, Math.min(client.state.chunkSize - 1, ((e.clientX - rect.left) / rect.width) * client.state.chunkSize));
    const wy = Math.max(1, Math.min(client.state.chunkSize - 1, ((e.clientY - rect.top) / rect.height) * client.state.chunkSize));
    const followers = getSelectedOwnedFollowers();
    if (followers.length > 0) {
      client.sendRtsCommand({ unitIds: followers, cmd: "move", wx, wy });
    }
    if (isHeroSelected()) {
      sendImmediateAction("move_to", { wx, wy });
    }
    client.addClickRipple(wx, wy, "#7ee787");
  }
});
minimapCanvas.addEventListener("contextmenu", (e) => e.preventDefault());
window.addEventListener("mousemove", (e) => {
  if (minimapDragging) jumpCameraToMinimapEvent(e);
});
window.addEventListener("mouseup", () => {
  minimapDragging = false;
});

function snapCameraToUnits(ids: number[]): void {
  let sumX = 0;
  let sumY = 0;
  let n = 0;
  for (const id of ids) {
    const ent = client.state.entities.get(id);
    if (ent) {
      sumX += ent.renderX;
      sumY += ent.renderY;
      n++;
    }
  }
  if (n > 0) {
    renderer.camX = sumX / n;
    renderer.camY = sumY / n;
  }
}

const debugHistory: string[] = [];
let debugHistoryIdx = -1;

function appendDebugLine(text: string, cls = ""): void {
  const div = document.createElement("div");
  if (cls) div.className = cls;
  div.textContent = text;
  debugLogEl.appendChild(div);
  while (debugLogEl.children.length > 120) debugLogEl.firstChild?.remove();
  debugLogEl.scrollTop = debugLogEl.scrollHeight;
}

function toggleDebugConsole(): void {
  debugConsoleEl.classList.toggle("open");
  if (debugConsoleEl.classList.contains("open")) {
    debugInputEl.focus();
  }
}

function submitDebugCommand(): void {
  const raw = debugInputEl.value.trim();
  debugInputEl.value = "";
  if (!raw) return;
  debugHistory.push(raw);
  debugHistoryIdx = debugHistory.length;
  appendDebugLine(`> ${raw}`, "dbg-cmd");
  if (raw.toLowerCase() === "clear") {
    debugLogEl.innerHTML = "";
    return;
  }
  client.sendDebugCommand(raw);
}

btnToggleConsole.addEventListener("click", () => toggleDebugConsole());
btnDebugClose.addEventListener("click", () => debugConsoleEl.classList.remove("open"));
btnDebugClear.addEventListener("click", () => { debugLogEl.innerHTML = ""; });
btnDebugRun.addEventListener("click", () => submitDebugCommand());
btnToggleMute.addEventListener("click", () => {
  sound.unlock();
  const muted = sound.toggleMute();
  btnToggleMute.textContent = muted ? "SFX: OFF [M]" : "SFX: ON [M]";
});

debugInputEl.addEventListener("keydown", (e) => {
  if (e.code === "Backquote") {
    e.preventDefault();
    debugConsoleEl.classList.remove("open");
    debugInputEl.blur();
  } else if (e.key === "Enter") {
    e.preventDefault();
    submitDebugCommand();
  } else if (e.key === "ArrowUp") {
    e.preventDefault();
    if (debugHistoryIdx > 0) {
      debugHistoryIdx--;
      debugInputEl.value = debugHistory[debugHistoryIdx] ?? "";
    }
  } else if (e.key === "ArrowDown") {
    e.preventDefault();
    if (debugHistoryIdx < debugHistory.length - 1) {
      debugHistoryIdx++;
      debugInputEl.value = debugHistory[debugHistoryIdx] ?? "";
    } else {
      debugHistoryIdx = debugHistory.length;
      debugInputEl.value = "";
    }
  } else if (e.key === "Escape") {
    debugConsoleEl.classList.remove("open");
    debugInputEl.blur();
  }
});

window.addEventListener("pointerdown", () => sound.unlock(), { once: true });

window.addEventListener("keydown", (e) => {
  sound.unlock();
  if (e.code === "Backquote") {
    e.preventDefault();
    toggleDebugConsole();
    return;
  }
  if (isTypingInUi()) {
    if (e.key === "Escape") (document.activeElement as HTMLElement).blur();
    return;
  }

  const k = e.key.toLowerCase();
  if (k === " ") {
    e.preventDefault();
    spaceHeld = true;
    client.state.viewedFloor = client.state.playerFloor;
    return;
  }

  // Dev Race Morph hotkeys F1-F4 & Goblin Respawn F5 so Q/W/E/R belong cleanly to Macros!
  if (e.key === "F1") { e.preventDefault(); sendImmediateAction("morph", { arg: "human" }); return; }
  if (e.key === "F2") { e.preventDefault(); sendImmediateAction("morph", { arg: "goblin" }); return; }
  if (e.key === "F3") { e.preventDefault(); sendImmediateAction("morph", { arg: "dragon" }); return; }
  if (e.key === "F4") { e.preventDefault(); sendImmediateAction("morph", { arg: "slime" }); return; }
  if (e.key === "F5") { e.preventDefault(); sendImmediateAction("respawn_goblins"); return; }

  // RTS Control Groups 1..4 (Ctrl+1..4 binds, 1..4 selects, double-tap snaps camera!)
  if (k === "1" || k === "2" || k === "3" || k === "4") {
    if (e.ctrlKey) {
      e.preventDefault();
      const ids = selectedUnitIds.size > 0
        ? [...selectedUnitIds]
        : client.state.selfId !== null ? [client.state.selfId] : [];
      controlGroups.set(k, ids);
      showToast(`Bound Control Group [${k}] (${ids.length} unit${ids.length === 1 ? "" : "s"})`);
      return;
    }

    let ids = controlGroups.get(k);
    if (!ids && k === "1" && client.state.selfId !== null) {
      ids = [client.state.selfId];
    }
    if (ids && ids.length > 0) {
      const live = ids.filter((id) => client.state.entities.has(id));
      if (live.length > 0) {
        selectedUnitIds.clear();
        live.forEach((id) => selectedUnitIds.add(id));
        inspectedEntityId = null;
        const now = performance.now();
        if (lastGroupKey === k && now - lastGroupTime < 320) {
          snapCameraToUnits(live);
        }
        lastGroupKey = k;
        lastGroupTime = now;
      }
    }
    return;
  }

  if (e.repeat && (k === "q" || k === "w" || k === "e" || k === "r" || k === "p" || k === "u" || k === "g" || k === "y" || k === "v" || k === "a" || k === "l" || k === "k" || k === "i")) {
    return;
  }
  keys.add(k);

  const world = renderer.screenToWorld(mouseScreen.x, mouseScreen.y);
  const followers = getSelectedOwnedFollowers();

  if (k === "y") {
    cameraLocked = !cameraLocked;
    btnCamLock.classList.toggle("toggle-on", cameraLocked);
    if (cameraLocked) client.state.viewedFloor = client.state.playerFloor;
    showToast(cameraLocked ? "Camera LOCKED to Hero" : "Camera UNLOCKED (RTS Free Pan)");
  } else if (k === "q" || k === "w" || k === "e" || k === "r") {
    sendImmediateAction("cast", { arg: k, wx: world.x, wy: world.y });
  } else if (k === "p") {
    if (followers.length > 0 && !isHeroSelected()) {
      client.sendRtsCommand({ unitIds: followers, cmd: "toggle_passive" });
    } else {
      sendImmediateAction("toggle_passive");
    }
  } else if (k === "u") {
    if (followers.length > 0) {
      client.sendRtsCommand({ unitIds: followers, cmd: "resume" });
      showToast(`Resumed Lua script on ${followers.length} follower(s)`);
    }
  } else if (k === "g") {
    sendImmediateAction("revive_corpse");
  } else if (k === "a") {
    attackMoveMode = !attackMoveMode;
    buildMode = false;
  } else if (k === "s") {
    if (followers.length > 0) client.sendRtsCommand({ unitIds: followers, cmd: "hold" });
    if (isHeroSelected()) sendImmediateAction("stop");
    attackMoveMode = false;
  } else if (k === "v") {
    buildMode = !buildMode;
    attackMoveMode = false;
    buildPaletteEl.style.display = buildMode ? "flex" : "none";
    showToast(buildMode ? "Build Mode ON (pick piece below, L-Click places, R-Click exits)" : "Build Mode OFF");
  } else if (k === "h") {
    sendImmediateAction("interact", { tx: Math.floor(world.x), ty: Math.floor(world.y) });
  } else if (k === "n") {
    openNearestShop();
  } else if (e.key === "[" || e.key === "PageDown") {
    e.preventDefault();
    shiftViewedFloor(-1);
  } else if (e.key === "]" || e.key === "PageUp") {
    e.preventDefault();
    shiftViewedFloor(1);
  } else if (k === "x") {
    sendImmediateAction("dig_tile", { tx: Math.floor(world.x), ty: Math.floor(world.y) });
  } else if (k === "f") sendImmediateAction("drop_meat");
  else if (k === "t") sendImmediateAction("barter");
  else if (k === "b") sendImmediateAction("summon_follower", { arg: e.shiftKey ? "goblin" : "slime" });
  else if (k === "l") luaDrawer.classList.toggle("open");
  else if (k === "m") {
    const muted = sound.toggleMute();
    btnToggleMute.textContent = muted ? "SFX: OFF [M]" : "SFX: ON [M]";
    showToast(muted ? "SFX Muted" : "SFX Enabled");
  }
  else if (k === "k") {
    evoDrawer.classList.toggle("open");
    if (evoDrawer.classList.contains("open")) craftDrawer.classList.remove("open");
  } else if (k === "i") {
    craftDrawer.classList.toggle("open");
    if (craftDrawer.classList.contains("open")) { evoDrawer.classList.remove("open"); lastCraftSig = ""; renderCraftPanel(); }
  }
});

window.addEventListener("keyup", (e) => {
  const k = e.key.toLowerCase();
  if (k === " ") spaceHeld = false;
  keys.delete(k);
});

canvas.addEventListener("mousemove", (e) => {
  mouseScreen.x = e.clientX;
  mouseScreen.y = e.clientY;

  if (middlePanning) {
    renderer.panByPixels(lastPanX - e.clientX, lastPanY - e.clientY, client.state.chunkSize);
    lastPanX = e.clientX;
    lastPanY = e.clientY;
    cameraLocked = false;
    btnCamLock.classList.remove("toggle-on");
  }

  if (leftDragging && marquee) {
    marquee.x2 = e.clientX;
    marquee.y2 = e.clientY;
  }
});

canvas.addEventListener("contextmenu", (e) => e.preventDefault());

canvas.addEventListener("mousedown", (e) => {
  const world = renderer.screenToWorld(e.clientX, e.clientY);
  const tx = Math.floor(world.x);
  const ty = Math.floor(world.y);

  // Middle-Mouse Drag -> Free RTS Camera Pan
  if (e.button === 1) {
    e.preventDefault();
    middlePanning = true;
    lastPanX = e.clientX;
    lastPanY = e.clientY;
    return;
  }

  if (e.button === 2) {
    if (buildMode) {
      buildMode = false;
      buildPaletteEl.style.display = "none";
      rightClickMode = "none";
      showToast("Exited Build Mode");
      return;
    }
    attackMoveMode = false;

    const hit = renderer.pickEntityAtScreen(e.clientX, e.clientY, client.state, false);
    const followers = getSelectedOwnedFollowers();
    const heroSel = isHeroSelected();

    if (hit && !isEntityOwnedBy(hit, client.state.selfId)) {
      rightClickMode = "attack_entity";
      inspectedEntityId = hit.id;
      if (followers.length > 0) {
        client.sendRtsCommand({ unitIds: followers, cmd: "attack", targetId: hit.id });
      }
      if (heroSel) {
        sendImmediateAction("attack_target", { arg: String(hit.id), wx: world.x, wy: world.y });
      }
      client.addClickRipple(hit.renderX, hit.renderY, "#ff4444");
    } else {
      rightClickMode = "move_ground";
      rightDownAtMs = performance.now();
      rightDownX = e.clientX;
      rightDownY = e.clientY;
      if (followers.length > 0) {
        client.sendRtsCommand({ unitIds: followers, cmd: "move", wx: world.x, wy: world.y });
      }
      if (heroSel) {
        sendImmediateAction("move_to", { wx: world.x, wy: world.y });
      }
      client.addClickRipple(world.x, world.y, followers.length > 0 && !heroSel ? "#40c4ff" : "#7ee787");
    }
  } else if (e.button === 0) {
    if (buildMode) {
      if (client.state.viewedFloor !== client.state.playerFloor) {
        showToast(`You are on ${formatFloorLabel(client.state.playerFloor)} — press [Space] to return before building!`);
        return;
      }
      if (buildType === "dig") {
        sendImmediateAction("dig_tile", { tx, ty, wx: world.x, wy: world.y });
      } else {
        sendImmediateAction("build_structure", { arg: buildType, tx, ty, wx: world.x, wy: world.y });
      }
    } else if (attackMoveMode) {
      const hit = renderer.pickEntityAtScreen(e.clientX, e.clientY, client.state, false);
      const followers = getSelectedOwnedFollowers();
      if (hit && !isEntityOwnedBy(hit, client.state.selfId)) {
        inspectedEntityId = hit.id;
        if (followers.length > 0) client.sendRtsCommand({ unitIds: followers, cmd: "attack", targetId: hit.id });
        if (isHeroSelected()) sendImmediateAction("attack_target", { arg: String(hit.id), wx: world.x, wy: world.y });
      } else {
        if (followers.length > 0) client.sendRtsCommand({ unitIds: followers, cmd: "move", wx: world.x, wy: world.y });
        if (isHeroSelected()) sendImmediateAction("attack_move", { wx: world.x, wy: world.y });
      }
      client.addClickRipple(world.x, world.y, "#ff5555");
      attackMoveMode = false;
    } else {
      leftDragging = true;
      marquee = { x1: e.clientX, y1: e.clientY, x2: e.clientX, y2: e.clientY };
    }
  }
});

window.addEventListener("mouseup", (e) => {
  if (e.button === 1) {
    middlePanning = false;
  } else if (e.button === 2) {
    rightClickMode = "none";
  } else if (e.button === 0 && leftDragging) {
    leftDragging = false;
    if (marquee) {
      const dragDist = Math.hypot(marquee.x2 - marquee.x1, marquee.y2 - marquee.y1);
      if (dragDist >= 10) {
        // RTS Box Select owned units (Hero + Followers)!
        const picked = renderer.pickOwnedUnitsInBox(marquee, client.state);
        if (picked.length > 0) {
          if (!e.shiftKey) selectedUnitIds.clear();
          picked.forEach((id) => selectedUnitIds.add(id));
          inspectedEntityId = null;
        }
      } else {
        // Single Left-Click: select owned unit OR inspect enemy
        const clicked = renderer.pickEntityAtScreen(e.clientX, e.clientY, client.state, true);
        if (clicked) {
          const isOwned = isEntityOwnedBy(clicked, client.state.selfId);
          if (isOwned) {
            if (!e.shiftKey) selectedUnitIds.clear();
            selectedUnitIds.add(clicked.id);
            inspectedEntityId = null;
          } else {
            inspectedEntityId = clicked.id;
          }
        } else {
          inspectedEntityId = null;
        }
      }
    }
    marquee = null;
  }
});

// Hold-right-click Albion continuous steering when moving Hero on empty ground
window.setInterval(() => {
  if (rightClickMode === "move_ground" && !buildMode && isHeroSelected() && getSelectedOwnedFollowers().length === 0) {
    const heldMs = performance.now() - rightDownAtMs;
    const dragDistSq =
      (mouseScreen.x - rightDownX) * (mouseScreen.x - rightDownX) +
      (mouseScreen.y - rightDownY) * (mouseScreen.y - rightDownY);
    if (heldMs >= 130 || dragDistSq >= 64) {
      const world = renderer.screenToWorld(mouseScreen.x, mouseScreen.y);
      sendImmediateAction("move_to", { wx: world.x, wy: world.y });
    }
  }
}, 50);

// Zero-thrash DOM caches
let lastAbilityBarSig = "";
let lastEvoSkillsSig = "";
let lastEvoTreeSig = "";
let lastCraftSig = "";
let lastMobRowsHtml = "";
let lastIntelHtml = "";
let lastTelemetryHtml = "";
let frameCount = 0;
let fps = 0;
let lastFpsSample = performance.now();
let lastPanelUpdate = 0;
let lastFrameMs = performance.now();

function renderCommandBar(): void {
  const followers = getSelectedOwnedFollowers();
  const heroSel = isHeroSelected();

  // Context-Aware RTS Squad Bar when only Followers are selected!
  if (followers.length > 0 && !heroSel) {
    const sig = `SQUAD|${followers.join(",")}`;
    if (sig === lastAbilityBarSig) return;
    lastAbilityBarSig = sig;

    abilityBarEl.innerHTML = `
      <div class="ability-slot" data-rts="resume" style="border-color:#7ee787">
        <span class="ability-key">U</span>
        <span class="ability-name" style="color:#7ee787">Resume Lua</span>
        <span class="ability-sub">${followers.length} unit(s)</span>
      </div>
      <div class="ability-slot" data-rts="toggle_passive" style="border-color:#ff5555">
        <span class="ability-key">P</span>
        <span class="ability-name" style="color:#ff7b72">Squad Overdrive</span>
        <span class="ability-sub">Toggle Anima</span>
      </div>
      <div class="ability-slot" data-rts="hold" style="border-color:#f0c674">
        <span class="ability-key">S</span>
        <span class="ability-name" style="color:#f0c674">Hold Pos</span>
        <span class="ability-sub">Pause Move</span>
      </div>
      <div class="ability-slot" data-rts="ide" style="border-color:#58a6ff">
        <span class="ability-key">L</span>
        <span class="ability-name" style="color:#58a6ff">Edit Blocks</span>
        <span class="ability-sub">Lua IDE</span>
      </div>
    `;

    abilityBarEl.querySelectorAll<HTMLElement>(".ability-slot").forEach((el) => {
      el.onclick = () => {
        const cmd = el.dataset.rts;
        if (cmd === "ide") luaDrawer.classList.add("open");
        else if (cmd === "resume" || cmd === "hold" || cmd === "toggle_passive") {
          client.sendRtsCommand({ unitIds: getSelectedOwnedFollowers(), cmd });
        }
      };
    });
    return;
  }

  // Hero LoL Ability Bar + Overdrive Passive Toggle + Corpse Revive + Evolution Drawer
  const slots = client.state.abilitySlots;
  const passiveOn = client.state.playerPassiveOn;
  const drain = client.state.playerPassiveDrain;
  const sig =
    `HERO|${buildMode}|${attackMoveMode}|${passiveOn}|${client.state.playerPassiveName}|` +
    slots.map((s) => `${s.id}:${s.cd.toFixed(1)}:${Math.round(s.mastery)}`).join(",");
  if (sig === lastAbilityBarSig) return;
  lastAbilityBarSig = sig;

  const html = slots
    .map((s) => {
      const cdHtml = s.cd > 0 ? `<div class="ability-cd">${s.cd.toFixed(1)}</div>` : "";
      return `<div class="ability-slot" data-cast="${s.slot.toLowerCase()}" style="border-color:${s.cd > 0 ? "#30363d" : s.color}">
        <span class="ability-key">${s.slot}</span>
        <span class="ability-name" style="color:${s.color}">${s.name}</span>
        <span class="ability-sub">M:${Math.round(s.mastery)}% | ${Math.round(s.animaCost)}A</span>
        ${cdHtml}
      </div>`;
    })
    .join("");

  const passiveBtn = `<div class="ability-slot ${passiveOn ? "passive-on" : ""}" data-mode="passive">
    <span class="ability-key">P</span>
    <span class="ability-name" style="color:${passiveOn ? "#ff7b72" : "#c9d1d9"}">${client.state.playerPassiveName.slice(0, 13)}</span>
    <span class="ability-sub">${passiveOn ? "ON" : "OFF"} -${drain}A/s</span>
  </div>`;

  const reviveBtn = `<div class="ability-slot" data-mode="revive" style="border-color:#f0c674">
    <span class="ability-key">G</span>
    <span class="ability-name" style="color:#f0c674">Revive Corpse</span>
    <span class="ability-sub">50% Anima</span>
  </div>`;

  const buildBtn = `<div class="ability-slot ${buildMode ? "active-mode" : ""}" data-mode="build">
    <span class="ability-key">V</span>
    <span class="ability-name">Build Wall</span>
    <span class="ability-sub">Fortify</span>
  </div>`;

  const atkBtn = `<div class="ability-slot ${attackMoveMode ? "active-mode" : ""}" data-mode="atkmove">
    <span class="ability-key">A</span>
    <span class="ability-name">Atk-Move</span>
    <span class="ability-sub">Range Ring</span>
  </div>`;

  abilityBarEl.innerHTML = html + passiveBtn + reviveBtn + buildBtn + atkBtn;
  abilityBarEl.querySelectorAll<HTMLElement>(".ability-slot").forEach((el) => {
    el.onclick = () => {
      const slot = el.dataset.cast;
      const mode = el.dataset.mode;
      if (slot) {
        const w = renderer.screenToWorld(mouseScreen.x, mouseScreen.y);
        sendImmediateAction("cast", { arg: slot, wx: w.x, wy: w.y });
      } else if (mode === "passive") sendImmediateAction("toggle_passive");
      else if (mode === "revive") sendImmediateAction("revive_corpse");
      else if (mode === "build") { buildMode = !buildMode; attackMoveMode = false; buildPaletteEl.style.display = buildMode ? "flex" : "none"; }
      else if (mode === "atkmove") { attackMoveMode = !attackMoveMode; buildMode = false; }
    };
  });
}

function renderTargetFrame(): void {
  const tid = inspectedEntityId ?? (client.state.autoTargetId || null);
  const ent = tid ? client.state.entities.get(tid) : undefined;
  if (!ent) {
    targetFrameEl.classList.remove("visible");
    return;
  }
  targetFrameEl.classList.add("visible");
  targetTitleEl.textContent = `${ent.name} [${ent.archetype.toUpperCase()}] — ${Math.floor(ent.anima)} Anima`;
  const pct = Math.max(0, Math.min(100, Math.round((ent.hp / Math.max(1, ent.maxHp)) * 100)));
  targetHpFillEl.style.width = `${pct}%`;

  const mobMind = client.state.aiMinds.find((m) => m.id === ent.id);
  if (mobMind) {
    targetMetaEl.textContent = `HP ${Math.ceil(ent.hp)}/${ent.maxHp} | Trust ${mobMind.trust} | Fear ${mobMind.fear} | ${mobMind.goal.toUpperCase()}`;
  } else {
    targetMetaEl.textContent = `HP ${Math.ceil(ent.hp)}/${ent.maxHp} | ${ent.aiGoal || ent.state}`;
  }
}

function renderEvolutionPanel(): void {
  const st = client.state;
  const locked = st.playerEvoLocked;
  const archColor =
    st.playerArchetype === "vampire" || st.playerArchetype === "blood_noble" || st.playerArchetype === "dhampir"
      ? "#ff4d6d"
      : st.playerArchetype === "lich" || st.playerArchetype === "bone_mage" || st.playerArchetype === "lesser_undead"
        ? "#00f5d4"
        : "#e6edf3";
  evoStatusBanner.innerHTML =
    `Race: <b style="color:${archColor}">${st.playerArchetype.toUpperCase()}</b>` +
    (locked ? ' <span style="color:#f0c674">[EVOLVED]</span>' : "") +
    ` | Blood: <b style="color:#ff4d6d">${st.playerBlood}</b> | Kills: <b>${st.playerKills}</b> | Magic: <b>${st.playerMagicCasts}</b>`;

  // Queued Next-Cast Modifiers floating indicator above hotbar
  if (st.queuedMods.length > 0) {
    modQueuedPill.classList.add("visible");
    modQueuedPill.textContent = `NEXT CAST MODIFIED: ${st.queuedMods.map((m) => m.replace("_next", "").replace("_infuse", "").toUpperCase()).join(" + ")}`;
  } else {
    modQueuedPill.classList.remove("visible");
  }

  // Dynamically show race-unlocked follower bind buttons in Follower IDE!
  btnSummonVamp.style.display = st.unlockedFollowers.includes("vampire_spawn") ? "inline-block" : "none";
  btnSummonSkel.style.display = st.unlockedFollowers.includes("skeleton") ? "inline-block" : "none";

  // Tab 1: Classless Skills filtered by Category (Weapon | Magic | Race | Unique)
  const filteredSkills =
    activeSkillCategory === "ALL"
      ? st.knownSkills
      : st.knownSkills.filter((k) => k.category.toUpperCase() === activeSkillCategory.toUpperCase());

  const sig = activeSkillCategory + "|" + filteredSkills.map((s) => `${s.id}:${Math.round(s.mastery)}:${s.canUnlock}`).join("|");
  if (sig !== lastEvoSkillsSig) {
    lastEvoSkillsSig = sig;
    evoSkillsList.innerHTML =
      filteredSkills.length === 0
        ? `<div class="muted" style="padding:10px;text-align:center;">No ${activeSkillCategory} skills learned yet.</div>`
        : filteredSkills
            .map((s) => {
              const pct = Math.min(100, Math.round(s.mastery));
              const kindCls = s.kind.toLowerCase();
              const childHtml = s.childId
                ? `<button class="btn-unlock-child ${s.canUnlock ? "primary" : ""}" data-skill="${s.id}" style="margin-top:4px">${
                    s.canUnlock
                      ? `Unlock Child: ${s.childName ?? s.childId} (${Math.round(s.childCost)}A)`
                      : `Child: ${s.childName ?? s.childId} (100% Mastery & ${Math.round(s.childCost)}A)`
                  }</button>`
                : "";
              return `<div class="evo-card">
                <div style="display:flex;justify-content:space-between;align-items:center">
                  <span><b style="color:${s.color}">${s.name}</b> <span class="kind-badge ${kindCls}">${s.kind.toUpperCase()}</span></span>
                  <span style="color:#8b949e;font-size:10px">${s.category} | M:${pct}%</span>
                </div>
                <div class="mastery-bar-bg"><div class="mastery-bar-fill" style="width:${pct}%"></div></div>
                <div class="muted" style="font-size:10px">Cost: ${Math.round(s.animaCost)}A, ${Math.round(s.mpCost)}MP | CD: ${s.cd.toFixed(1)}s</div>
                ${childHtml}
              </div>`;
            })
            .join("");

    evoSkillsList.querySelectorAll<HTMLButtonElement>(".btn-unlock-child").forEach((btn) => {
      btn.onclick = () => {
        const skillId = btn.dataset.skill;
        if (skillId) sendImmediateAction("unlock_child", { arg: skillId });
      };
    });
  }

  // Tab 3: Spoiler-Free Automatic Evolution Tree (walked nodes + "???" unknown branches!)
  const treeSig = st.evoTree.map((n) => `${n.id}:${n.displayName}:${n.isCurrent}:${n.unlocked}`).join("|");
  if (treeSig !== lastEvoTreeSig) {
    lastEvoTreeSig = treeSig;
    evoTreeList.innerHTML = st.evoTree
      .map((n) => {
        const cls = n.isCurrent ? "evo-node current" : n.unlocked ? "evo-node" : "evo-node unknown";
        const tag = n.isCurrent ? "CURRENT FORM" : n.unlocked ? `TIER ${n.tier}` : "UNDISCOVERED";
        const prefix = n.tier > 0 ? "↳ " : "";
        return `<div class="${cls}"><span>${prefix}${n.displayName}</span><span style="font-size:10px">${tag}</span></div>`;
      })
      .join("");
  }
}

function renderCraftPanel(): void {
  const st = client.state;
  const catalog = st.itemCatalog;
  const findItem = (id: string | null) => (id ? catalog.find((c) => c.id === id) : undefined);

  if (st.foodBuff && st.foodBuffSec > 0) {
    craftBuffBanner.style.display = "block";
    craftBuffBanner.textContent = `Food Buff: ${st.foodBuff} (${Math.ceil(st.foodBuffSec)}s left)`;
  } else {
    craftBuffBanner.style.display = "none";
  }

  const wDef = findItem(st.equippedWeapon);
  gearWeaponLabel.textContent = wDef ? wDef.name : "Empty";
  gearWeaponLabel.style.color = wDef ? wDef.color : "#8b949e";
  btnUnequipWeapon.style.display = wDef ? "inline-block" : "none";

  const aDef = findItem(st.equippedArmor);
  gearArmorLabel.textContent = aDef ? aDef.name : "Empty";
  gearArmorLabel.style.color = aDef ? aDef.color : "#8b949e";
  btnUnequipArmor.style.display = aDef ? "inline-block" : "none";

  const invEntries = Object.entries(st.inventory).filter(([, qty]) => qty > 0);
  const sig =
    `${st.equippedWeapon ?? ""}|${st.equippedArmor ?? ""}|${catalog.length}|` +
    invEntries.map(([k, v]) => `${k}:${v}`).sort().join(",");
  if (sig === lastCraftSig) return;
  lastCraftSig = sig;

  craftInvList.innerHTML =
    invEntries.length === 0
      ? '<div class="muted" style="padding:6px;text-align:center;">Bag is empty.</div>'
      : invEntries
          .map(([id, qty]) => {
            const def = findItem(id);
            const name = def?.name ?? id;
            const col = def?.color ?? "#c9d1d9";
            const cat = def?.category ?? "material";
            let actionBtn = "";
            if (cat === "weapon" || cat === "armor") {
              actionBtn = `<button class="mini-btn" data-equip="${id}">Equip</button>`;
            } else if (cat === "food" || cat === "consumable") {
              const label = id === "blood_vial" ? "Drink" : "Eat";
              actionBtn = `<button class="mini-btn primary" data-use="${id}">${label}</button>`;
            }
            return `<div class="item-row"><span style="color:${col}"><b>${name}</b> x${qty}</span>${actionBtn}</div>`;
          })
          .join("");

  craftInvList.querySelectorAll<HTMLButtonElement>("button[data-equip]").forEach((btn) => {
    btn.onclick = () => {
      if (btn.dataset.equip) sendImmediateAction("equip_item", { arg: btn.dataset.equip });
    };
  });
  craftInvList.querySelectorAll<HTMLButtonElement>("button[data-use]").forEach((btn) => {
    btn.onclick = () => {
      if (btn.dataset.use) sendImmediateAction("use_item", { arg: btn.dataset.use });
    };
  });

  const recipes = catalog.filter((c) => c.recipe && Object.keys(c.recipe).length > 0);
  craftRecipeList.innerHTML = recipes
    .map((r) => {
      const reqs = Object.entries(r.recipe ?? {});
      const canCraft = reqs.every(([mat, need]) => (st.inventory[mat] ?? 0) >= need);
      const ingHtml = reqs
        .map(([mat, need]) => {
          const have = st.inventory[mat] ?? 0;
          const mname = findItem(mat)?.name ?? mat;
          return `<span class="${have >= need ? "ing-ok" : "ing-miss"}">${mname} ${have}/${need}</span>`;
        })
        .join(" · ");
      return `<div class="recipe-card">
        <div style="display:flex;justify-content:space-between;align-items:center;">
          <b style="color:${r.color}">${r.name}</b>
          <button class="mini-btn ${canCraft ? "primary" : ""}" data-craft="${r.id}">Craft</button>
        </div>
        <div class="muted" style="font-size:10px">${r.desc}</div>
        <div style="font-size:10px">${ingHtml}</div>
      </div>`;
    })
    .join("");

  craftRecipeList.querySelectorAll<HTMLButtonElement>("button[data-craft]").forEach((btn) => {
    btn.onclick = () => {
      if (btn.dataset.craft) sendImmediateAction("craft", { arg: btn.dataset.craft });
    };
  });
}

function renderPanels(): void {
  renderCommandBar();
  renderTargetFrame();
  renderEvolutionPanel();
  syncItemDropdowns();
  if (craftDrawer.classList.contains("open")) renderCraftPanel();

  const mobs = client.state.aiMinds;
  const mobHtml =
    mobs.length === 0
      ? '<div class="muted">No wild mobs in live vision (pan/scout NW or SE camps)</div>'
      : mobs
          .map((m) => {
            const cls = m.trust >= 25 ? "trust-pos" : m.trust <= -15 ? "trust-neg" : "trust-neu";
            const sign = m.trust > 0 ? "+" : "";
            const gearBadges =
              (m.weapon ? ` <span style="color:#ff9e64">[${m.weapon}]</span>` : "") +
              (m.armor ? ` <span style="color:#c9d1d9">[${m.armor}]</span>` : "");
            return `<div class="mob-row"><span><b>${m.name}</b> ${m.hp}/${m.maxHp}${gearBadges}</span><span class="${cls}">T:${sign}${m.trust} F:${m.fear} [${m.goal}] (${m.memories}m)</span></div>`;
          })
          .join("");
  if (mobHtml !== lastMobRowsHtml) {
    lastMobRowsHtml = mobHtml;
    mobRowsEl.innerHTML = mobHtml;
  }

  const pins = client.state.intelPins;
  const intelHtml =
    pins.length === 0
      ? '<span class="muted">Memory Shard Intel: None yet (slay or barter [T])</span>'
      : "<b>Decoded Intel Pins:</b>" +
        pins
          .slice(-5)
          .map((p) => {
            const f = p.floor ?? p.z ?? 0;
            const fTag = f === 0 ? "F0" : f > 0 ? `+${f}` : `B${-f}`;
            return `<div>• ${p.label} @ (${p.x},${p.y}) [${fTag}] ${Math.round(p.conf / 10)}% — <i>${p.source}</i></div>`;
          })
          .join("");
  if (intelHtml !== lastIntelHtml) {
    lastIntelHtml = intelHtml;
    intelListEl.innerHTML = intelHtml;
  }

  const tel = client.state.followerTelemetry;
  if (tel) {
    const over = tel.powerUsed > tel.powerMax;
    hudBw.textContent = `Power Budget: ${tel.powerUsed} / ${tel.powerMax} BW (${tel.followers.length} followers)`;
    drawerBwLabel.textContent = `Power Budget: ${tel.powerUsed} / ${tel.powerMax} BW ${over ? "(OVER-BUDGET: THROTTLED)" : ""}`;
    drawerBwFill.style.width = `${Math.min(100, Math.round((tel.powerUsed / Math.max(1, tel.powerMax)) * 100))}%`;
    drawerBwFill.className = over ? "bw-bar-fill over" : "bw-bar-fill";

    const currentSelected = Number(followerSelect.value);
    const idsMatch =
      followerSelect.options.length === tel.followers.length &&
      tel.followers.every((f, idx) => Number(followerSelect.options[idx]?.value) === f.id);

    if (!idsMatch) {
      followerSelect.innerHTML = tel.followers
        .map((f) => `<option value="${f.id}">[D${f.depth}] ${f.name} (${f.anima}A, ${f.status})</option>`)
        .join("");
      if (tel.followers.some((f) => f.id === currentSelected)) {
        followerSelect.value = String(currentSelected);
      }
    }

    const activeId = Number(followerSelect.value) || tel.followers[0]?.id;
    const active = tel.followers.find((f) => f.id === activeId);
    let telHtml: string;
    if (active) {
      if (loadedFollowerId !== active.id) {
        loadedFollowerId = active.id;
        luaCodeEl.value = active.lua;
        blockEditor.loadFromJson(active.blocks);
        tierSelect.value = String(active.tier);
        chkBuild.checked = active.build;
        chkPath.checked = active.pathfinding;
      }
      const statusColor =
        active.status === "RUNNING" ? "#7ee787" : active.status === "MANUAL" ? "#58a6ff" : active.status === "THROTTLED" ? "#d29922" : "#ff7b72";
      telHtml =
        `<div>Depth: <b>D${active.depth}</b> | Status: <b style="color:${statusColor}">${active.status}</b> | Anima: <b style="color:#f0c674">${active.anima}</b> | MP: <b style="color:#00f5d4">${active.mp}/${active.maxMp}</b> | Deaths: <b>${active.deaths}/2</b></div>` +
        `<div>CPU: <b>${active.instr}/${active.budget}i</b> | BW: <b>${active.bw}</b> | Passive: <b>${active.passive ? "ON" : "OFF"}</b></div>` +
        (active.err ? `<div style="color:#ff7b72;margin-top:4px;">Error: ${active.err}</div>` : "") +
        `<div style="margin-top:4px;color:#8b949e;">Logs:<br/>${active.logs.slice(-4).join("<br/>") || "—"}</div>`;
    } else {
      telHtml = "No active followers. Bind one with [B] (costs ~88 Anima).";
    }
    if (telHtml !== lastTelemetryHtml) {
      lastTelemetryHtml = telHtml;
      luaTelemetryEl.innerHTML = telHtml;
    }
  }
}

function frame(nowMs: number): void {
  const dtSec = Math.min(0.05, Math.max(0.001, (nowMs - lastFrameMs) / 1000));
  lastFrameMs = nowMs;

  frameCount++;
  if (nowMs - lastFpsSample >= 500) {
    fps = Math.round((frameCount * 1000) / (nowMs - lastFpsSample));
    frameCount = 0;
    lastFpsSample = nowMs;
  }

  // Free RTS Camera Panning via Arrow Keys + Optional Edge-Scroll
  if (!isTypingInUi() && !spaceHeld && !cameraLocked) {
    const panSpeedPx = 620 * dtSec;
    let px = 0;
    let py = 0;
    if (keys.has("arrowleft")) px -= panSpeedPx;
    if (keys.has("arrowright")) px += panSpeedPx;
    if (keys.has("arrowup")) py -= panSpeedPx;
    if (keys.has("arrowdown")) py += panSpeedPx;

    if (edgeScrollEnabled && !middlePanning && !leftDragging && !luaDrawer.classList.contains("open")) {
      const margin = 22;
      if (mouseScreen.x < margin) px -= panSpeedPx;
      else if (mouseScreen.x > window.innerWidth - margin) px += panSpeedPx;
      if (mouseScreen.y < margin) py -= panSpeedPx;
      else if (mouseScreen.y > window.innerHeight - margin) py += panSpeedPx;
    }

    if (px !== 0 || py !== 0) {
      renderer.panByPixels(px, py, client.state.chunkSize);
    }
  }

  client.interpolate(nowMs);

  // Clean dead/missing IDs out of selection
  for (const id of [...selectedUnitIds]) {
    if (!client.state.entities.has(id)) selectedUnitIds.delete(id);
  }
  if (selectedUnitIds.size === 0 && client.state.selfId !== null && client.state.entities.has(client.state.selfId)) {
    selectedUnitIds.add(client.state.selfId);
  }

  const hovered = buildMode ? null : renderer.pickEntityAtScreen(mouseScreen.x, mouseScreen.y, client.state, true);
  hoveredEntityId = hovered ? hovered.id : null;
  canvas.style.cursor = middlePanning ? "grabbing" : buildMode ? "cell" : hovered ? "pointer" : "crosshair";

  const hoverWorld = renderer.screenToWorld(mouseScreen.x, mouseScreen.y);
  renderer.render(
    client.state,
    {
      hoverTile: { x: Math.floor(hoverWorld.x), y: Math.floor(hoverWorld.y) },
      buildMode,
      buildType,
      attackMoveMode,
      selectedUnitIds,
      inspectedEntityId,
      hoveredEntityId,
      marquee,
      followHero: cameraLocked || spaceHeld,
    },
    nowMs
  );

  renderer.renderMinimap(minimapCanvas, client.state);

  const self =
    client.state.selfId !== null ? client.state.entities.get(client.state.selfId) : undefined;
  hudAnima.textContent = `Anima: ${Math.floor(client.state.playerAnima)} ${client.state.playerPassiveOn ? "(-" + client.state.playerPassiveDrain + "/s!)" : ""} | Blood: ${client.state.playerBlood} | Wild: ${Math.floor(client.state.wildernessAnimaPool)}`;
  const inv = client.state.inventory;
  const buffText = client.state.foodBuff && client.state.foodBuffSec > 0 ? ` | Buff: ${Math.ceil(client.state.foodBuffSec)}s` : "";
  hudResources.textContent = `Wood: ${inv.wood ?? 0} | Stone: ${inv.stone ?? 0} | Gold: ${inv.gold ?? 0} | Meat: ${inv.meat ?? 0}${buffText}`;
  const floorPrefix = hudFloor.childNodes[0];
  if (floorPrefix && floorPrefix.nodeType === Node.TEXT_NODE) {
    floorPrefix.textContent = `Floor: ${formatFloorLabel(client.state.viewedFloor)}${client.state.viewedFloor !== client.state.playerFloor ? ` (You: ${client.state.playerFloor})` : ""} `;
  }
  if (shopModalEl.style.display === "flex") renderShopModal();
  if (self) {
    hudForm.textContent = `Form: ${self.archetype.toUpperCase()} | HP ${Math.ceil(self.hp)}/${self.maxHp} | MP ${Math.floor(client.state.playerMp)}/${Math.round(client.state.playerMaxMp)} | Sel: ${selectedUnitIds.size}`;
    if (hudHpFill) hudHpFill.style.width = `${Math.max(0, Math.min(100, (self.hp / Math.max(1, self.maxHp)) * 100))}%`;
    if (hudHpText) hudHpText.textContent = `${Math.ceil(self.hp)} / ${self.maxHp}`;
  }
  const mpMax = Math.max(1, Math.round(client.state.playerMaxMp));
  if (hudMpFill) hudMpFill.style.width = `${Math.max(0, Math.min(100, (client.state.playerMp / mpMax) * 100))}%`;
  if (hudMpText) hudMpText.textContent = `${Math.floor(client.state.playerMp)} / ${mpMax}`;
  if (hudAnimaFill) hudAnimaFill.style.width = `${Math.max(4, Math.min(100, (client.state.playerAnima / 500) * 100))}%`;
  if (hudAnimaBar) hudAnimaBar.classList.toggle("drain-active", client.state.playerPassiveOn);
  hudStats.textContent = `Tick: ${client.state.serverTick} | Cam: ${cameraLocked ? "LOCKED" : "FREE RTS"} | FPS: ${fps}`;

  if (nowMs - lastPanelUpdate >= 120) {
    renderPanels();
    lastPanelUpdate = nowMs;
  }

  requestAnimationFrame(frame);
}

requestAnimationFrame(frame);
