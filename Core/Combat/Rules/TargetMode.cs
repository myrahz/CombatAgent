namespace CombatAgent.Core.Combat.Rules
{
    public enum TargetMode
    {
        LogicalTarget,    // Entity chosen by PriorityCalculator
        BestCluster,      // Entity nearest to the densest cluster center
        NearestCorpse,    // Nearest dead monster (e.g., for devour/consume)
        NearestShocked,   // Nearest shocked alive monster
        NearestCullable,  // Nearest monster at its cull HP threshold
    }
}
