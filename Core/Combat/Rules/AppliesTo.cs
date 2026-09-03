namespace CombatAgent.Core.Combat.Rules
{
    public enum AppliesTo
    {
        All,     // Evaluate regardless of target rarity
        Normal,  // White and Magic targets only
        Elite,   // Rare and Unique targets only
    }
}
