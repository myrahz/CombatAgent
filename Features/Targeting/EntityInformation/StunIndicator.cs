using ExileCore2.PoEMemory.Components;
using ExileCore2.PoEMemory.MemoryObjects;
using System;
using System.Collections.Generic;

namespace CombatAgent.Features.Targeting.EntityInformation
{
    // "Primed for Stun" detection.
    //
    // The game gives no stat or buff for it. The icon above a monster is an attached animated object
    // the client spawns on the monster while it is primed, and only while a skill/support that cares
    // about it is equipped (the Aftershock support): Metadata/Effects/Spells/supports/aftershock/stun_indicator.ao.
    // It sits in the AttachedAnimatedObject component of the monster's base animated object:
    //
    //   monster -> Animated.BaseAnimatedObjectEntity -> AttachedAnimatedObject.Attachments[i].Entity.Path
    //
    // Verified on live monsters: present on the two icon-bearing monsters, absent on same-type monsters without it.
    // Other effects share that list (burning adds debuff_fx/Audio/Fire.ao) and some attachments have a null
    // path, so match the path, never the attachment count.
    //
    // The icon only exists while the gem is equipped, so "false" can also mean "gem not equipped".
    public static class StunIndicator
    {
        public const string IndicatorPathSuffix = "stun_indicator.ao";

        // Killing Palm's cull marker works the same way: an attached animated object on the base
        // animated object, Metadata/Effects/Spells/monk_killingpalm/culling_Indicator.ao.
        public const string CullIndicatorPathSuffix = "culling_indicator.ao";

        // Reading walks four objects and every attachment's path, and a rule pass can ask about every
        // monster in range several times per tick (target weights, aim modes, conditions). A short
        // per-monster cache keeps that to one read per monster every CacheMs.
        private const long CacheMs = 100;
        private const int CleanupAt = 512;
        private const long StaleMs = 3000;

        private static readonly Dictionary<long, (long time, bool primed, bool cull)> _cache = new();
        private static readonly object _lock = new();

        public static bool IsPrimed(Entity monster) => Get(monster).primed;

        // True while the monster shows the Killing Palm cull icon. Like the stun icon it only exists
        // while the relevant gem is equipped.
        public static bool IsMarkedForCull(Entity monster) => Get(monster).cull;

        private static (bool primed, bool cull) Get(Entity monster)
        {
            if (monster == null) return (false, false);

            long addr;
            try { addr = monster.Address; }
            catch { return (false, false); }
            if (addr == 0) return (false, false);

            long now = Environment.TickCount64;
            lock (_lock)
            {
                if (_cache.TryGetValue(addr, out var hit) && now - hit.time < CacheMs)
                    return (hit.primed, hit.cull);
            }

            var flags = Read(monster);

            lock (_lock)
            {
                _cache[addr] = (now, flags.primed, flags.cull);
                if (_cache.Count > CleanupAt) Sweep(now);
            }
            return flags;
        }

        // Drops every cached verdict. Call on area change: entity addresses are reused.
        public static void Clear()
        {
            lock (_lock) _cache.Clear();
        }

        private static (bool primed, bool cull) Read(Entity monster)
        {
            bool primed = false, cull = false;
            try
            {
                if (!monster.TryGetComponent<Animated>(out var animated) || animated == null) return (false, false);

                var baseObject = animated.BaseAnimatedObjectEntity;
                if (baseObject == null) return (false, false);

                if (!baseObject.TryGetComponent<AttachedAnimatedObject>(out var attached) || attached == null) return (false, false);

                var attachments = attached.Attachments;
                if (attachments == null) return (false, false);

                foreach (var attachment in attachments)
                {
                    string path;
                    try { path = attachment?.Entity?.Path; }
                    catch { continue; }
                    if (path == null) continue;

                    if (path.EndsWith(IndicatorPathSuffix, StringComparison.OrdinalIgnoreCase)) primed = true;
                    else if (path.EndsWith(CullIndicatorPathSuffix, StringComparison.OrdinalIgnoreCase)) cull = true;
                }
            }
            catch { }
            return (primed, cull);
        }

        // Called with the lock held.
        private static void Sweep(long now)
        {
            List<long> stale = null;
            foreach (var kv in _cache)
            {
                if (now - kv.Value.time > StaleMs) (stale ??= new List<long>()).Add(kv.Key);
            }
            if (stale == null) return;
            foreach (var k in stale) _cache.Remove(k);
        }
    }
}
