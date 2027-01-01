import {
  AbilitySlotDto,
  AiDebugSnapshotPayload,
  AiMindSummaryDto,
  ChunkSnapshotPayload,
  ClaimDto,
  CombatStateSyncPayload,
  DebugResponsePayload,
  EntityDeltaBatchPayload,
  EntityDespawnPayload,
  EntitySpawnPayload,
  EvolutionNodeDto,
  FollowerTelemetryPayload,
  KnownSkillDto,
  ItemDefDto,
  MacroDto,
  MapIntelEntryDto,
  MapIntelRevealPayload,
  NpcDialoguePayload,
  Opcode,
  PacketEnvelope,
  PlayerInputPayload,
  ProjectileDto,
  RtsCommandPayload,
  SaveMacroPayload,
  ShopDto,
  TelegraphDto,
  TileDeltaBatchPayload,
  TradeActionPayload,
  UploadScriptPayload,
  WelcomePayload,
  WorldEventBatchPayload,
  WorldEventDto,
  WorldItemDto,
  WorldItemSyncPayload,
} from "../protocol";

export interface PosSample {
  t: number;
  x: number;
  y: number;
  z: number;
}

export interface ClientEntity {
  id: number;
  renderX: number;
  renderY: number;
  renderZ: number;
  floor: number;
  samples: PosSample[];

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
  ownerId: number | null;
  rootOwnerId: number | null;
  depth: number;
  sightRange: number;
  anima: number;
  passiveOn: boolean;
  hitFlashUntilMs: number;
}

export function isEntityOwnedBy(ent: ClientEntity, selfId: number | null): boolean {
  if (selfId === null) return false;
  return ent.id === selfId || ent.ownerId === selfId || ent.rootOwnerId === selfId;
}

export function isFollowerOwnedBy(ent: ClientEntity, selfId: number | null): boolean {
  if (selfId === null || ent.id === selfId) return false;
  return ent.ownerId === selfId || ent.rootOwnerId === selfId;
}

export interface FloatingText {
  x: number;
  y: number;
  floor: number;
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
  layers: Map<number, Uint16Array>;
  layerVersions: Map<number, number>;
  viewedFloor: number;
  playerFloor: number;
  claims: ClaimDto[];
  shops: ShopDto[];
  activeDialogue: NpcDialoguePayload | null;
  explored: Uint8Array;
  exploredByFloor: Map<number, Uint8Array>;
  z0Version: number;
  entities: Map<number, ClientEntity>;
  worldItems: WorldItemDto[];
  aiMinds: AiMindSummaryDto[];
  followerTelemetry: FollowerTelemetryPayload | null;
  projectiles: ProjectileDto[];
  projectilesUpdatedMs: number;
  telegraphs: TelegraphDto[];
  abilitySlots: AbilitySlotDto[];
  autoTargetId: number;
  attackRange: number;
  moveGoal: [number, number] | null;
  playerAnima: number;
  playerMp: number;
  playerMaxMp: number;
  playerPassiveOn: boolean;
  playerPassiveName: string;
  playerPassiveDrain: number;
  playerBlood: number;
  playerKills: number;
  playerMagicCasts: number;
  playerEvoLocked: boolean;
  playerArchetype: string;
  unlockedFollowers: string[];
  queuedMods: string[];
  knownSkills: KnownSkillDto[];
  macros: MacroDto[];
  evoTree: EvolutionNodeDto[];
  inventory: Record<string, number>;
  itemCatalog: ItemDefDto[];
  equippedWeapon: string | null;
  equippedArmor: string | null;
  foodBuff: string | null;
  foodBuffSec: number;
  wildernessAnimaPool: number;
  intelPins: RevealedIntelPin[];
  recentEffects: { event: WorldEventDto; createdMs: number }[];
  floatingTexts: FloatingText[];
  clickRipples: ClickRipple[];
  shakeUntilMs: number;
}

export class SocketClient {
  private ws: WebSocket | null = null;
  private seq = 0;
  private readonly baseUrl: string;
  private accountKey = "";
  private playerName = "";
  private reconnectTimer: number | null = null;
  private readonly onToast: (msg: string) => void;
  public onDialogue?: (d: NpcDialoguePayload) => void;
  public onWorldEvent?: (ev: WorldEventDto) => void;
  public onDebugResponse?: (res: DebugResponsePayload) => void;

  public readonly state: WorldState = {
    connected: false,
    selfId: null,
    tickRate: 30,
    chunkSize: 64,
    serverTick: 0,
    z0: new Uint16Array(64 * 64),
    z1: new Uint16Array(64 * 64),
    layers: new Map(),
    layerVersions: new Map(),
    viewedFloor: 0,
    playerFloor: 0,
    claims: [],
    shops: [],
    activeDialogue: null,
    explored: new Uint8Array(64 * 64),
    exploredByFloor: new Map([[0, new Uint8Array(64 * 64)]]),
    z0Version: 0,
    entities: new Map(),
    worldItems: [],
    aiMinds: [],
    followerTelemetry: null,
    projectiles: [],
    projectilesUpdatedMs: 0,
    telegraphs: [],
    abilitySlots: [],
    autoTargetId: 0,
    attackRange: 1.85,
    moveGoal: null,
    playerAnima: 260,
    playerMp: 80,
    playerMaxMp: 80,
    playerPassiveOn: false,
    playerPassiveName: "Adrenaline Overdrive",
    playerPassiveDrain: 8,
    playerBlood: 0,
    playerKills: 0,
    playerMagicCasts: 0,
    playerEvoLocked: false,
    playerArchetype: "human",
    unlockedFollowers: ["slime", "goblin"],
    queuedMods: [],
    knownSkills: [],
    macros: [],
    evoTree: [],
    inventory: {},
    itemCatalog: [],
    equippedWeapon: null,
    equippedArmor: null,
    foodBuff: null,
    foodBuffSec: 0,
    wildernessAnimaPool: 0,
    intelPins: [],
    recentEffects: [],
    floatingTexts: [],
    clickRipples: [],
    shakeUntilMs: 0,
  };

  constructor(url: string, onToast: (msg: string) => void) {
    this.baseUrl = url;
    this.onToast = onToast;
  }

  public setIdentity(accountKey: string, playerName: string): void {
    this.accountKey = accountKey.trim();
    this.playerName = playerName.trim();
  }

  private closeCurrentSocket(): void {
    if (this.reconnectTimer !== null) {
      window.clearTimeout(this.reconnectTimer);
      this.reconnectTimer = null;
    }
    const prev = this.ws;
    this.ws = null;
    if (prev) {
      prev.onopen = null;
      prev.onclose = null;
      prev.onerror = null;
      prev.onmessage = null;
      try { prev.close(); } catch {}
    }
  }

  public reconnect(): void {
    this.closeCurrentSocket();
    this.state.connected = false;
    this.state.entities.clear();
    this.state.worldItems = [];
    this.state.aiMinds = [];
    this.state.followerTelemetry = null;
    this.state.projectiles = [];
    this.state.telegraphs = [];
    this.state.activeDialogue = null;
    this.connect();
  }

  public connect(): void {
    this.closeCurrentSocket();
    const params = new URLSearchParams();
    if (this.accountKey) params.set("account", this.accountKey);
    if (this.playerName) params.set("name", this.playerName);
    const qs = params.toString();
    const fullUrl = qs ? `${this.baseUrl}?${qs}` : this.baseUrl;
    const ws = new WebSocket(fullUrl);
    this.ws = ws;

    ws.onopen = () => {
      if (this.ws !== ws) return;
      this.state.connected = true;
      this.onToast(`Connected as ${this.playerName || "Wanderer"}`);
    };

    ws.onclose = () => {
      if (this.ws !== ws) return;
      this.ws = null;
      this.state.connected = false;
      this.state.entities.clear();
      this.state.worldItems = [];
      this.state.aiMinds = [];
      this.state.followerTelemetry = null;
      this.state.projectiles = [];
      this.state.telegraphs = [];
      this.state.activeDialogue = null;
      this.onToast("Disconnected — retrying in 2s...");
      this.reconnectTimer = window.setTimeout(() => this.connect(), 2000);
    };

    ws.onerror = () => {
      if (this.ws !== ws) return;
      ws.close();
    };

    ws.onmessage = (evt) => {
      if (this.ws !== ws) return;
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

  public sendDebugCommand(cmd: string): void {
    if (!this.ws || this.ws.readyState !== WebSocket.OPEN) return;
    this.seq++;
    this.ws.send(
      JSON.stringify({
        op: Opcode.DebugCommand,
        seq: this.seq,
        d: { cmd },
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

  public sendRtsCommand(payload: RtsCommandPayload): void {
    if (!this.ws || this.ws.readyState !== WebSocket.OPEN) return;
    this.seq++;
    this.ws.send(
      JSON.stringify({
        op: Opcode.RtsCommand,
        seq: this.seq,
        d: payload,
      })
    );
  }

  public saveMacro(payload: SaveMacroPayload): void {
    if (!this.ws || this.ws.readyState !== WebSocket.OPEN) return;
    this.seq++;
    this.ws.send(
      JSON.stringify({
        op: Opcode.SaveMacro,
        seq: this.seq,
        d: payload,
      })
    );
  }

  public sendTradeAction(payload: TradeActionPayload): void {
    if (!this.ws || this.ws.readyState !== WebSocket.OPEN) return;
    this.seq++;
    this.ws.send(
      JSON.stringify({
        op: Opcode.TradeAction,
        seq: this.seq,
        d: payload,
      })
    );
  }

  public getLayer(z: number): Uint16Array {
    let arr = this.state.layers.get(z);
    if (!arr) {
      arr = new Uint16Array(this.state.chunkSize * this.state.chunkSize);
      this.state.layers.set(z, arr);
    }
    return arr;
  }

  public getLayerVersion(z: number): number {
    return this.state.layerVersions.get(z) ?? 0;
  }

  public getExploredLayer(floor: number): Uint8Array {
    let arr = this.state.exploredByFloor.get(floor);
    if (!arr) {
      arr = new Uint8Array(this.state.chunkSize * this.state.chunkSize);
      this.state.exploredByFloor.set(floor, arr);
    }
    return arr;
  }

  /**
   * Snapshot-buffer interpolation: renders ~1.45 ticks behind live network arrivals so
   * OS/network jitter is absorbed with zero freeze frames and silky 60-144 FPS motion.
   */
  public interpolate(nowMs: number): void {
    const tickMs = 1000 / Math.max(1, this.state.tickRate);
    const renderTime = nowMs - tickMs * 1.45;

    for (const ent of this.state.entities.values()) {
      const s = ent.samples;
      if (s.length === 0) continue;
      if (s.length === 1 || renderTime >= s[s.length - 1].t) {
        const last = s[s.length - 1];
        ent.renderX = last.x;
        ent.renderY = last.y;
        ent.renderZ = last.z;
        continue;
      }

      if (renderTime <= s[0].t) {
        ent.renderX = s[0].x;
        ent.renderY = s[0].y;
        ent.renderZ = s[0].z;
        continue;
      }

      // Find bracketing samples [a, b] where a.t <= renderTime <= b.t
      for (let i = 0; i < s.length - 1; i++) {
        const a = s[i];
        const b = s[i + 1];
        if (renderTime >= a.t && renderTime <= b.t) {
          const span = Math.max(1, b.t - a.t);
          const alpha = (renderTime - a.t) / span;
          ent.renderX = a.x + (b.x - a.x) * alpha;
          ent.renderY = a.y + (b.y - a.y) * alpha;
          ent.renderZ = a.z + (b.z - a.z) * alpha;
          break;
        }
      }

      // Trim expired samples older than renderTime (keeping 1 prior anchor)
      while (s.length > 2 && s[1].t < renderTime - 20) {
        s.shift();
      }

      // Mark tiles inside Hero & owned Followers' (Depth 1 & 2) vision circles on their exact floor as explored
      if (isEntityOwnedBy(ent, this.state.selfId)) {
        this.markExplored(ent.renderX, ent.renderY, Math.max(10, ent.sightRange), ent.floor);
      }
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

  private markExplored(wx: number, wy: number, radius: number, floor: number): void {
    const size = this.state.chunkSize;
    const explored = this.getExploredLayer(floor);
    const rInt = Math.ceil(radius);
    const minX = Math.max(0, Math.floor(wx) - rInt);
    const maxX = Math.min(size - 1, Math.floor(wx) + rInt);
    const minY = Math.max(0, Math.floor(wy) - rInt);
    const maxY = Math.min(size - 1, Math.floor(wy) + rInt);
    const rSq = radius * radius;
    for (let ty = minY; ty <= maxY; ty++) {
      const row = ty * size;
      const dy = ty + 0.5 - wy;
      for (let tx = minX; tx <= maxX; tx++) {
        if (explored[row + tx]) continue;
        const dx = tx + 0.5 - wx;
        if (dx * dx + dy * dy <= rSq) {
          explored[row + tx] = 1;
        }
      }
    }
  }

  private pushSample(ent: ClientEntity, now: number, x: number, y: number, z: number): void {
    const s = ent.samples;
    if (s.length > 0) {
      const last = s[s.length - 1];
      // If entity was idle for a while, anchor its start right before this new step so it glides smoothly
      const tickMs = 1000 / Math.max(1, this.state.tickRate);
      if (now - last.t > tickMs * 1.8) {
        s.length = 0;
        s.push({ t: now - tickMs, x: ent.renderX, y: ent.renderY, z: ent.renderZ });
      }
    }
    s.push({ t: now, x, y, z });
    if (s.length > 8) {
      s.shift();
    }
  }

  private handlePacket(env: PacketEnvelope): void {
    const now = performance.now();
    switch (env.op) {
      case Opcode.Welcome: {
        const d = env.d as WelcomePayload;
        this.state.selfId = d.selfId;
        this.state.tickRate = d.tickRate;
        this.state.chunkSize = d.chunkSize;
        if (d.items) this.state.itemCatalog = d.items;
        this.state.z0 = new Uint16Array(d.chunkSize * d.chunkSize);
        this.state.z1 = new Uint16Array(d.chunkSize * d.chunkSize);
        this.state.layers.clear();
        this.state.layerVersions.clear();
        this.state.layers.set(0, this.state.z0);
        this.state.layers.set(1, this.state.z1);
        this.state.explored = new Uint8Array(d.chunkSize * d.chunkSize);
        this.state.exploredByFloor.clear();
        this.state.exploredByFloor.set(0, this.state.explored);
        this.state.z0Version++;
        break;
      }

      case Opcode.ChunkSnapshot: {
        const d = env.d as ChunkSnapshotPayload;
        for (const layer of d.layers) {
          const target = this.getLayer(layer.z);
          target.fill(0);
          let idx = 0;
          for (const [tileId, count] of layer.rle) {
            for (let i = 0; i < count && idx < target.length; i++) {
              target[idx++] = tileId;
            }
          }
          if (layer.z === 0) {
            this.state.z0 = target;
            this.state.z0Version++;
          } else if (layer.z === 1) {
            this.state.z1 = target;
          }
          this.state.layerVersions.set(layer.z, (this.state.layerVersions.get(layer.z) ?? 0) + 1);
        }
        break;
      }

      case Opcode.TileDeltaBatch: {
        const d = env.d as TileDeltaBatchPayload;
        const size = this.state.chunkSize;
        for (const tile of d.t) {
          if (tile.x < 0 || tile.x >= size || tile.y < 0 || tile.y >= size) continue;
          const idx = tile.y * size + tile.x;
          const target = this.getLayer(tile.z);
          target[idx] = tile.tileId;
          if (Math.abs(tile.z) % 2 === 0) {
            this.state.layerVersions.set(tile.z, (this.state.layerVersions.get(tile.z) ?? 0) + 1);
            if (tile.z === 0) this.state.z0Version++;
          }
        }
        break;
      }

      case Opcode.EntitySpawn: {
        const d = env.d as EntitySpawnPayload;
        const existing = this.state.entities.get(d.id);
        const nextFloor = d.floor ?? existing?.floor ?? 0;
        const floorChanged = existing !== undefined && existing.floor !== nextFloor;
        const samples: PosSample[] = existing && !floorChanged
          ? [...existing.samples, { t: now, x: d.x, y: d.y, z: d.z }]
          : [{ t: now, x: d.x, y: d.y, z: d.z }];
        this.state.entities.set(d.id, {
          id: d.id,
          renderX: existing && !floorChanged ? existing.renderX : d.x,
          renderY: existing && !floorChanged ? existing.renderY : d.y,
          renderZ: existing && !floorChanged ? existing.renderZ : d.z,
          floor: nextFloor,
          samples,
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
          ownerId: d.owner ?? null,
          rootOwnerId: d.rootOwner ?? d.owner ?? null,
          depth: d.depth ?? 0,
          sightRange: d.sight ?? 14,
          anima: d.anima ?? existing?.anima ?? 0,
          passiveOn: d.passive ?? existing?.passiveOn ?? false,
          hitFlashUntilMs: existing?.hitFlashUntilMs ?? 0,
        });
        if (d.id === this.state.selfId && this.state.playerFloor !== nextFloor) {
          this.state.playerFloor = nextFloor;
          this.state.viewedFloor = nextFloor;
        }
        break;
      }

      case Opcode.EntityDeltaBatch: {
        const d = env.d as EntityDeltaBatchPayload;
        for (const delta of d.e) {
          const ent = this.state.entities.get(delta.id);
          if (!ent) continue;
          if (delta.x !== undefined || delta.y !== undefined || delta.z !== undefined) {
            const last = ent.samples[ent.samples.length - 1] ?? {
              t: now,
              x: ent.renderX,
              y: ent.renderY,
              z: ent.renderZ,
            };
            const nx = delta.x ?? last.x;
            const ny = delta.y ?? last.y;
            const nz = delta.z ?? last.z;
            this.pushSample(ent, now, nx, ny, nz);
          }
          if (delta.yaw !== undefined) ent.yaw = delta.yaw;
          if (delta.hp !== undefined) ent.hp = delta.hp;
          if (delta.st !== undefined) ent.state = delta.st;
          if (delta.ai !== undefined) ent.aiGoal = delta.ai;
          if (delta.anima !== undefined) ent.anima = delta.anima;
          if (delta.passive !== undefined) ent.passiveOn = delta.passive;
          if (delta.floor !== undefined) {
            if (ent.floor !== delta.floor) {
              ent.samples.length = 0;
              if (delta.x !== undefined) ent.renderX = delta.x;
              if (delta.y !== undefined) ent.renderY = delta.y;
              if (delta.z !== undefined) ent.renderZ = delta.z;
              ent.samples.push({ t: now, x: ent.renderX, y: ent.renderY, z: ent.renderZ });
            }
            ent.floor = delta.floor;
            if (ent.id === this.state.selfId && this.state.playerFloor !== delta.floor) {
              this.state.playerFloor = delta.floor;
              this.state.viewedFloor = delta.floor;
            }
          }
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
          this.onWorldEvent?.(ev);
          if (ev.type === "attack_hit") {
            const victim = this.state.entities.get(ev.src);
            if (victim) victim.hitFlashUntilMs = now + 110;
            if (ev.val !== undefined) {
              this.state.floatingTexts.push({
                x: ev.pos[0],
                y: ev.pos[1] - 0.5,
                floor: ev.floor ?? this.state.playerFloor,
                text: `-${Math.round(ev.val)}`,
                color: ev.color ?? "#ff5555",
                createdMs: now,
              });
            }
          } else if (ev.type === "heal_num" && ev.val !== undefined) {
            this.state.floatingTexts.push({
              x: ev.pos[0],
              y: ev.pos[1] - 0.5,
              floor: ev.floor ?? this.state.playerFloor,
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
          const entryFloor = entry.floor ?? entry.z ?? 0;
          this.state.intelPins = this.state.intelPins.filter(
            (p) =>
              !(
                (p.floor ?? p.z ?? 0) === entryFloor &&
                p.verb === entry.verb &&
                Math.abs(p.x - entry.x) <= 2 &&
                Math.abs(p.y - entry.y) <= 2
              )
          );
          this.state.intelPins.push({
            ...entry,
            floor: entryFloor,
            source: d.source,
            revealedAtMs: now,
          });
        }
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
        this.state.projectilesUpdatedMs = now;
        this.state.telegraphs = d.tel;
        this.state.abilitySlots = d.slots;
        this.state.autoTargetId = d.autoId;
        this.state.attackRange = d.atkRange;
        this.state.moveGoal = d.moveGoal;
        this.state.playerAnima = d.anima;
        this.state.playerMp = d.mp ?? this.state.playerMp;
        this.state.playerMaxMp = d.maxMp ?? this.state.playerMaxMp;
        this.state.playerPassiveOn = d.passiveOn;
        this.state.playerPassiveName = d.passiveName ?? "Overdrive";
        this.state.playerPassiveDrain = d.passiveDrain;
        this.state.playerBlood = d.blood ?? 0;
        this.state.playerKills = d.kills ?? 0;
        this.state.playerMagicCasts = d.magicCasts ?? 0;
        this.state.playerEvoLocked = d.evoLocked ?? false;
        this.state.playerArchetype = d.archetype ?? "human";
        if (d.unlockedFollowers) this.state.unlockedFollowers = d.unlockedFollowers;
        this.state.queuedMods = d.queuedMods ?? [];
        if (d.knownSkills) this.state.knownSkills = d.knownSkills;
        if (d.macros) this.state.macros = d.macros;
        if (d.evoTree) this.state.evoTree = d.evoTree;
        if (d.inventory) this.state.inventory = d.inventory;
        if (d.currentFloor !== undefined && d.currentFloor !== this.state.playerFloor) {
          this.state.playerFloor = d.currentFloor;
          this.state.viewedFloor = d.currentFloor;
        }
        if (d.claims) this.state.claims = d.claims;
        if (d.shops) this.state.shops = d.shops;
        this.state.equippedWeapon = d.weapon ?? null;
        this.state.equippedArmor = d.armor ?? null;
        this.state.foodBuff = d.foodBuff ?? null;
        this.state.foodBuffSec = d.foodBuffSec ?? 0;
        this.state.wildernessAnimaPool = d.wildAnima;
        break;
      }

      case Opcode.NpcDialogue: {
        const d = env.d as NpcDialoguePayload;
        this.state.activeDialogue = d;
        this.onDialogue?.(d);
        break;
      }

      case Opcode.DebugResponse: {
        const d = env.d as DebugResponsePayload;
        this.onDebugResponse?.(d);
        break;
      }
    }
  }
}
