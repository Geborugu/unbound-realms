import { SocketClient } from "./net/SocketClient";
import { PixelRenderer } from "./render2d/PixelRenderer";

const canvas = document.getElementById("game-canvas") as HTMLCanvasElement;
const hudStatus = document.getElementById("hud-status")!;
const hudPos = document.getElementById("hud-pos")!;
const hudForm = document.getElementById("hud-form")!;
const hudBw = document.getElementById("hud-bw")!;
const hudStats = document.getElementById("hud-stats")!;
const mobRowsEl = document.getElementById("mob-rows")!;
const intelListEl = document.getElementById("intel-list")!;
const toastRoot = document.getElementById("toast")!;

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
    if enemies[1].dist <= 1.8 then act.attack(enemies[1].id)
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

const PRESET_GUARD = `-- Loyal Bodyguard (Escorts owner, attacks hostiles)
function on_tick()
  local me = ctx.self()
  local enemies = ctx.scanEntities(9, "hostile")
  if #enemies > 0 then
    local t = enemies[1]
    if t.dist <= 1.8 then
      act.attack(t.id)
      act.say("Defending!")
    else
      act.moveTo(t.x, t.y)
    end
    return
  end
  local owner = ctx.owner()
  if owner then
    local dx, dy = owner.x - me.x, owner.y - me.y
    if (dx*dx + dy*dy) > 4.5 then
      act.moveTo(owner.x, owner.y)
    end
  end
end`;

const PRESET_CRASH = `-- Sandbox Watchdog Test: Infinite Loop!
-- Server MUST abort this at instruction quota in <1ms without lagging.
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
let pendingAction: {
  act: string;
  arg?: string;
  tx?: number;
  ty?: number;
  wx?: number;
  wy?: number;
} | null = null;

let loadedFollowerId: number | null = null;

function isTypingInUi(): boolean {
  const tag = document.activeElement?.tagName;
  return tag === "TEXTAREA" || tag === "INPUT" || tag === "SELECT";
}

function toggleLuaDrawer(): void {
  luaDrawer.classList.toggle("open");
}

btnCloseLua.addEventListener("click", () => luaDrawer.classList.remove("open"));
btnSummonSlime.addEventListener("click", () => {
  pendingAction = { act: "summon_follower", arg: "slime" };
});
btnSummonGoblin.addEventListener("click", () => {
  pendingAction = { act: "summon_follower", arg: "goblin" };
});
btnDismissFollower.addEventListener("click", () => {
  pendingAction = { act: "dismiss_follower" };
  loadedFollowerId = null;
});

document.getElementById("preset-default")!.addEventListener("click", () => {
  luaCodeEl.value = PRESET_DEFAULT;
});
document.getElementById("preset-guard")!.addEventListener("click", () => {
  luaCodeEl.value = PRESET_GUARD;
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
    if (e.key === "Escape") {
      (document.activeElement as HTMLElement).blur();
    }
    return;
  }

  const k = e.key.toLowerCase();
  keys.add(k);

  if (k === "1") pendingAction = { act: "morph", arg: "human" };
  else if (k === "2") pendingAction = { act: "morph", arg: "goblin" };
  else if (k === "3") pendingAction = { act: "morph", arg: "dragon" };
  else if (k === "4") pendingAction = { act: "morph", arg: "slime" };
  else if (k === "f") pendingAction = { act: "drop_meat" };
  else if (k === "t") pendingAction = { act: "barter" };
  else if (k === "r") pendingAction = { act: "respawn_goblins" };
  else if (k === "b") pendingAction = { act: "summon_follower", arg: e.shiftKey ? "goblin" : "slime" };
  else if (k === "l") toggleLuaDrawer();
  else if (k === " ") {
    e.preventDefault();
    pendingAction = { act: "toggle_fly" };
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
    pendingAction = { act: "build_wall", tx, ty, wx: world.x, wy: world.y };
  } else if (e.button === 0) {
    pendingAction = { act: "primary_click", tx, ty, wx: world.x, wy: world.y };
  }
});

window.setInterval(() => {
  let dx = 0;
  let dy = 0;
  if (!isTypingInUi()) {
    if (keys.has("w") || keys.has("arrowup")) dy -= 1;
    if (keys.has("s") || keys.has("arrowdown")) dy += 1;
    if (keys.has("a") || keys.has("arrowleft")) dx -= 1;
    if (keys.has("d") || keys.has("arrowright")) dx += 1;
  }

  const self =
    client.state.selfId !== null ? client.state.entities.get(client.state.selfId) : undefined;
  const worldMouse = renderer.screenToWorld(mouseScreen.x, mouseScreen.y);
  const yaw = self
    ? Math.atan2(worldMouse.y - self.renderY, worldMouse.x - self.renderX)
    : 0;

  client.sendInput({
    dx,
    dy,
    dz: 0,
    yaw,
    act: pendingAction?.act,
    arg: pendingAction?.arg,
    tx: pendingAction?.tx,
    ty: pendingAction?.ty,
    wx: pendingAction?.wx,
    wy: pendingAction?.wy,
  });
  pendingAction = null;
}, 50);

let frameCount = 0;
let fps = 0;
let lastFpsSample = performance.now();
let lastPanelUpdate = 0;

function renderPanels(): void {
  const mobs = client.state.aiMinds;
  if (mobs.length === 0) {
    mobRowsEl.innerHTML = '<div class="muted">No goblins alive (press R to respawn)</div>';
  } else {
    mobRowsEl.innerHTML = mobs
      .map((m) => {
        const cls = m.trust >= 25 ? "trust-pos" : m.trust <= -15 ? "trust-neg" : "trust-neu";
        const sign = m.trust > 0 ? "+" : "";
        return `<div class="mob-row"><span><b>${m.name}</b> ${m.hp}/${m.maxHp}</span><span class="${cls}">T:${sign}${m.trust} F:${m.fear} [${m.goal}] (${m.memories}m)</span></div>`;
      })
      .join("");
  }

  const pins = client.state.intelPins;
  if (pins.length === 0) {
    intelListEl.innerHTML = '<span class="muted">Memory Shard Intel: None yet (slay or barter [T])</span>';
  } else {
    intelListEl.innerHTML =
      "<b>Decoded Intel Pins:</b>" +
      pins
        .slice(-5)
        .map((p) => `<div>• ${p.label} @ (${p.x},${p.y}) ${Math.round(p.conf / 10)}% — <i>${p.source}</i></div>`)
        .join("");
  }

  // Follower Power Budget & Telemetry Panel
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
    if (active) {
      if (loadedFollowerId !== active.id) {
        loadedFollowerId = active.id;
        luaCodeEl.value = active.lua;
        tierSelect.value = String(active.tier);
        chkBuild.checked = active.build;
        chkPath.checked = active.pathfinding;
      }
      const statusColor =
        active.status === "RUNNING" ? "#7ee787" : active.status === "THROTTLED" ? "#d29922" : "#ff7b72";
      luaTelemetryEl.innerHTML =
        `<div>Status: <b style="color:${statusColor}">${active.status}</b> | Cost: <b>${active.bw} BW</b> | Wood: <b>${active.wood}</b></div>` +
        `<div>CPU Last Run: <b>${active.instr} / ${active.budget} instr</b></div>` +
        (active.err ? `<div style="color:#ff7b72;margin-top:4px;">Error: ${active.err}</div>` : "") +
        `<div style="margin-top:4px;color:#8b949e;">Logs:<br/>${active.logs.slice(-4).join("<br/>") || "—"}</div>`;
    } else {
      luaTelemetryEl.textContent = "No active followers. Click '+ Summon Slime' or press [B].";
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
  const hoverWorld = renderer.screenToWorld(mouseScreen.x, mouseScreen.y);
  renderer.render(
    client.state,
    { x: Math.floor(hoverWorld.x), y: Math.floor(hoverWorld.y) },
    nowMs
  );

  hudStatus.textContent = client.state.connected
    ? "Status: Connected (20 Hz)"
    : "Status: Reconnecting...";
  const self =
    client.state.selfId !== null ? client.state.entities.get(client.state.selfId) : undefined;
  if (self) {
    hudPos.textContent = `Pos: (${self.renderX.toFixed(2)}, ${self.renderY.toFixed(2)}, Z=${self.renderZ.toFixed(1)})`;
    hudForm.textContent = `Form: ${self.archetype.toUpperCase()} | R=${self.radius.toFixed(2)} | HP ${self.hp}/${self.maxHp}`;
  }
  hudStats.textContent = `Tick: ${client.state.serverTick} | Entities: ${client.state.entities.size} | FPS: ${fps}`;

  if (nowMs - lastPanelUpdate >= 250) {
    renderPanels();
    lastPanelUpdate = nowMs;
  }

  requestAnimationFrame(frame);
}

requestAnimationFrame(frame);
