<div align="center">

# 🐉 Unbound Realms

**A data-driven 2D pixel-art sandbox MMORPG with unrestricted morphing, memory-driven emergent AI, and Lua-programmable followers — built to expand seamlessly into 3D/WebGL.**

[![Vibecoded](https://img.shields.io/badge/Vibecoded-100%25%20AI--Assisted-blueviolet?style=for-the-badge&logo=sparkles)](https://github.com/Geborugu/unbound-realms)
[![.NET 8](https://img.shields.io/badge/.NET%208-C%23%20Authoritative%20Server-512BD4?style=for-the-badge&logo=dotnet)](https://dotnet.microsoft.com/)
[![TypeScript](https://img.shields.io/badge/TypeScript-HTML5%20Canvas%202D-3178C6?style=for-the-badge&logo=typescript)](https://www.typescriptlang.org/)
[![Lua Sandbox](https://img.shields.io/badge/Lua-MoonSharp%20Followers-000080?style=for-the-badge&logo=lua)](https://www.moonsharp.org/)

> **✨ Vibecoded Notice:** This entire project — architecture, C# authoritative simulation server, emergent memory AI, sandboxed Lua follower engine, and HTML5 Canvas 2D client — is **vibecoded** collaboratively with AI as an experimental sandbox MMORPG vertical slice.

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
| `Right-Click` (Ground / Hold) | Albion-style Move Waypoint (cancels attack backswing for orb-walking) |
| `Right-Click` (Enemy) | League-style Auto-Attack target lock & chase |
| `A` + `Left-Click` | Attack-Move (shows Attack Range circle, auto-acquires nearest hostile) |
| `Arrow Keys` / `S` | Optional keyboard movement override / LoL Stop command |
| `Q` / `W` / `E` | Cast active race's composable abilities (swaps automatically on morph) |
| `1` / `2` / `3` / `4` | Morph live (`Human` / `Goblin` / `Dragon` / `Slime`) |
| `V` / `X` | Toggle Build Mode (`Left-Click` builds wall) / Break hovered `Z1` tile |
| `Space` | Toggle Flight (`Z=1.0 <-> Z=2.4`, Dragon only) |
| `F` / `T` | Drop Smoked Meat (tame goblins) / Barter with trusting goblin for map intel |
| `B` / `Shift+B` | Summon programmable Slime / Goblin follower |
| `L` | Open live Sandboxed Lua Follower IDE & Power Budget panel |
| `R` | Reinforce goblin pack back to 5 |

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
