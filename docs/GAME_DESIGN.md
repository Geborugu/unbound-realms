# Unbound Realms — Game Design & AI Onboarding Guide

> **For AI Assistants & New Contributors:** Read this file FIRST when starting a new session. It captures the exact vision, non-negotiable design rules, scrapped ideas, codebase layout, wire protocol, completed work, and prioritized roadmap for **Unbound Realms**.

---

## 1. Quick Onboarding Summary

- **Title:** Unbound Realms (`https://github.com/Geborugu/unbound-realms`)
- **Genre:** Harsh, **full-loot PvP everywhere** 2D pixel-art **RTS-MMORPG** sandbox built on a **3D-ready renderer-agnostic protocol** (`X, Y, Z, Floor`).
- **Inspirations / Tone:** *Goblin Slayer* (harsh world, no safe havens, clever memory-driven mobs), *Overlord* (multi-floor Nazarick dungeons, scripted NPC armies & buff/spell macros), *Tensura* (automatic hidden race evolutions & unique skills), *Rust* (destructible Claim Totems & base raiding), *Albion Online* (full-loot economy, right-click move), *League of Legends* (unlocked RTS camera, orb-walking auto-attacks, skillshots/telegraphs).
- **License:** **PolyForm Noncommercial License 1.0.0** (`PolyForm-Noncommercial-1.0.0`). Strictly **non-commercial** — see [LICENSE](../LICENSE) and [NOTICE](../NOTICE).
- **Development Style:** Explicitly **vibecoded** (AI-assisted). Keep that notice visible in `README.md`.

---

## 2. Non-Negotiable Design Pillars

### 2.1 True Entity Symmetry ("Zero Player Privilege")
There are **no special player classes or hidden player-only mechanics**. Players, Wild AI mobs, and Lua Followers share the exact same `Entity` structure:
- `InventoryComponent`, `ProgressionComponent`, `BodyComponent`, `VitalsAndStatsComponent`, `CombatStateComponent`.
- Only `Identity.Brain` differs (`PlayerControlled`, `UtilityAi`, `LuaFollower`).
- Every entity pays the same **Anima** and **MP** costs, gains **Skill Mastery (`0–100%`)**, tracks **Kills / Deaths / Blood**, casts **Spell Macros**, drops **Loot Bags** on death, and can **automatically evolve** into higher tiers.

### 2.2 Harsh Full-Loot Everywhere (ZERO Artificial Safe Zones)
- There are **no green/blue safe zones** and no invulnerable merchant NPCs.
- Players build walls, `1×1` doors, `3×1` castle gates, and **Claim Totems** — and enforce their own law with scripted Guard Followers.
- Everything can be raided: doors, castle gates, Claim Totems, undefended shopkeepers, and trade caravans.

### 2.3 Controls & RTS Feel
- **Unlocked LoL/RTS Camera** by default: `Middle-Drag`, `Arrow Keys`, or click/drag **Minimap**. `Hold Space` snaps to Hero; `[Y]` toggles camera lock; optional Edge-Scroll toggle in HUD.
- **Right-Click** moves/attacks/commands selected unit(s); **Left-Drag** marquee box-selects owned units (`Hero` + `Followers`).
- **Control Groups:** `Ctrl+1..4` binds, `1..4` selects (double-tap snaps camera).
- **Server-Authoritative Per-Floor Shared-Vision Fog of War:** Hero + owned Followers (Depth 1 & 2) carve vision circles strictly on their own `Floor`.

### 2.4 Main Resource: `Anima`
- Replaces XP, levels, and currency for power.
- Used for active skills, **Overdrive Passive** upkeep (`/sec`), binding followers, reviving 2nd-death corpses (`50%` Anima), and unlocking child skills / copying skills (`180 Anima`, starts at `0%` mastery).
- **Creation Tax -> Wilderness Anima Pool:** Binding followers taxes Anima (scaling with follower count and chain depth `~36–43%` for Depth-2 sub-followers) and feeds the **Wilderness Anima Pool**, which buffs wild mobs so empires make the world more dangerous.
- **Death Rules:**
  - **Player:** Drops `70%` Anima orb + full inventory `loot_bag`.
  - **Follower (2-Death Rule):** 1st death drops `40%` Anima orb + full inventory `loot_bag` and respawns at `HomeX/HomeY/HomeFloor` (`on_first_death`). 2nd death drops full inventory `loot_bag` and leaves a physical revivable `follower_corpse` (`50%` Anima to revive).
  - **Wild Mob:** Drops `100%` Anima orb + Memory Shard (with cryptic evolution rumors) + `loot_bag` if carrying items.

### 2.5 Automatic Hidden Branching Evolution Tree (Wiki/Discovery Style)
- **Zero manual evolve buttons.** Evolutions trigger **automatically** on hidden world conditions (`on_death`, `on_kill`, `on_cast`, `on_anima_gain`), e.g.:
  - `Human -> Lesser Undead -> Bone Mage -> Arch-Lich`
  - `Human -> Dhampir -> Blood Noble -> Crimson Vampire`
  - `Goblin -> Hobgoblin -> Ogre Warlord`
  - `Slime -> Predator Slime -> Demon Slime`
- UI (`[K] -> Evo Tree`) shows only the player's walked lineage plus `???` silhouettes for undiscovered branches.
- Evolved wild mobs drop cryptic evolution hints inside **Memory Shards**.

### 2.6 Classless Skills & Composable Spell Macros (`Q W E R`)
- Skills are tagged by **`Category`** (`Weapon` | `Magic` | `Race` | `Unique`) × **`Kind`** (`Active` | `Modifier` | `Passive`).
- Cheap one-shot **Next-Cast Modifiers** (`empower_next`, `frost_infuse`, `vampiric_infuse`, `split_cast`, `quicken_next`) chain with an Active spell into a **1-button Macro** so players don't drain massive passive Anima upkeep just to land a combo.
- Mastering a skill to `100%` unlocks its child skill for an Anima fee; followers use the exact same `act.castMacro` / `act.castSkill` API.

### 2.7 Emergent Physical NPC Shops, Trade Caravans & Full-Loot Bags
- **No global magic shop menus.** Players turn their NPC followers into physical **Shopkeepers**.
- Players and Followers walk up locally (`<= 5.8` tiles, same floor), **talk** (`[H]` / `[N]` or `act.talk`), and **barter** (`on_trade_offer(customerId, item, qty, relation)` -> `act.tradeAccept(giveItem, giveQty)`).
- Passing `relation` (`"ally"` vs `"outsider"`) lets scripts charge custom prices (e.g., friend discounts, refusing raiders, yelling `GUARDS!` on attack).
- **Autonomous Trade Caravans:** A Courier Follower can be funded with gold, scan nearby shops (`ctx.scanShops(radius)`), walk across the map, buy goods with `act.offerTrade(...)`, haul them home, and deliver them via `act.transferItem(...)`.
- Shopkeepers and Couriers are **100% attackable** and drop physical **`loot_bag`** items containing all carried stock/gold on death.

### 2.8 Nazarick-Style Multi-Floor Building (`Floor -2` .. `Floor +2`) & Claim Totems
- Sparse layer scheme on `Chunk32` (`64×64`):
  - `GroundLayer(floor) = floor * 2`
  - `StructLayer(floor) = floor * 2 + 1`
  - Floor `0` (Surface) stays backwards-compatible with `Z0`/`Z1`.
  - Underground `B1 (-1)` / `B2 (-2)`: `stone_floor` (`5`) + diggable `underground_rock` (`110`, yields `stone` + `25%` chance `gold`).
  - Upper stories `2F (+1)` / `3F (+2)`: empty air/void (`0`) until expanded with `wood_floor` (`4`).
- `stairs_down` auto-carves a `3×3` chamber below and links a paired `stairs_up`; `stairs_up` lays a `3×3` landing above and links a paired `stairs_down`. Destroying either end cleans up both paired stairs.
- **Multi-tile structures:** `1×1` `wood_door` (`106`/`107`) and `3×1` `castle_gate` (`108`/`109`), owner/faction locked (`[H]` toggles open/closed), smashable during raids.
- **Claim Totems (`113`):** Radius-9 column spanning `±2` floors. Blocks outsider building and natural rock digging until raided/smashed. Enables Player-Law Guard scripting via `ctx.isTrespasser(entityId)` and `ctx.inOwnClaim()`.

### 2.9 Explicitly Scrapped — DO NOT Re-Introduce
- Artificial safe zones (green/blue protected zones)
- Player-drawn pixel art tools
- Manual "Click to Evolve" buttons
- Global/teleporting shop menus
- Invulnerable NPCs or player-only stat/mechanic privileges

---

## 3. Technical Stack & Repository Map

- **Server:** Authoritative C# (`.NET 8`), `30 Hz` fixed-tick simulation, WebSockets (JSON today, structured to migrate to MessagePack/binary later), **MoonSharp** Lua sandbox behind `IScriptVm`.
- **Client:** TypeScript + Vite + plain HTML5 Canvas 2D (`Z0` ground / `Z1` Y-sorted / `Z2+` flying). Simulation state is strictly `(X, Y, Z, Floor)` and renderer-agnostic for future 3D/WebGL expansion.

### Data Catalog (`data/`)
| File | Purpose |
| :--- | :--- |
| `data/archetypes.json` | Data-driven entity forms (`human`, `goblin`, `hobgoblin`, `ogre_warlord`, `slime`, `predator_slime`, `demon_slime`, `lesser_undead`, `bone_mage`, `lich`, `dhampir`, `blood_noble`, `vampire`, `vampire_spawn`, `skeleton`, `dragon`) |
| `data/abilities.json` | Classless `Weapon`/`Magic`/`Race`/`Unique` skills, Next-Cast Modifiers, child unlocks & payloads |
| `data/evolutions.json` | Hidden automatic branching evolution graph + Memory Shard `rumorHint` strings |
| `data/tiles.json` | Tile IDs (`0–5`, `101–114`, incl. `gold_vein`), solidity, destructibility, HP & tags |
| `data/items.json` | Craftable gear (`stone_blade`, `iron_greatsword`, `siege_hammer`, `leather_vest`, `iron_plate`), temp food buffs (`roasted_steak`, `mana_stew`), `blood_vial` & raw materials |

### Server (`server/`)
| File | Purpose |
| :--- | :--- |
| `Program.cs` | ASP.NET Core host, `/ws`, `/health`, `/admin/save`, `/admin/reset`, `--benchmark`, `--no-save` |
| `Data/GameDataCatalog.cs` | Loads all `data/*.json` definitions |
| `Net/Protocol.cs` | Renderer-agnostic packet envelopes, opcodes (`0x00–0x14`), DTOs |
| `Net/WebSocketGateway.cs` | Thread-safe WebSocket session manager & entity ID allocator |
| `Simulation/WorldSimulation.cs` | Fixed-tick loop, combat, macros, fog-of-war, deaths, loot bags, talk/trade, deltas |
| `Simulation/WorldItem.cs` | Ground items (`meat`, `memory_shard`, `anima_orb`, `follower_corpse`, `loot_bag`) + `FallenFollowerSnapshot` |
| `Simulation/Ecs/Components.cs` | Unified `Entity`, `TransformComponent` (`X,Y,Z,Floor`), `InventoryComponent`, `ProgressionComponent` |
| `Simulation/Ecs/TransformationService.cs` | Live archetype swapping & hitbox/wall-crush validation |
| `Simulation/Ecs/EvolutionTreeService.cs` | Symmetric automatic evolution evaluation + spoiler-free `???` tree builder |
| `Simulation/Combat/CombatObjects.cs` | `CombatStateComponent`, macros, queued modifiers, `ActiveProjectile`, `ActiveTelegraph` |
| `Simulation/Spatial/Chunk32.cs` | `64×64` sparse multi-floor layer grid (`MinFloor=-2`, `MaxFloor=2`), carved `B1`/`B2` dungeon caverns & `gold_vein`s, RLE encoding |
| `Simulation/Spatial/GridPathfinder.cs` | Zero-alloc 8-dir floor-aware A\* pathfinder with radius-aware wall-clearance centering for large forms (Dragons/Warlords) |
| `Simulation/Spatial/SpatialHashGrid.cs` | `O(1)` radius query grid |
| `Simulation/Structures/WorldStructureManager.cs` | Multi-tile doors/gates, paired stairs, Claim Totems, digging/raiding |
| `Simulation/Economy/TradeAndShopService.cs` | Active NPC shop listings, dynamic item validation via `data/items.json`, atomic swaps & owner stock/withdraw |
| `Simulation/Economy/CraftingService.cs` | Unified crafting, equipment swapping & consumable/Blood Vial usage shared symmetrically by Players and Crafter Followers |
| `Simulation/Debug/DebugCommandService.cs` | Server-authoritative debug console (`tp`, `floor`, `anima`, `give`, `equip`, `morph`, `spawn`, `skill`, `god`, `inspect`, `entities`, `heal`, `save`, `reset`; disable with `--no-debug`) |
| `Simulation/Ai/MemoryComponent.cs` | Compact `SocialTable16` + `EpisodicRing16` (`24 B` structs) + gossip transfer |
| `Simulation/Ai/GoblinAiSystem.cs` | Floor-aware Utility AI (scavenge/auto-equip loot, eat/heal, gossip, pack warcry/flanking, smart Shopkeeper/Caravan targeting, Claim/Gate raiding, apex fear, dodge telegraphs, fortify) |
| `Simulation/Scripting/IScriptVm.cs` | Sandbox interface, `FollowerCommandBuffer`, `ScannedShopInfo`, host bridge contract |
| `Simulation/Scripting/MoonSharpVm.cs` | Shared-host isolated Lua VM with strict whitelist & instruction quotas |
| `Simulation/Scripting/FollowerComponent.cs` | Per-follower state, bandwidth tier, manual RTS orders, `HomeFloor`, throttles |
| `Simulation/Scripting/FollowerScheduler.cs` | Power Budget throttling, event dispatch (`on_owner_died`, `on_first_death`, `on_anima_reached`, `on_command`, `on_talk`, `on_trade_offer`) |
| `Simulation/Persistence/WorldSnapshotService.cs` | Atomic JSON snapshot persistence (`Version: 2` with `LayersRle` for all floors) |
| `Benchmarks/StressBenchmarkRunner.cs` | Headless `1,000 Goblins + 100 Lua Followers` benchmark |

### Client (`client/src/`)
| File | Purpose |
| :--- | :--- |
| `protocol.ts` | TypeScript mirror of server opcodes & DTOs |
| `net/SocketClient.ts` | WebSocket client, interpolation buffer, per-floor `exploredByFloor` fog, dialogue/debug/SFX event hooks |
| `audio/SoundEngine.ts` | Zero-dependency procedural WebAudio SFX synthesizer (throttled combat, spells, chain arcs, doors/stairs, alarms, evolution fanfare) |
| `render2d/PixelArtAtlas.ts` | Offscreen-cached dark-fantasy pixel sprite atlas (all archetypes, 2-frame animations, white hit-flash silhouettes, paperdoll weapons/armor, world items, props) |
| `render2d/PixelRenderer.ts` | Autotiled pixel-art renderer (shorelines, dithered edges, 2.5D cliff/joist depth, dynamic fire/totem/ore glow, vignette, paperdoll gear, multi-floor layers, claim rings, fog, minimap) |
| `ui/blockTranspiler.ts` | Visual Block AST -> deterministic MoonSharp Lua transpiler |
| `ui/BlockEditor.ts` | Drag-and-drop no-code rule builder with templates (`Harvester`, `Kiter`, `Empire Lt.`, `Law Guard`, `Shopkeeper`, `Caravan`) |
| `main.ts` | RTS camera, box-select, control groups, `[K]` Skills/Macros/Tree drawer, `[V]` Build Palette, `[H]`/`[N]` Talk & Barter modal |

### WebSocket Opcodes
- **Server -> Client:** `0x00 Welcome`, `0x01 ChunkSnapshot`, `0x02 TileDeltaBatch`, `0x03 EntitySpawn`, `0x04 EntityDeltaBatch`, `0x05 EntityDespawn`, `0x06 WorldEventBatch`, `0x07 FollowerTelemetry`, `0x08 MapIntelReveal`, `0x09 WorldItemSync`, `0x0A AiDebugSnapshot`, `0x0B CombatStateSync`, `0x0C NpcDialogue`, `0x0D DebugResponse`.
- **Client -> Server:** `0x10 PlayerInput`, `0x11 UploadScript`, `0x12 RtsCommand`, `0x13 SaveMacro`, `0x14 TradeAction`, `0x15 DebugCommand`.

### Key Lua Follower API Surface
- `ctx`: `self()`, `home()` (incl. `floor`), `owner()` (incl. `floor`), `scanEntities(r, filter)`, `scanTiles(r, tag)`, `scanTelegraphs()`, `scanShops(r)`, `findPath(x, y)`, `inventoryCount(item)`, `isTrespasser(id)`, `inOwnClaim()`.
- `mem`: `get(k)`, `set(k, v)` (bounded 32 keys).
- `act`: `move(dx, dy)`, `moveTo(x, y)`, `attack(id)`, `cast(slot, tx, ty)`, `castMacro(slotOrId, tx, ty)`, `castSkill(skillId, tx, ty)`, `harvest(tx, ty)`, `dig(tx, ty)`, `build(tx, ty, tileId)`, `say(msg)`, `setPassive(bool)`, `spawnFollower(arch, seedAnima)`, `sacrifice()`, `setShop(buyItem, buyQty, sellItem, sellQty)`, `tradeAccept(giveItem, giveQty)`, `talk(targetId, msg)`, `offerTrade(targetId, offerItem, offerQty)`, `transferItem(targetId, item, qty)`, `craft(itemId)`, `equip(itemId)`, `useItem(itemId)`, `useStairs(tx?, ty?)`, `toggleDoor(tx?, ty?)`.
- **Event Callbacks:** `on_tick()`, `on_owner_died(deadOwnerId)`, `on_first_death()`, `on_anima_reached(anima)`, `on_command(cmd, x, y)`, `on_talk(speakerId, msg, relation)`, `on_trade_offer(buyerId, item, qty, relation)`.

---

## 4. Status: Completed vs. Remaining Work

### Completed
- [x] **Phases 0–5:** Authoritative fixed-tick server, RLE chunks, JSON archetypes, Memory-Driven Goblin AI, MoonSharp sandbox, Albion/LoL combat, Visual Block-to-Lua transpiler, Spatial Hash Grid, headless `1,000+100` benchmark (`7.91 MB`, `11.03 ms` avg tick).
- [x] **Milestone A:** `64×64` harsh wilderness (no safe zones), unlocked LoL/RTS camera, marquee select + `Ctrl+1..4`, Shared-Vision Fog of War, Anima + Wilderness Tax Pool, Overdrive Passive upkeep, Two-Death follower corpses.
- [x] **Milestone B:** Permanent apex evolutions, Skill Mastery (`0–100%`), Child Skill Unlocks, Skill Copy (`180A` -> `0%`), Depth-2 sub-followers with scaling chain tax, event-driven Lua triggers.
- [x] **Core Overhaul:** True Entity Symmetry, Automatic Hidden Branching Evolution Tree (`???` spoiler-free UI + Memory Shard rumors), Classless Skill Taxonomy, 1-button Composable Spell Macros (`Q W E R`).
- [x] **Milestone C:** Multi-floor Nazarick building (`-2..+2`), underground digging, `1×1` doors & `3×1` castle gates, Claim Totems + Player-Law Guard scripting.
- [x] **Physical NPC Shops, Caravans & Full-Loot Bags:** Local `on_talk` / `on_trade_offer`, `ctx.scanShops`, `act.offerTrade`, `act.transferItem`, autonomous follower-to-follower trade caravans, vulnerable shopkeepers dropping `loot_bag`s.
- [x] **Multi-Floor Bugfix Pass:** Floor-aware water speed, stair destination validation, paired stair cleanup, per-floor fog/VFX/minimap isolation, cross-floor combat/item/flight fixes, `2F` void waypoint stop, preview-floor build guard, `v2` multi-floor snapshot persistence.
- [x] **Offline Empires & Full World Persistence (`v3`):** Persistent `account`/`name` reconnect identity (`localStorage` + HUD Reconnect/New), full snapshot persistence (`LayersRle`, `StructureRecord`s, `ShopListing`s, `SavedPlayerDto`s, live `SavedFollowerDto`s with `MemoryKv`/macros/progression, `WorldItem`s, `WildernessAnimaPool`), 30s background auto-save, and **offline-living followers** that keep guarding claims & running shops while owners are offline!
- [x] **Crafting, Gear, Food Buffs & Blood Vials:** Data-driven `data/items.json` catalog (weapons with `siegeMult`, armor, temporary food buffs, `blood_vial`), symmetric `EquipmentComponent` + `CraftingService` for Players & Crafter Followers (`act.craft`, `act.equip`, `act.useItem`, `[I]` Bag/Craft drawer), dynamic shop item validation, living mob `meat` + `blood_vial` drops, persisted equipment, and full-loot gear drops inside `loot_bag`s!
- [x] **Wild NPC AI Overhaul ("Goblin Slayer" Living World):** Wild mobs scavenge `loot_bag`s & `anima_orb`s, **auto-equip looted weapons/armor** (displayed in Wild Minds HUD) & eat food when wounded, recognize all apex threats (`dragon`, `vampire`, `lich`, `ogre_warlord`, `demon_slime`), scan/raid `claim_totem` / `castle_gate` / `wood_door` / `wood_wall` per floor (siege-weapon bonus), prioritize vulnerable Shopkeepers/Caravans, rally packs via `WARCRY` + flanking lanes, manage Overdrive/skills symmetrically, and auto-evolve from the Wilderness Anima Pool!
- [x] **Multi-Floor Follower Navigation & Subterranean `B1`/`B2` Dungeons:** Public dungeon stairs at `(20, 32)` leading to carved `B1` West Crypt, aligned 3-tile-wide corridor, and East Mine Vault (`gold_vein` `114` yielding `+3 Gold, +2 Stone`), plus `B2` Deep Abyssal Vault guarded by the **`Abyssal Warlord`** boss (`ogre_warlord`, `siege_hammer` + `iron_plate`) & acolytes; radius-aware A\* corridor centering for Dragons/Warlords; Lua/Block follower APIs (`act.useStairs(tx?, ty?)`, `act.toggleDoor(tx?, ty?)`, `ctx.home().floor`, `ctx.owner().floor`) and **Deep Miner** template/preset!
- [x] **Expanded Classless Skills, Game Feel & Debug Console:** New Weapon styles (`dagger_lunge` -> `phantom_flurry` with **Bleed DoT**, `bow_volley` -> `rain_of_arrows`), Magic schools (`fireball` -> `meteor_strike` with AoE siege damage, `stone_barrier`, `necrotic_bolt`), Next-Cast Modifiers (`chain_bounce` lightning arcs, `siege_breaker` `2.5x` structure damage), procedural WebAudio SFX (`[M]` mute), pooled pixel particle trails, contextual `[H]`/`[X]` hover prompts, and in-game **Debug Console (`~` / `` ` ``)** (`Opcode.DebugCommand = 0x15` / `DebugResponse = 0x0D`, `--no-debug` to disable)!
- [x] **Floor-Scoped Intel & Upper-Floor Structural Stability:** Memory Shard & barter Intel Pins now carry exact `floor` tags and render/deduplicate strictly per `viewedFloor` (main view + minimap, with `[F0]`/`[+1]`/`[B1]` badges in HUD); upper-floor (`+1/+2`) construction enforces load-bearing vertical supports beneath walls/gates/stairs with a max **2-tile cantilever overhang**, golden support corner-bracket indicators, cascade collapse when supports are smashed, and falling entities/items taking `25 HP/floor` fall damage!
- [x] **2D Pixel Art & Dark-Fantasy UI Overhaul:** Added pre-baked `PixelArtAtlas.ts` with outlined 3-tone pixel sprites for all archetypes/evolutions (2-frame walk/flap + silhouette-preserving white hit-flash + directional flip), paperdoll gear overlays (for players & armed wild mobs), autotiled terrain (water shorelines, dithered dirt, planked oak with 2.5D joists, cavern rock cliff faces, starry void sky), dynamic campfire/totem/ore glow halos + floor vignettes, and an Obsidian-Gilded dark-fantasy RPG UI (vital HP/MP/Anima bars, redesigned action dock, gilded minimap, `<kbd>` control strip, custom scrollbars, `IDE [L]` quick button)!
- [x] **SDXL + `pixel-art-xl` Sprite Pack (v2 — *Resurrect 64*):** All **32** transparent dark-fantasy sprites (`17` entities, `6` props, `5` items, `4` gear) generated via **full 24-step SDXL Base 1.0 + `nerijs/pixel-art-xl` (`DPM++ Karras`, no LCM)** with alpha halo erosion, **dominant-color mode cell sampling** (zero `BOX` blur), orphan-pixel cleanup, `#14101a` 1px outlines, and **1:1 native `32×32`-scale PNG loading** in `PixelArtAtlas.ts` — locked to the shared Lospec ***Resurrect 64*** palette synced with `PixelRenderer.ts` terrain, water, planks, walls, and dungeon cliffs!
- [x] **Mob Bravery, Cornered AI & Anti-Raid Stair Blocking:** Replaced hair-trigger combat fear (`+42/hit`) with proportional damage-ratio morale (`+3..+14` on mortals, pack courage, fearless undead/bosses across direct hits, witnesses, and gossip, plus floor-scoped witness checks); added 12-angle walkable escape-tile search, anti-stuck watchdog, and **cornered Last Stand** (`CORNERED!` emote turning around to fight instead of rubbing walls); blocked placing `stairs_up` / `stairs_down` straight through existing player-built `wood_floor` tiles on adjacent floors (with red build-ghost preview)!

### What To Build Next (Prioritized Roadmap)
1. **World Scale & 3D/WebGL Path *(Next Up)*:**
   - Multi-chunk streaming (`4×4` / `256×256`+ world with biomes), binary MessagePack packets, and a 3D/WebGL client consuming the exact same WebSocket contract.

---

## 5. Developer Workflow & Environment Notes

### Build & Run
```powershell
# Server (default http://localhost:5050, pass --no-save to disable snapshot persistence)
dotnet build server\SandboxMmo.Server.csproj -c Release
dotnet run --project server\SandboxMmo.Server.csproj -c Release -- --no-save

# Headless Stress Benchmark (1,000 Goblins + 100 Lua Followers, 120 ticks)
dotnet run --project server\SandboxMmo.Server.csproj -c Release -- --benchmark 1000 100 120

# Client (http://localhost:5173)
cd client
npm.cmd run build
npm.cmd run dev
```

### Windows / Testing Gotchas
- On Windows PowerShell 5.1, use `;` (not `&&`/`||`) and `npm.cmd` instead of `npm.ps1`.
- Avoid port `5060` in Node/Chromium WebSocket tests (SIP restricted port); use `5058`/`5059`.
- Never commit `bin/`, `obj/`, `dist/`, `node_modules/`, or `data/world_snapshot.json`.
- When adding a new feature touching simulation or protocol, verify both `dotnet build -c Release` (`0 warnings, 0 errors`) and `npm.cmd run build` (`0 errors`), plus a live WebSocket test script against `SandboxMmo.Server.exe --no-save`.
