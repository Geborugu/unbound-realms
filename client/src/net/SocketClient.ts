import {
  AbilitySlotDto,
  AiDebugSnapshotPayload,
  AiMindSummaryDto,
  ChunkSnapshotPayload,
  CombatStateSyncPayload,
  EntityDeltaBatchPayload,
  EntityDespawnPayload,
  EntitySpawnPayload,
  FollowerTelemetryPayload,
  MapIntelEntryDto,
  MapIntelRevealPayload,
  Opcode,
  PacketEnvelope,
  PlayerInputPayload,
  ProjectileDto,
  TelegraphDto,
  TileDeltaBatchPayload,
  UploadScriptPayload,
  WelcomePayload,
  WorldEventBatchPayload,
  WorldEventDto,
  WorldItemDto,
  WorldItemSyncPayload,
} from "../protocol";

export interface ClientEntity {
  id: number;
  renderX: number;
  renderY: number;
  renderZ: number;
  prevX: number;
  prevY: number;
  prevZ: number;
  targetX: number;
  targetY: number;
  targetZ: number;
  lastUpdateMs: number;

  yaw: number;
  radius: number;
  height: number;
  archetype: string;
  asset: string;
  palette: number;
  scale: number;
  tags: string[];
  faction: number;
  hp: number;
  maxHp: number;
  name: string;
  state: string;
  aiGoal: string;
  hitFlashUntilMs: number;
}

export interface FloatingText {
  x: number;
  y: number;
  text: string;
  color: string;
  createdMs: number;
}

export interface ClickRipple {
  x: number;
  y: number;
  color: string;
  createdMs: number;
}

export interface RevealedIntelPin extends MapIntelEntryDto {
  source: string;
  revealedAtMs: number;
}

export interface WorldState {
  connected: boolean;
  selfId: number | null;
  tickRate: number;
  chunkSize: number;
  serverTick: number;
  z0: Uint16Array;
  z1: Uint16Array;
  entities: Map<number, ClientEntity>;
  worldItems: WorldItemDto[];
  aiMinds: AiMindSummaryDto[];
  followerTelemetry: FollowerTelemetryPayload | null;
  projectiles: ProjectileDto[];
  telegraphs: TelegraphDto[];
  abilitySlots: AbilitySlotDto[];
  autoTargetId: number;
  attackRange: number;
  moveGoal: [number, number] | null;
  intelPins: RevealedIntelPin[];
  recentEffects: { event: WorldEventDto; createdMs: number }[];
  floatingTexts: FloatingText[];
  clickRipples: ClickRipple[];
  shakeUntilMs: number;
}

export class SocketClient {
  private ws: WebSocket | null = null;
  private seq = 0;
  private readonly url: string;
  private readonly onToast: (msg: string) => void;

  public readonly state: WorldState = {
    connected: false,
    selfId: null,
    tickRate: 20,
    chunkSize: 32,
    serverTick: 0,
    z0: new Uint16Array(32 * 32),
    z1: new Uint16Array(32 * 32),
    entities: new Map(),
    worldItems: [],
    aiMinds: [],
    followerTelemetry: null,
    projectiles: [],
    telegraphs: [],
    abilitySlots: [],
    autoTargetId: 0,
    attackRange: 1.85,
    moveGoal: null,
    intelPins: [],
    recentEffects: [],
    floatingTexts: [],
    clickRipples: [],
    shakeUntilMs: 0,
  };

  constructor(url: string, onToast: (msg: string) => void) {
    this.url = url;
    this.onToast = onToast;
  }

  public connect(): void {
    this.ws = new WebSocket(this.url);

    this.ws.onopen = () => {
      this.state.connected = true;
      this.onToast("Connected to authoritative server");
    };

    this.ws.onclose = () => {
      this.state.connected = false;
      this.state.entities.clear();
      this.state.worldItems = [];
      this.state.aiMinds = [];
      this.state.followerTelemetry = null;
      this.onToast("Disconnected — retrying in 2s...");
      window.setTimeout(() => this.connect(), 2000);
    };

    this.ws.onerror = () => {
      this.ws?.close();
    };

    this.ws.onmessage = (evt) => {
      if (typeof evt.data !== "string") return;
      const env = JSON.parse(evt.data) as PacketEnvelope;
      this.state.serverTick = env.tick;
      this.handlePacket(env);
    };
  }

  public sendInput(payload: PlayerInputPayload): void {
    if (!this.ws || this.ws.readyState !== WebSocket.OPEN) return;
    this.seq++;
    this.ws.send(
      JSON.stringify({
        op: Opcode.PlayerInput,
        seq: this.seq,
        d: payload,
      })
    );
  }

  public uploadScript(payload: UploadScriptPayload): void {
    if (!this.ws || this.ws.readyState !== WebSocket.OPEN) return;
    this.seq++;
    this.ws.send(
      JSON.stringify({
        op: Opcode.UploadScript,
        seq: this.seq,
        d: payload,
      })
    );
  }

  public interpolate(nowMs: number): void {
    const tickMs = 1000 / Math.max(1, this.state.tickRate);
    for (const ent of this.state.entities.values()) {
      const t = Math.min(1, (nowMs - ent.lastUpdateMs) / tickMs);
      ent.renderX = ent.prevX + (ent.targetX - ent.prevX) * t;
      ent.renderY = ent.prevY + (ent.targetY - ent.prevY) * t;
      ent.renderZ = ent.prevZ + (ent.targetZ - ent.prevZ) * t;
    }

    this.state.recentEffects = this.state.recentEffects.filter(
      (fx) => nowMs - fx.createdMs < 1100
    );
    this.state.floatingTexts = this.state.floatingTexts.filter(
      (ft) => nowMs - ft.createdMs < 900
    );
    this.state.clickRipples = this.state.clickRipples.filter(
      (r) => nowMs - r.createdMs < 420
    );
  }

  public addClickRipple(x: number, y: number, color: string): void {
    this.state.clickRipples.push({ x, y, color, createdMs: performance.now() });
  }

  private handlePacket(env: PacketEnvelope): void {
    const now = performance.now();
    switch (env.op) {
      case Opcode.Welcome: {
        const d = env.d as WelcomePayload;
        this.state.selfId = d.selfId;
        this.state.tickRate = d.tickRate;
        this.state.chunkSize = d.chunkSize;
        this.state.z0 = new Uint16Array(d.chunkSize * d.chunkSize);
        this.state.z1 = new Uint16Array(d.chunkSize * d.chunkSize);
        break;
      }

      case Opcode.ChunkSnapshot: {
        const d = env.d as ChunkSnapshotPayload;
        for (const layer of d.layers) {
          const target = layer.z === 0 ? this.state.z0 : layer.z === 1 ? this.state.z1 : null;
          if (!target) continue;
          let idx = 0;
          for (const [tileId, count] of layer.rle) {
            for (let i = 0; i < count && idx < target.length; i++) {
              target[idx++] = tileId;
            }
          }
        }
        break;
      }

      case Opcode.TileDeltaBatch: {
        const d = env.d as TileDeltaBatchPayload;
        const size = this.state.chunkSize;
        for (const tile of d.t) {
          if (tile.x < 0 || tile.x >= size || tile.y < 0 || tile.y >= size) continue;
          const idx = tile.y * size + tile.x;
          if (tile.z === 0) this.state.z0[idx] = tile.tileId;
          else if (tile.z === 1) this.state.z1[idx] = tile.tileId;
        }
        break;
      }

      case Opcode.EntitySpawn: {
        const d = env.d as EntitySpawnPayload;
        const existing = this.state.entities.get(d.id);
        this.state.entities.set(d.id, {
          id: d.id,
          renderX: existing ? existing.renderX : d.x,
          renderY: existing ? existing.renderY : d.y,
          renderZ: existing ? existing.renderZ : d.z,
          prevX: existing ? existing.renderX : d.x,
          prevY: existing ? existing.renderY : d.y,
          prevZ: existing ? existing.renderZ : d.z,
          targetX: d.x,
          targetY: d.y,
          targetZ: d.z,
          lastUpdateMs: now,
          yaw: d.yaw,
          radius: d.r,
          height: d.h,
          archetype: d.archetype,
          asset: d.asset,
          palette: d.palette,
          scale: d.scale,
          tags: d.tags,
          faction: d.faction,
          hp: d.hp,
          maxHp: d.maxHp,
          name: d.name,
          state: existing?.state ?? "idle",
          aiGoal: d.ai ?? existing?.aiGoal ?? "",
          hitFlashUntilMs: existing?.hitFlashUntilMs ?? 0,
        });
        break;
      }

      case Opcode.EntityDeltaBatch: {
        const d = env.d as EntityDeltaBatchPayload;
        for (const delta of d.e) {
          const ent = this.state.entities.get(delta.id);
          if (!ent) continue;
          if (delta.x !== undefined || delta.y !== undefined || delta.z !== undefined) {
            ent.prevX = ent.renderX;
            ent.prevY = ent.renderY;
            ent.prevZ = ent.renderZ;
            if (delta.x !== undefined) ent.targetX = delta.x;
            if (delta.y !== undefined) ent.targetY = delta.y;
            if (delta.z !== undefined) ent.targetZ = delta.z;
            ent.lastUpdateMs = now;
          }
          if (delta.yaw !== undefined) ent.yaw = delta.yaw;
          if (delta.hp !== undefined) ent.hp = delta.hp;
          if (delta.st !== undefined) ent.state = delta.st;
          if (delta.ai !== undefined) ent.aiGoal = delta.ai;
        }
        break;
      }

      case Opcode.EntityDespawn: {
        const d = env.d as EntityDespawnPayload;
        this.state.entities.delete(d.id);
        break;
      }

      case Opcode.WorldEventBatch: {
        const d = env.d as WorldEventBatchPayload;
        for (const ev of d.ev) {
          this.state.recentEffects.push({ event: ev, createdMs: now });
          if (ev.type === "attack_hit") {
            const victim = this.state.entities.get(ev.src);
            if (victim) victim.hitFlashUntilMs = now + 110;
            if (ev.val !== undefined) {
              this.state.floatingTexts.push({
                x: ev.pos[0],
                y: ev.pos[1] - 0.5,
                text: `-${Math.round(ev.val)}`,
                color: ev.color ?? "#ff5555",
                createdMs: now,
              });
            }
          } else if (ev.type === "heal_num" && ev.val !== undefined) {
            this.state.floatingTexts.push({
              x: ev.pos[0],
              y: ev.pos[1] - 0.5,
              text: `+${Math.round(ev.val)}`,
              color: ev.color ?? "#7ee787",
              createdMs: now,
            });
          } else if (ev.type === "screen_shake") {
            this.state.shakeUntilMs = now + 260;
          }

          if (ev.msg) {
            if (
              ev.src === this.state.selfId ||
              ev.type === "emote" ||
              ev.type === "loot_spawn" ||
              ev.type === "transform" ||
              ev.type === "radial_pulse" ||
              ev.key === "wood_wall"
            ) {
              this.onToast(ev.msg);
            }
          }
        }
        break;
      }

      case Opcode.WorldItemSync: {
        const d = env.d as WorldItemSyncPayload;
        this.state.worldItems = d.items;
        break;
      }

      case Opcode.MapIntelReveal: {
        const d = env.d as MapIntelRevealPayload;
        for (const entry of d.entries) {
          // Replace existing pin near same tile/verb
          this.state.intelPins = this.state.intelPins.filter(
            (p) => !(p.verb === entry.verb && Math.abs(p.x - entry.x) <= 2 && Math.abs(p.y - entry.y) <= 2)
          );
          this.state.intelPins.push({
            ...entry,
            source: d.source,
            revealedAtMs: now,
          });
        }
        // Keep most recent 12 pins
        if (this.state.intelPins.length > 12) {
          this.state.intelPins = this.state.intelPins.slice(-12);
        }
        break;
      }

      case Opcode.AiDebugSnapshot: {
        const d = env.d as AiDebugSnapshotPayload;
        this.state.aiMinds = d.mobs;
        break;
      }

      case Opcode.FollowerTelemetry: {
        this.state.followerTelemetry = env.d as FollowerTelemetryPayload;
        break;
      }

      case Opcode.CombatStateSync: {
        const d = env.d as CombatStateSyncPayload;
        this.state.projectiles = d.proj;
        this.state.telegraphs = d.tel;
        this.state.abilitySlots = d.slots;
        this.state.autoTargetId = d.autoId;
        this.state.attackRange = d.atkRange;
        this.state.moveGoal = d.moveGoal;
        break;
      }
    }
  }
}
