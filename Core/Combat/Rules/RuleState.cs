using ExileCore2.PoEMemory.Components;
using ExileCore2.PoEMemory.MemoryObjects;
using ExileCore2.Shared.Enums;
using CombatAgent.Core.Combat.Context;
using System.Linq;
using System.Numerics;
using System;

namespace CombatAgent.Core.Combat.Rules
{
    // Expression API surface for SkillRule conditions.
    // Members are accessed as unqualified identifiers in Dynamic LINQ expressions.
    //
    // Example conditions:
    //   "PowerCharges >= 3"
    //   "HasBuff(\"wyvern_devour_empowered\")"
    //   "ConeMonsters(40, 100) >= 5"
    //   "AnyNearbyShocked(10) && TargetIsElite"
    //   "Always"
    public class RuleState
    {
        private readonly CombatContext _ctx;
        private Entity _targetOverride; // used during bonus weight calculation

        public RuleState(CombatContext context, Entity targetOverride = null)
        {
            _ctx = context;
            _targetOverride = targetOverride;
        }

        // Lets one instance be reused across every candidate in the targeting weight pass
        // instead of allocating a RuleState per entity per tick. Internal so that it is
        // not visible to Dynamic LINQ, which only binds public members.
        internal void SetTargetOverride(Entity entity) => _targetOverride = entity;

        private Entity Target => _targetOverride ?? _ctx.LogicalTarget;

        // ---- Player state ----

        public int PowerCharges => _ctx.PowerCharges;
        public float HPPercent => _ctx.HPPercent;
        public float ESPercent => _ctx.ESPercent;

        public bool HasBuff(string name) => _ctx.PlayerBuffs != null && _ctx.PlayerBuffs.Contains(name);

        // Returns the charge count of a player buff (e.g. BuffCharges("bone_storm_projectile_count")).
        // Returns 0 if the buff is absent.
        public int BuffCharges(string buffName)
        {
            var player = _ctx.Player;
            if (player == null) return 0;
            try
            {
                if (!player.TryGetComponent<Buffs>(out var buffs) || buffs.BuffsList == null) return 0;
                var buff = buffs.BuffsList.FirstOrDefault(b => b?.Name == buffName);
                return buff?.BuffCharges ?? 0;
            }
            catch { return 0; }
        }

        // Returns the FlaskSlot field of a player buff. Some stacking buffs store their
        // stack count here rather than in BuffCharges (e.g. Whirling Slash's
        // "spear_sandstorm_allies", which peaks at 6). Returns 0 if the buff is absent.
        public int BuffFlaskSlot(string buffName)
        {
            var player = _ctx.Player;
            if (player == null) return 0;
            try
            {
                if (!player.TryGetComponent<Buffs>(out var buffs) || buffs.BuffsList == null) return 0;
                var buff = buffs.BuffsList.FirstOrDefault(b => b?.Name == buffName);
                return buff?.FlaskSlot ?? 0;
            }
            catch { return 0; }
        }

        // ---- Target state ----

        public bool TargetIsRare   => Target?.Rarity == MonsterRarity.Rare;
        public bool TargetIsUnique => Target?.Rarity == MonsterRarity.Unique;
        public bool TargetIsElite  => TargetIsRare || TargetIsUnique;
        public bool TargetIsNormal => !TargetIsElite;

        // TargetIsNormal covers White and Magic together; these split it so a rule can apply a
        // per-rarity HP threshold (e.g. cast Contagion on a dying Magic but not a dying Rare).
        public bool TargetIsWhite => Target?.Rarity == MonsterRarity.White;
        public bool TargetIsMagic => Target?.Rarity == MonsterRarity.Magic;

        // Grid distance from the player to the current target. Returns a large value rather
        // than 0 when there is no target, so "TargetDistance <= 25" cannot fire on nothing.
        public double TargetDistance
        {
            get
            {
                var player = _ctx.Player;
                var t = Target;
                if (player == null || t == null) return float.MaxValue;
                try { return Vector2.Distance(player.GridPos, t.GridPos); }
                catch { return float.MaxValue; }
            }
        }

        public float TargetHPPercent
        {
            get
            {
                var t = Target;
                if (t == null) return 1f;
                try
                {
                    if (!t.TryGetComponent<Life>(out var life)) return 1f;
                    if (life.MaxHP <= 0) return 1f;
                    return (float)life.CurHP / life.MaxHP;
                }
                catch { return 1f; }
            }
        }

        public bool TargetHasBuff(string name)
        {
            var t = Target;
            if (t == null) return false;
            try
            {
                if (!t.TryGetComponent<Buffs>(out var buffs) || buffs.BuffsList == null) return false;
                return buffs.BuffsList.Any(b => b?.Name == name);
            }
            catch { return false; }
        }

        // Returns the charge count of a buff on the current target.
        // Use in conditions like: TargetBuffCharges("bone_storm_projectile_count") > 5
        public int TargetBuffCharges(string name)
        {
            var t = Target;
            if (t == null) return 0;
            try
            {
                if (!t.TryGetComponent<Buffs>(out var buffs) || buffs.BuffsList == null) return 0;
                var buff = buffs.BuffsList.FirstOrDefault(b => b?.Name == name);
                return buff?.BuffCharges ?? 0;
            }
            catch { return 0; }
        }

        // Returns how many times a buff appears in the target's buff list.
        // Use for buffs that stack as separate entries rather than charges.
        // Use in conditions like: TargetBuffCount("ignite") > 5
        public int TargetBuffCount(string name)
        {
            var t = Target;
            if (t == null) return 0;
            try
            {
                if (!t.TryGetComponent<Buffs>(out var buffs) || buffs.BuffsList == null) return 0;
                return buffs.BuffsList.Count(b => b?.Name == name);
            }
            catch { return 0; }
        }

        public bool TargetIsCullable => Target != null && IsCullableEntity(Target);

        // ---- Spatial queries (use double params so integer literals work without suffix) ----

        public int ConeMonsters(double halfAngleDeg, double range)
        {
            var player = _ctx.Player;
            var target = Target;
            if (player == null || target == null) return 0;

            try
            {
                var dir = target.GridPos - player.GridPos;
                if (dir == Vector2.Zero) return 0;
                dir = Vector2.Normalize(dir);

                float cosHalf = MathF.Cos((float)halfAngleDeg * MathF.PI / 180f);
                float cosHalfSq = cosHalf * cosHalf;
                float rangeSqf = (float)(range * range);

                int count = 0;
                foreach (var e in _ctx.NearbyAlive)
                {
                    var toMon = e.GridPos - player.GridPos;
                    float distSq = toMon.LengthSquared();
                    if (distSq == 0f || distSq > rangeSqf) continue;
                    float dot = Vector2.Dot(dir, toMon);
                    if (dot > 0f && dot * dot >= cosHalfSq * distSq) count++;
                }
                return count;
            }
            catch { return 0; }
        }

        public int NearbyMonsters(double range)
        {
            var player = _ctx.Player;
            if (player == null) return 0;
            float rangeSqf = (float)(range * range);
            return _ctx.NearbyAlive.Count(e =>
                Vector2.DistanceSquared(player.GridPos, e.GridPos) <= rangeSqf);
        }

        public bool NearbyCorpse(double range)
        {
            var player = _ctx.Player;
            if (player == null) return false;
            float rangeSqf = (float)(range * range);
            return _ctx.NearbyDead.Any(e =>
                Vector2.DistanceSquared(player.GridPos, e.GridPos) <= rangeSqf);
        }

        public bool AnyNearbyShocked(double range)
        {
            var player = _ctx.Player;
            if (player == null) return false;
            float rangeSqf = (float)(range * range);
            return _ctx.NearbyAlive.Any(e =>
                Vector2.DistanceSquared(player.GridPos, e.GridPos) <= rangeSqf &&
                HasShockedBuff(e));
        }

        public bool HasCullableElite(double range)
        {
            var player = _ctx.Player;
            if (player == null) return false;
            float rangeSqf = (float)(range * range);
            return _ctx.NearbyAlive.Any(e =>
                (e.Rarity == MonsterRarity.Rare || e.Rarity == MonsterRarity.Unique) &&
                Vector2.DistanceSquared(player.GridPos, e.GridPos) <= rangeSqf &&
                IsCullableEntity(e));
        }

        // True if any alive monster within range is mid-cast (ActionFlags.UsingAbility).
        // Use to time a Parry / block window against an incoming telegraphed attack.
        public bool AnyNearbyUsingAbility(double range)
        {
            var player = _ctx.Player;
            if (player == null) return false;
            float rangeSqf = (float)(range * range);
            return _ctx.NearbyAlive.Any(e =>
                Vector2.DistanceSquared(player.GridPos, e.GridPos) <= rangeSqf &&
                IsUsingAbility(e));
        }

        // True if a server ground effect (degen puddle) is within range of the player.
        public bool NearbyGroundEffect(double range)
        {
            var player = _ctx.Player;
            if (player == null || _ctx.GroundEffects == null) return false;
            float rangeSqf = (float)(range * range);
            return _ctx.GroundEffects.Any(e =>
                Vector2.DistanceSquared(player.GridPos, e.GridPos) <= rangeSqf);
        }

        public bool AnyNearbyHasBuff(string buffName, double range)
        {
            var player = _ctx.Player;
            if (player == null) return false;
            float rangeSqf = (float)(range * range);
            return _ctx.NearbyAlive.Any(e =>
                Vector2.DistanceSquared(player.GridPos, e.GridPos) <= rangeSqf &&
                HasEntityBuff(e, buffName));
        }

        // Returns true if any nearby monster has hasBuff AND does NOT have missingBuff.
        // Use case: spread Contagion to a monster that already carries Essence Drain.
        public bool AnyNearbyHasBuffWithout(string hasBuff, string missingBuff, double range)
        {
            var player = _ctx.Player;
            if (player == null) return false;
            float rangeSqf = (float)(range * range);
            return _ctx.NearbyAlive.Any(e =>
                Vector2.DistanceSquared(player.GridPos, e.GridPos) <= rangeSqf &&
                HasEntityBuff(e, hasBuff) &&
                !HasEntityBuff(e, missingBuff));
        }

        // ---- Target-relative spatial queries ----
        //
        // Everything above measures from the player. These measure from the current target,
        // which is what "is this target standing in a pack?" actually asks. All of them
        // exclude the target itself from the count/scan, so `MonstersNearTarget(40) >= 5`
        // means five monsters *besides* the one being aimed at.
        //
        // Backed by the CombatContext scan, so a monster further from the player than
        // CombatContextBuilder.SCAN_RANGE is not visible here however close it is to the target.

        public int MonstersNearTarget(double range)
        {
            var t = Target;
            if (t == null) return 0;
            float rangeSqf = (float)(range * range);
            long targetAddr = t.Address;

            int count = 0;
            foreach (var e in _ctx.NearbyAlive)
            {
                if (e.Address == targetAddr) continue;
                if (Vector2.DistanceSquared(t.GridPos, e.GridPos) <= rangeSqf) count++;
            }
            return count;
        }

        public bool AnyNearTargetHasBuff(string buffName, double range)
        {
            var t = Target;
            if (t == null) return false;
            float rangeSqf = (float)(range * range);
            long targetAddr = t.Address;
            return _ctx.NearbyAlive.Any(e =>
                e.Address != targetAddr &&
                Vector2.DistanceSquared(t.GridPos, e.GridPos) <= rangeSqf &&
                HasEntityBuff(e, buffName));
        }

        // Target-relative counterpart to AnyNearbyHasBuffWithout: a monster near the target
        // that carries hasBuff but not missingBuff (e.g. one to spread Contagion onto).
        public bool AnyNearTargetHasBuffWithout(string hasBuff, string missingBuff, double range)
        {
            var t = Target;
            if (t == null) return false;
            float rangeSqf = (float)(range * range);
            long targetAddr = t.Address;
            return _ctx.NearbyAlive.Any(e =>
                e.Address != targetAddr &&
                Vector2.DistanceSquared(t.GridPos, e.GridPos) <= rangeSqf &&
                HasEntityBuff(e, hasBuff) &&
                !HasEntityBuff(e, missingBuff));
        }

        // True if one monster near the target carries both buffs at once. Use to detect that
        // a two-debuff combo (e.g. Essence Drain + Contagion) is already running on the pack.
        public bool AnyNearTargetHasBothBuffs(string buffA, string buffB, double range)
        {
            var t = Target;
            if (t == null) return false;
            float rangeSqf = (float)(range * range);
            long targetAddr = t.Address;
            return _ctx.NearbyAlive.Any(e =>
                e.Address != targetAddr &&
                Vector2.DistanceSquared(t.GridPos, e.GridPos) <= rangeSqf &&
                HasEntityBuff(e, buffA) &&
                HasEntityBuff(e, buffB));
        }

        // ---- Non-monster entity queries ----
        //
        // Counts nearby non-monster entities whose metadata path contains pathSubstring —
        // deployed objects, spell effects, walls. Use a distinctive fragment, not the full
        // path, e.g. NearbyObjectCount("TornadoShotTornado", 20).

        public int NearbyObjectCount(string pathSubstring, double range)
        {
            var player = _ctx.Player;
            if (player == null) return 0;
            return CountObjects(pathSubstring, player.GridPos, range);
        }

        public int ObjectCountNearTarget(string pathSubstring, double range)
        {
            var t = Target;
            if (t == null) return 0;
            return CountObjects(pathSubstring, t.GridPos, range);
        }

        private int CountObjects(string pathSubstring, Vector2 origin, double range)
        {
            var objects = _ctx.NearbyObjects;
            var paths = _ctx.NearbyObjectPaths;
            if (objects == null || paths == null || string.IsNullOrEmpty(pathSubstring)) return 0;

            float rangeSqf = (float)(range * range);
            int count = 0;

            // Index-parallel lists — paths[i] is the cached Entity.Path of objects[i].
            int n = Math.Min(objects.Count, paths.Count);
            for (int i = 0; i < n; i++)
            {
                if (!paths[i].Contains(pathSubstring, StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    if (Vector2.DistanceSquared(origin, objects[i].GridPos) <= rangeSqf) count++;
                }
                catch { }
            }
            return count;
        }

        // ---- Minion state ----

        // Returns true if any nearby minion whose path contains minionPath
        // has a skill named skillName that is not on cooldown.
        // Example: MinionSkillReady("SkeletonArcherPlayerSummoned", "GasShotSkeletonSniperMinion")
        public bool MinionSkillReady(string minionPath, string skillName)
        {
            // Pass 1 — NearbyAlive snapshot (reliable managed references, no DeployedObject.Entity null risk).
            foreach (var entity in _ctx.NearbyAlive)
            {
                if (MinionHasSkillReady(entity, minionPath, skillName))
                    return true;
            }

            // Pass 2 — Actor.DeployedObjects fallback (covers minions outside scan radius).
            var player = _ctx.Player;
            if (player == null) return false;
            try
            {
                if (!player.TryGetComponent<Actor>(out var playerActor)) return false;
                var deployed = playerActor.DeployedObjects;
                if (deployed == null) return false;
                foreach (var obj in deployed)
                {
                    Entity entity;
                    try { entity = obj?.Entity; } catch { continue; }
                    if (MinionHasSkillReady(entity, minionPath, skillName))
                        return true;
                }
            }
            catch { }
            return false;
        }

        private static bool MinionHasSkillReady(Entity entity, string minionPath, string skillName)
        {
            try
            {
                if (entity == null || !entity.IsValid || !entity.IsAlive) return false;
                var path = entity.Path ?? "";
                if (!path.Contains(minionPath, StringComparison.OrdinalIgnoreCase)) return false;
                if (!entity.TryGetComponent<Actor>(out var actor)) return false;
                var skills = actor.ActorSkills;
                if (skills == null) return false;
                foreach (var skill in skills)
                {
                    if (skill == null) continue;
                    if (!string.Equals(skill.Name, skillName, StringComparison.OrdinalIgnoreCase)) continue;
                    return !skill.IsOnCooldown;
                }
            }
            catch { }
            return false;
        }

        // ---- Cast history ----

        // Returns true if skillName was cast on the current target within cooldownMs milliseconds.
        // Use this to prevent re-casting a projectile skill before it lands on the target.
        public bool RecentlyCastOn(string skillName, double cooldownMs) =>
            _ctx.CastTracker?.WasRecentlyCast(Target, skillName, cooldownMs) ?? false;

        // Returns true if skillName was cast at any target within cooldownMs.
        // Target-independent counterpart to RecentlyCastOn — use for rotation-wide
        // throttles that must survive a target switch.
        public bool RecentlyCast(string skillName, double cooldownMs) =>
            _ctx.CastTracker?.WasRecentlyCastAnywhere(skillName, cooldownMs) ?? false;

        // True if skillName was the single most recent cast, at any target. Two rules that each
        // require the other's skill to have been the last cast alternate strictly, which is how
        // a profile expresses an A/B rotation. If one of the pair is on cooldown, give it a
        // second unconditional rule at a lower priority so the other still fires.
        public bool LastCast(string skillName) =>
            string.Equals(_ctx.CastTracker?.LastSkill, skillName, StringComparison.Ordinal);

        // ---- Skill state ----

        // True if the skill is bound on the skill bar at all, whether or not it can be used
        // right now. Use to gate a setup skill on its payoff skill being slotted.
        public bool SkillEquipped(string name) =>
            _ctx.Skills?.Any(s => s.Name == name) ?? false;

        public bool SkillCanUse(string name)
        {
            var skill = _ctx.Skills?.FirstOrDefault(s => s.Name == name);
            return skill?.CanUse ?? false;
        }

        // Current stage of a staged skill: channel progress (Snipe runs 0..20), reload step
        // (crossbow ammo skills sit at 3 when a reload is due), or deployed-object count for
        // skills that encode it there (Orb of Storms is stage - 2).
        // Returns 0 when the skill is not on the bar, so a missing skill never wedges a rule.
        public int SkillStage(string name)
        {
            try { return _ctx.Skills?.FirstOrDefault(s => s.Name == name)?.Skill?.SkillUseStage ?? 0; }
            catch { return 0; }
        }

        // Remaining charges of a cooldown-with-uses skill (grenades). Returns 0 when the skill
        // is absent, which makes cross-skill comparisons treat an unslotted skill as depleted.
        public int SkillUses(string name)
        {
            try { return _ctx.Skills?.FirstOrDefault(s => s.Name == name)?.Skill?.RemainingUses ?? 0; }
            catch { return 0; }
        }

        // ---- Constants ----

        public bool Always => true;

        // ---- Static helpers ----

        private static bool HasEntityBuff(Entity e, string buffName)
        {
            try
            {
                if (!e.TryGetComponent<Buffs>(out var buffs) || buffs.BuffsList == null) return false;
                return buffs.BuffsList.Any(b => b?.Name == buffName);
            }
            catch { return false; }
        }

        private static bool HasShockedBuff(Entity e) => HasEntityBuff(e, "shocked");

        private static bool IsUsingAbility(Entity e)
        {
            try
            {
                if (!e.TryGetComponent<Actor>(out var actor)) return false;
                return actor.Action.HasFlag(ActionFlags.UsingAbility);
            }
            catch { return false; }
        }

        private static bool IsCullableEntity(Entity e)
        {
            try
            {
                if (!e.TryGetComponent<Life>(out var life)) return false;
                if (life.MaxHP <= 0 || life.CurHP <= 0) return false;
                float hp = (float)life.CurHP / life.MaxHP;
                return e.Rarity switch
                {
                    MonsterRarity.Unique => hp <= 0.05f,
                    MonsterRarity.Rare   => hp <= 0.10f,
                    MonsterRarity.Magic  => hp <= 0.20f,
                    MonsterRarity.White  => hp <= 0.30f,
                    _                   => false,
                };
            }
            catch { return false; }
        }
    }
}
