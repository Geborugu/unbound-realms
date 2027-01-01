using SandboxMmo.Server.Data;
using SandboxMmo.Server.Net;
using SandboxMmo.Server.Simulation.Spatial;

namespace SandboxMmo.Server.Simulation.Ecs;

/// <summary>
/// Data-driven automatic branching evolution engine shared identically by Players,
/// Lua Followers, and Wild AI mobs ("Zero Player Privilege").
/// </summary>
public sealed class EvolutionTreeService
{
    private readonly GameDataCatalog _catalog;

    public EvolutionTreeService(GameDataCatalog catalog)
    {
        _catalog = catalog;
    }

    public bool TryEvaluateAutomaticEvolution(
        Entity entity,
        string trigger,
        Chunk32 chunk,
        TransformationService transformService,
        List<TileChange> tickTileChanges,
        List<WorldEventDto> tickEvents,
        out EvolutionDef? triggeredEvo)
    {
        triggeredEvo = null;
        string currentArch = entity.Body.ArchetypeId;

        foreach (var evo in _catalog.Evolutions.Values)
        {
            if (!evo.Trigger.Equals(trigger, StringComparison.OrdinalIgnoreCase)) continue;
            if (!MatchesFromArchetype(evo.FromArchetypes, currentArch)) continue;

            // Check hidden trigger thresholds
            if (entity.Stats.Anima < evo.MinAnima) continue;
            if (entity.Progression.BloodConsumed < evo.MinBlood) continue;
            if (entity.Progression.KillsTotal < evo.MinKills) continue;
            if (entity.Progression.MagicCastsTotal < evo.MinMagicCasts) continue;
            if (!string.IsNullOrEmpty(evo.RequiredMasterySkillId) &&
                entity.Progression.GetMastery(evo.RequiredMasterySkillId) < evo.MinMastery)
            {
                continue;
            }

            if (!_catalog.Archetypes.TryGetValue(evo.ToArchetype, out var targetDef)) continue;

            // Deduct Anima evolution cost and record permanent lineage
            entity.Stats.Anima = MathF.Max(0f, entity.Stats.Anima - evo.AnimaCost);
            entity.Progression.EvolutionLocked = true;
            entity.Progression.DiscoveredEvolutions.Add(evo.Id);
            if (!entity.Progression.EvolutionHistory.Contains(evo.ToArchetype, StringComparer.OrdinalIgnoreCase))
            {
                entity.Progression.EvolutionHistory.Add(evo.ToArchetype);
            }

            if (evo.UnlocksFollowers is { Length: > 0 })
            {
                foreach (var fid in evo.UnlocksFollowers)
                {
                    entity.Progression.UnlockedFollowers.Add(fid);
                }
            }

            if (evo.UnlocksSkills is { Length: > 0 })
            {
                foreach (var sid in evo.UnlocksSkills)
                {
                    entity.Progression.KnownSkills.Add(sid);
                    entity.Progression.SkillMastery.TryAdd(sid, 0f);
                }
            }

            // Crush overlapping destructible props if the new form is a siege_crusher
            if (targetDef.InnateTraits.Contains("siege_crusher", StringComparer.OrdinalIgnoreCase))
            {
                float newRadius = targetDef.BaseRadius * entity.Body.Scale;
                int floor = entity.Transform.Floor;
                int layer = Chunk32.StructLayer(floor);
                var blocking = chunk.GetOverlappingSolidTiles(entity.Transform.X, entity.Transform.Y, newRadius, _catalog, floor);
                foreach (var (tx, ty, tileId) in blocking)
                {
                    if (_catalog.HasTileTag(tileId, "crushable") && chunk.SetStruct(tx, ty, floor, 0))
                    {
                        tickTileChanges.Add(new TileChange(tx, ty, layer, 0));
                    }
                }
            }

            transformService.ApplyArchetypeUnchecked(entity, targetDef);
            entity.Stats.Hp = entity.Stats.MaxHp;
            entity.Stats.Mp = entity.Stats.MaxMp;
            entity.Combat.ClearMoveGoal();
            entity.Combat.CancelWindup();

            string color = evo.ToArchetype switch
            {
                "lesser_undead" or "bone_mage" or "lich" => "#00f5d4",
                "dhampir" or "blood_noble" or "vampire" => "#e63946",
                "hobgoblin" or "ogre_warlord" => "#ff6e40",
                "predator_slime" or "demon_slime" => "#40c4ff",
                _ => "#f0c674"
            };

            string actorLabel = entity.Identity.Brain == BrainKind.PlayerControlled
                ? "YOU"
                : entity.Identity.DisplayName;

            if (entity.Identity.Brain == BrainKind.UtilityAi &&
                (evo.ToArchetype == "hobgoblin" || evo.ToArchetype == "ogre_warlord" || evo.ToArchetype == "lesser_undead"))
            {
                if (!entity.Identity.DisplayName.StartsWith(evo.DisplayName, StringComparison.OrdinalIgnoreCase))
                {
                    entity.Identity.DisplayName = $"{evo.DisplayName} {entity.Identity.DisplayName}";
                }
            }

            tickEvents.Add(new WorldEventDto(
                "transform",
                evo.Id,
                entity.Id,
                [entity.Transform.X, entity.Transform.Y, entity.Transform.Z],
                $"AUTOMATIC EVOLUTION: {actorLabel} evolved into {evo.DisplayName}! (-{(int)evo.AnimaCost} Anima)",
                Color: color));

            triggeredEvo = evo;
            return true;
        }

        return false;
    }

    public string? GetRumorForArchetype(string archetypeId)
    {
        foreach (var evo in _catalog.Evolutions.Values)
        {
            if (evo.ToArchetype.Equals(archetypeId, StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(evo.RumorHint))
            {
                return evo.RumorHint;
            }
        }
        return null;
    }

    /// <summary>
    /// Builds a strictly spoiler-free Evolution Tree DTO list for the client:
    /// walked nodes show their true names, while undiscovered adjacent branches ONLY send "???".
    /// </summary>
    public List<EvolutionNodeDto> BuildSpoilerFreeTree(Entity entity)
    {
        var nodes = new List<EvolutionNodeDto>();
        string currentArch = entity.Body.ArchetypeId;
        var history = entity.Progression.EvolutionHistory;

        if (history.Count == 0)
        {
            history.Add(currentArch);
        }

        for (int i = 0; i < history.Count; i++)
        {
            string archId = history[i];
            string display = _catalog.Archetypes.TryGetValue(archId, out var archDef) ? archDef.DisplayName : archId;
            string? fromId = i > 0 ? history[i - 1] : null;
            nodes.Add(new EvolutionNodeDto(
                Id: archId,
                DisplayName: display,
                Tier: i,
                Unlocked: true,
                IsCurrent: archId.Equals(currentArch, StringComparison.OrdinalIgnoreCase),
                FromId: fromId));
        }

        // Add anonymous "???" mystery nodes for every undiscovered outgoing branch from the current form
        int unknownIdx = 0;
        foreach (var evo in _catalog.Evolutions.Values)
        {
            if (!MatchesFromArchetype(evo.FromArchetypes, currentArch)) continue;
            if (history.Contains(evo.ToArchetype, StringComparer.OrdinalIgnoreCase)) continue;
            unknownIdx++;
            nodes.Add(new EvolutionNodeDto(
                Id: $"unknown_{unknownIdx}",
                DisplayName: "???",
                Tier: history.Count,
                Unlocked: false,
                IsCurrent: false,
                FromId: currentArch));
        }

        return nodes;
    }

    private static bool MatchesFromArchetype(string[] fromArchetypes, string currentArch)
    {
        for (int i = 0; i < fromArchetypes.Length; i++)
        {
            string f = fromArchetypes[i];
            if (f == "*" || f.Equals(currentArch, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }
}
