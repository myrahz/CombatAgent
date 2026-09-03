using ExileCore2.PoEMemory.Components;
using ExileCore2.PoEMemory.MemoryObjects;
using CombatAgent.Core.Combat.Rules;
using CombatAgent.Core.Combat.Skills;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace CombatAgent.Core.Combat.Context
{
    public class CombatContext
    {
        // Player
        public Entity Player { get; init; }
        public int PowerCharges { get; init; }
        public float HPPercent { get; init; }
        public float ESPercent { get; init; }
        public IReadOnlyList<string> PlayerBuffs { get; init; }

        // Skills available this tick
        public IReadOnlyCollection<ActiveSkill> Skills { get; init; }

        // Resolved aim targets
        public Entity LogicalTarget { get; set; }
        public Entity BestClusterTarget { get; init; }
        public Entity NearestCorpse { get; init; }
        public Entity NearestShocked { get; init; }
        public Entity NearestCullable { get; init; }

        // Raw entity snapshots for spatial queries in RuleState
        public IReadOnlyList<Entity> NearbyAlive { get; init; }
        public IReadOnlyList<Entity> NearbyDead { get; init; }

        // Server ground effects (degen puddles) near the player, for RuleState.NearbyGroundEffect
        public IReadOnlyList<Entity> GroundEffects { get; init; }

        // Every non-monster entity near the player (tornadoes, orbs, walls, doodads), for the
        // path-matching queries RuleState.NearbyObjectCount / ObjectCountNearTarget.
        // GroundEffects is the pre-filtered subset of this list.
        public IReadOnlyList<Entity> NearbyObjects { get; init; }

        // Path of each entity in NearbyObjects, same index. Cached by the builder because
        // Entity.Path never changes and a substring scan per entity per tick is not free.
        public IReadOnlyList<string> NearbyObjectPaths { get; init; }

        // Per-target cast history — shared across ticks via CombatContextBuilder
        public CastTracker CastTracker { get; init; }

        // Built-in target modes resolved by enum
        public Entity ResolveTarget(TargetMode mode) => mode switch
        {
            TargetMode.BestCluster    => BestClusterTarget ?? LogicalTarget,
            TargetMode.NearestCorpse  => NearestCorpse     ?? LogicalTarget,
            TargetMode.NearestShocked => NearestShocked    ?? LogicalTarget,
            TargetMode.NearestCullable => NearestCullable  ?? LogicalTarget,
            _                         => LogicalTarget,
        };

        // Custom target mode: filter NearbyAlive with the mode's expression, then select by method
        public Entity ResolveCustomTarget(TargetModeDef modeDef)
        {
            if (NearbyAlive == null || NearbyAlive.Count == 0) return LogicalTarget;

            var candidates = NearbyAlive
                .Where(e => modeDef.TryFilter(new EntityFilterState(e), out bool pass) && pass)
                .ToList();

            if (candidates.Count == 0) return LogicalTarget;

            var playerPos = Player?.GridPos ?? Vector2.Zero;

            return modeDef.SelectionMethod.Value switch
            {
                "LowestHP"  => candidates.MinBy(e => e.TryGetComponent<Life>(out var lLow)  ? lLow.HPPercentage  : 1f),
                "HighestHP" => candidates.MaxBy(e => e.TryGetComponent<Life>(out var lHigh) ? lHigh.HPPercentage : 0f),
                "Cluster"   => BestClusterTarget != null && candidates.Contains(BestClusterTarget)
                               ? BestClusterTarget
                               : candidates.MinBy(e => Vector2.Distance(playerPos, e.GridPos)),
                _           => candidates.MinBy(e => Vector2.Distance(playerPos, e.GridPos)),
            };
        }
    }
}
