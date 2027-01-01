using SandboxMmo.Server.Data;

namespace SandboxMmo.Server.Simulation.Spatial;

public readonly record struct TileChange(int X, int Y, int Z, ushort TileId);

public sealed class Chunk32
{
    public const int Size = 64;
    public const int MinFloor = -2;
    public const int MaxFloor = 2;

    public static int GroundLayer(int floor) => floor * 2;
    public static int StructLayer(int floor) => floor * 2 + 1;

    public int ChunkX { get; }
    public int ChunkY { get; }

    // Sparse Z-layers: floor * 2 = ground, floor * 2 + 1 = standing structures/resources
    // Floor 0 keeps exact backwards compatibility with Z0 (ground) and Z1 (structures).
    private readonly Dictionary<int, ushort[]> _layers = new();

    public Chunk32(int chunkX, int chunkY)
    {
        ChunkX = chunkX;
        ChunkY = chunkY;
        _layers[0] = new ushort[Size * Size];
        _layers[1] = new ushort[Size * Size];
    }

    public bool InBounds(int x, int y) => x >= 0 && x < Size && y >= 0 && y < Size;

    public ushort GetTile(int x, int y, int z)
    {
        if (!InBounds(x, y)) return 0;
        if (!_layers.TryGetValue(z, out var arr)) return 0;
        return arr[y * Size + x];
    }

    public bool SetTile(int x, int y, int z, ushort tileId)
    {
        if (!InBounds(x, y)) return false;
        if (!_layers.TryGetValue(z, out var arr))
        {
            arr = new ushort[Size * Size];
            _layers[z] = arr;
        }

        int idx = y * Size + x;
        if (arr[idx] == tileId) return false;
        arr[idx] = tileId;
        return true;
    }

    public ushort GetGround(int x, int y, int floor) => GetTile(x, y, GroundLayer(floor));
    public ushort GetStruct(int x, int y, int floor) => GetTile(x, y, StructLayer(floor));
    public bool SetGround(int x, int y, int floor, ushort tileId) => SetTile(x, y, GroundLayer(floor), tileId);
    public bool SetStruct(int x, int y, int floor, ushort tileId) => SetTile(x, y, StructLayer(floor), tileId);

    public IEnumerable<int> LayerIndices => _layers.Keys.OrderBy(k => k);

    public List<int[]> EncodeLayerRle(int z)
    {
        var result = new List<int[]>();
        if (!_layers.TryGetValue(z, out var arr) || arr.Length == 0)
        {
            return result;
        }

        ushort current = arr[0];
        int count = 1;
        for (int i = 1; i < arr.Length; i++)
        {
            if (arr[i] == current)
            {
                count++;
            }
            else
            {
                result.Add([current, count]);
                current = arr[i];
                count = 1;
            }
        }
        result.Add([current, count]);
        return result;
    }

    public List<(int X, int Y, ushort TileId)> GetOverlappingSolidTiles(
        float worldX, float worldY, float radius, GameDataCatalog catalog, int floor = 0)
    {
        var hits = new List<(int, int, ushort)>();
        int minX = Math.Max(0, (int)MathF.Floor(worldX - radius));
        int maxX = Math.Min(Size - 1, (int)MathF.Floor(worldX + radius));
        int minY = Math.Max(0, (int)MathF.Floor(worldY - radius));
        int maxY = Math.Min(Size - 1, (int)MathF.Floor(worldY + radius));

        for (int ty = minY; ty <= maxY; ty++)
        {
            for (int tx = minX; tx <= maxX; tx++)
            {
                // Upper stories (+1, +2): empty air/void ground blocks grounded movement!
                if (floor > 0 && GetGround(tx, ty, floor) == 0)
                {
                    float cx = Math.Clamp(worldX, tx, tx + 1f);
                    float cy = Math.Clamp(worldY, ty, ty + 1f);
                    float vdx = worldX - cx;
                    float vdy = worldY - cy;
                    if (vdx * vdx + vdy * vdy < radius * radius)
                    {
                        hits.Add((tx, ty, 0));
                    }
                    continue;
                }

                ushort tid = GetStruct(tx, ty, floor);
                if (tid == 0 || !catalog.IsTileSolid(tid)) continue;

                // Full-tile AABBs for architectural walls/doors/gates/rock/totems; tighter AABBs for natural props
                float pad = tid is 104 or 106 or 108 or 110 or 113 ? 0.0f : 0.14f;
                float closestX = Math.Clamp(worldX, tx + pad, tx + 1f - pad);
                float closestY = Math.Clamp(worldY, ty + pad, ty + 1f - pad);
                float dx = worldX - closestX;
                float dy = worldY - closestY;
                if (dx * dx + dy * dy < radius * radius)
                {
                    hits.Add((tx, ty, tid));
                }
            }
        }

        return hits;
    }

    public static Chunk32 CreateStarterEmptyChunk()
    {
        var chunk = new Chunk32(0, 0);
        var rng = new Random(777);

        // Z0: 64x64 harsh open wilderness (no artificial safe zones — players build & defend civilization!)
        for (int y = 0; y < Size; y++)
        {
            for (int x = 0; x < Size; x++)
            {
                ushort ground = 1; // grass
                float distPond1 = MathF.Sqrt((x - 46f) * (x - 46f) + (y - 16f) * (y - 16f));
                float distPond2 = MathF.Sqrt((x - 16f) * (x - 16f) + (y - 48f) * (y - 48f));
                if (distPond1 < 4.2f || distPond2 < 3.6f)
                {
                    ground = 2; // water
                }
                else if (Math.Abs(x - 32) <= 1 && y >= 27 && y <= 37)
                {
                    ground = 3; // central crossroads dirt clearing
                }
                else if (Math.Abs(y - 32) <= 1 && x >= 27 && x <= 37)
                {
                    ground = 3;
                }
                chunk.SetTile(x, y, 0, ground);
            }
        }

        // Two distinct wild goblin tribal campfires (NW Forest Camp + SE Ruin Camp) + central lone campfire
        chunk.SetTile(12, 12, 1, 105); // NW Goblin Campfire
        chunk.SetTile(51, 50, 1, 105); // SE Goblin Campfire
        chunk.SetTile(34, 32, 1, 105); // Central crossroads campfire

        // Natural forest groves & stone deposits scattered across 64x64 (leaving center & camps open)
        for (int i = 0; i < 110; i++)
        {
            int tx = rng.Next(2, Size - 2);
            int ty = rng.Next(2, Size - 2);
            if (chunk.GetTile(tx, ty, 0) == 2 || chunk.GetTile(tx, ty, 1) != 0) continue;
            // Keep spawn clearing & camp centers uncluttered
            if (Math.Abs(tx - 32) <= 5 && Math.Abs(ty - 32) <= 5) continue;
            if (Math.Abs(tx - 12) <= 4 && Math.Abs(ty - 12) <= 4) continue;
            if (Math.Abs(tx - 51) <= 4 && Math.Abs(ty - 50) <= 4) continue;

            ushort tileId = rng.NextDouble() < 0.78 ? (ushort)101 : (ushort)102; // tree or boulder
            chunk.SetTile(tx, ty, 1, tileId);
        }

        // Underground floors (-1, -2): stone_floor ground + diggable underground_rock everywhere
        for (int f = MinFloor; f < 0; f++)
        {
            var gArr = new ushort[Size * Size];
            var sArr = new ushort[Size * Size];
            Array.Fill(gArr, (ushort)5);   // stone_floor
            Array.Fill(sArr, (ushort)110); // underground_rock
            chunk._layers[GroundLayer(f)] = gArr;
            chunk._layers[StructLayer(f)] = sArr;
        }

        // Upper story floors (+1, +2): empty air/void until players build wood_floor or stairs_up
        for (int f = 1; f <= MaxFloor; f++)
        {
            chunk._layers[GroundLayer(f)] = new ushort[Size * Size];
            chunk._layers[StructLayer(f)] = new ushort[Size * Size];
        }

        return chunk;
    }
}
