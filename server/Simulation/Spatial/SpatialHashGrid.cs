using SandboxMmo.Server.Simulation.Ecs;

namespace SandboxMmo.Server.Simulation.Spatial;

/// <summary>
/// Uniform spatial hash grid over Chunk32 (8x8 cells of 4x4 tiles each).
/// Converts O(N^2) perception, scanning, and soft separation into O(N) local cell queries.
/// </summary>
public sealed class SpatialHashGrid
{
    public const int CellSize = 4;
    public const int GridDim = Chunk32.Size / CellSize; // 8x8 = 64 cells
    private const int CellCount = GridDim * GridDim;

    private readonly List<Entity>[] _cells = new List<Entity>[CellCount];

    public SpatialHashGrid()
    {
        for (int i = 0; i < CellCount; i++)
        {
            _cells[i] = new List<Entity>(16);
        }
    }

    public void Rebuild(IEnumerable<Entity> entities)
    {
        for (int i = 0; i < CellCount; i++)
        {
            _cells[i].Clear();
        }

        foreach (var ent in entities)
        {
            if (ent.Stats.Hp <= 0) continue;
            int cx = Math.Clamp((int)ent.Transform.X / CellSize, 0, GridDim - 1);
            int cy = Math.Clamp((int)ent.Transform.Y / CellSize, 0, GridDim - 1);
            _cells[cy * GridDim + cx].Add(ent);
        }
    }

    public void QueryRadius(float x, float y, float radius, List<Entity> results)
    {
        results.Clear();
        int minX = Math.Clamp((int)MathF.Floor((x - radius) / CellSize), 0, GridDim - 1);
        int maxX = Math.Clamp((int)MathF.Floor((x + radius) / CellSize), 0, GridDim - 1);
        int minY = Math.Clamp((int)MathF.Floor((y - radius) / CellSize), 0, GridDim - 1);
        int maxY = Math.Clamp((int)MathF.Floor((y + radius) / CellSize), 0, GridDim - 1);
        float rSq = radius * radius;

        for (int cy = minY; cy <= maxY; cy++)
        {
            int row = cy * GridDim;
            for (int cx = minX; cx <= maxX; cx++)
            {
                var bucket = _cells[row + cx];
                for (int i = 0; i < bucket.Count; i++)
                {
                    var ent = bucket[i];
                    float dx = ent.Transform.X - x;
                    float dy = ent.Transform.Y - y;
                    if (dx * dx + dy * dy <= rSq)
                    {
                        results.Add(ent);
                    }
                }
            }
        }
    }
}
