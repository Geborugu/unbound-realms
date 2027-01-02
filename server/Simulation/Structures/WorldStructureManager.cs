using SandboxMmo.Server.Data;
using SandboxMmo.Server.Net;
using SandboxMmo.Server.Simulation.Ecs;
using SandboxMmo.Server.Simulation.Spatial;

namespace SandboxMmo.Server.Simulation.Structures;

public sealed class StructureRecord
{
    public ulong Id { get; init; }
    public string Type { get; init; } = string.Empty; // "wood_wall" | "wood_floor" | "wood_door" | "castle_gate" | "stairs_down" | "stairs_up" | "claim_totem"
    public int Floor { get; init; }
    public int X { get; init; }
    public int Y { get; init; }
    public int Width { get; init; } = 1;
    public int Height { get; init; } = 1;
    public ulong OwnerId { get; init; }
    public uint FactionId { get; init; }
    public string OwnerName { get; init; } = string.Empty;
    public bool IsOpen { get; set; }
    public int Hp { get; set; }
    public int MaxHp { get; init; }
    public float ClaimRadius { get; init; }
}

public sealed class WorldStructureManager
{
    private readonly Dictionary<ulong, StructureRecord> _structures = new();
    private readonly Dictionary<(int Floor, int X, int Y), ulong> _cellIndex = new();
    private readonly Dictionary<(int Floor, int X, int Y), int> _naturalTileHp = new();
    private readonly Random _rng = new(9001);
    private ulong _nextStructureId = 1000;

    public IReadOnlyCollection<StructureRecord> Structures => _structures.Values;
    public IEnumerable<StructureRecord> Claims => _structures.Values.Where(s => s.Type == "claim_totem");
    public ulong NextStructureId => _nextStructureId;

    public void Clear()
    {
        _structures.Clear();
        _cellIndex.Clear();
        _naturalTileHp.Clear();
    }

    public void RestoreStructures(IEnumerable<StructureRecord> records, ulong nextStructureId)
    {
        Clear();
        ulong maxId = Math.Max(1000, nextStructureId);
        foreach (var rec in records)
        {
            _structures[rec.Id] = rec;
            if (rec.Id > maxId) maxId = rec.Id;
            if (!string.Equals(rec.Type, "wood_floor", StringComparison.OrdinalIgnoreCase))
            {
                for (int dy = 0; dy < rec.Height; dy++)
                {
                    for (int dx = 0; dx < rec.Width; dx++)
                    {
                        _cellIndex[(rec.Floor, rec.X + dx, rec.Y + dy)] = rec.Id;
                    }
                }
            }
        }
        _nextStructureId = maxId;
    }

    public StructureRecord? GetStructureAt(int floor, int tx, int ty)
    {
        return _cellIndex.TryGetValue((floor, tx, ty), out var id) && _structures.TryGetValue(id, out var rec)
            ? rec
            : null;
    }

    public StructureRecord? GetCoveringClaim(float x, float y, int floor)
    {
        foreach (var claim in _structures.Values)
        {
            if (claim.Type != "claim_totem") continue;
            if (Math.Abs(floor - claim.Floor) > 2) continue;
            float cx = claim.X + 0.5f;
            float cy = claim.Y + 0.5f;
            float dx = x - cx;
            float dy = y - cy;
            if (dx * dx + dy * dy <= claim.ClaimRadius * claim.ClaimRadius)
            {
                return claim;
            }
        }
        return null;
    }

    public bool IsInsideHostileClaim(float x, float y, int floor, uint actorFactionId, out StructureRecord? claim)
    {
        claim = GetCoveringClaim(x, y, floor);
        return claim is not null && claim.FactionId != actorFactionId;
    }

    public bool IsTrespasser(Entity observer, Entity target)
    {
        if (target.Identity.FactionId == observer.Identity.FactionId) return false;
        var claim = GetCoveringClaim(target.Transform.X, target.Transform.Y, target.Transform.Floor);
        return claim is not null && claim.FactionId == observer.Identity.FactionId;
    }

    public bool IsInOwnClaim(Entity entity)
    {
        var claim = GetCoveringClaim(entity.Transform.X, entity.Transform.Y, entity.Transform.Floor);
        return claim is not null && claim.FactionId == entity.Identity.FactionId;
    }

    public const int MaxCantileverSpan = 2;

    public static bool IsLoadBearingTile(ushort tileId) =>
        tileId is 104 or 106 or 107 or 108 or 109 or 111 or 112;

    public static bool HasDirectVerticalSupport(int x, int y, int floor, Chunk32 chunk)
    {
        if (floor <= 0) return true;
        if (!chunk.InBounds(x, y)) return false;
        int belowFloor = floor - 1;
        if (belowFloor > 0 && chunk.GetGround(x, y, belowFloor) == 0) return false;
        return IsLoadBearingTile(chunk.GetStruct(x, y, belowFloor));
    }

    public static bool CanSupportUpperFloorTile(int tx, int ty, int floor, Chunk32 chunk)
    {
        if (floor <= 0) return true;
        if (HasDirectVerticalSupport(tx, ty, floor, chunk)) return true;

        var visited = new HashSet<(int X, int Y)> { (tx, ty) };
        var queue = new Queue<(int X, int Y, int Dist)>();
        queue.Enqueue((tx, ty, 0));

        ReadOnlySpan<(int Dx, int Dy)> dirs = [(1, 0), (-1, 0), (0, 1), (0, -1)];
        while (queue.Count > 0)
        {
            var (cx, cy, dist) = queue.Dequeue();
            if (dist >= MaxCantileverSpan) continue;
            foreach (var (dx, dy) in dirs)
            {
                int nx = cx + dx;
                int ny = cy + dy;
                if (!chunk.InBounds(nx, ny)) continue;
                if (chunk.GetGround(nx, ny, floor) == 0) continue;
                if (!visited.Add((nx, ny))) continue;
                if (HasDirectVerticalSupport(nx, ny, floor, chunk)) return true;
                queue.Enqueue((nx, ny, dist + 1));
            }
        }
        return false;
    }

    private void RemoveTrackedStructure(StructureRecord tracked, Chunk32 chunk, List<TileChange> tileChanges)
    {
        int floor = tracked.Floor;
        int layer = Chunk32.StructLayer(floor);
        _structures.Remove(tracked.Id);
        for (int dy = 0; dy < tracked.Height; dy++)
        {
            for (int dx = 0; dx < tracked.Width; dx++)
            {
                int cx = tracked.X + dx;
                int cy = tracked.Y + dy;
                _cellIndex.Remove((floor, cx, cy));
                chunk.SetStruct(cx, cy, floor, 0);
                tileChanges.Add(new TileChange(cx, cy, layer, 0));
            }
        }

        // Clean up paired opposite stair on adjacent floor so zero orphan stairs remain!
        if (tracked.Type is "stairs_down" or "stairs_up")
        {
            int pairedFloor = tracked.Type == "stairs_down" ? floor - 1 : floor + 1;
            string expectedOpposite = tracked.Type == "stairs_down" ? "stairs_up" : "stairs_down";
            var paired = GetStructureAt(pairedFloor, tracked.X, tracked.Y);
            if (paired is not null && paired.Type == expectedOpposite)
            {
                _structures.Remove(paired.Id);
                _cellIndex.Remove((pairedFloor, tracked.X, tracked.Y));
                int pairedLayer = Chunk32.StructLayer(pairedFloor);
                chunk.SetStruct(tracked.X, tracked.Y, pairedFloor, 0);
                tileChanges.Add(new TileChange(tracked.X, tracked.Y, pairedLayer, 0));
            }
        }
    }

    private void RemoveWoodFloorRecordAt(int floor, int x, int y)
    {
        ulong removeId = 0;
        foreach (var rec in _structures.Values)
        {
            if (rec.Floor == floor && rec.X == x && rec.Y == y &&
                string.Equals(rec.Type, "wood_floor", StringComparison.OrdinalIgnoreCase))
            {
                removeId = rec.Id;
                break;
            }
        }
        if (removeId != 0) _structures.Remove(removeId);
    }

    private StructureRecord? GetWoodFloorRecordAt(int floor, int x, int y)
    {
        foreach (var rec in _structures.Values)
        {
            if (rec.Floor == floor && rec.X == x && rec.Y == y &&
                string.Equals(rec.Type, "wood_floor", StringComparison.OrdinalIgnoreCase))
            {
                return rec;
            }
        }
        return null;
    }

    public int EnforceStructuralStability(
        Entity actor,
        int startFloor,
        Chunk32 chunk,
        List<TileChange> tileChanges,
        List<WorldEventDto> events)
    {
        int collapsedCount = 0;
        ReadOnlySpan<(int Dx, int Dy)> dirs = [(1, 0), (-1, 0), (0, 1), (0, -1)];

        for (int f = Math.Max(1, startFloor); f <= Chunk32.MaxFloor; f++)
        {
            var occupied = new List<(int X, int Y)>();
            var dist = new Dictionary<(int X, int Y), int>();
            var queue = new Queue<(int X, int Y)>();

            for (int y = 0; y < Chunk32.Size; y++)
            {
                for (int x = 0; x < Chunk32.Size; x++)
                {
                    ushort g = chunk.GetGround(x, y, f);
                    ushort s = chunk.GetStruct(x, y, f);
                    if (g == 0 && s == 0) continue;
                    occupied.Add((x, y));
                    if (g != 0 && HasDirectVerticalSupport(x, y, f, chunk))
                    {
                        dist[(x, y)] = 0;
                        queue.Enqueue((x, y));
                    }
                }
            }

            if (occupied.Count == 0) continue;

            while (queue.Count > 0)
            {
                var cur = queue.Dequeue();
                int d = dist[cur];
                if (d >= MaxCantileverSpan) continue;
                foreach (var (dx, dy) in dirs)
                {
                    int nx = cur.X + dx;
                    int ny = cur.Y + dy;
                    if (!chunk.InBounds(nx, ny)) continue;
                    if (chunk.GetGround(nx, ny, f) == 0) continue;
                    if (dist.ContainsKey((nx, ny))) continue;
                    dist[(nx, ny)] = d + 1;
                    queue.Enqueue((nx, ny));
                }
            }

            int floorCollapsed = 0;
            int fxCount = 0;
            float sumX = 0f, sumY = 0f;
            int sLayer = Chunk32.StructLayer(f);
            int gLayer = Chunk32.GroundLayer(f);

            foreach (var (x, y) in occupied)
            {
                if (dist.ContainsKey((x, y))) continue;

                var tracked = GetStructureAt(f, x, y);
                if (tracked is not null)
                {
                    RemoveTrackedStructure(tracked, chunk, tileChanges);
                }

                if (chunk.GetStruct(x, y, f) != 0)
                {
                    chunk.SetStruct(x, y, f, 0);
                    tileChanges.Add(new TileChange(x, y, sLayer, 0));
                }

                if (chunk.GetGround(x, y, f) != 0)
                {
                    chunk.SetGround(x, y, f, 0);
                    tileChanges.Add(new TileChange(x, y, gLayer, 0));
                    _naturalTileHp.Remove((f, x, y));
                    RemoveWoodFloorRecordAt(f, x, y);
                }

                floorCollapsed++;
                collapsedCount++;
                sumX += x + 0.5f;
                sumY += y + 0.5f;

                if (fxCount < 6)
                {
                    fxCount++;
                    events.Add(new WorldEventDto(
                        "tile_break", "collapse", actor.Id, [x + 0.5f, y + 0.5f, 1f],
                        Color: "#ff9e64", Floor: f));
                }
            }

            if (floorCollapsed > 0)
            {
                float cx = sumX / floorCollapsed;
                float cy = sumY / floorCollapsed;
                string summary = $"STRUCTURAL COLLAPSE! {floorCollapsed} unsupported tile(s) on {FormatFloorName(f)} crumbled!";
                events.Add(new WorldEventDto("notice", "collapse", actor.Id, [cx, cy, 1f], summary, Color: "#ff5555", Floor: f));
                events.Add(new WorldEventDto("notice", "collapse", actor.Id, [cx, cy, 1f], summary, Color: "#ff5555", Floor: f - 1));
            }
        }

        return collapsedCount;
    }

    public bool TryPlaceStructure(
        Entity actor,
        string type,
        int tx,
        int ty,
        Chunk32 chunk,
        GameDataCatalog catalog,
        List<TileChange> tileChanges,
        List<WorldEventDto> events,
        out string? failReason)
    {
        failReason = null;
        int floor = actor.Transform.Floor;
        string normType = type.Trim().ToLowerInvariant();

        int width = 1;
        int height = 1;
        bool isGroundLayer = false;
        ushort tileId;
        int maxHp;
        float claimRadius = 0f;
        (string Item, int Qty)[] costs;

        switch (normType)
        {
            case "wood_wall":
                tileId = 104; maxHp = 60; costs = [("wood", 2)];
                break;
            case "wood_floor":
                tileId = 4; maxHp = 40; isGroundLayer = true; costs = [("wood", 1)];
                break;
            case "wood_door":
                tileId = 106; maxHp = 90; costs = [("wood", 3)];
                break;
            case "castle_gate":
                width = 3; height = 1; tileId = 108; maxHp = 260; costs = [("stone", 6)];
                break;
            case "stairs_down":
                if (floor <= Chunk32.MinFloor)
                {
                    failReason = $"Bedrock reached (Min Floor {Chunk32.MinFloor})!";
                    return false;
                }
                tileId = 111; maxHp = 120; costs = [("stone", 4)];
                break;
            case "stairs_up":
                if (floor >= Chunk32.MaxFloor)
                {
                    failReason = $"Height limit reached (Max Floor +{Chunk32.MaxFloor})!";
                    return false;
                }
                tileId = 112; maxHp = 120; costs = [("wood", 4)];
                break;
            case "claim_totem":
                tileId = 113; maxHp = 240; claimRadius = 9.0f; costs = [("wood", 5), ("stone", 5)];
                break;
            default:
                failReason = $"Unknown structure type '{type}'.";
                return false;
        }

        // Prevent overlapping another faction's claim totem too closely
        if (normType == "claim_totem")
        {
            foreach (var existing in Claims)
            {
                if (existing.FactionId == actor.Identity.FactionId) continue;
                float dx = (tx + 0.5f) - (existing.X + 0.5f);
                float dy = (ty + 0.5f) - (existing.Y + 0.5f);
                if (dx * dx + dy * dy < 10f * 10f)
                {
                    failReason = $"Too close to {existing.OwnerName}'s Claim Totem!";
                    return false;
                }
            }
        }

        // Validate destination floor BEFORE placing stairs so stairs never link into water, claims, or blocked tiles!
        if (normType is "stairs_down" or "stairs_up")
        {
            int destFloor = normType == "stairs_down" ? floor - 1 : floor + 1;
            if (!chunk.InBounds(tx, ty))
            {
                failReason = "Structure footprint out of bounds.";
                return false;
            }
            if (IsInsideHostileClaim(tx + 0.5f, ty + 0.5f, destFloor, actor.Identity.FactionId, out var destClaim))
            {
                failReason = $"Destination blocked by {destClaim!.OwnerName}'s Claim Totem!";
                return false;
            }
            if (destFloor == 0 && chunk.GetGround(tx, ty, 0) == 2)
            {
                failReason = "Cannot place stairs into water on the surface!";
                return false;
            }
            // Anti-raid: block punching stairs straight through another player-built wood floor!
            if (normType == "stairs_up" && chunk.GetGround(tx, ty, destFloor) == 4)
            {
                failReason = "Cannot place Stairs Up through an existing floor above! Breach the floor first.";
                return false;
            }
            if (normType == "stairs_down" && chunk.GetGround(tx, ty, destFloor) == 4)
            {
                failReason = "Cannot place Stairs Down through an existing player floor below! Breach it first.";
                return false;
            }
            ushort destStruct = chunk.GetStruct(tx, ty, destFloor);
            if (destStruct != 0 && !(destFloor < 0 && destStruct == 110))
            {
                failReason = "Destination tile on the other floor is blocked!";
                return false;
            }
        }

        // Validate every footprint cell before consuming resources
        for (int dy = 0; dy < height; dy++)
        {
            for (int dx = 0; dx < width; dx++)
            {
                int cx = tx + dx;
                int cy = ty + dy;
                if (!chunk.InBounds(cx, cy))
                {
                    failReason = "Structure footprint out of bounds.";
                    return false;
                }

                if (IsInsideHostileClaim(cx + 0.5f, cy + 0.5f, floor, actor.Identity.FactionId, out var claim))
                {
                    failReason = $"Blocked by {claim!.OwnerName}'s Claim Totem! Raid and smash it first!";
                    return false;
                }

                ushort g = chunk.GetGround(cx, cy, floor);
                ushort s = chunk.GetStruct(cx, cy, floor);

                if (isGroundLayer)
                {
                    if (floor == 0 && g == 2)
                    {
                        failReason = "Cannot lay floor on water.";
                        return false;
                    }
                    if (g == tileId)
                    {
                        failReason = "Floor already placed here.";
                        return false;
                    }
                    if (floor > 0 && !CanSupportUpperFloorTile(cx, cy, floor, chunk))
                    {
                        failReason = "No structural support! Build walls, gates, or stairs underneath (max overhang: 2 tiles).";
                        return false;
                    }
                }
                else
                {
                    if (floor == 0 && g == 2)
                    {
                        failReason = "Cannot build on water.";
                        return false;
                    }
                    if (floor > 0 && g == 0)
                    {
                        failReason = "Build Wood Floor first on upper stories!";
                        return false;
                    }
                    if (s != 0)
                    {
                        failReason = "Tile is already occupied.";
                        return false;
                    }

                    // Keep solid structures from trapping grounded builder inside tile
                    if (catalog.IsTileSolid(tileId) && actor.Transform.Z < 1.8f)
                    {
                        float adx = actor.Transform.X - (cx + 0.5f);
                        float ady = actor.Transform.Y - (cy + 0.5f);
                        if (MathF.Abs(adx) < 0.5f + actor.Transform.Radius - 0.05f &&
                            MathF.Abs(ady) < 0.5f + actor.Transform.Radius - 0.05f)
                        {
                            failReason = "Step back before placing a solid structure there.";
                            return false;
                        }
                    }
                }
            }
        }

        // Atomic cost verification
        foreach (var (item, qty) in costs)
        {
            if (actor.Inventory.GetCount(item) < qty)
            {
                failReason = $"Need {qty} {item} to build {normType} (have {actor.Inventory.GetCount(item)}).";
                return false;
            }
        }
        foreach (var (item, qty) in costs)
        {
            actor.Inventory.TryConsume(item, qty);
        }

        var rec = new StructureRecord
        {
            Id = ++_nextStructureId,
            Type = normType,
            Floor = floor,
            X = tx,
            Y = ty,
            Width = width,
            Height = height,
            OwnerId = actor.Id,
            FactionId = actor.Identity.FactionId,
            OwnerName = actor.Identity.DisplayName,
            IsOpen = false,
            Hp = maxHp,
            MaxHp = maxHp,
            ClaimRadius = claimRadius
        };
        _structures[rec.Id] = rec;

        int targetLayer = isGroundLayer ? Chunk32.GroundLayer(floor) : Chunk32.StructLayer(floor);
        for (int dy = 0; dy < height; dy++)
        {
            for (int dx = 0; dx < width; dx++)
            {
                int cx = tx + dx;
                int cy = ty + dy;
                chunk.SetTile(cx, cy, targetLayer, tileId);
                tileChanges.Add(new TileChange(cx, cy, targetLayer, tileId));
                if (!isGroundLayer)
                {
                    _cellIndex[(floor, cx, cy)] = rec.Id;
                }
            }
        }

        // Auto-link Stairs Down -> excavate 3x3 chamber on floor-1 + place matching Stairs Up
        if (normType == "stairs_down")
        {
            int destFloor = floor - 1;
            int destGroundLayer = Chunk32.GroundLayer(destFloor);
            int destStructLayer = Chunk32.StructLayer(destFloor);
            for (int dy = -1; dy <= 1; dy++)
            {
                for (int dx = -1; dx <= 1; dx++)
                {
                    int cx = tx + dx;
                    int cy = ty + dy;
                    if (!chunk.InBounds(cx, cy)) continue;
                    if (chunk.GetGround(cx, cy, destFloor) == 0)
                    {
                        chunk.SetGround(cx, cy, destFloor, 5);
                        tileChanges.Add(new TileChange(cx, cy, destGroundLayer, 5));
                    }
                    if (dx == 0 && dy == 0) continue;
                    if (chunk.GetStruct(cx, cy, destFloor) == 110)
                    {
                        chunk.SetStruct(cx, cy, destFloor, 0);
                        tileChanges.Add(new TileChange(cx, cy, destStructLayer, 0));
                    }
                }
            }

            if (chunk.SetStruct(tx, ty, destFloor, 112) || chunk.GetStruct(tx, ty, destFloor) == 112)
            {
                tileChanges.Add(new TileChange(tx, ty, destStructLayer, 112));
                var linked = new StructureRecord
                {
                    Id = ++_nextStructureId,
                    Type = "stairs_up",
                    Floor = destFloor,
                    X = tx,
                    Y = ty,
                    Width = 1,
                    Height = 1,
                    OwnerId = actor.Id,
                    FactionId = actor.Identity.FactionId,
                    OwnerName = actor.Identity.DisplayName,
                    Hp = 120,
                    MaxHp = 120
                };
                _structures[linked.Id] = linked;
                _cellIndex[(destFloor, tx, ty)] = linked.Id;
            }
        }
        // Auto-link Stairs Up -> lay 3x3 wood landing on floor+1 + place matching Stairs Down
        else if (normType == "stairs_up")
        {
            int destFloor = floor + 1;
            int destGroundLayer = Chunk32.GroundLayer(destFloor);
            int destStructLayer = Chunk32.StructLayer(destFloor);
            for (int dy = -1; dy <= 1; dy++)
            {
                for (int dx = -1; dx <= 1; dx++)
                {
                    int cx = tx + dx;
                    int cy = ty + dy;
                    if (!chunk.InBounds(cx, cy)) continue;
                    if (chunk.GetGround(cx, cy, destFloor) == 0)
                    {
                        chunk.SetGround(cx, cy, destFloor, 4);
                        tileChanges.Add(new TileChange(cx, cy, destGroundLayer, 4));
                    }
                }
            }

            if (chunk.SetStruct(tx, ty, destFloor, 111) || chunk.GetStruct(tx, ty, destFloor) == 111)
            {
                tileChanges.Add(new TileChange(tx, ty, destStructLayer, 111));
                var linked = new StructureRecord
                {
                    Id = ++_nextStructureId,
                    Type = "stairs_down",
                    Floor = destFloor,
                    X = tx,
                    Y = ty,
                    Width = 1,
                    Height = 1,
                    OwnerId = actor.Id,
                    FactionId = actor.Identity.FactionId,
                    OwnerName = actor.Identity.DisplayName,
                    Hp = 120,
                    MaxHp = 120
                };
                _structures[linked.Id] = linked;
                _cellIndex[(destFloor, tx, ty)] = linked.Id;
            }
        }

        string builtMsg = normType == "claim_totem"
            ? $"{actor.Identity.DisplayName} placed a Claim Totem (Radius 9)! Defend it with scripted guards!"
            : normType == "castle_gate"
                ? $"Built 3x1 Castle Gate at ({tx},{ty})!"
                : $"Built {normType} at ({tx},{ty}) [Floor {floor}]";

        events.Add(new WorldEventDto("tile_build", normType, actor.Id, [tx + width * 0.5f, ty + height * 0.5f, 1f], builtMsg, Color: normType == "claim_totem" ? "#7ee787" : "#f0c674", Floor: floor));
        return true;
    }

    public bool TryToggleDoorOrGate(
        Entity actor,
        int? hintTx,
        int? hintTy,
        Chunk32 chunk,
        List<TileChange> tileChanges,
        List<WorldEventDto> events,
        out string? failReason)
    {
        failReason = null;
        int floor = actor.Transform.Floor;
        StructureRecord? best = null;
        float bestDistSq = 3.8f * 3.8f;

        if (hintTx is int hx && hintTy is int hy)
        {
            var hinted = GetStructureAt(floor, hx, hy);
            if (hinted is not null && hinted.Type is "wood_door" or "castle_gate")
            {
                float dx = actor.Transform.X - (hinted.X + hinted.Width * 0.5f);
                float dy = actor.Transform.Y - (hinted.Y + hinted.Height * 0.5f);
                if (dx * dx + dy * dy <= 4.5f * 4.5f)
                {
                    best = hinted;
                }
            }
        }

        if (best is null)
        {
            foreach (var rec in _structures.Values)
            {
                if (rec.Floor != floor || rec.Type is not ("wood_door" or "castle_gate")) continue;
                float cx = rec.X + rec.Width * 0.5f;
                float cy = rec.Y + rec.Height * 0.5f;
                float dx = actor.Transform.X - cx;
                float dy = actor.Transform.Y - cy;
                float dSq = dx * dx + dy * dy;
                if (dSq < bestDistSq)
                {
                    bestDistSq = dSq;
                    best = rec;
                }
            }
        }

        if (best is null)
        {
            failReason = "No door or gate close enough to open/close.";
            return false;
        }

        if (best.FactionId != actor.Identity.FactionId)
        {
            failReason = $"Locked by {best.OwnerName} — smash it to raid!";
            return false;
        }

        best.IsOpen = !best.IsOpen;
        ushort newTileId = best.Type == "castle_gate"
            ? (best.IsOpen ? (ushort)109 : (ushort)108)
            : (best.IsOpen ? (ushort)107 : (ushort)106);

        int layer = Chunk32.StructLayer(floor);
        for (int dy = 0; dy < best.Height; dy++)
        {
            for (int dx = 0; dx < best.Width; dx++)
            {
                int cx = best.X + dx;
                int cy = best.Y + dy;
                chunk.SetStruct(cx, cy, floor, newTileId);
                tileChanges.Add(new TileChange(cx, cy, layer, newTileId));
            }
        }

        events.Add(new WorldEventDto(
            "interact", best.IsOpen ? "door_open" : "door_close", actor.Id,
            [best.X + best.Width * 0.5f, best.Y + 0.5f, 1f],
            $"{(best.IsOpen ? "Opened" : "Closed")} {best.Type}!",
            Color: "#7ee787",
            Floor: floor));
        return true;
    }

    public bool TryUseStairs(
        Entity actor,
        Chunk32 chunk,
        List<WorldEventDto> events,
        out int newFloor,
        out string? failReason,
        int? hintTx = null,
        int? hintTy = null)
    {
        newFloor = actor.Transform.Floor;
        failReason = null;
        int floor = actor.Transform.Floor;
        int ax = (int)MathF.Floor(actor.Transform.X);
        int ay = (int)MathF.Floor(actor.Transform.Y);

        int foundX = -1, foundY = -1;
        ushort foundTile = 0;
        float bestDistSq = 2.0f * 2.0f;

        // Prefer explicitly hovered stair tile if within reach
        if (hintTx is int hx && hintTy is int hy && chunk.InBounds(hx, hy))
        {
            ushort htid = chunk.GetStruct(hx, hy, floor);
            if (htid is 111 or 112)
            {
                float dSq = (actor.Transform.X - (hx + 0.5f)) * (actor.Transform.X - (hx + 0.5f)) +
                            (actor.Transform.Y - (hy + 0.5f)) * (actor.Transform.Y - (hy + 0.5f));
                if (dSq <= 2.4f * 2.4f)
                {
                    foundX = hx;
                    foundY = hy;
                    foundTile = htid;
                }
            }
        }

        if (foundTile == 0)
        {
            for (int dy = -1; dy <= 1; dy++)
            {
                for (int dx = -1; dx <= 1; dx++)
                {
                    int tx = ax + dx;
                    int ty = ay + dy;
                    if (!chunk.InBounds(tx, ty)) continue;
                    ushort tid = chunk.GetStruct(tx, ty, floor);
                    if (tid is not (111 or 112)) continue;
                    float dSq = (actor.Transform.X - (tx + 0.5f)) * (actor.Transform.X - (tx + 0.5f)) +
                                (actor.Transform.Y - (ty + 0.5f)) * (actor.Transform.Y - (ty + 0.5f));
                    if (dSq < bestDistSq)
                    {
                        bestDistSq = dSq;
                        foundX = tx;
                        foundY = ty;
                        foundTile = tid;
                    }
                }
            }
        }

        if (foundTile == 0)
        {
            return false;
        }

        int targetFloor = foundTile == 111
            ? Math.Max(Chunk32.MinFloor, floor - 1)
            : Math.Min(Chunk32.MaxFloor, floor + 1);

        if (targetFloor == floor)
        {
            failReason = foundTile == 111 ? "Already at bedrock floor." : "Already at max height limit.";
            return false;
        }

        // Verify landing safety on targetFloor (never teleport into water, solid rock, or upper-floor void!)
        if (targetFloor == 0 && chunk.GetGround(foundX, foundY, 0) == 2)
        {
            failReason = "Stairs exit is flooded!";
            return false;
        }
        ushort landingStruct = chunk.GetStruct(foundX, foundY, targetFloor);
        if (landingStruct != 0 && landingStruct is not (111 or 112 or 107 or 109))
        {
            failReason = "Stairs exit on the other floor is blocked!";
            return false;
        }
        if (targetFloor > 0 && chunk.GetGround(foundX, foundY, targetFloor) == 0)
        {
            failReason = "No floor landing above these stairs!";
            return false;
        }

        actor.Transform.Floor = targetFloor;
        actor.Transform.X = foundX + 0.5f;
        actor.Transform.Y = foundY + 0.5f;
        actor.Path.Clear();
        actor.Combat.ClearMoveGoal();
        newFloor = targetFloor;

        string floorName = FormatFloorName(targetFloor);
        events.Add(new WorldEventDto(
            "interact", "stairs", actor.Id, [actor.Transform.X, actor.Transform.Y, 1f],
            $"{(targetFloor < floor ? "Descended" : "Ascended")} to {floorName}!",
            Color: targetFloor < 0 ? "#4cc9f0" : "#f0c674",
            Floor: targetFloor));
        return true;
    }

    public bool TryDigOrDamageTile(
        Entity actor,
        int tx,
        int ty,
        int floor,
        int damage,
        Chunk32 chunk,
        GameDataCatalog catalog,
        List<TileChange> tileChanges,
        List<WorldEventDto> events,
        out string? failReason)
    {
        failReason = null;
        if (!chunk.InBounds(tx, ty)) return false;

        int layer = Chunk32.StructLayer(floor);
        ushort existing = chunk.GetStruct(tx, ty, floor);
        if (existing == 0)
        {
            // Allow breaking upper-floor wood_floor tiles directly (triggers structural collapse!)
            if (floor > 0 && chunk.GetGround(tx, ty, floor) == 4)
            {
                var floorRec = GetWoodFloorRecordAt(floor, tx, ty);
                int fhp = _naturalTileHp.TryGetValue((floor, tx, ty), out var curFhp)
                    ? curFhp
                    : (floorRec is not null ? Math.Max(1, floorRec.Hp) : 40);
                fhp -= damage;
                if (fhp <= 0)
                {
                    _naturalTileHp.Remove((floor, tx, ty));
                    RemoveWoodFloorRecordAt(floor, tx, ty);
                    chunk.SetGround(tx, ty, floor, 0);
                    tileChanges.Add(new TileChange(tx, ty, Chunk32.GroundLayer(floor), 0));
                    events.Add(new WorldEventDto("tile_break", "wood_floor", actor.Id, [tx + 0.5f, ty + 0.5f, 1f],
                        $"{actor.Identity.DisplayName} broke Wood Floor on {FormatFloorName(floor)}!", Color: "#f0c674", Floor: floor));
                    EnforceStructuralStability(actor, floor, chunk, tileChanges, events);
                }
                else
                {
                    _naturalTileHp[(floor, tx, ty)] = fhp;
                    if (floorRec is not null) floorRec.Hp = fhp;
                    events.Add(new WorldEventDto("attack_hit", "wall_hit", actor.Id, [tx + 0.5f, ty + 0.5f, 1f],
                        Value: damage, Color: "#ff9e64", Floor: floor));
                }
                return true;
            }
            return false;
        }

        // Tracked structures (walls, doors, gates, claim totems, stairs) CAN be raided/smashed by outsiders!
        var tracked = GetStructureAt(floor, tx, ty);
        if (tracked is not null)
        {
            tracked.Hp -= damage;
            if (tracked.Hp <= 0)
            {
                RemoveTrackedStructure(tracked, chunk, tileChanges);

                string msg = tracked.Type == "claim_totem"
                    ? $"CLAIM SHATTERED! {tracked.OwnerName}'s territory is now unprotected!"
                    : $"{actor.Identity.DisplayName} destroyed {tracked.OwnerName}'s {tracked.Type}!";
                events.Add(new WorldEventDto(
                    "tile_break", tracked.Type, actor.Id, [tx + 0.5f, ty + 0.5f, 1f],
                    msg, Color: tracked.Type == "claim_totem" ? "#ff5555" : "#f0c674", Floor: floor));

                // Re-check structural support above! Smashing pillars/stairs collapses upper floors.
                EnforceStructuralStability(actor, Math.Max(1, floor), chunk, tileChanges, events);
            }
            else
            {
                events.Add(new WorldEventDto("attack_hit", "wall_hit", actor.Id, [tx + 0.5f, ty + 0.5f, 1f],
                    Value: damage, Color: "#ff9e64", Floor: floor));
            }
            return true;
        }

        // Natural tiles: digging underground_rock/gold_vein/trees/boulders inside someone else's claim is blocked!
        if (existing is 101 or 102 or 110 or 114 &&
            IsInsideHostileClaim(tx + 0.5f, ty + 0.5f, floor, actor.Identity.FactionId, out var claim))
        {
            failReason = $"Cannot dig inside {claim!.OwnerName}'s Claim Totem! Smash the totem first!";
            return false;
        }

        if (!catalog.Tiles.TryGetValue(existing, out var def) || !def.Destructible)
        {
            return false;
        }

        int hp = _naturalTileHp.TryGetValue((floor, tx, ty), out var cur) ? cur : Math.Max(40, def.MaxHp);
        hp -= damage;
        if (hp <= 0)
        {
            _naturalTileHp.Remove((floor, tx, ty));
            if (chunk.SetStruct(tx, ty, floor, 0))
            {
                tileChanges.Add(new TileChange(tx, ty, layer, 0));
                string? lootMsg = null;
                if (existing == 101)
                {
                    actor.Inventory.Add("wood", 2);
                    lootMsg = "+2 Wood";
                }
                else if (existing == 102)
                {
                    actor.Inventory.Add("stone", 2);
                    lootMsg = "+2 Stone";
                }
                else if (existing == 110)
                {
                    actor.Inventory.Add("stone", 2);
                    bool foundGold = _rng.NextDouble() < 0.25;
                    if (foundGold) actor.Inventory.Add("gold", 1);
                    lootMsg = foundGold ? "Dug rock (+2 Stone, +1 Gold!)" : "Dug rock (+2 Stone)";
                }
                else if (existing == 114)
                {
                    actor.Inventory.Add("gold", 3);
                    actor.Inventory.Add("stone", 2);
                    lootMsg = "Mined Gold Vein (+3 Gold, +2 Stone)!";
                }

                events.Add(new WorldEventDto("tile_break", def.Key, actor.Id, [tx + 0.5f, ty + 0.5f, 1f],
                    lootMsg, Color: "#d29922", Floor: floor));
            }
        }
        else
        {
            _naturalTileHp[(floor, tx, ty)] = hp;
            events.Add(new WorldEventDto("attack_hit", "dig_hit", actor.Id, [tx + 0.5f, ty + 0.5f, 1f],
                Value: damage, Color: "#d29922", Floor: floor));
        }
        return true;
    }

    public List<ClaimDto> BuildClaimDtos()
    {
        var list = new List<ClaimDto>();
        foreach (var c in Claims)
        {
            list.Add(new ClaimDto(c.Id, c.OwnerId, c.FactionId, c.OwnerName, c.Floor, c.X, c.Y, c.ClaimRadius, c.Hp, c.MaxHp));
        }
        return list;
    }

    public static string FormatFloorName(int floor) => floor switch
    {
        0 => "Surface (0)",
        > 0 => $"{floor + 1}F (+{floor})",
        < 0 => $"B{-floor} ({floor})"
    };
}
