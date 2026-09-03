using ExileCore2.PoEMemory.MemoryObjects;
using ExileCore2.Shared.Enums;
using CombatAgent.Core.Combat.Context;
using CombatAgent.Core.Combat.Skills;
using System.Collections.Generic;
using System.Linq;

namespace CombatAgent.Core.Combat.Rules
{
    public class RuleEvaluator
    {
        public (SkillRule rule, Entity aimTarget)? Evaluate(
            CombatContext context,
            IReadOnlyList<SkillRule> rules,
            IReadOnlyCollection<ActiveSkill> skills,
            IReadOnlyList<TargetModeDef> customModes = null)
        {
            if (context?.LogicalTarget == null || rules == null || rules.Count == 0)
                return null;

            var targetRarity = context.LogicalTarget.Rarity;
            bool targetIsElite = targetRarity == MonsterRarity.Rare || targetRarity == MonsterRarity.Unique;

            var ruleState = new RuleState(context);

            // `rules` is expected pre-sorted by descending priority - see
            // RuleBasedRoutine.RebuildActiveRules(). Sorting here allocated an ordered
            // enumerable on every tick.
            foreach (var rule in rules)
            {
                if (!rule.Enabled.Value) continue;

                var appliesTo = rule.GetAppliesTo();
                if (appliesTo == AppliesTo.Elite  && !targetIsElite) continue;
                if (appliesTo == AppliesTo.Normal &&  targetIsElite) continue;

                var skillName = rule.SkillName.Value;
                var skill = skills.FirstOrDefault(s => s.Name == skillName);
                if (skill == null || !skill.CanUse) continue;

                if (!rule.TryEvaluate(ruleState, out bool condMet) || !condMet) continue;

                var aimTarget = ResolveAimTarget(context, rule.TargetMode.Value, customModes);
                if (aimTarget == null) continue;

                return (rule, aimTarget);
            }

            return null;
        }

        private static Entity ResolveAimTarget(
            CombatContext context,
            string modeName,
            IReadOnlyList<TargetModeDef> customModes)
        {
            // Try built-in enum first
            if (System.Enum.TryParse<TargetMode>(modeName, out var builtIn))
                return context.ResolveTarget(builtIn);

            // Look up custom mode by name
            if (customModes != null)
            {
                var def = customModes.FirstOrDefault(m =>
                    m.Enabled.Value &&
                    string.Equals(m.Name.Value, modeName, System.StringComparison.OrdinalIgnoreCase));

                if (def != null)
                    return context.ResolveCustomTarget(def) ?? context.LogicalTarget;
            }

            return context.LogicalTarget;
        }
    }
}
