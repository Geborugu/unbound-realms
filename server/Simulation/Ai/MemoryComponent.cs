using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SandboxMmo.Server.Simulation.Spatial;

namespace SandboxMmo.Server.Simulation.Ai;

public enum MemoryVerb : byte
{
    None            = 0,
    AttackedBy      = 1,
    KinKilledBy     = 2,
    SparedBy        = 3,
    FedBy           = 4,
    TradedWith      = 5,
    SawStructure    = 6,
    AmbushLocation  = 7,
    FoundResource   = 8,
    SawApexPredator = 9,
    ObservedRecipe  = 10,
    ObservedAbility = 11
}

[Flags]
public enum SocialFlags : ushort
{
    None         = 0,
    IsFactionId  = 1 << 0,
    IsNemesis    = 1 << 1,
    IsPatron     = 1 << 2,
    SparedMyLife = 1 << 3,
    GaveFood     = 1 << 4
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct SocialRecord // 24 bytes
{
    public ulong TargetId;          // 8B
    public uint LastUpdatedTick;    // 4B
    public short LastSeenX;         // 2B
    public short LastSeenY;         // 2B
    public sbyte Trust;             // 1B: -128..+127
    public byte Fear;               // 1B: 0..255
    public byte Familiarity;        // 1B: 0..255
    public MemoryVerb LastVerb;     // 1B
    public SocialFlags Flags;       // 2B
    public ushort InteractionCount; // 2B
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct EpisodicMemory // 24 bytes
{
    public ulong SubjectId;     // 8B
    public uint Tick;           // 4B
    public short TileX;         // 2B
    public short TileY;         // 2B
    public sbyte TileZ;         // 1B
    public MemoryVerb Verb;     // 1B
    public byte Importance;     // 1B: 0..255
    public byte ContextTag;     // 1B
    public ushort PayloadId;    // 2B
    public ushort Confidence;   // 2B: 0..1000 (1000 = first-hand)
}

[InlineArray(16)]
public struct SocialTable16
{
    private SocialRecord _element0;
}

[InlineArray(16)]
public struct EpisodicRing16
{
    private EpisodicMemory _element0;
}

public sealed record MemoryShardEntry(
    string Verb,
    int X,
    int Y,
    int Z,
    uint Tick,
    int Importance,
    int Confidence,
    string Label
);

public sealed class MemoryComponent
{
    public const int SocialCapacity = 16;
    public const int EpisodeCapacity = 16;

    public SocialTable16 Social;
    public EpisodicRing16 Episodes;
    public byte EpisodeWriteCursor;

    public sbyte DefaultStrangerTrust { get; set; } = -25;
    public short HomeX { get; set; } = 6;
    public short HomeY { get; set; } = 7;

    // Transient AI state (not persisted as long-term memory)
    public string CurrentGoal { get; set; } = "patrol";
    public float GoalX { get; set; }
    public float GoalY { get; set; }
    public ulong GoalTargetId { get; set; }
    public bool HasUrgentGossip { get; set; }
    public uint LastGossipTick { get; set; }
    public uint LastAttackTick { get; set; }
    public uint LastDamagedTick { get; set; }
    public ulong LastAttackerId { get; set; }
    public uint LastBuildTick { get; set; }

    // Anti-stuck & cornered Last Stand state (transient)
    public float LastProgressX { get; set; }
    public float LastProgressY { get; set; }
    public uint LastProgressTick { get; set; }
    public uint CorneredUntilTick { get; set; }

    // Pack Rallying state (transient, coordinated by leaders or nearby kin)
    public ulong RallyTargetId { get; set; }
    public uint RallyUntilTick { get; set; }
    public float RallyX { get; set; }
    public float RallyY { get; set; }
    public string? RallyKind { get; set; } // "attack" | "raid"
    public uint LastRallyShoutTick { get; set; }

    public int FindSocialSlot(ulong targetId)
    {
        for (int i = 0; i < SocialCapacity; i++)
        {
            if (Social[i].TargetId == targetId && targetId != 0)
            {
                return i;
            }
        }
        return -1;
    }

    public float GetEffectiveTrust(ulong targetId, uint currentTick)
    {
        int idx = FindSocialSlot(targetId);
        if (idx < 0) return DefaultStrangerTrust;
        return ComputeEffectiveTrust(in Social[idx], currentTick);
    }

    public float GetEffectiveFear(ulong targetId, uint currentTick)
    {
        int idx = FindSocialSlot(targetId);
        if (idx < 0) return 0f;
        return ComputeEffectiveFear(in Social[idx], currentTick);
    }

    public static float ComputeEffectiveTrust(in SocialRecord rec, uint currentTick)
    {
        float minutes = currentTick >= rec.LastUpdatedTick
            ? (currentTick - rec.LastUpdatedTick) / (20f * 60f)
            : 0f;
        float decay = minutes * 0.4f;
        if ((rec.Flags & (SocialFlags.IsNemesis | SocialFlags.IsPatron)) != 0)
            decay *= 0.25f;

        if (rec.Trust > 0) return MathF.Max(0f, rec.Trust - decay);
        if (rec.Trust < 0) return MathF.Min(0f, rec.Trust + decay);
        return 0f;
    }

    public static float ComputeEffectiveFear(in SocialRecord rec, uint currentTick)
    {
        float minutes = currentTick >= rec.LastUpdatedTick
            ? (currentTick - rec.LastUpdatedTick) / (20f * 60f)
            : 0f;
        float decay = minutes * 1.5f;
        return MathF.Max(0f, rec.Fear - decay);
    }

    public ref SocialRecord RecordSocialEvent(
        ulong targetId,
        int trustDelta,
        int fearDelta,
        MemoryVerb verb,
        short x,
        short y,
        uint tick,
        SocialFlags addFlags = SocialFlags.None,
        int familiarityGain = 12)
    {
        int slot = FindSocialSlot(targetId);
        if (slot < 0)
        {
            slot = FindOrEvictSocialSlot(tick);
            Social[slot] = new SocialRecord
            {
                TargetId = targetId,
                Trust = DefaultStrangerTrust,
                Fear = 0,
                Familiarity = 0,
                LastUpdatedTick = tick
            };
        }

        ref var rec = ref Social[slot];
        int nextTrust = Math.Clamp(rec.Trust + trustDelta, -128, 127);
        int nextFear = Math.Clamp(rec.Fear + fearDelta, 0, 255);
        int nextFam = Math.Clamp(rec.Familiarity + familiarityGain, 0, 255);

        rec.Trust = (sbyte)nextTrust;
        rec.Fear = (byte)nextFear;
        rec.Familiarity = (byte)nextFam;
        rec.LastVerb = verb;
        rec.LastSeenX = x;
        rec.LastSeenY = y;
        rec.LastUpdatedTick = tick;
        rec.InteractionCount = (ushort)Math.Min(ushort.MaxValue, rec.InteractionCount + 1);
        rec.Flags |= addFlags;

        if (rec.Trust <= -60 || rec.Fear >= 150)
        {
            rec.Flags |= SocialFlags.IsNemesis;
            rec.Flags &= ~SocialFlags.IsPatron;
        }
        else if (rec.Trust >= 35)
        {
            rec.Flags |= SocialFlags.IsPatron;
            rec.Flags &= ~SocialFlags.IsNemesis;
        }

        return ref rec;
    }

    public void RecordEpisode(
        MemoryVerb verb,
        ulong subjectId,
        short x,
        short y,
        sbyte z,
        uint tick,
        byte importance,
        byte contextTag = 0,
        ushort payloadId = 0,
        ushort confidence = 1000)
    {
        // Deduplicate near-identical recent spatial observations to preserve buffer space
        for (int i = 0; i < EpisodeCapacity; i++)
        {
            ref var existing = ref Episodes[i];
            if (existing.Verb == verb &&
                Math.Abs(existing.TileX - x) <= 2 &&
                Math.Abs(existing.TileY - y) <= 2 &&
                existing.ContextTag == contextTag)
            {
                existing.Tick = tick;
                existing.SubjectId = subjectId;
                existing.Importance = Math.Max(existing.Importance, importance);
                existing.Confidence = Math.Max(existing.Confidence, confidence);
                return;
            }
        }

        // Priority-protected ring write: skip critical slots (Importance >= 200) on first pass
        int chosen = -1;
        for (int step = 0; step < EpisodeCapacity; step++)
        {
            int idx = (EpisodeWriteCursor + step) % EpisodeCapacity;
            if (Episodes[idx].Verb == MemoryVerb.None || Episodes[idx].Importance < 200)
            {
                chosen = idx;
                break;
            }
        }

        // If all 16 slots are critical, overwrite the oldest one
        if (chosen < 0)
        {
            uint oldestTick = uint.MaxValue;
            chosen = 0;
            for (int i = 0; i < EpisodeCapacity; i++)
            {
                if (Episodes[i].Tick < oldestTick)
                {
                    oldestTick = Episodes[i].Tick;
                    chosen = i;
                }
            }
        }

        Episodes[chosen] = new EpisodicMemory
        {
            SubjectId = subjectId,
            Tick = tick,
            TileX = x,
            TileY = y,
            TileZ = z,
            Verb = verb,
            Importance = importance,
            ContextTag = contextTag,
            PayloadId = payloadId,
            Confidence = confidence
        };

        EpisodeWriteCursor = (byte)((chosen + 1) % EpisodeCapacity);
    }

    public int CountActiveEpisodes()
    {
        int count = 0;
        for (int i = 0; i < EpisodeCapacity; i++)
        {
            if (Episodes[i].Verb != MemoryVerb.None) count++;
        }
        return count;
    }

    public bool TryFindRecentEpisode(MemoryVerb verb, out EpisodicMemory result)
    {
        uint bestTick = 0;
        int bestIdx = -1;
        for (int i = 0; i < EpisodeCapacity; i++)
        {
            if (Episodes[i].Verb == verb && Episodes[i].Tick >= bestTick)
            {
                bestTick = Episodes[i].Tick;
                bestIdx = i;
            }
        }

        if (bestIdx >= 0)
        {
            result = Episodes[bestIdx];
            return true;
        }

        result = default;
        return false;
    }

    public bool TryFindBestRaidStructure(int floor, Chunk32 chunk, out EpisodicMemory result)
    {
        int bestPriority = -1;
        uint bestTick = 0;
        int bestIdx = -1;
        for (int i = 0; i < EpisodeCapacity; i++)
        {
            var ep = Episodes[i];
            if (ep.Verb != MemoryVerb.SawStructure || ep.TileZ != floor) continue;
            if (!chunk.InBounds(ep.TileX, ep.TileY)) continue;
            ushort tid = chunk.GetStruct(ep.TileX, ep.TileY, floor);
            if (tid is not (113 or 108 or 106 or 104)) continue;

            int priority = tid switch
            {
                113 => 4, // Claim Totem
                108 => 3, // Castle Gate 3x1
                106 => 2, // Wood Door 1x1
                _   => 1  // Wood Wall
            };

            if (priority > bestPriority || (priority == bestPriority && ep.Tick >= bestTick))
            {
                bestPriority = priority;
                bestTick = ep.Tick;
                bestIdx = i;
            }
        }

        if (bestIdx >= 0)
        {
            result = Episodes[bestIdx];
            return true;
        }

        result = default;
        return false;
    }

    public bool HasRecentTrauma(uint currentTick, uint windowTicks = 20 * 45)
    {
        for (int i = 0; i < EpisodeCapacity; i++)
        {
            var ep = Episodes[i];
            if ((ep.Verb == MemoryVerb.AttackedBy ||
                 ep.Verb == MemoryVerb.KinKilledBy ||
                 ep.Verb == MemoryVerb.AmbushLocation ||
                 ep.Verb == MemoryVerb.SawApexPredator) &&
                currentTick - ep.Tick <= windowTicks)
            {
                return true;
            }
        }
        return false;
    }

    public bool HasObservedAbility(ushort abilityHash)
    {
        for (int i = 0; i < EpisodeCapacity; i++)
        {
            var ep = Episodes[i];
            if (ep.Verb == MemoryVerb.ObservedAbility && ep.PayloadId == abilityHash)
            {
                return true;
            }
        }
        return false;
    }

    public bool HasNemesisVeteranStatus(out ulong nemesisId)
    {
        for (int i = 0; i < SocialCapacity; i++)
        {
            var rec = Social[i];
            if (rec.TargetId != 0 &&
                (rec.Flags & SocialFlags.IsNemesis) != 0 &&
                rec.InteractionCount >= 3)
            {
                nemesisId = rec.TargetId;
                return true;
            }
        }
        nemesisId = 0;
        return false;
    }

    /// <summary>
    /// Merges top-salience social impressions and episodic memories from speaker to listener with attenuation.
    /// </summary>
    public static int TransferGossip(MemoryComponent speaker, MemoryComponent listener, uint currentTick, bool listenerFearless = false)
    {
        int shared = 0;

        // 1. Share up to 2 highest-salience social impressions
        var topSocial = new List<(int Idx, float Salience)>(SocialCapacity);
        for (int i = 0; i < SocialCapacity; i++)
        {
            if (speaker.Social[i].TargetId == 0) continue;
            float sal = ComputeSocialSalience(in speaker.Social[i], currentTick);
            topSocial.Add((i, sal));
        }
        topSocial.Sort((a, b) => b.Salience.CompareTo(a.Salience));

        for (int k = 0; k < Math.Min(2, topSocial.Count); k++)
        {
            var src = speaker.Social[topSocial[k].Idx];
            int trustDelta = (int)MathF.Round((src.Trust - listener.DefaultStrangerTrust) * 0.45f);
            int fearDelta = listenerFearless ? 0 : (int)MathF.Round(src.Fear * 0.60f);
            if (Math.Abs(trustDelta) < 4 && fearDelta < 8) continue;

            listener.RecordSocialEvent(
                src.TargetId,
                trustDelta,
                fearDelta,
                src.LastVerb,
                src.LastSeenX,
                src.LastSeenY,
                currentTick,
                familiarityGain: 5);
            shared++;
        }

        // 2. Share up to 2 highest-importance episodic memories
        var topEpisodes = new List<(int Idx, float Score)>(EpisodeCapacity);
        for (int i = 0; i < EpisodeCapacity; i++)
        {
            var ep = speaker.Episodes[i];
            if (ep.Verb == MemoryVerb.None || ep.Confidence < 350) continue;
            topEpisodes.Add((i, ep.Importance * (ep.Confidence / 1000f)));
        }
        topEpisodes.Sort((a, b) => b.Score.CompareTo(a.Score));

        for (int k = 0; k < Math.Min(2, topEpisodes.Count); k++)
        {
            var ep = speaker.Episodes[topEpisodes[k].Idx];
            ushort nextConf = (ushort)Math.Max(200, (int)(ep.Confidence * 0.65f));
            listener.RecordEpisode(
                ep.Verb,
                ep.SubjectId,
                ep.TileX,
                ep.TileY,
                ep.TileZ,
                ep.Tick,
                (byte)Math.Max(40, ep.Importance - 20),
                ep.ContextTag,
                ep.PayloadId,
                nextConf);
            shared++;
        }

        return shared;
    }

    public List<MemoryShardEntry> ExtractMemoryShardIntel(int maxEntries = 3)
    {
        var candidates = new List<(EpisodicMemory Ep, float Score)>();
        for (int i = 0; i < EpisodeCapacity; i++)
        {
            var ep = Episodes[i];
            if (ep.Verb == MemoryVerb.None) continue;
            if (ep.Verb is MemoryVerb.SawStructure or MemoryVerb.AmbushLocation or
                MemoryVerb.FoundResource or MemoryVerb.SawApexPredator or MemoryVerb.ObservedRecipe)
            {
                candidates.Add((ep, ep.Importance * (ep.Confidence / 1000f)));
            }
        }

        candidates.Sort((a, b) => b.Score.CompareTo(a.Score));
        var result = new List<MemoryShardEntry>();
        foreach (var (ep, _) in candidates.Take(maxEntries))
        {
            result.Add(new MemoryShardEntry(
                Verb: ep.Verb.ToString(),
                X: ep.TileX,
                Y: ep.TileY,
                Z: ep.TileZ,
                Tick: ep.Tick,
                Importance: ep.Importance,
                Confidence: ep.Confidence,
                Label: DescribeEpisode(ep)
            ));
        }

        return result;
    }

    private static string DescribeEpisode(in EpisodicMemory ep) => ep.Verb switch
    {
        MemoryVerb.SawStructure when ep.ContextTag == 113 => "Claim Totem",
        MemoryVerb.SawStructure when ep.ContextTag == 108 => "Castle Gate",
        MemoryVerb.SawStructure when ep.ContextTag == 106 => "Fortified Door",
        MemoryVerb.SawStructure when ep.ContextTag == 104 => "Player Wood Fort",
        MemoryVerb.SawStructure when ep.ContextTag == 105 => "Goblin Campfire",
        MemoryVerb.SawStructure => "Fortified Structure",
        MemoryVerb.AmbushLocation => "Bloody Ambush Site",
        MemoryVerb.FoundResource when ep.ContextTag == 101 => "Timber Grove",
        MemoryVerb.FoundResource when ep.ContextTag == 102 => "Stone Deposit",
        MemoryVerb.FoundResource => "Resource Cache",
        MemoryVerb.SawApexPredator => "Apex Threat Sighting!",
        MemoryVerb.ObservedRecipe => "Crafting Clue",
        MemoryVerb.ObservedAbility => "Deadly Spell Warning",
        _ => ep.Verb.ToString()
    };

    private int FindOrEvictSocialSlot(uint currentTick)
    {
        int lowestIdx = 0;
        float lowestSalience = float.MaxValue;
        for (int i = 0; i < SocialCapacity; i++)
        {
            if (Social[i].TargetId == 0) return i;
            float sal = ComputeSocialSalience(in Social[i], currentTick);
            if (sal < lowestSalience)
            {
                lowestSalience = sal;
                lowestIdx = i;
            }
        }
        return lowestIdx;
    }

    private static float ComputeSocialSalience(in SocialRecord rec, uint currentTick)
    {
        float ageMinutes = currentTick >= rec.LastUpdatedTick
            ? (currentTick - rec.LastUpdatedTick) / (20f * 60f)
            : 0f;
        return MathF.Abs(rec.Trust) + rec.Fear * 1.5f + rec.Familiarity * 0.5f - ageMinutes * 2.0f;
    }
}
