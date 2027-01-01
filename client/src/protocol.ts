export const Opcode = {
  Welcome: 0x00,
  ChunkSnapshot: 0x01,
  TileDeltaBatch: 0x02,
  EntitySpawn: 0x03,
  EntityDeltaBatch: 0x04,
  EntityDespawn: 0x05,
  WorldEventBatch: 0x06,
  FollowerTelemetry: 0x07,
  MapIntelReveal: 0x08,
  WorldItemSync: 0x09,
  AiDebugSnapshot: 0x0a,
  CombatStateSync: 0x0b,
  NpcDialogue: 0x0c,
  DebugResponse: 0x0d,
  PlayerInput: 0x10,
  UploadScript: 0x11,
  RtsCommand: 0x12,
  SaveMacro: 0x13,
  TradeAction: 0x14,
  DebugCommand: 0x15,
} as const;

export interface PacketEnvelope<T = unknown> {
  op: number;
  tick: number;
  seq: number;
  d: T;
}

export interface ItemDefDto {
  id: string;
  name: string;
  category: string;
  color: string;
  desc: string;
  bonusAtk?: number;
  bonusArmor?: number;
  siegeMult?: number;
  healHp?: number;
  restoreMp?: number;
  buffSec?: number;
  bloodGain?: number;
  recipe?: Record<string, number>;
}

export interface WelcomePayload {
  selfId: number;
  tickRate: number;
  chunkSize: number;
  items?: ItemDefDto[];
}

export interface ChunkLayerDto {
  z: number;
  rle: [number, number][];
}

export interface ChunkSnapshotPayload {
  cx: number;
  cy: number;
  size: number;
  layers: ChunkLayerDto[];
}

export interface TileDeltaDto {
  x: number;
  y: number;
  z: number;
  tileId: number;
}

export interface TileDeltaBatchPayload {
  t: TileDeltaDto[];
}

export interface EntitySpawnPayload {
  id: number;
  x: number;
  y: number;
  z: number;
  yaw: number;
  r: number;
  h: number;
  archetype: string;
  asset: string;
  palette: number;
  scale: number;
  tags: string[];
  faction: number;
  hp: number;
  maxHp: number;
  name: string;
  ai?: string;
  owner?: number;
  rootOwner?: number;
  depth?: number;
  sight?: number;
  anima?: number;
  passive?: boolean;
  floor?: number;
}

export interface EntityDeltaDto {
  id: number;
  x?: number;
  y?: number;
  z?: number;
  yaw?: number;
  hp?: number;
  st?: string;
  ai?: string;
  anima?: number;
  passive?: boolean;
  floor?: number;
}

export interface EntityDeltaBatchPayload {
  e: EntityDeltaDto[];
}

export interface EntityDespawnPayload {
  id: number;
  reason: string;
}

export interface WorldEventDto {
  type: string;
  key: string;
  src: number;
  pos: number[];
  msg?: string;
  val?: number;
  color?: string;
  floor?: number;
}

export interface WorldEventBatchPayload {
  ev: WorldEventDto[];
}

export interface MapIntelEntryDto {
  verb: string;
  x: number;
  y: number;
  z: number;
  tick: number;
  imp: number;
  conf: number;
  label: string;
  floor?: number;
}

export interface MapIntelRevealPayload {
  source: string;
  entries: MapIntelEntryDto[];
}

export interface WorldItemDto {
  id: number;
  key: string;
  x: number;
  y: number;
  z: number;
  anima?: number;
  label?: string;
  floor?: number;
}

export interface WorldItemSyncPayload {
  items: WorldItemDto[];
}

export interface AiMindSummaryDto {
  id: number;
  name: string;
  hp: number;
  maxHp: number;
  goal: string;
  trust: number;
  fear: number;
  memories: number;
  weapon?: string;
  armor?: string;
}

export interface AiDebugSnapshotPayload {
  mobs: AiMindSummaryDto[];
}

export interface FollowerTelemetryItemDto {
  id: number;
  name: string;
  archetype: string;
  depth: number;
  parentId: number;
  status: string;
  tier: number;
  pathfinding: boolean;
  build: boolean;
  bw: number;
  instr: number;
  budget: number;
  wood: number;
  anima: number;
  mp: number;
  maxMp: number;
  deaths: number;
  passive: boolean;
  err?: string;
  lua: string;
  blocks?: string;
  logs: string[];
  stone?: number;
  gold?: number;
  floor?: number;
}

export interface FollowerTelemetryPayload {
  powerUsed: number;
  powerMax: number;
  followers: FollowerTelemetryItemDto[];
}

export interface UploadScriptPayload {
  followerId: number;
  lua: string;
  blocks?: string;
  tier: number;
  pathfinding: boolean;
  build: boolean;
}

export interface ProjectileDto {
  id: number;
  x: number;
  y: number;
  vx: number;
  vy: number;
  r: number;
  color: string;
  floor?: number;
}

export interface TelegraphDto {
  id: number;
  shape: "circle" | "cone";
  x: number;
  y: number;
  yaw: number;
  range: number;
  arc: number;
  r: number;
  prog: number;
  color: string;
  floor?: number;
}

export interface ClaimDto {
  id: number;
  ownerId: number;
  faction: number;
  ownerName: string;
  floor: number;
  x: number;
  y: number;
  r: number;
  hp: number;
  maxHp: number;
}

export interface ShopDto {
  merchantId: number;
  name: string;
  floor: number;
  x: number;
  y: number;
  buyItem: string;
  buyQty: number;
  sellItem: string;
  sellQty: number;
  stock: number;
}

export interface NpcDialoguePayload {
  merchantId: number;
  name: string;
  reply: string;
  isOwner: boolean;
  shop?: ShopDto;
  inventory?: Record<string, number>;
}

export interface TradeActionPayload {
  action: "talk" | "buy_shop" | "offer_trade" | "stock_follower" | "take_follower";
  targetId: number;
  item?: string;
  qty?: number;
  msg?: string;
}

export interface DebugCommandPayload {
  cmd: string;
}

export interface DebugResponsePayload {
  lines: string[];
  ok: boolean;
}

export interface AbilitySlotDto {
  slot: string;
  id: string;
  name: string;
  cd: number;
  maxCd: number;
  color: string;
  mastery: number;
  animaCost: number;
  mpCost: number;
  childId?: string;
  childName?: string;
  childCost: number;
  canUnlock: boolean;
}

export interface KnownSkillDto {
  id: string;
  name: string;
  category: string;
  kind: string;
  animaCost: number;
  mpCost: number;
  cd: number;
  mastery: number;
  color: string;
  childId?: string;
  childName?: string;
  childCost: number;
  canUnlock: boolean;
}

export interface MacroDto {
  id: string;
  name: string;
  slot: string;
  steps: string[];
  totalAnima: number;
  totalMp: number;
}

export interface EvolutionNodeDto {
  id: string;
  displayName: string;
  tier: number;
  unlocked: boolean;
  isCurrent: boolean;
  fromId?: string;
}

export interface SaveMacroPayload {
  slot: string;
  id?: string;
  name: string;
  steps: string[];
  followerId?: number;
}

export interface CombatStateSyncPayload {
  proj: ProjectileDto[];
  tel: TelegraphDto[];
  slots: AbilitySlotDto[];
  autoId: number;
  atkRange: number;
  moveGoal: [number, number] | null;
  anima: number;
  passiveOn: boolean;
  passiveDrain: number;
  wildAnima: number;
  mp: number;
  maxMp: number;
  passiveName: string;
  blood: number;
  kills: number;
  magicCasts: number;
  evoLocked: boolean;
  archetype: string;
  unlockedFollowers?: string[];
  queuedMods?: string[];
  knownSkills?: KnownSkillDto[];
  macros?: MacroDto[];
  evoTree?: EvolutionNodeDto[];
  inventory?: Record<string, number>;
  currentFloor?: number;
  claims?: ClaimDto[];
  shops?: ShopDto[];
  weapon?: string;
  armor?: string;
  foodBuff?: string;
  foodBuffSec?: number;
}

export interface RtsCommandPayload {
  unitIds: number[];
  cmd: "move" | "attack" | "hold" | "resume" | "toggle_passive";
  wx?: number;
  wy?: number;
  targetId?: number;
}

export interface PlayerInputPayload {
  dx: number;
  dy: number;
  dz: number;
  yaw: number;
  act?: string;
  arg?: string;
  tx?: number;
  ty?: number;
  wx?: number;
  wy?: number;
}
