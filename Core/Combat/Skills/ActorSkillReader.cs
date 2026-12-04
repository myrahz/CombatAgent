using ExileCore2.PoEMemory.Components;
using ExileCore2.PoEMemory.MemoryObjects;
using ExileCore2.Shared.Enums;
using System;
using System.Collections.Generic;

namespace CombatAgent.Core.Combat.Skills
{
    // Reads live skill state straight from the actor.
    //
    // The actor lists most skills twice: a live entry and an idle copy that sits at stage 1.
    // The skill bar can hand back either one, so state read through ActiveSkill.Skill may be the
    // idle copy and look permanently idle. Anything that needs the real state reads every entry
    // with the skill name and takes the highest stage, which is always the live one.
    public static class ActorSkillReader
    {
        public static int MaxStage(Entity player, string name)
        {
            int best = 0;
            try
            {
                if (player == null || string.IsNullOrEmpty(name)) return 0;
                if (!player.TryGetComponent<Actor>(out var actor) || actor.ActorSkills == null) return 0;
                foreach (var a in actor.ActorSkills)
                {
                    if (a == null || a.Name != name) continue;
                    int st = a.SkillUseStage;
                    if (st > best) best = st;
                }
            }
            catch { }
            return best;
        }

        // True if any actor entry with this name is on cooldown. The skill bar can be bound to a
        // copy that never updates (Infernal Cry reported CanBeUsed and 1 use while the live
        // entries were on cooldown), so the cooldown is read from every entry.
        public static bool AnyOnCooldown(Entity player, string name)
        {
            try
            {
                if (player == null || string.IsNullOrEmpty(name)) return false;
                if (!player.TryGetComponent<Actor>(out var actor) || actor.ActorSkills == null) return false;
                foreach (var a in actor.ActorSkills)
                    if (a != null && a.Name == name && a.IsOnCooldown) return true;
            }
            catch { }
            return false;
        }

        // Skill stats (BaseLimit, SkillEffectDuration, ...) as the game computes them for the
        // socketed gem and supports. Duplicate actor entries exist, so the entry with the most
        // stats is used. Cached ~500 ms per skill because rules are evaluated every tick.
        private static readonly Dictionary<string, (long at, Dictionary<GameStat, int> stats)> _statCache = new();
        private const long StatCacheMs = 500;

        public static bool TryGetStat(Entity player, string name, GameStat stat, out int value)
        {
            value = 0;
            try
            {
                var stats = GetStats(player, name);
                return stats != null && stats.TryGetValue(stat, out value);
            }
            catch { return false; }
        }

        private static Dictionary<GameStat, int> GetStats(Entity player, string name)
        {
            if (player == null || string.IsNullOrEmpty(name)) return null;
            long now = Environment.TickCount64;
            if (_statCache.TryGetValue(name, out var c) && now - c.at < StatCacheMs) return c.stats;

            Dictionary<GameStat, int> best = null;
            try
            {
                if (player.TryGetComponent<Actor>(out var actor) && actor.ActorSkills != null)
                {
                    foreach (var a in actor.ActorSkills)
                    {
                        if (a == null || a.Name != name) continue;
                        var st = a.Stats;
                        if (st != null && (best == null || st.Count > best.Count)) best = st;
                    }
                }
            }
            catch { }
            // Cache misses too, so an unreadable skill is not re-scanned every rule.
            _statCache[name] = (now, best);
            return best;
        }
    }
}
