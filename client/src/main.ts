import { SocketClient } from "./net/SocketClient";
import { PixelRenderer } from "./render2d/PixelRenderer";
import { BlockEditor } from "./ui/BlockEditor";

const canvas = document.getElementById("game-canvas") as HTMLCanvasElement;
const hudStatus = document.getElementById("hud-status")!;
const hudPos = document.getElementById("hud-pos")!;
const hudForm = document.getElementById("hud-form")!;
const hudBw = document.getElementById("hud-bw")!;
const hudStats = document.getElementById("hud-stats")!;
const mobRowsEl = document.getElementById("mob-rows")!;
const intelListEl = document.getElementById("intel-list")!;
const toastRoot = document.getElementById("toast")!;
const abilityBarEl = document.getElementById("ability-bar")!;
const targetFrameEl = document.getElementById("target-frame")!;
const targetTitleEl = document.getElementById("target-title")!;
const targetHpFillEl = document.getElementById("target-hp-fill")!;
const targetMetaEl = document.getElementById("target-meta")!;

// Lua IDE Drawer Elements
const luaDrawer = document.getElementById("lua-drawer")!;
const btnCloseLua = document.getElementById("btn-close-lua")!;
const btnSummonSlime = document.getElementById("btn-summon-slime")!;
const btnSummonGoblin = document.getElementById("btn-summon-goblin")!;
const btnDismissFollower = document.getElementById("btn-dismiss-follower")!;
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

const PRESET_DEFAULT = `-- Harvester & Base Defender
function on_tick()
  local me = ctx.self()
  local home = ctx.home()
  if (me.hp / me.maxHp) < 0.35 then
    act.moveTo(home.x, home.y)
    act.say("Retreating!")
    return
  end
  local enemies = ctx.scanEntities(8, "hostile")
  if #enemies > 0 then
    if enemies[1].dist <= me.attackRange then act.attack(enemies[1].id)
    else act.moveTo(enemies[1].x, enemies[1].y) end
    return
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

const PRESET_KITER = `-- Orb-Walking Kiter + Telegraph Dodger (Slime / Goblin)
function on_tick()
  local me = ctx.self()
  local tels = ctx.scanTelegraphs()
  if #tels > 0 and tels[1].dist < (tels[1].radius + 1.2) then
    act.move(me.x - tels[1].x, me.y - tels[1].y)
    act.say("Dodging!")
    return
  end
  local enemies = ctx.scanEntities(9, "hostile")
  if #enemies > 0 then
    local e = enemies[1]
    if e.dist <= 6.5 then act.cast("q", e.x, e.y) end
    if me.attackReady and e.dist <= me.attackRange then
      act.attack(e.id)
    elseif e.dist < me.attackRange * 0.75 then
      act.move(me.x - e.x, me.y - e.y)
    else
      act.moveTo(e.x, e.y)
    end
    return
  end
  local owner = ctx.owner()
  if owner and ((owner.x - me.x)^2 + (owner.y - me.y)^2) > 6 then
    act.moveTo(owner.x, owner.y)
  end
end`;

const PRESET_CRASH = `-- Sandbox Watchdog Test: Infinite Loop!
function on_tick()
  local n = 0
  while true do
    n = n + 1
  end
end`;

function showToast(message: string): void {
  const el = document.createElement("div");
  el.className = "toast-item";
  el.textContent = message;
  toastRoot.appendChild(el);
  while (toastRoot.children.length > 5) {
    toastRoot.firstChild?.remove();
  }
  window.setTimeout(() => el.remove(), 3400);
}

const renderer = new PixelRenderer(canvas);
const client = new SocketClient("ws://localhost:5050/ws", showToast);
client.connect();

const keys = new Set<string>();
const mouseScreen = { x: window.innerWidth / 2, y: window.innerHeight / 2 };

// Clean Albion/LoL right-click state separation:
// Right-clicking an enemy locks auto-attack and NEVER gets overwritten by hold-to-move!
type RightClickMode = "none" | "attack_entity" | "move_ground";
let rightClickMode: RightClickMode = "none";
let rightDownAtMs = 0;
let rightDownX = 0;
let rightDownY = 0;

let buildMode = false;
let attackMoveMode = false;
let selectedEntityId: number | null = null;
let hoveredEntityId: number | null = null;
let loadedFollowerId: number | null = null;

function isTypingInUi(): boolean {
  const tag = document.activeElement?.tagName;
  return tag === "TEXTAREA" || tag === "INPUT" || tag === "SELECT";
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
      showToast("Summon a follower first [B]!");
      return;
    }
    if (requiresBuild && !chkBuild.checked) {
      chkBuild.checked = true;
    }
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

btnCloseLua.addEventListener("click", () => luaDrawer.classList.remove("open"));
document.getElementById("btn-save-world")!.addEventListener("click", () => sendImmediateAction("save_world"));
document.getElementById("btn-reset-world")!.addEventListener("click", () => sendImmediateAction("reset_world"));
btnSummonSlime.addEventListener("click", () => sendImmediateAction("summon_follower", { arg: "slime" }));
btnSummonGoblin.addEventListener("click", () => sendImmediateAction("summon_follower", { arg: "goblin" }));
btnDismissFollower.addEventListener("click", () => {
  sendImmediateAction("dismiss_follower");
  loadedFollowerId = null;
});

document.getElementById("preset-default")!.addEventListener("click", () => {
  luaCodeEl.value = PRESET_DEFAULT;
});
document.getElementById("preset-kiter")!.addEventListener("click", () => {
  luaCodeEl.value = PRESET_KITER;
});
document.getElementById("preset-crash")!.addEventListener("click", () => {
  luaCodeEl.value = PRESET_CRASH;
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
    showToast("Summon a follower first!");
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

window.addEventListener("keydown", (e) => {
  if (isTypingInUi()) {
    if (e.key === "Escape") (document.activeElement as HTMLElement).blur();
    return;
  }

  const k = e.key.toLowerCase();
  if (e.repeat && (k === "q" || k === "w" || k === "e" || k === "v" || k === "a" || k === "l" || k === " ")) {
    return;
  }
  keys.add(k);

  const world = renderer.screenToWorld(mouseScreen.x, mouseScreen.y);

  if (k === "q" || k === "w" || k === "e") {
    sendImmediateAction("cast", { arg: k, wx: world.x, wy: world.y });
  } else if (k === "a") {
    attackMoveMode = !attackMoveMode;
    buildMode = false;
  } else if (k === "s") {
    sendImmediateAction("stop");
    attackMoveMode = false;
  } else if (k === "v") {
    buildMode = !buildMode;
    attackMoveMode = false;
    showToast(buildMode ? "Build Mode ON (L-Click places Wood Wall, R-Click exits)" : "Build Mode OFF");
  } else if (k === "x") {
    sendImmediateAction("break_tile", { tx: Math.floor(world.x), ty: Math.floor(world.y) });
  } else if (k === "1") sendImmediateAction("morph", { arg: "human" });
  else if (k === "2") sendImmediateAction("morph", { arg: "goblin" });
  else if (k === "3") sendImmediateAction("morph", { arg: "dragon" });
  else if (k === "4") sendImmediateAction("morph", { arg: "slime" });
  else if (k === "f") sendImmediateAction("drop_meat");
  else if (k === "t") sendImmediateAction("barter");
  else if (k === "r") sendImmediateAction("respawn_goblins");
  else if (k === "b") sendImmediateAction("summon_follower", { arg: e.shiftKey ? "goblin" : "slime" });
  else if (k === "l") luaDrawer.classList.toggle("open");
  else if (k === " ") {
    e.preventDefault();
    sendImmediateAction("toggle_fly");
  }
});

window.addEventListener("keyup", (e) => {
  keys.delete(e.key.toLowerCase());
});

canvas.addEventListener("mousemove", (e) => {
  mouseScreen.x = e.clientX;
  mouseScreen.y = e.clientY;
});

canvas.addEventListener("contextmenu", (e) => e.preventDefault());

canvas.addEventListener("mousedown", (e) => {
  const world = renderer.screenToWorld(e.clientX, e.clientY);
  const tx = Math.floor(world.x);
  const ty = Math.floor(world.y);

  if (e.button === 2) {
    if (buildMode) {
      buildMode = false;
      rightClickMode = "none";
      showToast("Exited Build Mode");
      return;
    }
    attackMoveMode = false;

    // Pixel-accurate visual sprite picking (clicking head, torso, feet, or dragon wings all work!)
    const hit = renderer.pickEntityAtScreen(e.clientX, e.clientY, client.state);
    if (hit) {
      rightClickMode = "attack_entity";
      selectedEntityId = hit.id;
      sendImmediateAction("attack_target", { arg: String(hit.id), wx: world.x, wy: world.y });
      client.addClickRipple(hit.renderX, hit.renderY, "#ff4444");
    } else {
      rightClickMode = "move_ground";
      rightDownAtMs = performance.now();
      rightDownX = e.clientX;
      rightDownY = e.clientY;
      sendImmediateAction("move_to", { wx: world.x, wy: world.y });
      client.addClickRipple(world.x, world.y, "#7ee787");
    }
  } else if (e.button === 0) {
    if (buildMode) {
      sendImmediateAction("build_wall", { tx, ty, wx: world.x, wy: world.y });
    } else if (attackMoveMode) {
      const hit = renderer.pickEntityAtScreen(e.clientX, e.clientY, client.state);
      if (hit) {
        selectedEntityId = hit.id;
        sendImmediateAction("attack_target", { arg: String(hit.id), wx: world.x, wy: world.y });
      } else {
        sendImmediateAction("attack_move", { wx: world.x, wy: world.y });
      }
      client.addClickRipple(world.x, world.y, "#ff5555");
      attackMoveMode = false;
    } else {
      const clicked = renderer.pickEntityAtScreen(e.clientX, e.clientY, client.state);
      selectedEntityId = clicked ? clicked.id : null;
    }
  }
});

window.addEventListener("mouseup", (e) => {
  if (e.button === 2) {
    rightClickMode = "none";
  }
});

// Continuous steering pump (ONLY sends when arrow keys held OR dragging/holding right-click on ground!)
let lastSentArrowDx = 0;
let lastSentArrowDy = 0;

window.setInterval(() => {
  let dx = 0;
  let dy = 0;
  if (!isTypingInUi()) {
    if (keys.has("arrowup")) dy -= 1;
    if (keys.has("arrowdown")) dy += 1;
    if (keys.has("arrowleft")) dx -= 1;
    if (keys.has("arrowright")) dx += 1;
  }

  // Send arrow key state only when active or transitioning back to 0
  if (dx !== 0 || dy !== 0 || lastSentArrowDx !== 0 || lastSentArrowDy !== 0) {
    lastSentArrowDx = dx;
    lastSentArrowDy = dy;
    client.sendInput({ dx, dy, dz: 0, yaw: currentAimYaw() });
    return;
  }

  // Albion hold-right-click continuous steering ONLY when initial click was on empty ground!
  if (rightClickMode === "move_ground" && !buildMode) {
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
let lastMobRowsHtml = "";
let lastIntelHtml = "";
let lastTelemetryHtml = "";
let frameCount = 0;
let fps = 0;
let lastFpsSample = performance.now();
let lastPanelUpdate = 0;

function renderAbilityBar(): void {
  const slots = client.state.abilitySlots;
  const sig = `${buildMode}|${attackMoveMode}|` + slots.map((s) => `${s.id}:${s.cd.toFixed(1)}`).join(",");
  if (sig === lastAbilityBarSig) return;
  lastAbilityBarSig = sig;

  const html = slots
    .map((s) => {
      const cdHtml = s.cd > 0 ? `<div class="ability-cd">${s.cd.toFixed(1)}</div>` : "";
      return `<div class="ability-slot" data-cast="${s.slot.toLowerCase()}" style="border-color:${s.cd > 0 ? "#30363d" : s.color}">
        <span class="ability-key">${s.slot}</span>
        <span class="ability-name" style="color:${s.color}">${s.name}</span>
        ${cdHtml}
      </div>`;
    })
    .join("");

  const buildBtn = `<div class="ability-slot ${buildMode ? "active-mode" : ""}" data-mode="build">
    <span class="ability-key">V</span>
    <span class="ability-name">Build Wall</span>
  </div>`;

  const atkBtn = `<div class="ability-slot ${attackMoveMode ? "active-mode" : ""}" data-mode="atkmove">
    <span class="ability-key">A</span>
    <span class="ability-name">Atk-Move</span>
  </div>`;

  abilityBarEl.innerHTML = html + buildBtn + atkBtn;
  abilityBarEl.querySelectorAll<HTMLElement>(".ability-slot").forEach((el) => {
    el.onclick = () => {
      const slot = el.dataset.cast;
      const mode = el.dataset.mode;
      if (slot) {
        const w = renderer.screenToWorld(mouseScreen.x, mouseScreen.y);
        sendImmediateAction("cast", { arg: slot, wx: w.x, wy: w.y });
      } else if (mode === "build") {
        buildMode = !buildMode;
        attackMoveMode = false;
      } else if (mode === "atkmove") {
        attackMoveMode = !attackMoveMode;
        buildMode = false;
      }
    };
  });
}

function renderTargetFrame(): void {
  const tid = selectedEntityId ?? (client.state.autoTargetId || null);
  const ent = tid ? client.state.entities.get(tid) : undefined;
  if (!ent) {
    targetFrameEl.classList.remove("visible");
    return;
  }
  targetFrameEl.classList.add("visible");
  targetTitleEl.textContent = `${ent.name} [${ent.archetype.toUpperCase()}]`;
  const pct = Math.max(0, Math.min(100, Math.round((ent.hp / Math.max(1, ent.maxHp)) * 100)));
  targetHpFillEl.style.width = `${pct}%`;

  const mobMind = client.state.aiMinds.find((m) => m.id === ent.id);
  if (mobMind) {
    targetMetaEl.textContent = `HP ${Math.ceil(ent.hp)}/${ent.maxHp} | Trust ${mobMind.trust} | Fear ${mobMind.fear} | ${mobMind.goal.toUpperCase()}`;
  } else {
    targetMetaEl.textContent = `HP ${Math.ceil(ent.hp)}/${ent.maxHp} | ${ent.aiGoal || ent.state}`;
  }
}

function renderPanels(): void {
  renderAbilityBar();
  renderTargetFrame();

  const mobs = client.state.aiMinds;
  const mobHtml =
    mobs.length === 0
      ? '<div class="muted">No goblins alive (press R to respawn)</div>'
      : mobs
          .map((m) => {
            const cls = m.trust >= 25 ? "trust-pos" : m.trust <= -15 ? "trust-neg" : "trust-neu";
            const sign = m.trust > 0 ? "+" : "";
            return `<div class="mob-row"><span><b>${m.name}</b> ${m.hp}/${m.maxHp}</span><span class="${cls}">T:${sign}${m.trust} F:${m.fear} [${m.goal}] (${m.memories}m)</span></div>`;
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
          .map((p) => `<div>• ${p.label} @ (${p.x},${p.y}) ${Math.round(p.conf / 10)}% — <i>${p.source}</i></div>`)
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
        .map((f) => `<option value="${f.id}">${f.name} (${f.archetype}, ${f.bw} BW)</option>`)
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
        active.status === "RUNNING" ? "#7ee787" : active.status === "THROTTLED" ? "#d29922" : "#ff7b72";
      telHtml =
        `<div>Status: <b style="color:${statusColor}">${active.status}</b> | Cost: <b>${active.bw} BW</b> | Wood: <b>${active.wood}</b></div>` +
        `<div>CPU Last Run: <b>${active.instr} / ${active.budget} instr</b></div>` +
        (active.err ? `<div style="color:#ff7b72;margin-top:4px;">Error: ${active.err}</div>` : "") +
        `<div style="margin-top:4px;color:#8b949e;">Logs:<br/>${active.logs.slice(-4).join("<br/>") || "—"}</div>`;
    } else {
      telHtml = "No active followers. Click '+ Summon Slime' or press [B].";
    }
    if (telHtml !== lastTelemetryHtml) {
      lastTelemetryHtml = telHtml;
      luaTelemetryEl.innerHTML = telHtml;
    }
  }
}

function frame(nowMs: number): void {
  frameCount++;
  if (nowMs - lastFpsSample >= 500) {
    fps = Math.round((frameCount * 1000) / (nowMs - lastFpsSample));
    frameCount = 0;
    lastFpsSample = nowMs;
  }

  client.interpolate(nowMs);

  // Live hover picking for red enemy highlight + cursor feedback
  const hovered = buildMode ? null : renderer.pickEntityAtScreen(mouseScreen.x, mouseScreen.y, client.state);
  hoveredEntityId = hovered ? hovered.id : null;
  canvas.style.cursor = buildMode ? "cell" : hovered ? "pointer" : "crosshair";

  const hoverWorld = renderer.screenToWorld(mouseScreen.x, mouseScreen.y);
  renderer.render(
    client.state,
    {
      hoverTile: { x: Math.floor(hoverWorld.x), y: Math.floor(hoverWorld.y) },
      buildMode,
      attackMoveMode,
      selectedEntityId,
      hoveredEntityId,
    },
    nowMs
  );

  hudStatus.textContent = client.state.connected
    ? `Status: Connected (${client.state.tickRate} Hz)`
    : "Status: Reconnecting...";
  const self =
    client.state.selfId !== null ? client.state.entities.get(client.state.selfId) : undefined;
  if (self) {
    hudPos.textContent = `Pos: (${self.renderX.toFixed(2)}, ${self.renderY.toFixed(2)}, Z=${self.renderZ.toFixed(1)})`;
    hudForm.textContent = `Form: ${self.archetype.toUpperCase()} | Rng=${client.state.attackRange.toFixed(1)} | HP ${Math.ceil(self.hp)}/${self.maxHp}`;
  }
  hudStats.textContent = `Tick: ${client.state.serverTick} | Entities: ${client.state.entities.size} | FPS: ${fps}`;

  if (nowMs - lastPanelUpdate >= 120) {
    renderPanels();
    lastPanelUpdate = nowMs;
  }

  requestAnimationFrame(frame);
}

requestAnimationFrame(frame);
