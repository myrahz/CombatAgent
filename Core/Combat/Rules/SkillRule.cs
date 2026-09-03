using ExileCore2.Shared.Attributes;
using ExileCore2.Shared.Nodes;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;

namespace CombatAgent.Core.Combat.Rules
{
    public class SkillRule
    {
        public override string ToString() => SkillName?.Value ?? "Rule";

        [Menu("Enabled")]
        public ToggleNode Enabled { get; set; } = new(true);

        [Menu("Priority", "Higher priority rules are evaluated first")]
        public RangeNode<int> Priority { get; set; } = new(0, -100, 500);

        [Menu("Skill Name", "Internal game skill name (e.g. FrostBombPlayer)")]
        public TextNode SkillName { get; set; } = new("");

        [Menu("Condition", "Boolean expression: Always | PowerCharges >= 3 | TargetIsElite | HasBuff(\"x\") | NearbyMonsters(40) >= 5")]
        public TextNode Condition { get; set; } = new("Always");

        [Menu("Target Mode", "Built-in: LogicalTarget | BestCluster | NearestCorpse | NearestShocked | NearestCullable | or any custom mode name")]
        public TextNode TargetMode { get; set; } = new("LogicalTarget");

        [Menu("Applies To")]
        public ListNode AppliesTo { get; set; } = new ListNode
        {
            Values = new List<string> { "All", "Normal", "Elite" },
            Value = "All"
        };

        [Menu("Weight Bonus", "Added to targeting score for entities where this rule's condition fires")]
        public RangeNode<float> TargetWeightBonus { get; set; } = new(0f, 0f, 50f);

        // Aim placement. Target Mode picks *which* entity to aim at; these two shift the aim
        // point along the player->entity screen line, for skills that should land short of the
        // target (thrown grenades). The defaults 1.0 / 0.0 aim exactly at the entity.
        [Menu("Aim Lerp", "Where to aim along the player->target line: 1 = on the target, 0 = on the player")]
        public RangeNode<float> AimLerp { get; set; } = new(1f, 0f, 1f);

        [Menu("Aim Pullback", "Screen pixels to pull the aim point back toward the player after the lerp")]
        public RangeNode<float> AimPullback { get; set; } = new(0f, 0f, 500f);

        // ---- compiled expression cache (not serialized) ----

        [JsonIgnore] private Func<RuleState, bool> _compiled;
        [JsonIgnore] private string _lastCompiledCondition;
        [JsonIgnore] private string _compilationError;
        [JsonIgnore] private bool _compileAttempted;

        public Rules.AppliesTo GetAppliesTo() =>
            Enum.TryParse<Rules.AppliesTo>(AppliesTo?.Value, out var a) ? a : Rules.AppliesTo.All;

        public bool TryEvaluate(RuleState state, out bool result)
        {
            result = false;
            var conditionStr = Condition?.Value?.Trim();
            if (string.IsNullOrEmpty(conditionStr)) return false;

            // Recompile only when the expression text actually changes. Keying off
            // `_compiled == null` retried a *failed* compile on every tick, which meant a
            // full Dynamic LINQ parse, a thrown exception and a log line per tick, forever,
            // for one typo in a profile.
            if (!_compileAttempted || _lastCompiledCondition != conditionStr)
            {
                _compiled = RuleCompiler.Compile<RuleState>(conditionStr, out _compilationError);
                _lastCompiledCondition = conditionStr;
                _compileAttempted = true;
            }

            if (_compiled == null) return false;

            try { result = _compiled(state); return true; }
            catch { return false; }
        }

        public string GetCompilationError() => _compilationError;
    }
}
