using SandboxMmo.Server.Data;

namespace SandboxMmo.Server.Simulation.Spatial;

public readonly record struct TileChange(int X, int Y, int Z, ushort TileId);

public sealed class Chunk32
{
    public const int Size = 32;

    public int ChunkX { get; }
    public int ChunkY { get; }

    // Sparse Z-layers: Z0 = ground, Z1 = standing structures/resources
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
        float worldX, float worldY, float radius, GameDataCatalog catalog)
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
                ushort tid = GetTile(tx, ty, 1);
                if (tid == 0 || !catalog.IsTileSolid(tid)) continue;

                // Tighter natural prop AABBs (trees/rocks/campfires) vs full-tile walls so players don't snag on empty corners
                float pad = tid == 104 ? 0.0f : 0.14f;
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
        // Z0: mostly open grass with a dirt center crossroads and small pond
        for (int y = 0; y < Size; y++)
        {
            for (int x = 0; x < Size; x++)
            {
                ushort ground = 1; // grass
                float distPond = MathF.Sqrt((x - 24f) * (x - 24f) + (y - 7f) * (y - 7f));
                if (distPond < 3.4f)
                {
                    ground = 2; // water
                }
                else if (Math.Abs(x - 16) <= 1 && y >= 13 && y <= 18)
                {
                    ground = 3; // dirt clearing marker
                }
                chunk.SetTile(x, y, 0, ground);
            }
        }

        // Z1: sparse natural landmarks (trees + boulders) leaving center open for building
        (int x, int y, ushort id)[] landmarks =
        [
            (4, 4, 101), (5, 4, 101), (4, 6, 101), (7, 5, 102),
            (6, 7, 105), // goblin tribal campfire
            (26, 22, 101), (27, 23, 101), (25, 24, 101), (28, 25, 102),
            (6, 25, 101), (7, 26, 101), (9, 24, 102),
            (22, 14, 101), (10, 10, 101), (12, 22, 101),
            (18, 16, 105) // lone starter campfire
        ];

        foreach (var (x, y, id) in landmarks)
        {
            chunk.SetTile(x, y, 1, id);
        }

        return chunk;
    }
}
