using ExileCore2.PoEMemory.MemoryObjects;
using System;
using System.Collections.Generic;
using System.Linq;

namespace CombatAgent.Core.Combat.Skills
{
    // Tracks when each skill was last cast at each target entity.
    // Used in rule conditions via RuleState.RecentlyCastOn() to block re-casts
    // while a projectile is still in flight (before the debuff appears on the target).
    public class CastTracker
    {
        private readonly Dictionary<(long addr, string skill), long> _times = new();

        // Last cast time per skill regardless of target, for global rotation throttles.
        private readonly Dictionary<string, long> _globalTimes = new();

        // The most recently cast skill, whatever the target. Backs RuleState.LastCast(),
        // which is how a profile expresses an A/B alternation between two skills without
        // the per-routine rotation counter the hardcoded routines keep.
        public string LastSkill { get; private set; }

        public void Record(Entity target, string skillName)
        {
            _globalTimes[skillName] = Environment.TickCount64;
            LastSkill = skillName;
            if (target == null) return;
            _times[(target.Address, skillName)] = Environment.TickCount64;
        }

        public bool WasRecentlyCast(Entity target, string skillName, double cooldownMs)
        {
            if (target == null) return false;
            return _times.TryGetValue((target.Address, skillName), out var t) &&
                   Environment.TickCount64 - t < cooldownMs;
        }

        // Target-independent counterpart to WasRecentlyCast: true if the skill was cast at
        // anything within cooldownMs. Used for rotation-wide throttles (e.g. one mark per 2s).
        public bool WasRecentlyCastAnywhere(string skillName, double cooldownMs) =>
            _globalTimes.TryGetValue(skillName, out var t) &&
            Environment.TickCount64 - t < cooldownMs;

        // Remove entries for entities no longer alive (called once per tick).
        public void Cleanup(IEnumerable<Entity> aliveEntities)
        {
            var aliveAddrs = new HashSet<long>(aliveEntities.Select(e => e.Address));
            foreach (var key in _times.Keys.Where(k => !aliveAddrs.Contains(k.addr)).ToList())
                _times.Remove(key);
        }

        public void Clear()
        {
            _times.Clear();
            _globalTimes.Clear();
            LastSkill = null;
        }
    }
}
