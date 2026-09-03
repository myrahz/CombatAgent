using ExileCore2;
using ExileCore2.PoEMemory.Components;
using ExileCore2.PoEMemory.MemoryObjects;
using ExileCore2.Shared.Enums;
using CombatAgent.Core.Combat.Skills;
using CombatAgent.Features.Targeting.EntityInformation;
using System;
using System.Collections.Generic;
using System.Linq;

namespace CombatAgent.Routines.ImprovedIceShot.Strategy
{
    public class SkillPriority
    {
        private readonly GameController _gameController;

        private readonly HashSet<string> _trackedSkills = new()
        {
            "FreezingMarkPlayer",
            "IceTippedArrowsPlayer",
            "BarragePlayer",
            "IceShotPlayer",
            "FrostBombPlayer",
            "FreezingSalvoPlayer",
            "EscapeShotPlayer",
            "SnipePlayer",
            "TornadoShotPlayer",
        };

        private const float NEARBY_MONSTER_RADIUS = 80.0f;
        private const float CLOSE_RANGE           = 25.0f; // range to consider target "close" for EscapeShot
        private const int   FREEZING_SALVO_THRESHOLD = 10;
        private const int   SNIPE_MAX_STAGE          = 20;





        private const long  ESCAPE_SHOT_WINDOW_MS    = 1000; // 1 second

        private long _lastEscapeShotTime   = 0;
        private long _lastFreezingMarkTime  = 0;
        private const long FREEZING_MARK_COOLDOWN_MS = 1000; // 3 seconds — enough for the debuff to land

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

            // If the player is currently mid-Snipe animation against an elite,
            // keep pressing it until stage 20 — prevents other skills interrupting.
            // Rarity guard ensures we never continue Snipe on a normal/magic monster.
            var snipeCheck = FindSkill(skills, "SnipePlayer");
            //if (snipeCheck != null && target.Rarity is MonsterRarity.Unique or MonsterRarity.Rare)
            //{
            //    int currentStage = snipeCheck.Skill?.SkillUseStage ?? 0;
            //    if (currentStage > 2 && currentStage < SNIPE_MAX_STAGE && skillMonitor.CanUseSkill(snipeCheck))
            //        return snipeCheck;
            //}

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
            var freezingMark = FindSkill(availableSkills, "FreezingMarkPlayer");
            var itArrows     = FindSkill(availableSkills, "IceTippedArrowsPlayer");
            var barrage      = FindSkill(availableSkills, "BarragePlayer");
            var iceShot      = FindSkill(availableSkills, "IceShotPlayer");

            // 1) FREEZING MARK – if pack ≥ 2, we don't have the damage buff,
            //    no nearby monster (including target) already has the mark,
            //    and we haven't cast it within the last 3 seconds (debuff propagation delay)
            bool canCastFreezingMark = (CurrentTime - _lastFreezingMarkTime) >= FREEZING_MARK_COOLDOWN_MS;

            if (freezingMark != null && skillMonitor.CanUseSkill(freezingMark)
                && CountNearbyMonsters(target.Entity) > 2
                && !HasFreezingMarkDamageBuff()
                && !AnyNearbyMonsterHasFreezingMark(target.Entity)
                //&& canCastFreezingMark
				
				)
            {
                _lastFreezingMarkTime = CurrentTime;
                return freezingMark;
            }


            //// 2) ICE TIPPED ARROWS – on cooldown
            //if (itArrows != null && skillMonitor.CanUseSkill(itArrows) && !HasITBuff())
            //    return itArrows;

            // 3) BARRAGE – on cooldown
            if (barrage != null && skillMonitor.CanUseSkill(barrage) && !HasBarrageBuff() && CountNearbyMonsters(target.Entity) > 6)
                return barrage;

            // 4) ICE SHOT – main filler
            if (iceShot != null && skillMonitor.CanUseSkill(iceShot))
                return iceShot;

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
            var freezingMark  = FindSkill(availableSkills, "FreezingMarkPlayer");
            var frostBomb     = FindSkill(availableSkills, "FrostBombPlayer");
            var itArrows      = FindSkill(availableSkills, "IceTippedArrowsPlayer");
            var barrage       = FindSkill(availableSkills, "BarragePlayer");
            var escapeShot    = FindSkill(availableSkills, "EscapeShotPlayer");
            var freezingSalvo = FindSkill(availableSkills, "FreezingSalvoPlayer");
            var snipe         = FindSkill(availableSkills, "SnipePlayer");
            var iceShot       = FindSkill(availableSkills, "IceShotPlayer");
            var tornadoShot   = FindSkill(availableSkills, "TornadoShotPlayer");

            int stage = snipe.Skill?.SkillUseStage ?? 0;
            if (stage >= SNIPE_MAX_STAGE)
                return null;

            // 0) TARGET IS FROZEN AND THERE ARE NO NEARBY MONSTERS
            if (snipe != null && skillMonitor.CanUseSkill(snipe) && CountNearbyMonsters(target.Entity) < 2
                && IsFrozen(target.Entity)

                )
                return snipe;

            // 1) FREEZING MARK – if target doesn't have the mark debuff
            if (freezingMark != null && skillMonitor.CanUseSkill(freezingMark)
                && !HasFreezingMark(target.Entity))
                return freezingMark;

            // 2) FROST BOMB – on cooldown
            if (frostBomb != null && skillMonitor.CanUseSkill(frostBomb))
                return frostBomb;


            // 3) Tornado shot

            bool isCastingTornado = tornadoShot?.Skill?.SkillUseStage > 0;
            int effectiveCount = CountNearbyTornadoes(target.Entity) + (isCastingTornado ? 1 : 0);

            if (tornadoShot != null && skillMonitor.CanUseSkill(tornadoShot)
                && effectiveCount < 2 && CountNearbyMonsters(target.Entity) < 2)
                return tornadoShot;


            // 4) BARRAGE – on cooldown
            if (barrage != null && skillMonitor.CanUseSkill(barrage) && !HasBarrageBuff())
                return barrage;

            // 5) ESCAPE SHOT – if target is close and we have enough Freezing Salvo charges
            bool targetIsClose         = target.Distance <= CLOSE_RANGE;
            int  salvoCharges          = FreezingSalvoCharges();
            bool usedEscapeShotRecently = (CurrentTime - _lastEscapeShotTime) <= ESCAPE_SHOT_WINDOW_MS;

            if (escapeShot != null && skillMonitor.CanUseSkill(escapeShot)
                && targetIsClose && salvoCharges >= FREEZING_SALVO_THRESHOLD)
            {
                _lastEscapeShotTime = CurrentTime;
                return escapeShot;
            }

            // 6) FREEZING SALVO – if we used EscapeShot recently and have enough charges
            if (freezingSalvo != null && skillMonitor.CanUseSkill(freezingSalvo)
                && (usedEscapeShotRecently || escapeShot == null)  
                && salvoCharges >= FREEZING_SALVO_THRESHOLD)
                return freezingSalvo;

            // 7) SNIPE – main elite damage; stop pressing at stage 20 (release)
            if (snipe != null && skillMonitor.CanUseSkill(snipe)
                && HasBarrageBuff()
                && (HasITBuff() || !skillMonitor.CanUseSkill(itArrows))
                && CountNearbyMonsters(target.Entity) < 2
                )
            {
                
                if (stage < SNIPE_MAX_STAGE)
                    return snipe;
                // stage >= 20: don't return snipe so the key is released
            }

            // 8) ICE SHOT
            if (iceShot != null && skillMonitor.CanUseSkill(iceShot))
                return iceShot;
            return null;
        }

        // ============================================================
        // HELPER METHODS
        // ============================================================

        private ActiveSkill FindSkill(List<ActiveSkill> skills, string skillName)
            => skills.FirstOrDefault(x => x.Name == skillName);

        // Player buff: "freezing_mark_damage_buff" — present while Freezing Mark bonus is active
        private bool HasFreezingMarkDamageBuff()
        {
            try
            {
                var player = _gameController.Player;
                if (!player.TryGetComponent<Buffs>(out var buffs) || buffs.BuffsList == null)
                    return false;
                return buffs.BuffsList.Any(b => b.Name == "freezing_mark_damage_buff");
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

        // Monster debuff: "freezing_mark" — the mark applied by FreezingMarkPlayer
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

        private bool IsFrozen(Entity target)
        {
            try
            {
                if (!target.TryGetComponent<Buffs>(out var buffs) || buffs.BuffsList == null)
                    return false;
                return buffs.BuffsList.Any(b => b.Name == "frozen");
            }
            catch { return false; }
        }

        // True if the target itself OR any monster nearby already carries the mark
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
                        x.Distance(target) <= NEARBY_MONSTER_RADIUS)
                    .Any(m =>
                    {
                        if (!m.TryGetComponent<Buffs>(out var b) || b.BuffsList == null) return false;
                        return b.BuffsList.Any(buff => buff.Name == "freezing_mark");
                    });
            }
            catch { return false; }
        }

        private int FreezingSalvoCharges()
        {
            try
            {
                var player = _gameController.Player;
                if (!player.TryGetComponent<Buffs>(out var buffs))
                    return 0;
                var buff = buffs.BuffsList?.FirstOrDefault(b => b.Name == "freezing_salvo_seals");
                return buff?.BuffCharges ?? 0;
            }
            catch { return 0; }
        }
        private int CountNearbyTornadoes(Entity target)
        {
            try
            {
                return _gameController.Entities.Count(x =>
                    (x?.Path?.Contains("Metadata/MiscellaneousObjects/TornadoShotTornado") ?? false) &&
                    x.Distance(target) <= NEARBY_MONSTER_RADIUS);
            }
            catch (Exception)
            {
                return 0;
            }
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
    }
}