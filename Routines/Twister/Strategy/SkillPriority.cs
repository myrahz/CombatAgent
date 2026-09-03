using ExileCore2;
using ExileCore2.PoEMemory.Components;
using ExileCore2.PoEMemory.MemoryObjects;
using ExileCore2.Shared.Enums;
using CombatAgent.Core.Combat.Skills;
using CombatAgent.Features.Targeting.EntityInformation;
using System;
using System.Collections.Generic;
using System.Linq;

namespace CombatAgent.Routines.Twisters.Strategy
{
    public class SkillPriority
    {
        private readonly GameController _gameController;

        private readonly HashSet<string> _trackedSkills = new()
        {
            "FreezingMarkPlayer",
            "WhirlingSlashPlayer",
            "BarragePlayer",
            "IceTippedArrowsPlayer",
            "TwisterPlayer",
            "FangsOfFrostPlayer",
            "FrostBombPlayer",
            "ParryPlayer",
            "WarBannerPlayer",
        };

        private const float NEARBY_MONSTER_RADIUS  = 30.0f;
        private const float NEARBY_GROUND_EFFECT = 20.0f;
        private const long  FREEZING_MARK_COOLDOWN_MS = 2000;

        private long _lastFreezingMarkTime = 0;
        private long CurrentTime => Environment.TickCount64;

        public SkillPriority(GameController gameController)
        {
            _gameController = gameController;
        }

        // ============================================================
        // ENTRY POINT
        // ============================================================
        public ActiveSkill GetNextSkill(
            EntityInfo target,
            IReadOnlyCollection<ActiveSkill> availableSkills,
            SkillMonitor skillMonitor)
        {
            var skills = availableSkills.Where(s => _trackedSkills.Contains(s.Name)).ToList();
            if (!skills.Any() || target == null)
                return null;

            if (target.Rarity is MonsterRarity.Unique or MonsterRarity.Rare)
                return DetermineEliteMonsterSkill(target, skills, skillMonitor);

            return DetermineNormalMonsterSkill(target, skills, skillMonitor);
        }

        // ============================================================
        // NORMAL MONSTERS
        // ============================================================
        private ActiveSkill DetermineNormalMonsterSkill(
            EntityInfo target,
            List<ActiveSkill> availableSkills,
            SkillMonitor skillMonitor)
        {
            var fangsOfFrost  = FindSkill(availableSkills, "FangsOfFrostPlayer");
            var freezingMark  = FindSkill(availableSkills, "FreezingMarkPlayer");
            var whirlingSlash = FindSkill(availableSkills, "WhirlingSlashPlayer");
            var barrage       = FindSkill(availableSkills, "BarragePlayer");
            var itArrows      = FindSkill(availableSkills, "IceTippedArrowsPlayer");
            var twister       = FindSkill(availableSkills, "TwisterPlayer");
            var parry         = FindSkill(availableSkills, "ParryPlayer");

            bool maxWhirling = HasMaxWhirlingSlash();


            if (fangsOfFrost != null &&  parry != null && skillMonitor.CanUseSkill(parry)
               && AnyNearbyMonsterIsUsingAbility(target.Entity)
               && !HasNearbyGroundEffect(target.Entity) && !AnyNearbyMonsterHasParried(target.Entity)
               )
                        return parry;

            if (fangsOfFrost != null && skillMonitor.CanUseSkill(fangsOfFrost)
                && AnyNearbyMonsterHasParried(target.Entity))
                return fangsOfFrost;
            // 1) FREEZING MARK – same logic as example: pack > 2, no nearby mark, cooldown respected
            bool canCastFreezingMark = (CurrentTime - _lastFreezingMarkTime) >= FREEZING_MARK_COOLDOWN_MS;
            if (freezingMark != null && skillMonitor.CanUseSkill(freezingMark)
                && CountNearbyMonsters(target.Entity) > 2
                && !AnyNearbyMonsterHasFreezingMark(target.Entity)
                && canCastFreezingMark)
            {
                _lastFreezingMarkTime = CurrentTime;
                return freezingMark;
            }

            // 2) WHIRLING SLASH – if we haven't reached max stacks
            if (!maxWhirling && whirlingSlash != null && skillMonitor.CanUseSkill(whirlingSlash))
                return whirlingSlash;

            // 3) BARRAGE – if pack > 5, at max whirling stacks, and buff not already active
            if (maxWhirling && barrage != null && skillMonitor.CanUseSkill(barrage)
                && !HasBarrageBuff() && CountNearbyMonsters(target.Entity) > 5)
                return barrage;

            // 4) ICE TIPPED ARROWS – at max whirling stacks, buff not already active
            if (maxWhirling && itArrows != null && skillMonitor.CanUseSkill(itArrows)
                && !HasITBuff())
                return itArrows;

            // 5) TWISTER – at max whirling stacks
            if (maxWhirling && twister != null && skillMonitor.CanUseSkill(twister))
                return twister;

            return null;
        }

        // ============================================================
        // ELITE MONSTERS
        // ============================================================
        private ActiveSkill DetermineEliteMonsterSkill(
            EntityInfo target,
            List<ActiveSkill> availableSkills,
            SkillMonitor skillMonitor)
        {
            var fangsOfFrost  = FindSkill(availableSkills, "FangsOfFrostPlayer");
            var freezingMark  = FindSkill(availableSkills, "FreezingMarkPlayer");
            var whirlingSlash = FindSkill(availableSkills, "WhirlingSlashPlayer");
            var barrage       = FindSkill(availableSkills, "BarragePlayer");
            var itArrows      = FindSkill(availableSkills, "IceTippedArrowsPlayer");
            var twister       = FindSkill(availableSkills, "TwisterPlayer");
            var parry         = FindSkill(availableSkills, "ParryPlayer");
            var frostBomb     = FindSkill(availableSkills, "FrostBombPlayer");
            var warbanner     = FindSkill(availableSkills, "WarBannerPlayer");

            bool maxWhirling = HasMaxWhirlingSlash();


            var XBowShot = FindSkill(availableSkills, "MeleeCrossbowPlayer");
            if (XBowShot != null && skillMonitor.CanUseSkill(XBowShot) && _gameController.Player.GetComponent<Player>().Level < 3)
                return XBowShot;

            if (frostBomb != null && skillMonitor.CanUseSkill(frostBomb))
                return frostBomb;

            //if (warbanner != null && skillMonitor.CanUseSkill(warbanner))
            //    return warbanner;


            // 0) parry if no chilled ground, or parry debuff on target and target . animation = :


            //if (fangsOfFrost != null &&  parry != null && skillMonitor.CanUseSkill(parry)
            //    && AnyNearbyMonsterIsUsingAbility(target.Entity)
            //    && !HasNearbyGroundEffect(target.Entity) && !AnyNearbyMonsterHasParried(target.Entity)
            //    )
            //    return parry;
            // 1) FANGS OF FROST – if any nearby monster has the "parried" buff
            if (fangsOfFrost != null && skillMonitor.CanUseSkill(fangsOfFrost)
                && AnyNearbyMonsterHasParried(target.Entity))
                return fangsOfFrost;

            // 2) FREEZING MARK – if target doesn't have the mark, cooldown respected
            bool canCastFreezingMark = (CurrentTime - _lastFreezingMarkTime) >= FREEZING_MARK_COOLDOWN_MS;
            if (freezingMark != null && skillMonitor.CanUseSkill(freezingMark)
                && !HasFreezingMark(target.Entity)
                && canCastFreezingMark)
            {
                _lastFreezingMarkTime = CurrentTime;
                return freezingMark;
            }

            // 3) WHIRLING SLASH – if we haven't reached max stacks
            if (!maxWhirling && whirlingSlash != null && skillMonitor.CanUseSkill(whirlingSlash))
                return whirlingSlash;

            // 4) BARRAGE – at max whirling stacks, buff not already active
            if (maxWhirling && barrage != null && skillMonitor.CanUseSkill(barrage)
                && !HasBarrageBuff())
                return barrage;

            // 5) ICE TIPPED ARROWS – at max whirling stacks, buff not already active
            if (maxWhirling && itArrows != null && skillMonitor.CanUseSkill(itArrows)
                && !HasITBuff())
                return itArrows;

            // 6) TWISTER – at max whirling stacks
            if (maxWhirling && twister != null && skillMonitor.CanUseSkill(twister))
                return twister;

            return null;
        }

        // ============================================================
        // HELPER METHODS
        // ============================================================

        private ActiveSkill FindSkill(List<ActiveSkill> skills, string skillName)
            => skills.FirstOrDefault(x => x.Name == skillName);

        // Max whirling slash stacks: checks FlaskSlot == 6 on the buff
        private bool HasMaxWhirlingSlash()
        {
            var player = _gameController.Player;
            try
            {
                if (!player.TryGetComponent<Buffs>(out var buffs))
                    return false;
                return buffs.BuffsList?
                    .FirstOrDefault(buff => buff.Name == "spear_sandstorm_allies")
                    ?.FlaskSlot >=6;
            }
            catch { return false; }
        }

        private bool HasBarrageBuff()
        {
            try
            {
                var player = _gameController.Player;
                if (!player.TryGetComponent<Buffs>(out var buffs) || buffs.BuffsList == null)
                    return false;
                return buffs.BuffsList.Any(b => b.Name == "empower_barrage_visual");
            }
            catch { return false; }
        }

        private bool HasITBuff()
        {
            try
            {
                var player = _gameController.Player;
                if (!player.TryGetComponent<Buffs>(out var buffs) || buffs.BuffsList == null)
                    return false;
                return buffs.BuffsList.Any(b => b.Name == "shearing_bolts");
            }
            catch { return false; }
        }

        private bool HasFreezingMark(Entity target)
        {
            try
            {
                if (!target.TryGetComponent<Buffs>(out var buffs) || buffs.BuffsList == null)
                    return false;
                return buffs.BuffsList.Any(b => b.Name == "freezing_mark");
            }
            catch { return false; }
        }

        // Checks target itself AND all nearby monsters for the freezing mark debuff
        private bool AnyNearbyMonsterHasFreezingMark(Entity target)
        {
            try
            {
                if (HasFreezingMark(target))
                    return true;

                return _gameController.Entities
                    .Where(x =>
                        x != target &&
                        (x?.Type == EntityType.Monster) &&
                        (x?.IsAlive ?? false) &&
                        (x?.IsTargetable ?? false) &&
                        x.Distance(target) <= NEARBY_MONSTER_RADIUS*3)
                    .Any(m =>
                    {
                        if (!m.TryGetComponent<Buffs>(out var b) || b.BuffsList == null) return false;
                        return b.BuffsList.Any(buff => buff.Name == "freezing_mark");
                    });
            }
            catch { return false; }
        }

        // True if any monster near the target has the "parried" buff
        private bool AnyNearbyMonsterHasParried(Entity target)
        {
            try
            {
                return _gameController.Entities
                    .Where(x =>
                        (x?.Type == EntityType.Monster) &&
                        (x?.IsAlive ?? false) &&
                        (x?.IsTargetable ?? false) &&
                        x.Distance(target) <= NEARBY_MONSTER_RADIUS)
                    .Any(m =>
                    {
                        if (!m.TryGetComponent<Buffs>(out var b) || b.BuffsList == null) return false;
                        return b.BuffsList.Any(buff => buff.Name == "parried");
                    });
            }
            catch { return false; }
        }

        private bool AnyNearbyMonsterIsUsingAbility(Entity target)
        {
            try
            {
                return _gameController.Entities
                    .Where(x =>
                        (x?.Type == EntityType.Monster) &&
                        (x?.IsAlive ?? false) &&
                        (x?.IsTargetable ?? false) &&
                        x.Distance(target) <= NEARBY_MONSTER_RADIUS)
                    .Any(m =>
                    {
                        if (!m.TryGetComponent<Actor>(out var b)) return false;
                        return b.Action.HasFlag(ActionFlags.UsingAbility);
                    });
            }
            catch { return false; }
        }

        private int CountNearbyMonsters(Entity target)
        {
            try
            {
                return _gameController.Entities
                    .Where(x =>
                        (x?.Type == EntityType.Monster) &&
                        (x?.IsAlive ?? false) &&
                        (x?.IsTargetable ?? false))
                    .Count(x => x.Distance(target) <= NEARBY_MONSTER_RADIUS) - 1;
            }
            catch { return 0; }
        }

        private bool HasNearbyGroundEffect(Entity target)
        {
            try
            {
                return _gameController.Entities
                    .Where(x => x?.Path?.Contains("Metadata/Effects/Spells/ground_effects/VisibleServerGroundEffect") ?? false)
                    .Any(x => x.Distance(target) <= NEARBY_GROUND_EFFECT);
            }
            catch { return false; }
        }
    }
}
