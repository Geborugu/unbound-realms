using SandboxMmo.Server.Data;

namespace SandboxMmo.Server.Simulation.Spatial;

public sealed class PathCache
{
    public List<(float X, float Y)> Waypoints { get; } = new();
    public int WaypointIndex { get; set; }
    public int GoalTileX { get; set; } = -1;
    public int GoalTileY { get; set; } = -1;
    public uint LastComputedTick { get; set; }

    public void Clear()
    {
        Waypoints.Clear();
        WaypointIndex = 0;
        GoalTileX = -1;
        GoalTileY = -1;
    }
}

/// <summary>
/// Fast 8-directional A* pathfinder over Chunk32 (1024 tiles) with no corner-cutting,
/// water avoidance for non-swimmers, and line-of-sight smoothing.
/// </summary>
public sealed class GridPathfinder
{
    private const int Size = Chunk32.Size;
    private const int CellCount = Size * Size;

    private static readonly (int Dx, int Dy, float Cost)[] Neighbors =
    [
        ( 1,  0, 1.0f),
        (-1,  0, 1.0f),
        ( 0,  1, 1.0f),
        ( 0, -1, 1.0f),
        ( 1,  1, 1.4142f),
        ( 1, -1, 1.4142f),
        (-1,  1, 1.4142f),
        (-1, -1, 1.4142f)
    ];

    // Reusable scratch buffers (single-threaded simulation loop -> zero per-call GC allocations!)
    private readonly float[] _gScore = new float[CellCount];
    private readonly int[] _cameFrom = new int[CellCount];
    private readonly int[] _closedStamp = new int[CellCount];
    private readonly int[] _openStamp = new int[CellCount];
    private int _stamp = 1;

    private readonly GameDataCatalog _catalog;

    public GridPathfinder(GameDataCatalog catalog)
    {
        _catalog = catalog;
    }

    /// <summary>
    /// Computes the next smooth steering direction (nx, ny) from (startX, startY) toward (goalX, goalY),
    /// using cached A* waypoints when obstacles lie in between.
    /// </summary>
    public (float DirX, float DirY) ComputeSteerDirection(
        Chunk32 chunk,
        PathCache cache,
        uint tick,
        float startX,
        float startY,
        float goalX,
        float goalY,
        float entityRadius,
        bool isFlying,
        bool canSwim,
        bool canCrushWoodWalls = false,
        int floor = 0)
    {
        float directDx = goalX - startX;
        float directDy = goalY - startY;
        float directDist = MathF.Sqrt(directDx * directDx + directDy * directDy);
        if (directDist < 0.05f) return (0f, 0f);

        // Fast path: flying units or completely unobstructed straight line -> steer directly!
        if (isFlying || HasClearLine(chunk, startX, startY, goalX, goalY, entityRadius, canSwim, canCrushWoodWalls, floor))
        {
            cache.Clear();
            return (directDx / directDist, directDy / directDist);
        }

        int gx = Math.Clamp((int)MathF.Floor(goalX), 0, Size - 1);
        int gy = Math.Clamp((int)MathF.Floor(goalY), 0, Size - 1);

        bool needRepath =
            cache.Waypoints.Count == 0 ||
            cache.WaypointIndex >= cache.Waypoints.Count ||
            Math.Abs(cache.GoalTileX - gx) > 1 ||
            Math.Abs(cache.GoalTileY - gy) > 1 ||
            tick >= cache.LastComputedTick + 12;

        if (needRepath)
        {
            ComputePath(chunk, cache, tick, startX, startY, goalX, goalY, entityRadius, canSwim, canCrushWoodWalls, floor);
        }

        // Advance past reached waypoints or skip ahead if next waypoint has clear LOS
        while (cache.WaypointIndex < cache.Waypoints.Count)
        {
            var wp = cache.Waypoints[cache.WaypointIndex];
            float dSq = (wp.X - startX) * (wp.X - startX) + (wp.Y - startY) * (wp.Y - startY);
            if (dSq < 0.30f * 0.30f)
            {
                cache.WaypointIndex++;
                continue;
            }
            if (cache.WaypointIndex + 1 < cache.Waypoints.Count)
            {
                var nextWp = cache.Waypoints[cache.WaypointIndex + 1];
                if (HasClearLine(chunk, startX, startY, nextWp.X, nextWp.Y, entityRadius * 0.85f, canSwim, canCrushWoodWalls, floor))
                {
                    cache.WaypointIndex++;
                    continue;
                }
            }
            break;
        }

        if (cache.WaypointIndex < cache.Waypoints.Count)
        {
            var wp = cache.Waypoints[cache.WaypointIndex];
            float dx = wp.X - startX;
            float dy = wp.Y - startY;
            float d = MathF.Sqrt(dx * dx + dy * dy);
            if (d > 0.01f)
            {
                return (dx / d, dy / d);
            }
        }

        // Fallback if completely walled off: steer directly toward goal
        return (directDx / directDist, directDy / directDist);
    }

    public bool HasClearLine(
        Chunk32 chunk,
        float x0, float y0, float x1, float y1,
        float radius, bool canSwim, bool canCrushWoodWalls, int floor = 0)
    {
        float dx = x1 - x0;
        float dy = y1 - y0;
        float dist = MathF.Sqrt(dx * dx + dy * dy);
        if (dist < 0.2f) return true;

        int steps = Math.Max(2, (int)MathF.Ceiling(dist / 0.35f));
        float checkR = Math.Max(0.24f, radius * 0.92f);

        for (int i = 1; i < steps; i++)
        {
            float t = i / (float)steps;
            float px = x0 + dx * t;
            float py = y0 + dy * t;

            // Avoid water on straight line for non-swimmers so they curve around ponds
            if (!canSwim && chunk.GetGround((int)px, (int)py, floor) == 2)
            {
                return false;
            }

            var overlaps = chunk.GetOverlappingSolidTiles(px, py, checkR, _catalog, floor);
            foreach (var (_, _, tid) in overlaps)
            {
                if (canCrushWoodWalls && tid == 104) continue;
                return false;
            }
        }
        return true;
    }

    private void ComputePath(
        Chunk32 chunk,
        PathCache cache,
        uint tick,
        float startX,
        float startY,
        float goalX,
        float goalY,
        float entityRadius,
        bool canSwim,
        bool canCrushWoodWalls,
        int floor)
    {
        cache.Clear();
        cache.LastComputedTick = tick;

        int sx = Math.Clamp((int)MathF.Floor(startX), 0, Size - 1);
        int sy = Math.Clamp((int)MathF.Floor(startY), 0, Size - 1);
        int gx = Math.Clamp((int)MathF.Floor(goalX), 0, Size - 1);
        int gy = Math.Clamp((int)MathF.Floor(goalY), 0, Size - 1);

        // If goal tile itself is solid (e.g., a tree or wall we want to walk up to), target nearest open neighbor!
        if (IsBlocked(chunk, gx, gy, floor, canCrushWoodWalls))
        {
            var adj = FindNearestOpenTile(chunk, gx, gy, floor, startX, startY, canCrushWoodWalls);
            if (adj is not null)
            {
                gx = adj.Value.X;
                gy = adj.Value.Y;
            }
        }

        cache.GoalTileX = gx;
        cache.GoalTileY = gy;

        int startIdx = sy * Size + sx;
        int goalIdx = gy * Size + gx;
        if (startIdx == goalIdx)
        {
            cache.Waypoints.Add((goalX, goalY));
            return;
        }

        _stamp++;
        if (_stamp >= int.MaxValue - 2)
        {
            Array.Clear(_closedStamp);
            Array.Clear(_openStamp);
            _stamp = 1;
        }

        var open = new PriorityQueue<int, float>(64);
        _gScore[startIdx] = 0f;
        _cameFrom[startIdx] = -1;
        _openStamp[startIdx] = _stamp;
        open.Enqueue(startIdx, Heuristic(sx, sy, gx, gy));

        int bestClosestIdx = startIdx;
        float bestClosestH = Heuristic(sx, sy, gx, gy);
        int expanded = 0;

        while (open.Count > 0 && expanded < 700)
        {
            int current = open.Dequeue();
            if (_closedStamp[current] == _stamp) continue;
            _closedStamp[current] = _stamp;
            expanded++;

            if (current == goalIdx)
            {
                bestClosestIdx = goalIdx;
                break;
            }

            int cx = current % Size;
            int cy = current / Size;
            float curG = _gScore[current];

            foreach (var (ndx, ndy, stepCost) in Neighbors)
            {
                int nx = cx + ndx;
                int ny = cy + ndy;
                if (nx < 0 || nx >= Size || ny < 0 || ny >= Size) continue;

                int nIdx = ny * Size + nx;
                if (_closedStamp[nIdx] == _stamp) continue;
                if (IsBlocked(chunk, nx, ny, floor, canCrushWoodWalls)) continue;

                // Strictly forbid diagonal corner-cutting across solid walls/trees
                if (ndx != 0 && ndy != 0)
                {
                    if (IsBlocked(chunk, cx + ndx, cy, floor, canCrushWoodWalls) ||
                        IsBlocked(chunk, cx, cy + ndy, floor, canCrushWoodWalls))
                    {
                        continue;
                    }
                }

                float terrainMult = chunk.GetGround(nx, ny, floor) == 2 ? (canSwim ? 1.4f : 3.2f) : 1.0f;
                float clearancePenalty = 0f;
                if (entityRadius > 0.65f && nIdx != goalIdx)
                {
                    if (!chunk.InBounds(nx + 1, ny) || IsBlocked(chunk, nx + 1, ny, floor, canCrushWoodWalls) ||
                        !chunk.InBounds(nx - 1, ny) || IsBlocked(chunk, nx - 1, ny, floor, canCrushWoodWalls) ||
                        !chunk.InBounds(nx, ny + 1) || IsBlocked(chunk, nx, ny + 1, floor, canCrushWoodWalls) ||
                        !chunk.InBounds(nx, ny - 1) || IsBlocked(chunk, nx, ny - 1, floor, canCrushWoodWalls))
                    {
                        clearancePenalty = 4.0f;
                    }
                }
                float tentativeG = curG + stepCost * terrainMult + clearancePenalty;

                if (_openStamp[nIdx] != _stamp || tentativeG < _gScore[nIdx])
                {
                    _cameFrom[nIdx] = current;
                    _gScore[nIdx] = tentativeG;
                    _openStamp[nIdx] = _stamp;
                    float h = Heuristic(nx, ny, gx, gy);
                    if (h < bestClosestH)
                    {
                        bestClosestH = h;
                        bestClosestIdx = nIdx;
                    }
                    open.Enqueue(nIdx, tentativeG + h);
                }
            }
        }

        // Reconstruct path from bestClosestIdx (either exact goal or closest reachable point)
        var reversed = new List<(float X, float Y)>(32);
        int trace = bestClosestIdx;
        while (trace >= 0 && trace != startIdx)
        {
            int tx = trace % Size;
            int ty = trace / Size;
            reversed.Add((tx + 0.5f, ty + 0.5f));
            trace = _cameFrom[trace];
        }

        reversed.Reverse();
        foreach (var pt in reversed)
        {
            cache.Waypoints.Add(pt);
        }

        // Replace final tile center with exact goal coordinates if reachable & open
        if (bestClosestIdx == goalIdx && !IsBlocked(chunk, (int)MathF.Floor(goalX), (int)MathF.Floor(goalY), floor, canCrushWoodWalls))
        {
            if (cache.Waypoints.Count > 0)
            {
                cache.Waypoints[^1] = (goalX, goalY);
            }
        }
    }

    private bool IsBlocked(Chunk32 chunk, int tx, int ty, int floor, bool canCrushWoodWalls)
    {
        if (floor > 0 && chunk.GetGround(tx, ty, floor) == 0) return true;
        ushort tid = chunk.GetStruct(tx, ty, floor);
        if (tid == 0) return false;
        if (canCrushWoodWalls && tid == 104) return false;
        return _catalog.IsTileSolid(tid);
    }

    private (int X, int Y)? FindNearestOpenTile(
        Chunk32 chunk, int gx, int gy, int floor, float fromX, float fromY, bool canCrushWoodWalls)
    {
        (int X, int Y)? best = null;
        float bestScore = float.MaxValue;
        for (int dy = -1; dy <= 1; dy++)
        {
            for (int dx = -1; dx <= 1; dx++)
            {
                if (dx == 0 && dy == 0) continue;
                int nx = gx + dx;
                int ny = gy + dy;
                if (!chunk.InBounds(nx, ny)) continue;
                if (IsBlocked(chunk, nx, ny, floor, canCrushWoodWalls)) continue;
                float dSq = (nx + 0.5f - fromX) * (nx + 0.5f - fromX) + (ny + 0.5f - fromY) * (ny + 0.5f - fromY);
                if (dSq < bestScore)
                {
                    bestScore = dSq;
                    best = (nx, ny);
                }
            }
        }
        return best;
    }

    private static float Heuristic(int x1, int y1, int x2, int y2)
    {
        // Octile distance heuristic for 8-directional grid
        int dx = Math.Abs(x1 - x2);
        int dy = Math.Abs(y1 - y2);
        return Math.Max(dx, dy) + 0.4142f * Math.Min(dx, dy);
    }
}
