using ExileCore2.PoEMemory.Components;
using ExileCore2.PoEMemory.MemoryObjects;
using ExileCore2.Shared.Enums;
using System;
using System.Numerics;

namespace CombatAgent.Core.Combat.Context
{
    // What a monster's current ability is aimed at, read from its Actor.CurrentAction: the entity
    // it targets and the ground point it is cast at. The game does not expose the ability's hit
    // area (and skill stat names are unreliable after patches), so this says "aimed at you", not
    // "will hit you": a rule supplies the radius around the player it treats as a hit.
    public static class MonsterAim
    {
        public readonly struct Aim
        {
            public readonly bool TargetsPlayer;  // the action's target entity is the player
            public readonly float DestDist;      // grid distance from the cast point to the player
            public readonly string Skill;        // the ability's skill name, or the action type
            public readonly int ActionId;        // changes per new action; lets the recorder log each cast once
            public Aim(bool targetsPlayer, float destDist, string skill, int actionId)
            { TargetsPlayer = targetsPlayer; DestDist = destDist; Skill = skill; ActionId = actionId; }

            // Aimed at the player: targets them, or lands within radius of them.
            public bool At(float radius) => TargetsPlayer || DestDist <= radius;
        }

        // False when the monster is not using an ability or its action cannot be read.
        public static bool TryRead(Entity monster, Entity player, out Aim aim)
        {
            aim = default;
            if (monster == null || player == null) return false;
            try
            {
                if (!monster.TryGetComponent<Actor>(out var actor)) return false;
                if (!actor.Action.HasFlag(ActionFlags.UsingAbility)) return false;
                var ca = actor.CurrentAction;
                if (ca == null) return false;

                bool targetsPlayer = false;
                try { targetsPlayer = ca.Target != null && ca.Target.Address == player.Address; } catch { }

                float destDist = float.MaxValue;
                try
                {
                    var dest = new Vector2(ca.DestinationX, ca.DestinationY);
                    // An action with no cast point reads (0,0): treat it as not landing anywhere.
                    if (dest != Vector2.Zero) destDist = Vector2.Distance(dest, player.GridPos);
                }
                catch { }

                string skill = null;
                try { skill = ca.Skill?.Name; } catch { }
                if (string.IsNullOrEmpty(skill))
                {
                    try { skill = ca.ActionType.ToString(); } catch { }
                }

                aim = new Aim(targetsPlayer, destDist, skill ?? "?", actor.ActionId);
                return true;
            }
            catch { return false; }
        }
    }
}
