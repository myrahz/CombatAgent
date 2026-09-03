using ExileCore2.Shared.Attributes;
using ExileCore2.Shared.Nodes;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;

namespace CombatAgent.Core.Combat.Rules
{
    // A named, user-defined target selection strategy.
    // Reference it by Name in a SkillRule's Target Mode field.
    // Entity Filter is a Boolean expression evaluated against each candidate entity:
    //   IsElite | IsNormal | HPPercent < 0.5 | HasBuff("shocked") | IsCullable | Always
    // Selection Method picks which matching entity to aim at.
    public class TargetModeDef
    {
        public override string ToString() => Name?.Value ?? "Custom Mode";

        [Menu("Name", "Name to reference in SkillRule's Target Mode field")]
        public TextNode Name { get; set; } = new("CustomMode");

        [Menu("Enabled")]
        public ToggleNode Enabled { get; set; } = new(true);

        [Menu("Entity Filter", "Boolean expression on each candidate: IsElite | HPPercent < 0.5 | HasBuff(\"shocked\") | Always")]
        public TextNode EntityFilter { get; set; } = new("Always");

        [Menu("Selection Method", "Nearest | LowestHP | HighestHP | Cluster")]
        public ListNode SelectionMethod { get; set; } = new ListNode
        {
            Values = new List<string> { "Nearest", "LowestHP", "HighestHP", "Cluster" },
            Value = "Nearest"
        };

        // ---- compiled filter cache (not serialized) ----

        [JsonIgnore] private Func<EntityFilterState, bool> _compiled;
        [JsonIgnore] private string _lastCompiledFilter;
        [JsonIgnore] private string _compilationError;
        [JsonIgnore] private bool _compileAttempted;

        public bool TryFilter(EntityFilterState state, out bool result)
        {
            result = false;
            var expr = EntityFilter?.Value?.Trim();
            if (string.IsNullOrEmpty(expr)) { result = true; return true; }

            // See SkillRule.TryEvaluate: a failed compile must be cached too, otherwise it
            // is retried (and logged) on every evaluation.
            if (!_compileAttempted || _lastCompiledFilter != expr)
            {
                _compiled = RuleCompiler.Compile<EntityFilterState>(expr, out _compilationError);
                _lastCompiledFilter = expr;
                _compileAttempted = true;
            }

            if (_compiled == null) return false;

            try { result = _compiled(state); return true; }
            catch { return false; }
        }

        public string GetCompilationError() => _compilationError;
    }
}
