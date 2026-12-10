using ExileCore2.PoEMemory.MemoryObjects;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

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

        // Where (grid position) and when each skill was last aimed. Lets a rule treat a
        // ground effect that has no entity of its own (e.g. Volcano) as "still down there".
        private readonly Dictionary<string, List<(Vector2 pos, long time)>> _placements = new();
        private const long PlacementHistoryMs = 120_000;

        // Recorded casts that have not been seen to start yet. The age limit covers presses
        // that are never confirmed or retracted.
        private readonly List<CastToken> _unconfirmed = new();
        private const long PendingMaxMs = 1500;

        public void Confirm(CastToken t) => _unconfirmed.Remove(t);

        public bool IsPending(string skillName)
        {
            long now = Environment.TickCount64;
            _unconfirmed.RemoveAll(t => now - t.Time > PendingMaxMs);
            return _unconfirmed.Any(t => t.Skill == skillName);
        }

        // What a Record call overwrote, so the call can be undone if the cast never happened.
        public class CastToken
        {
            internal string Skill;
            internal long Time;
            internal long? PrevGlobal;
            internal string PrevLastSkill;
            internal long TargetAddr;
            internal long? PrevTarget;
            internal bool HadTarget;
            internal bool HadPlacement;
        }

        public CastToken Record(Entity target, string skillName)
        {
            long now = Environment.TickCount64;
            var token = new CastToken
            {
                Skill = skillName,
                Time = now,
                PrevGlobal = _globalTimes.TryGetValue(skillName, out var pg) ? pg : null,
                PrevLastSkill = LastSkill,
            };
            _globalTimes[skillName] = now;
            LastSkill = skillName;
            _unconfirmed.Add(token);
            if (target == null) return token;
            try
            {
                if (!_placements.TryGetValue(skillName, out var list))
                    _placements[skillName] = list = new List<(Vector2, long)>();
                list.RemoveAll(e => now - e.time > PlacementHistoryMs);
                list.Add((target.GridPos, now));
                token.HadPlacement = true;
            }
            catch { }
            token.HadTarget = true;
            token.TargetAddr = target.Address;
            token.PrevTarget = _times.TryGetValue((target.Address, skillName), out var pt) ? pt : null;
            _times[(target.Address, skillName)] = now;
            return token;
        }

        // Undoes a Record whose cast turned out never to start, so a press that did nothing
        // stops blocking the retry. Only restores what that call overwrote, and only if nothing
        // newer has been recorded for the same skill since.
        public void Retract(CastToken t)
        {
            if (t == null) return;
            _unconfirmed.Remove(t);
            if (_globalTimes.TryGetValue(t.Skill, out var g) && g == t.Time)
            {
                if (t.PrevGlobal.HasValue) _globalTimes[t.Skill] = t.PrevGlobal.Value;
                else _globalTimes.Remove(t.Skill);
                if (LastSkill == t.Skill) LastSkill = t.PrevLastSkill;
            }
            if (t.HadPlacement && _placements.TryGetValue(t.Skill, out var list))
            {
                int i = list.FindLastIndex(e => e.time == t.Time);
                if (i >= 0) list.RemoveAt(i);
            }
            if (t.HadTarget && _times.TryGetValue((t.TargetAddr, t.Skill), out var pt) && pt == t.Time)
            {
                if (t.PrevTarget.HasValue) _times[(t.TargetAddr, t.Skill)] = t.PrevTarget.Value;
                else _times.Remove((t.TargetAddr, t.Skill));
            }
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

        // Ground effects with a limit (Volcano etc.) keep only the newest `limit` placements;
        // casting past the limit removes the oldest. A placement also expires after durationMs.
        // True if origin lies within range of a placement that is still active under those rules.
        public bool IsCoveredByPlacement(string skillName, Vector2 origin, double range, double durationMs, int limit)
        {
            if (!_placements.TryGetValue(skillName, out var list) || list.Count == 0) return false;
            long now = Environment.TickCount64;
            double r2 = range * range;
            int seen = 0;
            for (int i = list.Count - 1; i >= 0 && seen < Math.Max(1, limit); i--, seen++)
            {
                var e = list[i];
                if (now - e.time >= durationMs) break; // older ones are expired too
                if (Vector2.DistanceSquared(origin, e.pos) <= r2) return true;
            }
            return false;
        }

        // Number of placements still active under the same rules.
        public int ActivePlacements(string skillName, double durationMs, int limit)
        {
            if (!_placements.TryGetValue(skillName, out var list)) return 0;
            long now = Environment.TickCount64;
            int n = 0;
            for (int i = list.Count - 1; i >= 0 && n < Math.Max(1, limit); i--)
            {
                if (now - list[i].time >= durationMs) break;
                n++;
            }
            return n;
        }

        // How many times skillName was cast (at a target) since the most recent cast of any of
        // the `since` skills. Counts within the placement history (last 2 minutes).
        // Shield Wall: walls placed since the last warcry broke them.
        public int CastsSince(string skillName, IEnumerable<string> since)
        {
            if (!_placements.TryGetValue(skillName, out var list) || list.Count == 0) return 0;
            long from = long.MinValue;
            foreach (var s in since)
                if (_globalTimes.TryGetValue(s, out var t) && t > from) from = t;
            int n = 0;
            for (int i = list.Count - 1; i >= 0 && list[i].time > from; i--) n++;
            return n;
        }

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
            _placements.Clear();
            _unconfirmed.Clear();
            LastSkill = null;
        }
    }
}
