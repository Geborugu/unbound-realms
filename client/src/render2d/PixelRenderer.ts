import {
  ClientEntity,
  isEntityOwnedBy,
  isFollowerOwnedBy,
  RevealedIntelPin,
  WorldState,
} from "../net/SocketClient";
import { TelegraphDto, WorldItemDto } from "../protocol";
import { PixelArtAtlas } from "./PixelArtAtlas";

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
  private lightTiles: { tx: number; ty: number; kind: "fire" | "totem" | "gold" }[] = [];
  private readonly atlas = new PixelArtAtlas();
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

    const getG = (x: number, y: number): number =>
      x < 0 || y < 0 || x >= size || y >= size ? -1 : groundLayer[y * size + x];
    const hash = (x: number, y: number, seed = 1): number =>
      Math.abs(Math.imul(x * 73856093 ^ y * 19349663 ^ seed * 83492791, 2654435761)) >>> 0;

    this.waterTiles = [];
    for (let ty = 0; ty < size; ty++) {
      for (let tx = 0; tx < size; tx++) {
        const tid = groundLayer[ty * size + tx];
        const px = tx * TILE_PX;
        const py = ty * TILE_PX;
        const h = hash(tx, ty, floor + 10);

        if (tid === 0 && floor > 0) {
          // Starlit midnight void sky for upper-story Nazarick builds
          octx.fillStyle = "#060910";
          octx.fillRect(px, py, TILE_PX, TILE_PX);
          octx.strokeStyle = "rgba(88, 166, 255, 0.06)";
          octx.strokeRect(px + 0.5, py + 0.5, TILE_PX - 1, TILE_PX - 1);
          if (h % 9 === 0) {
            octx.fillStyle = h % 27 === 0 ? "rgba(240, 210, 145, 0.55)" : "rgba(180, 210, 255, 0.40)";
            octx.fillRect(px + (h % 26) + 2, py + ((h >>> 5) % 26) + 2, 2, 2);
          }
        } else if (tid === 0 && floor < 0) {
          octx.fillStyle = "#1c2128";
          octx.fillRect(px, py, TILE_PX, TILE_PX);
        } else if (tid === 2 && floor === 0) {
          // Water with 4-neighbor shoreline banks & depth shading (Resurrect 64)
          this.waterTiles.push({ tx, ty });
          const nLand = getG(tx, ty - 1) !== 2 && getG(tx, ty - 1) !== -1;
          const sLand = getG(tx, ty + 1) !== 2 && getG(tx, ty + 1) !== -1;
          const wLand = getG(tx - 1, ty) !== 2 && getG(tx - 1, ty) !== -1;
          const eLand = getG(tx + 1, ty) !== 2 && getG(tx + 1, ty) !== -1;
          const nearShore = nLand || sLand || wLand || eLand;
          octx.fillStyle = nearShore ? "#3c5e8b" : "#253a5e";
          octx.fillRect(px, py, TILE_PX, TILE_PX);
          if (!nearShore && h % 3 === 0) {
            octx.fillStyle = "#172038";
            octx.fillRect(px + (h % 18) + 2, py + ((h >>> 4) % 18) + 4, 10, 2);
          }
          // Shoreline mud/sand bank + crisp foam edge
          if (nLand) {
            octx.fillStyle = "#602c2c"; octx.fillRect(px, py, TILE_PX, 4);
            octx.fillStyle = "#a4dddb"; octx.fillRect(px, py + 4, TILE_PX, 2);
          }
          if (sLand) {
            octx.fillStyle = "#602c2c"; octx.fillRect(px, py + TILE_PX - 4, TILE_PX, 4);
            octx.fillStyle = "rgba(164, 221, 219, 0.5)"; octx.fillRect(px, py + TILE_PX - 6, TILE_PX, 2);
          }
          if (wLand) {
            octx.fillStyle = "#602c2c"; octx.fillRect(px, py, 4, TILE_PX);
            octx.fillStyle = "#a4dddb"; octx.fillRect(px + 4, py, 2, TILE_PX);
          }
          if (eLand) {
            octx.fillStyle = "#602c2c"; octx.fillRect(px + TILE_PX - 4, py, 4, TILE_PX);
            octx.fillStyle = "rgba(164, 221, 219, 0.5)"; octx.fillRect(px + TILE_PX - 6, py, 2, TILE_PX);
          }
        } else if (tid === 3) {
          // Dirt crossroads with pixel-dithered grass fringes (Resurrect 64)
          octx.fillStyle = (tx + ty) % 2 === 0 ? "#7a4841" : "#6e403a";
          octx.fillRect(px, py, TILE_PX, TILE_PX);
          octx.fillStyle = "#4d2b32";
          if (h % 2 === 0) octx.fillRect(px + (h % 24) + 2, py + ((h >>> 5) % 24) + 2, 4, 2);
          if (h % 5 === 0) {
            octx.fillStyle = "#ad7757";
            octx.fillRect(px + ((h >>> 3) % 22) + 4, py + ((h >>> 7) % 22) + 4, 2, 2);
          }
          // Soft grass-edge autotile dither
          octx.fillStyle = "#25562e";
          if (getG(tx, ty - 1) === 1) {
            for (let i = 0; i < TILE_PX; i += 6) octx.fillRect(px + i, py, 3, (hash(tx * 8 + i, ty, 3) % 2) * 2 + 2);
          }
          if (getG(tx, ty + 1) === 1) {
            for (let i = 2; i < TILE_PX; i += 6) octx.fillRect(px + i, py + TILE_PX - 3, 3, 3);
          }
          if (getG(tx - 1, ty) === 1) {
            for (let i = 0; i < TILE_PX; i += 6) octx.fillRect(px, py + i, 3, 3);
          }
          if (getG(tx + 1, ty) === 1) {
            for (let i = 2; i < TILE_PX; i += 6) octx.fillRect(px + TILE_PX - 3, py + i, 3, 3);
          }
        } else if (tid === 4) {
          // Detailed oak floorboards + 2.5D joist drop-edge over void (Resurrect 64)
          octx.fillStyle = (tx + ty) % 2 === 0 ? "#884b2b" : "#7d4427";
          octx.fillRect(px, py, TILE_PX, TILE_PX);
          octx.fillStyle = "#4d2b32";
          octx.fillRect(px, py + 7, TILE_PX, 2);
          octx.fillRect(px, py + 15, TILE_PX, 2);
          octx.fillRect(px, py + 23, TILE_PX, 2);
          octx.fillRect(px, py + 31, TILE_PX, 1);
          octx.fillStyle = "#be772b";
          octx.fillRect(px + 2, py + 2, 12, 2);
          octx.fillRect(px + 14, py + 10, 14, 2);
          octx.fillRect(px + 4, py + 18, 16, 2);
          octx.fillRect(px + 12, py + 26, 14, 2);
          // Nail pixels
          octx.fillStyle = "#2e222f";
          const seamX = (ty % 2) * 14 + 8;
          octx.fillRect(px + seamX, py + 2, 2, 2);
          octx.fillRect(px + seamX, py + 10, 2, 2);
          octx.fillRect(px + ((seamX + 12) % 26) + 2, py + 18, 2, 2);
          // 2.5D underside joist trim when overlooking upper-floor void
          if (floor > 0 && getG(tx, ty + 1) === 0) {
            octx.fillStyle = "#341c27";
            octx.fillRect(px, py + TILE_PX - 6, TILE_PX, 6);
            octx.fillStyle = "#2e222f";
            octx.fillRect(px, py + TILE_PX - 2, TILE_PX, 2);
            octx.fillStyle = "#602c2c";
            octx.fillRect(px + 4, py + TILE_PX - 6, 4, 4);
            octx.fillRect(px + 24, py + TILE_PX - 6, 4, 4);
          }
        } else if (tid === 5) {
          // Chiseled dungeon flagstones with mortar seams & subtle sheen (Resurrect 64)
          octx.fillStyle = "#1d1722";
          octx.fillRect(px, py, TILE_PX, TILE_PX);
          const shade = h % 2 === 0 ? "#3e3546" : "#362e3d";
          octx.fillStyle = shade;
          octx.fillRect(px + 1, py + 1, 14, 14);
          octx.fillRect(px + 17, py + 1, 14, 14);
          octx.fillRect(px + 1, py + 17, 14, 14);
          octx.fillRect(px + 17, py + 17, 14, 14);
          octx.fillStyle = "#625565";
          octx.fillRect(px + 2, py + 2, 12, 2);
          octx.fillRect(px + 18, py + 18, 12, 2);
          if (h % 13 === 0) {
            octx.fillStyle = "#25562e";
            octx.fillRect(px + 2, py + 14, 4, 3);
          }
        } else {
          // Rich dark-fantasy emerald grass with tufts & wildflowers (Resurrect 64)
          octx.fillStyle = (tx + ty) % 2 === 0 ? "#25562e" : "#214b2a";
          octx.fillRect(px, py, TILE_PX, TILE_PX);
          if (h % 3 === 0) {
            octx.fillStyle = "#468232";
            octx.fillRect(px + (h % 20) + 4, py + ((h >>> 4) % 20) + 4, 2, 4);
            octx.fillRect(px + (h % 20) + 8, py + ((h >>> 4) % 20) + 6, 2, 3);
          }
          if (h % 5 === 0) {
            octx.fillStyle = "#19332d";
            octx.fillRect(px + ((h >>> 2) % 22) + 4, py + ((h >>> 6) % 22) + 4, 4, 2);
          }
          if (h % 29 === 0) {
            octx.fillStyle = h % 58 === 0 ? "#e8c170" : "#c7dcd0";
            octx.fillRect(px + (h % 22) + 5, py + ((h >>> 5) % 22) + 5, 2, 2);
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
          if (opts.buildType === "stairs_up" || opts.buildType === "stairs_down") {
            const destFloor = opts.buildType === "stairs_up" ? state.viewedFloor + 1 : state.viewedFloor - 1;
            if (destFloor < -2 || destFloor > 2) {
              valid = false;
            } else {
              const destGround = state.layers.get(destFloor * 2);
              const destStruct = state.layers.get(destFloor * 2 + 1);
              if (destGround && destGround[idx] === 4) valid = false;
              if (destStruct && destStruct[idx] !== 0 && !(destFloor < 0 && destStruct[idx] === 110)) valid = false;
            }
          }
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

    this.lightTiles.length = 0;
    for (let ty = minTy; ty <= maxTy; ty++) {
      for (let tx = minTx; tx <= maxTx; tx++) {
        const tid = structLayer[ty * size + tx];
        if (tid === 0) continue;
        if (tid === 105) this.lightTiles.push({ tx, ty, kind: "fire" });
        else if (tid === 113) this.lightTiles.push({ tx, ty, kind: "totem" });
        else if (tid === 114) this.lightTiles.push({ tx, ty, kind: "gold" });
        const px = originX + tx * TILE_PX;
        const py = originY + ty * TILE_PX;
        z1Items.push({
          sortY: tid === 111 || tid === 112 || tid === 107 || tid === 109 ? ty - 0.1 : ty + 0.9,
          draw: () => this.drawZ1Tile(ctx, tid, px, py, nowMs, structLayer, tx, ty, size),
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
      const gear = isSelf
        ? { weapon: state.equippedWeapon, armor: state.equippedArmor }
        : (() => {
            const mind = state.aiMinds.find((m) => m.id === ent.id);
            return mind ? { weapon: mind.weapon ?? null, armor: mind.armor ?? null } : null;
          })();
      if (ent.renderZ >= 1.8) {
        flyingEntities.push(ent);
      } else {
        z1Items.push({
          sortY: ent.renderY,
          draw: () => this.drawEntity(ctx, ent, originX, originY, isSelf, isOwned, isAutoTarget, isSelected, isHovered, nowMs, gear),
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
      const gear = isSelf
        ? { weapon: state.equippedWeapon, armor: state.equippedArmor }
        : null;
      this.drawEntity(
        ctx, ent, originX, originY, isSelf, isOwned,
        state.autoTargetId === ent.id, isSelected, opts.hoveredEntityId === ent.id, nowMs, gear
      );
    }

    // Dynamic ambient light halos (campfires, claim totems, gold veins) + floor-themed vignette
    if (this.lightTiles.length > 0) {
      ctx.save();
      ctx.globalCompositeOperation = "lighter";
      for (const lt of this.lightTiles) {
        const lx = originX + (lt.tx + 0.5) * TILE_PX;
        const ly = originY + (lt.ty + 0.5) * TILE_PX;
        if (lt.kind === "fire") {
          const r = 74 + Math.sin(nowMs * 0.011 + lt.tx * 2.1) * 7;
          const grad = ctx.createRadialGradient(lx, ly, 4, lx, ly, r);
          grad.addColorStop(0, "rgba(255, 185, 75, 0.24)");
          grad.addColorStop(0.5, "rgba(235, 110, 30, 0.09)");
          grad.addColorStop(1, "rgba(0, 0, 0, 0)");
          ctx.fillStyle = grad;
          ctx.fillRect(lx - r, ly - r, r * 2, r * 2);
        } else if (lt.kind === "totem") {
          const r = 52 + Math.sin(nowMs * 0.005 + lt.ty) * 5;
          const grad = ctx.createRadialGradient(lx, ly, 3, lx, ly, r);
          grad.addColorStop(0, "rgba(126, 231, 135, 0.18)");
          grad.addColorStop(1, "rgba(0, 0, 0, 0)");
          ctx.fillStyle = grad;
          ctx.fillRect(lx - r, ly - r, r * 2, r * 2);
        } else if (lt.kind === "gold") {
          if (Math.sin(nowMs * 0.004 + lt.tx * 3.3 + lt.ty * 1.7) > 0.35) {
            const r = 24;
            const grad = ctx.createRadialGradient(lx, ly, 2, lx, ly, r);
            grad.addColorStop(0, "rgba(255, 223, 93, 0.18)");
            grad.addColorStop(1, "rgba(0, 0, 0, 0)");
            ctx.fillStyle = grad;
            ctx.fillRect(lx - r, ly - r, r * 2, r * 2);
          }
        }
      }
      ctx.restore();
    }

    // Subtle atmospheric edge vignette tinted per vertical realm
    ctx.save();
    const vig = ctx.createRadialGradient(w / 2, h / 2, Math.min(w, h) * 0.36, w / 2, h / 2, Math.max(w, h) * 0.72);
    vig.addColorStop(0, "rgba(0, 0, 0, 0)");
    vig.addColorStop(
      1,
      state.viewedFloor < 0
        ? "rgba(8, 12, 26, 0.42)"
        : state.viewedFloor > 0
          ? "rgba(6, 10, 22, 0.38)"
          : "rgba(5, 8, 10, 0.28)"
    );
    ctx.fillStyle = vig;
    ctx.fillRect(0, 0, w, h);
    ctx.restore();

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
    const sprite = this.atlas.getItemSprite(item.key);

    if (item.key === "anima_orb") {
      const pulse = 0.65 + 0.35 * Math.sin(nowMs * 0.01);
      ctx.fillStyle = `rgba(240, 198, 116, ${pulse * 0.35})`;
      ctx.beginPath();
      ctx.arc(sx, sy - 3 + bob, 12, 0, Math.PI * 2);
      ctx.fill();
    } else if (item.key === "memory_shard") {
      const pulse = 0.55 + 0.35 * Math.sin(nowMs * 0.008);
      ctx.fillStyle = `rgba(188, 140, 255, ${pulse * 0.35})`;
      ctx.beginPath();
      ctx.arc(sx, sy - 3 + bob, 13, 0, Math.PI * 2);
      ctx.fill();
    } else if (item.key === "follower_corpse") {
      const pulse = 0.55 + 0.45 * Math.sin(nowMs * 0.008);
      ctx.strokeStyle = `rgba(240, 198, 116, ${pulse})`;
      ctx.lineWidth = 2;
      ctx.beginPath();
      ctx.arc(sx, sy, 15, 0, Math.PI * 2);
      ctx.stroke();
    } else {
      ctx.fillStyle = "rgba(0,0,0,0.34)";
      ctx.beginPath();
      ctx.ellipse(sx, sy + 4, 8, 3.5, 0, 0, Math.PI * 2);
      ctx.fill();
    }

    if (sprite) {
      ctx.drawImage(
        sprite,
        Math.round(sx - sprite.width / 2),
        Math.round(sy - sprite.height / 2 - (item.key === "follower_corpse" ? 2 : 3 - bob))
      );
    }

    if (item.key === "anima_orb" && item.anima) {
      ctx.font = "bold 10px ui-monospace, monospace";
      ctx.textAlign = "center";
      ctx.fillStyle = "#000000";
      ctx.fillText(`+${item.anima} Anima`, sx + 1, sy - 14 + bob);
      ctx.fillStyle = "#f0c674";
      ctx.fillText(`+${item.anima} Anima`, sx, sy - 15 + bob);
    } else if (item.key === "follower_corpse") {
      ctx.font = "bold 10px ui-monospace, monospace";
      ctx.textAlign = "center";
      const txt = `[G] REVIVE (${item.anima ?? 50} Anima)`;
      const tw = ctx.measureText(txt).width + 8;
      ctx.fillStyle = "rgba(20, 14, 8, 0.92)";
      ctx.fillRect(sx - tw / 2, sy - 30, tw, 15);
      ctx.strokeStyle = "#f0c674";
      ctx.lineWidth = 1;
      ctx.strokeRect(sx - tw / 2, sy - 30, tw, 15);
      ctx.fillStyle = "#f0c674";
      ctx.fillText(txt, sx, sy - 19);
    } else if (item.key === "loot_bag") {
      ctx.font = "bold 10px ui-monospace, monospace";
      ctx.textAlign = "center";
      const txt = item.label || "Loot Bag";
      ctx.fillStyle = "#000000";
      ctx.fillText(txt, sx + 1, sy - 15 + bob);
      ctx.fillStyle = "#f0c674";
      ctx.fillText(txt, sx, sy - 16 + bob);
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
    nowMs: number,
    structLayer: Uint16Array,
    tx: number,
    ty: number,
    size: number
  ): void {
    const getS = (x: number, y: number): number =>
      x < 0 || y < 0 || x >= size || y >= size ? 0 : structLayer[y * size + x];
    const isWallLike = (t: number): boolean =>
      t === 104 || t === 106 || t === 107 || t === 108 || t === 109;

    switch (tileId) {
      case 101: {
        // Pine / Oak pixel tree with grounded shadow & gentle wind sway
        const frames = this.atlas.getPropFrames("tree");
        if (frames) {
          const sp = frames[(tx * 3 + ty * 7) % frames.length];
          const sway = Math.round(Math.sin(nowMs * 0.0018 + tx * 0.9 + ty * 0.6) * 0.8);
          ctx.fillStyle = "rgba(0,0,0,0.32)";
          ctx.beginPath();
          ctx.ellipse(px + 16, py + 28, 12, 5, 0, 0, Math.PI * 2);
          ctx.fill();
          ctx.drawImage(sp, Math.round(px + (TILE_PX - sp.width) / 2) + sway, Math.round(py + TILE_PX - sp.height));
        }
        break;
      }
      case 102: {
        const sp = this.atlas.getPropFrames("boulder")?.[0];
        if (sp) {
          ctx.fillStyle = "rgba(0,0,0,0.28)";
          ctx.beginPath();
          ctx.ellipse(px + 16, py + 27, 13, 5, 0, 0, Math.PI * 2);
          ctx.fill();
          ctx.drawImage(sp, Math.round(px + (TILE_PX - sp.width) / 2), Math.round(py + TILE_PX - sp.height - 2));
        }
        break;
      }
      case 104: {
        // Autotiled Timber Palisade Wall with top parapet cap & south shadow
        const n = isWallLike(getS(tx, ty - 1));
        const s = isWallLike(getS(tx, ty + 1));
        const wConn = isWallLike(getS(tx - 1, ty));
        const eConn = isWallLike(getS(tx + 1, ty));
        const x0 = wConn ? 0 : 2;
        const x1 = eConn ? TILE_PX : TILE_PX - 2;
        const y0 = n ? 0 : 2;

        // Ground shadow south of exposed wall base
        if (!s) {
          ctx.fillStyle = "rgba(0,0,0,0.32)";
          ctx.fillRect(px + x0, py + TILE_PX - 2, x1 - x0, 5);
        }
        // Dark outer timber frame (Resurrect 64)
        ctx.fillStyle = "#341c27";
        ctx.fillRect(px + x0, py + y0, x1 - x0, TILE_PX - y0);
        // Front vertical log face
        ctx.fillStyle = "#7a4841";
        ctx.fillRect(px + x0 + 1, py + 12, x1 - x0 - 2, TILE_PX - 13);
        ctx.fillStyle = "#602c2c";
        for (let lx = x0 + 5; lx < x1 - 3; lx += 7) {
          ctx.fillRect(px + lx, py + 12, 2, TILE_PX - 13);
        }
        // Parapet top cap
        ctx.fillStyle = "#ad7757";
        ctx.fillRect(px + x0 + 1, py + y0 + 1, x1 - x0 - 2, 11 - y0);
        ctx.fillStyle = "#c09473";
        ctx.fillRect(px + x0 + 2, py + y0 + 2, x1 - x0 - 4, 3);
        // Iron corner rivets
        ctx.fillStyle = "#9babb2";
        if (!wConn && !n) ctx.fillRect(px + 4, py + 5, 2, 2);
        if (!eConn && !n) ctx.fillRect(px + TILE_PX - 6, py + 5, 2, 2);
        break;
      }
      case 105: {
        // 3-frame animated stone-ring campfire
        const frames = this.atlas.getPropFrames("campfire");
        if (frames) {
          const idx = Math.floor(nowMs * 0.008 + tx + ty) % frames.length;
          const sp = frames[idx];
          ctx.fillStyle = "rgba(0,0,0,0.3)";
          ctx.beginPath();
          ctx.ellipse(px + 16, py + 26, 11, 4, 0, 0, Math.PI * 2);
          ctx.fill();
          ctx.drawImage(sp, Math.round(px + (TILE_PX - sp.width) / 2), Math.round(py + TILE_PX - sp.height - 2));
        }
        break;
      }
      case 106: {
        ctx.fillStyle = "#26160b";
        ctx.fillRect(px, py, TILE_PX, TILE_PX);
        ctx.fillStyle = "#6e4220";
        ctx.fillRect(px + 3, py + 2, TILE_PX - 6, TILE_PX - 4);
        ctx.fillStyle = "#8c572b";
        ctx.fillRect(px + 5, py + 4, 8, TILE_PX - 8);
        ctx.fillRect(px + 17, py + 4, 10, TILE_PX - 8);
        ctx.fillStyle = "#454c54";
        ctx.fillRect(px + 3, py + 8, TILE_PX - 6, 3);
        ctx.fillRect(px + 3, py + 21, TILE_PX - 6, 3);
        ctx.fillStyle = "#f0c674";
        ctx.fillRect(px + 22, py + 15, 4, 4);
        break;
      }
      case 107: {
        ctx.fillStyle = "#3b2312";
        ctx.fillRect(px, py, 5, TILE_PX);
        ctx.fillRect(px + TILE_PX - 5, py, 5, TILE_PX);
        ctx.fillStyle = "#8a5a32";
        ctx.fillRect(px + 1, py + 2, 3, TILE_PX - 4);
        ctx.fillRect(px + TILE_PX - 4, py + 2, 3, TILE_PX - 4);
        break;
      }
      case 108: {
        ctx.fillStyle = "#2b3138";
        ctx.fillRect(px, py, TILE_PX, TILE_PX);
        ctx.fillStyle = "#11161d";
        ctx.fillRect(px + 2, py + 6, TILE_PX - 4, TILE_PX - 8);
        ctx.fillStyle = "#586069";
        ctx.fillRect(px, py, TILE_PX, 6);
        ctx.fillStyle = "#8b949e";
        for (let bx = 5; bx < TILE_PX - 4; bx += 7) {
          ctx.fillRect(px + bx, py + 6, 3, TILE_PX - 9);
        }
        ctx.fillStyle = "#3d444d";
        ctx.fillRect(px + 2, py + 14, TILE_PX - 4, 3);
        ctx.fillStyle = "#f0c674";
        ctx.fillRect(px + 14, py + 14, 4, 4);
        break;
      }
      case 109: {
        ctx.fillStyle = "#484f58";
        ctx.fillRect(px, py, TILE_PX, 5);
        ctx.fillStyle = "#6e7681";
        ctx.fillRect(px, py + TILE_PX - 4, TILE_PX, 4);
        break;
      }
      case 110: {
        // 2.5D Dungeon Rock with exposed southern cliff face (Resurrect 64)
        const southTile = getS(tx, ty + 1);
        const southOpen = southTile !== 110 && southTile !== 114;
        ctx.fillStyle = "#1d1722";
        ctx.fillRect(px, py, TILE_PX, TILE_PX);
        ctx.fillStyle = "#2e222f";
        ctx.fillRect(px + 1, py + 1, TILE_PX - 2, southOpen ? 16 : TILE_PX - 2);
        ctx.fillStyle = "#3e3546";
        ctx.fillRect(px + 4, py + 3, 12, 6);
        ctx.fillRect(px + 19, py + 7, 9, 5);
        if (southOpen) {
          // Chiseled vertical cliff face facing the corridor/room below
          ctx.fillStyle = "#625565";
          ctx.fillRect(px, py + 16, TILE_PX, 16);
          ctx.fillStyle = "#7f708a";
          ctx.fillRect(px + 2, py + 16, 12, 5);
          ctx.fillRect(px + 16, py + 16, 14, 4);
          ctx.fillStyle = "#493d50";
          ctx.fillRect(px + 4, py + 23, 10, 6);
          ctx.fillRect(px + 18, py + 24, 11, 5);
          ctx.fillStyle = "rgba(0,0,0,0.42)";
          ctx.fillRect(px, py + TILE_PX, TILE_PX, 6);
        } else if (((tx * 7 + ty * 13) | 0) % 13 === 0) {
          ctx.fillStyle = "#de9e41";
          ctx.fillRect(px + 19, py + 17, 4, 3);
        }
        break;
      }
      case 111: {
        // Descending stone dungeon stairs
        ctx.fillStyle = "#0b141f";
        ctx.fillRect(px + 1, py + 1, TILE_PX - 2, TILE_PX - 2);
        ctx.strokeStyle = "#486580";
        ctx.lineWidth = 2;
        ctx.strokeRect(px + 2, py + 2, TILE_PX - 4, TILE_PX - 4);
        ctx.fillStyle = "#325370";
        ctx.fillRect(px + 4, py + 5, TILE_PX - 8, 5);
        ctx.fillStyle = "#264057";
        ctx.fillRect(px + 6, py + 12, TILE_PX - 12, 5);
        ctx.fillStyle = "#1a2d3d";
        ctx.fillRect(px + 8, py + 19, TILE_PX - 16, 5);
        ctx.font = "bold 11px ui-monospace, monospace";
        ctx.textAlign = "center";
        ctx.fillStyle = "#4cc9f0";
        ctx.fillText("▼", px + 16, py + 15);
        break;
      }
      case 112: {
        // Ascending timber stairs
        ctx.fillStyle = "#291e10";
        ctx.fillRect(px + 1, py + 1, TILE_PX - 2, TILE_PX - 2);
        ctx.strokeStyle = "#c9973e";
        ctx.lineWidth = 2;
        ctx.strokeRect(px + 2, py + 2, TILE_PX - 4, TILE_PX - 4);
        ctx.fillStyle = "#a36c3e";
        ctx.fillRect(px + 4, py + 20, TILE_PX - 8, 5);
        ctx.fillStyle = "#8a5a32";
        ctx.fillRect(px + 6, py + 13, TILE_PX - 12, 5);
        ctx.fillStyle = "#6e4626";
        ctx.fillRect(px + 8, py + 6, TILE_PX - 16, 5);
        ctx.font = "bold 11px ui-monospace, monospace";
        ctx.textAlign = "center";
        ctx.fillStyle = "#ffdf5d";
        ctx.fillText("▲", px + 16, py + 19);
        break;
      }
      case 113: {
        const sp = this.atlas.getPropFrames("claim_totem")?.[0];
        if (sp) {
          const pulse = 0.65 + 0.35 * Math.sin(nowMs * 0.008);
          ctx.fillStyle = `rgba(126, 231, 135, ${pulse * 0.25})`;
          ctx.beginPath();
          ctx.arc(px + 16, py + 16, 16, 0, Math.PI * 2);
          ctx.fill();
          ctx.fillStyle = "rgba(0,0,0,0.32)";
          ctx.beginPath();
          ctx.ellipse(px + 16, py + 28, 11, 4, 0, 0, Math.PI * 2);
          ctx.fill();
          ctx.drawImage(sp, Math.round(px + (TILE_PX - sp.width) / 2), Math.round(py + TILE_PX - sp.height - 1));
        }
        break;
      }
      case 114: {
        const sp = this.atlas.getPropFrames("gold_vein")?.[0];
        if (sp) ctx.drawImage(sp, px, py);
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
    nowMs: number,
    gear: { weapon: string | null; armor: string | null } | null = null
  ): void {
    const sx = originX + ent.renderX * TILE_PX;
    const sy = originY + ent.renderY * TILE_PX;
    const radiusPx = ent.radius * TILE_PX;

    const altitude = Math.max(0, ent.renderZ - 1.0);
    const liftPx = altitude * 24;
    const moving = ent.state.includes("move") || ent.state.includes("fly");
    const bob = moving
      ? Math.sin(nowMs * 0.014 + ent.id) * (altitude > 0 ? 4 : 1.5)
      : ent.archetype === "lich" || ent.archetype === "bone_mage"
        ? Math.sin(nowMs * 0.008 + ent.id) * 2.5
        : ent.state === "windup"
          ? -3
          : 0;
    const lungeX = ent.state === "windup" ? Math.cos(ent.yaw) * 4 : 0;
    const lungeY = ent.state === "windup" ? Math.sin(ent.yaw) * 4 : 0;

    // Pulsing Overdrive Passive Aura (Vampire crimson mist, Lich cyan soulfire)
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
    ctx.fillStyle = "rgba(0, 0, 0, 0.38)";
    ctx.beginPath();
    ctx.ellipse(sx, sy + 2, radiusPx * (1 - altitude * 0.1), radiusPx * 0.52, 0, 0, Math.PI * 2);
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
        ? "rgba(126, 231, 135, 0.48)"
        : isOwned
          ? "rgba(64, 196, 255, 0.55)"
          : "rgba(255, 255, 255, 0.18)";
      ctx.lineWidth = 1.2;
      ctx.beginPath();
      ctx.arc(sx, sy, radiusPx, 0, Math.PI * 2);
      ctx.stroke();
    }

    const bodyX = sx + lungeX;
    const bodyY = sy - liftPx + bob + lungeY;
    const hitFlash = nowMs < ent.hitFlashUntilMs;
    const facingLeft = Math.cos(ent.yaw) < -0.1;

    // Select crisp pre-baked pixel sprite
    let spriteKey = ent.archetype;
    if (spriteKey === "goblin" && (ent.aiGoal === "ally" || isOwned)) {
      spriteKey = "goblin_ally";
    }
    const anim = this.atlas.getEntitySprite(spriteKey);
    const frameSpeed = ent.archetype === "dragon" ? 0.008 : moving ? 0.011 : 0.003;
    const frameIdx =
      anim.frames.length > 1 && (moving || ent.archetype === "dragon" || ent.archetype.includes("slime"))
        ? Math.floor(nowMs * frameSpeed + ent.id) % anim.frames.length
        : 0;
    const pair = anim.frames[frameIdx];
    const drawImg = hitFlash
      ? facingLeft ? pair.flashLeft : pair.flashRight
      : facingLeft ? pair.left : pair.right;

    ctx.drawImage(
      drawImg,
      Math.round(bodyX - anim.anchorX),
      Math.round(bodyY - anim.anchorY)
    );

    // Paperdoll Gear Overlays (Armor + Weapon) for Players & Armed Wild Mobs!
    if (gear?.armor) {
      const aSp = this.atlas.getGearSprite(gear.armor);
      if (aSp) {
        const img = facingLeft ? aSp.left : aSp.right;
        ctx.drawImage(img, Math.round(bodyX - img.width / 2), Math.round(bodyY - anim.anchorY + 14));
      }
    }
    if (gear?.weapon) {
      const wSp = this.atlas.getGearSprite(gear.weapon);
      if (wSp) {
        const img = facingLeft ? wSp.left : wSp.right;
        const sideOffset = facingLeft ? -11 : 11;
        const swing = ent.state === "windup" ? -4 : 0;
        ctx.drawImage(
          img,
          Math.round(bodyX + sideOffset - img.width / 2),
          Math.round(bodyY - 26 + swing)
        );
      }
    }

    // Lich orbiting phylactery gem
    if (ent.archetype === "lich") {
      const orbX = bodyX + Math.cos(nowMs * 0.006 + ent.id) * 17;
      const orbY = bodyY - 18 + Math.sin(nowMs * 0.006 + ent.id) * 6;
      ctx.fillStyle = "rgba(0, 245, 212, 0.35)";
      ctx.beginPath();
      ctx.arc(orbX, orbY, 6, 0, Math.PI * 2);
      ctx.fill();
      ctx.fillStyle = "#00f5d4";
      ctx.beginPath();
      ctx.arc(orbX, orbY, 3, 0, Math.PI * 2);
      ctx.fill();
    }

    const topOffset =
      ent.archetype === "dragon"
        ? 48
        : ent.archetype === "ogre_warlord"
          ? 52
          : ent.archetype === "hobgoblin"
            ? 40
            : 37;
    const hpRatio = ent.maxHp > 0 ? Math.max(0, Math.min(1, ent.hp / ent.maxHp)) : 1;
    const barW = ent.archetype === "dragon" ? 58 : ent.archetype === "ogre_warlord" ? 50 : ent.archetype === "hobgoblin" ? 40 : 32;
    const bx = Math.round(bodyX - barW / 2);
    const by = Math.round(bodyY - topOffset + 3);
    ctx.fillStyle = "#0b0e14";
    ctx.fillRect(bx - 1, by - 1, barW + 2, 6);
    ctx.fillStyle = "#1b212a";
    ctx.fillRect(bx, by, barW, 4);
    ctx.fillStyle = hpRatio > 0.5 ? "#3fb950" : hpRatio > 0.25 ? "#d29922" : "#f85149";
    ctx.fillRect(bx, by, Math.round(barW * hpRatio), 4);
    ctx.fillStyle = "rgba(255,255,255,0.25)";
    ctx.fillRect(bx, by, Math.round(barW * hpRatio), 1);
    if (ent.maxHp >= 250) {
      ctx.fillStyle = "rgba(11,14,20,0.65)";
      const segs = Math.min(6, Math.floor(ent.maxHp / 150));
      for (let i = 1; i < segs; i++) {
        ctx.fillRect(bx + Math.round((barW * i) / segs), by, 1, 4);
      }
    }

    ctx.font = "bold 10.5px ui-monospace, monospace";
    ctx.textAlign = "center";
    const nameColor =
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
                : "#f0f4f8";
    const depthTag = ent.depth >= 2 ? " [D2]" : ent.depth === 1 ? " [D1]" : "";
    const suffix = ent.aiGoal ? ` (${ent.aiGoal.toUpperCase()})` : ` [${Math.floor(ent.anima)}A]`;
    const label = `${ent.name}${depthTag}${suffix}`;
    ctx.fillStyle = "rgba(0,0,0,0.82)";
    ctx.fillText(label, bodyX + 1, bodyY - topOffset - 1);
    ctx.fillStyle = nameColor;
    ctx.fillText(label, bodyX, bodyY - topOffset - 2);
  }

  private emoteLabel(key: string): string {
    switch (key) {
      case "goblin_flee": return "FLEE!";
      case "goblin_cornered": return "CORNERED!";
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
      case "goblin_cornered": return "#ff9e64";
      case "goblin_dodge": return "#58a6ff";
      case "goblin_gossip": return "#d29922";
      case "goblin_fed":
      case "goblin_spared":
      case "goblin_barter": return "#7ee787";
      default: return "#58a6ff";
    }
  }
}
