import { ClientEntity, RevealedIntelPin, WorldState } from "../net/SocketClient";
import { TelegraphDto, WorldItemDto } from "../protocol";

const TILE_PX = 32;

export interface RenderOptions {
  hoverTile: { x: number; y: number };
  buildMode: boolean;
  attackMoveMode: boolean;
  selectedEntityId: number | null;
}

export class PixelRenderer {
  private readonly canvas: HTMLCanvasElement;
  private readonly ctx: CanvasRenderingContext2D;

  public camX = 16;
  public camY = 16;

  constructor(canvas: HTMLCanvasElement) {
    this.canvas = canvas;
    const ctx = canvas.getContext("2d");
    if (!ctx) throw new Error("Canvas 2D context unavailable");
    this.ctx = ctx;
    this.resize();
    window.addEventListener("resize", () => this.resize());
  }

  public resize(): void {
    const dpr = Math.max(1, Math.floor(window.devicePixelRatio || 1));
    this.canvas.width = window.innerWidth * dpr;
    this.canvas.height = window.innerHeight * dpr;
    this.ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
    this.ctx.imageSmoothingEnabled = false;
  }

  public screenToWorld(screenX: number, screenY: number): { x: number; y: number } {
    const halfW = window.innerWidth / 2;
    const halfH = window.innerHeight / 2;
    return {
      x: this.camX + (screenX - halfW) / TILE_PX,
      y: this.camY + (screenY - halfH) / TILE_PX,
    };
  }

  public render(state: WorldState, opts: RenderOptions, nowMs: number): void {
    const ctx = this.ctx;
    const w = window.innerWidth;
    const h = window.innerHeight;

    const self = state.selfId !== null ? state.entities.get(state.selfId) : undefined;
    if (self) {
      this.camX += (self.renderX - this.camX) * 0.18;
      this.camY += (self.renderY - this.camY) * 0.18;
    }

    // Subtle screen shake on Dragon Dive Bomb
    let shakeX = 0;
    let shakeY = 0;
    if (nowMs < state.shakeUntilMs) {
      const mag = ((state.shakeUntilMs - nowMs) / 260) * 6;
      shakeX = Math.round((Math.random() - 0.5) * mag * 2);
      shakeY = Math.round((Math.random() - 0.5) * mag * 2);
    }

    ctx.fillStyle = "#0e1318";
    ctx.fillRect(0, 0, w, h);

    const originX = Math.floor(w / 2 - this.camX * TILE_PX) + shakeX;
    const originY = Math.floor(h / 2 - this.camY * TILE_PX) + shakeY;
    const size = state.chunkSize;

    // LAYER Z0: Ground terrain
    for (let ty = 0; ty < size; ty++) {
      for (let tx = 0; tx < size; tx++) {
        const px = originX + tx * TILE_PX;
        const py = originY + ty * TILE_PX;
        if (px + TILE_PX < 0 || py + TILE_PX < 0 || px > w || py > h) continue;
        this.drawZ0Tile(ctx, state.z0[ty * size + tx], tx, ty, px, py, nowMs);
      }
    }

    // LoL Attack-Range Indicator (shown in Attack-Move mode [A])
    if (self && opts.attackMoveMode) {
      const sx = originX + self.renderX * TILE_PX;
      const sy = originY + self.renderY * TILE_PX;
      ctx.save();
      ctx.strokeStyle = "rgba(88, 166, 255, 0.7)";
      ctx.fillStyle = "rgba(88, 166, 255, 0.08)";
      ctx.lineWidth = 2;
      ctx.beginPath();
      ctx.arc(sx, sy, state.attackRange * TILE_PX, 0, Math.PI * 2);
      ctx.fill();
      ctx.stroke();
      ctx.restore();
    }

    // Albion Right-Click Move Waypoint Marker + Click Ripples
    if (state.moveGoal) {
      const gx = originX + state.moveGoal[0] * TILE_PX;
      const gy = originY + state.moveGoal[1] * TILE_PX;
      ctx.strokeStyle = "rgba(126, 231, 135, 0.65)";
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

    // Telegraphed Spell Warning Zones (drawn cleanly on ground before detonation!)
    for (const tel of state.telegraphs) {
      this.drawTelegraph(ctx, tel, originX, originY);
    }

    // Build Mode Ghost Blueprint Tile
    if (
      opts.buildMode &&
      opts.hoverTile.x >= 0 &&
      opts.hoverTile.x < size &&
      opts.hoverTile.y >= 0 &&
      opts.hoverTile.y < size
    ) {
      const idx = opts.hoverTile.y * size + opts.hoverTile.x;
      const valid = state.z1[idx] === 0 && state.z0[idx] !== 2;
      ctx.fillStyle = valid ? "rgba(126, 231, 135, 0.35)" : "rgba(248, 81, 73, 0.35)";
      ctx.fillRect(originX + opts.hoverTile.x * TILE_PX, originY + opts.hoverTile.y * TILE_PX, TILE_PX, TILE_PX);
      ctx.strokeStyle = valid ? "#7ee787" : "#f85149";
      ctx.lineWidth = 2;
      ctx.strokeRect(
        originX + opts.hoverTile.x * TILE_PX + 1,
        originY + opts.hoverTile.y * TILE_PX + 1,
        TILE_PX - 2,
        TILE_PX - 2
      );
    }

    // World Items (Smoked Meat & Memory Shards)
    for (const item of state.worldItems) {
      this.drawWorldItem(ctx, item, originX, originY, nowMs);
    }

    // LAYER Z1: Y-sorted structures + grounded entities
    type RenderItem = { sortY: number; draw: () => void };
    const z1Items: RenderItem[] = [];
    const flyingEntities: ClientEntity[] = [];

    for (let ty = 0; ty < size; ty++) {
      for (let tx = 0; tx < size; tx++) {
        const tid = state.z1[ty * size + tx];
        if (tid === 0) continue;
        const px = originX + tx * TILE_PX;
        const py = originY + ty * TILE_PX;
        if (px + TILE_PX < -32 || py + TILE_PX < -32 || px > w + 32 || py > h + 32) continue;
        z1Items.push({
          sortY: ty + 0.9,
          draw: () => this.drawZ1Tile(ctx, tid, px, py, nowMs),
        });
      }
    }

    for (const ent of state.entities.values()) {
      const isSelf = state.selfId === ent.id;
      const isAutoTarget = state.autoTargetId === ent.id;
      const isSelected = opts.selectedEntityId === ent.id;
      if (ent.renderZ >= 1.8) {
        flyingEntities.push(ent);
      } else {
        z1Items.push({
          sortY: ent.renderY,
          draw: () => this.drawEntity(ctx, ent, originX, originY, isSelf, isAutoTarget, isSelected, nowMs),
        });
      }
    }

    z1Items.sort((a, b) => a.sortY - b.sortY);
    for (const item of z1Items) {
      item.draw();
    }

    // Active Projectiles (Skillshots & LoL Homing Auto Bolts)
    for (const p of state.projectiles) {
      const px = originX + p.x * TILE_PX;
      const py = originY + p.y * TILE_PX - 10;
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
    }

    // LAYER Z2+: Flying entities
    flyingEntities.sort((a, b) => a.renderY - b.renderY);
    for (const ent of flyingEntities) {
      this.drawEntity(
        ctx,
        ent,
        originX,
        originY,
        state.selfId === ent.id,
        state.autoTargetId === ent.id,
        opts.selectedEntityId === ent.id,
        nowMs
      );
    }

    // Decoded Memory Shard Intel Pins
    for (const pin of state.intelPins) {
      this.drawIntelPin(ctx, pin, originX, originY, nowMs);
    }

    // Semantic VFX & Emote Bubbles
    for (const fx of state.recentEffects) {
      const age = (nowMs - fx.createdMs) / 1100;
      const sx = originX + fx.event.pos[0] * TILE_PX;
      const sy = originY + fx.event.pos[1] * TILE_PX;
      ctx.save();
      ctx.globalAlpha = Math.max(0, 1 - age);

      if (fx.event.type === "emote") {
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

    // Floating Damage & Heal Numbers
    for (const ft of state.floatingTexts) {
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

      // Inner filling charge indicator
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
      // Cone telegraph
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
    const sx = Math.round(originX + item.x * TILE_PX);
    const sy = Math.round(originY + item.y * TILE_PX);
    const bob = Math.round(Math.sin(nowMs * 0.006 + item.id) * 2);

    if (item.key === "meat") {
      ctx.fillStyle = "rgba(0,0,0,0.3)";
      ctx.fillRect(sx - 7, sy + 2, 14, 4);
      ctx.fillStyle = "#b5483a";
      ctx.fillRect(sx - 7, sy - 6 + bob, 14, 9);
      ctx.fillStyle = "#f2d6c9";
      ctx.fillRect(sx + 5, sy - 3 + bob, 5, 3);
      ctx.fillStyle = "#e07a5f";
      ctx.fillRect(sx - 5, sy - 4 + bob, 8, 4);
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
    const sx = Math.round(originX + (pin.x + 0.5) * TILE_PX);
    const sy = Math.round(originY + (pin.y + 0.5) * TILE_PX);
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

  private drawZ0Tile(
    ctx: CanvasRenderingContext2D,
    tileId: number,
    tx: number,
    ty: number,
    px: number,
    py: number,
    nowMs: number
  ): void {
    const checker = (tx + ty) % 2 === 0;
    switch (tileId) {
      case 2: {
        const wave = Math.sin(nowMs * 0.004 + tx * 0.7 + ty * 0.5) > 0.2;
        ctx.fillStyle = wave ? "#25608a" : "#1f5378";
        ctx.fillRect(px, py, TILE_PX, TILE_PX);
        ctx.fillStyle = "rgba(180, 230, 255, 0.2)";
        ctx.fillRect(px + 6, py + 10, 10, 2);
        break;
      }
      case 3: {
        ctx.fillStyle = checker ? "#73583c" : "#6c5237";
        ctx.fillRect(px, py, TILE_PX, TILE_PX);
        break;
      }
      default: {
        ctx.fillStyle = checker ? "#2e5434" : "#2a4e30";
        ctx.fillRect(px, py, TILE_PX, TILE_PX);
        if ((tx * 17 + ty * 31) % 7 === 0) {
          ctx.fillStyle = "#3a6941";
          ctx.fillRect(px + 8, py + 12, 3, 4);
          ctx.fillRect(px + 12, py + 14, 3, 3);
        }
        break;
      }
    }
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
    }
  }

  private drawEntity(
    ctx: CanvasRenderingContext2D,
    ent: ClientEntity,
    originX: number,
    originY: number,
    isSelf: boolean,
    isAutoTarget: boolean,
    isSelected: boolean,
    nowMs: number
  ): void {
    const sx = Math.round(originX + ent.renderX * TILE_PX);
    const sy = Math.round(originY + ent.renderY * TILE_PX);
    const radiusPx = ent.radius * TILE_PX;

    const altitude = Math.max(0, ent.renderZ - 1.0);
    const liftPx = Math.round(altitude * 24);
    const bob =
      ent.state.includes("move") || ent.state.includes("fly")
        ? Math.round(Math.sin(nowMs * 0.014) * (altitude > 0 ? 4 : 2))
        : ent.state === "windup"
          ? -3
          : 0;

    // Ground shadow
    ctx.fillStyle = "rgba(0, 0, 0, 0.35)";
    ctx.beginPath();
    ctx.ellipse(sx, sy + 2, radiusPx * (1 - altitude * 0.1), radiusPx * 0.55, 0, 0, Math.PI * 2);
    ctx.fill();

    // Auto-attack red lock ring / selected white ring / ally ring
    if (isAutoTarget) {
      const pulse = 2 + Math.sin(nowMs * 0.015) * 2;
      ctx.strokeStyle = "#ff4444";
      ctx.lineWidth = 2.5;
      ctx.beginPath();
      ctx.arc(sx, sy, radiusPx + 4 + pulse, 0, Math.PI * 2);
      ctx.stroke();
    } else if (isSelected) {
      ctx.strokeStyle = "#f0c674";
      ctx.lineWidth = 2;
      ctx.beginPath();
      ctx.arc(sx, sy, radiusPx + 4, 0, Math.PI * 2);
      ctx.stroke();
    } else {
      ctx.strokeStyle = isSelf
        ? "rgba(126, 231, 135, 0.55)"
        : ent.aiGoal === "ally" || ent.aiGoal.startsWith("lua:")
          ? "rgba(88, 166, 255, 0.65)"
          : ent.aiGoal === "attack" || ent.aiGoal === "raid"
            ? "rgba(255, 123, 114, 0.65)"
            : "rgba(255, 255, 255, 0.2)";
      ctx.lineWidth = 1.5;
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
        // Larger crimson warlord brute with shoulder pauldrons & tusks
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
        // Tusks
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
        ctx.fillStyle = hitFlash ? "#ffe6e6" : ent.aiGoal === "ally" ? "#2f6fa3" : "#694c33";
        ctx.fillRect(sx - 7, bodyY - 6, 14, 8);
        ctx.fillStyle = "#f8e352";
        ctx.fillRect(sx - 5, bodyY - 14, 3, 3);
        ctx.fillRect(sx + 2, bodyY - 14, 3, 3);
        break;
      }
      case "archetype:slime": {
        const squish = Math.round(Math.sin(nowMs * 0.01) * 2);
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

    const topOffset = ent.archetype === "dragon" ? 44 : ent.archetype === "hobgoblin" ? 36 : 30;

    // HP Bar
    const hpRatio = ent.maxHp > 0 ? Math.max(0, Math.min(1, ent.hp / ent.maxHp)) : 1;
    const barW = ent.archetype === "dragon" ? 56 : ent.archetype === "hobgoblin" ? 40 : 30;
    ctx.fillStyle = "rgba(0,0,0,0.65)";
    ctx.fillRect(sx - barW / 2, bodyY - topOffset + 4, barW, 4);
    ctx.fillStyle = hpRatio > 0.5 ? "#3fb950" : hpRatio > 0.25 ? "#d29922" : "#f85149";
    ctx.fillRect(sx - barW / 2, bodyY - topOffset + 4, Math.round(barW * hpRatio), 4);

    // Nameplate
    ctx.font = "11px ui-monospace, monospace";
    ctx.textAlign = "center";
    ctx.fillStyle = ent.archetype === "hobgoblin" ? "#ff9e80" : "#ffffff";
    const suffix = ent.aiGoal ? ` (${ent.aiGoal.toUpperCase()})` : ` [${ent.archetype}]`;
    ctx.fillText(`${ent.name}${suffix}`, sx, bodyY - topOffset - 1);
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
