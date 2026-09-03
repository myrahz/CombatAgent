using ExileCore2.Shared.Attributes;
using ExileCore2.Shared.Nodes;

namespace CombatAgent.Core.Combat.Rules
{
    public class RuleGroup
    {
        public override string ToString() => GroupName?.Value ?? "Group";

        [Menu("Group Name")]
        public TextNode GroupName { get; set; } = new("New Group");

        [Menu("Enabled")]
        public ToggleNode Enabled { get; set; } = new(true);

        [Menu("Location Filter", "Area name substring (empty = all areas)")]
        public TextNode LocationFilter { get; set; } = new("");

        public ContentNode<SkillRule> Rules { get; set; } = new ContentNode<SkillRule>
        {
            EnableItemCollapsing = true,
            ItemFactory = () => new SkillRule(),
        };
    }
}
