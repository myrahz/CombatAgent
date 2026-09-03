using ExileCore2;
using ExileCore2.PoEMemory.Components;
using ExileCore2.PoEMemory.MemoryObjects;
using ExileCore2.Shared.Enums;
using CombatAgent.Core.Combat.Skills;
using CombatAgent.Features.Targeting.EntityInformation;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace CombatAgent.Routines.WyvernMonkLeveling.Strategy
{
    public class SkillPriority
    {
        private const float NEARBY_SHOCKED_MONSTER_RANGE = 10f;
        private const float NEARBY_DEVOUR_RANGE = 15f;

        private readonly GameController _gameController;
        private readonly HashSet<string> _trackedSkills = new()
        {
            "SiphoningStrikePlayer",
            "FallingThunderPlayer",
            "WyvernDevourPlayer",
            "StormWavePlayer",
            "WyvernRendPlayer",
        };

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

        private ActiveSkill FindSkill(List<ActiveSkill> skills, string skillName)
        {
            return skills.FirstOrDefault(x => x.Name == skillName);
        }

        private ActiveSkill DetermineNormalMonsterSkill(
            EntityInfo target,
            List<ActiveSkill> availableSkills,
            SkillMonitor skillMonitor)
        {
            var player = _gameController.Player;
            var siphoningStrike = FindSkill(availableSkills, "SiphoningStrikePlayer");
            var fallingThunder = FindSkill(availableSkills, "FallingThunderPlayer");
            var devour = FindSkill(availableSkills, "WyvernDevourPlayer");
            var stormWeave = FindSkill(availableSkills, "StormWavePlayer");

            var (currentCharges, _) = GetPowerCharges(player);

            // 1) Any monster near target (or target itself) is shocked -> SiphoningStrike
            if (HasShockedMonsterNearTarget(target) && siphoningStrike != null && skillMonitor.CanUseSkill(siphoningStrike))
                return siphoningStrike;

            // 2) >= 5 monsters in cone toward target and >= 3 power charges -> FallingThunder
            if (currentCharges >= 3 && CountMonstersInCone(player, target, 40f, 100f, 5) && fallingThunder != null && skillMonitor.CanUseSkill(fallingThunder))
                return fallingThunder;

            // 3) Corpse near target and < 3 power charges -> Devour
            if (HasCorpseNearTarget(target) && currentCharges < 3 && devour != null && skillMonitor.CanUseSkill(devour))
                return devour;

            // Fallback: StormWeave
            if (stormWeave != null && skillMonitor.CanUseSkill(stormWeave))
                return stormWeave;

            return null;
        }

        private ActiveSkill DetermineEliteMonsterSkill(
            EntityInfo target,
            List<ActiveSkill> availableSkills,
            SkillMonitor skillMonitor)
        {
            var player = _gameController.Player;
            var siphoningStrike = FindSkill(availableSkills, "SiphoningStrikePlayer");
            var fallingThunder = FindSkill(availableSkills, "FallingThunderPlayer");
            var devour = FindSkill(availableSkills, "WyvernDevourPlayer");
            var stormWeave = FindSkill(availableSkills, "StormWavePlayer");
            var rend = FindSkill(availableSkills, "WyvernRendPlayer");


            var (currentCharges, _) = GetPowerCharges(player);
            bool hasDevourEmpowered = HasDevourEmpoweredBuff(player);

            // Fallback: StormWeave
            
            // 1) Cullable unique/rare near target -> Devour
            if (GetCullableUniqueOrRareNearTarget(target) != null && devour != null && skillMonitor.CanUseSkill(devour))
                return devour;

            if (currentCharges >= 3 && CountMonstersInCone(player, target, 40f, 100f, 4) && fallingThunder != null && skillMonitor.CanUseSkill(fallingThunder))
                return fallingThunder;

            // 2) >= 3 power charges and no wyvern_devour_empowered buff -> Rend
            if (currentCharges >= 3 && !hasDevourEmpowered && rend != null && skillMonitor.CanUseSkill(rend))
                return rend;

            // 3) >= 3 power charges and already have wyvern_devour_empowered buff -> FallingThunder
            if (currentCharges >= 3 && hasDevourEmpowered && fallingThunder != null && skillMonitor.CanUseSkill(fallingThunder))
                return fallingThunder;



            // 4) Any monster near target (or target itself) is shocked -> SiphoningStrike
            if (HasShockedMonsterNearTarget(target) && siphoningStrike != null && skillMonitor.CanUseSkill(siphoningStrike))
                return siphoningStrike;

            // 5) Corpse near target and < 3 power charges -> Devour
            if (HasCorpseNearTarget(target) && currentCharges < 3 && devour != null && skillMonitor.CanUseSkill(devour))
                return devour;

            if (hasDevourEmpowered && rend != null && skillMonitor.CanUseSkill(rend))
                return rend;
            // Fallback: StormWeave
            if (stormWeave != null && skillMonitor.CanUseSkill(stormWeave))
                return stormWeave;

            return null;
        }

        // ============================================================
        // HELPER METHODS
        // ============================================================

        private (int charges, long remainingTime) GetPowerCharges(Entity player)
        {
            try
            {
                if (!player.TryGetComponent<Buffs>(out var buffs) || buffs.BuffsList == null)
                    return (0, 0);

                var powerChargeBuff = buffs.BuffsList.FirstOrDefault(b => b.Name == "power_charge");
                if (powerChargeBuff == null)
                    return (0, 0);

                return (powerChargeBuff.BuffCharges, (long)powerChargeBuff.Timer);
            }
            catch
            {
                return (0, 0);
            }
        }

        private static bool HasDevourEmpoweredBuff(Entity player)
        {
            try
            {
                if (!player.TryGetComponent<Buffs>(out var buffs) || buffs.BuffsList == null)
                    return false;

                return buffs.BuffsList.Any(b => b.Name == "wyvern_devour_empowered");
            }
            catch
            {
                return false;
            }
        }

        private bool HasShockedMonsterNearTarget(EntityInfo target)
        {
            try
            {
                if (IsShocked(target.Entity)) return true;

                return _gameController.Entities
                    .Where(x => x?.Type == EntityType.Monster && x.IsAlive)
                    .Where(x => x.Distance(target.Entity) <= NEARBY_SHOCKED_MONSTER_RANGE)
                    .Any(IsShocked);
            }
            catch
            {
                return false;
            }
        }

        private static bool IsShocked(Entity entity)
        {
            try
            {
                if (!entity.TryGetComponent<Buffs>(out var buffs) || buffs.BuffsList == null)
                    return false;

                return buffs.BuffsList.Any(b => b.Name == "shocked");
            }
            catch
            {
                return false;
            }
        }

        private bool CountMonstersInCone(Entity player, EntityInfo target, float halfAngleDegrees, float range, int minCount)
        {
            try
            {
                var dir = target.GridPos - player.GridPos;
                if (dir == Vector2.Zero) return false;

                dir = Vector2.Normalize(dir);
                float cosHalf = MathF.Cos(halfAngleDegrees * MathF.PI / 180f);
                float cosHalfSq = cosHalf * cosHalf;
                float rangeSq = range * range;

                int count = 0;
                foreach (var entity in _gameController.Entities)
                {
                    if (entity?.Type != EntityType.Monster || !entity.IsAlive) continue;

                    var toMonster = entity.GridPos - player.GridPos;
                    float distSq = toMonster.LengthSquared();
                    if (distSq == 0f || distSq > rangeSq) continue;

                    float dot = Vector2.Dot(dir, toMonster);
                    if (dot > 0f && dot * dot >= cosHalfSq * distSq)
                        if (++count >= minCount) return true;
                }
                return false;
            }
            catch
            {
                return false;
            }
        }

        private bool HasCorpseNearTarget(EntityInfo target)
        {
            try
            {
                return _gameController.Entities
                    .Where(x => x?.Type == EntityType.Monster && x.IsDead)
                    .Any(x => x.Distance(target.Entity) <= NEARBY_DEVOUR_RANGE);
            }
            catch
            {
                return false;
            }
        }

        private Entity GetCullableUniqueOrRareNearTarget(EntityInfo target)
        {
            try
            {
                return _gameController.Entities
                    .Where(x => x?.Type == EntityType.Monster && x.IsAlive)
                    .Where(x => x.Rarity == MonsterRarity.Unique || x.Rarity == MonsterRarity.Rare)
                    .Where(x => x.Distance(target.Entity) <= NEARBY_DEVOUR_RANGE)
                    .FirstOrDefault(x => IsCullable(x));
            }
            catch
            {
                return null;
            }
        }

        private bool IsCullable(Entity monster)
        {
            try
            {
                if (!monster.TryGetComponent<Life>(out var life))
                    return false;

                if (life.MaxHP <= 0 || life.CurHP <= 0)
                    return false;

                float hpPercent = (float)life.CurHP / life.MaxHP;

                return monster.Rarity switch
                {
                    MonsterRarity.Unique => hpPercent <= 0.05f,
                    MonsterRarity.Rare => hpPercent <= 0.10f,
                    MonsterRarity.Magic => hpPercent <= 0.20f,
                    MonsterRarity.White => hpPercent <= 0.30f,
                    _ => false
                };
            }
            catch
            {
                return false;
            }
        }
    }
}
