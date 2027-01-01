<div align="center">

# 🐉 Unbound Realms

**A data-driven 2D pixel-art sandbox MMORPG with unrestricted morphing, memory-driven emergent AI, and Lua-programmable followers — built to expand seamlessly into 3D/WebGL.**

[![Vibecoded](https://img.shields.io/badge/Vibecoded-100%25%20AI--Assisted-blueviolet?style=for-the-badge&logo=sparkles)](https://github.com/Geborugu/unbound-realms)
[![.NET 8](https://img.shields.io/badge/.NET%208-C%23%20Authoritative%20Server-512BD4?style=for-the-badge&logo=dotnet)](https://dotnet.microsoft.com/)
[![TypeScript](https://img.shields.io/badge/TypeScript-HTML5%20Canvas%202D-3178C6?style=for-the-badge&logo=typescript)](https://www.typescriptlang.org/)
[![Lua Sandbox](https://img.shields.io/badge/Lua-MoonSharp%20Followers-000080?style=for-the-badge&logo=lua)](https://www.moonsharp.org/)
[![License: PolyForm Noncommercial 1.0.0](https://img.shields.io/badge/License-PolyForm%20Noncommercial%201.0.0-red?style=for-the-badge)](LICENSE)

> **✨ Vibecoded Notice:** This entire project — architecture, C# authoritative simulation server, emergent memory AI, sandboxed Lua follower engine, and HTML5 Canvas 2D client — is **vibecoded** collaboratively with AI as an experimental sandbox MMORPG vertical slice.
>
> **🤖 AI / Contributor Onboarding:** Start with **[docs/GAME_DESIGN.md](docs/GAME_DESIGN.md)** for the full game vision, non-negotiable design pillars, scrapped ideas, file map, wire protocol, Lua API, and prioritized roadmap.

</div>

---

## Core Design Pillars

1. **Unrestricted Form ("Become Anything")** — Zero hardcoded character classes. Entities compose data-driven JSON archetypes (`Human`, `Goblin`, `Dragon`, `Slime`) that swap hitboxes, movement modes (`Walk`, `Swim`, `Fly`), diets, stats, and traits (`siege_crusher`, `fire_immunity`) live in-world.
2. **Memory-Driven Emergent AI (Goblin Slayer–Style)** — No static quest NPCs. Every creature carries fixed-size RAM-friendly memory (`SocialTable16` + `EpisodicRing16`, ~1 KB/mob) tracking Trust, Fear, trauma, and observed world events. Mobs flee, gossip rumors across their tribe, fortify camps after trauma, raid remembered player walls, or organically become allies when fed or spared.
3. **Information as Loot (Memory Shards)** — Slaying or peacefully bartering with creatures yields **Memory Shards** containing authentic server-recorded coordinates (camps, player forts, ambush sites, dragon sightings, resources) revealed as map intel pins.
4. **Empty World & Open Sandbox** — Starts as an open `32×32` chunk where players and mobs alike build structures, raid walls, and reshape territory.
5. **Programmable Followers + Power Bandwidth Tax** — Solo-viable followers execute player-authored **sandboxed Lua** (with visual block-to-Lua transpilation planned in Phase 4) under strict server instruction quotas and dynamic Power Budget scaling.
6. **Renderer-Agnostic 3D-Ready Protocol** — Simulation runs strictly in 3D `(X, Y, Z)` world space with semantic IDs. Today's client projects `Z0`/`Z1`/`Z2+` onto plain HTML5 Canvas 2D; a 3D WebGL/voxel client can plug into the identical WebSocket stream later.

---

## Architecture Overview

```mermaid
flowchart LR
    subgraph Client["HTML5 Canvas 2D Client (TypeScript + Vite)"]
        UI["HUD / Intel Pins / Lua Editor"]
        R2D["Z0 Ground + Z1 Y-Sorted Pixel Renderer"]
    end

    subgraph Server["Authoritative C# (.NET 8) Server — 20 Hz"]
        WS["WebSocket Gateway (JSON -> MsgPack)"]
        SIM["Fixed-Tick World Simulation"]
        ECS["Data-Driven Archetypes & Transforms"]
        AI["4 Hz Utility AI + Fixed Memory + Gossip"]
        LUA["Sandboxed MoonSharp Lua Scheduler"]
    end

    UI <-->|"WebSockets"| WS
    WS <--> SIM
    SIM --> ECS
    SIM --> AI
    SIM --> LUA
    SIM -->|"Delta Snapshots"| R2D
```

---

## Vertical Slice Roadmap

- [x] **Phase 0:** Fixed-tick `20 Hz` C# WebSocket server, `32×32` RLE `Z0`/`Z1` chunk sync, interpolated HTML5 Canvas 2D client
- [x] **Phase 1:** Data-driven JSON races (`Human`, `Goblin`, `Dragon`, `Slime`), live transformation, wall building/breaking, Dragon flight & `siege_crusher`
- [x] **Phase 2:** 5 memory-driven goblins (`Grub`, `Snaggle`, `Krik`, `Vex`, `Runt`), Trust/Fear Utility AI, tribal gossip, feeding/sparing, camp barricading, and Memory Shard intel drops
- [x] **Phase 3:** Sandboxed MoonSharp Lua followers, command-buffer API (`ctx`/`act`/`mem`), Power Budget bandwidth tax, and live in-game Lua editor + telemetry
- [x] **Phase 3.5:** Albion Online right-click movement, League of Legends auto-attack & orb-walking, Noita-ready composable `Q`/`W`/`E` abilities (`abilities.json`), projectiles, telegraphs, telegraph-dodging goblins, and Nemesis Hobgoblin evolution
- [x] **Phase 4:** Visual drag-and-drop Block-to-Lua transpiler (`Visual Blocks` + `Eject to Lua`) compiling to the unified MoonSharp server runtime
- [x] **Phase 5:** Uniform `O(1)` Spatial Hash Grid, atomic JSON world/memory snapshot persistence (`Save World` / `Reset World` + `/admin/save`), shared-host MoonSharp isolation, and headless `1,000 Goblins + 100 Lua Followers` stress benchmark
- [x] **Milestone A (Full-Loot RTS-MMORPG Foundation):** `64×64` harsh wilderness (zero artificial safe zones), unlocked LoL/RTS camera (`Middle-Drag` / `Arrows` / `Minimap` / `Space` / `Y` / optional Edge-Scroll), Left-Drag box selection + `Ctrl+1..4` control groups, server-authoritative Shared-Vision Fog of War, **Anima** universal resource + creation tax -> Wilderness Anima Pool, toggleable **Overdrive Passive** upkeep (`-8 Anima/s`, player + Lua/Blocks), and **Two-Death Follower Corpses** (revivable for 50% Anima)
- [x] **Milestone B (Evolutions, Mastery & Recursive Chains):** Permanent one-way **Crimson Vampire** & **Arch-Lich** apex evolutions, **Skill Mastery (`0–100%` -> `+40%` power)** + **Child Skill Unlocks** (`Blood Storm`, `Abyssal Nova`, `Crimson Cleave`, `Plague Glob`, `Glacial Lance`) + **Skill Copy (`180 Anima`, `0%` mastery)**, recursive **Depth-2 Sub-Followers** (`act.spawnFollower`) with scaling ~36–43% chain tax, and **Event-Driven Lua/Block Triggers** (`on_owner_died`, `on_first_death`, `on_anima_reached`, `on_command`, `act.sacrifice()`)
- [x] **Core Overhaul (Symmetry, Auto-Evolution Tree & Spell Macros):** **True Entity Symmetry** (`InventoryComponent`, shared Anima/MP costs, mastery, kills, blood & automatic evolutions across Players, Lua Followers, and Wild AI mobs — zero player privilege), **Automatic Hidden Branching Evolution Tree** (no manual buttons; `Human -> Lesser Undead -> Bone Mage -> Arch-Lich`, `Human -> Dhampir -> Blood Noble -> Crimson Vampire`, `Goblin -> Hobgoblin -> Ogre Warlord`, `Slime -> Predator Slime -> Demon Slime`, strictly `???` spoiler-free UI + Memory Shard lore rumors), **Classless Skill Taxonomy** (`Weapon` / `Magic` / `Race` / `Unique` × `Active` / `Modifier` / `Passive`), and **1-Button Composable Spell Macros (`Q W E R`)** with cheap one-shot **Next-Cast Modifiers** (`Empower Next`, `Frost Infuse`, `Vampiric Infuse`, `Split Cast`, `Quickened Cast`) + Lua `act.castMacro(...)` / `act.castSkill(...)`
- [x] **Milestone C (Multi-Floor Bases, Multi-Tile Gates, Claims & Auto-Merchants):** **Multi-floor Nazarick-style building** (`Floor -2` underground through `Floor +2` upper stories, `stone_floor` + diggable `underground_rock` yielding Stone/Gold, `wood_floor` upper-story expansion, auto-linked `stairs_down`/`stairs_up` with bedrock & height limits, per-floor A\*/combat/vision isolation), **Multi-tile structures** (`1×1` `wood_door` & `3×1` `castle_gate`, owner/faction lock, toggleable open/closed, smashable during raids), **Rust-style Claim Totems** (blocks outsider building/digging across the vertical column, raidable/destructible, zero artificial safe zones) + **Player-Law Guard Lua/Blocks** (`ctx.isTrespasser(id)`, `ctx.inOwnClaim()`, `act.dig()`), and **Physical NPC Shopkeepers, Trade Caravans & Full-Loot Bags** (`on_talk` / `on_trade_offer(customerId, item, qty, relation)`, `ctx.scanShops`, `act.talk`, `act.offerTrade`, `act.transferItem`, `loot_bag` drops)
- [x] **Offline Empires & Full World Persistence (`v3`)** — Persistent `account`/`name` login (`localStorage` + Reconnect/New), full snapshot save/reload of all 5 floors, structures, Claim Totems, NPC shops, player profiles, macros, and **live offline followers** (30s auto-save + offline shop/guard operation)
- [x] **Crafting, Gear, Food Buffs & Blood Vials** — Data-driven `data/items.json` (weapons with siege multipliers like `2.8x` Siege Hammer, armor, temporary food buffs, `blood_vial`), `[I]` Bag/Craft drawer, symmetric `act.craft` / `act.equip` / `act.useItem` for Crafter Followers, dynamic NPC shop trading of crafted items, persisted gear, and full-loot weapon/armor drops in `loot_bag`s
- [x] **Wild NPC AI Overhaul ("Goblin Slayer" Living World)** — Scavenging & auto-equipping looted weapons/armor (shown in Wild Minds HUD), emergency food/Blood Vial healing, floor-aware raiding of Claim Totems/Gates/Doors/Walls, smart Shopkeeper & Caravan ambush targeting, pack `WARCRY` rallying & flanking, all-apex threat recognition (`dragon`/`vampire`/`lich`/`ogre_warlord`/`demon_slime`), symmetric Overdrive/skill usage, and `on_anima_gain` Wilderness Pool evolutions
- [x] **Multi-Floor Follower Navigation & Subterranean `B1`/`B2` Dungeons** — Carved `B1` West Crypt/East Mine Vault (rich `gold_vein` ore nodes yielding `+3 Gold, +2 Stone`), `B2` Deep Abyssal Vault guarded by the **`Abyssal Warlord`** boss (`siege_hammer` + `iron_plate`) & acolytes, radius-aware A\* corridor centering, `act.useStairs()` / `act.toggleDoor()` Lua/Block APIs, and **Deep Miner** follower template/preset
- [x] **Expanded Classless Skills, Game Feel & Debug Console** — Dagger Bleed (`dagger_lunge` -> `phantom_flurry`), Bow kiting (`bow_volley` -> `rain_of_arrows`), Fire/Barrier/Necromancy (`fireball` -> `meteor_strike`, `stone_barrier`, `necrotic_bolt`), `chain_bounce` & `siege_breaker` Next-Cast Modifiers, procedural WebAudio SFX (`[M]` mute), pooled pixel particle trails, contextual `[H]`/`[X]` hover prompts, and an in-game **Debug Console (`~` / `` ` ``)** (`--no-debug` to disable)

---

## Measured Stress Benchmark (Phase 5)

Run the headless benchmark directly against the real simulation, memory, A\* pathfinding, and MoonSharp Lua systems:

```powershell
dotnet run --project server\SandboxMmo.Server.csproj -c Release -- --benchmark 1000 100 120
```

| Metric (1,000 Goblins + 100 Lua Followers) | Measured Result | Target Budget |
| :--- | :---: | :---: |
| `SocialRecord` / `EpisodicMemory` struct size | **24 B** each (`768 B` / mob) | `< 1 KB` / mob |
| Total Managed Heap (`1,101` active agents) | **7.91 MB** (`7.23 MB` delta) | `< 150 MB` |
| Average Simulation Tick | **11.03 ms** | `< 15 ms` (`33.3 ms` @ 30 Hz) |
| Median (P50) Simulation Tick | **6.11 ms** | `< 15 ms` |

---

## Quickstart

### Prerequisites
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)
- [Node.js LTS](https://nodejs.org/)

### Run Locally

```powershell
# Terminal 1 — Start the authoritative C# server (http://localhost:5050)
dotnet run --project server\SandboxMmo.Server.csproj
```

```powershell
# Terminal 2 — Start the HTML5 Canvas 2D client (http://localhost:5173)
cd client
npm install
npm run dev
```

Open **`http://localhost:5173`** in your browser.

### Controls

| Input | Action |
| :--- | :--- |
| `Left-Drag` / `Left-Click` | RTS Marquee Box-Select owned units (Hero + Followers) or inspect enemy |
| `Right-Click` (Ground / Enemy) | Move / Auto-Attack / Command selected Hero or Follower squad |
| `Middle-Drag` / `Arrows` / `Minimap` | Pan unlocked RTS camera freely (optional Edge-Scroll toggle in HUD) |
| `Hold Space` / `Y` | Snap camera to Hero / Toggle Hero Camera Lock (LoL style) |
| `1–4` / `Ctrl + 1–4` | Select / Bind RTS Control Groups (double-tap jumps camera) |
| `Q` / `W` / `E` / `R` | Fire custom **Spell Macros** (chain Next-Cast Modifiers + Active spells, e.g. `Empower -> Frost -> Ice Bolt`) |
| `K` | Open **Skills, Macros & Hidden Evolution Tree** drawer (`Weapon`/`Magic`/`Race`/`Unique` filters, Macro Composer, spoiler-free `???` lineage) |
| `P` | Toggle race-signature Overdrive Passive (`Immortal Blood Regen`, `Abyssal Mana Well`, etc.) |
| `U` / `S` | Resume autonomous Lua script on selected followers / Hold Position |
| `G` | Revive nearby 2nd-death Follower Corpse (50% Anima) |
| `A` + `Left-Click` | Attack-Move with Attack Range ring |
| `V` / `X` | Toggle Build Palette (`Wall`, `Floor`, `Door 1×1`, `Gate 3×1`, `Stairs ▼/▲`, `Claim Totem`, `Dig/Smash`) / Dig or break hovered tile |
| `H` / `[` / `]` | Interact (use Stairs / toggle Door or Gate / talk to nearby NPC follower) / View Floor Down or Up (`B2..3F`) |
| `I` | Open **Bag, Gear & Crafting Bench** (equip weapons/armor, eat food buffs, drink Blood Vials, craft gear) |
| `N` | Talk & Barter with nearby/inspected NPC follower (local only, within `5.8` tiles) |
| `B` / `Shift+B` | Bind Slime / Goblin follower (costs Anima seed + tax to wild mobs) |
| `L` | Open Visual Blocks / Sandboxed Lua IDE |
| `F` / `T` / `F5` | Drop Smoked Meat / Barter for Map Intel / Reinforce wild goblins |
| `` ` `` / `~` / `M` | Toggle **Debug Console** (`help`, `tp`, `floor`, `anima`, `give`, `morph`, `spawn`, `skill`, `god`, `inspect`, `entities`) / Mute SFX |
| `F1–F4` | Dev Morph (`Human` / `Goblin` / `Dragon` / `Slime`) |

---

## Project Structure

```text
├── data/               # Shared JSON definitions (archetypes.json, tiles.json)
├── server/             # Authoritative C# (.NET 8) 20 Hz simulation & WebSocket server
│   ├── Data/           # JSON catalog loader
│   ├── Net/            # Renderer-agnostic WebSocket protocol & gateway
│   └── Simulation/     # ECS, Chunk32 spatial grid, Goblin Utility AI & MemoryComponent
└── client/             # TypeScript + Vite + plain HTML5 Canvas 2D renderer
    └── src/
        ├── net/        # WebSocket client & 20 Hz -> 60 FPS state interpolator
        └── render2d/   # Decoupled Z0/Z1/Z2+ procedural pixel-art renderer
```

---

## License — Non-Commercial Use Only

This project is licensed under the **[PolyForm Noncommercial License 1.0.0](LICENSE)** (`PolyForm-Noncommercial-1.0.0`).

- **Allowed:** Personal use, hobby projects, learning, research, and other strictly **noncommercial** purposes (provided you retain the license and [NOTICE](NOTICE)).
- **Not Allowed:** **Commercial use of any kind is prohibited** without separate written permission from the copyright holder (`Geborugu`).

> Required Notice: Copyright Geborugu (https://github.com/Geborugu/unbound-realms)
