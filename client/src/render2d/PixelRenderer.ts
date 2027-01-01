import { ClientEntity, RevealedIntelPin, WorldState } from "../net/SocketClient";
import { WorldItemDto } from "../protocol";

const TILE_PX = 32;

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

  public render(state: WorldState, hoverTile: { x: number; y: number }, nowMs: number): void {
    const ctx = this.ctx;
    const w = window.innerWidth;
    const h = window.innerHeight;

    const self = state.selfId !== null ? state.entities.get(state.selfId) : undefined;
    if (self) {
      this.camX += (self.renderX - this.camX) * 0.18;
      this.camY += (self.renderY - this.camY) * 0.18;
    }

    ctx.fillStyle = "#0e1318";
    ctx.fillRect(0, 0, w, h);

    const originX = Math.floor(w / 2 - this.camX * TILE_PX);
    const originY = Math.floor(h / 2 - this.camY * TILE_PX);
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

    // Hover tile target cursor
    if (hoverTile.x >= 0 && hoverTile.x < size && hoverTile.y >= 0 && hoverTile.y < size) {
      ctx.strokeStyle = "rgba(255, 255, 255, 0.45)";
      ctx.lineWidth = 2;
      ctx.strokeRect(
        originX + hoverTile.x * TILE_PX + 1,
        originY + hoverTile.y * TILE_PX + 1,
        TILE_PX - 2,
        TILE_PX - 2
      );
    }

    // World Items (Smoked Meat & glowing Memory Shards)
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
      if (ent.renderZ >= 1.8) {
        flyingEntities.push(ent);
      } else {
        z1Items.push({
          sortY: ent.renderY,
          draw: () => this.drawEntity(ctx, ent, originX, originY, state.selfId === ent.id, nowMs),
        });
      }
    }

    z1Items.sort((a, b) => a.sortY - b.sortY);
    for (const item of z1Items) {
      item.draw();
    }

    // LAYER Z2+: Flying entities
    flyingEntities.sort((a, b) => a.renderY - b.renderY);
    for (const ent of flyingEntities) {
      this.drawEntity(ctx, ent, originX, originY, state.selfId === ent.id, nowMs);
    }

    // Decoded Memory Shard Map Intel Pins (World Overlay)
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
        ctx.fillStyle = "#161b22";
        const tw = ctx.measureText(label).width + 10;
        const by = sy - 42 - age * 18;
        ctx.fillRect(sx - tw / 2, by - 12, tw, 16);
        ctx.strokeStyle = this.emoteColor(fx.event.key);
        ctx.lineWidth = 1.5;
        ctx.strokeRect(sx - tw / 2, by - 12, tw, 16);
        ctx.fillStyle = this.emoteColor(fx.event.key);
        ctx.fillText(label, sx, by);
      } else {
        ctx.strokeStyle =
          fx.event.type === "attack_hit"
            ? fx.event.key === "fire_breath"
              ? "#ff7b00"
              : "#ff5555"
            : fx.event.type === "transform"
              ? "#f0883e"
              : fx.event.type === "loot_spawn"
                ? "#bc8cff"
                : "#7ee787";
        ctx.lineWidth = fx.event.key === "fire_breath" ? 5 : 3;
        ctx.beginPath();
        ctx.arc(sx, sy, 8 + age * (fx.event.key === "fire_breath" ? 52 : 30), 0, Math.PI * 2);
        ctx.stroke();
      }
      ctx.restore();
    }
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
        : 0;

    // Ground shadow + hitbox outline
    ctx.fillStyle = "rgba(0, 0, 0, 0.35)";
    ctx.beginPath();
    ctx.ellipse(sx, sy + 2, radiusPx * (1 - altitude * 0.1), radiusPx * 0.55, 0, 0, Math.PI * 2);
    ctx.fill();

    ctx.strokeStyle = isSelf
      ? "rgba(126, 231, 135, 0.55)"
      : ent.aiGoal === "ally"
        ? "rgba(88, 166, 255, 0.65)"
        : ent.aiGoal === "attack" || ent.aiGoal === "raid"
          ? "rgba(255, 123, 114, 0.65)"
          : "rgba(255, 255, 255, 0.2)";
    ctx.lineWidth = 1.5;
    ctx.beginPath();
    ctx.arc(sx, sy, radiusPx, 0, Math.PI * 2);
    ctx.stroke();

    const bodyY = sy - liftPx + bob;

    switch (ent.asset) {
      case "archetype:dragon": {
        const wingFlap = altitude > 0 ? Math.sin(nowMs * 0.02) * 10 : 0;
        ctx.fillStyle = "#8c1d18";
        ctx.fillRect(sx - 44, bodyY - 22 + wingFlap, 26, 16);
        ctx.fillRect(sx + 18, bodyY - 22 + wingFlap, 26, 16);
        ctx.fillStyle = "#b52b22";
        ctx.fillRect(sx - 20, bodyY - 28, 40, 32);
        ctx.fillStyle = "#e3a857";
        ctx.fillRect(sx - 12, bodyY - 16, 24, 16);
        ctx.fillStyle = "#f0d9b5";
        ctx.fillRect(sx - 14, bodyY - 36, 5, 8);
        ctx.fillRect(sx + 9, bodyY - 36, 5, 8);
        ctx.fillStyle = "#ffdf5d";
        ctx.fillRect(sx - 9, bodyY - 24, 5, 4);
        ctx.fillRect(sx + 4, bodyY - 24, 5, 4);
        break;
      }
      case "archetype:goblin": {
        ctx.fillStyle = "#4d8a3c";
        ctx.fillRect(sx - 13, bodyY - 16, 5, 4);
        ctx.fillRect(sx + 8, bodyY - 16, 5, 4);
        ctx.fillStyle = "#5c9e47";
        ctx.fillRect(sx - 8, bodyY - 18, 16, 14);
        ctx.fillStyle = ent.aiGoal === "ally" ? "#2f6fa3" : "#694c33";
        ctx.fillRect(sx - 7, bodyY - 6, 14, 8);
        ctx.fillStyle = "#f8e352";
        ctx.fillRect(sx - 5, bodyY - 14, 3, 3);
        ctx.fillRect(sx + 2, bodyY - 14, 3, 3);
        break;
      }
      case "archetype:slime": {
        const squish = Math.round(Math.sin(nowMs * 0.01) * 2);
        ctx.fillStyle = "rgba(64, 196, 255, 0.85)";
        ctx.fillRect(sx - 11 - squish, bodyY - 12 + squish, 22 + squish * 2, 14 - squish);
        ctx.fillStyle = "rgba(180, 240, 255, 0.9)";
        ctx.fillRect(sx - 7, bodyY - 10 + squish, 6, 4);
        ctx.fillStyle = "#0d2b45";
        ctx.fillRect(sx - 4, bodyY - 6, 2, 3);
        ctx.fillRect(sx + 2, bodyY - 6, 2, 3);
        break;
      }
      default: {
        ctx.fillStyle = "#3b6ea5";
        ctx.fillRect(sx - 8, bodyY - 12, 16, 14);
        ctx.fillStyle = "#e8be9e";
        ctx.fillRect(sx - 7, bodyY - 24, 14, 12);
        ctx.fillStyle = "#3d291a";
        ctx.fillRect(sx - 7, bodyY - 26, 14, 4);
        ctx.fillStyle = "#1f2328";
        ctx.fillRect(sx - 4, bodyY - 20, 2, 3);
        ctx.fillRect(sx + 2, bodyY - 20, 2, 3);
        break;
      }
    }

    const topOffset = ent.archetype === "dragon" ? 44 : 30;

    // HP Bar
    const hpRatio = ent.maxHp > 0 ? Math.max(0, Math.min(1, ent.hp / ent.maxHp)) : 1;
    const barW = ent.archetype === "dragon" ? 56 : 30;
    ctx.fillStyle = "rgba(0,0,0,0.65)";
    ctx.fillRect(sx - barW / 2, bodyY - topOffset + 4, barW, 4);
    ctx.fillStyle = hpRatio > 0.5 ? "#3fb950" : hpRatio > 0.25 ? "#d29922" : "#f85149";
    ctx.fillRect(sx - barW / 2, bodyY - topOffset + 4, Math.round(barW * hpRatio), 4);

    // Nameplate & AI goal pill
    ctx.font = "11px ui-monospace, monospace";
    ctx.textAlign = "center";
    ctx.fillStyle = "#ffffff";
    const suffix = ent.aiGoal ? ` (${ent.aiGoal.toUpperCase()})` : ` [${ent.archetype}]`;
    ctx.fillText(`${ent.name}${suffix}`, sx, bodyY - topOffset - 1);
  }

  private emoteLabel(key: string): string {
    switch (key) {
      case "goblin_flee": return "FLEE!";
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
      case "goblin_gossip": return "#d29922";
      case "goblin_fed":
      case "goblin_spared":
      case "goblin_barter": return "#7ee787";
      default: return "#58a6ff";
    }
  }
}
