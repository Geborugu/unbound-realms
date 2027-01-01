using System.Text.Json;
using SandboxMmo.Server.Simulation.Ai;
using SandboxMmo.Server.Simulation.Ecs;
using SandboxMmo.Server.Simulation.Spatial;

namespace SandboxMmo.Server.Simulation.Persistence;

public sealed record SavedSocialDto(
    ulong TargetId,
    uint LastUpdatedTick,
    short LastSeenX,
    short LastSeenY,
    sbyte Trust,
    byte Fear,
    byte Familiarity,
    byte LastVerb,
    ushort Flags,
    ushort InteractionCount
);

public sealed record SavedEpisodeDto(
    ulong SubjectId,
    uint Tick,
    short TileX,
    short TileY,
    sbyte TileZ,
    byte Verb,
    byte Importance,
    byte ContextTag,
    ushort PayloadId,
    ushort Confidence
);

public sealed record SavedMobDto(
    ulong Id,
    string Name,
    string ArchetypeId,
    uint FactionId,
    float X,
    float Y,
    float Z,
    float Hp,
    short HomeX,
    short HomeY,
    List<SavedSocialDto> Social,
    List<SavedEpisodeDto> Episodes
);

public sealed record WorldSnapshotDto(
    int Version,
    uint Tick,
    List<int[]> Z0Rle,
    List<int[]> Z1Rle,
    List<SavedMobDto> Mobs,
    Dictionary<int, List<int[]>>? LayersRle = null
);

public static class WorldSnapshotService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    public static void SaveAtomic(string filePath, uint tick, Chunk32 chunk, IReadOnlyDictionary<ulong, Entity> entities)
    {
        var mobs = new List<SavedMobDto>();
        foreach (var ent in entities.Values)
        {
            if (ent.Identity.Brain != BrainKind.UtilityAi || ent.Memory is null || ent.Stats.Hp <= 0)
            {
                continue;
            }

            var social = new List<SavedSocialDto>();
            for (int i = 0; i < MemoryComponent.SocialCapacity; i++)
            {
                var s = ent.Memory.Social[i];
                if (s.TargetId == 0) continue;
                social.Add(new SavedSocialDto(
                    s.TargetId, s.LastUpdatedTick, s.LastSeenX, s.LastSeenY,
                    s.Trust, s.Fear, s.Familiarity, (byte)s.LastVerb, (ushort)s.Flags, s.InteractionCount));
            }

            var episodes = new List<SavedEpisodeDto>();
            for (int i = 0; i < MemoryComponent.EpisodeCapacity; i++)
            {
                var ep = ent.Memory.Episodes[i];
                if (ep.Verb == MemoryVerb.None) continue;
                episodes.Add(new SavedEpisodeDto(
                    ep.SubjectId, ep.Tick, ep.TileX, ep.TileY, ep.TileZ,
                    (byte)ep.Verb, ep.Importance, ep.ContextTag, ep.PayloadId, ep.Confidence));
            }

            mobs.Add(new SavedMobDto(
                ent.Id,
                ent.Identity.DisplayName,
                ent.Body.ArchetypeId,
                ent.Identity.FactionId,
                MathF.Round(ent.Transform.X, 3),
                MathF.Round(ent.Transform.Y, 3),
                MathF.Round(ent.Transform.Z, 3),
                MathF.Round(ent.Stats.Hp, 1),
                ent.Memory.HomeX,
                ent.Memory.HomeY,
                social,
                episodes));
        }

        var layersRle = new Dictionary<int, List<int[]>>();
        foreach (int layerZ in chunk.LayerIndices)
        {
            layersRle[layerZ] = chunk.EncodeLayerRle(layerZ);
        }

        var snapshot = new WorldSnapshotDto(
            Version: 2,
            Tick: tick,
            Z0Rle: chunk.EncodeLayerRle(0),
            Z1Rle: chunk.EncodeLayerRle(1),
            Mobs: mobs,
            LayersRle: layersRle);

        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        string tmpPath = filePath + ".tmp";
        File.WriteAllText(tmpPath, JsonSerializer.Serialize(snapshot, JsonOptions));
        File.Move(tmpPath, filePath, overwrite: true);
    }

    public static WorldSnapshotDto? TryLoad(string filePath)
    {
        if (!File.Exists(filePath)) return null;
        try
        {
            return JsonSerializer.Deserialize<WorldSnapshotDto>(File.ReadAllText(filePath));
        }
        catch
        {
            return null;
        }
    }

    public static void DecodeRleIntoLayer(Chunk32 chunk, int z, List<int[]> rle)
    {
        int idx = 0;
        int total = Chunk32.Size * Chunk32.Size;
        foreach (var pair in rle)
        {
            if (pair.Length < 2) continue;
            ushort tileId = (ushort)pair[0];
            int count = pair[1];
            for (int c = 0; c < count && idx < total; c++, idx++)
            {
                chunk.SetTile(idx % Chunk32.Size, idx / Chunk32.Size, z, tileId);
            }
        }
    }
}
