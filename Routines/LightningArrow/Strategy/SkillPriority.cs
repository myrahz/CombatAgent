using ExileCore2;
using ExileCore2.PoEMemory.Components;
using ExileCore2.PoEMemory.MemoryObjects;
using ExileCore2.Shared.Enums;
using CombatAgent.Core.Combat.Skills;
using CombatAgent.Features.Targeting.EntityInformation;
using System;
using System.Collections.Generic;
using System.Linq;

namespace CombatAgent.Routines.LightningArrow.Strategy
{
    public class SkillPriority
    {
        private readonly GameController _gameController;
        private readonly HashSet<string> _trackedSkills = new()
        {
            "IceTippedArrowsPlayer",
            "WarBannerPlayer",
            "FrostBombPlayer",
            "MeleeCrossbowPlayer",
            "LightningArrowPlayer",
            "LightningRodPlayer",
            "OrbOfStormsPlayer",
            "VoltaicMarkPlayer",
            "FreezingSalvoPlayer",
            "BarragePlayer",
            "MeleeBowPlayer",
            "ContagionPlayer"
        };

        private const float NEARBY_MONSTER_RADIUS = 40.0f;
        private const float STORM_CLOUD_RADIUS = 30.0f;
        private const float EFFECTIVE_ORB_RANGE = 35.0f;
        private const int LR_UNIQUE_STACKS = 4;
        private const int LR_RARE_STACKS = 3;
        public SkillPriority(GameController gameController)
        {
            _gameController = gameController;
        }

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

        private ActiveSkill DetermineEliteMonsterSkill(
    EntityInfo target,
    List<ActiveSkill> availableSkills,
    SkillMonitor skillMonitor)
        {


            // Gather all skills upfront
            var orbOfStorms = FindSkill(availableSkills, "OrbOfStormsPlayer");
            var voltaic = FindSkill(availableSkills, "VoltaicMarkPlayer");
            var freezingSalvo = FindSkill(availableSkills, "FreezingSalvoPlayer");
            var lightningRod = FindSkill(availableSkills, "LightningRodPlayer");
            var frostBomb = FindSkill(availableSkills, "FrostBombPlayer");
            var barrage = FindSkill(availableSkills, "BarragePlayer");
            var itArrows = FindSkill(availableSkills, "IceTippedArrowsPlayer");
            var lightningArrow = FindSkill(availableSkills, "LightningArrowPlayer");
            var xBow = FindSkill(availableSkills, "MeleeCrossbowPlayer");
            var bow = FindSkill(availableSkills, "MeleeBowPlayer");

            // 1) VOLTAIC MARK – apply if target is missing it
            if (voltaic != null && skillMonitor.CanUseSkill(voltaic) && !HasVoltaicMark(target.Entity))
                return voltaic;

            // 2) FREEZING SALVO – when charges are ready
            if (freezingSalvo != null && skillMonitor.CanUseSkill(freezingSalvo) && FreezingSalvoCharges() >= 10)
                return freezingSalvo;

            // 3) ORB OF STORMS – when target is in range
            if (orbOfStorms != null && skillMonitor.CanUseSkill(orbOfStorms) && target.Distance <= EFFECTIVE_ORB_RANGE)
                return orbOfStorms;

            // 4) LIGHTNING ROD – when applicable
            if (lightningRod != null && skillMonitor.CanUseSkill(lightningRod) && ShouldUseLightningRod(target.Entity))
                return lightningRod;

            // 5) FROST BOMB
            if (frostBomb != null && skillMonitor.CanUseSkill(frostBomb))
                return frostBomb;

            // 6) BARRAGE – if buff not already active
            if (barrage != null && skillMonitor.CanUseSkill(barrage) && !hasBarrageBuff())
                return barrage;

            // 7) ICE TIPPED ARROWS – if buff not already active
            if (itArrows != null && skillMonitor.CanUseSkill(itArrows) && !hasITArrowsBuff())
                return itArrows;

            // 8) LIGHTNING ARROW with rods or more than 3 monsters
            if (lightningArrow != null && skillMonitor.CanUseSkill(lightningArrow) && (CountNearbyMonsters(target.Entity) > 2 || ShouldUseLightningArrowBasedOnRods(target.Entity)))
                return lightningArrow;


            // 8a) LIGHTNING ARROW IF TARGET ISNT SHOCKED 
            if (lightningArrow != null && skillMonitor.CanUseSkill(lightningArrow) && !IsShocked(target.Entity))
                return lightningArrow;
            // 9) MELEE FALLBACK – XBow then Bow
            if (xBow != null && skillMonitor.CanUseSkill(xBow))
                return xBow;

            if (bow != null && skillMonitor.CanUseSkill(bow))
                return bow;


            // 10) LIGHTNING ARROW
            if (lightningArrow != null && skillMonitor.CanUseSkill(lightningArrow))
                return lightningArrow;

            return null;
        }

        

        private ActiveSkill DetermineNormalMonsterSkill(
            EntityInfo target,
            List<ActiveSkill> availableSkills,
            SkillMonitor skillMonitor)
        {

                var contagion = FindSkill(availableSkills, "ContagionPlayer");
                if (contagion != null && skillMonitor.CanUseSkill(contagion)&& ShouldCastContagionOnTarget(target.Entity)&& _gameController.Player.GetComponent<Player>().Level < 8)
                    return contagion;



            var frostBomb = FindSkill(availableSkills, "FrostBombPlayer");
            if (frostBomb != null && skillMonitor.CanUseSkill(frostBomb) && (CountNearbyMonsters(target.Entity) > 2))
                return frostBomb;

            var freezingSalvo = FindSkill(availableSkills, "FreezingSalvoPlayer");
            if (freezingSalvo != null && skillMonitor.CanUseSkill(freezingSalvo) && (CountNearbyMonsters(target.Entity) > 2)  && FreezingSalvoCharges() >= 10)
                return freezingSalvo;

            var barrage = FindSkill(availableSkills, "BarragePlayer");
            if (barrage != null && skillMonitor.CanUseSkill(barrage) && !hasBarrageBuff())
                return barrage;

            var itarrows = FindSkill(availableSkills, "IceTippedArrowsPlayer");
            if (itarrows != null && skillMonitor.CanUseSkill(itarrows) && !hasITArrowsBuff())
                return itarrows;


            var lightningArrow = FindSkill(availableSkills, "LightningArrowPlayer");
            if (lightningArrow != null && skillMonitor.CanUseSkill(lightningArrow) && (CountNearbyMonsters(target.Entity) > 2 || ShouldUseLightningArrowBasedOnRods(target.Entity)))
                return lightningArrow;

            var XBowShot = FindSkill(availableSkills, "MeleeCrossbowPlayer");
            if (XBowShot != null && skillMonitor.CanUseSkill(XBowShot))
                return XBowShot;

            var BowShot2 = FindSkill(availableSkills, "MeleeBowPlayer");
            if (BowShot2 != null && skillMonitor.CanUseSkill(BowShot2))
                return BowShot2;

            if (lightningArrow != null && skillMonitor.CanUseSkill(lightningArrow))
                return lightningArrow;

            return null;
        }

        // ============================================================
        // HELPER METHODS
        // ============================================================

        private ActiveSkill FindSkill(List<ActiveSkill> skills, string skillName)
            => skills.FirstOrDefault(x => x.Name == skillName);

        // Returns true when it makes sense to cast Contagion on this target:
        //   - At least one neighbour within NEARBY_MONSTER_RADIUS (someone to spread to)
        //   - No nearby monster already has Contagion active
        //   - Target is about to die:
        //       Normal → always a good spread vector
        //       Magic  → only below 40 % HP
        //       Rare   → only below 20 % HP
        //       Unique → never (won't die fast enough)
        private bool ShouldCastContagionOnTarget(Entity target)
        {
            try
            {
                var nearby = _gameController.Entities
                    .Where(x =>
                        x != target &&
                        (x?.Type == EntityType.Monster) &&
                        (x?.IsAlive ?? false) &&
                        (x?.IsTargetable ?? false) &&
                        x.Distance(target) <= NEARBY_MONSTER_RADIUS)
                    .ToList();

                // No neighbours → spreading would do nothing
                if (!nearby.Any())
                    return false;

                // If any nearby monster already carries Contagion, skip
                bool alreadySpreading = nearby.Any(m =>
                {
                    if (!m.TryGetComponent<Buffs>(out var b) || b.BuffsList == null) return false;
                    return b.BuffsList.Any(buff => buff.Name == "contagion");
                });

                if (alreadySpreading)
                    return false;

                // Also check the target itself
                if (target.TryGetComponent<Buffs>(out var targetBuffs) && targetBuffs.BuffsList != null)
                    if (targetBuffs.BuffsList.Any(b => b.Name == "contagion"))
                        return false;

                // Rarity + health threshold
                var rarity = target.GetComponent<ObjectMagicProperties>()?.Rarity ?? MonsterRarity.White;
                var life = target.GetComponent<Life>();
                float hp = life?.HPPercentage ?? 1f;

                return rarity switch
                {
                    MonsterRarity.White => true,
                    MonsterRarity.Magic => hp <= 0.40f,
                    MonsterRarity.Rare => hp <= 0.20f,
                    _ => false,
                };
            }
            catch { return false; }
        }

        private bool HasVoltaicMark(Entity target)
        {
            try
            {
                if (!target.TryGetComponent<Buffs>(out var buffs))
                    return false;
                return buffs.BuffsList?.Any(buff => buff.Name == "thaumaturgist_mark") ?? false;
            }
            catch { return false; }
        }

        private bool HasContagion(Entity target)
        {
            try
            {
                if (!target.TryGetComponent<Buffs>(out var buffs))
                    return false;
                return buffs.BuffsList?.Any(buff => buff.Name == "contagion") ?? false;
            }
            catch { return false; }
        }

        private bool IsShocked(Entity target)
        {
            try
            {
                if (!target.TryGetComponent<Buffs>(out var buffs))
                    return false;
                return buffs.BuffsList?.Any(buff => buff.Name == "shocked") ?? false;
            }
            catch { return false; }
        }

        private bool hasITArrowsBuff()
        {
            var player = _gameController.Player;
            try
            {
                if (!player.TryGetComponent<Buffs>(out var buffs))
                    return false;
                return buffs.BuffsList?.Any(buff => buff.Name == "shearing_bolts") ?? false;
            }
            catch { return false; }
        }

        private bool hasBarrageBuff()
        {
            var player = _gameController.Player;
            try
            {
                if (!player.TryGetComponent<Buffs>(out var buffs))
                    return false;
                return buffs.BuffsList?.Any(buff => buff.Name == "empower_barrage_visual") ?? false;
            }
            catch { return false; }
        }

        private bool HasNearbyStormCloud(Entity target)
        {
            try
            {
                return _gameController.Entities
                    .Where(x => x?.Path?.Contains("Metadata/Effects/SleepableEffect") ?? false)
                    .Where(HasStormCloudAnimation)
                    .Any(x => x.Distance(target) <= STORM_CLOUD_RADIUS);
            }
            catch { return false; }
        }

        private bool HasStormCloudAnimation(Entity entity)
        {
            try
            {
                if (!entity.TryGetComponent<Animated>(out var animated))
                    return false;
                return animated?.MiscAnimated?.Id == "StormCloudRangeIndicator";
            }
            catch { return false; }
        }

        private int CountNearbyLightningRods(Entity target)
        {
            try
            {
                return _gameController.Entities
                    .Where(x => x?.Path?.Contains("Metadata/MiscellaneousObjects/LightningRod") ?? false)
                    .Count(x => x.Distance(target) <= NEARBY_MONSTER_RADIUS);
            }
            catch { return 0; }
        }

        private int CountNearbyMonsters(Entity target)
        {
            try
            {
                return _gameController.Entities
                    .Where(x =>
                        (x?.Type.Equals(EntityType.Monster) ?? false) &&
                        (x?.IsAlive ?? false) &&
                        (x?.IsTargetable ?? false))
                    .Count(x => x.Distance(target) <= NEARBY_MONSTER_RADIUS) - 1;
            }
            catch { return 0; }
        }

        private bool ShouldUseLightningRod(Entity target)
        {
            try
            {
                if (target?.Rarity is MonsterRarity.White or MonsterRarity.Magic)
                    return false;

                if (target?.Rarity is MonsterRarity.Rare && CountNearbyLightningRods(target) < LR_RARE_STACKS)
                    return true;

                if (target?.Rarity is MonsterRarity.Unique && CountNearbyLightningRods(target) < LR_UNIQUE_STACKS)
                    return true;

                return !HasNearbyLightningRod(target);
            }
            catch { return false; }
        }

        private bool ShouldUseLightningArrowBasedOnRods(Entity target)
        {
            try
            {
                
                if (target?.Rarity is MonsterRarity.Rare && CountNearbyLightningRods(target) >= 6)
                    return true;

                if (target?.Rarity is MonsterRarity.Unique && CountNearbyLightningRods(target) >= 8)
                    return true;

                return false;
             
            }
            catch { return false; }
        }

        private int FreezingSalvoCharges()
        {
            var player = _gameController.Player;
            try
            {
                if (!player.TryGetComponent<Buffs>(out var buffs))
                    return 0;
                var freezingSalvoBuff = buffs.BuffsList?.FirstOrDefault(buff => buff.Name == "freezing_salvo_seals");
                return freezingSalvoBuff?.BuffCharges ?? 0;
            }
            catch { return 0; }
        }

        private bool HasNearbyLightningRod(Entity target)
        {
            try
            {
                return _gameController.Entities
                    .Where(x => x?.Path?.Contains("Metadata/MiscellaneousObjects/LightningRod") ?? false)
                    .Any(x => x.Distance(target) <= NEARBY_MONSTER_RADIUS);
            }
            catch { return false; }
        }
    }
}