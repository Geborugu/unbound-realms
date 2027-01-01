import {
  ClientEntity,
  isEntityOwnedBy,
  isFollowerOwnedBy,
  RevealedIntelPin,
  WorldState,
} from "../net/SocketClient";
import { TelegraphDto, WorldItemDto } from "../protocol";

const TILE_PX = 32;

export interface MarqueeRect {
  x1: number;
  y1: number;
  x2: number;
  y2: number;
}

export interface RenderOptions {
  hoverTile: { x: number; y: number };
  buildMode: boolean;
  buildType: string;
  attackMoveMode: boolean;
  selectedUnitIds: Set<number>;
  inspectedEntityId: number | null;
  hoveredEntityId: number | null;
  marquee: MarqueeRect | null;
  followHero: boolean;
}

export class PixelRenderer {
  private readonly canvas: HTMLCanvasElement;
  private readonly ctx: CanvasRenderingContext2D;

  private z0CacheCanvas: HTMLCanvasElement | null = null;
  private z0CacheFloor = 999;
  private z0CacheVersion = -1;
  private fogCanvas: HTMLCanvasElement;
  private fogCtx: CanvasRenderingContext2D;
  private waterTiles: { tx: number; ty: number }[] = [];
  private particles: { x: number; y: number; vx: number; vy: number; color: string; size: number; life: number; maxLife: number; floor: number }[] = [];
  private spawnedFx = new WeakSet<object>();
  private lastRenderMs = performance.now();

  public camX = 32.5;
  public camY = 32.5;

  constructor(canvas: HTMLCanvasElement) {
    this.canvas = canvas;
    const ctx = canvas.getContext("2d");
    if (!ctx) throw new Error("Canvas 2D context unavailable");
    this.ctx = ctx;

    this.fogCanvas = document.createElement("canvas");
    this.fogCtx = this.fogCanvas.getContext("2d")!;

    this.resize();
    window.addEventListener("resize", () => this.resize());
  }

  public resize(): void {
    const dpr = Math.max(1, Math.min(2, window.devicePixelRatio || 1));
    this.canvas.width = Math.floor(window.innerWidth * dpr);
    this.canvas.height = Math.floor(window.innerHeight * dpr);
    this.ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
    this.ctx.imageSmoothingEnabled = false;

    // Half-res fog canvas for ultra-fast radial vision cutouts at 60-144 FPS
    this.fogCanvas.width = Math.max(1, Math.floor(window.innerWidth * 0.5));
    this.fogCanvas.height = Math.max(1, Math.floor(window.innerHeight * 0.5));
  }

  public clampCamera(chunkSize: number): void {
    this.camX = Math.max(0, Math.min(chunkSize, this.camX));
    this.camY = Math.max(0, Math.min(chunkSize, this.camY));
  }

  public panByPixels(dxPx: number, dyPx: number, chunkSize: number): void {
    this.camX += dxPx / TILE_PX;
    this.camY += dyPx / TILE_PX;
    this.clampCamera(chunkSize);
  }

  public screenToWorld(screenX: number, screenY: number): { x: number; y: number } {
    const halfW = window.innerWidth / 2;
    const halfH = window.innerHeight / 2;
    return {
      x: this.camX + (screenX - halfW) / TILE_PX,
      y: this.camY + (screenY - halfH) / TILE_PX,
    };
  }

  public worldToScreen(wx: number, wy: number): { x: number; y: number } {
    return {
      x: window.innerWidth / 2 + (wx - this.camX) * TILE_PX,
      y: window.innerHeight / 2 + (wy - this.camY) * TILE_PX,
    };
  }

  public pickEntityAtScreen(
    screenX: number,
    screenY: number,
    state: WorldState,
    includeSelf = false
  ): ClientEntity | null {
    const w = window.innerWidth;
    const h = window.innerHeight;
    const originX = w / 2 - this.camX * TILE_PX;
    const originY = h / 2 - this.camY * TILE_PX;

    const candidates = [...state.entities.values()]
      .filter((e) => (includeSelf || e.id !== state.selfId) && e.floor === state.viewedFloor)
      .sort((a, b) => (b.renderZ - a.renderZ) * 100 + (b.renderY - a.renderY));

    for (const ent of candidates) {
      const sx = originX + ent.renderX * TILE_PX;
      const sy = originY + ent.renderY * TILE_PX;
      const altitude = Math.max(0, ent.renderZ - 1.0);
      const liftPx = altitude * 24;
      const bodyY = sy - liftPx;
      const rPx = ent.radius * TILE_PX;

      let halfW: number;
      let topH: number;
      let bottomH: number;
      switch (ent.asset) {
        case "archetype:dragon":
          halfW = 46;
          topH = 40;
          bottomH = Math.max(18, rPx * 0.65);
          break;
        case "archetype:hobgoblin":
          halfW = 24;
          topH = 34;
          bottomH = Math.max(14, rPx * 0.7);
          break;
        case "archetype:slime":
          halfW = 18;
          topH = 20;
          bottomH = 12;
          break;
        default:
          halfW = 18;
          topH = 30;
          bottomH = 12;
          break;
      }

      if (
        screenX >= sx - halfW &&
        screenX <= sx + halfW &&
        screenY >= bodyY - topH &&
        screenY <= sy + bottomH
      ) {
        return ent;
      }
    }

    return null;
  }

  public pickOwnedUnitsInBox(rect: MarqueeRect, state: WorldState): number[] {
    const minX = Math.min(rect.x1, rect.x2);
    const maxX = Math.max(rect.x1, rect.x2);
    const minY = Math.min(rect.y1, rect.y2);
    const maxY = Math.max(rect.y1, rect.y2);

    const picked: number[] = [];
    for (const ent of state.entities.values()) {
      if (!isEntityOwnedBy(ent, state.selfId)) continue;
      const sc = this.worldToScreen(ent.renderX, ent.renderY);
      if (sc.x >= minX && sc.x <= maxX && sc.y >= minY && sc.y <= maxY) {
        picked.push(ent.id);
      }
    }
    return picked;
  }

  private ensureZ0Cache(state: WorldState): void {
    const floor = state.viewedFloor;
    const groundZ = floor * 2;
    const ver = state.layerVersions.get(groundZ) ?? 0;
    if (this.z0CacheCanvas && this.z0CacheFloor === floor && this.z0CacheVersion === ver) return;

    const size = state.chunkSize;
    const groundLayer = state.layers.get(groundZ) ?? state.z0;
    const off = document.createElement("canvas");
    off.width = size * TILE_PX;
    off.height = size * TILE_PX;
    const octx = off.getContext("2d")!;
    octx.imageSmoothingEnabled = false;

    this.waterTiles = [];
    for (let ty = 0; ty < size; ty++) {
      for (let tx = 0; tx < size; tx++) {
        const tid = groundLayer[ty * size + tx];
        const px = tx * TILE_PX;
        const py = ty * TILE_PX;
        const checker = (tx + ty) % 2 === 0;

        if (tid === 0 && floor > 0) {
          octx.fillStyle = "#06080c";
          octx.fillRect(px, py, TILE_PX, TILE_PX);
          octx.strokeStyle = "rgba(88, 166, 255, 0.08)";
          octx.strokeRect(px + 0.5, py + 0.5, TILE_PX - 1, TILE_PX - 1);
        } else if (tid === 0 && floor < 0) {
          octx.fillStyle = "#22272e";
          octx.fillRect(px, py, TILE_PX, TILE_PX);
        } else if (tid === 2 && floor === 0) {
          this.waterTiles.push({ tx, ty });
          octx.fillStyle = "#1f5378";
          octx.fillRect(px, py, TILE_PX, TILE_PX);
        } else if (tid === 3) {
          octx.fillStyle = checker ? "#73583c" : "#6c5237";
          octx.fillRect(px, py, TILE_PX, TILE_PX);
        } else if (tid === 4) {
          octx.fillStyle = checker ? "#7d5634" : "#6e4b2c";
          octx.fillRect(px, py, TILE_PX, TILE_PX);
          octx.fillStyle = "#5c3e23";
          octx.fillRect(px, py + 15, TILE_PX, 1);
        } else if (tid === 5) {
          octx.fillStyle = checker ? "#2d333b" : "#262c34";
          octx.fillRect(px, py, TILE_PX, TILE_PX);
          octx.fillStyle = "rgba(255,255,255,0.03)";
          octx.fillRect(px + 2, py + 2, TILE_PX - 4, 2);
        } else {
          octx.fillStyle = checker ? "#2c4f32" : "#28492e";
          octx.fillRect(px, py, TILE_PX, TILE_PX);
          if ((tx * 17 + ty * 31) % 7 === 0) {
            octx.fillStyle = "#38633e";
            octx.fillRect(px + 8, py + 12, 3, 4);
            octx.fillRect(px + 12, py + 14, 3, 3);
          }
        }
      }
    }

    this.z0CacheCanvas = off;
    this.z0CacheFloor = floor;
    this.z0CacheVersion = ver;
  }

  public render(state: WorldState, opts: RenderOptions, nowMs: number): void {
    const dtSec = Math.min(0.05, Math.max(0.001, (nowMs - this.lastRenderMs) / 1000));
    this.lastRenderMs = nowMs;

    const ctx = this.ctx;
    const w = window.innerWidth;
    const h = window.innerHeight;

    const self = state.selfId !== null ? state.entities.get(state.selfId) : undefined;
    if (self && opts.followHero) {
      const camAlpha = 1 - Math.exp(-15 * dtSec);
      this.camX += (self.renderX - this.camX) * camAlpha;
      this.camY += (self.renderY - this.camY) * camAlpha;
    }
    this.clampCamera(state.chunkSize);

    let shakeX = 0;
    let shakeY = 0;
    if (nowMs < state.shakeUntilMs) {
      const mag = ((state.shakeUntilMs - nowMs) / 260) * 6;
      shakeX = (Math.random() - 0.5) * mag * 2;
      shakeY = (Math.random() - 0.5) * mag * 2;
    }

    ctx.fillStyle = "#080b0f";
    ctx.fillRect(0, 0, w, h);

    const originX = w / 2 - this.camX * TILE_PX + shakeX;
    const originY = h / 2 - this.camY * TILE_PX + shakeY;
    const size = state.chunkSize;

    // LAYER Z0
    this.ensureZ0Cache(state);
    if (this.z0CacheCanvas) {
      ctx.drawImage(this.z0CacheCanvas, originX, originY);
    }

    // World boundary border
    ctx.strokeStyle = "rgba(248, 81, 73, 0.45)";
    ctx.lineWidth = 3;
    ctx.strokeRect(originX, originY, size * TILE_PX, size * TILE_PX);

    for (const wt of this.waterTiles) {
      const px = originX + wt.tx * TILE_PX;
      const py = originY + wt.ty * TILE_PX;
      if (px + TILE_PX < 0 || py + TILE_PX < 0 || px > w || py > h) continue;
      if (Math.sin(nowMs * 0.004 + wt.tx * 0.7 + wt.ty * 0.5) > 0.2) {
        ctx.fillStyle = "#25608a";
        ctx.fillRect(px, py, TILE_PX, TILE_PX);
      }
      ctx.fillStyle = "rgba(180, 230, 255, 0.22)";
      ctx.fillRect(px + 6, py + 10, 10, 2);
    }

    // Attack-Range Circle (only on player's own floor)
    if (self && opts.attackMoveMode && state.viewedFloor === state.playerFloor) {
      const sx = originX + self.renderX * TILE_PX;
      const sy = originY + self.renderY * TILE_PX;
      ctx.save();
      ctx.strokeStyle = "rgba(88, 166, 255, 0.75)";
      ctx.fillStyle = "rgba(88, 166, 255, 0.09)";
      ctx.lineWidth = 2;
      ctx.beginPath();
      ctx.arc(sx, sy, state.attackRange * TILE_PX, 0, Math.PI * 2);
      ctx.fill();
      ctx.stroke();
      ctx.restore();
    }

    // Hero Waypoint (only on player's own floor) + Click Ripples
    if (state.moveGoal && state.viewedFloor === state.playerFloor) {
      const gx = originX + state.moveGoal[0] * TILE_PX;
      const gy = originY + state.moveGoal[1] * TILE_PX;
      ctx.strokeStyle = "rgba(126, 231, 135, 0.7)";
      ctx.lineWidth = 1.5;
      ctx.beginPath();
      ctx.arc(gx, gy, 5, 0, Math.PI * 2);
      ctx.stroke();
    }

    for (const r of state.clickRipples) {
      const age = (nowMs - r.createdMs) / 420;
      const rx = originX + r.x * TILE_PX;
      const ry = originY + r.y * TILE_PX;
      ctx.save();
      ctx.globalAlpha = Math.max(0, 1 - age);
      ctx.strokeStyle = r.color;
      ctx.lineWidth = 2;
      ctx.beginPath();
      ctx.arc(rx, ry, 4 + age * 18, 0, Math.PI * 2);
      ctx.stroke();
      ctx.restore();
    }

    // Telegraphs on viewedFloor
    for (const tel of state.telegraphs) {
      if ((tel.floor ?? 0) !== state.viewedFloor) continue;
      this.drawTelegraph(ctx, tel, originX, originY);
    }

    // Territory Claim Totem Radii (visible across entire vertical dungeon/tower column!)
    for (const claim of state.claims) {
      if (Math.abs(claim.floor - state.viewedFloor) > 2) continue;
      const isFriendly = self !== undefined && claim.faction === self.faction;
      const cx = originX + (claim.x + 0.5) * TILE_PX;
      const cy = originY + (claim.y + 0.5) * TILE_PX;
      const rPx = claim.r * TILE_PX;
      ctx.save();
      ctx.fillStyle = isFriendly ? "rgba(126, 231, 135, 0.06)" : "rgba(255, 85, 85, 0.08)";
      ctx.strokeStyle = isFriendly ? "rgba(126, 231, 135, 0.55)" : "rgba(255, 85, 85, 0.65)";
      ctx.lineWidth = 2;
      ctx.setLineDash([8, 6]);
      ctx.beginPath();
      ctx.arc(cx, cy, rPx, 0, Math.PI * 2);
      ctx.fill();
      ctx.stroke();
      ctx.setLineDash([]);
      if (claim.floor === state.viewedFloor) {
        ctx.font = "bold 10px ui-monospace, monospace";
        ctx.textAlign = "center";
        ctx.fillStyle = isFriendly ? "#7ee787" : "#ff7b72";
        ctx.fillText(`${claim.ownerName}'s Claim (${claim.hp}/${claim.maxHp})`, cx, cy - 22);
      }
      ctx.restore();
    }

    const groundLayer = state.layers.get(state.viewedFloor * 2) ?? state.z0;
    const structLayer = state.layers.get(state.viewedFloor * 2 + 1) ?? state.z1;

    // Build Mode Ghost Tile (supports 3x1 Castle Gate & Dig outline; suppressed while previewing another floor!)
    if (
      opts.buildMode &&
      state.viewedFloor === state.playerFloor &&
      opts.hoverTile.x >= 0 &&
      opts.hoverTile.x < size &&
      opts.hoverTile.y >= 0 &&
      opts.hoverTile.y < size
    ) {
      const spanW = opts.buildType === "castle_gate" ? 3 : 1;
      let valid = true;
      for (let dx = 0; dx < spanW; dx++) {
        const tx = opts.hoverTile.x + dx;
        if (tx >= size) { valid = false; break; }
        const idx = opts.hoverTile.y * size + tx;
        if (opts.buildType === "dig") {
          valid = structLayer[idx] !== 0;
        } else if (opts.buildType === "wood_floor") {
          valid = !(state.viewedFloor === 0 && groundLayer[idx] === 2) && groundLayer[idx] !== 4;
        } else {
          if (structLayer[idx] !== 0) valid = false;
          if (state.viewedFloor === 0 && groundLayer[idx] === 2) valid = false;
          if (state.viewedFloor > 0 && groundLayer[idx] === 0) valid = false;
        }
      }
      const gx = originX + opts.hoverTile.x * TILE_PX;
      const gy = originY + opts.hoverTile.y * TILE_PX;
      const gw = spanW * TILE_PX;
      const color = opts.buildType === "dig" ? "#d29922" : valid ? "#7ee787" : "#f85149";
      ctx.fillStyle = opts.buildType === "dig"
        ? "rgba(210, 153, 34, 0.28)"
        : valid ? "rgba(126, 231, 135, 0.30)" : "rgba(248, 81, 73, 0.30)";
      ctx.fillRect(gx, gy, gw, TILE_PX);
      ctx.strokeStyle = color;
      ctx.lineWidth = 2;
      ctx.strokeRect(gx + 1, gy + 1, gw - 2, TILE_PX - 2);
    }

    // World Items on viewedFloor
    for (const item of state.worldItems) {
      if ((item.floor ?? 0) !== state.viewedFloor) continue;
      this.drawWorldItem(ctx, item, originX, originY, nowMs);
    }

    // LAYER Z1 (viewedFloor struct layer): Y-sorted structures + grounded entities
    type RenderItem = { sortY: number; draw: () => void };
    const z1Items: RenderItem[] = [];
    const flyingEntities: ClientEntity[] = [];

    const minTx = Math.max(0, Math.floor(-originX / TILE_PX) - 1);
    const maxTx = Math.min(size - 1, Math.ceil((w - originX) / TILE_PX) + 1);
    const minTy = Math.max(0, Math.floor(-originY / TILE_PX) - 1);
    const maxTy = Math.min(size - 1, Math.ceil((h - originY) / TILE_PX) + 1);

    // Upper-floor structural support indicators (show load-bearing walls/gates/stairs directly below!)
    if (state.viewedFloor > 0) {
      const belowStructLayer = state.layers.get((state.viewedFloor - 1) * 2 + 1);
      if (belowStructLayer) {
        ctx.save();
        ctx.strokeStyle = "rgba(240, 198, 116, 0.30)";
        ctx.lineWidth = 2;
        const bLen = 6;
        for (let ty = minTy; ty <= maxTy; ty++) {
          for (let tx = minTx; tx <= maxTx; tx++) {
            const btid = belowStructLayer[ty * size + tx];
            if (btid === 104 || btid === 106 || btid === 107 || btid === 108 || btid === 109 || btid === 111 || btid === 112) {
              const bx = originX + tx * TILE_PX;
              const by = originY + ty * TILE_PX;
              ctx.beginPath();
              ctx.moveTo(bx + 2, by + 2 + bLen); ctx.lineTo(bx + 2, by + 2); ctx.lineTo(bx + 2 + bLen, by + 2);
              ctx.moveTo(bx + TILE_PX - 2 - bLen, by + 2); ctx.lineTo(bx + TILE_PX - 2, by + 2); ctx.lineTo(bx + TILE_PX - 2, by + 2 + bLen);
              ctx.moveTo(bx + 2, by + TILE_PX - 2 - bLen); ctx.lineTo(bx + 2, by + TILE_PX - 2); ctx.lineTo(bx + 2 + bLen, by + TILE_PX - 2);
              ctx.moveTo(bx + TILE_PX - 2 - bLen, by + TILE_PX - 2); ctx.lineTo(bx + TILE_PX - 2, by + TILE_PX - 2); ctx.lineTo(bx + TILE_PX - 2, by + TILE_PX - 2 - bLen);
              ctx.stroke();
            }
          }
        }
        ctx.restore();
      }
    }

    for (let ty = minTy; ty <= maxTy; ty++) {
      for (let tx = minTx; tx <= maxTx; tx++) {
        const tid = structLayer[ty * size + tx];
        if (tid === 0) continue;
        const px = originX + tx * TILE_PX;
        const py = originY + ty * TILE_PX;
        z1Items.push({
          sortY: tid === 111 || tid === 112 || tid === 107 || tid === 109 ? ty - 0.1 : ty + 0.9,
          draw: () => this.drawZ1Tile(ctx, tid, px, py, nowMs),
        });
      }
    }

    for (const ent of state.entities.values()) {
      if (ent.floor !== state.viewedFloor) continue;
      const isSelf = state.selfId === ent.id;
      const isOwned = isEntityOwnedBy(ent, state.selfId);
      const isSelected = opts.selectedUnitIds.has(ent.id) || opts.inspectedEntityId === ent.id;
      const isAutoTarget = state.autoTargetId === ent.id;
      const isHovered = opts.hoveredEntityId === ent.id;
      if (ent.renderZ >= 1.8) {
        flyingEntities.push(ent);
      } else {
        z1Items.push({
          sortY: ent.renderY,
          draw: () => this.drawEntity(ctx, ent, originX, originY, isSelf, isOwned, isAutoTarget, isSelected, isHovered, nowMs),
        });
      }
    }

    z1Items.sort((a, b) => a.sortY - b.sortY);
    for (const item of z1Items) {
      item.draw();
    }

    // Active Merchant Shop badges on viewedFloor
    for (const shop of state.shops) {
      if (shop.floor !== state.viewedFloor) continue;
      const ent = state.entities.get(shop.merchantId);
      const sx = originX + (ent ? ent.renderX : shop.x) * TILE_PX;
      const sy = originY + (ent ? ent.renderY : shop.y) * TILE_PX - 46;
      const label = `SHOP: ${shop.buyQty}${shop.buyItem[0]}->${shop.sellQty}${shop.sellItem[0]} (${shop.stock})`;
      ctx.save();
      ctx.font = "bold 10px ui-monospace, monospace";
      ctx.textAlign = "center";
      const tw = ctx.measureText(label).width + 8;
      ctx.fillStyle = "rgba(35, 25, 8, 0.9)";
      ctx.fillRect(sx - tw / 2, sy - 11, tw, 14);
      ctx.strokeStyle = "#f0c674";
      ctx.lineWidth = 1;
      ctx.strokeRect(sx - tw / 2, sy - 11, tw, 14);
      ctx.fillStyle = "#f0c674";
      ctx.fillText(label, sx, sy);
      ctx.restore();
    }

    // Active Projectiles on viewedFloor
    const projElapsedSec = Math.min(0.06, Math.max(0, (nowMs - state.projectilesUpdatedMs) / 1000));
    for (const p of state.projectiles) {
      if ((p.floor ?? 0) !== state.viewedFloor) continue;
      const interpX = p.x + p.vx * projElapsedSec;
      const interpY = p.y + p.vy * projElapsedSec;
      const px = originX + interpX * TILE_PX;
      const py = originY + interpY * TILE_PX - 6;
      const pr = Math.max(4, p.r * TILE_PX);
      ctx.save();
      ctx.fillStyle = p.color;
      ctx.globalAlpha = 0.35;
      ctx.beginPath();
      ctx.arc(px, py, pr * 1.7, 0, Math.PI * 2);
      ctx.fill();
      ctx.globalAlpha = 1;
      ctx.beginPath();
      ctx.arc(px, py, pr, 0, Math.PI * 2);
      ctx.fill();
      ctx.fillStyle = "#ffffff";
      ctx.beginPath();
      ctx.arc(px - 1, py - 1, pr * 0.4, 0, Math.PI * 2);
      ctx.fill();
      ctx.restore();
      if (this.particles.length < 160 && Math.random() < 0.55) {
        this.particles.push({
          x: interpX, y: interpY,
          vx: (Math.random() - 0.5) * 0.5, vy: (Math.random() - 0.5) * 0.5,
          color: p.color, size: 3, life: 0.24, maxLife: 0.24, floor: p.floor ?? 0,
        });
      }
    }

    // Update & render lightweight pooled pixel particles
    for (let i = this.particles.length - 1; i >= 0; i--) {
      const pt = this.particles[i];
      pt.life -= dtSec;
      if (pt.life <= 0) {
        this.particles.splice(i, 1);
        continue;
      }
      pt.x += pt.vx * dtSec;
      pt.y += pt.vy * dtSec;
      if (pt.floor !== state.viewedFloor) continue;
      ctx.save();
      ctx.globalAlpha = Math.max(0, pt.life / pt.maxLife);
      ctx.fillStyle = pt.color;
      ctx.fillRect(originX + pt.x * TILE_PX - pt.size * 0.5, originY + pt.y * TILE_PX - 6 - pt.size * 0.5, pt.size, pt.size);
      ctx.restore();
    }

    // LAYER Z2+: Flying entities
    flyingEntities.sort((a, b) => a.renderY - b.renderY);
    for (const ent of flyingEntities) {
      const isSelf = state.selfId === ent.id;
      const isOwned = isEntityOwnedBy(ent, state.selfId);
      const isSelected = opts.selectedUnitIds.has(ent.id) || opts.inspectedEntityId === ent.id;
      this.drawEntity(
        ctx, ent, originX, originY, isSelf, isOwned,
        state.autoTargetId === ent.id, isSelected, opts.hoveredEntityId === ent.id, nowMs
      );
    }

    // ================================================================
    // SHARED-VISION FOG OF WAR OVERLAY (Hero + Owned Followers carve light!)
    // ================================================================
    this.drawFogOfWar(ctx, state, originX, originY, w, h);

    // Drawn ABOVE Fog of War: Memory Shard Intel Pins & Fallen Follower Corpses on viewedFloor (rescue beacons!)
    for (const pin of state.intelPins) {
      if ((pin.floor ?? pin.z ?? 0) !== state.viewedFloor) continue;
      this.drawIntelPin(ctx, pin, originX, originY, nowMs);
    }
    for (const item of state.worldItems) {
      if (item.key === "follower_corpse" && (item.floor ?? 0) === state.viewedFloor) {
        this.drawWorldItem(ctx, item, originX, originY, nowMs);
      }
    }

    // Semantic VFX & Emotes (strictly filtered to viewedFloor!)
    for (const fx of state.recentEffects) {
      if ((fx.event.floor ?? state.playerFloor) !== state.viewedFloor) continue;
      const age = (nowMs - fx.createdMs) / 1100;
      const sx = originX + fx.event.pos[0] * TILE_PX;
      const sy = originY + fx.event.pos[1] * TILE_PX;
      ctx.save();
      ctx.globalAlpha = Math.max(0, 1 - age);

      if (!this.spawnedFx.has(fx)) {
        this.spawnedFx.add(fx);
        if (fx.event.type === "attack_hit" || fx.event.type === "tile_break" || fx.event.type === "transform") {
          const burst = fx.event.type === "transform" ? 14 : 6;
          const bcol = fx.event.color ?? (fx.event.type === "tile_break" ? "#f0c674" : "#ff5555");
          for (let b = 0; b < burst && this.particles.length < 160; b++) {
            const ang = (Math.PI * 2 * b) / burst + Math.random() * 0.4;
            const spd = 1.6 + Math.random() * 2.4;
            this.particles.push({
              x: fx.event.pos[0], y: fx.event.pos[1],
              vx: Math.cos(ang) * spd, vy: Math.sin(ang) * spd,
              color: bcol, size: fx.event.type === "transform" ? 4 : 3,
              life: 0.35 + Math.random() * 0.2, maxLife: 0.55,
              floor: fx.event.floor ?? state.playerFloor,
            });
          }
        }
      }

      if (fx.event.type === "chain_arc" && fx.event.pos.length >= 4) {
        const x1 = originX + fx.event.pos[0] * TILE_PX;
        const y1 = originY + fx.event.pos[1] * TILE_PX - 12;
        const x2 = originX + fx.event.pos[2] * TILE_PX;
        const y2 = originY + fx.event.pos[3] * TILE_PX - 12;
        ctx.strokeStyle = fx.event.color ?? "#ffbe0b";
        ctx.lineWidth = 3;
        ctx.beginPath();
        ctx.moveTo(x1, y1);
        for (let s = 1; s < 4; s++) {
          const t = s / 4;
          ctx.lineTo(x1 + (x2 - x1) * t + (Math.random() - 0.5) * 12, y1 + (y2 - y1) * t + (Math.random() - 0.5) * 12);
        }
        ctx.lineTo(x2, y2);
        ctx.stroke();
      } else if (fx.event.type === "emote") {
        const label = this.emoteLabel(fx.event.key);
        ctx.font = "bold 11px ui-monospace, monospace";
        ctx.textAlign = "center";
        const tw = ctx.measureText(label).width + 10;
        const by = sy - 44 - age * 18;
        ctx.fillStyle = "#161b22";
        ctx.fillRect(sx - tw / 2, by - 12, tw, 16);
        ctx.strokeStyle = fx.event.color ?? this.emoteColor(fx.event.key);
        ctx.lineWidth = 1.5;
        ctx.strokeRect(sx - tw / 2, by - 12, tw, 16);
        ctx.fillStyle = fx.event.color ?? this.emoteColor(fx.event.key);
        ctx.fillText(label, sx, by);
      } else if (fx.event.type !== "heal_num") {
        const col =
          fx.event.color ??
          (fx.event.type === "attack_hit"
            ? "#ff5555"
            : fx.event.type === "transform"
              ? "#f0883e"
              : fx.event.type === "loot_spawn"
                ? "#bc8cff"
                : "#7ee787");
        ctx.strokeStyle = col;
        ctx.lineWidth = fx.event.type === "screen_shake" || fx.event.type === "radial_pulse" ? 5 : 3;
        const maxR =
          fx.event.type === "radial_pulse" || fx.event.type === "screen_shake"
            ? 95
            : fx.event.type === "ability_arc"
              ? 64
              : 32;
        ctx.beginPath();
        ctx.arc(sx, sy, 8 + age * maxR, 0, Math.PI * 2);
        ctx.stroke();
      }
      ctx.restore();
    }

    // Floating Combat & Anima Numbers (strictly filtered to viewedFloor!)
    for (const ft of state.floatingTexts) {
      if (ft.floor !== state.viewedFloor) continue;
      const age = (nowMs - ft.createdMs) / 900;
      const fx = originX + ft.x * TILE_PX;
      const fy = originY + ft.y * TILE_PX - 20 - age * 28;
      ctx.save();
      ctx.globalAlpha = Math.max(0, 1 - age * age);
      ctx.font = "bold 14px ui-monospace, monospace";
      ctx.textAlign = "center";
      ctx.fillStyle = "#000000";
      ctx.fillText(ft.text, fx + 1, fy + 1);
      ctx.fillStyle = ft.color;
      ctx.fillText(ft.text, fx, fy);
      ctx.restore();
    }

    // Draw preview banner when viewing a different floor than the player's body
    if (state.viewedFloor !== state.playerFloor) {
      ctx.save();
      const warn = opts.buildMode
        ? `Previewing Floor ${state.viewedFloor} — press [Space] to return to Floor ${state.playerFloor} to build`
        : `Previewing Floor ${state.viewedFloor} (Your Hero is on Floor ${state.playerFloor}) — press [Space] to return`;
      ctx.font = "bold 12px ui-monospace, monospace";
      const tw = ctx.measureText(warn).width + 20;
      const bx = (w - tw) / 2;
      const by = 64;
      ctx.fillStyle = "rgba(25, 18, 8, 0.9)";
      ctx.fillRect(bx, by, tw, 24);
      ctx.strokeStyle = "#f0c674";
      ctx.lineWidth = 1.5;
      ctx.strokeRect(bx, by, tw, 24);
      ctx.fillStyle = "#f0c674";
      ctx.textAlign = "center";
      ctx.fillText(warn, w / 2, by + 16);
      ctx.restore();
    }

    // Contextual [H] / [X] Hover Prompts (within interact reach on player's floor)
    if (self && !opts.buildMode && state.viewedFloor === state.playerFloor) {
      let promptText: string | null = null;
      let pxPrompt = originX + (opts.hoverTile.x + 0.5) * TILE_PX;
      let pyPrompt = originY + opts.hoverTile.y * TILE_PX - 10;

      if (opts.hoveredEntityId !== null) {
        const hov = state.entities.get(opts.hoveredEntityId);
        if (hov && hov.id !== self.id && hov.floor === self.floor && hov.ownerId !== null) {
          const d = Math.hypot(hov.renderX - self.renderX, hov.renderY - self.renderY);
          if (d <= 5.8) {
            promptText = `[H] Talk / Barter (${hov.name})`;
            pxPrompt = originX + hov.renderX * TILE_PX;
            pyPrompt = originY + hov.renderY * TILE_PX - 38;
          }
        }
      }

      if (!promptText && opts.hoverTile.x >= 0 && opts.hoverTile.x < size && opts.hoverTile.y >= 0 && opts.hoverTile.y < size) {
        const htid = structLayer[opts.hoverTile.y * size + opts.hoverTile.x];
        const td = Math.hypot(opts.hoverTile.x + 0.5 - self.renderX, opts.hoverTile.y + 0.5 - self.renderY);
        if (td <= 4.5) {
          if (htid === 106) promptText = "[H] Open Door";
          else if (htid === 107) promptText = "[H] Close Door";
          else if (htid === 108) promptText = "[H] Open Castle Gate";
          else if (htid === 109) promptText = "[H] Close Castle Gate";
          else if (htid === 111) promptText = "[H] Descend Stairs ▼";
          else if (htid === 112) promptText = "[H] Ascend Stairs ▲";
          else if (htid === 114) promptText = "[X] Mine Gold Vein";
        }
      }

      if (promptText) {
        ctx.save();
        ctx.font = "bold 11px ui-monospace, monospace";
        ctx.textAlign = "center";
        const tw = ctx.measureText(promptText).width + 12;
        ctx.fillStyle = "rgba(10, 14, 20, 0.92)";
        ctx.fillRect(pxPrompt - tw / 2, pyPrompt - 13, tw, 17);
        ctx.strokeStyle = "#7ee787";
        ctx.lineWidth = 1;
        ctx.strokeRect(pxPrompt - tw / 2, pyPrompt - 13, tw, 17);
        ctx.fillStyle = "#e6edf3";
        ctx.fillText(promptText, pxPrompt, pyPrompt - 1);
        ctx.restore();
      }
    }

    // RTS Marquee Selection Box
    if (opts.marquee) {
      const rx = Math.min(opts.marquee.x1, opts.marquee.x2);
      const ry = Math.min(opts.marquee.y1, opts.marquee.y2);
      const rw = Math.abs(opts.marquee.x2 - opts.marquee.x1);
      const rh = Math.abs(opts.marquee.y2 - opts.marquee.y1);
      ctx.fillStyle = "rgba(126, 231, 135, 0.14)";
      ctx.fillRect(rx, ry, rw, rh);
      ctx.strokeStyle = "#7ee787";
      ctx.lineWidth = 1.5;
      ctx.strokeRect(rx, ry, rw, rh);
    }
  }

  private drawFogOfWar(
    ctx: CanvasRenderingContext2D,
    state: WorldState,
    originX: number,
    originY: number,
    w: number,
    h: number
  ): void {
    const fctx = this.fogCtx;
    const fw = this.fogCanvas.width;
    const fh = this.fogCanvas.height;

    fctx.globalCompositeOperation = "source-over";
    fctx.clearRect(0, 0, fw, fh);
    fctx.fillStyle = "rgba(5, 8, 12, 0.62)";
    fctx.fillRect(0, 0, fw, fh);

    // Punch crisp bright vision circles for Hero + all owned Followers (Depth 1 & Depth 2) on viewedFloor!
    fctx.globalCompositeOperation = "destination-out";
    for (const ent of state.entities.values()) {
      if (!isEntityOwnedBy(ent, state.selfId) || ent.floor !== state.viewedFloor) continue;
      const sx = (originX + ent.renderX * TILE_PX) * 0.5;
      const sy = (originY + ent.renderY * TILE_PX) * 0.5;
      const r = Math.max(10, ent.sightRange) * TILE_PX * 0.5;
      const grad = fctx.createRadialGradient(sx, sy, r * 0.72, sx, sy, r);
      grad.addColorStop(0, "rgba(0,0,0,1)");
      grad.addColorStop(1, "rgba(0,0,0,0)");
      fctx.fillStyle = grad;
      fctx.beginPath();
      fctx.arc(sx, sy, r, 0, Math.PI * 2);
      fctx.fill();
    }

    ctx.drawImage(this.fogCanvas, 0, 0, w, h);
  }

  public renderMinimap(minimapCanvas: HTMLCanvasElement, state: WorldState): void {
    const mctx = minimapCanvas.getContext("2d");
    if (!mctx) return;
    const mw = minimapCanvas.width;
    const mh = minimapCanvas.height;
    const size = state.chunkSize;
    const scale = mw / size;

    mctx.fillStyle = "#080b0f";
    mctx.fillRect(0, 0, mw, mh);

    // Draw explored terrain + unexplored shroud on viewedFloor (per-floor exploration memory!)
    const gLayer = state.layers.get(state.viewedFloor * 2) ?? state.z0;
    const sLayer = state.layers.get(state.viewedFloor * 2 + 1) ?? state.z1;
    const exploredLayer = state.exploredByFloor.get(state.viewedFloor);
    for (let ty = 0; ty < size; ty++) {
      const row = ty * size;
      for (let tx = 0; tx < size; tx++) {
        if (!exploredLayer || !exploredLayer[row + tx]) continue;
        const z1 = sLayer[row + tx];
        const z0 = gLayer[row + tx];
        if (z1 === 104 || z1 === 106) mctx.fillStyle = "#a36c3e";
        else if (z1 === 108) mctx.fillStyle = "#8b949e";
        else if (z1 === 110) mctx.fillStyle = "#161b22";
        else if (z1 === 114) mctx.fillStyle = "#f0c674";
        else if (z1 === 111 || z1 === 112) mctx.fillStyle = "#4cc9f0";
        else if (z1 === 113) mctx.fillStyle = "#7ee787";
        else if (z1 === 105) mctx.fillStyle = "#ff9e00";
        else if (z1 === 101) mctx.fillStyle = "#1d3d22";
        else if (z0 === 0 && state.viewedFloor > 0) mctx.fillStyle = "#080b0f";
        else if (z0 === 2 && state.viewedFloor === 0) mctx.fillStyle = "#1f5378";
        else if (z0 === 3 || z0 === 4) mctx.fillStyle = "#6c5237";
        else if (z0 === 5) mctx.fillStyle = "#2d333b";
        else mctx.fillStyle = "#2b4d31";
        mctx.fillRect(tx * scale, ty * scale, Math.ceil(scale), Math.ceil(scale));
      }
    }

    // Claim rings on minimap
    const self = state.selfId !== null ? state.entities.get(state.selfId) : undefined;
    for (const claim of state.claims) {
      if (Math.abs(claim.floor - state.viewedFloor) > 2) continue;
      mctx.strokeStyle = self && claim.faction === self.faction ? "rgba(126,231,135,0.6)" : "rgba(255,85,85,0.65)";
      mctx.lineWidth = 1;
      mctx.beginPath();
      mctx.arc(claim.x * scale, claim.y * scale, claim.r * scale, 0, Math.PI * 2);
      mctx.stroke();
    }

    // Live shared-vision glow circles on viewedFloor
    for (const ent of state.entities.values()) {
      if (!isEntityOwnedBy(ent, state.selfId) || ent.floor !== state.viewedFloor) continue;
      mctx.fillStyle = "rgba(180, 255, 200, 0.14)";
      mctx.beginPath();
      mctx.arc(ent.renderX * scale, ent.renderY * scale, Math.max(10, ent.sightRange) * scale, 0, Math.PI * 2);
      mctx.fill();
    }

    // Intel pins (purple) & fallen follower corpses on viewedFloor (gold)
    for (const pin of state.intelPins) {
      if ((pin.floor ?? pin.z ?? 0) !== state.viewedFloor) continue;
      mctx.fillStyle = "#d2a8ff";
      mctx.fillRect(pin.x * scale - 2, pin.y * scale - 2, 4, 4);
    }
    for (const item of state.worldItems) {
      if (item.key === "follower_corpse" && (item.floor ?? 0) === state.viewedFloor) {
        mctx.fillStyle = "#f0c674";
        mctx.fillRect(item.x * scale - 2.5, item.y * scale - 2.5, 5, 5);
      }
    }

    // Visible entities on viewedFloor (Hero=green, Followers=cyan, Wild/Enemies=red)
    for (const ent of state.entities.values()) {
      if (ent.floor !== state.viewedFloor) continue;
      const isSelf = ent.id === state.selfId;
      const isOwned = isFollowerOwnedBy(ent, state.selfId);
      mctx.fillStyle = isSelf ? "#7ee787" : isOwned ? "#40c4ff" : "#ff5555";
      const sz = isSelf ? 4 : 3;
      mctx.fillRect(ent.renderX * scale - sz / 2, ent.renderY * scale - sz / 2, sz, sz);
    }

    // Camera viewport rectangle
    const viewW = (window.innerWidth / TILE_PX) * scale;
    const viewH = (window.innerHeight / TILE_PX) * scale;
    const vx = this.camX * scale - viewW / 2;
    const vy = this.camY * scale - viewH / 2;
    mctx.strokeStyle = "rgba(255, 255, 255, 0.85)";
    mctx.lineWidth = 1.2;
    mctx.strokeRect(vx, vy, viewW, viewH);
  }

  private drawTelegraph(
    ctx: CanvasRenderingContext2D,
    tel: TelegraphDto,
    originX: number,
    originY: number
  ): void {
    const sx = originX + tel.x * TILE_PX;
    const sy = originY + tel.y * TILE_PX;
    ctx.save();
    if (tel.shape === "circle") {
      const fullR = tel.r * TILE_PX;
      ctx.fillStyle = "rgba(255, 75, 50, 0.16)";
      ctx.beginPath();
      ctx.arc(sx, sy, fullR, 0, Math.PI * 2);
      ctx.fill();
      ctx.fillStyle = "rgba(255, 110, 40, 0.34)";
      ctx.beginPath();
      ctx.arc(sx, sy, fullR * tel.prog, 0, Math.PI * 2);
      ctx.fill();
      ctx.strokeStyle = tel.color;
      ctx.lineWidth = 2;
      ctx.beginPath();
      ctx.arc(sx, sy, fullR, 0, Math.PI * 2);
      ctx.stroke();
    } else {
      const fullR = tel.range * TILE_PX;
      const a0 = tel.yaw - tel.arc * 0.5;
      const a1 = tel.yaw + tel.arc * 0.5;
      ctx.fillStyle = "rgba(255, 100, 30, 0.18)";
      ctx.beginPath();
      ctx.moveTo(sx, sy);
      ctx.arc(sx, sy, fullR, a0, a1);
      ctx.closePath();
      ctx.fill();
      ctx.fillStyle = "rgba(255, 123, 0, 0.42)";
      ctx.beginPath();
      ctx.moveTo(sx, sy);
      ctx.arc(sx, sy, fullR * tel.prog, a0, a1);
      ctx.closePath();
      ctx.fill();
      ctx.strokeStyle = tel.color;
      ctx.lineWidth = 2;
      ctx.beginPath();
      ctx.moveTo(sx, sy);
      ctx.arc(sx, sy, fullR, a0, a1);
      ctx.closePath();
      ctx.stroke();
    }
    ctx.restore();
  }

  private drawWorldItem(
    ctx: CanvasRenderingContext2D,
    item: WorldItemDto,
    originX: number,
    originY: number,
    nowMs: number
  ): void {
    const sx = originX + item.x * TILE_PX;
    const sy = originY + item.y * TILE_PX;
    const bob = Math.sin(nowMs * 0.006 + item.id) * 2;

    if (item.key === "meat") {
      ctx.fillStyle = "rgba(0,0,0,0.3)";
      ctx.fillRect(sx - 7, sy + 2, 14, 4);
      ctx.fillStyle = "#b5483a";
      ctx.fillRect(sx - 7, sy - 6 + bob, 14, 9);
      ctx.fillStyle = "#f2d6c9";
      ctx.fillRect(sx + 5, sy - 3 + bob, 5, 3);
      ctx.fillStyle = "#e07a5f";
      ctx.fillRect(sx - 5, sy - 4 + bob, 8, 4);
    } else if (item.key === "anima_orb") {
      const pulse = 0.65 + 0.35 * Math.sin(nowMs * 0.01);
      ctx.fillStyle = `rgba(240, 198, 116, ${pulse * 0.4})`;
      ctx.beginPath();
      ctx.arc(sx, sy - 3 + bob, 11, 0, Math.PI * 2);
      ctx.fill();
      ctx.fillStyle = "#f0c674";
      ctx.beginPath();
      ctx.arc(sx, sy - 3 + bob, 6, 0, Math.PI * 2);
      ctx.fill();
      ctx.fillStyle = "#fff8dc";
      ctx.fillRect(sx - 2, sy - 5 + bob, 3, 3);
      if (item.anima) {
        ctx.font = "bold 10px ui-monospace, monospace";
        ctx.textAlign = "center";
        ctx.fillStyle = "#f0c674";
        ctx.fillText(`+${item.anima} Anima`, sx, sy - 14 + bob);
      }
    } else if (item.key === "follower_corpse") {
      const pulse = 0.55 + 0.45 * Math.sin(nowMs * 0.008);
      ctx.strokeStyle = `rgba(240, 198, 116, ${pulse})`;
      ctx.lineWidth = 2;
      ctx.beginPath();
      ctx.arc(sx, sy, 14, 0, Math.PI * 2);
      ctx.stroke();

      // Fallen skull & bones icon
      ctx.fillStyle = "#e6edf3";
      ctx.fillRect(sx - 6, sy - 6, 12, 10);
      ctx.fillStyle = "#161b22";
      ctx.fillRect(sx - 4, sy - 3, 3, 3);
      ctx.fillRect(sx + 1, sy - 3, 3, 3);

      ctx.font = "bold 10px ui-monospace, monospace";
      ctx.textAlign = "center";
      const txt = `[G] REVIVE (${item.anima ?? 50} Anima)`;
      const tw = ctx.measureText(txt).width + 8;
      ctx.fillStyle = "rgba(20, 14, 8, 0.9)";
      ctx.fillRect(sx - tw / 2, sy - 28, tw, 14);
      ctx.fillStyle = "#f0c674";
      ctx.fillText(txt, sx, sy - 18);
    } else if (item.key === "loot_bag") {
      // Full-loot physical inventory sack dropped by players, couriers & shopkeepers!
      ctx.fillStyle = "rgba(0,0,0,0.35)";
      ctx.fillRect(sx - 8, sy + 3, 16, 4);
      ctx.fillStyle = "#8b5a2b";
      ctx.fillRect(sx - 8, sy - 8 + bob, 16, 12);
      ctx.fillStyle = "#6e421d";
      ctx.fillRect(sx - 5, sy - 11 + bob, 10, 4);
      ctx.fillStyle = "#f0c674";
      ctx.fillRect(sx - 6, sy - 8 + bob, 12, 2);
      ctx.font = "bold 10px ui-monospace, monospace";
      ctx.textAlign = "center";
      ctx.fillStyle = "#f0c674";
      ctx.fillText(item.label || "Loot Bag", sx, sy - 15 + bob);
    } else if (item.key === "memory_shard") {
      const pulse = 0.55 + 0.35 * Math.sin(nowMs * 0.008);
      ctx.fillStyle = `rgba(188, 140, 255, ${pulse * 0.35})`;
      ctx.beginPath();
      ctx.arc(sx, sy - 2 + bob, 12, 0, Math.PI * 2);
      ctx.fill();
      ctx.fillStyle = "#a371f7";
      ctx.beginPath();
      ctx.moveTo(sx, sy - 11 + bob);
      ctx.lineTo(sx + 7, sy - 2 + bob);
      ctx.lineTo(sx, sy + 6 + bob);
      ctx.lineTo(sx - 7, sy - 2 + bob);
      ctx.closePath();
      ctx.fill();
      ctx.fillStyle = "#e2c5ff";
      ctx.fillRect(sx - 2, sy - 6 + bob, 3, 5);
    }
  }

  private drawIntelPin(
    ctx: CanvasRenderingContext2D,
    pin: RevealedIntelPin,
    originX: number,
    originY: number,
    nowMs: number
  ): void {
    const sx = originX + (pin.x + 0.5) * TILE_PX;
    const sy = originY + (pin.y + 0.5) * TILE_PX;
    const pulse = 0.6 + 0.4 * Math.sin(nowMs * 0.005);

    ctx.save();
    ctx.strokeStyle = `rgba(188, 140, 255, ${pulse})`;
    ctx.setLineDash([4, 3]);
    ctx.lineWidth = 2;
    ctx.strokeRect(sx - 15, sy - 15, 30, 30);
    ctx.setLineDash([]);

    const pct = Math.round(pin.conf / 10);
    const text = `[INTEL] ${pin.label} (${pct}%)`;
    ctx.font = "10px ui-monospace, monospace";
    ctx.textAlign = "center";
    const tw = ctx.measureText(text).width + 8;
    ctx.fillStyle = "rgba(22, 16, 36, 0.85)";
    ctx.fillRect(sx - tw / 2, sy - 32, tw, 14);
    ctx.fillStyle = "#d2a8ff";
    ctx.fillText(text, sx, sy - 22);
    ctx.restore();
  }

  private drawZ1Tile(
    ctx: CanvasRenderingContext2D,
    tileId: number,
    px: number,
    py: number,
    nowMs: number
  ): void {
    switch (tileId) {
      case 101: {
        ctx.fillStyle = "rgba(0,0,0,0.28)";
        ctx.fillRect(px + 5, py + 24, 22, 6);
        ctx.fillStyle = "#5b3b24";
        ctx.fillRect(px + 12, py + 14, 8, 14);
        ctx.fillStyle = "#1e4727";
        ctx.fillRect(px + 3, py - 4, 26, 20);
        ctx.fillStyle = "#2f6b3a";
        ctx.fillRect(px + 6, py - 8, 20, 14);
        break;
      }
      case 102: {
        ctx.fillStyle = "rgba(0,0,0,0.25)";
        ctx.fillRect(px + 4, py + 22, 24, 7);
        ctx.fillStyle = "#6e7681";
        ctx.fillRect(px + 4, py + 8, 24, 18);
        ctx.fillStyle = "#8b949e";
        ctx.fillRect(px + 7, py + 6, 16, 10);
        break;
      }
      case 104: {
        ctx.fillStyle = "#4a2f1a";
        ctx.fillRect(px + 1, py + 2, TILE_PX - 2, TILE_PX - 3);
        ctx.fillStyle = "#8a5a32";
        ctx.fillRect(px + 2, py + 2, TILE_PX - 4, TILE_PX - 8);
        ctx.fillStyle = "#a36c3e";
        ctx.fillRect(px + 4, py + 4, 10, 6);
        ctx.fillRect(px + 17, py + 4, 11, 6);
        ctx.fillRect(px + 4, py + 13, 24, 6);
        break;
      }
      case 105: {
        const flicker = Math.sin(nowMs * 0.018) * 2;
        ctx.fillStyle = "#4d321c";
        ctx.fillRect(px + 8, py + 18, 16, 6);
        ctx.fillStyle = "#e36209";
        ctx.fillRect(px + 10, py + 10 + flicker, 12, 10);
        ctx.fillStyle = "#ffdf5d";
        ctx.fillRect(px + 13, py + 12 + flicker, 6, 6);
        break;
      }
      case 106: {
        ctx.fillStyle = "#3b2312";
        ctx.fillRect(px + 1, py + 1, TILE_PX - 2, TILE_PX - 2);
        ctx.fillStyle = "#6e4220";
        ctx.fillRect(px + 4, py + 3, TILE_PX - 8, TILE_PX - 6);
        ctx.fillStyle = "#f0c674";
        ctx.fillRect(px + 22, py + 15, 4, 4);
        break;
      }
      case 107: {
        ctx.fillStyle = "#4d2f18";
        ctx.fillRect(px + 1, py + 2, 5, TILE_PX - 4);
        ctx.fillRect(px + TILE_PX - 6, py + 2, 5, TILE_PX - 4);
        break;
      }
      case 108: {
        ctx.fillStyle = "#3a4048";
        ctx.fillRect(px, py + 1, TILE_PX, TILE_PX - 2);
        ctx.fillStyle = "#161b22";
        ctx.fillRect(px + 2, py + 6, TILE_PX - 4, TILE_PX - 10);
        ctx.fillStyle = "#8b949e";
        for (let bx = 5; bx < TILE_PX - 4; bx += 7) {
          ctx.fillRect(px + bx, py + 5, 3, TILE_PX - 8);
        }
        ctx.fillRect(px + 2, py + 14, TILE_PX - 4, 3);
        break;
      }
      case 109: {
        ctx.fillStyle = "#484f58";
        ctx.fillRect(px, py + 1, TILE_PX, 5);
        ctx.fillStyle = "#6e7681";
        ctx.fillRect(px, py + TILE_PX - 4, TILE_PX, 3);
        break;
      }
      case 110: {
        ctx.fillStyle = "#1f242b";
        ctx.fillRect(px, py, TILE_PX, TILE_PX);
        ctx.fillStyle = "#2d333b";
        ctx.fillRect(px + 2, py + 2, TILE_PX - 4, TILE_PX - 6);
        ctx.fillStyle = "#3e4650";
        ctx.fillRect(px + 5, py + 5, 10, 6);
        if (((px * 7 + py * 13) | 0) % 11 === 0) {
          ctx.fillStyle = "#f0c674";
          ctx.fillRect(px + 19, py + 17, 4, 3);
        }
        break;
      }
      case 111: {
        ctx.fillStyle = "#0e1b26";
        ctx.fillRect(px + 2, py + 2, TILE_PX - 4, TILE_PX - 4);
        ctx.fillStyle = "#2a455c";
        ctx.fillRect(px + 4, py + 5, TILE_PX - 8, 5);
        ctx.fillRect(px + 6, py + 12, TILE_PX - 12, 5);
        ctx.fillRect(px + 8, py + 19, TILE_PX - 16, 5);
        ctx.font = "bold 12px monospace";
        ctx.textAlign = "center";
        ctx.fillStyle = "#4cc9f0";
        ctx.fillText("▼", px + 16, py + 14);
        break;
      }
      case 112: {
        ctx.fillStyle = "#2b2112";
        ctx.fillRect(px + 2, py + 2, TILE_PX - 4, TILE_PX - 4);
        ctx.fillStyle = "#8a5a32";
        ctx.fillRect(px + 4, py + 20, TILE_PX - 8, 5);
        ctx.fillRect(px + 6, py + 13, TILE_PX - 12, 5);
        ctx.fillRect(px + 8, py + 6, TILE_PX - 16, 5);
        ctx.font = "bold 12px monospace";
        ctx.textAlign = "center";
        ctx.fillStyle = "#f0c674";
        ctx.fillText("▲", px + 16, py + 18);
        break;
      }
      case 113: {
        const pulse = 0.65 + 0.35 * Math.sin(nowMs * 0.008);
        ctx.fillStyle = `rgba(126, 231, 135, ${pulse * 0.28})`;
        ctx.beginPath();
        ctx.arc(px + 16, py + 16, 15, 0, Math.PI * 2);
        ctx.fill();
        ctx.fillStyle = "#30363d";
        ctx.fillRect(px + 9, py + 6, 14, 22);
        ctx.fillStyle = "#7ee787";
        ctx.fillRect(px + 13, py + 10, 6, 10);
        ctx.fillStyle = "#f0c674";
        ctx.fillRect(px + 11, py + 4, 10, 3);
        break;
      }
      case 114: {
        ctx.fillStyle = "#1c2128";
        ctx.fillRect(px, py, TILE_PX, TILE_PX);
        ctx.fillStyle = "#2d333b";
        ctx.fillRect(px + 2, py + 2, TILE_PX - 4, TILE_PX - 5);
        ctx.fillStyle = "#f0c674";
        ctx.fillRect(px + 6, py + 7, 7, 4);
        ctx.fillRect(px + 17, py + 15, 8, 5);
        ctx.fillRect(px + 9, py + 20, 6, 4);
        ctx.fillStyle = "#ffdf5d";
        ctx.fillRect(px + 8, py + 8, 3, 2);
        ctx.fillRect(px + 19, py + 16, 4, 2);
        break;
      }
    }
  }

  private drawEntity(
    ctx: CanvasRenderingContext2D,
    ent: ClientEntity,
    originX: number,
    originY: number,
    isSelf: boolean,
    isOwned: boolean,
    isAutoTarget: boolean,
    isSelected: boolean,
    isHovered: boolean,
    nowMs: number
  ): void {
    const sx = originX + ent.renderX * TILE_PX;
    const sy = originY + ent.renderY * TILE_PX;
    const radiusPx = ent.radius * TILE_PX;

    const altitude = Math.max(0, ent.renderZ - 1.0);
    const liftPx = altitude * 24;
    const bob =
      ent.state.includes("move") || ent.state.includes("fly")
        ? Math.sin(nowMs * 0.014) * (altitude > 0 ? 4 : 2)
        : ent.state === "windup"
          ? -3
          : 0;

    // Pulsing Overdrive Passive Aura (Vampire crimson mist, Lich cyan soulfire, default crimson!)
    if (ent.passiveOn) {
      const auraPulse = 3 + Math.sin(nowMs * 0.016) * 3;
      const isLich = ent.archetype === "lich" || ent.archetype === "bone_mage" || ent.archetype === "lesser_undead" || ent.archetype === "skeleton" || ent.archetype === "demon_slime";
      ctx.fillStyle = isLich ? "rgba(0, 245, 212, 0.22)" : "rgba(230, 57, 70, 0.25)";
      ctx.beginPath();
      ctx.arc(sx, sy, radiusPx + 8 + auraPulse, 0, Math.PI * 2);
      ctx.fill();
      ctx.strokeStyle = isLich ? "rgba(0, 245, 212, 0.9)" : "rgba(255, 77, 109, 0.9)";
      ctx.lineWidth = 2;
      ctx.beginPath();
      ctx.arc(sx, sy, radiusPx + 7 + auraPulse, 0, Math.PI * 2);
      ctx.stroke();
    }

    // Ground shadow
    ctx.fillStyle = "rgba(0, 0, 0, 0.35)";
    ctx.beginPath();
    ctx.ellipse(sx, sy + 2, radiusPx * (1 - altitude * 0.1), radiusPx * 0.55, 0, 0, Math.PI * 2);
    ctx.fill();

    // RTS Selection / Auto-Target / Hover Rings
    if (isAutoTarget) {
      const pulse = 2 + Math.sin(nowMs * 0.015) * 2;
      ctx.strokeStyle = "#ff4444";
      ctx.lineWidth = 2.5;
      ctx.beginPath();
      ctx.arc(sx, sy, radiusPx + 4 + pulse, 0, Math.PI * 2);
      ctx.stroke();
    } else if (isSelected) {
      ctx.strokeStyle = isOwned ? "#7ee787" : "#f0c674";
      ctx.lineWidth = 2.5;
      ctx.beginPath();
      ctx.arc(sx, sy, radiusPx + 5, 0, Math.PI * 2);
      ctx.stroke();
    } else if (isHovered) {
      ctx.strokeStyle = isOwned ? "#40c4ff" : "#ff7b72";
      ctx.lineWidth = 2;
      ctx.beginPath();
      ctx.arc(sx, sy, radiusPx + 4, 0, Math.PI * 2);
      ctx.stroke();
    } else {
      ctx.strokeStyle = isSelf
        ? "rgba(126, 231, 135, 0.45)"
        : isOwned
          ? "rgba(64, 196, 255, 0.55)"
          : "rgba(255, 255, 255, 0.18)";
      ctx.lineWidth = 1.2;
      ctx.beginPath();
      ctx.arc(sx, sy, radiusPx, 0, Math.PI * 2);
      ctx.stroke();
    }

    const bodyY = sy - liftPx + bob;
    const hitFlash = nowMs < ent.hitFlashUntilMs;

    switch (ent.asset) {
      case "archetype:dragon": {
        const wingFlap = altitude > 0 ? Math.sin(nowMs * 0.02) * 10 : 0;
        ctx.fillStyle = hitFlash ? "#ffffff" : "#8c1d18";
        ctx.fillRect(sx - 44, bodyY - 22 + wingFlap, 26, 16);
        ctx.fillRect(sx + 18, bodyY - 22 + wingFlap, 26, 16);
        ctx.fillStyle = hitFlash ? "#ffffff" : "#b52b22";
        ctx.fillRect(sx - 20, bodyY - 28, 40, 32);
        ctx.fillStyle = hitFlash ? "#ffe6e6" : "#e3a857";
        ctx.fillRect(sx - 12, bodyY - 16, 24, 16);
        ctx.fillStyle = "#f0d9b5";
        ctx.fillRect(sx - 14, bodyY - 36, 5, 8);
        ctx.fillRect(sx + 9, bodyY - 36, 5, 8);
        ctx.fillStyle = "#ffdf5d";
        ctx.fillRect(sx - 9, bodyY - 24, 5, 4);
        ctx.fillRect(sx + 4, bodyY - 24, 5, 4);
        break;
      }
      case "archetype:hobgoblin": {
        ctx.fillStyle = hitFlash ? "#ffffff" : "#6e2c23";
        ctx.fillRect(sx - 18, bodyY - 24, 7, 6);
        ctx.fillRect(sx + 11, bodyY - 24, 7, 6);
        ctx.fillStyle = hitFlash ? "#ffffff" : "#a33a2b";
        ctx.fillRect(sx - 12, bodyY - 28, 24, 20);
        ctx.fillStyle = hitFlash ? "#ffe6e6" : "#3d2b1f";
        ctx.fillRect(sx - 11, bodyY - 10, 22, 12);
        ctx.fillStyle = "#ffd166";
        ctx.fillRect(sx - 7, bodyY - 22, 4, 4);
        ctx.fillRect(sx + 3, bodyY - 22, 4, 4);
        ctx.fillStyle = "#ffffff";
        ctx.fillRect(sx - 6, bodyY - 14, 3, 4);
        ctx.fillRect(sx + 3, bodyY - 14, 3, 4);
        break;
      }
      case "archetype:goblin": {
        ctx.fillStyle = hitFlash ? "#ffffff" : "#4d8a3c";
        ctx.fillRect(sx - 13, bodyY - 16, 5, 4);
        ctx.fillRect(sx + 8, bodyY - 16, 5, 4);
        ctx.fillStyle = hitFlash ? "#ffffff" : "#5c9e47";
        ctx.fillRect(sx - 8, bodyY - 18, 16, 14);
        ctx.fillStyle = hitFlash ? "#ffe6e6" : ent.aiGoal === "ally" || isOwned ? "#2f6fa3" : "#694c33";
        ctx.fillRect(sx - 7, bodyY - 6, 14, 8);
        ctx.fillStyle = "#f8e352";
        ctx.fillRect(sx - 5, bodyY - 14, 3, 3);
        ctx.fillRect(sx + 2, bodyY - 14, 3, 3);
        break;
      }
      case "archetype:lesser_undead": {
        ctx.fillStyle = hitFlash ? "#ffffff" : "#252936";
        ctx.fillRect(sx - 8, bodyY - 14, 16, 16);
        ctx.fillStyle = hitFlash ? "#ffffff" : "#cbd5e1";
        ctx.fillRect(sx - 6, bodyY - 25, 12, 11);
        ctx.fillStyle = "#334155";
        ctx.fillRect(sx - 7, bodyY - 27, 14, 4);
        ctx.fillStyle = "#72efdd";
        ctx.fillRect(sx - 4, bodyY - 21, 3, 2);
        ctx.fillRect(sx + 1, bodyY - 21, 3, 2);
        break;
      }
      case "archetype:bone_mage": {
        const hover = Math.sin(nowMs * 0.008) * 2;
        ctx.fillStyle = hitFlash ? "#ffffff" : "#1e1b33";
        ctx.fillRect(sx - 10, bodyY - 16 + hover, 20, 18);
        ctx.fillStyle = "#3b2863";
        ctx.fillRect(sx - 7, bodyY - 14 + hover, 14, 14);
        ctx.fillStyle = hitFlash ? "#ffffff" : "#e2e8f0";
        ctx.fillRect(sx - 6, bodyY - 27 + hover, 12, 11);
        ctx.fillStyle = "#00bbf9";
        ctx.fillRect(sx - 4, bodyY - 23 + hover, 3, 3);
        ctx.fillRect(sx + 1, bodyY - 23 + hover, 3, 3);
        ctx.fillStyle = "#00f5d4";
        ctx.fillRect(sx + 11, bodyY - 28 + hover, 2, 24);
        ctx.fillRect(sx + 9, bodyY - 31 + hover, 6, 5);
        break;
      }
      case "archetype:dhampir": {
        ctx.fillStyle = hitFlash ? "#ffffff" : "#3a0b17";
        ctx.fillRect(sx - 9, bodyY - 15, 18, 17);
        ctx.fillStyle = hitFlash ? "#ffffff" : "#e9d8dc";
        ctx.fillRect(sx - 7, bodyY - 26, 14, 11);
        ctx.fillStyle = "#1b141c";
        ctx.fillRect(sx - 8, bodyY - 29, 16, 4);
        ctx.fillStyle = "#ff4d6d";
        ctx.fillRect(sx - 5, bodyY - 22, 3, 2);
        ctx.fillRect(sx + 2, bodyY - 22, 3, 2);
        break;
      }
      case "archetype:blood_noble": {
        const cape = Math.sin(nowMs * 0.012) * 1.5;
        ctx.fillStyle = hitFlash ? "#ffffff" : "#3d0513";
        ctx.fillRect(sx - 12 - cape * 0.5, bodyY - 17, 24 + cape, 20);
        ctx.fillStyle = hitFlash ? "#ffffff" : "#800f2f";
        ctx.fillRect(sx - 9, bodyY - 15, 18, 16);
        ctx.fillStyle = "#f0c674";
        ctx.fillRect(sx - 3, bodyY - 14, 6, 3);
        ctx.fillStyle = hitFlash ? "#ffffff" : "#efe5e8";
        ctx.fillRect(sx - 7, bodyY - 27, 14, 11);
        ctx.fillStyle = "#160d18";
        ctx.fillRect(sx - 8, bodyY - 30, 16, 5);
        ctx.fillStyle = "#ff1e42";
        ctx.fillRect(sx - 5, bodyY - 22, 3, 2);
        ctx.fillRect(sx + 2, bodyY - 22, 3, 2);
        break;
      }
      case "archetype:ogre_warlord": {
        ctx.fillStyle = hitFlash ? "#ffffff" : "#5a1e18";
        ctx.fillRect(sx - 21, bodyY - 32, 42, 34);
        ctx.fillStyle = hitFlash ? "#ffe6e6" : "#3d261a";
        ctx.fillRect(sx - 19, bodyY - 14, 38, 16);
        ctx.fillStyle = "#f0d9b5";
        ctx.fillRect(sx - 16, bodyY - 39, 5, 8);
        ctx.fillRect(sx + 11, bodyY - 39, 5, 8);
        ctx.fillStyle = "#ff6e40";
        ctx.fillRect(sx - 10, bodyY - 27, 5, 4);
        ctx.fillRect(sx + 5, bodyY - 27, 5, 4);
        break;
      }
      case "archetype:predator_slime": {
        const squish = Math.sin(nowMs * 0.012) * 2.5;
        ctx.fillStyle = hitFlash ? "#ffffff" : "rgba(0, 168, 232, 0.9)";
        ctx.fillRect(sx - 14 - squish, bodyY - 16 + squish, 28 + squish * 2, 18 - squish);
        ctx.fillStyle = "rgba(128, 237, 255, 0.9)";
        ctx.fillRect(sx - 9, bodyY - 13 + squish, 8, 5);
        ctx.fillStyle = "#081c2e";
        ctx.fillRect(sx - 5, bodyY - 8, 3, 3);
        ctx.fillRect(sx + 2, bodyY - 8, 3, 3);
        break;
      }
      case "archetype:demon_slime": {
        const squish = Math.sin(nowMs * 0.014) * 3;
        ctx.fillStyle = hitFlash ? "#ffffff" : "rgba(114, 9, 183, 0.92)";
        ctx.fillRect(sx - 18 - squish, bodyY - 21 + squish, 36 + squish * 2, 23 - squish);
        ctx.fillStyle = "#00f5d4";
        ctx.fillRect(sx - 11, bodyY - 16 + squish, 9, 5);
        ctx.fillStyle = "#f0c674";
        ctx.fillRect(sx - 7, bodyY - 11, 4, 4);
        ctx.fillRect(sx + 3, bodyY - 11, 4, 4);
        break;
      }
      case "archetype:vampire": {
        // Aristocratic Crimson Vampire Lord — flowing cape, high collar, pale skin, glowing crimson eyes!
        const cloakWave = Math.sin(nowMs * 0.012) * 2;
        ctx.fillStyle = hitFlash ? "#ffffff" : "#2b0710";
        ctx.fillRect(sx - 13 - cloakWave * 0.5, bodyY - 18, 26 + cloakWave, 22);
        ctx.fillStyle = hitFlash ? "#ffffff" : "#9d0208";
        ctx.fillRect(sx - 10, bodyY - 16, 20, 18);
        // High royal collar + gold clasp
        ctx.fillStyle = "#590d22";
        ctx.fillRect(sx - 12, bodyY - 25, 5, 9);
        ctx.fillRect(sx + 7, bodyY - 25, 5, 9);
        ctx.fillStyle = "#f0c674";
        ctx.fillRect(sx - 2, bodyY - 15, 4, 3);
        // Pale head & swept raven hair
        ctx.fillStyle = hitFlash ? "#ffffff" : "#f1e8eb";
        ctx.fillRect(sx - 7, bodyY - 28, 14, 12);
        ctx.fillStyle = "#120c14";
        ctx.fillRect(sx - 8, bodyY - 31, 16, 5);
        ctx.fillRect(sx - 8, bodyY - 27, 2, 5);
        ctx.fillRect(sx + 6, bodyY - 27, 2, 5);
        // Glowing crimson eyes & fangs
        ctx.fillStyle = "#ff1e42";
        ctx.fillRect(sx - 5, bodyY - 23, 3, 2);
        ctx.fillRect(sx + 2, bodyY - 23, 3, 2);
        ctx.fillStyle = "#ffffff";
        ctx.fillRect(sx - 3, bodyY - 18, 1.5, 2);
        ctx.fillRect(sx + 1.5, bodyY - 18, 1.5, 2);
        break;
      }
      case "archetype:vampire_spawn": {
        ctx.fillStyle = hitFlash ? "#ffffff" : "#6a040f";
        ctx.fillRect(sx - 9, bodyY - 15, 18, 17);
        ctx.fillStyle = hitFlash ? "#ffffff" : "#e5d4d8";
        ctx.fillRect(sx - 6, bodyY - 25, 12, 10);
        ctx.fillStyle = "#370617";
        ctx.fillRect(sx - 7, bodyY - 27, 14, 4);
        ctx.fillStyle = "#ff4d6d";
        ctx.fillRect(sx - 4, bodyY - 21, 2, 2);
        ctx.fillRect(sx + 2, bodyY - 21, 2, 2);
        break;
      }
      case "archetype:lich": {
        // Floating Arch-Lich — dark arcane robes, jagged bone crown, cyan soulfire eyes & orbiting phylactery!
        const hover = Math.sin(nowMs * 0.008) * 3;
        ctx.fillStyle = hitFlash ? "#ffffff" : "#1a142d";
        ctx.fillRect(sx - 11, bodyY - 17 + hover, 22, 20);
        ctx.fillStyle = "#3c1f6e";
        ctx.fillRect(sx - 8, bodyY - 15 + hover, 16, 16);
        ctx.fillStyle = "#00f5d4";
        ctx.fillRect(sx - 2, bodyY - 14 + hover, 4, 14);
        // Skull + bone crown
        ctx.fillStyle = hitFlash ? "#ffffff" : "#dde5e8";
        ctx.fillRect(sx - 6, bodyY - 28 + hover, 12, 11);
        ctx.fillStyle = "#f0c674";
        ctx.fillRect(sx - 7, bodyY - 32 + hover, 14, 4);
        ctx.fillRect(sx - 7, bodyY - 35 + hover, 3, 3);
        ctx.fillRect(sx - 1, bodyY - 36 + hover, 3, 4);
        ctx.fillRect(sx + 4, bodyY - 35 + hover, 3, 3);
        // Cyan soulfire eyes
        ctx.fillStyle = "#00f5d4";
        ctx.fillRect(sx - 4, bodyY - 24 + hover, 3, 3);
        ctx.fillRect(sx + 1, bodyY - 24 + hover, 3, 3);
        // Orbiting Phylactery gem
        const orbX = sx + Math.cos(nowMs * 0.006) * 16;
        const orbY = bodyY - 16 + Math.sin(nowMs * 0.006) * 6;
        ctx.fillStyle = "#00f5d4";
        ctx.beginPath();
        ctx.arc(orbX, orbY, 3.5, 0, Math.PI * 2);
        ctx.fill();
        break;
      }
      case "archetype:skeleton": {
        // Death Knight thrall
        ctx.fillStyle = hitFlash ? "#ffffff" : "#262c36";
        ctx.fillRect(sx - 9, bodyY - 14, 18, 16);
        ctx.fillStyle = "#c9d1d9";
        ctx.fillRect(sx - 6, bodyY - 11, 12, 8);
        ctx.fillStyle = hitFlash ? "#ffffff" : "#dce4ec";
        ctx.fillRect(sx - 6, bodyY - 25, 12, 11);
        ctx.fillStyle = "#00f5d4";
        ctx.fillRect(sx - 4, bodyY - 21, 3, 2);
        ctx.fillRect(sx + 1, bodyY - 21, 3, 2);
        break;
      }
      case "archetype:slime": {
        const squish = Math.sin(nowMs * 0.01) * 2;
        ctx.fillStyle = hitFlash ? "#ffffff" : "rgba(64, 196, 255, 0.85)";
        ctx.fillRect(sx - 11 - squish, bodyY - 12 + squish, 22 + squish * 2, 14 - squish);
        ctx.fillStyle = "rgba(180, 240, 255, 0.9)";
        ctx.fillRect(sx - 7, bodyY - 10 + squish, 6, 4);
        ctx.fillStyle = "#0d2b45";
        ctx.fillRect(sx - 4, bodyY - 6, 2, 3);
        ctx.fillRect(sx + 2, bodyY - 6, 2, 3);
        break;
      }
      default: {
        ctx.fillStyle = hitFlash ? "#ffffff" : "#3b6ea5";
        ctx.fillRect(sx - 8, bodyY - 12, 16, 14);
        ctx.fillStyle = hitFlash ? "#ffffff" : "#e8be9e";
        ctx.fillRect(sx - 7, bodyY - 24, 14, 12);
        ctx.fillStyle = "#3d291a";
        ctx.fillRect(sx - 7, bodyY - 26, 14, 4);
        ctx.fillStyle = "#1f2328";
        ctx.fillRect(sx - 4, bodyY - 20, 2, 3);
        ctx.fillRect(sx + 2, bodyY - 20, 2, 3);
        break;
      }
    }

    const topOffset = ent.archetype === "dragon" ? 44 : ent.archetype === "ogre_warlord" ? 46 : ent.archetype === "hobgoblin" ? 36 : 30;
    const hpRatio = ent.maxHp > 0 ? Math.max(0, Math.min(1, ent.hp / ent.maxHp)) : 1;
    const barW = ent.archetype === "dragon" ? 56 : ent.archetype === "ogre_warlord" ? 48 : ent.archetype === "hobgoblin" ? 40 : 30;
    ctx.fillStyle = "rgba(0,0,0,0.65)";
    ctx.fillRect(sx - barW / 2, bodyY - topOffset + 4, barW, 4);
    ctx.fillStyle = hpRatio > 0.5 ? "#3fb950" : hpRatio > 0.25 ? "#d29922" : "#f85149";
    ctx.fillRect(sx - barW / 2, bodyY - topOffset + 4, Math.round(barW * hpRatio), 4);

    ctx.font = "11px ui-monospace, monospace";
    ctx.textAlign = "center";
    ctx.fillStyle =
      ent.archetype === "vampire" || ent.archetype === "blood_noble" || ent.archetype === "dhampir"
        ? "#ff4d6d"
        : ent.archetype === "lich" || ent.archetype === "bone_mage" || ent.archetype === "lesser_undead"
          ? "#00f5d4"
          : ent.archetype === "demon_slime"
            ? "#c77dff"
            : ent.archetype === "hobgoblin" || ent.archetype === "ogre_warlord"
              ? "#ff9e80"
              : isOwned && !isSelf
                ? "#79c0ff"
                : "#ffffff";
    const depthTag = ent.depth >= 2 ? " [D2]" : ent.depth === 1 ? " [D1]" : "";
    const suffix = ent.aiGoal ? ` (${ent.aiGoal.toUpperCase()})` : ` [${Math.floor(ent.anima)}A]`;
    ctx.fillText(`${ent.name}${depthTag}${suffix}`, sx, bodyY - topOffset - 1);
  }

  private emoteLabel(key: string): string {
    switch (key) {
      case "goblin_flee": return "FLEE!";
      case "goblin_dodge": return "DODGE!";
      case "goblin_gossip": return "GOSSIP...";
      case "goblin_fed": return "+TRUST (FED)";
      case "goblin_spared": return "+TRUST (SPARED)";
      case "goblin_terrified": return "DRAGON!!";
      case "goblin_barter": return "SHARED INTEL";
      default: return key.toUpperCase();
    }
  }

  private emoteColor(key: string): string {
    switch (key) {
      case "goblin_flee":
      case "goblin_terrified": return "#ff7b72";
      case "goblin_dodge": return "#58a6ff";
      case "goblin_gossip": return "#d29922";
      case "goblin_fed":
      case "goblin_spared":
      case "goblin_barter": return "#7ee787";
      default: return "#58a6ff";
    }
  }
}
